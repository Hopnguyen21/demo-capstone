using System.Diagnostics;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using Npgsql;
using Pgvector;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;
using SmartFarm.Api.HostedServices;
using SmartFarm.Application.Common.Interfaces;
using SmartFarm.Application.Features.Control;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;
using SmartFarm.Infrastructure.Persistence.Migrations;
using Xunit;
using Xunit.Abstractions;

namespace SmartFarm.Api.Tests;

public sealed class SeasonActivityPilotPostgresTests(ITestOutputHelper output)
{
    private const string ConnectionSetting = "SMARTFARM_PILOT_POSTGRES_CONNECTION";
    private const int BenchmarkRows = 8000;
    private const string ProbeHeader = "X-Season-Benchmark";

    private sealed record QuerySample(string Sql, NpgsqlParameter[] Parameters, double Milliseconds);

    private sealed class QueryProbe : DbCommandInterceptor
    {
        private readonly HttpContextAccessor accessor = new();
        private readonly ConcurrentDictionary<string, List<QuerySample>> requests = new();

        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (accessor.HttpContext?.Request.Headers[ProbeHeader].ToString() is { Length: > 0 } id)
            {
                var samples = requests.GetOrAdd(id, _ => []);
                var parameters = command.Parameters.Cast<NpgsqlParameter>().Select(p => p.Clone()).ToArray();
                samples.Add(new QuerySample(command.CommandText, parameters, eventData.Duration.TotalMilliseconds));
            }
            return ValueTask.FromResult(result);
        }

        public IReadOnlyList<QuerySample> Take(string id) => requests.TryRemove(id, out var samples) ? samples : [];
    }

    public sealed class LocalPostgresFactAttribute : FactAttribute
    {
        public LocalPostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionSetting)))
                Skip = $"Set {ConnectionSetting} to run against disposable PostgreSQL.";
        }
    }

    private static async Task ReplayFeedbackAsync(
        IServiceProvider services, int port, Guid commandId, DateTime started, DateTime stopped, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var before = await db.ActuatorCommandEvents.CountAsync(e => e.CommandId == commandId, ct);
        using var gateway = new MqttFactory().CreateMqttClient();
        var options = new MqttClientOptionsBuilder().WithClientId(SimulationMonitorState.DemoMqttClientId)
            .WithTcpServer("127.0.0.1", port).WithCleanSession().Build();
        await gateway.ConnectAsync(options, ct);
        foreach (var (state, time) in new[] { ("Running", started), ("Off", stopped), ("Off", stopped) })
        {
            var receipt = await gateway.PublishAsync(new MqttApplicationMessageBuilder()
                .WithTopic($"smartfarm/gateways/{SimulationMonitorState.DemoGatewayId}/actuator-feedback")
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                .WithPayload(JsonSerializer.Serialize(new
                {
                    commandId, deviceId = SimulationMonitorState.DemoDeviceId, status = "Acknowledged",
                    observedState = state, occurredAtUtc = time,
                })).Build(), ct);
            Assert.True(receipt.IsSuccess, receipt.ReasonCode.ToString());
        }
        Assert.Equal(before, await db.ActuatorCommandEvents.CountAsync(e => e.CommandId == commandId, ct));
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM season_activity_index WHERE kind = 'Run' AND source_id = {commandId}
            """).SingleAsync(ct));
    }

    private static async Task LoginAsync(HttpClient client, string email, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "LocalAuditOnly42!" }, ct);
        response.EnsureSuccessStatusCode();
        var auth = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
    }

    private static async Task VerifyInventoryAsync(
        HttpClient client, HttpClient farmer, IServiceProvider services, Fixture fixture, CancellationToken ct)
    {
        var farmPath = $"/api/v1/farms/{fixture.Farm}";
        using var created = await client.PostAsJsonAsync($"{farmPath}/inventory", new
        {
            name = "Pilot fertilizer", materialType = "Fertilizer", unit = "kg", initialQuantity = 1000,
        }, ct);
        created.EnsureSuccessStatusCode();
        var itemId = (await created.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct)).GetProperty("id").GetGuid();
        foreach (var taskId in new Guid?[] { fixture.Task, null })
        {
            using var issued = await client.PostAsJsonAsync($"{farmPath}/inventory/issues", new
            {
                inventoryItemId = itemId, zoneId = fixture.Zone, taskId, quantity = 2,
            }, ct);
            issued.EnsureSuccessStatusCode();
        }

        var material = await AssertApiParityAsync(client, fixture.Zone, fixture.Season, "Material", ct);
        var entries = material.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Equal(2, entries.Length);
        Assert.Contains(entries, row => row.GetProperty("kind").GetString() == "Issued" &&
            row.GetProperty("sourceId").GetGuid() == fixture.Task);
        Assert.Contains(entries, row => row.GetProperty("kind").GetString() == "IssuedToZone");
        Assert.Equal(4m, Assert.Single(material.GetProperty("materialUsage").EnumerateArray()).GetProperty("totalQuantity").GetDecimal());
        var fertilizing = await AssertApiParityAsync(client, fixture.Zone, fixture.Season, "Material", ct, taskType: "Fertilizing");
        Assert.Equal("Issued", Assert.Single(fertilizing.GetProperty("entries").EnumerateArray()).GetProperty("kind").GetString());
        var assigned = await AssertApiParityAsync(farmer, fixture.Zone, fixture.Season, "Material", ct);
        Assert.Equal("Issued", Assert.Single(assigned.GetProperty("entries").EnumerateArray()).GetProperty("kind").GetString());

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        Assert.Equal(2, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM season_activity_index
            WHERE zone_id = {fixture.Zone} AND kind IN ('Issued', 'IssuedToZone')
            """).SingleAsync(ct));
        var assignment = await db.FarmTaskAssignments.SingleAsync(x => x.FarmTaskId == fixture.Task, ct);
        assignment.Status = FarmTaskStatus.Cancelled;
        await db.SaveChangesAsync(ct);
        var unassigned = await AssertApiParityAsync(farmer, fixture.Zone, fixture.Season, "Material", ct);
        Assert.Empty(unassigned.GetProperty("entries").EnumerateArray());
    }

    private static string ActivityPath(Guid zone, Guid season, string category, bool pilot, int offset = 0,
        string? taskType = null, string? cursor = null, int limit = 30)
    {
        var route = pilot ? "activity-pilot" : "activity";
        var taskFilter = taskType is null ? "" : $"&taskType={taskType}";
        var paging = cursor is null ? $"offset={offset}" : $"cursor={Uri.EscapeDataString(cursor)}";
        return $"/api/v1/zones/{zone}/planting-seasons/{season}/{route}?category={category}&{paging}&limit={limit}{taskFilter}";
    }

    private static async Task<JsonElement> AssertApiParityAsync(
        HttpClient client, Guid zone, Guid season, string category, CancellationToken ct, int offset = 0, string? taskType = null)
    {
        var legacy = await client.GetStringAsync(ActivityPath(zone, season, category, false, offset, taskType), ct);
        using var response = await client.GetAsync(ActivityPath(zone, season, category, true, offset, taskType), ct);
        var pilot = await response.Content.ReadAsStringAsync(ct);
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {pilot}");
        Assert.Equal(legacy, pilot);
        using var document = JsonDocument.Parse(pilot);
        return document.RootElement.Clone();
    }

    private static Task<JsonElement> CursorPageAsync(HttpClient client, Fixture fixture, string cursor, int limit, CancellationToken ct) =>
        client.GetFromJsonAsync<JsonElement>(ActivityPath(fixture.Zone, fixture.Season, "Irrigation", true, cursor: cursor, limit: limit), ct);

    private static async Task<string> TraverseIrrigationAsync(HttpClient client, Fixture fixture, int deepOffset, CancellationToken ct)
    {
        const int batch = 100;
        var seen = new HashSet<Guid>();
        var pageToken = "start";
        var deepToken = "";
        for (var offset = 0; offset <= BenchmarkRows; offset += batch)
        {
            if (offset == deepOffset)
                deepToken = pageToken;
            var page = await CursorPageAsync(client, fixture, pageToken, batch, ct);
            foreach (var row in page.GetProperty("entries").EnumerateArray())
                Assert.True(seen.Add(row.GetProperty("id").GetGuid()), "Cursor returned a duplicate activity.");

            if (!page.GetProperty("hasMore").GetBoolean())
            {
                Assert.Equal(BenchmarkRows, offset);
                Assert.False(page.TryGetProperty("nextCursor", out _));
                Assert.Equal(BenchmarkRows + 4, seen.Count);
                Assert.NotEmpty(deepToken);
                return deepToken;
            }

            Assert.Equal(batch, page.GetProperty("entries").GetArrayLength());
            pageToken = page.GetProperty("nextCursor").GetString()!;
        }

        throw new InvalidOperationException("Expected to reach the end of the irrigation timeline.");
    }

    private static async Task VerifyCursorTiesAsync(HttpClient client, SmartFarmDbContext db, Fixture fixture, Guid scheduleId, CancellationToken ct)
    {
        // Move existing fixture records after the benchmark to test ties without changing its input data.
        var time = DateTime.UtcNow.AddMinutes(1);
        var runKeys = new[] { "pilot-run-3999", "pilot-run-4000", "pilot-run-4001", "pilot-run-4002" };
        var runIds = await db.ActuatorCommands.Where(x => runKeys.Contains(x.IdempotencyKey)).Select(x => x.Id).ToListAsync(ct);
        Assert.Equal(4, await db.ActuatorCommands.Where(x => runKeys.Contains(x.IdempotencyKey))
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.ScheduledAtUtc, time), ct));
        Assert.Equal(4, await db.SeasonActivityIndexes.Where(x => x.Kind == SeasonActivityKinds.Run && runIds.Contains(x.SourceId))
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.OccurredAtUtc, time), ct));
        Assert.Equal(1, await db.ControlSchedules.Where(x => x.Id == scheduleId)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.CreatedAtUtc, time), ct));
        Assert.Equal(1, await db.SeasonActivityIndexes.Where(x => x.Kind == SeasonActivityKinds.Schedule && x.SourceId == scheduleId)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.OccurredAtUtc, time), ct));
        Assert.Equal(1, await db.SeasonActivityIndexes.Where(x => x.Kind == SeasonActivityKinds.ScheduleEvent && x.ScheduleId == scheduleId)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.OccurredAtUtc, time), ct));

        var expected = await client.GetFromJsonAsync<JsonElement>(
            ActivityPath(fixture.Zone, fixture.Season, "Irrigation", false, limit: 7), ct);
        var entries = expected.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Single(entries.Take(6).Select(x => x.GetProperty("occurredAtUtc").GetString()).Distinct());
        Assert.Equal(3, entries.Take(6).Select(x => x.GetProperty("kind").GetString()).Distinct().Count());
        var cursor = "start";
        foreach (var row in entries)
        {
            var actual = await CursorPageAsync(client, fixture, cursor, 1, ct);
            Assert.Equal(row.GetRawText(), Assert.Single(actual.GetProperty("entries").EnumerateArray()).GetRawText());
            cursor = actual.GetProperty("nextCursor").GetString()!;
        }
    }

    private async Task MeasureAsync(HttpClient client, SmartFarmDbContext schema, QueryProbe probe,
        Guid zone, Guid season, int offset, string cursor, CancellationToken ct)
    {
        const int samples = 120;
        const int warmup = 16;
        var paths = new[]
        {
            (Name: "legacy-offset", Path: ActivityPath(zone, season, "Irrigation", false, offset)),
            (Name: "pilot-offset", Path: ActivityPath(zone, season, "Irrigation", true, offset)),
            (Name: "pilot-cursor", Path: ActivityPath(zone, season, "Irrigation", true, cursor: cursor)),
        };
        var timings = paths.Select(_ => new double[samples]).ToArray();
        var sqlTimings = paths.Select(_ => new double[samples]).ToArray();
        var plans = new List<(int Route, QuerySample Query)>();
        var roundTrips = new int[paths.Length];
        for (var sample = -warmup; sample < samples; sample++)
        {
            for (var position = 0; position < paths.Length; position++)
            {
                var index = (sample + warmup + position) % paths.Length;
                var id = $"irrigation-{offset}-{sample}-{index}";
                using var request = new HttpRequestMessage(HttpMethod.Get, paths[index].Path);
                request.Headers.Add(ProbeHeader, id);
                var clock = Stopwatch.StartNew();
                using var response = await client.SendAsync(request, ct);
                response.EnsureSuccessStatusCode();
                var elapsed = clock.Elapsed.TotalMilliseconds;
                var queries = probe.Take(id);
                Assert.NotEmpty(queries);
                if (sample < 0) continue;
                timings[index][sample] = elapsed;
                sqlTimings[index][sample] = queries.Sum(q => q.Milliseconds);
                if (sample != 0) continue;
                roundTrips[index] = queries.Count;
                plans.AddRange(queries.Where(q => q.Sql.Contains("OFFSET") || q.Sql.Contains("season_activity_index")).Select(q => (index, q)));
            }
        }
        for (var index = 0; index < paths.Length; index++)
        {
            Array.Sort(timings[index]);
            Array.Sort(sqlTimings[index]);
            var median = samples / 2 - 1;
            var p95 = (int)Math.Ceiling(samples * 0.95) - 1;
            output.WriteLine(FormattableString.Invariant(
                $"Irrigation position={offset}, n={samples}, route={paths[index].Name}: HTTP p50/p95 {timings[index][median]:F3}/{timings[index][p95]:F3} ms; database command p50/p95 {sqlTimings[index][median]:F3}/{sqlTimings[index][p95]:F3} ms; commands={roundTrips[index]}"));
        }

        await schema.Database.OpenConnectionAsync(ct);
        try
        {
            foreach (var (route, query) in plans)
            {
                await using var explain = (NpgsqlCommand)schema.Database.GetDbConnection().CreateCommand();
                explain.CommandText = "EXPLAIN (ANALYZE, BUFFERS) " + query.Sql;
                explain.Parameters.AddRange(query.Parameters);
                await using var reader = await explain.ExecuteReaderAsync(ct);
                output.WriteLine($"Irrigation position={offset}, route={paths[route].Name} PostgreSQL plan");
                while (await reader.ReadAsync(ct))
                    output.WriteLine(reader.GetString(0));
            }
        }
        finally
        {
            await schema.Database.CloseConnectionAsync();
        }
    }

    private static async Task SeedBenchmarkRowsAsync(SmartFarmDbContext db, ActuatorCommand confirmed, Fixture fixture, CancellationToken ct)
    {
        var issue = await db.InventoryTransactions.FirstAsync(x => x.FarmTaskId == fixture.Task, ct);
        var benchmarkIssueTime = DateTime.UtcNow.AddHours(-1);
        Assert.Equal(BenchmarkRows, await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH inserted AS (
                INSERT INTO actuator_commands (id, created_at_utc, tenant_id, farm_id, zone_id, device_id, actuator_id, gateway_id,
                    schedule_id, idempotency_key, trigger_source, action, status, duration_seconds, queued_at_utc,
                    scheduled_at_utc, ack_deadline_at_utc, execution_ends_at_utc, confirmed_started_at_utc, confirmed_stopped_at_utc)
                SELECT gen_random_uuid(), occurred, {confirmed.TenantId}, {confirmed.FarmId}, {confirmed.ZoneId}, {confirmed.DeviceId},
                    {confirmed.ActuatorId}, {confirmed.GatewayId}, {confirmed.ScheduleId}, 'pilot-run-' || i,
                    'Schedule', 'TurnOn', 'Acknowledged', 3, occurred, occurred, occurred + interval '30 seconds',
                    occurred + interval '3 seconds', occurred, occurred + interval '3 seconds'
                FROM generate_series(1, {BenchmarkRows}) i
                CROSS JOIN LATERAL (SELECT {benchmarkIssueTime} - i * interval '1 second' AS occurred) t
                RETURNING id, scheduled_at_utc, tenant_id, zone_id, actuator_id, schedule_id
            )
            INSERT INTO season_activity_index (kind, source_id, scope_id, occurred_at_utc, tenant_id, zone_id, actuator_id, schedule_id, actor_user_id)
            SELECT 'Run', id, {fixture.Season}, scheduled_at_utc, tenant_id, zone_id, actuator_id, schedule_id, NULL
            FROM inserted
            """, ct));
        Assert.Equal(BenchmarkRows * 4, await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO inventory_transactions ("Id", tenant_id, farm_id, zone_id, inventory_item_id, farm_task_id, actor_user_id,
                movement_type, quantity, balance_after, created_at_utc, notes)
            SELECT gen_random_uuid(), {issue.TenantId}, {issue.FarmId}, {fixture.Zone}, {issue.InventoryItemId},
                CASE WHEN i <= {BenchmarkRows} AND i % 2 = 0 THEN {fixture.Task} ELSE NULL END,
                {issue.ActorUserId}, 'Issue', 1, 500,
                {benchmarkIssueTime} - i * interval '1 second' -
                    CASE WHEN i <= {BenchmarkRows} THEN interval '0' ELSE interval '30 days' END,
                'Synthetic benchmark issue'
            FROM generate_series(1, {BenchmarkRows * 4}) i
            """, ct));
    }

    [LocalPostgresFact]
    public async Task Season_index_matches_legacy_api_under_mqtt_replay_inventory_and_season_rollover()
    {
        var configured = Environment.GetEnvironmentVariable(ConnectionSetting)!;
        var connection = new NpgsqlConnectionStringBuilder(configured)
        {
            Host = "127.0.0.1", Database = $"smartfarm_season_pilot_{Guid.NewGuid():N}", IncludeErrorDetail = false
        };
        var probe = new QueryProbe();
        void Configure(DbContextOptionsBuilder options) => options.UseNpgsql(connection.ConnectionString, postgres => postgres.UseNetTopologySuite())
            .AddInterceptors(probe)
            .ReplaceService<IModelCustomizer, AuditModelCustomizer>();
        var schemaOptions = new DbContextOptionsBuilder<SmartFarmDbContext>();
        Configure(schemaOptions);
        await using var schema = new SmartFarmDbContext(schemaOptions.Options);
        Assert.True(await schema.Database.EnsureCreatedAsync());
        try
        {
            await RunMigrationAsync(schema, up: true);
            await TestFlowAsync(Configure, schema, probe);
        }
        finally
        {
            await schema.Database.EnsureDeletedAsync();
        }
    }

    private static async Task RunMigrationAsync(SmartFarmDbContext db, bool up)
    {
        if (up)
        {
            await db.Database.ExecuteSqlRawAsync("""
                DROP VIEW IF EXISTS season_activity_index_source;
                CREATE VIEW season_activity_index_source AS
                    SELECT CASE WHEN farm_task_id IS NULL THEN 'IssuedToZone'::text ELSE 'Issued'::text END AS kind,
                           "Id" AS source_id, COALESCE(farm_task_id, zone_id) AS scope_id, created_at_utc AS occurred_at_utc,
                           tenant_id, zone_id, NULL::uuid AS actuator_id, NULL::uuid AS schedule_id, actor_user_id,
                           NULL::character varying(40) AS event_type, NULL::character varying(4000) AS detail, NULL::numeric(18,2) AS quantity
                    FROM inventory_transactions
                    WHERE movement_type = 'Issue' AND zone_id IS NOT NULL
                    UNION ALL
                    SELECT 'TaskEvent', h."Id", tl.scope_id, h.created_at_utc,
                           t.tenant_id, t.zone_id, NULL, NULL, h.subject_farmer_id,
                           NULL, NULL, NULL
                    FROM farm_task_history h
                    JOIN farm_tasks t ON t."Id" = h.farm_task_id
                    JOIN season_activity_index tl ON tl.kind = 'TaskLink' AND tl.source_id = t."Id"
                    UNION ALL
                    SELECT 'AlertEvent', e.id, a.planting_season_id, e.created_at_utc,
                           a.tenant_id, a.zone_id, NULL, NULL, e.actor_user_id,
                           NULL, NULL, NULL
                    FROM alert_history_events e
                    JOIN alerts a ON a.id = e.alert_id
                    WHERE a.planting_season_id IS NOT NULL
                    UNION ALL
                    SELECT 'SeasonStarted', ps.id, ps.id, COALESCE(ps.activated_at_utc, ps.created_at_utc),
                           NULL, ps.zone_id, NULL, NULL, NULL,
                           NULL, NULL, NULL
                    FROM planting_seasons ps
                    WHERE ps.status IN ('InProgress', 'Completed') OR ps.activated_at_utc IS NOT NULL
                    UNION ALL
                    SELECT 'SeasonClosed', ps.id, ps.id, ps.closed_at_utc,
                           NULL, ps.zone_id, NULL, NULL, NULL,
                           NULL, NULL, NULL
                    FROM planting_seasons ps
                    WHERE ps.closed_at_utc IS NOT NULL
                    UNION ALL
                    SELECT 'StageChanged', st.id, st.planting_season_id, st.created_at_utc,
                           NULL, NULL, NULL, NULL, st.changed_by_user_id,
                           NULL, NULL, NULL
                    FROM season_stage_transitions st;

                CREATE OR REPLACE FUNCTION sync_season_activity_index() RETURNS trigger
                LANGUAGE plpgsql AS $$
                DECLARE
                    kinds text[] := string_to_array(TG_ARGV[0], ',');
                    id_column text := COALESCE(TG_ARGV[1], 'id');
                BEGIN
                    IF TG_OP <> 'INSERT' THEN
                        DELETE FROM season_activity_index
                        WHERE kind = ANY(kinds) AND source_id = (to_jsonb(OLD) ->> id_column)::uuid;
                    END IF;
                    IF TG_OP <> 'DELETE' THEN
                        INSERT INTO season_activity_index
                        SELECT * FROM season_activity_index_source
                        WHERE kind = ANY(kinds) AND source_id = (to_jsonb(NEW) ->> id_column)::uuid
                        ON CONFLICT DO NOTHING;
                    END IF;
                    RETURN NULL;
                END;
                $$;

                DROP TRIGGER IF EXISTS season_activity_index_sync ON inventory_transactions;
                CREATE TRIGGER season_activity_index_sync
                    AFTER INSERT OR DELETE OR UPDATE OF movement_type, farm_task_id, zone_id, tenant_id, actor_user_id, created_at_utc
                    ON inventory_transactions
                    FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('Issued,IssuedToZone', 'Id');

                DROP TRIGGER IF EXISTS season_activity_index_sync ON farm_task_history;
                CREATE TRIGGER season_activity_index_sync
                    AFTER INSERT OR DELETE OR UPDATE OF farm_task_id, created_at_utc, subject_farmer_id
                    ON farm_task_history
                    FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('TaskEvent', 'Id');

                DROP TRIGGER IF EXISTS season_activity_index_sync ON alert_history_events;
                CREATE TRIGGER season_activity_index_sync
                    AFTER INSERT OR DELETE OR UPDATE OF alert_id, created_at_utc, actor_user_id
                    ON alert_history_events
                    FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('AlertEvent');

                DROP TRIGGER IF EXISTS season_activity_index_sync ON planting_seasons;
                CREATE TRIGGER season_activity_index_sync
                    AFTER INSERT OR DELETE OR UPDATE OF status, activated_at_utc, closed_at_utc, created_at_utc, zone_id
                    ON planting_seasons
                    FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('SeasonStarted,SeasonClosed');

                DROP TRIGGER IF EXISTS season_activity_index_sync ON season_stage_transitions;
                CREATE TRIGGER season_activity_index_sync
                    AFTER INSERT OR DELETE OR UPDATE OF planting_season_id, created_at_utc, changed_by_user_id
                    ON season_stage_transitions
                    FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('StageChanged');

                INSERT INTO season_activity_index SELECT * FROM season_activity_index_source ON CONFLICT DO NOTHING;
                """);
        }
        else
        {
            await db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS season_activity_index_sync ON season_stage_transitions;
                DROP TRIGGER IF EXISTS season_activity_index_sync ON planting_seasons;
                DROP TRIGGER IF EXISTS season_activity_index_sync ON alert_history_events;
                DROP TRIGGER IF EXISTS season_activity_index_sync ON farm_task_history;
                DROP TRIGGER IF EXISTS season_activity_index_sync ON inventory_transactions;
                DROP FUNCTION IF EXISTS sync_season_activity_index();
                DROP VIEW IF EXISTS season_activity_index_source;
                """);
        }
    }

    private async Task TestFlowAsync(Action<DbContextOptionsBuilder> configure, SmartFarmDbContext schema, QueryProbe probe)
    {
        using var template = new TestApplicationFactory();
        template.RainProvider.Probability = 5;
        using var portSelection = new TcpListener(IPAddress.Loopback, 0);
        portSelection.Start();
        var port = ((IPEndPoint)portSelection.LocalEndpoint).Port;
        portSelection.Stop();
        using var factory = template.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Mqtt:Enabled"] = "true",
                ["Mqtt:ListenAddress"] = "127.0.0.1",
                ["Mqtt:Port"] = port.ToString(),
                ["SimulatedIot:Enabled"] = "true",
                [SimulationMonitorState.MqttGatewaySetting] = "true"
            }));
            builder.ConfigureServices(services =>
            {
                services.AddHttpContextAccessor();
                services.RemoveAll<DbContextOptions<SmartFarmDbContext>>();
                services.RemoveAll<SmartFarmDbContext>();
                services.AddDbContext<SmartFarmDbContext>(configure);
                services.RemoveAll<IActuatorCommandTransport>();
                services.AddSingleton<IActuatorCommandTransport>(sp => sp.GetRequiredService<MqttBrokerHost>());
            });
        });

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = timeout.Token;
        using var client = factory.CreateClient();
        var fixture = await SeedAsync(factory.Services, ct);
        using var simulation = new SimulatedMqttGatewayWorker(
            new HostingEnvironment { EnvironmentName = Environments.Development },
            factory.Services.GetRequiredService<IConfiguration>(),
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            factory.Services.GetRequiredService<SimulationMonitorState>(),
            factory.Services.GetRequiredService<ILogger<SimulatedMqttGatewayWorker>>());
        await simulation.StartAsync(ct);
        try
        {
            var monitor = factory.Services.GetRequiredService<SimulationMonitorState>();
            await WaitForAsync(() => Task.FromResult(monitor.MqttGatewayReady), ct);
            await LoginAsync(client, "mqtt-audit@example.test", ct);
            using var farmer = factory.CreateClient();
            await LoginAsync(farmer, "pilot-farmer@example.test", ct);
            await VerifyInventoryAsync(client, farmer, factory.Services, fixture, ct);
            using var outsider = factory.CreateClient();
            await LoginAsync(outsider, "pilot-outsider@example.test", ct);
            using var foreign = await outsider.GetAsync(ActivityPath(fixture.Zone, fixture.Season, "Irrigation", pilot: true), ct);
            using var wrongZone = await client.GetAsync(ActivityPath(fixture.OtherZone, fixture.Season, "Material", pilot: true), ct);
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, wrongZone.StatusCode);
            using var invalidCategory = await client.GetAsync(ActivityPath(fixture.Zone, fixture.Season, "Control", pilot: true), ct);
            Assert.Equal(HttpStatusCode.BadRequest, invalidCategory.StatusCode);

            // Tạo công việc thật qua API để kiểm chứng thứ tự lưu TaskLink -> farm_task_history trigger sinh TaskEvent trên PostgreSQL.
            Guid pilotFarmerId;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
                pilotFarmerId = await db.AppUsers.Where(x => x.Email == "pilot-farmer@example.test").Select(x => x.Id).SingleAsync(ct);
            }
            using var createdTaskResponse = await client.PostAsJsonAsync($"/api/v1/farms/{fixture.Farm}/tasks", new
            {
                zoneId = fixture.Zone,
                plantingSeasonId = fixture.Season,
                title = "PostgreSQL trigger order audit task",
                taskType = "Fertilizing",
                dueAtUtc = DateTime.UtcNow.AddDays(2),
                farmerIds = new[] { pilotFarmerId },
            }, ct);
            createdTaskResponse.EnsureSuccessStatusCode();
            var createdTaskId = (await createdTaskResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct)).GetProperty("id").GetGuid();
            var taskActivity = await AssertApiParityAsync(client, fixture.Zone, fixture.Season, "Task", ct);
            var createdTaskEntries = taskActivity.GetProperty("entries").EnumerateArray()
                .Where(row => row.GetProperty("sourceId").GetGuid() == createdTaskId)
                .Select(row => row.GetProperty("kind").GetString())
                .ToList();
            Assert.Contains("Created", createdTaskEntries);
            Assert.Contains("AssigneeAdded", createdTaskEntries);

            foreach (var expandedCategory in new[] { "Alert", "Harvest", "Growth", "IrrigationPlan" })
                await AssertApiParityAsync(client, fixture.Zone, fixture.Season, expandedCategory, ct);

            var oldSchedule = await CreateScheduleAsync(client, fixture, fixture.Season, "Old season MQTT audit", "20 6 * * *", ct);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
                (await db.ControlSchedules.SingleAsync(x => x.Id == oldSchedule, ct)).NextRunAtUtc = DateTime.UtcNow.AddSeconds(-1);
                await db.SaveChangesAsync(ct);
            }

            await WaitForAsync(async () =>
                (await HistoryAsync(client, fixture.Zone, fixture.Season, ct)).Any(row =>
                    row.GetProperty("confirmedStartedAtUtc").ValueKind == JsonValueKind.String &&
                    row.GetProperty("confirmedStoppedAtUtc").ValueKind == JsonValueKind.String), ct);

            var run = Assert.Single(await HistoryAsync(client, fixture.Zone, fixture.Season, ct));
            var commandId = run.GetProperty("commandId").GetGuid();
            var started = run.GetProperty("confirmedStartedAtUtc").GetDateTime();
            var stopped = run.GetProperty("confirmedStoppedAtUtc").GetDateTime();
            Assert.True(stopped > started);
            output.WriteLine($"Simulated MQTT: started {started:O}, stopped {stopped:O}, duration {(stopped - started).TotalSeconds:F2}s");
            await simulation.StopAsync(ct);
            await ReplayFeedbackAsync(factory.Services, port, commandId, started, stopped, ct);
            output.WriteLine("Replayed Running once and Off twice at QoS 1. Event count and indexed run count remained unchanged.");
            using var archived = await client.DeleteAsync($"/api/v1/zones/{fixture.Zone}/schedules/{oldSchedule}", ct);
            archived.EnsureSuccessStatusCode();
            var oldActivity = await AssertApiParityAsync(client, fixture.Zone, fixture.Season, "Irrigation", ct);
            var irrigation = oldActivity.GetProperty("entries").EnumerateArray().ToLookup(x => x.GetProperty("kind").GetString());
            Assert.Equal(oldSchedule, Assert.Single(irrigation["Schedule"]).GetProperty("sourceId").GetGuid());
            Assert.Equal(oldSchedule, Assert.Single(irrigation["ScheduleArchived"]).GetProperty("sourceId").GetGuid());
            var matchingRun = Assert.Single(irrigation["Run"]);
            Assert.Equal(commandId, matchingRun.GetProperty("id").GetGuid());
            Assert.Equal(started, matchingRun.GetProperty("confirmedStartedAtUtc").GetDateTime());
            Assert.Equal(stopped, matchingRun.GetProperty("confirmedStoppedAtUtc").GetDateTime());
            var firstCursorPage = await CursorPageAsync(client, fixture, "start", 1, ct);
            var priorSeasonCursor = firstCursorPage.GetProperty("nextCursor").GetString()!;

            var zoneSchedule = await CreateScheduleAsync(client, fixture, null, "Zone MQTT audit", "20 8 * * *", ct);
            Guid newSeason;
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
                var old = await db.PlantingSeasons.SingleAsync(x => x.Id == fixture.Season, ct);
                old.Status = PlantingSeasonStatus.Completed;
                old.ActualEndDate = DateOnly.FromDateTime(DateTime.UtcNow);
                old.ClosedAtUtc = DateTime.UtcNow;
                var next = new PlantingSeason
                {
                    ZoneId = old.ZoneId, CropId = old.CropId, GrowthProfileId = old.GrowthProfileId,
                    CurrentGrowthStageId = old.CurrentGrowthStageId, Name = "Next synthetic season",
                    StartDate = old.ActualEndDate.Value, ExpectedEndDate = old.ActualEndDate.Value.AddDays(30), ActivatedAtUtc = DateTime.UtcNow
                };
                db.Add(next);
                newSeason = next.Id;
                (await db.ControlSchedules.SingleAsync(x => x.Id == zoneSchedule, ct)).NextRunAtUtc = DateTime.UtcNow.AddMinutes(-3);
                await db.SaveChangesAsync(ct);
            }

            await WaitForAsync(async () =>
            {
                await using var scope = factory.Services.CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().ActuatorCommands
                    .AnyAsync(x => x.ScheduleId == zoneSchedule && x.ErrorCode == "SCHEDULE_MISSED", ct);
            }, ct);

            await using var evidence = factory.Services.CreateAsyncScope();
            var evidenceDb = evidence.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var confirmed = await evidenceDb.ActuatorCommands.Include(x => x.Events).SingleAsync(x => x.Id == commandId, ct);
            Assert.Contains(confirmed.Events, e => e.EventKind == CommandEventKind.Published && e.Detail!.StartsWith("MQTT: "));
            Assert.Contains(confirmed.Events, e => e.EventKind == CommandEventKind.Feedback && e.ObservedState == "Running");
            Assert.Contains(confirmed.Events, e => e.EventKind == CommandEventKind.Feedback && e.ObservedState == "Off");
            var missed = await evidenceDb.ActuatorCommands.Include(x => x.Events).SingleAsync(x => x.ScheduleId == zoneSchedule, ct);
            Assert.Equal(ActuatorCommandStatus.Cancelled, missed.Status);
            Assert.False(await evidenceDb.SeasonActivityIndexes.AnyAsync(x => x.Kind == SeasonActivityKinds.Run && x.SourceId == missed.Id, ct));
            Assert.Null(missed.ConfirmedStartedAtUtc);
            Assert.Null(missed.ConfirmedStoppedAtUtc);
            Assert.DoesNotContain(missed.Events, e => e.EventKind == CommandEventKind.Published);
            Assert.Empty(await HistoryAsync(client, fixture.Zone, newSeason, ct));
            Assert.Equal(commandId, Assert.Single(await HistoryAsync(client, fixture.Zone, fixture.Season, ct)).GetProperty("commandId").GetGuid());
            var nextActivity = await AssertApiParityAsync(client, fixture.Zone, newSeason, "Irrigation", ct);
            Assert.DoesNotContain(nextActivity.GetProperty("entries").EnumerateArray(), row => row.GetProperty("kind").GetString() == "Run");
            var nextByCursor = await CursorPageAsync(client, fixture with { Season = newSeason }, "start", 30, ct);
            Assert.Equal(nextActivity.GetProperty("entries").GetRawText(), nextByCursor.GetProperty("entries").GetRawText());
            foreach (var invalidPath in new[]
            {
                ActivityPath(fixture.Zone, newSeason, "Irrigation", true, cursor: priorSeasonCursor),
                ActivityPath(fixture.Zone, fixture.Season, "Irrigation", true, cursor: "not-a-cursor!"),
                ActivityPath(fixture.Zone, fixture.Season, "Irrigation", true, cursor: "start") + "&offset=1",
                ActivityPath(fixture.Zone, fixture.Season, "Material", true, cursor: "start"),
            })
            {
                using var invalid = await client.GetAsync(invalidPath, ct);
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            }
            var nextMaterials = await AssertApiParityAsync(client, fixture.Zone, newSeason, "Material", ct);
            Assert.Empty(nextMaterials.GetProperty("entries").EnumerateArray());
            output.WriteLine("Missed zone occurrence: cancelled, no season, no MQTT publish, absent from the new season history.");

            await RunMigrationAsync(schema, up: false);
            // Legacy remains usable during a rollback.
            using var afterRollback = await client.GetAsync(ActivityPath(fixture.Zone, fixture.Season, "Irrigation", pilot: false), ct);
            afterRollback.EnsureSuccessStatusCode();
            await SeedBenchmarkRowsAsync(evidenceDb, confirmed, fixture, ct);
            await RunMigrationAsync(schema, up: true);
            await schema.Database.ExecuteSqlRawAsync("ANALYZE", ct);
            output.WriteLine($"Benchmark seeded {BenchmarkRows} irrigation runs, {BenchmarkRows} in-season issues, and {BenchmarkRows * 3} historical issues for this zone.");
            var benchmarkMaterial = await AssertApiParityAsync(client, fixture.Zone, fixture.Season, "Material", ct);
            Assert.Equal(BenchmarkRows + 2, Assert.Single(benchmarkMaterial.GetProperty("materialUsage").EnumerateArray()).GetProperty("issueCount").GetInt32());
            var deepOffset = BenchmarkRows / 2;
            var deepCursor = await TraverseIrrigationAsync(client, fixture, deepOffset, ct);
            foreach (var (offset, cursor) in new[] { (0, "start"), (deepOffset, deepCursor) })
            {
                var expected = await AssertApiParityAsync(client, fixture.Zone, fixture.Season, "Irrigation", ct, offset);
                var page = await CursorPageAsync(client, fixture, cursor, 30, ct);
                Assert.Equal(expected.GetProperty("entries").GetRawText(), page.GetProperty("entries").GetRawText());
                Assert.Equal(expected.GetProperty("hasMore").GetBoolean(), page.GetProperty("hasMore").GetBoolean());
                await MeasureAsync(client, schema, probe, fixture.Zone, fixture.Season, offset, cursor, ct);
            }
            await VerifyCursorTiesAsync(client, evidenceDb, fixture, oldSchedule, ct);
            output.WriteLine("Cursor traversed 8,004 activities without duplicates and matched offset pages, including timestamp and kind ties.");
        }
        finally
        {
            await simulation.StopAsync(CancellationToken.None);
        }
    }

    private static async Task<Fixture> SeedAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var tenant = new Tenant { CompanyName = "MQTT Audit", Subdomain = "mqtt-audit" };
        var farm = new Farm { Tenant = tenant, Name = "Synthetic Farm", TotalAreaM2 = 100 };
        var field = new Field { Farm = farm, Name = "Synthetic Field", AreaM2 = 50, AvailableAreaM2 = 25 };
        var zone = new Zone { Field = field, Name = "Synthetic Zone", AreaM2 = 25, ZoneType = "Greenhouse" };
        var otherZone = new Zone { Field = field, Name = "Other Synthetic Zone", AreaM2 = 5, ZoneType = "Greenhouse" };
        var owner = new AppUser { Tenant = tenant, Email = "mqtt-audit@example.test", NormalizedEmail = "MQTT-AUDIT@EXAMPLE.TEST", FullName = "MQTT Audit Owner", Role = UserRole.FarmOwner };
        owner.PasswordHash = new PasswordHasher<AppUser>().HashPassword(owner, "LocalAuditOnly42!");
        var outsider = new AppUser
        {
            Tenant = new Tenant { CompanyName = "Outside Pilot", Subdomain = "outside-pilot" },
            Email = "pilot-outsider@example.test", NormalizedEmail = "PILOT-OUTSIDER@EXAMPLE.TEST",
            FullName = "Outside Pilot", Role = UserRole.FarmOwner,
        };
        outsider.PasswordHash = new PasswordHasher<AppUser>().HashPassword(outsider, "LocalAuditOnly42!");
        var farmer = new AppUser
        {
            Tenant = tenant, Farm = farm, Role = UserRole.Farmer, FullName = "Pilot Farmer",
            Email = "pilot-farmer@example.test", NormalizedEmail = "PILOT-FARMER@EXAMPLE.TEST",
        };
        farmer.PasswordHash = new PasswordHasher<AppUser>().HashPassword(farmer, "LocalAuditOnly42!");
        farmer.ZoneAccesses.Add(new UserZoneAccess { Zone = zone });
        var crop = new Crop { Name = "Synthetic greens", NormalizedName = "SYNTHETIC GREENS", IsSystemDefined = true };
        var profile = new GrowthProfile { Crop = crop, Name = "Synthetic profile", NormalizedName = "SYNTHETIC PROFILE", IsSystemDefined = true };
        var stage = new GrowthStage { GrowthProfile = profile, Name = "Synthetic stage", StageOrder = 1, DurationDays = 30 };
        var now = DateTime.UtcNow;
        var season = new PlantingSeason
        {
            Zone = zone, Crop = crop, GrowthProfile = profile, CurrentGrowthStage = stage, Name = "Old synthetic season",
            StartDate = DateOnly.FromDateTime(now.AddDays(-5)), ExpectedEndDate = DateOnly.FromDateTime(now.AddDays(25)), ActivatedAtUtc = now.AddDays(-5)
        };
        db.AddRange(owner, outsider, farmer, season, otherZone);
        await db.SaveChangesAsync(ct);
        var deployment = new DeploymentRequest
        {
            TenantId = tenant.Id, FarmId = farm.Id, ZoneId = zone.Id, PlantingSeasonId = season.Id, OwnerUserId = owner.Id,
            Status = DeploymentRequestStatus.Completed, RequiredParametersCsv = "SoilMoisture"
        };
        var gateway = new Gateway
        {
            Id = SimulationMonitorState.DemoGatewayId, FarmId = farm.Id, DeploymentRequest = deployment,
            MqttClientId = SimulationMonitorState.DemoMqttClientId, ClientCertificateFingerprint = new string('A', 64),
            MacAddress = "02:00:00:00:00:01", FrequencyBand = "433MHz", FirmwareVersion = "audit", GatewaySerial = "AUDIT-GW",
            Status = GatewayStatus.Online, LastSeenAtUtc = now
        };
        var node = new Device
        {
            Id = SimulationMonitorState.DemoDeviceId, Gateway = gateway, DeploymentRequest = deployment,
            FarmId = farm.Id, ZoneId = zone.Id, HardwareAddress = "AUDIT-NODE", DeviceType = DeviceType.ActuatorNode,
            Status = DeviceStatus.Online, LastSeenAtUtc = now
        };
        var pump = new DeviceActuator { Device = node, ActuatorType = "WaterPump", RelayChannel = 1, MaxDurationMinutes = 30 };
        var task = new FarmTask
        {
            TenantId = tenant.Id, FarmId = farm.Id, ZoneId = zone.Id,
            Title = "Pilot fertilizing", TaskType = FarmTaskType.Fertilizing, CreatedByOwnerId = owner.Id, DueAtUtc = now.AddDays(1),
        };
        task.Assignments.Add(new FarmTaskAssignment { Farmer = farmer, AssignedByOwnerId = owner.Id, AssignedAtUtc = now });
        db.AddRange(pump, task);
        db.SeasonActivityIndexes.Add(new SeasonActivityIndex
        {
            Kind = SeasonActivityKinds.TaskLink, SourceId = task.Id, ScopeId = season.Id,
            OccurredAtUtc = now, TenantId = tenant.Id, ZoneId = zone.Id, ActorUserId = owner.Id
        });
        await db.SaveChangesAsync(ct);
        db.AddRange(
            new DeviceConnectionTest { DeviceId = node.Id, DeploymentRequestId = deployment.Id, TechnicianUserId = owner.Id, Succeeded = true, ObservedAtUtc = now },
            new TelemetryReading { TenantId = tenant.Id, FarmId = farm.Id, ZoneId = zone.Id, DeviceId = node.Id, GatewayId = gateway.Id,
                MessageId = "audit-reading", ParameterCode = EnvironmentalParameterCode.SoilMoisture, Value = 40, Unit = "%", CapturedAtUtc = now, ReceivedAtUtc = now });
        await db.SaveChangesAsync(ct);
        return new Fixture(farm.Id, zone.Id, otherZone.Id, season.Id, pump.Id, task.Id);
    }

    private static async Task<Guid> CreateScheduleAsync(HttpClient client, Fixture fixture, Guid? season, string name, string cron, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync($"/api/v1/zones/{fixture.Zone}/schedules", new
        {
            name, actuatorId = fixture.Pump, cronExpression = cron, durationSeconds = 3, enableRainDelay = true,
            rainThresholdPercent = 50, plantingSeasonId = season
        }, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct)).GetProperty("scheduleId").GetGuid();
    }

    private static async Task<JsonElement[]> HistoryAsync(HttpClient client, Guid zone, Guid season, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var from = Uri.EscapeDataString(now.AddHours(-1).ToString("O"));
        var to = Uri.EscapeDataString(now.AddHours(1).ToString("O"));
        var data = await client.GetFromJsonAsync<JsonElement>($"/api/v1/zones/{zone}/planting-seasons/{season}/irrigation-history?fromUtc={from}&toUtc={to}", ct);
        return data.GetProperty("runs").EnumerateArray().ToArray();
    }

    private static async Task WaitForAsync(Func<Task<bool>> ready, CancellationToken ct)
    {
        while (!await ready()) await Task.Delay(400, ct);
    }

    private sealed record Fixture(Guid Farm, Guid Zone, Guid OtherZone, Guid Season, Guid Pump, Guid Task);

    private sealed class AuditModelCustomizer(ModelCustomizerDependencies dependencies) : ModelCustomizer(dependencies)
    {
        public override void Customize(ModelBuilder modelBuilder, DbContext context)
        {
            base.Customize(modelBuilder, context);
            // This local PostgreSQL installation lacks pgvector. The fixture has no knowledge chunks.
            modelBuilder.Model.RemoveAnnotation("Npgsql:PostgresExtension:vector");
            modelBuilder.Entity<AgricultureKnowledgeChunk>().Property(chunk => chunk.Embedding)
                .HasConversion(vector => vector!.ToString(), _ => new Vector(Array.Empty<float>()))
                .HasColumnType("text");
        }
    }
}

