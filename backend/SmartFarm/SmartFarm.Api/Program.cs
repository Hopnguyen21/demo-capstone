using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.OpenApi.Models;
using SmartFarm.Api.Middleware;
using SmartFarm.Api.Extensions;
using SmartFarm.Application;
using SmartFarm.Application.Common.Interfaces;
using SmartFarm.Infrastructure;
using System.Text.Json.Serialization;
using SmartFarm.Api.HostedServices;
using Microsoft.EntityFrameworkCore;
using SmartFarm.Infrastructure.Persistence;
using SmartFarm.Infrastructure.Ai.Knowledge;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using System.Net;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
        context.ProblemDetails.Instance = context.HttpContext.Request.Path;
    };
});
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddControllers().AddJsonOptions(options =>
    options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("SimulatedIot:Enabled") &&
    builder.Configuration.GetValue<decimal?>("SimulatedIot:RainProbabilityPercent") is decimal simulatedRain)
{
    if (simulatedRain is < 0 or > 100)
        throw new InvalidOperationException("SimulatedIot:RainProbabilityPercent must be between 0 and 100.");

    builder.Services.AddSingleton<IAiWeatherProvider>(sp =>
        new SimulatedWeatherProvider(simulatedRain, sp.GetRequiredService<TimeProvider>()));
}
builder.Services.AddSingleton<MqttBrokerHost>();
builder.Services.AddSingleton<IActuatorCommandTransport>(sp => sp.GetRequiredService<MqttBrokerHost>());
builder.Services.AddSingleton<IFirmwareOtaTransport>(sp => sp.GetRequiredService<MqttBrokerHost>());
builder.Services.AddSmartFarmAuthentication(builder.Configuration, builder.Environment);
var trustedProxy = builder.Configuration["ReverseProxy:TrustedAddress"];
if (!string.IsNullOrWhiteSpace(trustedProxy))
{
    if (!IPAddress.TryParse(trustedProxy, out var proxyAddress))
        throw new InvalidOperationException("ReverseProxy:TrustedAddress must be an IP address.");

    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;
        options.KnownNetworks.Clear();
        options.KnownProxies.Clear();
        options.KnownProxies.Add(proxyAddress);
    });
}
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    void AddIpPolicy(string name, int permitLimit) => options.AddPolicy(name, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            }));
    AddIpPolicy("LoginPolicy", 15);
    AddIpPolicy("RefreshPolicy", 15);
    AddIpPolicy("PasswordRecoveryPolicy", 15);
    AddIpPolicy("GatewayHandshakePolicy", 10);
});
builder.Services.AddHealthChecks();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Nhập JWT access token. Không cần thêm tiền tố 'Bearer '."
    });
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [new OpenApiSecurityScheme
        {
            Reference = new OpenApiReference
            {
                Type = ReferenceType.SecurityScheme,
                Id = "Bearer"
            }
        }] = Array.Empty<string>()
    });
});
builder.Services.AddHostedService<ControlAutomationWorker>();
builder.Services.AddHostedService<MqttBrokerHost>(sp => sp.GetRequiredService<MqttBrokerHost>());
builder.Services.AddHostedService<GatewayLivenessWorker>();
builder.Services.AddHostedService<DeviceLivenessWorker>();
builder.Services.AddSingleton<SimulationMonitorState>();
builder.Services.AddSingleton(sp =>
{
    var monitor = sp.GetRequiredService<SimulationMonitorState>();
    return new SmartFarm.Infrastructure.TelemetryAlerts.TelemetryReadOptions
    {
        AllowSimulation = builder.Configuration.GetValue<bool>("SimulatedIot:Enabled", false),
        SendsSimulatedParameter = monitor.SendsParameter
    };
});
builder.Services.AddHostedService<SimulatedIotTelemetryWorker>();
builder.Services.AddHostedService<SimulatedMqttGatewayWorker>();
builder.Services.AddHostedService<KnowledgeEmbeddingWorker>();
builder.Services.AddHostedService<FirmwareReleaseReconciliationWorker>();
builder.Services.AddHostedService<FirmwareJobTimeoutWorker>();
builder.Services.AddHostedService<FirmwareDispatchWorker>();
builder.Services.AddHostedService<ContractExpiryWorker>();
builder.Services.AddHostedService<AcceptanceReminderWorker>();

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
    {
        if (builder.Environment.IsDevelopment())
        {
            policy.SetIsOriginAllowed(origin =>
            {
                if (string.IsNullOrWhiteSpace(origin)) return false;
                if (Uri.TryCreate(origin, UriKind.Absolute, out var uri))
                {
                    return uri.Host is "localhost" or "127.0.0.1" || allowedOrigins.Contains(origin);
                }
                return false;
            });
        }
        else if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins);
        }
        else
        {
            policy.SetIsOriginAllowed(_ => false);
        }

        policy.AllowAnyHeader().AllowAnyMethod();
    });
});

var app = builder.Build();

// Auto-migration: apply pending EF Core migrations on startup & seed default knowledge base (skipped in Testing)
if (!app.Environment.IsEnvironment("Testing"))
{
    using var scope = app.Services.CreateScope();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();

    const int maxRetries = 5;
    for (var attempt = 1; attempt <= maxRetries; attempt++)
    {
        try
        {
            logger.LogInformation("⏳ [AutoMigration] Đang kiểm tra trạng thái Database migration (lần thử {Attempt}/{MaxRetries})...", attempt, maxRetries);
            var pendingMigrations = (await db.Database.GetPendingMigrationsAsync()).ToList();
            if (pendingMigrations.Count > 0)
            {
                logger.LogInformation("🚀 [AutoMigration] Phát hiện {Count} migration đang chờ cập nhật: {Migrations}",
                    pendingMigrations.Count, string.Join(", ", pendingMigrations));
                await db.Database.MigrateAsync();
                logger.LogInformation("✅ [AutoMigration] Đã tự động cập nhật Database thành công!");
            }
            else
            {
                logger.LogInformation("✅ [AutoMigration] Database đã ở phiên bản mới nhất (0 migration pending).");
            }
            break;
        }
        catch (Exception ex)
        {
            if (attempt == maxRetries)
            {
                logger.LogError(ex, "❌ [AutoMigration] Lỗi: Không thể tự động migration database sau {MaxRetries} lần thử.", maxRetries);
                throw new InvalidOperationException("Database migration failed. Backend startup was stopped to prevent requests against an outdated schema.", ex);
            }
            else
            {
                logger.LogWarning(ex, "⚠️ [AutoMigration] Chưa kết nối được Database (lần thử {Attempt}/{MaxRetries}). Đợi 3 giây thử lại...", attempt, maxRetries);
                await Task.Delay(3000);
            }
        }
    }

    try
    {
        var docService = scope.ServiceProvider.GetRequiredService<AgricultureDocumentService>();
        await docService.SeedVietGapKnowledgeAsync();
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Knowledge base seeding encountered an issue during startup");
    }

    try
    {
        var signingKey = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<SmartFarm.Infrastructure.Identity.JwtOptions>>().Value.SigningKey;
        var gemOpts = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<SmartFarm.Infrastructure.Ai.GeminiOptions>>().Value;
        var embOpts = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<SmartFarm.Infrastructure.Ai.Knowledge.GeminiEmbeddingOptions>>().Value;

        // Khoá/model Gemini Admin đã nhập ở Cài đặt nền tảng được ưu tiên hơn cấu hình môi trường.
        await SmartFarm.Infrastructure.Platform.GeminiRuntimeSettings.ApplyAsync(
            db, signingKey, gemOpts, embOpts, logger, CancellationToken.None);

        // Nếu trên VPS Docker chưa có khoá hợp lệ trong DB nhưng có truyền biến môi trường GEMINI_API_KEY / GOOGLE_API_KEY / Gemini__ApiKey,
        // tự động mã hoá và nạp vào platform_settings để container hoạt động ngay khi deploy.
        if (string.IsNullOrWhiteSpace(gemOpts.ApiKey))
        {
            var envGeminiKey = app.Configuration["Gemini:ApiKey"]
                ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY")
                ?? Environment.GetEnvironmentVariable("GOOGLE_API_KEY");
            if (!string.IsNullOrWhiteSpace(envGeminiKey) && envGeminiKey.Trim().Length >= 20 && signingKey.Length >= 32)
            {
                var cleanKey = envGeminiKey.Trim();
                var encrypted = SmartFarm.Infrastructure.Platform.SecretProtector.Protect(cleanKey, signingKey);
                var existingKeyRow = await db.PlatformSettings.SingleOrDefaultAsync(x => x.Key == SmartFarm.Infrastructure.Platform.PlatformSettingKeys.GeminiApiKey);
                if (existingKeyRow is null)
                {
                    db.PlatformSettings.Add(new SmartFarm.Domain.Entities.PlatformSetting
                    {
                        Key = SmartFarm.Infrastructure.Platform.PlatformSettingKeys.GeminiApiKey,
                        Value = encrypted,
                        Group = "Ai",
                        DataType = "String",
                        IsSecret = true,
                        UpdatedAtUtc = DateTime.UtcNow
                    });
                }
                else
                {
                    existingKeyRow.Value = encrypted;
                    existingKeyRow.IsSecret = true;
                    existingKeyRow.UpdatedAtUtc = DateTime.UtcNow;
                }
                await db.SaveChangesAsync();
                await SmartFarm.Infrastructure.Platform.GeminiRuntimeSettings.ApplyAsync(
                    db, signingKey, gemOpts, embOpts, logger, CancellationToken.None);
                logger.LogInformation("✅ [Gemini] Đã tự động đồng bộ và mã hoá Gemini API Key từ biến môi trường Docker vào Cài đặt nền tảng.");
            }
        }
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Applying Gemini settings from platform settings failed during startup");
    }

    try
    {
        await SmartFarm.Infrastructure.Persistence.DataIntegrityHealer.HealAsync(db, logger, app.Configuration, app.Environment.IsDevelopment());
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Data integrity auto-healing encountered an issue during startup");
    }
}

if (!string.IsNullOrWhiteSpace(trustedProxy)) app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
else if (app.Configuration.GetValue("HttpsRedirection:Enabled", true))
{
    app.UseHttpsRedirection();
}
app.UseCors("Frontend");
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            status = report.Status.ToString(),
            checks = report.Entries.Select(entry => new
            {
                name = entry.Key,
                status = entry.Value.Status.ToString()
            })
        }));
    }
}).AllowAnonymous();
app.MapControllers();
if (app.Environment.IsDevelopment())
    app.MapSimulationMonitor();

app.Run();

public partial class Program;
