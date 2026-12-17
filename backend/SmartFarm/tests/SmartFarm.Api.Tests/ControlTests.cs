using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartFarm.Application.Common.Interfaces;
using SmartFarm.Application.Features.Control;
using SmartFarm.Application.Features.CropGrowth;
using SmartFarm.Application.Features.TelemetryAlerts;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;
using Xunit;

namespace SmartFarm.Api.Tests;

[Collection("PlatformSettingsSequential")]
public sealed class ControlTests
{
    private static readonly Guid Crop = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid Variety = Guid.Parse("10000000-0000-0000-0000-000000000002");
    private static readonly Guid Profile = Guid.Parse("10000000-0000-0000-0000-000000000003");
    private static readonly JsonSerializerOptions ApiJson = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [Fact]
    public async Task Http_acceptance_is_sent_only_and_authenticated_ack_proves_execution()
    {
        using var factory = new TestApplicationFactory(); var f = await PrepareAsync(factory); using var client = factory.CreateClient(); await Login(client, "owner-a@example.com");
        var response = await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command", Manual("ack-command")); Assert.Equal(HttpStatusCode.Accepted, response.StatusCode); var command = await Read<ActuatorCommandView>(response); Assert.Equal(ActuatorCommandStatus.Sent, command.Status); Assert.Single(factory.ControlTransport.Published);
        var before = await client.GetFromJsonAsync<ActuatorStatusView>($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/status", ApiJson); Assert.Equal("PendingFeedback", before!.CurrentState);
        var acknowledged = await FeedbackAsync(factory, f, command.CommandId, ActuatorCommandStatus.Acknowledged, "RUNNING"); Assert.Equal(ActuatorCommandStatus.Acknowledged, acknowledged.Status);
        var after = await client.GetFromJsonAsync<ActuatorStatusView>($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/status", ApiJson); Assert.Equal("Running", after!.CurrentState); Assert.True(after.RemainingSeconds > 0);
    }

    [Fact]
    public async Task Sent_command_times_out_without_device_feedback()
    {
        using var factory = new TestApplicationFactory(); var f = await PrepareAsync(factory); using var client = factory.CreateClient(); await Login(client, "owner-a@example.com"); var response = await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command", Manual("timeout-command")); var command = await Read<ActuatorCommandView>(response);
        using var scope = factory.Services.CreateScope(); var control = scope.ServiceProvider.GetRequiredService<IControlService>(); Assert.Equal(1, await control.ExpireTimedOutAsync(DateTime.UtcNow.AddMinutes(1), CancellationToken.None));
        var history = await control.HistoryAsync(f.OwnerId, f.TenantId, f.ZoneId, DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddHours(1), 20, CancellationToken.None); var timedOut = Assert.Single(history.Commands, x => x.CommandId == command.CommandId); Assert.Equal(ActuatorCommandStatus.TimedOut, timedOut.Status); Assert.Equal("ACK_TIMEOUT", timedOut.ErrorCode);
        var seasonHistory = await Read<SeasonIrrigationHistoryView>(await client.GetAsync(
            $"/api/v1/zones/{f.ZoneId}/planting-seasons/{f.SeasonId}/irrigation-history?{RangeQuery()}"));
        var run = Assert.Single(seasonHistory.Runs);
        Assert.Equal(command.CommandId, run.CommandId);
        Assert.Equal(ActuatorCommandStatus.TimedOut, run.Status);
        Assert.Null(run.ScheduledAtUtc);
        Assert.Null(run.ConfirmedStartedAtUtc);
    }

    [Fact]
    public async Task Cancelling_running_command_waits_for_stop_feedback()
    {
        using var factory = new TestApplicationFactory(); var f = await PrepareAsync(factory); using var client = factory.CreateClient(); await Login(client, "owner-a@example.com"); var created = await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command", Manual("cancel-command")); var command = await Read<ActuatorCommandView>(created); await FeedbackAsync(factory, f, command.CommandId, ActuatorCommandStatus.Acknowledged, "RUNNING");
        var cancel = await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/zones/{f.ZoneId}/commands/{command.CommandId}") { Content = JsonContent.Create(new { reason = "Emergency leak stop" }) }); Assert.Equal(HttpStatusCode.Accepted, cancel.StatusCode); var requested = await Read<ActuatorCommandView>(cancel); Assert.Equal(ActuatorCommandStatus.Acknowledged, requested.Status); Assert.NotNull(requested.CancellationRequestedAtUtc); Assert.Single(factory.ControlTransport.EmergencyStops);
        var cancelled = await FeedbackAsync(factory, f, command.CommandId, ActuatorCommandStatus.Cancelled, "OFF"); Assert.Equal(ActuatorCommandStatus.Cancelled, cancelled.Status);
    }

    [Fact]
    public async Task Farmer_needs_can_control_and_cross_tenant_resource_is_hidden()
    {
        using var factory = new TestApplicationFactory(); var f = await PrepareAsync(factory); using var client = factory.CreateClient(); await Login(client, "farmer@example.com"); Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/status")).StatusCode); Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command", Manual("farmer-denied"))).StatusCode);
        using (var scope = factory.Services.CreateScope()) { var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>(); (await db.UserZoneAccesses.SingleAsync(x => x.AppUserId == f.FarmerId && x.ZoneId == f.ZoneId)).CanControl = true; await db.SaveChangesAsync(); }
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command", Manual("farmer-allowed"))).StatusCode);
        await Login(client, "owner-b@example.com"); Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/status")).StatusCode);
    }

    [Fact]
    public async Task Transport_loss_is_failed_and_duplicate_key_does_not_publish_twice()
    {
        using var factory = new TestApplicationFactory(); var f = await PrepareAsync(factory); using var client = factory.CreateClient(); await Login(client, "owner-a@example.com"); factory.ControlTransport.PublishSucceeds = false;
        var failedResponse = await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command", Manual("offline-command")); var failed = await Read<ActuatorCommandView>(failedResponse); Assert.Equal(ActuatorCommandStatus.Failed, failed.Status); Assert.Equal("BROKER_OFFLINE", failed.ErrorCode);
        factory.ControlTransport.PublishSucceeds = true; var firstResponse = await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command", Manual("duplicate-command")); var first = await Read<ActuatorCommandView>(firstResponse); var publishCount = factory.ControlTransport.Published.Count; var retry = await Read<ActuatorCommandView>(await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command", Manual("duplicate-command"))); Assert.Equal(first.CommandId, retry.CommandId); Assert.Equal(publishCount, factory.ControlTransport.Published.Count);
    }

    [Fact]
    public async Task Interlock_and_manual_preemption_require_safe_cancellation()
    {
        using var factory = new TestApplicationFactory(); var f = await PrepareAsync(factory); using var client = factory.CreateClient(); await Login(client, "owner-a@example.com");
        var first = await Read<ActuatorCommandView>(await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command", Manual("pump-a"))); Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpBId}/command", Manual("pump-b"))).StatusCode);
        using (var scope = factory.Services.CreateScope()) { var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>(); var command = await db.ActuatorCommands.SingleAsync(x => x.Id == first.CommandId); command.TriggerSource = CommandTriggerSource.Schedule; await db.SaveChangesAsync(); }
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpBId}/command", Manual("manual-no-override"))).StatusCode);
        var preempt = await Read<ActuatorCommandView>(await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpBId}/command", Manual("manual-override", true))); Assert.Equal(ActuatorCommandStatus.Pending, preempt.Status); Assert.Single(factory.ControlTransport.EmergencyStops);
        await FeedbackAsync(factory, f, first.CommandId, ActuatorCommandStatus.Cancelled, "OFF"); using var scope2 = factory.Services.CreateScope(); var db2 = scope2.ServiceProvider.GetRequiredService<SmartFarmDbContext>(); Assert.Equal(ActuatorCommandStatus.Sent, (await db2.ActuatorCommands.SingleAsync(x => x.Id == preempt.CommandId)).Status);
    }

    [Fact]
    public async Task Rain_guard_threshold_comes_from_platform_settings_and_changes_take_effect_immediately()
    {
        using var factory = new TestApplicationFactory(); var f = await PrepareAsync(factory); using var client = factory.CreateClient(); await Login(client, "owner-a@example.com");
        factory.RainProvider.Probability = 50;
        async Task SetThreshold(string value)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            await SmartFarm.Infrastructure.Platform.PlatformSettingsStore.EnsureDefaultsAsync(db, default);
            (await db.PlatformSettings.SingleAsync(x => x.Key == SmartFarm.Infrastructure.Platform.PlatformSettingKeys.RainGuardThresholdPercent)).Value = value;
            await db.SaveChangesAsync();
        }
        // Không chặn tưới theo dự báo mưa: tưới vẫn chạy bình thường và gửi thông báo cảnh báo cho Owner/Farmer.
        await SetThreshold("40");
        (await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command", Manual("rain-lowered"))).EnsureSuccessStatusCode();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            Assert.True(await db.Notifications.AnyAsync(n => n.Title.Contains("dự báo mưa") && n.Severity == AlertSeverity.Warning));
        }
    }

    [Fact]
    public async Task Rain_delay_and_overlapping_schedule_are_enforced()
    {
        using var factory = new TestApplicationFactory(); var f = await PrepareAsync(factory); using var client = factory.CreateClient(); await Login(client, "owner-a@example.com"); factory.RainProvider.Probability = 80;
        // Không còn chặn tưới thủ công theo dự báo mưa; vẫn chặn lịch tưới trùng giờ.
        (await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command", Manual("rain-allowed"))).EnsureSuccessStatusCode();
        var schedule = new { name = "Morning irrigation", actuatorId = f.PumpAId, cronExpression = "0 6 * * *", durationSeconds = 1200, enableRainDelay = false, rainThresholdPercent = 70 };
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/schedules", schedule)).StatusCode); Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/schedules", new { name = "Overlapping irrigation", actuatorId = f.PumpBId, cronExpression = "10 6 * * *", durationSeconds = 1200, enableRainDelay = false, rainThresholdPercent = 70 })).StatusCode);
    }

    [Fact]
    public async Task Schedule_and_auto_rule_create_audited_commands_with_correct_source()
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        var schedule = await Read<ScheduleView>(await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/schedules",
            new { name = "Due schedule", actuatorId = f.PumpAId, cronExpression = "0 6 * * *", durationSeconds = 60 }));
        var rule = await Read<AutoRuleView>(await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/rules",
            new { name = "Dry soil rule", parameterCode = "SoilMoisture", @operator = "LessThan", threshold = 45,
                conditionDurationMinutes = 1, actuatorId = f.PumpAId, action = "TurnOn", durationSeconds = 60, priority = 1 }));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var now = DateTime.UtcNow;
        (await db.ControlSchedules.SingleAsync(x => x.Id == schedule.ScheduleId)).NextRunAtUtc = now;
        (await db.AutoControlRules.SingleAsync(x => x.Id == rule.RuleId)).ConditionTrueSinceUtc = now.AddMinutes(-2);
        (await db.TelemetryReadings.SingleAsync(x => x.DeviceId == f.DeviceId && x.ParameterCode == EnvironmentalParameterCode.SoilMoisture)).Value = 20;
        await db.SaveChangesAsync();

        var control = scope.ServiceProvider.GetRequiredService<IControlService>();
        Assert.Equal(0, await control.EvaluateRulesAsync(f.ZoneId, default));
        Assert.Equal(1, await control.ProcessDueSchedulesAsync(now, default));
        Assert.Equal(0, await control.EvaluateRulesAsync(f.ZoneId, default));
        var command = await db.ActuatorCommands.SingleAsync(x => x.ScheduleId == schedule.ScheduleId);
        Assert.Equal(CommandTriggerSource.Schedule, command.TriggerSource);

        command.Status = ActuatorCommandStatus.Failed;
        command.TerminalAtUtc = now;
        await db.SaveChangesAsync();
        Assert.Equal(0, await control.EvaluateRulesAsync(f.ZoneId, default, f.DeviceId,
            new HashSet<EnvironmentalParameterCode> { EnvironmentalParameterCode.Temperature }));
        var sampled = new HashSet<EnvironmentalParameterCode> { EnvironmentalParameterCode.SoilMoisture };
        Assert.Equal(0, await control.EvaluateRulesAsync(f.ZoneId, default, Guid.NewGuid(), sampled));
        Assert.Equal(1, await control.EvaluateRulesAsync(f.ZoneId, default, f.DeviceId, sampled));
        Assert.Equal(CommandTriggerSource.AutoRule,
            (await db.ActuatorCommands.SingleAsync(x => x.AutoRuleId == rule.RuleId)).TriggerSource);
    }

    [Fact]
    public async Task Emergency_stop_publishes_to_each_relay_and_blocks_turn_on_until_resume()
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");

        var commandUrl = $"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command";
        var running = await Read<ActuatorCommandView>(await client.PostAsJsonAsync(commandUrl, Manual("before-emergency")));
        await FeedbackAsync(factory, f, running.CommandId, ActuatorCommandStatus.Acknowledged, "ON");
        (await client.PostAsJsonAsync("/api/v1/control/emergency-stop", new { zoneId = f.ZoneId })).EnsureSuccessStatusCode();
        Assert.Equal(2, factory.ControlTransport.EmergencyStops.Count);
        var statusUrl = $"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/status";
        Assert.Equal("PendingFeedback", (await Read<ActuatorStatusView>(await client.GetAsync(statusUrl))).CurrentState);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(commandUrl, Manual("locked"))).StatusCode);

        (await client.PostAsJsonAsync("/api/v1/control/resume", new { zoneId = f.ZoneId })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(commandUrl, Manual("stop-still-pending"))).StatusCode);
        foreach (var stop in factory.ControlTransport.EmergencyStops)
            await FeedbackAsync(factory, f, stop.CommandId, ActuatorCommandStatus.Cancelled, "OFF");
        Assert.Equal("Off", (await Read<ActuatorStatusView>(await client.GetAsync(statusUrl))).CurrentState);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        Assert.Equal(ActuatorCommandStatus.Cancelled, (await db.ActuatorCommands.SingleAsync(x => x.Id == running.CommandId)).Status);
        (await client.PostAsJsonAsync(commandUrl, Manual("unlocked"))).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Manual_off_on_short_duration_relay_holds_scheduled_automation()
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var relay = await db.DeviceActuators.SingleAsync(x => x.Id == f.PumpAId);
        relay.MaxDurationMinutes = 10;
        await db.SaveChangesAsync();

        var stop = await Read<ActuatorCommandView>(await client.PostAsJsonAsync(
            $"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command",
            new { action = "TurnOff", durationSeconds = 900, idempotencyKey = "manual-stop" }));
        Assert.Equal(ActuatorCommandStatus.Sent, stop.Status);
        var resumeUrl = $"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/resume-automation";
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync(resumeUrl, null)).StatusCode);
        await FeedbackAsync(factory, f, stop.CommandId, ActuatorCommandStatus.Cancelled, "OFF");
        await db.Entry(relay).ReloadAsync();
        Assert.InRange(relay.AutomationHoldUntilUtc!.Value, DateTime.UtcNow.AddMinutes(14), DateTime.UtcNow.AddMinutes(16));

        var schedule = await Read<ScheduleView>(await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/schedules",
            new { name = "Held schedule", actuatorId = f.PumpAId, cronExpression = "0 6 * * *", durationSeconds = 60 }));
        (await db.ControlSchedules.SingleAsync(x => x.Id == schedule.ScheduleId)).NextRunAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();
        var control = scope.ServiceProvider.GetRequiredService<IControlService>();
        Assert.Equal(0, await control.ProcessDueSchedulesAsync(DateTime.UtcNow, default));
        Assert.Equal("SCHEDULE_SKIPPED", (await db.ActuatorCommands.SingleAsync(x => x.ScheduleId == schedule.ScheduleId)).ErrorCode);

        var otherZone = await SecondZoneInSameFarmAsync(factory, f.ZoneId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(resumeUrl.Replace(f.ZoneId.ToString(), otherZone.ToString()), null)).StatusCode);
        using var farmer = factory.CreateClient();
        await Login(farmer, "farmer@example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await farmer.PostAsync(resumeUrl, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync(resumeUrl, null)).StatusCode);
        await db.Entry(relay).ReloadAsync();
        Assert.Null(relay.AutomationHoldUntilUtc);
        Assert.Empty(factory.ControlTransport.Published);

        (await db.ControlSchedules.SingleAsync(x => x.Id == schedule.ScheduleId)).NextRunAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();
        Assert.Equal(1, await control.ProcessDueSchedulesAsync(DateTime.UtcNow, default));
    }

    [Theory]
    [InlineData(ActuatorCommandStatus.Acknowledged)]
    [InlineData(ActuatorCommandStatus.Cancelled)]
    public async Task Manual_on_off_on_uses_one_stop_and_releases_previous_run(ActuatorCommandStatus stopFeedback)
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        var url = $"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command";

        var first = await Read<ActuatorCommandView>(await client.PostAsJsonAsync(url, Manual("first-on")));
        await FeedbackAsync(factory, f, first.CommandId, ActuatorCommandStatus.Acknowledged, "ON");
        var stop = await Read<ActuatorCommandView>(await client.PostAsJsonAsync(url,
            new { action = "TurnOff", durationSeconds = 1, idempotencyKey = "off" }));
        Assert.Single(factory.ControlTransport.EmergencyStops);
        Assert.Equal(stop.CommandId, factory.ControlTransport.EmergencyStops[0].CommandId);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, Manual("before-stop-confirmation"))).StatusCode);

        var waiting = await Read<ZoneActuatorItemView[]>(await client.GetAsync($"/api/v1/zones/{f.ZoneId}/actuators"));
        Assert.Equal("ON", waiting.Single(x => x.ActuatorId == f.PumpAId).Status);
        Assert.Equal("TurnOff", waiting.Single(x => x.ActuatorId == f.PumpAId).PendingAction);

        await FeedbackAsync(factory, f, stop.CommandId, stopFeedback, "OFF");
        var second = await Read<ActuatorCommandView>(await client.PostAsJsonAsync(url, Manual("second-on")));
        Assert.Equal(ActuatorCommandStatus.Sent, second.Status);
        Assert.NotEqual(first.CommandId, second.CommandId);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        Assert.Equal(ActuatorCommandStatus.Cancelled, (await db.ActuatorCommands.SingleAsync(x => x.Id == first.CommandId)).Status);
    }

    [Fact]
    public async Task Season_schedule_checks_ownership_and_is_archived_when_the_season_closes()
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        var otherZone = await SecondZoneInSameFarmAsync(factory, f.ZoneId);
        var url = $"/api/v1/zones/{f.ZoneId}/schedules";
        var request = new { name = "Daily irrigation", actuatorId = f.PumpAId, cronExpression = "30 7 * * *", durationSeconds = 300, plantingSeasonId = f.SeasonId };
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(url, request with { plantingSeasonId = Guid.NewGuid() })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(url.Replace(f.ZoneId.ToString(), otherZone.ToString()), request)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(url, request with { cronExpression = "* 7 * * *" })).StatusCode);
        await Login(client, "owner-b@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync(url, request)).StatusCode);
        await Login(client, "owner-a@example.com");
        var created = await Read<ScheduleView>(await client.PostAsJsonAsync(url, request));
        Assert.Equal(f.SeasonId, created.PlantingSeasonId);
        var farmTime = TimeZoneInfo.ConvertTimeFromUtc(created.NextRunAtUtc, TimeZoneInfo.FindSystemTimeZoneById(created.TimeZone!));
        Assert.Equal(new TimeOnly(7, 30), TimeOnly.FromDateTime(farmTime));
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(
            $"/api/v1/zones/{f.ZoneId}/planting-seasons/{f.SeasonId}/close", new { actualEndDate = "2026-12-01", actualYieldKg = 0 })).StatusCode);
        Assert.Empty(await Read<ScheduleView[]>(await client.GetAsync(url)));
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(url, request)).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var persisted = await db.ControlSchedules.SingleAsync(x => x.Id == created.ScheduleId);
        Assert.NotNull(persisted.ArchivedAtUtc);
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<IControlService>().ProcessDueSchedulesAsync(created.NextRunAtUtc, default));
        Assert.Empty(factory.ControlTransport.Published);
    }

    private static async Task<Guid> AddTaskAsync(TestApplicationFactory factory, Fixture f, string title, Guid? seasonId, FarmTaskStatus status = FarmTaskStatus.Pending)
    {
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var farmId = await db.Zones.Where(x => x.Id == f.ZoneId).Select(x => x.Field.FarmId).SingleAsync();
        var task = new FarmTask { TenantId = f.TenantId, FarmId = farmId, ZoneId = f.ZoneId, Title = title, DueAtUtc = DateTime.UtcNow.AddDays(2), CreatedByOwnerId = f.OwnerId, Status = status };
        db.FarmTasks.Add(task);
        if (seasonId.HasValue)
            db.SeasonActivityIndexes.Add(new SeasonActivityIndex { Kind = SeasonActivityKinds.TaskLink, SourceId = task.Id, ScopeId = seasonId.Value, OccurredAtUtc = DateTime.UtcNow, TenantId = f.TenantId, ZoneId = f.ZoneId, ActorUserId = f.OwnerId });
        await db.SaveChangesAsync(); return task.Id;
    }

    private static async Task SetTaskStatusAsync(TestApplicationFactory factory, Guid taskId, FarmTaskStatus status)
    {
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        (await db.FarmTasks.SingleAsync(x => x.Id == taskId)).Status = status; await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_season_with_open_tasks_cannot_be_closed_until_they_are_finished()
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        var taskId = await AddTaskAsync(factory, f, "Bón phân đợt 2", f.SeasonId);
        await AddTaskAsync(factory, f, "Thu hoạch xong", f.SeasonId, FarmTaskStatus.Approved);
        var seasonUrl = $"/api/v1/zones/{f.ZoneId}/planting-seasons/{f.SeasonId}";

        var close = await client.PutAsJsonAsync($"{seasonUrl}/close", new { actualEndDate = "2026-12-01", actualYieldKg = 12 });
        Assert.Equal(HttpStatusCode.Conflict, close.StatusCode);
        Assert.Contains("Bón phân đợt 2", await close.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{seasonUrl}/yield", new { actualYieldKg = 12, markCompleted = true })).StatusCode);
        // Ghi sản lượng mà không kết thúc vụ vẫn được phép.
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{seasonUrl}/yield", new { actualYieldKg = 12, markCompleted = false })).StatusCode);

        await SetTaskStatusAsync(factory, taskId, FarmTaskStatus.Cancelled);
        // 12 kg vừa ghi thành một đợt ngày hôm nay (giờ trang trại), nên ngày kết thúc vụ không được trước hôm nay.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{seasonUrl}/close", new { actualEndDate = "2026-12-01", actualYieldKg = 12 })).StatusCode);
        var endDate = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"{seasonUrl}/close", new { actualEndDate = endDate, actualYieldKg = 12 })).StatusCode);
    }

    [Fact]
    public async Task A_zone_with_a_running_season_or_open_task_cannot_be_archived_and_archiving_stops_its_automation()
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        Guid fieldId, farmId;
        using (var scope = factory.Services.CreateScope())
        {
            var zone = await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().Zones.Include(x => x.Field).SingleAsync(x => x.Id == f.ZoneId);
            fieldId = zone.FieldId; farmId = zone.Field.FarmId;
        }
        var schedule = await Read<ScheduleView>(await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/schedules",
            new { name = "Zone irrigation", actuatorId = f.PumpAId, cronExpression = "15 6 * * *", durationSeconds = 120 }));

        var blocked = await client.DeleteAsync($"/api/v1/zones/{f.ZoneId}");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("đang canh tác", await blocked.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/v1/fields/{fieldId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/v1/farms/{farmId}")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(
            $"/api/v1/zones/{f.ZoneId}/planting-seasons/{f.SeasonId}/close", new { actualEndDate = "2026-12-01", actualYieldKg = 0 })).StatusCode);
        var taskId = await AddTaskAsync(factory, f, "Sửa hàng rào", null);
        var openTask = await client.DeleteAsync($"/api/v1/zones/{f.ZoneId}");
        Assert.Equal(HttpStatusCode.Conflict, openTask.StatusCode);
        Assert.Contains("Sửa hàng rào", await openTask.Content.ReadAsStringAsync());

        await SetTaskStatusAsync(factory, taskId, FarmTaskStatus.Approved);
        Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync($"/api/v1/zones/{f.ZoneId}")).StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var persisted = await db.ControlSchedules.SingleAsync(x => x.Id == schedule.ScheduleId);
            Assert.False(persisted.IsActive);
            Assert.NotNull(persisted.ArchivedAtUtc);
            // Kể cả lịch cũ còn bật sót lại (dữ liệu trước bản sửa), bộ quét cũng không chạy lịch của Khu đã lưu trữ.
            persisted.IsActive = true; persisted.ArchivedAtUtc = null; persisted.NextRunAtUtc = DateTime.UtcNow.AddSeconds(-5);
            await db.SaveChangesAsync();
            Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<IControlService>().ProcessDueSchedulesAsync(DateTime.UtcNow, default));
        }
        Assert.Empty(factory.ControlTransport.Published);
    }

    [Fact]
    public async Task Season_history_records_missed_occurrences_and_rain_skip_without_publishing()
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        var time = DateTime.UtcNow;
        var due = time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMinute));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var farm = await db.Farms.SingleAsync(x => x.TenantId == f.TenantId);
        var local = TimeZoneInfo.ConvertTimeFromUtc(due, TimeZoneInfo.FindSystemTimeZoneById(farm.TimeZone));
        var schedule = await Read<ScheduleView>(await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/schedules",
            new { name = "Rain delay", actuatorId = f.PumpAId, cronExpression = $"{local.Minute} {local.Hour} * * *",
                durationSeconds = 60, plantingSeasonId = f.SeasonId }));
        (await db.ControlSchedules.SingleAsync(x => x.Id == schedule.ScheduleId)).NextRunAtUtc = due.AddDays(-2);
        (await db.DeviceActuators.SingleAsync(x => x.Id == f.PumpAId)).EmergencyLocked = true;
        await db.SaveChangesAsync();
        var control = scope.ServiceProvider.GetRequiredService<IControlService>();
        Assert.Equal(0, await control.ProcessDueSchedulesAsync(due.AddSeconds(1), default));
        Assert.Equal(0, await control.ProcessDueSchedulesAsync(due.AddSeconds(1), default));
        Assert.Empty(factory.ControlTransport.Published);

        var url = $"/api/v1/zones/{f.ZoneId}/planting-seasons/{f.SeasonId}/irrigation-history?fromUtc={due.AddDays(-3):O}&toUtc={due.AddDays(1):O}";
        var rows = (await Read<SeasonIrrigationHistoryView>(await client.GetAsync(url))).Runs;
        Assert.Equal(new[] { "SCHEDULE_SKIPPED", "SCHEDULE_MISSED", "SCHEDULE_MISSED" }, rows.Select(x => x.ErrorCode));
        Assert.Equal(due, rows[0].ScheduledAtUtc);
        Assert.All(rows, row => Assert.Null(row.ConfirmedStartedAtUtc));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url.Replace(f.SeasonId.ToString(), Guid.NewGuid().ToString()))).StatusCode);
        var otherZone = await SecondZoneInSameFarmAsync(factory, f.ZoneId);
        var wrongZoneUrl = url.Replace(f.ZoneId.ToString(), otherZone.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(wrongZoneUrl)).StatusCode);
        await Login(client, "farmer@example.com");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(wrongZoneUrl)).StatusCode);
        await Login(client, "owner-b@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(20, false)]
    public async Task Latest_due_occurrence_still_runs_when_processing_is_late_within_grace(int lateMinutes, bool runs)
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        var now = DateTime.UtcNow;
        var due = now.AddMinutes(-lateMinutes);
        due = due.AddTicks(-(due.Ticks % TimeSpan.TicksPerMinute));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var farm = await db.Farms.SingleAsync(x => x.TenantId == f.TenantId);
        var local = TimeZoneInfo.ConvertTimeFromUtc(due, TimeZoneInfo.FindSystemTimeZoneById(farm.TimeZone));
        // Lịch của vụ (không bị coi là "trước khi vụ bắt đầu"), đến hạn đúng phút `due`, nên lượt kế tiếp là ngày mai.
        var schedule = await Read<ScheduleView>(await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/schedules",
            new { name = "Late worker", actuatorId = f.PumpAId, cronExpression = $"{local.Minute} {local.Hour} * * *",
                durationSeconds = 60, plantingSeasonId = f.SeasonId }));
        (await db.ControlSchedules.SingleAsync(x => x.Id == schedule.ScheduleId)).NextRunAtUtc = due;
        await db.SaveChangesAsync();
        factory.RainProvider.Probability = 0;

        var control = scope.ServiceProvider.GetRequiredService<IControlService>();
        Assert.Equal(runs ? 1 : 0, await control.ProcessDueSchedulesAsync(now, default));
        var command = await db.ActuatorCommands.AsNoTracking().SingleAsync(x => x.ScheduleId == schedule.ScheduleId);
        Assert.Equal(due, command.ScheduledAtUtc);
        if (runs) { Assert.NotEqual(ActuatorCommandStatus.Cancelled, command.Status); Assert.Single(factory.ControlTransport.Published); }
        else { Assert.Equal("SCHEDULE_MISSED", command.ErrorCode); Assert.Empty(factory.ControlTransport.Published); }
    }

    [Fact]
    public async Task Farmer_cannot_replace_zone_irrigation_schedules_by_syncing_from_the_crop_library()
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            (await db.Crops.SingleAsync(c => c.Id == Crop)).CalendarIrrigationPlan =
                """{"repeatType":"DAILY","sessions":[{"session":"MORNING","title":"Tưới sáng","startTime":"06:10","durationMinutes":7,"enabled":true}]}""";
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient();
        // Farmer được giao Zone (kể cả có quyền điều khiển) chỉ xem lịch tưới, không đồng bộ/thay lịch.
        await Login(client, "farmer@example.com");
        var response = await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/schedules/sync-from-crop", new { cropId = Crop, actuatorId = f.PumpAId });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var scope = factory.Services.CreateScope())
            Assert.False(await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().ControlSchedules.AnyAsync(x => x.ZoneId == f.ZoneId));

        await Login(client, "owner-a@example.com");
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/schedules/sync-from-crop", new { cropId = Crop, actuatorId = f.PumpAId })).StatusCode);
    }

    [Fact]
    public async Task Duplicate_in_progress_seasons_in_a_zone_do_not_stop_schedule_processing()
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        var schedule = await Read<ScheduleView>(await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/schedules",
            new { name = "Zone schedule", actuatorId = f.PumpAId, cronExpression = "0 6 * * *", durationSeconds = 60 }));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        // Dữ liệu cũ: Zone còn hai vụ cùng "đang canh tác".
        var season = await db.PlantingSeasons.AsNoTracking().SingleAsync(x => x.Id == f.SeasonId);
        db.PlantingSeasons.Add(new PlantingSeason
        {
            ZoneId = season.ZoneId, CropId = season.CropId, VarietyId = season.VarietyId, GrowthProfileId = season.GrowthProfileId,
            CurrentGrowthStageId = season.CurrentGrowthStageId, Name = "Legacy duplicate", StartDate = season.StartDate.AddDays(-30),
            ExpectedEndDate = season.ExpectedEndDate, Status = PlantingSeasonStatus.InProgress
        });
        var now = DateTime.UtcNow;
        (await db.ControlSchedules.SingleAsync(x => x.Id == schedule.ScheduleId)).NextRunAtUtc = now;
        await db.SaveChangesAsync();
        factory.RainProvider.Probability = 0;

        var control = scope.ServiceProvider.GetRequiredService<IControlService>();
        Assert.Equal(1, await control.ProcessDueSchedulesAsync(now, default));
        var command = await db.ActuatorCommands.AsNoTracking().SingleAsync(x => x.ScheduleId == schedule.ScheduleId);
        // Lượt chạy thuộc vụ mới nhất của Zone.
        var commandSeasonId = await db.SeasonActivityIndexes.AsNoTracking()
            .Where(x => x.Kind == SeasonActivityKinds.Run && x.SourceId == command.Id)
            .Select(x => (Guid?)x.ScopeId).SingleOrDefaultAsync();
        Assert.Equal(f.SeasonId, commandSeasonId);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(120)]
    public async Task Missed_zone_schedule_stays_unattributed_after_season_rollover(int delaySeconds)
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        var zone = $"/api/v1/zones/{f.ZoneId}";
        var schedule = await Read<ScheduleView>(await client.PostAsJsonAsync($"{zone}/schedules",
            new { name = "Shared zone schedule", actuatorId = f.PumpAId, cronExpression = "30 7 * * *", durationSeconds = 60 }));
        var seasonSchedule = await Read<ScheduleView>(await client.PostAsJsonAsync($"{zone}/schedules",
            new { name = "Season schedule", actuatorId = f.PumpBId, cronExpression = "0 6 * * *", durationSeconds = 60, plantingSeasonId = f.SeasonId }));
        var due = DateTime.UtcNow.AddSeconds(-delaySeconds);
        var close = await client.PutAsJsonAsync($"{zone}/planting-seasons/{f.SeasonId}/close",
            new { actualEndDate = "2026-11-24", actualYieldKg = 12 });
        close.EnsureSuccessStatusCode();
        var next = await Read<PlantingSeasonView>(await client.PostAsJsonAsync($"{zone}/planting-seasons",
            new { cropId = Crop, varietyId = Variety, growthProfileId = Profile, name = "Next crop",
                startDate = "2026-11-25", expectedEndDate = "2027-01-01" }));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        (await db.ControlSchedules.SingleAsync(x => x.Id == schedule.ScheduleId)).NextRunAtUtc = due;
        await db.SaveChangesAsync();
        var control = scope.ServiceProvider.GetRequiredService<IControlService>();
        Assert.Equal(0, await control.ProcessDueSchedulesAsync(due.AddSeconds(delaySeconds), default));
        Assert.Empty(factory.ControlTransport.Published);
        var missed = await db.ActuatorCommands.SingleAsync(x => x.ScheduleId == schedule.ScheduleId);
        Assert.Equal("SCHEDULE_MISSED", missed.ErrorCode);
        Assert.False(await db.SeasonActivityIndexes.AnyAsync(x => x.Kind == SeasonActivityKinds.Run && x.SourceId == missed.Id));

        var oldUrl = $"{zone}/planting-seasons/{f.SeasonId}/activity";
        var oldActivity = await Read<SeasonActivityView>(await client.GetAsync(oldUrl));
        // Lịch cấp Zone tạo trong vụ cũ nằm trong lịch sử vụ cũ, nhưng lượt bị bỏ lỡ sau khi đổi vụ thì không.
        Assert.Contains(oldActivity.Entries, x => x.Kind == "Schedule" && x.SourceId == schedule.ScheduleId);
        var closed = Assert.Single(oldActivity.Entries, x => x.Kind == "SeasonClosed");
        // Lịch của vụ tự lưu trữ khi kết thúc vụ, trước mốc "Kết thúc vụ"; lịch chung Zone không bị lưu trữ.
        var autoArchived = Assert.Single(oldActivity.Entries, x => x.Kind == "ScheduleArchived");
        Assert.Equal(seasonSchedule.ScheduleId, autoArchived.SourceId);
        Assert.Equal("Tự lưu trữ khi kết thúc vụ.", autoArchived.Detail);
        Assert.True(autoArchived.OccurredAtUtc <= closed.OccurredAtUtc);
        Assert.StartsWith("Ngày kết thúc: 24/11/2026", closed.Detail);
        Assert.True(closed.OccurredAtUtc >= Assert.Single(oldActivity.Entries, x => x.Kind == "SeasonStarted").OccurredAtUtc);
        var oldOperational = oldActivity.Entries.Where(x => x.Category is not (SeasonActivityCategory.Growth or SeasonActivityCategory.Irrigation)).ToList();
        var harvest = Assert.Single(oldOperational);
        Assert.Equal(SeasonActivityCategory.Harvest, harvest.Category);
        Assert.Equal(12m, harvest.Quantity);
        var newActivity = await Read<SeasonActivityView>(await client.GetAsync($"{zone}/planting-seasons/{next.SeasonId}/activity"));
        Assert.DoesNotContain(newActivity.Entries, x => x.Category != SeasonActivityCategory.Growth);
        var otherZone = await SecondZoneInSameFarmAsync(factory, f.ZoneId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(oldUrl.Replace(f.ZoneId.ToString(), otherZone.ToString()))).StatusCode);
        await Login(client, "owner-b@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(oldUrl)).StatusCode);
    }

    [Fact]
    public async Task Season_activity_filters_by_task_type_and_totals_task_and_zone_material_issues()
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        Guid farmId;
        using (var scope = factory.Services.CreateScope())
            farmId = await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().Zones.Where(x => x.Id == f.ZoneId).Select(x => x.Field.FarmId).SingleAsync();
        var farm = $"/api/v1/farms/{farmId}";
        async Task<Guid> Item(string name, MaterialType type) => (await Read<SmartFarm.Application.Features.Inventory.InventoryItemView>(await client.PostAsJsonAsync($"{farm}/inventory",
            new { name, materialType = type.ToString(), unit = "kg", initialQuantity = 100, lowStockThreshold = 0 }))).Id;
        async Task<SmartFarm.Application.Features.Inventory.FarmTaskView> Task(string title, string? type) => await Read<SmartFarm.Application.Features.Inventory.FarmTaskView>(
            await client.PostAsJsonAsync($"{farm}/tasks", new { zoneId = f.ZoneId, title, taskType = type, dueAtUtc = DateTime.UtcNow.AddDays(2), farmerIds = new[] { f.FarmerId } }));

        var npk = await Item("NPK 16-16-8", MaterialType.Fertilizer);
        var urea = await Item("Ure", MaterialType.Fertilizer);
        var bio = await Item("Chế phẩm sinh học", MaterialType.Pesticide);
        var fertilize = await Task("Bón phân đợt 1", "Fertilizing");
        var spray = await Task("Phun phòng sâu", "Spraying");
        var plain = await Task("Sửa hàng rào", null);
        Assert.Equal(FarmTaskType.Fertilizing, fertilize.TaskType);
        Assert.Equal(f.SeasonId, fertilize.PlantingSeasonId);
        Assert.Equal(FarmTaskType.Other, plain.TaskType);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"{farm}/tasks",
            new { zoneId = f.ZoneId, title = "x", taskType = "Dancing", dueAtUtc = DateTime.UtcNow.AddDays(2), farmerIds = new[] { f.FarmerId } })).StatusCode);

        async Task Issue(Guid item, decimal qty, Guid? taskId, string? notes = null) =>
            (await client.PostAsJsonAsync($"{farm}/inventory/issues", new { inventoryItemId = item, quantity = qty, zoneId = f.ZoneId, taskId, notes })).EnsureSuccessStatusCode();
        await Issue(npk, 5, fertilize.Id);
        await Issue(npk, 3, fertilize.Id);
        await Issue(bio, 1, spray.Id);
        await Issue(urea, 2, null, "Bón thúc góc ruộng");

        var url = $"/api/v1/zones/{f.ZoneId}/planting-seasons/{f.SeasonId}/activity?limit=100";
        var all = await Read<SeasonActivityView>(await client.GetAsync(url));
        var zoneIssue = Assert.Single(all.Entries, x => x.Kind == "IssuedToZone");
        Assert.Equal(SeasonActivityCategory.Material, zoneIssue.Category);
        Assert.Equal("Ure", zoneIssue.Title);
        Assert.Equal(2, zoneIssue.Quantity);
        Assert.Equal("Bón thúc góc ruộng", zoneIssue.Detail);
        Assert.Contains(all.Entries, x => x.Kind == "Created" && x.Title == "Bón phân đợt 1" && x.TaskType == "Fertilizing");
        Assert.Equal(3, all.Entries.Count(x => x.Kind == "Issued"));
        var usage = Assert.IsAssignableFrom<IReadOnlyList<SeasonMaterialUsage>>(all.MaterialUsage);
        Assert.Equal(8, usage.Single(x => x.InventoryItemId == npk).TotalQuantity);
        Assert.Equal(2, usage.Single(x => x.InventoryItemId == npk).IssueCount);
        Assert.Equal(2, usage.Single(x => x.InventoryItemId == urea).TotalQuantity);
        Assert.Equal(MaterialType.Pesticide, usage.Single(x => x.InventoryItemId == bio).MaterialType);

        var fertilizing = await Read<SeasonActivityView>(await client.GetAsync(url + "&taskType=Fertilizing"));
        Assert.All(fertilizing.Entries, x => Assert.Contains(x.Category, new[] { SeasonActivityCategory.Task, SeasonActivityCategory.Material }));
        Assert.All(fertilizing.Entries, x => Assert.Equal("Fertilizing", x.TaskType));
        Assert.Equal(2, fertilizing.Entries.Count(x => x.Kind == "Issued"));
        Assert.DoesNotContain(fertilizing.Entries, x => x.Kind == "IssuedToZone");
        var fertilizerUsage = Assert.Single(fertilizing.MaterialUsage!);
        Assert.Equal((npk, 8m), (fertilizerUsage.InventoryItemId, fertilizerUsage.TotalQuantity));

        Assert.Null((await Read<SeasonActivityView>(await client.GetAsync(url + "&offset=1"))).MaterialUsage);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(url + "&taskType=Fertilizing&category=Irrigation")).StatusCode);

        // Báo cáo vụ cộng cả lần xuất cho Zone, khớp tổng trong nhật ký (5 + 3 + 1 + 2).
        var report = await Read<SmartFarm.Application.Features.Reports.SeasonSummaryReport>(await client.GetAsync($"/api/v1/zones/{f.ZoneId}/report/season-summary"));
        Assert.Equal(f.SeasonId, report.SeasonId);
        Assert.Equal(11m, report.MaterialIssuedQuantity);
        Assert.Equal(usage.Sum(x => x.TotalQuantity), report.MaterialIssuedQuantity);

        // Vụ dự kiến kế tiếp của Zone chưa có khoảng chạy: không nhận lần xuất cho Zone của vụ đang chạy.
        Guid plannedId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var current = await db.PlantingSeasons.SingleAsync(x => x.Id == f.SeasonId);
            var planned = new PlantingSeason { ZoneId = current.ZoneId, CropId = current.CropId, GrowthProfileId = current.GrowthProfileId,
                CurrentGrowthStageId = current.CurrentGrowthStageId, Name = "Vụ sau", StartDate = current.ExpectedEndDate.AddDays(1),
                ExpectedEndDate = current.ExpectedEndDate.AddDays(60), Status = PlantingSeasonStatus.Planned };
            db.PlantingSeasons.Add(planned); await db.SaveChangesAsync(); plannedId = planned.Id;
        }
        await Issue(urea, 1, null);
        var plannedView = await Read<SeasonActivityView>(await client.GetAsync($"/api/v1/zones/{f.ZoneId}/planting-seasons/{plannedId}/activity?category=Material"));
        Assert.Empty(plannedView.Entries);
        Assert.Empty(plannedView.MaterialUsage!);
        Assert.Equal(2, (await Read<SeasonActivityView>(await client.GetAsync(url + "&category=Material"))).Entries.Count(x => x.Kind == "IssuedToZone"));

        // Farmer chỉ thấy lần xuất cho Zone do chính mình làm.
        await Login(client, "farmer@example.com");
        var farmerView = await Read<SeasonActivityView>(await client.GetAsync(url));
        Assert.DoesNotContain(farmerView.Entries, x => x.Kind == "IssuedToZone");
        Assert.DoesNotContain(farmerView.MaterialUsage!, x => x.InventoryItemId == urea);
    }

    [Fact]
    public async Task Season_activity_records_stops_emergency_stops_stage_changes_and_irrigation_plan_edits()
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        var zone = $"/api/v1/zones/{f.ZoneId}";

        // Dừng một lượt bơm đang chạy, rồi Tắt thủ công, rồi dừng khẩn cấp cả Zone.
        var run = await Read<ActuatorCommandView>(await client.PostAsJsonAsync($"{zone}/actuators/{f.PumpAId}/command", Manual("activity-run")));
        await FeedbackAsync(factory, f, run.CommandId, ActuatorCommandStatus.Acknowledged, "ON");
        Assert.Equal(HttpStatusCode.Accepted, (await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"{zone}/commands/{run.CommandId}")
            { Content = JsonContent.Create(new { reason = "Stop leak" }) })).StatusCode);
        await FeedbackAsync(factory, f, run.CommandId, ActuatorCommandStatus.Cancelled, "OFF");
        var stop = await Read<ActuatorCommandView>(await client.PostAsJsonAsync($"{zone}/actuators/{f.PumpBId}/command",
            new { action = "TurnOff", durationSeconds = 1, overrideActiveSchedules = false, idempotencyKey = "activity-stop", notes = "Manual off" }));
        (await client.PostAsJsonAsync("/api/v1/control/emergency-stop", new { zoneId = f.ZoneId })).EnsureSuccessStatusCode();

        Guid nextStage;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            Assert.True(await db.SeasonActivityIndexes.AnyAsync(x => x.Kind == SeasonActivityKinds.Stop && x.SourceId == stop.CommandId && x.ScopeId == f.SeasonId));
            var emergencyStopIds = await db.ActuatorCommands.Where(x => x.IdempotencyKey.StartsWith("EMERGENCY-STOP-")).Select(x => x.Id).ToListAsync();
            Assert.All(emergencyStopIds, id => Assert.True(db.SeasonActivityIndexes.Any(x => x.Kind == SeasonActivityKinds.Stop && x.SourceId == id && x.ScopeId == f.SeasonId)));
            var season = await db.PlantingSeasons.SingleAsync(x => x.Id == f.SeasonId);
            nextStage = await db.GrowthStages.Where(x => x.GrowthProfileId == season.GrowthProfileId && x.Id != season.CurrentGrowthStageId)
                .OrderBy(x => x.StageOrder).Select(x => x.Id).FirstAsync();
        }
        (await client.PutAsJsonAsync($"{zone}/planting-seasons/{f.SeasonId}/stage", new { growthStageId = nextStage, notes = "Ra lá thật" })).EnsureSuccessStatusCode();

        var calendar = $"{zone}/planting-seasons/{f.SeasonId}/irrigation-calendar";
        (await client.PutAsJsonAsync(calendar, new { days = new object[] { new { dayNumber = 3, sessions = Array.Empty<object>() }, new { dayNumber = 2, sessions = Array.Empty<object>() } } })).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"{calendar}/days/2")).EnsureSuccessStatusCode();
        (await client.DeleteAsync(calendar)).EnsureSuccessStatusCode();

        var url = $"{zone}/planting-seasons/{f.SeasonId}/activity?limit=100";
        var entries = (await Read<SeasonActivityView>(await client.GetAsync(url))).Entries;
        var stopEntry = Assert.Single(entries, x => x.Kind == "Stop");
        Assert.Equal(SeasonActivityCategory.Control, stopEntry.Category);
        Assert.Equal(stop.CommandId, stopEntry.SourceId);
        Assert.Equal(2, entries.Count(x => x.Kind == "EmergencyStop" && x.Category == SeasonActivityCategory.Control));
        Assert.Contains(entries, x => x.Kind == "StopRequested" && x.SourceId == run.CommandId && x.Detail == "Stop leak");
        var started = Assert.Single(entries, x => x.Kind == "SeasonStarted" && x.Category == SeasonActivityCategory.Growth);
        Assert.Equal("Ngày bắt đầu: 24/09/2026", started.Detail);
        Assert.DoesNotContain(entries, x => x.Kind == "SeasonClosed");
        var runEntry = Assert.Single(entries, x => x.Kind == "Run");
        Assert.Equal(600, runEntry.DurationSeconds);
        Assert.Equal("Manual", runEntry.TriggerSource);
        var stage = Assert.Single(entries, x => x.Kind == "StageChanged");
        Assert.Equal("Ra lá thật", stage.Detail);
        Assert.Equal("Ngày 2, 3", Assert.Single(entries, x => x.Kind == "DaysUpdated").Detail);
        Assert.Equal("Ngày 2", Assert.Single(entries, x => x.Kind == "DayReset").Detail);
        Assert.Single(entries, x => x.Kind == "PlanReset" && x.Category == SeasonActivityCategory.IrrigationPlan);
        // Lượt bật bơm vẫn chỉ nằm ở mục Tưới; lệnh Tắt không bị tính là lượt tưới.
        Assert.Single(entries, x => x.Kind == "Run");

        // Lịch cấp Zone (không chọn vụ) vẫn là lịch Zone nhưng việc tạo được ghi vào vụ đang chạy.
        (await client.PostAsJsonAsync("/api/v1/control/resume", new { zoneId = f.ZoneId })).EnsureSuccessStatusCode();
        var zoneSchedule = await Read<ScheduleView>(await client.PostAsJsonAsync($"{zone}/schedules",
            new { name = "Zone schedule", actuatorId = f.PumpAId, cronExpression = "15 5 * * *", durationSeconds = 60 }));
        Assert.Null(zoneSchedule.PlantingSeasonId);
        var withSchedule = (await Read<SeasonActivityView>(await client.GetAsync($"{url}&category=Irrigation"))).Entries;
        Assert.Contains(withSchedule, x => x.Kind == "Schedule" && x.SourceId == zoneSchedule.ScheduleId);

        // Sửa, tạm dừng, bật lại, lưu trữ lịch đều được ghi vào vụ đang chạy.
        var scheduleUrl = $"{zone}/schedules/{zoneSchedule.ScheduleId}";
        object Edit(string cron, int duration, bool active) => new { name = "Zone schedule", cronExpression = cron, durationSeconds = duration, enableRainDelay = zoneSchedule.EnableRainDelay, rainThresholdPercent = zoneSchedule.RainThresholdPercent, isActive = active };
        (await client.PutAsJsonAsync(scheduleUrl, Edit("30 6 * * *", 120, true))).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(scheduleUrl, Edit("30 6 * * *", 120, false))).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(scheduleUrl, Edit("30 6 * * *", 120, true))).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(scheduleUrl, Edit("30 6 * * *", 120, true))).EnsureSuccessStatusCode(); // không đổi gì: không ghi
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(scheduleUrl)).StatusCode);
        var scheduleEvents = (await Read<SeasonActivityView>(await client.GetAsync($"{url}&category=Irrigation"))).Entries
            .Where(x => x.SourceId == zoneSchedule.ScheduleId && x.Kind != "Schedule").OrderBy(x => x.OccurredAtUtc).ToList();
        Assert.Equal(new[] { "ScheduleUpdated", "SchedulePaused", "ScheduleResumed", "ScheduleArchived" }, scheduleEvents.Select(x => x.Kind));
        Assert.All(scheduleEvents, x => Assert.Equal("Zone schedule", x.Title));
        Assert.Equal("Giờ chạy 05:15 hằng ngày → 06:30 hằng ngày\nThời lượng 1 phút → 2 phút", scheduleEvents[0].Detail);

        // Lệnh bật quạt thuộc vụ, nằm ở mục Điều khiển thiết bị chứ không phải lượt tưới.
        Guid fanId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var fan = new DeviceActuator { DeviceId = f.DeviceId, ActuatorType = "Fan", RelayChannel = 3, MaxDurationMinutes = 30 };
            db.DeviceActuators.Add(fan); await db.SaveChangesAsync(); fanId = fan.Id;
        }
        var fanOn = await Read<ActuatorCommandView>(await client.PostAsJsonAsync($"{zone}/actuators/{fanId}/command", Manual("activity-fan")));
        var afterFan = (await Read<SeasonActivityView>(await client.GetAsync(url))).Entries;
        var fanEntry = Assert.Single(afterFan, x => x.SourceId == fanOn.CommandId);
        Assert.Equal(SeasonActivityCategory.Control, fanEntry.Category);
        Assert.Equal("DeviceOn", fanEntry.Kind);
        Assert.Equal("Fan", fanEntry.Title);
        Assert.Equal(600, fanEntry.DurationSeconds);
        Assert.Single(afterFan, x => x.Kind == "Run");
        var irrigationHistory = await Read<SeasonIrrigationHistoryView>(await client.GetAsync(
            $"{zone}/planting-seasons/{f.SeasonId}/irrigation-history?{RangeQuery()}"));
        Assert.DoesNotContain(irrigationHistory.Runs, x => x.CommandId == fanOn.CommandId);

        var control = (await Read<SeasonActivityView>(await client.GetAsync($"{url}&category=Control"))).Entries;
        Assert.All(control, x => Assert.Equal(SeasonActivityCategory.Control, x.Category));
        Assert.Equal(afterFan.Count(x => x.Category == SeasonActivityCategory.Control), control.Count);
        var otherZone = await SecondZoneInSameFarmAsync(factory, f.ZoneId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url.Replace(f.ZoneId.ToString(), otherZone.ToString()))).StatusCode);
        await Login(client, "owner-b@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Season_history_separates_due_time_confirmed_start_and_confirmed_stop()
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        var schedule = await Read<ScheduleView>(await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/schedules",
            new { name = "Irrigate crop", actuatorId = f.PumpAId, cronExpression = "30 7 * * *", durationSeconds = 300, plantingSeasonId = f.SeasonId }));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var due = DateTime.UtcNow.AddSeconds(-2);
        (await db.ControlSchedules.SingleAsync(x => x.Id == schedule.ScheduleId)).NextRunAtUtc = due;
        await db.SaveChangesAsync();
        var control = scope.ServiceProvider.GetRequiredService<IControlService>();
        Assert.Equal(1, await control.ProcessDueSchedulesAsync(DateTime.UtcNow, default));
        var id = Assert.Single(factory.ControlTransport.Published).CommandId;
        var url = $"/api/v1/zones/{f.ZoneId}/planting-seasons/{f.SeasonId}/irrigation-history?{RangeQuery()}";
        await Assert.ThrowsAsync<SmartFarm.Application.Common.Exceptions.AuthenticationException>(() =>
            control.ApplyFeedbackAsync(new ActuatorFeedbackEnvelope(f.GatewayId, id, Guid.NewGuid(),
                ActuatorCommandStatus.Acknowledged, "RUNNING", DateTime.UtcNow, null, null), default));
        Assert.Null(Assert.Single((await Read<SeasonIrrigationHistoryView>(await client.GetAsync(url))).Runs).ConfirmedStartedAtUtc);
        await FeedbackAsync(factory, f, id, ActuatorCommandStatus.Acknowledged, "RUNNING");
        var running = Assert.Single((await Read<SeasonIrrigationHistoryView>(await client.GetAsync(url))).Runs);
        Assert.Equal(due, running.ScheduledAtUtc);
        Assert.NotNull(running.ConfirmedStartedAtUtc);
        Assert.Null(running.ConfirmedStoppedAtUtc);
        await FeedbackAsync(factory, f, id, ActuatorCommandStatus.Acknowledged, "OFF");
        var stopped = Assert.Single((await Read<SeasonIrrigationHistoryView>(await client.GetAsync(url))).Runs);
        Assert.NotNull(stopped.ConfirmedStoppedAtUtc);
        Assert.Equal(running.ConfirmedStartedAtUtc, stopped.ConfirmedStartedAtUtc);

        // Thiết bị báo dừng sớm (trước khi hết 300 giây): lệnh không còn chặn lệnh bật thủ công.
        using var verifyScope = factory.Services.CreateScope();
        var stoppedCommand = await verifyScope.ServiceProvider.GetRequiredService<SmartFarmDbContext>()
            .ActuatorCommands.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.True(stoppedCommand.ExecutionEndsAtUtc <= DateTime.UtcNow);
        var manual = await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command", Manual("after-early-stop"));
        Assert.Equal(HttpStatusCode.Accepted, manual.StatusCode);
    }

    [Fact]
    public async Task Schedule_sync_refuses_a_valve_because_only_irrigation_pumps_get_season_schedules()
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            (await db.DeviceActuators.SingleAsync(x => x.Id == f.PumpAId)).ActuatorType = "IrrigationValve";
            (await db.Crops.SingleAsync(c => c.Id == Crop)).CalendarIrrigationPlan =
                """{"repeatType":"DAILY","sessions":[{"session":"MORNING","title":"Tưới sáng","startTime":"06:10","durationMinutes":7,"enabled":true}]}""";
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");

        // Van không phải thiết bị tưới theo quy tắc điều khiển (không gắn lịch vụ, không hoãn khi mưa, không có trong lịch sử tưới):
        // đồng bộ vào van bị từ chối thay vì tạo lịch tưới mà phần còn lại của hệ thống không coi là lượt tưới.
        var response = await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/schedules/sync-from-crop", new { cropId = Crop, actuatorId = f.PumpAId });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("không phải máy bơm tưới", await response.Content.ReadAsStringAsync());
        using (var scope = factory.Services.CreateScope())
            Assert.False(await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().ControlSchedules.AnyAsync(x => x.ZoneId == f.ZoneId && x.ActuatorId == f.PumpAId));
    }

    [Fact]
    public async Task Crop_sync_with_an_actuator_outside_the_zone_is_refused_instead_of_using_another_pump()
    {
        using var factory = new TestApplicationFactory();
        var f = await PrepareAsync(factory);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            (await db.Crops.SingleAsync(c => c.Id == Crop)).CalendarIrrigationPlan =
                """{"repeatType":"DAILY","sessions":[{"session":"MORNING","title":"Tưới sáng","startTime":"06:10","durationMinutes":7,"enabled":true}]}""";
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");

        var response = await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/schedules/sync-from-crop", new { cropId = Crop, actuatorId = Guid.NewGuid() });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var scope = factory.Services.CreateScope())
            Assert.False(await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().ControlSchedules.AnyAsync(x => x.ZoneId == f.ZoneId));
    }

    private static object Manual(string key, bool overrideActive = false) => new { action = "TurnOn", durationSeconds = 600, overrideActiveSchedules = overrideActive, idempotencyKey = key, notes = "integration test" };
    private static async Task<T> Read<T>(HttpResponseMessage response) { response.EnsureSuccessStatusCode(); return (await response.Content.ReadFromJsonAsync<T>(ApiJson))!; }

    private static async Task<ActuatorCommandView> FeedbackAsync(TestApplicationFactory factory, Fixture f, Guid commandId, ActuatorCommandStatus status, string observed)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { commandId, deviceId = f.DeviceId, status = status.ToString(), observedState = observed, occurredAtUtc = DateTime.UtcNow, errorCode = (string?)null, errorMessage = (string?)null }); using var scope = factory.Services.CreateScope(); var adapter = scope.ServiceProvider.GetRequiredService<IActuatorFeedbackAdapter>(); return await adapter.ReceiveAsync(new MqttActuatorFeedbackMessage($"smartfarm/gateways/{f.GatewayId}/actuator-feedback", new GatewayTransportIdentity(f.ClientId, f.Fingerprint), payload), CancellationToken.None);
    }

    private static async Task<Guid> SecondZoneInSameFarmAsync(TestApplicationFactory factory, Guid zoneAId)
    {
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var fieldId = (await db.Zones.AsNoTracking().SingleAsync(x => x.Id == zoneAId)).FieldId;
        var zone2 = new Zone { FieldId = fieldId, Name = "Zone A2", AreaM2 = 50, ZoneType = "Greenhouse" }; db.Zones.Add(zone2); await db.SaveChangesAsync(); return zone2.Id;
    }

    private static string RangeQuery() => $"fromUtc={DateTime.UtcNow.AddDays(-1):yyyy-MM-ddTHH:mm:ssZ}&toUtc={DateTime.UtcNow.AddDays(1):yyyy-MM-ddTHH:mm:ssZ}";

    [Fact]
    public async Task Farmer_with_control_in_one_zone_cannot_read_command_or_stop_another_zone_of_the_same_farm()
    {
        using var factory = new TestApplicationFactory(); var f = await PrepareAsync(factory); var zone2 = await SecondZoneInSameFarmAsync(factory, f.ZoneId);
        using (var scope = factory.Services.CreateScope()) { var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>(); (await db.UserZoneAccesses.SingleAsync(x => x.AppUserId == f.FarmerId && x.ZoneId == f.ZoneId)).CanControl = true; await db.SaveChangesAsync(); }
        using var client = factory.CreateClient(); await Login(client, "farmer@example.com");
        var other = Guid.NewGuid();
        // Được giao Zone A (có quyền điều khiển) nhưng KHÔNG được giao Zone A2 của cùng trang trại: mọi API đọc/ghi Zone A2 bị từ chối.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/zones/{zone2}/actuators")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/zones/{zone2}/actuators/{other}/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/zones/{zone2}/actuators/history?{RangeQuery()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/v1/zones/{zone2}/actuators/{other}/command", Manual("cross-zone-farmer"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/zones/{zone2}/commands/{other}") { Content = JsonContent.Create(new { reason = "x" }) })).StatusCode);
        // Dừng khẩn cấp chỉ định Zone không được giao: không dừng thiết bị nào.
        var stop = await client.PostAsJsonAsync("/api/v1/control/emergency-stop", new { zoneId = zone2 }); Assert.Equal(HttpStatusCode.OK, stop.StatusCode);
        Assert.Equal(0, (await stop.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("stoppedCount").GetInt32());
    }

    [Fact]
    public async Task Actuator_and_command_ids_of_one_zone_never_resolve_under_another_zone_and_history_stays_in_its_zone()
    {
        using var factory = new TestApplicationFactory(); var f = await PrepareAsync(factory); var zone2 = await SecondZoneInSameFarmAsync(factory, f.ZoneId);
        using var client = factory.CreateClient(); await Login(client, "owner-a@example.com");
        var created = await client.PostAsJsonAsync($"/api/v1/zones/{f.ZoneId}/actuators/{f.PumpAId}/command", Manual("zone-isolation")); Assert.Equal(HttpStatusCode.Accepted, created.StatusCode); var command = await Read<ActuatorCommandView>(created);
        // Cùng người gọi (Owner có quyền cả hai Zone) nhưng sai Zone trên URL: không tìm thấy, không lộ dữ liệu.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/zones/{zone2}/actuators/{f.PumpAId}/status")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync($"/api/v1/zones/{zone2}/actuators/{f.PumpAId}/command", Manual("zone-isolation-2"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/zones/{zone2}/commands/{command.CommandId}") { Content = JsonContent.Create(new { reason = "x" }) })).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<CommandHistoryView>($"/api/v1/zones/{zone2}/actuators/history?{RangeQuery()}", ApiJson))!.Commands);
        Assert.Contains((await client.GetFromJsonAsync<CommandHistoryView>($"/api/v1/zones/{f.ZoneId}/actuators/history?{RangeQuery()}", ApiJson))!.Commands, c => c.CommandId == command.CommandId);
        Assert.Empty(await client.GetFromJsonAsync<List<ZoneActuatorItemView>>($"/api/v1/zones/{zone2}/actuators", ApiJson) ?? []);
    }

    private static async Task<Fixture> PrepareAsync(TestApplicationFactory factory)
    {
        var seed = await factory.SeedAsync(); using var client = factory.CreateClient(); await Login(client, "owner-a@example.com"); var seasonResponse = await client.PostAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/planting-seasons", new { cropId = Crop, varietyId = Variety, growthProfileId = Profile, name = $"Control-{Guid.NewGuid():N}", startDate = "2026-09-24", expectedEndDate = "2026-12-01" }); seasonResponse.EnsureSuccessStatusCode(); using var seasonJson = JsonDocument.Parse(await seasonResponse.Content.ReadAsStringAsync()); var seasonId = seasonJson.RootElement.GetProperty("seasonId").GetGuid();
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>(); var farm = await db.Farms.SingleAsync(x => x.Id == seed.FarmAId); var farmer = await db.AppUsers.SingleAsync(x => x.Id == seed.UnassignedFarmerId); farmer.TenantId = farm.TenantId; farmer.FarmId = farm.Id; db.UserZoneAccesses.Add(new UserZoneAccess { AppUserId = farmer.Id, ZoneId = seed.ZoneAId, CanControl = false });
        var request = new DeploymentRequest { TenantId = farm.TenantId, FarmId = farm.Id, ZoneId = seed.ZoneAId, PlantingSeasonId = seasonId, OwnerUserId = seed.OwnerAId, TechnicianUserId = seed.TechnicianId, Status = DeploymentRequestStatus.Completed, RequiredParametersCsv = "SoilMoisture" }; var fingerprint = new string('B', 64); var gateway = new Gateway { FarmId = farm.Id, DeploymentRequest = request, MacAddress = "94:B9:7E:12:34:56", GatewaySerial = $"CGW-{Guid.NewGuid():N}", FrequencyBand = "433MHz", FirmwareVersion = "v1", MqttClientId = $"control-{Guid.NewGuid():N}", ClientCertificateFingerprint = fingerprint, Status = GatewayStatus.Online, LastSeenAtUtc = DateTime.UtcNow };
        var device = new Device { FarmId = farm.Id, Gateway = gateway, DeploymentRequest = request, ZoneId = seed.ZoneAId, HardwareAddress = $"CTRL-{Guid.NewGuid():N}", DeviceType = DeviceType.ActuatorNode, Status = DeviceStatus.Online, LastSeenAtUtc = DateTime.UtcNow }; var pumpA = new DeviceActuator { Device = device, ActuatorType = "WaterPump", RelayChannel = 1, MaxDurationMinutes = 30 }; var pumpB = new DeviceActuator { Device = device, ActuatorType = "WaterPump", RelayChannel = 2, MaxDurationMinutes = 30 }; var sensor = new DeviceSensor { Device = device, SensorType = "SoilMoisture", Unit = "%", SamplingIntervalSec = 60 }; db.AddRange(request, gateway, device, pumpA, pumpB, sensor); await db.SaveChangesAsync();
        db.DeviceConnectionTests.Add(new DeviceConnectionTest { DeviceId = device.Id, DeploymentRequestId = request.Id, TechnicianUserId = seed.TechnicianId, Succeeded = true, ObservedAtUtc = DateTime.UtcNow }); db.TelemetryReadings.Add(new TelemetryReading { TenantId = farm.TenantId, FarmId = farm.Id, ZoneId = seed.ZoneAId, DeviceId = device.Id, GatewayId = gateway.Id, MessageId = $"control-{Guid.NewGuid():N}", ParameterCode = EnvironmentalParameterCode.SoilMoisture, Value = 70, Unit = "%", CapturedAtUtc = DateTime.UtcNow, ReceivedAtUtc = DateTime.UtcNow }); await db.SaveChangesAsync(); return new(seed.OwnerAId, farmer.Id, farm.TenantId, seed.ZoneAId, gateway.Id, device.Id, pumpA.Id, pumpB.Id, gateway.MqttClientId, fingerprint, seasonId);
    }

    private static async Task Login(HttpClient client, string email) { client.DefaultRequestHeaders.Authorization = null; var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "ValidPassword1!" }); response.EnsureSuccessStatusCode(); using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()); client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", json.RootElement.GetProperty("accessToken").GetString()); }
    private sealed record Fixture(Guid OwnerId, Guid FarmerId, Guid TenantId, Guid ZoneId, Guid GatewayId, Guid DeviceId, Guid PumpAId, Guid PumpBId, string ClientId, string Fingerprint, Guid SeasonId);
}
