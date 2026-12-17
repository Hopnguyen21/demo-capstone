using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartFarm.Application.Features.Reports;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;
using Xunit;

namespace SmartFarm.Api.Tests;

public sealed class ReportTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [Fact]
    public async Task Water_and_electricity_use_only_acknowledged_commands_and_expose_unmeasured_counts()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        await SeedCommands(factory, seed);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");

        var water = await Read<ResourceUsageReport>(await client.GetAsync($"/api/v1/farms/{seed.FarmAId}/report/water-usage"));
        var electricity = await Read<ResourceUsageReport>(await client.GetAsync($"/api/v1/farms/{seed.FarmAId}/report/electricity"));

        Assert.Equal(100m, water.Total);
        Assert.Equal(0.2m, electricity.Total);
        Assert.Equal(1, water.CountedCommandCount);
        Assert.Equal(1, water.UnmeasuredCommandCount);
        Assert.Equal(1, electricity.CountedCommandCount);
        Assert.Equal(1, electricity.UnmeasuredCommandCount);
        Assert.Contains(water.Formulas, x => x.Source.Contains("actuator_commands", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reports_accept_an_iso_utc_range_as_sent_by_the_web_client()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        await SeedCommands(factory, seed);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        var to = DateTime.UtcNow.AddMinutes(1);
        var query = $"?fromUtc={Uri.EscapeDataString(to.AddDays(-30).ToString("O"))}&toUtc={Uri.EscapeDataString(to.ToString("O"))}";

        foreach (var path in new[] { "water-usage", "electricity", "tasks" })
        {
            var response = await client.GetAsync($"/api/v1/farms/{seed.FarmAId}/report/{path}{query}");
            Assert.True(response.IsSuccessStatusCode, $"{path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }
    }

    [Fact]
    public async Task Owner_cannot_read_any_cross_tenant_report()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        using var client = factory.CreateClient();
        await Login(client, "owner-b@example.com");

        var farmPaths = new[]
        {
            "overview", "water-usage", "electricity", "inventory", "tasks", "maintenance"
        };
        foreach (var report in farmPaths)
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/farms/{seed.FarmAId}/report/{report}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/zones/{seed.ZoneAId}/report/season-summary")).StatusCode);
    }

    [Fact]
    public async Task Overview_and_operational_reports_return_formula_and_source_metadata()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");

        var overview = await Read<FarmOverviewReport>(await client.GetAsync($"/api/v1/farms/{seed.FarmAId}/report/overview"));
        var inventory = await Read<InventoryReport>(await client.GetAsync($"/api/v1/farms/{seed.FarmAId}/report/inventory"));
        var tasks = await Read<TaskReport>(await client.GetAsync($"/api/v1/farms/{seed.FarmAId}/report/tasks"));
        var maintenance = await Read<MaintenanceReport>(await client.GetAsync($"/api/v1/farms/{seed.FarmAId}/report/maintenance"));

        Assert.Equal(seed.FarmAId, overview.FarmId);
        Assert.NotEmpty(overview.Formulas);
        Assert.NotEmpty(inventory.Formulas);
        Assert.NotEmpty(tasks.Formulas);
        Assert.NotEmpty(maintenance.Formulas);
        Assert.All(overview.Formulas, x => Assert.False(string.IsNullOrWhiteSpace(x.Source)));
    }

    [Fact]
    public async Task Season_summary_uses_the_current_zone_season_and_stage()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        var seasonId = await SeedSeason(factory, seed);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");

        var report = await Read<SeasonSummaryReport>(await client.GetAsync($"/api/v1/zones/{seed.ZoneAId}/report/season-summary"));

        Assert.Equal(seasonId, report.SeasonId);
        Assert.Equal("Report crop", report.CropName);
        Assert.Equal("Vegetative", report.GrowthStageName);
        Assert.Equal(PlantingSeasonStatus.InProgress, report.Status);
        Assert.Contains(report.Formulas, x => x.Metric == "materialIssuedQuantity");
    }

    [Fact]
    public async Task Historical_summary_and_excel_compare_with_the_preceding_completed_season()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        var selectedId = await SeedSeason(factory, seed);
        Guid earliestId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var selected = await db.PlantingSeasons.SingleAsync(x => x.Id == selectedId);
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            selected.StartDate = today.AddDays(-60);
            selected.ExpectedEndDate = today.AddDays(-30);
            selected.ActualEndDate = selected.ExpectedEndDate;
            selected.Status = PlantingSeasonStatus.Completed;
            selected.ActualYieldKg = 24m;
            PlantingSeason Completed(string name, DateOnly from, DateOnly end, decimal yieldKg) => new()
            {
                ZoneId = selected.ZoneId, CropId = selected.CropId, GrowthProfileId = selected.GrowthProfileId,
                CurrentGrowthStageId = selected.CurrentGrowthStageId, Name = name, StartDate = from,
                ExpectedEndDate = end, ActualEndDate = end, Status = PlantingSeasonStatus.Completed, ActualYieldKg = yieldKg
            };
            var earliest = Completed("Previous", today.AddDays(-90), selected.StartDate, 12m);
            earliestId = earliest.Id;
            db.AddRange(earliest, Completed("Later", today.AddDays(-30), today, 36m));
            await db.SaveChangesAsync();
        }

        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        var path = $"/api/v1/zones/{seed.ZoneAId}/report/season-summary";
        var selectedReport = await Read<SeasonSummaryReport>(await client.GetAsync($"{path}?seasonId={selectedId}"));
        var earliestReport = await Read<SeasonSummaryReport>(await client.GetAsync($"{path}?seasonId={earliestId}"));
        Assert.Equal(12m, selectedReport.PreviousYieldKg);
        Assert.Null(earliestReport.PreviousYieldKg);

        using var bytes = new MemoryStream(await client.GetByteArrayAsync($"{path}/excel?seasonId={selectedId}"));
        using var workbook = new XLWorkbook(bytes);
        var previousYieldLabel = Assert.Single(workbook.Worksheet("TongKetVuMua").Column(1).CellsUsed(),
            cell => cell.GetString() == "Năng suất vụ trước");
        Assert.Equal(12m, previousYieldLabel.CellRight().GetValue<decimal>());
    }

    [Fact]
    public async Task Season_summary_excludes_pump_commands_tagged_to_another_season()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        await SeedSeason(factory, seed);
        await SeedCommands(factory, seed);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            // Lệnh bơm cùng khoảng ngày nhưng thuộc vụ khác (vd. vụ cũ kết thúc cùng ngày vụ mới bắt đầu).
            var ratedCmd = await db.ActuatorCommands.SingleAsync(x => x.IdempotencyKey == "report-ack-rated");
            db.SeasonActivityIndexes.Add(new SeasonActivityIndex
            {
                Kind = SeasonActivityKinds.Run, SourceId = ratedCmd.Id, ScopeId = Guid.NewGuid(),
                OccurredAtUtc = ratedCmd.QueuedAtUtc, TenantId = ratedCmd.TenantId, ZoneId = ratedCmd.ZoneId, ActuatorId = ratedCmd.ActuatorId
            });
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");

        var report = await Read<SeasonSummaryReport>(await client.GetAsync($"/api/v1/zones/{seed.ZoneAId}/report/season-summary"));

        Assert.Equal(1, report.AcknowledgedIrrigationCommandCount); // chỉ còn lệnh van không gắn vụ
        Assert.Equal(0m, report.WaterLiters);
    }

    [Fact]
    public async Task Season_summary_counts_material_of_that_season_tasks_and_zone_issues_during_the_season()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        var seasonId = await SeedSeason(factory, seed);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var farm = await db.Farms.SingleAsync(x => x.Id == seed.FarmAId);
            FarmTask TaskFor(Guid? id, string title)
            {
                var t = new FarmTask
                {
                    TenantId = farm.TenantId, FarmId = farm.Id, ZoneId = seed.ZoneAId,
                    Title = title, CreatedByOwnerId = seed.OwnerAId
                };
                if (id.HasValue)
                    db.SeasonActivityIndexes.Add(new SeasonActivityIndex
                    {
                        Kind = SeasonActivityKinds.TaskLink, SourceId = t.Id, ScopeId = id.Value,
                        OccurredAtUtc = DateTime.UtcNow, TenantId = farm.TenantId, ZoneId = seed.ZoneAId, ActorUserId = seed.OwnerAId
                    });
                return t;
            }
            var current = TaskFor(seasonId, "Current season");
            var previous = TaskFor(Guid.NewGuid(), "Other season");
            var shared = TaskFor(null, "General task");
            var item = new InventoryItem { FarmId = farm.Id, TenantId = farm.TenantId, Name = "Fertilizer", NormalizedName = "FERTILIZER", Unit = "kg" };
            InventoryTransaction Issue(decimal quantity, FarmTask? task) => new()
            {
                TenantId = farm.TenantId, FarmId = farm.Id, ZoneId = seed.ZoneAId, ActorUserId = seed.OwnerAId,
                InventoryItem = item, FarmTaskId = task?.Id, MovementType = InventoryMovementType.Issue, Quantity = quantity
            };
            db.AddRange(current, previous, shared, Issue(2.5m, current), Issue(8m, previous), Issue(4m, shared), Issue(16m, null));
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");

        var report = await Read<SeasonSummaryReport>(await client.GetAsync($"/api/v1/zones/{seed.ZoneAId}/report/season-summary"));

        Assert.Equal(seasonId, report.SeasonId);
        // Task của vụ (2,5) + xuất thẳng cho Zone trong lúc vụ chạy (16); không tính task vụ khác hay task chung (gắn task khác vụ).
        Assert.Equal(18.5m, report.MaterialIssuedQuantity);
    }

    private static async Task SeedCommands(TestApplicationFactory factory, SeedData seed)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var farm = await db.Farms.SingleAsync(x => x.Id == seed.FarmAId);
        var deployment = new DeploymentRequest
        {
            TenantId = farm.TenantId, FarmId = seed.FarmAId, ZoneId = seed.ZoneAId,
            PlantingSeasonId = Guid.NewGuid(), OwnerUserId = seed.OwnerAId,
            Status = DeploymentRequestStatus.Completed, RequiredParametersCsv = "SoilMoisture"
        };
        var gateway = new Gateway
        {
            FarmId = seed.FarmAId, DeploymentRequest = deployment,
            MacAddress = "AA:BB:CC:91:92:93", GatewaySerial = "GW-REPORT-1", FrequencyBand = "AS923",
            FirmwareVersion = "1.0", MqttClientId = "report-gateway", ClientCertificateFingerprint = new string('A', 64)
        };
        var device = new Device
        {
            FarmId = seed.FarmAId, Gateway = gateway, DeploymentRequest = deployment, ZoneId = seed.ZoneAId,
            HardwareAddress = "REPORT-ACTUATOR", DeviceType = DeviceType.ActuatorNode, Status = DeviceStatus.Online
        };
        var rated = new DeviceActuator { Device = device, ActuatorType = "Pump", RelayChannel = 1, MaxDurationMinutes = 30, FlowRateLitersPerMinute = 10, RatedPowerWatt = 1200 };
        var unrated = new DeviceActuator { Device = device, ActuatorType = "Valve", RelayChannel = 2, MaxDurationMinutes = 30 };
        var acknowledgedAt = DateTime.UtcNow.AddMinutes(-5);
        db.AddRange(deployment, gateway, device, rated, unrated,
            Command(farm.TenantId, seed, gateway, device, rated, "report-ack-rated", ActuatorCommandStatus.Acknowledged, acknowledgedAt),
            Command(farm.TenantId, seed, gateway, device, unrated, "report-ack-unrated", ActuatorCommandStatus.Acknowledged, acknowledgedAt),
            Command(farm.TenantId, seed, gateway, device, rated, "report-sent", ActuatorCommandStatus.Sent, null));
        await db.SaveChangesAsync();
    }

    private static async Task<Guid> SeedSeason(TestApplicationFactory factory, SeedData seed)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var tenantId = (await db.Farms.SingleAsync(x => x.Id == seed.FarmAId)).TenantId;
        var crop = new Crop { TenantId = tenantId, CreatedByUserId = seed.OwnerAId, Name = "Report crop", NormalizedName = "REPORT CROP", ScientificName = "Testus reportus" };
        var profile = new GrowthProfile { Crop = crop, TenantId = tenantId, CreatedByUserId = seed.OwnerAId, Name = "Report profile", NormalizedName = "REPORT PROFILE", IsDefault = true };
        var stage = new GrowthStage { GrowthProfile = profile, Name = "Vegetative", StageOrder = 1, DurationDays = 30 };
        var season = new PlantingSeason
        {
            ZoneId = seed.ZoneAId, Crop = crop, GrowthProfile = profile, CurrentGrowthStage = stage,
            Name = "Current report season", StartDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-10)),
            ExpectedEndDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(20)), Status = PlantingSeasonStatus.InProgress
        };
        db.AddRange(crop, profile, stage, season);
        await db.SaveChangesAsync();
        return season.Id;
    }

    private static ActuatorCommand Command(Guid tenantId, SeedData seed, Gateway gateway, Device device, DeviceActuator actuator, string key, ActuatorCommandStatus status, DateTime? acknowledgedAt) => new()
    {
        TenantId = tenantId, FarmId = seed.FarmAId, ZoneId = seed.ZoneAId,
        Gateway = gateway, Device = device, Actuator = actuator, TriggeredByUserId = seed.OwnerAId,
        IdempotencyKey = key, TriggerSource = CommandTriggerSource.Manual, Action = ActuatorCommandAction.TurnOn,
        DurationSeconds = 600, Status = status, QueuedAtUtc = DateTime.UtcNow.AddMinutes(-6),
        SentAtUtc = DateTime.UtcNow.AddMinutes(-5), AcknowledgedAtUtc = acknowledgedAt
    };

    private static async Task Login(HttpClient client, string email)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "ValidPassword1!" });
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<LoginPayload>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", payload!.AccessToken);
    }

    private static async Task<T> Read<T>(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private sealed record LoginPayload(string AccessToken);
}
