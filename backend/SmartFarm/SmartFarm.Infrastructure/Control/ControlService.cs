using Microsoft.EntityFrameworkCore;
using SmartFarm.Application.Common.Exceptions;
using SmartFarm.Application.Common.Interfaces;
using SmartFarm.Application.Features.Control;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;
using SmartFarm.Infrastructure.Platform;

namespace SmartFarm.Infrastructure.Control;

public sealed class ControlService(SmartFarmDbContext db, IActuatorCommandTransport transport, IRainForecastProvider rain, TimeProvider clock, INotificationService notifications) : IControlService
{
    private static readonly TimeSpan FeedbackTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ConnectivityWindow = TimeSpan.FromMinutes(5);
    /// <summary>Lượt lịch gần nhất vẫn được chạy nếu bộ quét xử lý trễ không quá khoảng này.</summary>
    internal static readonly TimeSpan MissedScheduleGrace = TimeSpan.FromMinutes(15);

    public async Task<IReadOnlyList<ZoneActuatorItemView>> ListActuatorsAsync(Guid userId, Guid tenantId, Guid zoneId, CancellationToken ct)
    {
        await EnsureZoneReadAsync(userId, tenantId, zoneId, ct);
        var items = await db.DeviceActuators
            .Include(x => x.Device)
            .Where(x => x.Device.ZoneId == zoneId
                && x.Device.Status != DeviceStatus.Decommissioned
                && x.Device.DecommissionedAtUtc == null)
            .OrderBy(x => x.RelayChannel)
            .ToListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var actuatorIds = items.Select(x => x.Id).ToArray();
        var activeCommands = await CommandsAfterLastConfirmedStop()
            .AsNoTracking()
            .Where(x => actuatorIds.Contains(x.ActuatorId)
                && (x.Status == ActuatorCommandStatus.Pending || x.Status == ActuatorCommandStatus.Sent
                    || (x.Status == ActuatorCommandStatus.Acknowledged && x.ExecutionEndsAtUtc > now)))
            .OrderByDescending(x => x.QueuedAtUtc)
            .ToListAsync(ct);
        var pendingActions = activeCommands.Where(x => x.Status is ActuatorCommandStatus.Pending or ActuatorCommandStatus.Sent)
            .GroupBy(x => x.ActuatorId).ToDictionary(x => x.Key, x => x.First().Action.ToString());
        var currentCommands = activeCommands.Where(x => x.Action == ActuatorCommandAction.TurnOn && x.Status == ActuatorCommandStatus.Acknowledged)
            .GroupBy(x => x.ActuatorId)
            .ToDictionary(g => g.Key, g => g.First());
        var lockedIds = items.Where(x => x.EmergencyLocked).Select(x => x.Id).ToArray();
        var emergencyStops = await db.ActuatorCommands.AsNoTracking()
            .Where(x => lockedIds.Contains(x.ActuatorId) && x.IdempotencyKey.StartsWith("EMERGENCY-STOP-"))
            .GroupBy(x => x.ActuatorId)
            .Select(x => x.OrderByDescending(command => command.QueuedAtUtc).First())
            .ToListAsync(ct);
        var latestStops = emergencyStops.ToDictionary(x => x.ActuatorId, x => x.Status.ToString());
        return items.Select(x => new ZoneActuatorItemView(
            x.Id,
            x.DeviceId,
            x.Device.FarmId,
            zoneId,
            x.ActuatorType switch
            {
                "IrrigationPump" => $"Máy bơm tưới #{x.RelayChannel}",
                "VentilationFan" => $"Quạt thông gió #{x.RelayChannel}",
                "MistSprayer" => $"Hệ thống phun sương #{x.RelayChannel}",
                _ => $"Thiết bị {x.ActuatorType} #{x.RelayChannel}"
            },
            $"ACT-{x.RelayChannel:D2}",
            x.ActuatorType switch
            {
                "IrrigationPump" => "PUMP",
                "VentilationFan" => "FAN",
                "MistSprayer" => "VALVE",
                _ => "PUMP"
            },
            x.RelayChannel,
            currentCommands.TryGetValue(x.Id, out var command)
                ? command.Action == ActuatorCommandAction.TurnOn && command.Status == ActuatorCommandStatus.Acknowledged ? "ON" : "OFF"
                : x.Device.Status == DeviceStatus.Online ? "OFF" : "MAINTENANCE",
            x.RatedPowerWatt,
            x.MaxDurationMinutes,
            x.FlowRateLitersPerMinute,
            x.Device.HardwareAddress, x.EmergencyLocked, x.AutomationHoldUntilUtc,
            currentCommands.GetValueOrDefault(x.Id)?.TriggerSource.ToString(), latestStops.GetValueOrDefault(x.Id), pendingActions.GetValueOrDefault(x.Id),
            IsPump(x)
        )).ToList();
    }

    public async Task<IReadOnlyList<ScheduleView>> ListSchedulesAsync(Guid userId, Guid tenantId, Guid zoneId, CancellationToken ct)
    {
        var zone = await EnsureZoneReadAsync(userId, tenantId, zoneId, ct);
        var items = await db.ControlSchedules.AsNoTracking()
            .Where(x => x.ZoneId == zoneId && x.ArchivedAtUtc == null)
            .OrderBy(x => x.NextRunAtUtc)
            .ToListAsync(ct);
        var scheduleSeasonIds = await SeasonLinkIndex.GetScheduleSeasonIdsAsync(db, items.Select(x => x.Id).ToList(), ct);
        var seasonIds = scheduleSeasonIds.Values.Distinct().ToList();
        var seasonNames = seasonIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.PlantingSeasons.AsNoTracking().Where(x => seasonIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return items
            .Select(x =>
            {
                Guid? sid = scheduleSeasonIds.TryGetValue(x.Id, out var linked) ? linked : null;
                return ToView(x, zone.Field.Farm.TimeZone, sid, sid.HasValue ? seasonNames.GetValueOrDefault(sid.Value) : null);
            })
            .ToList();
    }

    public async Task<ScheduleView> CreateScheduleAsync(Guid ownerId, Guid tenantId, Guid zoneId, CreateScheduleCommand command, CancellationToken ct)
    {
        var zone = await EnsureOwnerZoneAsync(ownerId, tenantId, zoneId, ct);
        var actuator = await ActuatorAsync(zoneId, command.ActuatorId, ct);
        ValidateDuration(command.DurationSeconds, actuator);
        ValidateRain(command.EnableRainDelay, command.RainThresholdPercent);
        var cron = CronSpec.Parse(command.CronExpression);
        string? plantingSeasonName = null;
        if (command.PlantingSeasonId.HasValue)
        {
            var season = await db.PlantingSeasons.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == command.PlantingSeasonId.Value && x.ZoneId == zoneId, ct)
                ?? throw new ResourceNotFoundException("Planting season was not found in this Zone.");
            if (season.Status != PlantingSeasonStatus.InProgress)
                throw new ResourceConflictException("Season schedule requires an InProgress planting season.");
            if (!IsPump(actuator))
                throw new RequestValidationException("actuatorId", "Season schedule requires an irrigation actuator.");
            if (!cron.Minute.HasValue || !cron.Hour.HasValue)
                throw new RequestValidationException("cronExpression", "Season schedule requires a fixed daily hour and minute.");
            plantingSeasonName = season.Name;
        }
        var next = cron.Next(clock.GetUtcNow().UtcDateTime, zone.Field.Farm.TimeZone);
        await EnsureScheduleDoesNotOverlapAsync(zoneId, null, cron, command.DurationSeconds, zone.Field.Farm.TimeZone, ct);
        var entity = new ControlSchedule
        {
            TenantId = tenantId,
            FarmId = zone.Field.FarmId,
            ZoneId = zoneId,
            ActuatorId = actuator.Id,
            Name = Required(command.Name, "name", 200),
            CronExpression = cron.Expression,
            DurationSeconds = command.DurationSeconds,
            EnableRainDelay = command.EnableRainDelay,
            RainThresholdPercent = command.RainThresholdPercent,
            NextRunAtUtc = next
        };
        db.ControlSchedules.Add(entity);
        // Lịch cấp Zone vẫn chạy qua nhiều vụ, nhưng việc tạo lịch được ghi vào lịch sử của vụ đang chạy.
        var zoneHistorySeasonId = command.PlantingSeasonId.HasValue ? null : await ActiveSeasonIdAsync(zoneId, ct);
        SeasonLinkIndex.LinkSchedule(db, entity, command.PlantingSeasonId, zoneHistorySeasonId);
        await db.SaveChangesAsync(ct);
        return ToView(entity, zone.Field.Farm.TimeZone, command.PlantingSeasonId, plantingSeasonName);
    }

    public async Task<ScheduleView> UpdateScheduleAsync(Guid ownerId, Guid tenantId, Guid zoneId, Guid scheduleId, UpdateScheduleCommand command, CancellationToken ct)
    {
        var zone = await EnsureOwnerZoneAsync(ownerId, tenantId, zoneId, ct);
        var entity = await ScheduleAsync(zoneId, scheduleId, ct);
        var actuator = await ActuatorAsync(zoneId, entity.ActuatorId, ct);
        ValidateDuration(command.DurationSeconds, actuator);
        ValidateRain(command.EnableRainDelay, command.RainThresholdPercent);
        var cron = CronSpec.Parse(command.CronExpression);
        string? plantingSeasonName = null;
        var entitySeasonId = await SeasonLinkIndex.GetScheduleSeasonIdAsync(db, entity.Id, ct);
        if (entitySeasonId.HasValue)
        {
            var season = await db.PlantingSeasons.AsNoTracking()
                .Where(x => x.Id == entitySeasonId.Value)
                .Select(x => new { x.Name, x.Status })
                .SingleOrDefaultAsync(ct);
            if (season is null || season.Status != PlantingSeasonStatus.InProgress)
                throw new ResourceConflictException("Season schedule requires an InProgress planting season.");
            if (!cron.Minute.HasValue || !cron.Hour.HasValue)
                throw new RequestValidationException("cronExpression", "Season schedule requires a fixed daily hour and minute.");
            plantingSeasonName = season.Name;
        }
        await EnsureScheduleDoesNotOverlapAsync(zoneId, scheduleId, cron, command.DurationSeconds, zone.Field.Farm.TimeZone, ct);
        var before = ControlScheduleHistory.Snapshot.Of(entity);
        entity.Name = Required(command.Name, "name", 200);
        entity.CronExpression = cron.Expression;
        entity.DurationSeconds = command.DurationSeconds;
        entity.EnableRainDelay = command.EnableRainDelay;
        entity.RainThresholdPercent = command.RainThresholdPercent;
        entity.IsActive = command.IsActive;
        entity.NextRunAtUtc = cron.Next(clock.GetUtcNow().UtcDateTime, zone.Field.Farm.TimeZone);
        if (before != ControlScheduleHistory.Snapshot.Of(entity)) await StopSeasonAutoSyncAsync(entity, ownerId, ct, before.Name, entitySeasonId);
        await ControlScheduleHistory.RecordUpdateAsync(db, entity, before, ownerId, ct);
        await db.SaveChangesAsync(ct);
        return ToView(entity, zone.Field.Farm.TimeZone, entitySeasonId, plantingSeasonName);
    }

    public async Task ArchiveScheduleAsync(Guid ownerId, Guid tenantId, Guid zoneId, Guid scheduleId, CancellationToken ct)
    {
        await EnsureOwnerZoneAsync(ownerId, tenantId, zoneId, ct); var entity = await ScheduleAsync(zoneId, scheduleId, ct);
        if (entity.ArchivedAtUtc == null)
        {
            await StopSeasonAutoSyncAsync(entity, ownerId, ct);
            await ControlScheduleHistory.RecordAsync(db, entity, ControlScheduleEventType.ScheduleArchived, ownerId, null, ct);
        }
        entity.IsActive = false; entity.ArchivedAtUtc ??= clock.GetUtcNow().UtcDateTime; await db.SaveChangesAsync(ct);
    }

    /// <summary>Owner tự chỉnh/lưu trữ lịch đồng bộ thì tắt tự đồng bộ hằng ngày của vụ, để hệ thống không ghi đè lựa chọn của Owner.</summary>
    private async Task StopSeasonAutoSyncAsync(ControlSchedule schedule, Guid ownerId, CancellationToken ct, string? previousName = null, Guid? scheduleSeasonId = null)
    {
        if (!(previousName ?? schedule.Name).StartsWith("[AutoSync]")) return;
        var seasonId = scheduleSeasonId ?? await SeasonLinkIndex.GetScheduleSeasonIdAsync(db, schedule.Id, ct);
        if (!seasonId.HasValue) return;
        var season = await db.PlantingSeasons.SingleOrDefaultAsync(x => x.Id == seasonId.Value && x.IrrigationAutoSync, ct);
        if (season is null) return;
        season.IrrigationAutoSync = false;
        season.IrrigationAutoSyncActuatorId = null;
        SeasonLinkIndex.RecordIrrigationPlanEvent(db, season.Id, ownerId, SeasonIrrigationPlanEventType.AutoSyncStopped);
    }

    public async Task<IReadOnlyList<AutoRuleView>> ListRulesAsync(Guid userId, Guid tenantId, Guid zoneId, CancellationToken ct)
    { await EnsureZoneReadAsync(userId, tenantId, zoneId, ct); return (await db.AutoControlRules.AsNoTracking().Where(x => x.ZoneId == zoneId && x.ArchivedAtUtc == null).OrderBy(x => x.Name).ToListAsync(ct)).Select(ToView).ToList(); }

    public async Task<AutoRuleView> CreateRuleAsync(Guid ownerId, Guid tenantId, Guid zoneId, CreateAutoRuleCommand command, CancellationToken ct)
    {
        var zone = await EnsureOwnerZoneAsync(ownerId, tenantId, zoneId, ct); var actuator = await ActuatorAsync(zoneId, command.ActuatorId, ct); ValidateDuration(command.DurationSeconds, actuator); ValidateRule(command.ConditionDurationMinutes, command.CooldownMinutes, command.Priority); ValidateRain(command.EnableRainDelay, command.RainThresholdPercent);
        var sensorType = command.ParameterCode.ToString(); if (!await db.DeviceSensors.AnyAsync(x => x.Device.ZoneId == zoneId && x.SensorType == sensorType, ct) && !await db.TelemetryReadings.AnyAsync(x => x.ZoneId == zoneId && x.ParameterCode == command.ParameterCode, ct)) throw new RequestValidationException("parameterCode", "Metric is not configured or observed in this Zone.");
        var entity = new AutoControlRule { TenantId = tenantId, FarmId = zone.Field.FarmId, ZoneId = zoneId, Name = Required(command.Name, "name", 200), ParameterCode = command.ParameterCode, Operator = command.Operator, Threshold = command.Threshold, ConditionDurationMinutes = command.ConditionDurationMinutes, ActuatorId = actuator.Id, Action = command.Action, DurationSeconds = command.DurationSeconds, Priority = command.Priority, RequiresMatchingAlertRule = false, CooldownMinutes = command.CooldownMinutes, EnableRainDelay = command.EnableRainDelay, RainThresholdPercent = command.RainThresholdPercent };
        db.AutoControlRules.Add(entity); await db.SaveChangesAsync(ct); return ToView(entity);
    }

    public async Task<AutoRuleView> UpdateRuleAsync(Guid ownerId, Guid tenantId, Guid zoneId, Guid ruleId, UpdateAutoRuleCommand command, CancellationToken ct)
    {
        await EnsureOwnerZoneAsync(ownerId, tenantId, zoneId, ct); var entity = await RuleAsync(zoneId, ruleId, ct); var actuator = await ActuatorAsync(zoneId, entity.ActuatorId, ct); ValidateDuration(command.DurationSeconds, actuator); ValidateRule(command.ConditionDurationMinutes, command.CooldownMinutes, command.Priority); ValidateRain(command.EnableRainDelay, command.RainThresholdPercent);
        entity.Name = Required(command.Name, "name", 200); entity.Threshold = command.Threshold; entity.ConditionDurationMinutes = command.ConditionDurationMinutes; entity.Action = command.Action; entity.DurationSeconds = command.DurationSeconds; entity.Priority = command.Priority; entity.CooldownMinutes = command.CooldownMinutes; entity.EnableRainDelay = command.EnableRainDelay; entity.RainThresholdPercent = command.RainThresholdPercent; entity.IsActive = command.IsActive; entity.ConditionTrueSinceUtc = null; await db.SaveChangesAsync(ct); return ToView(entity);
    }

    public async Task ArchiveRuleAsync(Guid ownerId, Guid tenantId, Guid zoneId, Guid ruleId, CancellationToken ct)
    {
        await EnsureOwnerZoneAsync(ownerId, tenantId, zoneId, ct); var entity = await RuleAsync(zoneId, ruleId, ct);
        if (await db.ActuatorCommands.AnyAsync(x => x.AutoRuleId == ruleId && (x.Status == ActuatorCommandStatus.Pending || x.Status == ActuatorCommandStatus.Sent || (x.Status == ActuatorCommandStatus.Acknowledged && x.ExecutionEndsAtUtc > clock.GetUtcNow().UtcDateTime)), ct)) throw new ResourceConflictException("Rule has an active actuator command.");
        entity.IsActive = false; entity.ArchivedAtUtc = clock.GetUtcNow().UtcDateTime; await db.SaveChangesAsync(ct);
    }

    public async Task ResumeAutomationAsync(Guid userId, Guid tenantId, Guid zoneId, Guid actuatorId, CancellationToken ct)
    {
        using var operation = await ControlExecutionGate.EnterAsync(ct);
        await EnsureZoneControlAsync(userId, tenantId, zoneId, ct);
        var actuator = await ActuatorAsync(zoneId, actuatorId, ct);
        if (actuator.EmergencyLocked)
            throw new ResourceConflictException("Thiết bị đang khóa dừng khẩn cấp.");

        var waitingForStop = await db.ActuatorCommands.AnyAsync(x => x.ActuatorId == actuatorId &&
            x.Action == ActuatorCommandAction.TurnOff && x.TriggerSource == CommandTriggerSource.Manual &&
            (x.Status == ActuatorCommandStatus.Pending || x.Status == ActuatorCommandStatus.Sent), ct);
        if (waitingForStop)
            throw new ResourceConflictException("Đang chờ thiết bị xác nhận lệnh Tắt.");

        actuator.AutomationHoldUntilUtc = null;
        await db.SaveChangesAsync(ct);
    }

    public async Task<ActuatorCommandView> CreateManualCommandAsync(Guid userId, Guid tenantId, Guid zoneId, Guid actuatorId, ManualCommandRequest request, CancellationToken ct)
    {
        using var operation = await ControlExecutionGate.EnterAsync(ct);
        await EnsureZoneControlAsync(userId, tenantId, zoneId, ct); var actuator = await ActuatorAsync(zoneId, actuatorId, ct); if (request.Action == ActuatorCommandAction.TurnOn) ValidateDuration(request.DurationSeconds, actuator); var key = Required(request.IdempotencyKey, "idempotencyKey", 100);
        var existing = await db.ActuatorCommands.Include(x => x.Events).AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenantId && x.IdempotencyKey == key, ct); if (existing is not null) return await ToCommandViewAsync(existing, ct);
        if (request.Action == ActuatorCommandAction.TurnOn) await EnsureReadyAsync(actuator.DeviceId, ct); await EnsureRainAsync(actuator, true, await PlatformSettingsStore.GetDecimalAsync(db, PlatformSettingKeys.RainGuardThresholdPercent, ct), request.Action, ct);
        if (request.Action == ActuatorCommandAction.TurnOn && actuator.EmergencyLocked)
            throw new ResourceConflictException("Thiết bị đang bị khóa dừng khẩn cấp.");
        var now = clock.GetUtcNow().UtcDateTime; var active = await ActiveCommandsAsync(actuator, now, ct);
        var pendingStop = await db.ActuatorCommands.Include(x => x.Events)
            .Where(x => x.ActuatorId == actuator.Id && x.Action == ActuatorCommandAction.TurnOff &&
                (x.Status == ActuatorCommandStatus.Pending || (x.Status == ActuatorCommandStatus.Sent && x.AckDeadlineAtUtc > now)))
            .OrderByDescending(x => x.QueuedAtUtc).FirstOrDefaultAsync(ct);
        if (pendingStop is not null)
        {
            if (request.Action == ActuatorCommandAction.TurnOff) return await ToCommandViewAsync(pendingStop, ct);
            throw new ResourceConflictException("Đang chờ thiết bị xác nhận lệnh Tắt. Vui lòng đợi trước khi bật lại.");
        }
        if (request.Action == ActuatorCommandAction.TurnOn && active.Any(x => x.TriggerSource == CommandTriggerSource.Manual)) throw new ResourceConflictException("A manual command is already active in this Zone.");
        if (request.Action == ActuatorCommandAction.TurnOn && active.Count > 0 && !request.OverrideActiveSchedules) throw new ResourceConflictException("An automated command is active; set overrideActiveSchedules to request safe preemption.");
        var command = BuildCommand(actuator, tenantId, userId, CommandTriggerSource.Manual, request.Action, request.Action == ActuatorCommandAction.TurnOff ? 1 : request.DurationSeconds, key, request.Notes, now);
        // Mọi lệnh Bật/Tắt (bơm, quạt, đèn, van) đều thuộc lịch sử của mùa vụ đang chạy.
        var activeSeasonId = await ActiveSeasonIdAsync(zoneId, ct);
        db.ActuatorCommands.Add(command);
        SeasonLinkIndex.LinkCommand(db, command, activeSeasonId);
        await db.SaveChangesAsync(ct);
        if (active.Count > 0 && command.Action == ActuatorCommandAction.TurnOn)
        {
            command.AckDeadlineAtUtc = now + FeedbackTimeout;
            await db.SaveChangesAsync(ct);
            foreach (var running in active) if (!await RequestStopAsync(running, "Preempted by manual command", ct)) { Fail(command, "PREEMPTION_FAILED", "Emergency stop could not be published.", now); await db.SaveChangesAsync(ct); return ToView(command, activeSeasonId); }
            return ToView(command, activeSeasonId);
        }
        if (command.Action == ActuatorCommandAction.TurnOff)
        {
            actuator.AutomationHoldUntilUtc = now.AddMinutes(15);
            foreach (var running in active.Where(x => x.ActuatorId == actuator.Id))
            {
                if (running.Status == ActuatorCommandStatus.Pending)
                {
                    running.Status = ActuatorCommandStatus.Cancelled;
                    running.TerminalAtUtc = now;
                    AddEvent(running, CommandEventKind.Feedback, running.Status, now, "Cancelled by manual OFF.");
                }
            }
            await db.SaveChangesAsync(ct);
        }
        await DispatchAsync(command, ct); return ToView(command, activeSeasonId);
    }

    public async Task<ActuatorCommandView> CreateAiApprovedCommandAsync(Guid ownerId, Guid tenantId, Guid zoneId, Guid recommendationId, Guid actuatorId, ActuatorCommandAction action, int durationSeconds, CancellationToken ct)
    {
        using var operation = await ControlExecutionGate.EnterAsync(ct);
        await EnsureZoneControlAsync(ownerId, tenantId, zoneId, ct);
        var recommendation = await db.AiRecommendations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == recommendationId && x.TenantId == tenantId && x.ZoneId == zoneId, ct)
            ?? throw new ResourceNotFoundException("AI recommendation was not found in this Zone.");
        if (!recommendation.IsActionable || recommendation.Status != AiRecommendationStatus.Ready || recommendation.ProposedActuatorId != actuatorId || recommendation.ProposedAction != action || recommendation.ProposedDurationSeconds != durationSeconds)
            throw new ResourceConflictException("AI recommendation is not valid for this control action.");

        var key = $"ai:{recommendationId:N}";
        var existing = await db.ActuatorCommands.Include(x => x.Events).AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == tenantId && x.IdempotencyKey == key, ct);
        if (existing is not null) return await ToCommandViewAsync(existing, ct);

        var actuator = await ActuatorAsync(zoneId, actuatorId, ct);
        ValidateDuration(durationSeconds, actuator);
        await EnsureReadyAsync(actuator.DeviceId, ct);
        await EnsureRainAsync(actuator, true, await PlatformSettingsStore.GetDecimalAsync(db, PlatformSettingKeys.RainGuardThresholdPercent, ct), action, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if ((await ActiveCommandsAsync(actuator, now, ct)).Count > 0)
            throw new ResourceConflictException("An active command conflicts with this AI-approved action.");

        var command = BuildCommand(actuator, tenantId, ownerId, CommandTriggerSource.AI_APPROVED, action, durationSeconds, key, "Owner-approved AI recommendation.", now);
        command.RecommendationId = recommendationId;
        var activeSeasonId = await ActiveSeasonIdAsync(zoneId, ct);
        db.ActuatorCommands.Add(command);
        SeasonLinkIndex.LinkCommand(db, command, activeSeasonId);
        await db.SaveChangesAsync(ct);
        return ToView(command, activeSeasonId);
    }

    public async Task<ActuatorCommandView> DispatchPendingCommandAsync(Guid commandId, CancellationToken ct)
    {
        var command = await db.ActuatorCommands.Include(x => x.Events).SingleOrDefaultAsync(x => x.Id == commandId, ct)
            ?? throw new ResourceNotFoundException("Command was not found.");
        if (command.Status != ActuatorCommandStatus.Pending)
            return await ToCommandViewAsync(command, ct);
        await DispatchAsync(command, ct);
        return await ToCommandViewAsync(command, ct);
    }

    public async Task DispatchPendingEmergencyStopsAsync(CancellationToken ct)
    {
        using var operation = await ControlExecutionGate.EnterAsync(ct);
        var pending = await db.ActuatorCommands.Include(x => x.Events)
            .Where(x => x.Status == ActuatorCommandStatus.Pending && x.Action == ActuatorCommandAction.TurnOff &&
                x.Actuator.EmergencyLocked && x.IdempotencyKey.StartsWith("EMERGENCY-STOP-"))
            .OrderBy(x => x.QueuedAtUtc).Take(50).ToListAsync(ct);
        foreach (var command in pending) await DispatchAsync(command, ct);
    }

    public async Task<int> DispatchPendingAiCommandsAsync(CancellationToken ct)
    {
        using var operation = await ControlExecutionGate.EnterAsync(ct);
        var pending = await db.ActuatorCommands.Include(x => x.Events)
            .Where(x => x.Status == ActuatorCommandStatus.Pending && x.TriggerSource == CommandTriggerSource.AI_APPROVED && x.RecommendationId != null)
            .OrderBy(x => x.QueuedAtUtc).Take(50).ToListAsync(ct);
        foreach (var command in pending) await DispatchAsync(command, ct);
        return pending.Count;
    }

    public async Task<ActuatorStatusView> GetStatusAsync(Guid userId, Guid tenantId, Guid zoneId, Guid actuatorId, CancellationToken ct)
    {
        await EnsureZoneReadAsync(userId, tenantId, zoneId, ct); var actuator = await ActuatorAsync(zoneId, actuatorId, ct); var command = await db.ActuatorCommands.Include(x => x.Alert).Where(x => x.ActuatorId == actuatorId).OrderByDescending(x => x.QueuedAtUtc).FirstOrDefaultAsync(ct); var now = clock.GetUtcNow().UtcDateTime;
        if (command is null) return new(actuatorId, actuator.ActuatorType, "Unknown", null, null, null, null);
        if (command.Alert is not null && command.Status == ActuatorCommandStatus.Acknowledged && command.ExecutionEndsAtUtc <= now && command.Alert.Status != AlertStatus.Resolved)
        {
            command.Alert.Status = AlertStatus.Resolved;
            command.Alert.ResolvedAtUtc = now;
            command.Alert.History.Add(new AlertHistoryEvent { EventType = AlertEventType.Resolved, Notes = "Tự động hoàn tất sau khi Auto Rule kết thúc điều khiển actuator." });
            await db.SaveChangesAsync(ct);
        }
        var state = command.Action == ActuatorCommandAction.TurnOff && command.Status == ActuatorCommandStatus.Cancelled ? "Off" : command.Status == ActuatorCommandStatus.Sent ? "PendingFeedback" : command.Status == ActuatorCommandStatus.Acknowledged && command.Action == ActuatorCommandAction.TurnOn && command.ExecutionEndsAtUtc > now ? "Running" : command.Status == ActuatorCommandStatus.Acknowledged ? "Off" : "Unknown";
        int? remaining = state == "Running" ? Math.Max(0, (int)(command.ExecutionEndsAtUtc!.Value - now).TotalSeconds) : null; return new(actuatorId, actuator.ActuatorType, state, command.Id, command.AcknowledgedAtUtc, command.ExecutionEndsAtUtc, remaining);
    }

    public async Task<ActuatorCommandView> CancelAsync(Guid userId, Guid tenantId, Guid zoneId, Guid commandId, string reason, CancellationToken ct)
    {
        using var operation = await ControlExecutionGate.EnterAsync(ct);
        await EnsureZoneControlAsync(userId, tenantId, zoneId, ct); var command = await CommandAsync(zoneId, commandId, ct); var now = clock.GetUtcNow().UtcDateTime;
        if (command.Status == ActuatorCommandStatus.Pending) { command.Status = ActuatorCommandStatus.Cancelled; command.TerminalAtUtc = now; AddEvent(command, CommandEventKind.Feedback, command.Status, now, Required(reason, "reason", 500)); await db.SaveChangesAsync(ct); return await ToCommandViewAsync(command, ct); }
        if (command.Status == ActuatorCommandStatus.Acknowledged && command.ExecutionEndsAtUtc <= now || command.Status is ActuatorCommandStatus.Failed or ActuatorCommandStatus.TimedOut or ActuatorCommandStatus.Cancelled) throw new ResourceConflictException("Command is already terminal and cannot be cancelled.");
        if (!await RequestStopAsync(command, Required(reason, "reason", 500), ct)) throw new ResourceConflictException("Emergency stop could not be published; command state remains unchanged until device feedback."); return await ToCommandViewAsync(command, ct);
    }

    public async Task<SeasonIrrigationHistoryView> SeasonIrrigationHistoryAsync(
        Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, DateTime fromUtc, DateTime toUtc, int limit, CancellationToken ct)
    {
        var zone = await EnsureZoneReadAsync(userId, tenantId, zoneId, ct);
        if (fromUtc.Kind != DateTimeKind.Utc || toUtc.Kind != DateTimeKind.Utc || fromUtc > toUtc || toUtc - fromUtc > TimeSpan.FromDays(90))
            throw new RequestValidationException("range", "Use a UTC range no greater than 90 days.");
        if (limit is < 1 or > 200)
            throw new RequestValidationException("limit", "Limit must be between 1 and 200.");
        if (!await db.PlantingSeasons.AsNoTracking().AnyAsync(x => x.Id == seasonId && x.ZoneId == zoneId, ct))
            throw new ResourceNotFoundException("Planting season was not found in this Zone.");

        var seasonRunIds = db.SeasonActivityIndexes.AsNoTracking()
            .Where(x => x.Kind == SeasonActivityKinds.Run && x.ScopeId == seasonId)
            .Select(x => x.SourceId);
        var commands = await db.ActuatorCommands.AsNoTracking()
            .Include(x => x.Actuator)
            .Where(x => x.TenantId == tenantId &&
                x.ZoneId == zoneId &&
                seasonRunIds.Contains(x.Id) &&
                x.Action == ActuatorCommandAction.TurnOn &&
                // Lệnh bật quạt/đèn/van cũng thuộc vụ nhưng không phải lượt tưới (thiết bị tưới = máy bơm, cùng quy tắc IsPump và đồng bộ lịch tưới).
                (x.Actuator.ActuatorType.ToLower().Contains("pump") || x.Actuator.ActuatorType.ToLower().Contains("water")) &&
                (x.ScheduledAtUtc ?? x.QueuedAtUtc) >= fromUtc &&
                (x.ScheduledAtUtc ?? x.QueuedAtUtc) <= toUtc)
            .OrderByDescending(x => x.ScheduledAtUtc ?? x.QueuedAtUtc)
            .ThenByDescending(x => x.QueuedAtUtc)
            .Take(limit)
            .ToListAsync(ct);

        var runs = commands.Select(x => new SeasonIrrigationRunView(
            x.Id,
            x.ActuatorId,
            x.Actuator.ActuatorType,
            x.Actuator.RelayChannel,
            x.TriggerSource,
            x.ScheduledAtUtc,
            x.QueuedAtUtc,
            x.ConfirmedStartedAtUtc,
            x.ConfirmedStoppedAtUtc,
            x.DurationSeconds,
            x.Status,
            x.ErrorCode,
            x.ErrorMessage)).ToList();

        return new SeasonIrrigationHistoryView(seasonId, zone.Field.Farm.TimeZone, runs);
    }

    public async Task<CommandHistoryView> HistoryAsync(Guid userId, Guid tenantId, Guid zoneId, DateTime fromUtc, DateTime toUtc, int limit, CancellationToken ct)
    {
        await EnsureZoneReadAsync(userId, tenantId, zoneId, ct); if (fromUtc.Kind != DateTimeKind.Utc || toUtc.Kind != DateTimeKind.Utc || fromUtc > toUtc || toUtc - fromUtc > TimeSpan.FromDays(90)) throw new RequestValidationException("range", "Use a UTC range no greater than 90 days."); if (limit is < 1 or > 200) throw new RequestValidationException("limit", "Limit must be between 1 and 200.");
        var items = await db.ActuatorCommands.AsNoTracking().Include(x => x.Events)
            .Where(x => x.ZoneId == zoneId && x.QueuedAtUtc >= fromUtc && x.QueuedAtUtc <= toUtc)
            .OrderByDescending(x => x.QueuedAtUtc).Take(limit).ToListAsync(ct);
        var commandSeasonIds = await SeasonLinkIndex.GetCommandSeasonIdsAsync(db, items.Select(x => x.Id).ToList(), ct);
        var seasonIds = commandSeasonIds.Values.Distinct().ToList();
        var seasonNames = seasonIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.PlantingSeasons.AsNoTracking().Where(x => seasonIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return new(zoneId, items.Select(x =>
        {
            Guid? sid = commandSeasonIds.TryGetValue(x.Id, out var linked) ? linked : null;
            return ToView(x, sid, sid.HasValue ? seasonNames.GetValueOrDefault(sid.Value) : null);
        }).ToList());
    }

    public async Task<ActuatorCommandView> ApplyFeedbackAsync(ActuatorFeedbackEnvelope feedback, CancellationToken ct)
    {
        using var operation = await ControlExecutionGate.EnterAsync(ct);
        if (feedback.OccurredAtUtc.Kind != DateTimeKind.Utc) throw new RequestValidationException("occurredAtUtc", "Feedback timestamp must be UTC."); if (feedback.Status is not (ActuatorCommandStatus.Acknowledged or ActuatorCommandStatus.Failed or ActuatorCommandStatus.Cancelled)) throw new RequestValidationException("status", "Feedback status must be Acknowledged, Failed or Cancelled.");
        var command = await db.ActuatorCommands.Include(x => x.Events).SingleOrDefaultAsync(x => x.Id == feedback.CommandId, ct) ?? throw new ResourceNotFoundException("Command was not found."); if (command.GatewayId != feedback.GatewayId || command.DeviceId != feedback.DeviceId) throw new AuthenticationException("Feedback source does not own this command.");
        var observedUpper = feedback.ObservedState?.Trim().ToUpperInvariant();
        var isObservedStart = observedUpper is "RUNNING" or "ON";
        var isObservedStop = observedUpper is "OFF" or "STOPPED" or "IDLE";

        // MQTT QoS 1 can deliver the same confirmation again. PostgreSQL stores microseconds.
        if (command.Action == ActuatorCommandAction.TurnOn &&
            feedback.Status == ActuatorCommandStatus.Acknowledged &&
            (isObservedStart || isObservedStop) &&
            command.Events.Any(e => e.EventKind == CommandEventKind.Feedback &&
                e.Status == ActuatorCommandStatus.Acknowledged &&
                e.OccurredAtUtc.Ticks / 10 == feedback.OccurredAtUtc.Ticks / 10 &&
                string.Equals(e.ObservedState?.Trim(), feedback.ObservedState?.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return ToView(command);
        }

        if (command.Status == ActuatorCommandStatus.Acknowledged &&
            command.CancellationRequestedAtUtc is null &&
            command.Action == ActuatorCommandAction.TurnOn &&
            feedback.Status == ActuatorCommandStatus.Acknowledged &&
            isObservedStop)
        {
            command.ObservedState = Optional(feedback.ObservedState, 50);
            command.ConfirmedStoppedAtUtc ??= feedback.OccurredAtUtc;
            command.ExecutionEndsAtUtc = feedback.OccurredAtUtc;
            command.TerminalAtUtc = feedback.OccurredAtUtc;
            AddEvent(command, CommandEventKind.Feedback, command.Status, feedback.OccurredAtUtc, feedback.ErrorMessage, command.ObservedState);
            await db.SaveChangesAsync(ct);
            return ToView(command);
        }

        if (command.Status is ActuatorCommandStatus.Failed or ActuatorCommandStatus.TimedOut or ActuatorCommandStatus.Cancelled || command.Status == ActuatorCommandStatus.Acknowledged && command.CancellationRequestedAtUtc is null)
        { AddEvent(command, CommandEventKind.LateFeedback, command.Status, feedback.OccurredAtUtc, feedback.ErrorMessage, feedback.ObservedState); await db.SaveChangesAsync(ct); return ToView(command); }
        if (command.CancellationRequestedAtUtc is not null && feedback.Status != ActuatorCommandStatus.Cancelled) throw new ResourceConflictException("A cancellation request requires Cancelled device feedback.");
        command.Status = feedback.Status; command.ObservedState = Optional(feedback.ObservedState, 50); command.ErrorCode = Optional(feedback.ErrorCode, 100); command.ErrorMessage = Optional(feedback.ErrorMessage, 1000); command.TerminalAtUtc = feedback.OccurredAtUtc;
        if (feedback.Status == ActuatorCommandStatus.Acknowledged)
        {
            command.AcknowledgedAtUtc = feedback.OccurredAtUtc;
            command.ExecutionEndsAtUtc = command.Action == ActuatorCommandAction.TurnOn ? feedback.OccurredAtUtc.AddSeconds(command.DurationSeconds) : feedback.OccurredAtUtc;
            if (command.Action == ActuatorCommandAction.TurnOn)
            {
                if (isObservedStart) command.ConfirmedStartedAtUtc ??= feedback.OccurredAtUtc;
                if (isObservedStop)
                {
                    command.ConfirmedStoppedAtUtc ??= feedback.OccurredAtUtc;
                    command.ExecutionEndsAtUtc = feedback.OccurredAtUtc;
                }
            }
        }
        else if (feedback.Status == ActuatorCommandStatus.Cancelled && command.Action == ActuatorCommandAction.TurnOn && isObservedStop)
        {
            command.ConfirmedStoppedAtUtc ??= feedback.OccurredAtUtc;
        }
        if (command.Action == ActuatorCommandAction.TurnOff &&
            feedback.Status is ActuatorCommandStatus.Cancelled or ActuatorCommandStatus.Acknowledged)
        {
            var previousRuns = await db.ActuatorCommands.Include(x => x.Events)
                .Where(x => x.ActuatorId == command.ActuatorId && x.Action == ActuatorCommandAction.TurnOn &&
                    x.QueuedAtUtc <= command.QueuedAtUtc &&
                    (x.Status == ActuatorCommandStatus.Pending || x.Status == ActuatorCommandStatus.Sent ||
                     (x.Status == ActuatorCommandStatus.Acknowledged && x.ExecutionEndsAtUtc > feedback.OccurredAtUtc)))
                .ToListAsync(ct);
            foreach (var run in previousRuns)
            {
                run.Status = ActuatorCommandStatus.Cancelled;
                run.TerminalAtUtc = feedback.OccurredAtUtc;
                run.ConfirmedStoppedAtUtc ??= feedback.OccurredAtUtc;
                run.ExecutionEndsAtUtc = feedback.OccurredAtUtc;
                run.ObservedState = feedback.ObservedState;
                AddEvent(run, CommandEventKind.Feedback, run.Status, feedback.OccurredAtUtc, "Thiết bị đã xác nhận lệnh Tắt.", run.ObservedState);
            }
        }
        AddEvent(command, CommandEventKind.Feedback, command.Status, feedback.OccurredAtUtc, feedback.ErrorMessage, feedback.ObservedState); await db.SaveChangesAsync(ct);
        if (command.Action == ActuatorCommandAction.TurnOff && command.TriggerSource == CommandTriggerSource.Manual &&
            command.TriggeredByUserId != null && feedback.Status is ActuatorCommandStatus.Cancelled or ActuatorCommandStatus.Acknowledged)
        {
            var actuator = await db.DeviceActuators.SingleAsync(x => x.Id == command.ActuatorId, ct);
            var holdUntil = feedback.OccurredAtUtc.AddMinutes(15);
            if (actuator.AutomationHoldUntilUtc is null || actuator.AutomationHoldUntilUtc < holdUntil)
                actuator.AutomationHoldUntilUtc = holdUntil;
            await db.SaveChangesAsync(ct);
        }
        if (feedback.Status == ActuatorCommandStatus.Cancelled && command.Action == ActuatorCommandAction.TurnOn)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var pendingCommands = await db.ActuatorCommands.Include(x => x.Events)
                .Where(x => x.ZoneId == command.ZoneId && x.Status == ActuatorCommandStatus.Pending &&
                    x.Action == ActuatorCommandAction.TurnOn && x.AckDeadlineAtUtc > now &&
                    x.TriggerSource == CommandTriggerSource.Manual).OrderBy(x => x.QueuedAtUtc).ToListAsync(ct);
            foreach (var pending in pendingCommands)
            {
                var target = await ActuatorAsync(pending.ZoneId, pending.ActuatorId, ct);
                var conflicts = await ActiveCommandsAsync(target, now, ct);
                if (conflicts.Any(x => x.Id != pending.Id)) continue;
                try
                {
                    if (pending.DurationSeconds > Math.Min(1800, target.MaxDurationMinutes * 60))
                        throw new ResourceConflictException("Vượt thời lượng cho phép của thiết bị.");
                    await EnsureReadyAsync(target.DeviceId, ct);
                    await EnsureRainAsync(target, true, await PlatformSettingsStore.GetDecimalAsync(db, PlatformSettingKeys.RainGuardThresholdPercent, ct), pending.Action, ct);
                    if (pending.AckDeadlineAtUtc <= clock.GetUtcNow().UtcDateTime) continue;
                    await DispatchAsync(pending, ct);
                }
                catch (ResourceConflictException exception)
                {
                    Fail(pending, "PREEMPTION_BLOCKED", exception.Message, now);
                    await db.SaveChangesAsync(ct);
                }
            }
        }
        return await ToCommandViewAsync(command, ct);
    }

    private async Task<ActuatorCommandView> ToCommandViewAsync(ActuatorCommand x, CancellationToken ct) =>
        ToView(x, await SeasonLinkIndex.GetCommandSeasonIdAsync(db, x.Id, ct));

    public async Task<int> ExpireTimedOutAsync(DateTime nowUtc, CancellationToken ct)
    {
        using var operation = await ControlExecutionGate.EnterAsync(ct);
        var commands = await db.ActuatorCommands.Include(x => x.Events).Where(x => x.AckDeadlineAtUtc <= nowUtc && (x.Status == ActuatorCommandStatus.Pending || x.Status == ActuatorCommandStatus.Sent || (x.Status == ActuatorCommandStatus.Acknowledged && x.CancellationRequestedAtUtc != null))).ToListAsync(ct);
        foreach (var command in commands) { command.Status = ActuatorCommandStatus.TimedOut; command.TerminalAtUtc = nowUtc; command.ErrorCode = command.CancellationRequestedAtUtc == null ? "ACK_TIMEOUT" : "CANCEL_ACK_TIMEOUT"; command.ErrorMessage = "Thiết bị không phản hồi trước thời hạn."; AddEvent(command, CommandEventKind.Timeout, command.Status, nowUtc, command.ErrorMessage); }
        var completedAutoCommands = await db.ActuatorCommands.Include(x => x.Alert)
            .Where(x => x.AlertId != null && x.Status == ActuatorCommandStatus.Acknowledged && x.ExecutionEndsAtUtc <= nowUtc && x.Alert != null && x.Alert.Status != AlertStatus.Resolved)
            .ToListAsync(ct);
        foreach (var alert in completedAutoCommands.Select(x => x.Alert).Where(x => x is not null).DistinctBy(x => x!.Id))
        {
            alert!.Status = AlertStatus.Resolved;
            alert.ResolvedAtUtc = nowUtc;
            db.AlertHistoryEvents.Add(new AlertHistoryEvent
            {
                AlertId = alert.Id,
                EventType = AlertEventType.Resolved,
                Notes = "Tự động hoàn tất sau khi hành động điều khiển kết thúc."
            });
        }
        await db.SaveChangesAsync(ct); return commands.Count;
    }

    public async Task<int> ProcessDueSchedulesAsync(DateTime nowUtc, CancellationToken ct)
    {
        using var operation = await ControlExecutionGate.EnterAsync(ct);
        var due = await db.ControlSchedules
            .Include(x => x.Zone).ThenInclude(x => x.Field).ThenInclude(x => x.Farm)
            .Where(x => x.IsActive && x.ArchivedAtUtc == null && x.NextRunAtUtc <= nowUtc)
            .ToListAsync(ct);
        var count = 0;
        var failures = new List<Exception>();
        foreach (var schedule in due)
        {
            try
            {
                if (schedule.Zone.ArchivedAtUtc != null || schedule.Zone.Field.ArchivedAtUtc != null || schedule.Zone.Field.Farm.ArchivedAtUtc != null)
                {
                    if (schedule.ArchivedAtUtc == null)
                        await ControlScheduleHistory.RecordAsync(db, schedule, ControlScheduleEventType.ScheduleArchived, null, "Tự lưu trữ vì khu vực đã ngừng sử dụng.", ct);
                    schedule.IsActive = false;
                    schedule.ArchivedAtUtc ??= nowUtc;
                    continue;
                }
                var scheduleSeasonId = await SeasonLinkIndex.GetScheduleSeasonIdAsync(db, schedule.Id, ct);
                if (scheduleSeasonId.HasValue)
                {
                    var seasonActive = await db.PlantingSeasons.AsNoTracking()
                        .AnyAsync(x => x.Id == scheduleSeasonId.Value && x.ZoneId == schedule.ZoneId && x.Status == PlantingSeasonStatus.InProgress, ct);
                    if (!seasonActive)
                    {
                        if (schedule.ArchivedAtUtc == null)
                            await ControlScheduleHistory.RecordAsync(db, schedule, ControlScheduleEventType.ScheduleArchived, null, "Tự lưu trữ vì vụ của lịch không còn canh tác.", ct);
                        schedule.IsActive = false;
                        schedule.ArchivedAtUtc ??= nowUtc;
                        continue;
                    }
                }
                var cron = CronSpec.Parse(schedule.CronExpression);
                var timeZone = schedule.Zone.Field.Farm.TimeZone;
                var actuator = await db.DeviceActuators.AsNoTracking().Include(x => x.Device)
                    .SingleOrDefaultAsync(x => x.Id == schedule.ActuatorId && x.Device.ZoneId == schedule.ZoneId
                        && x.Device.Status != DeviceStatus.Decommissioned && x.Device.DecommissionedAtUtc == null, ct);
                if (actuator is null)
                {
                    if (schedule.ArchivedAtUtc == null)
                        await ControlScheduleHistory.RecordAsync(db, schedule, ControlScheduleEventType.ScheduleArchived, null, "Tự lưu trữ vì thiết bị chấp hành không còn thuộc khu vực.", ct);
                    schedule.IsActive = false;
                    schedule.ArchivedAtUtc ??= nowUtc;
                    continue;
                }
                // Dữ liệu cũ có thể còn hơn một vụ đang canh tác trong Zone: lấy vụ mới nhất (giống ActiveSeasonIdAsync), không ném lỗi.
                var activeSeason = !scheduleSeasonId.HasValue
                    ? await db.PlantingSeasons.AsNoTracking()
                        .Where(x => x.ZoneId == schedule.ZoneId && x.Status == PlantingSeasonStatus.InProgress)
                        .OrderByDescending(x => x.StartDate)
                        .Select(x => new { x.Id, ActivatedAtUtc = x.ActivatedAtUtc ?? x.CreatedAtUtc })
                        .FirstOrDefaultAsync(ct)
                    : null;

                var occurrence = schedule.NextRunAtUtc;
                var processed = 0;
                while (occurrence <= nowUtc && processed < 90)
                {
                    processed++;
                    var next = cron.Next(occurrence, timeZone);
                    schedule.NextRunAtUtc = next;

                    var key = $"schedule:{schedule.Id:N}:{occurrence.Ticks}";
                    if (!await db.ActuatorCommands.AnyAsync(x => x.TenantId == schedule.TenantId && x.IdempotencyKey == key, ct))
                    {
                        var command = BuildCommand(actuator, schedule.TenantId, null, CommandTriggerSource.Schedule, ActuatorCommandAction.TurnOn, schedule.DurationSeconds, key, null, nowUtc);
                        command.ScheduleId = schedule.Id;
                        command.ScheduledAtUtc = occurrence;
                        var predatesActiveSeason = activeSeason is not null && occurrence < activeSeason.ActivatedAtUtc;
                        // Chỉ lượt đến hạn gần nhất được chạy; lượt cũ hơn đã bị lượt sau thay thế. Lượt gần nhất vẫn chạy khi xử lý
                        // trễ (khởi động lại, chờ khóa điều khiển), chỉ bỏ khi trễ quá MissedScheduleGrace.
                        var superseded = next <= nowUtc;
                        var tooLate = nowUtc - occurrence > MissedScheduleGrace;
                        var missed = predatesActiveSeason || superseded || tooLate;
                        // A missed Zone schedule has no evidence that it belonged to the current season.
                        var commandSeasonId = scheduleSeasonId ?? (missed ? null : activeSeason?.Id);

                        if (missed)
                        {
                            command.Status = ActuatorCommandStatus.Cancelled;
                            command.ErrorCode = "SCHEDULE_MISSED";
                            command.ErrorMessage = predatesActiveSeason
                                ? "Lượt tưới của lịch chung đến hạn trước khi vụ hiện tại bắt đầu."
                                : superseded
                                    ? "Lượt tưới bị bỏ lỡ: đã có lượt sau đến hạn."
                                    : $"Lượt tưới bị bỏ lỡ do quá hạn hơn {MissedScheduleGrace.TotalMinutes:0} phút.";
                            command.TerminalAtUtc = nowUtc;
                            AddEvent(command, CommandEventKind.Feedback, command.Status, nowUtc, command.ErrorMessage);
                            db.ActuatorCommands.Add(command);
                            SeasonLinkIndex.LinkCommand(db, command, commandSeasonId);
                            await db.SaveChangesAsync(ct);
                        }
                        else
                        {
                            var blockedReason = await GetScheduleBlockReasonAsync(schedule, actuator, nowUtc, ct);
                            if (blockedReason is not null)
                            {
                                command.Status = ActuatorCommandStatus.Cancelled;
                                command.ErrorCode = "SCHEDULE_SKIPPED";
                                command.ErrorMessage = blockedReason;
                                command.TerminalAtUtc = nowUtc;
                                AddEvent(command, CommandEventKind.Feedback, command.Status, nowUtc, blockedReason);
                            }
                            db.ActuatorCommands.Add(command);
                            SeasonLinkIndex.LinkCommand(db, command, commandSeasonId);
                            await db.SaveChangesAsync(ct);
                            if (blockedReason is null)
                            {
                                await DispatchAsync(command, ct);
                                count++;
                            }
                        }
                    }

                    if (next <= occurrence) break;
                    occurrence = next;
                }
                if (schedule.NextRunAtUtc <= nowUtc)
                {
                    schedule.NextRunAtUtc = cron.Next(nowUtc, timeZone);
                }
            }
            catch (RequestValidationException)
            {
                // Skip legacy schedules with unsupported cron expressions.
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not DbUpdateException)
            {
                // Lỗi dữ liệu của một lịch không được chặn các lịch khác; gom lại để worker ghi log sau khi lưu.
                failures.Add(new InvalidOperationException($"Schedule {schedule.Id}: {ex.Message}", ex));
            }
        }
        await db.SaveChangesAsync(ct);
        if (failures.Count > 0)
            throw new AggregateException($"Xử lý lịch lỗi ở {failures.Count} lịch (đã gửi {count} lệnh).", failures);
        return count;
    }

    public async Task<int> EvaluateRulesAsync(Guid zoneId, CancellationToken ct, Guid? targetDeviceId = null, IReadOnlySet<EnvironmentalParameterCode>? sampledParameters = null)
    {
        using var operation = await ControlExecutionGate.EnterAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime; var rules = await db.AutoControlRules.Where(x => x.ZoneId == zoneId && x.IsActive && x.ArchivedAtUtc == null).OrderBy(x => x.Priority).ThenBy(x => x.Id).ToListAsync(ct); var fired = 0;
        foreach (var rule in rules)
        {
            if (sampledParameters is not null && !sampledParameters.Contains(rule.ParameterCode)) continue;
            // Auto-control must follow the alert rule toggle shown in the Zone UI.
            // Legacy AutoControlRule rows can outlive their alert rule, so an
            // inactive/missing alert rule must prevent any automatic command.
            var alertRuleEnabled = !rule.RequiresMatchingAlertRule || await db.AlertRules.AnyAsync(x =>
                x.ZoneId == zoneId &&
                x.ParameterCode == rule.ParameterCode &&
                x.ArchivedAtUtc == null &&
                x.IsActive &&
                ((rule.Operator == AutoRuleOperator.GreaterThan && x.MaxThreshold == rule.Threshold) ||
                 (rule.Operator == AutoRuleOperator.GreaterThanOrEqual && x.MaxThreshold == rule.Threshold) ||
                 (rule.Operator == AutoRuleOperator.LessThan && x.MinThreshold == rule.Threshold) ||
                 (rule.Operator == AutoRuleOperator.LessThanOrEqual && x.MinThreshold == rule.Threshold)), ct);
            if (!alertRuleEnabled) continue;

            var readingQuery = db.TelemetryReadings.AsNoTracking().Where(x => x.ZoneId == zoneId && x.ParameterCode == rule.ParameterCode);
            if (targetDeviceId.HasValue) readingQuery = readingQuery.Where(x => x.DeviceId == targetDeviceId.Value);
            var reading = await readingQuery.OrderByDescending(x => x.CapturedAtUtc).FirstOrDefaultAsync(ct);
            if (targetDeviceId.HasValue && reading is null) continue;
            if (reading is null || reading.CapturedAtUtc < now - ConnectivityWindow) { rule.ConditionTrueSinceUtc = null; continue; }
            var violates = rule.Operator switch { AutoRuleOperator.LessThan => reading.Value < rule.Threshold, AutoRuleOperator.LessThanOrEqual => reading.Value <= rule.Threshold, AutoRuleOperator.GreaterThan => reading.Value > rule.Threshold, _ => reading.Value >= rule.Threshold };
            if (!violates) { rule.ConditionTrueSinceUtc = null; continue; } rule.ConditionTrueSinceUtc ??= reading.CapturedAtUtc; if (now - rule.ConditionTrueSinceUtc < TimeSpan.FromMinutes(rule.ConditionDurationMinutes) || rule.LastTriggeredAtUtc?.AddMinutes(rule.CooldownMinutes) > now || await HasActiveManualAsync(zoneId, now, ct)) continue;
            var actuator = await ActuatorAsync(zoneId, rule.ActuatorId, ct);
            if (rule.Action == ActuatorCommandAction.TurnOn &&
                (actuator.EmergencyLocked || actuator.AutomationHoldUntilUtc > now ||
                 rule.DurationSeconds > Math.Min(1800, actuator.MaxDurationMinutes * 60))) continue;
            if (rule.Action == ActuatorCommandAction.TurnOn &&
                (await db.ControlSchedules.AnyAsync(x => x.ZoneId == zoneId && x.ActuatorId == rule.ActuatorId && x.IsActive && x.ArchivedAtUtc == null && x.NextRunAtUtc <= now, ct)
                 || !await AutomatedGuardsPassAsync(actuator, rule.EnableRainDelay, rule.RainThresholdPercent, rule.Action, ct))) continue;
            var key = $"rule:{rule.Id:N}:{reading.Id:N}"; if (await db.ActuatorCommands.AnyAsync(x => x.TenantId == rule.TenantId && x.IdempotencyKey == key, ct)) continue;
            var command = BuildCommand(actuator, rule.TenantId, null, CommandTriggerSource.AutoRule, rule.Action, rule.DurationSeconds, key, null, now); command.AutoRuleId = rule.Id; var ruleSeasonId = await ActiveSeasonIdAsync(zoneId, ct); command.AlertId = await db.Alerts.Where(x => x.ZoneId == zoneId && x.DeviceId == actuator.DeviceId && x.ParameterCode == rule.ParameterCode && x.Status != AlertStatus.Resolved).OrderByDescending(x => x.CreatedAtUtc).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct); db.ActuatorCommands.Add(command); SeasonLinkIndex.LinkCommand(db, command, ruleSeasonId); rule.LastTriggeredAtUtc = now; rule.ConditionTrueSinceUtc = null; await db.SaveChangesAsync(ct); await DispatchAsync(command, ct);

            // Auto-control trước đây chỉ tạo ActuatorCommand nên relay chạy
            // nhưng Owner không nhận được notification. Ghi nhận đúng sự kiện
            // phát lệnh để có thể đối soát trên chuông thông báo.
            var zone = await db.Zones.Include(z => z.Field).ThenInclude(f => f.Farm).SingleAsync(z => z.Id == zoneId, ct);
            var recipients = await db.AppUsers.AsNoTracking()
                .Where(u => u.TenantId == rule.TenantId && (u.Role == UserRole.FarmOwner ||
                    (u.Role == UserRole.Farmer && u.ZoneAccesses.Any(a => a.ZoneId == zoneId))))
                .Select(u => u.Id).ToListAsync(ct);
            foreach (var recipientId in recipients)
            {
                var succeeded = command.Status is ActuatorCommandStatus.Sent or ActuatorCommandStatus.Acknowledged;
                await notifications.CreateNotificationAsync(new(
                    recipientId, rule.TenantId,
                    succeeded ? $"Thiết bị tự động đã kích hoạt tại {zone.Name}" : $"Thiết bị tự động không phản hồi tại {zone.Name}",
                    succeeded
                        ? $"Đã phát lệnh {rule.Action} cho {actuator.ActuatorType}, thời gian {rule.DurationSeconds} giây do điều kiện cảnh báo vượt ngưỡng."
                        : $"Không thể hoàn tất lệnh {rule.Action} cho {actuator.ActuatorType}. Mã lỗi: {command.ErrorCode ?? "UNKNOWN"}.",
                    NotificationType.Alert, AlertSeverity.Warning, "/owner/alerts", command.Id.ToString(), SuppressIfUnread: true), ct);
            }
            fired++;
        }
        fired += await EvaluateAlertActionsAsync(zoneId, now, ct);
        await db.SaveChangesAsync(ct); return fired;
    }

    private async Task<int> EvaluateAlertActionsAsync(Guid zoneId, DateTime now, CancellationToken ct)
    {
        var alerts = await db.Alerts.AsNoTracking().Include(x => x.AlertRule)
            .Where(x => x.ZoneId == zoneId && x.Status == AlertStatus.Open && x.AlertRule.IsActive &&
                x.AlertRule.ArchivedAtUtc == null && x.AlertRule.ActionActuatorId != null &&
                db.PlantingSeasons.Any(season => season.Id == x.PlantingSeasonId &&
                    season.Status == PlantingSeasonStatus.InProgress && season.CurrentGrowthStageId == x.GrowthStageId))
            .OrderByDescending(x => x.Severity).ThenBy(x => x.CreatedAtUtc).ToListAsync(ct);
        var fired = 0;
        foreach (var alert in alerts)
        {
            var rule = alert.AlertRule;
            if (rule.ActionAboveMaximum ? alert.ObservedValue <= alert.MaxThreshold : alert.ObservedValue >= alert.MinThreshold)
                continue;
            var reading = await db.TelemetryReadings.AsNoTracking()
                .Where(x => x.DeviceId == alert.DeviceId && x.ZoneId == zoneId && x.ParameterCode == alert.ParameterCode)
                .OrderByDescending(x => x.CapturedAtUtc).FirstOrDefaultAsync(ct);
            if (reading is null || reading.CapturedAtUtc < now - ConnectivityWindow ||
                (rule.ActionAboveMaximum ? reading.Value <= rule.MaxThreshold : reading.Value >= rule.MinThreshold))
                continue;

            if (await db.TelemetryReadings.AsNoTracking().AnyAsync(x => x.DeviceId == alert.DeviceId &&
                x.ZoneId == zoneId && x.ParameterCode == alert.ParameterCode && x.ReceivedAtUtc >= alert.CreatedAtUtc &&
                (rule.ActionAboveMaximum ? x.Value <= rule.MaxThreshold : x.Value >= rule.MinThreshold), ct))
                continue;

            var prefix = $"alert-action:{alert.Id:N}:";
            var attempts = db.ActuatorCommands.Where(x => x.AlertId == alert.Id && x.IdempotencyKey.StartsWith(prefix));
            var count = await attempts.CountAsync(ct);
            if (count >= rule.MaxActionAttempts) continue;
            var last = await attempts.OrderByDescending(x => x.QueuedAtUtc).FirstOrDefaultAsync(ct);
            if (last is not null && (last.QueuedAtUtc.AddMinutes(rule.ActionIntervalMinutes) > now ||
                last.Status is ActuatorCommandStatus.Pending or ActuatorCommandStatus.Sent ||
                last.ExecutionEndsAtUtc > now)) continue;
            if (await HasActiveManualAsync(zoneId, now, ct)) continue;

            var actuator = await db.DeviceActuators.Include(x => x.Device)
                .SingleOrDefaultAsync(x => x.Id == rule.ActionActuatorId && x.Device.ZoneId == zoneId
                    && x.Device.Status != DeviceStatus.Decommissioned && x.Device.DecommissionedAtUtc == null, ct);
            if (actuator is null) continue;
            var duration = rule.ActuatorAction == ActuatorCommandAction.TurnOff ? 1 : rule.ActionDurationSeconds;
            if (rule.ActuatorAction == ActuatorCommandAction.TurnOn &&
                (actuator.EmergencyLocked || actuator.AutomationHoldUntilUtc > now ||
                 duration > Math.Min(1800, actuator.MaxDurationMinutes * 60) ||
                 await db.ControlSchedules.AnyAsync(x => x.ZoneId == zoneId && x.ActuatorId == actuator.Id &&
                    x.IsActive && x.ArchivedAtUtc == null && x.NextRunAtUtc <= now, ct))) continue;
            if (!await AutomatedGuardsPassAsync(actuator, true, 70, rule.ActuatorAction, ct)) continue;

            var command = BuildCommand(actuator, alert.TenantId, null, CommandTriggerSource.AutoRule,
                rule.ActuatorAction, duration, $"{prefix}{count + 1}", null, now);
            command.AlertId = alert.Id;
            var alertSeasonId = alert.PlantingSeasonId != Guid.Empty ? alert.PlantingSeasonId : await ActiveSeasonIdAsync(zoneId, ct);
            db.ActuatorCommands.Add(command);
            SeasonLinkIndex.LinkCommand(db, command, alertSeasonId);
            db.Set<AlertHistoryEvent>().Add(new()
            {
                AlertId = alert.Id,
                EventType = AlertEventType.ActionQueued,
                ActionTaken = rule.ActuatorAction.ToString(),
                Notes = $"{count + 1}/{rule.MaxActionAttempts}"
            });
            await db.SaveChangesAsync(ct);
            await DispatchAsync(command, ct);
            fired++;
        }
        return fired;
    }

    private async Task DispatchAsync(ActuatorCommand command, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (command.Action == ActuatorCommandAction.TurnOn &&
            await db.DeviceActuators.AsNoTracking().AnyAsync(x => x.Id == command.ActuatorId && x.EmergencyLocked, ct))
        {
            Fail(command, "EMERGENCY_LOCKED", "Thiết bị đang bị khóa dừng khẩn cấp.", now);
            await db.SaveChangesAsync(ct);
            return;
        }
        if (command.Action == ActuatorCommandAction.TurnOn)
        {
            var target = await db.DeviceActuators.AsNoTracking().SingleAsync(x => x.Id == command.ActuatorId, ct);
            if (IsPump(target) && target.RatedPowerWatt >= 500)
            {
                var activeInFarm = await CommandsAfterLastConfirmedStop().AsNoTracking().Include(x => x.Actuator)
                    .Where(x => x.Id != command.Id && x.ActuatorId != command.ActuatorId && x.FarmId == command.FarmId &&
                        x.Action == ActuatorCommandAction.TurnOn && x.Actuator.RatedPowerWatt >= 500 &&
                        (x.Status == ActuatorCommandStatus.Pending || x.Status == ActuatorCommandStatus.Sent ||
                         (x.Status == ActuatorCommandStatus.Acknowledged && x.ExecutionEndsAtUtc > now))).ToListAsync(ct);
                if (activeInFarm.Any(x => IsPump(x.Actuator)))
                {
                    Fail(command, "POWER_INTERLOCK", "Không thể bật đồng thời hai bơm công suất từ 500 W trong cùng trang trại.", now);
                    AddEvent(command, CommandEventKind.Feedback, command.Status, now, command.ErrorMessage);
                    await db.SaveChangesAsync(ct);
                    return;
                }
            }
        }
        var envelope = new CommandDispatchEnvelope(command.Id, command.GatewayId, command.DeviceId, command.ActuatorId, command.Action, command.DurationSeconds, command.Action == ActuatorCommandAction.TurnOff ? now + FeedbackTimeout : now.AddSeconds(command.DurationSeconds));
        // Tắt phải đi qua kênh dừng khẩn cấp để không bị xếp sau lệnh Bật/failsafe.
        var result = command.Action == ActuatorCommandAction.TurnOff
            ? await transport.PublishEmergencyStopAsync(envelope, ct)
            : await transport.PublishAsync(envelope, ct);
        if (!result.Published) { Fail(command, result.ErrorCode ?? "TRANSPORT_UNAVAILABLE", result.ErrorMessage ?? "MQTT downlink was not published.", now); AddEvent(command, CommandEventKind.TransportFailure, command.Status, now, command.ErrorMessage); }
        else
        {
            command.Status = ActuatorCommandStatus.Sent;
            command.SentAtUtc = now;
            command.AckDeadlineAtUtc = now + FeedbackTimeout;
            AddEvent(command, CommandEventKind.Published, command.Status, now,
                CommandDeliveryAudit.Describe(result.DeliveryPath, "Downlink published; awaiting authenticated device feedback."));
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task<bool> RequestStopAsync(ActuatorCommand command, string reason, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime; var result = await transport.PublishEmergencyStopAsync(new(command.Id, command.GatewayId, command.DeviceId, command.ActuatorId, ActuatorCommandAction.TurnOff, 1, now.AddSeconds(30)), ct);
        AddEvent(command, result.Published ? CommandEventKind.CancellationRequested : CommandEventKind.TransportFailure, command.Status, now, result.Published ? reason : result.ErrorMessage); if (result.Published) { command.CancellationRequestedAtUtc = now; command.AckDeadlineAtUtc = now + FeedbackTimeout; } await db.SaveChangesAsync(ct); return result.Published;
    }

    private async Task<string?> GetScheduleBlockReasonAsync(ControlSchedule schedule, DeviceActuator actuator, DateTime now, CancellationToken ct)
    {
        if (actuator.EmergencyLocked) return "Bỏ qua vì đang khóa dừng khẩn cấp.";
        if (schedule.DurationSeconds > Math.Min(1800, actuator.MaxDurationMinutes * 60)) return "Bỏ qua vì vượt thời lượng cho phép của thiết bị.";
        if (actuator.AutomationHoldUntilUtc > now) return "Bỏ qua vì đang tạm giữ tự động.";
        if (await HasActiveManualAsync(schedule.ZoneId, now, ct)) return "Bỏ qua vì đang điều khiển thủ công.";
        try
        {
            await EnsureReadyAsync(actuator.DeviceId, ct);
            await EnsureRainAsync(actuator, schedule.EnableRainDelay, schedule.RainThresholdPercent, ActuatorCommandAction.TurnOn, ct);
            return (await ActiveCommandsAsync(actuator, now, ct)).Count > 0 ? "Bỏ qua vì có lệnh đang hoạt động." : null;
        }
        catch (ResourceConflictException exception)
        {
            return exception.Message;
        }
    }

    private async Task<bool> AutomatedGuardsPassAsync(DeviceActuator actuator, bool rainDelay, decimal rainThreshold, ActuatorCommandAction action, CancellationToken ct)
    { try { await EnsureReadyAsync(actuator.DeviceId, ct); await EnsureRainAsync(actuator, rainDelay, rainThreshold, action, ct); var active = await ActiveCommandsAsync(actuator, clock.GetUtcNow().UtcDateTime, ct); return active.Count == 0; } catch (ResourceConflictException) { return false; } }

    private async Task EnsureReadyAsync(Guid deviceId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime; 
        var device = await db.Devices.AsNoTracking().SingleAsync(x => x.Id == deviceId, ct); 
        if (device.Status is DeviceStatus.Offline or DeviceStatus.MaintenanceRequired or DeviceStatus.Decommissioned) 
            throw new ResourceConflictException("Thiết bị hiện không sẵn sàng để nhận lệnh điều khiển.");

        var telemetry = await db.TelemetryReadings.AsNoTracking().AnyAsync(x => x.CapturedAtUtc >= now - ConnectivityWindow && (x.DeviceId == deviceId || (device.ZoneId != null && x.ZoneId == device.ZoneId)), ct);
        if (!telemetry)
            throw new ResourceConflictException("Thiết bị chưa có dữ liệu cảm biến mới trong 5 phút qua.");
    }

    /// <summary>Không chặn tưới khi có dự báo mưa; chỉ gửi thông báo cảnh báo cho chủ trang trại và nông dân phụ trách Zone.</summary>
    private async Task EnsureRainAsync(DeviceActuator actuator, bool enabled, decimal threshold, ActuatorCommandAction action, CancellationToken ct)
    {
        _ = enabled;
        if (action != ActuatorCommandAction.TurnOn || !IsPump(actuator) || !actuator.Device.ZoneId.HasValue) return;
        try
        {
            var effectiveThreshold = threshold > 0
                ? threshold
                : await PlatformSettingsStore.GetDecimalAsync(db, PlatformSettingKeys.RainGuardThresholdPercent, ct);
            var forecast = await rain.GetAsync(actuator.Device.FarmId, ct);
            if (!forecast.Available || !forecast.ProbabilityPercent.HasValue || forecast.ProbabilityPercent.Value < effectiveThreshold)
                return;

            var zoneId = actuator.Device.ZoneId.Value;
            var zoneInfo = await db.Zones.AsNoTracking()
                .Where(z => z.Id == zoneId)
                .Select(z => new { z.Name, z.Field.Farm.TenantId })
                .SingleOrDefaultAsync(ct);
            if (zoneInfo is null) return;

            var recipients = await db.AppUsers.AsNoTracking()
                .Where(u => u.TenantId == zoneInfo.TenantId && u.Status == AccountStatus.Active &&
                    (u.Role == UserRole.FarmOwner || (u.Role == UserRole.Farmer && u.ZoneAccesses.Any(a => a.ZoneId == zoneId))))
                .Select(u => new { u.Id, u.Role })
                .ToListAsync(ct);
            var now = clock.GetUtcNow().UtcDateTime;
            var refKey = $"rain-warn:{zoneId:N}:{now:yyyyMMddHH}";
            var title = $"Cảnh báo dự báo mưa khi tưới tại {zoneInfo.Name}";
            var body = $"Dự báo xác suất mưa đạt {forecast.ProbabilityPercent.Value:0}% (ngưỡng cảnh báo {effectiveThreshold:0}%). Lệnh tưới vẫn tiếp tục chạy — bạn có thể kiểm tra và dừng bơm nếu cần.";
            foreach (var recipient in recipients)
            {
                var targetUrl = recipient.Role == UserRole.Farmer ? "/farmer/zones" : "/owner/schedules";
                await notifications.CreateNotificationAsync(new(
                    recipient.Id, zoneInfo.TenantId, title, body,
                    NotificationType.Alert, AlertSeverity.Warning, targetUrl, refKey, SuppressIfUnread: true), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            // Lỗi đọc thời tiết hoặc gửi thông báo không bao giờ được chặn lệnh tưới.
        }
    }

    private IQueryable<ActuatorCommand> CommandsAfterLastConfirmedStop() =>
        db.ActuatorCommands.Where(command => command.Action != ActuatorCommandAction.TurnOn ||
            !db.ActuatorCommands.Any(stop => stop.ActuatorId == command.ActuatorId &&
                stop.Action == ActuatorCommandAction.TurnOff && stop.SentAtUtc != null && stop.QueuedAtUtc >= command.QueuedAtUtc &&
                (stop.Status == ActuatorCommandStatus.Acknowledged || stop.Status == ActuatorCommandStatus.Cancelled)));

    private async Task<List<ActuatorCommand>> ActiveCommandsAsync(DeviceActuator target, DateTime now, CancellationToken ct)
    { var commands = await CommandsAfterLastConfirmedStop().Include(x => x.Events).Include(x => x.Actuator).Where(x => x.ZoneId == target.Device.ZoneId && x.Action == ActuatorCommandAction.TurnOn && (x.Status == ActuatorCommandStatus.Pending || x.Status == ActuatorCommandStatus.Sent || (x.Status == ActuatorCommandStatus.Acknowledged && x.ExecutionEndsAtUtc > now))).ToListAsync(ct); return IsPump(target) ? commands.Where(x => IsPump(x.Actuator)).ToList() : commands.Where(x => x.ActuatorId == target.Id).ToList(); }
    private Task<bool> HasActiveManualAsync(Guid zoneId, DateTime now, CancellationToken ct) => CommandsAfterLastConfirmedStop().AnyAsync(x => x.ZoneId == zoneId && x.TriggerSource == CommandTriggerSource.Manual && ((x.Status == ActuatorCommandStatus.Pending || x.Status == ActuatorCommandStatus.Sent) && x.AckDeadlineAtUtc.HasValue && x.AckDeadlineAtUtc > now || x.Status == ActuatorCommandStatus.Acknowledged && x.ExecutionEndsAtUtc > now), ct);

    private ActuatorCommand BuildCommand(DeviceActuator actuator, Guid tenantId, Guid? userId, CommandTriggerSource source, ActuatorCommandAction action, int duration, string key, string? notes, DateTime now)
    { var command = new ActuatorCommand { TenantId = tenantId, FarmId = actuator.Device.FarmId, ZoneId = actuator.Device.ZoneId!.Value, ActuatorId = actuator.Id, DeviceId = actuator.DeviceId, GatewayId = actuator.Device.GatewayId, TriggeredByUserId = userId, TriggerSource = source, Action = action, DurationSeconds = duration, IdempotencyKey = key, Notes = Optional(notes, 1000), QueuedAtUtc = now }; AddEvent(command, CommandEventKind.Created, command.Status, now, $"Created from {source}."); return command; }
    private static void Fail(ActuatorCommand command, string code, string message, DateTime now) { command.Status = ActuatorCommandStatus.Failed; command.ErrorCode = code; command.ErrorMessage = message; command.TerminalAtUtc = now; }
    private void AddEvent(ActuatorCommand command, CommandEventKind kind, ActuatorCommandStatus status, DateTime at, string? detail = null, string? observed = null)
    {
        var item = new ActuatorCommandEvent { CommandId = command.Id, EventKind = kind, Status = status, OccurredAtUtc = at, Detail = detail, ObservedState = observed };
        if (db.Entry(command).State is EntityState.Detached or EntityState.Added) command.Events.Add(item); else db.ActuatorCommandEvents.Add(item);
    }

    private async Task EnsureScheduleDoesNotOverlapAsync(Guid zoneId, Guid? excluding, CronSpec candidate, int duration, string timeZone, CancellationToken ct)
    { var existing = await db.ControlSchedules.AsNoTracking().Where(x => x.ZoneId == zoneId && x.IsActive && x.ArchivedAtUtc == null && x.Id != excluding).ToListAsync(ct); var from = clock.GetUtcNow().UtcDateTime; var candidateRuns = candidate.NextMany(from, timeZone, 8); foreach (var schedule in existing) { var otherRuns = CronSpec.Parse(schedule.CronExpression).NextMany(from, timeZone, 8); if (candidateRuns.Any(a => otherRuns.Any(b => a < b.AddSeconds(schedule.DurationSeconds) && b < a.AddSeconds(duration)))) throw new ResourceConflictException("Schedule overlaps another active schedule in this Zone."); } }
    private async Task<Zone> EnsureOwnerZoneAsync(Guid userId, Guid tenantId, Guid zoneId, CancellationToken ct) { var zone = await ZoneAsync(zoneId, tenantId, ct); var user = await db.AppUsers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == userId, ct) ?? throw new AuthorizationException(); if (user.Role != UserRole.FarmOwner || user.TenantId != tenantId) throw new AuthorizationException(); return zone; }
    private async Task<Zone> EnsureZoneReadAsync(Guid userId, Guid tenantId, Guid zoneId, CancellationToken ct) { var zone = await ZoneAsync(zoneId, tenantId, ct); var user = await db.AppUsers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == userId, ct) ?? throw new AuthorizationException(); if (user.TenantId != tenantId) throw new AuthorizationException(); if (user.Role == UserRole.FarmOwner) return zone; if (user.Role != UserRole.Farmer || !await db.UserZoneAccesses.AnyAsync(x => x.AppUserId == userId && x.ZoneId == zoneId, ct)) throw new AuthorizationException("Farmer is not assigned to this Zone."); return zone; }
    private Task<Guid?> ActiveSeasonIdAsync(Guid zoneId, CancellationToken ct) =>
        db.PlantingSeasons.AsNoTracking()
            .Where(x => x.ZoneId == zoneId && x.Status == PlantingSeasonStatus.InProgress)
            .OrderByDescending(x => x.StartDate)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(ct);
    private async Task EnsureZoneControlAsync(Guid userId, Guid tenantId, Guid zoneId, CancellationToken ct) { await EnsureZoneReadAsync(userId, tenantId, zoneId, ct); var user = await db.AppUsers.AsNoTracking().SingleAsync(x => x.Id == userId, ct); if (user.Role == UserRole.Farmer && !await db.UserZoneAccesses.AnyAsync(x => x.AppUserId == userId && x.ZoneId == zoneId && x.CanControl, ct)) throw new AuthorizationException("Farmer does not have control permission for this Zone."); }
    private async Task<Zone> ZoneAsync(Guid zoneId, Guid tenantId, CancellationToken ct) => await db.Zones.Include(x => x.Field).ThenInclude(x => x.Farm).SingleOrDefaultAsync(x => x.Id == zoneId && x.Field.Farm.TenantId == tenantId, ct) ?? throw new ResourceNotFoundException("Zone was not found.");
    private async Task<DeviceActuator> ActuatorAsync(Guid zoneId, Guid actuatorId, CancellationToken ct) => await db.DeviceActuators.Include(x => x.Device).SingleOrDefaultAsync(x => x.Id == actuatorId && x.Device.ZoneId == zoneId && x.Device.Status != DeviceStatus.Decommissioned && x.Device.DecommissionedAtUtc == null, ct) ?? throw new ResourceNotFoundException("Actuator was not found in this Zone.");
    private async Task<ControlSchedule> ScheduleAsync(Guid zoneId, Guid id, CancellationToken ct) => await db.ControlSchedules.SingleOrDefaultAsync(x => x.Id == id && x.ZoneId == zoneId && x.ArchivedAtUtc == null, ct) ?? throw new ResourceNotFoundException("Schedule was not found.");
    private async Task<AutoControlRule> RuleAsync(Guid zoneId, Guid id, CancellationToken ct) => await db.AutoControlRules.SingleOrDefaultAsync(x => x.Id == id && x.ZoneId == zoneId && x.ArchivedAtUtc == null, ct) ?? throw new ResourceNotFoundException("Auto Rule was not found.");
    private async Task<ActuatorCommand> CommandAsync(Guid zoneId, Guid id, CancellationToken ct) => await db.ActuatorCommands.Include(x => x.Events).SingleOrDefaultAsync(x => x.Id == id && x.ZoneId == zoneId, ct) ?? throw new ResourceNotFoundException("Command was not found.");
    private static void ValidateDuration(int seconds, DeviceActuator actuator) { var max = Math.Min(1800, actuator.MaxDurationMinutes * 60); if (seconds < 1 || seconds > max) throw new RequestValidationException("durationSeconds", $"Duration must be between 1 and {max} seconds for this actuator."); }
    private static void ValidateRain(bool enabled, decimal threshold) { if (enabled && threshold is < 0 or > 100) throw new RequestValidationException("rainThresholdPercent", "Rain threshold must be between 0 and 100."); }
    private static void ValidateRule(int condition, int cooldown, int priority) { if (condition is < 1 or > 1440) throw new RequestValidationException("conditionDurationMinutes", "Condition duration must be 1 to 1440 minutes."); if (cooldown is < 1 or > 10080) throw new RequestValidationException("cooldownMinutes", "Cooldown must be 1 to 10080 minutes."); if (priority is < 1 or > 100) throw new RequestValidationException("priority", "Priority must be 1 to 100."); }
    private static bool IsPump(DeviceActuator actuator) => actuator.ActuatorType.Contains("pump", StringComparison.OrdinalIgnoreCase) || actuator.ActuatorType.Contains("water", StringComparison.OrdinalIgnoreCase);
    private static string Required(string? value, string field, int max) { var result = value?.Trim(); if (string.IsNullOrWhiteSpace(result) || result.Length > max) throw new RequestValidationException(field, $"{field} is required and may contain at most {max} characters."); return result; }
    private static string? Optional(string? value, int max) { var result = value?.Trim(); if (string.IsNullOrEmpty(result)) return null; if (result.Length > max) throw new RequestValidationException("value", $"Value may contain at most {max} characters."); return result; }
    private static ScheduleView ToView(ControlSchedule x, string? timeZone = null, Guid? plantingSeasonId = null, string? plantingSeasonName = null) => new(x.Id, x.ZoneId, x.ActuatorId, x.Name, x.CronExpression, x.DurationSeconds, x.EnableRainDelay, x.RainThresholdPercent, x.IsActive, x.NextRunAtUtc, plantingSeasonId, timeZone, plantingSeasonName);
    private static AutoRuleView ToView(AutoControlRule x) => new(x.Id, x.ZoneId, x.Name, x.ParameterCode, x.Operator, x.Threshold, x.ConditionDurationMinutes, x.ActuatorId, x.Action, x.DurationSeconds, x.Priority, x.CooldownMinutes, x.EnableRainDelay, x.RainThresholdPercent, x.IsActive, x.LastTriggeredAtUtc);
    private static ActuatorCommandView ToView(ActuatorCommand x, Guid? plantingSeasonId = null, string? plantingSeasonName = null) => new(x.Id, x.ZoneId, x.ActuatorId, x.DeviceId, x.TriggerSource, x.TriggeredByUserId, x.Action, x.DurationSeconds, x.Status, x.QueuedAtUtc, x.SentAtUtc, x.AcknowledgedAtUtc, x.ExecutionEndsAtUtc, x.CancellationRequestedAtUtc, x.ObservedState, x.ErrorCode, x.ErrorMessage, x.Events.OrderBy(e => e.OccurredAtUtc).Select(e => new CommandEventView(e.Id, e.EventKind, e.Status, e.OccurredAtUtc, e.Detail, e.ObservedState)).ToList(), plantingSeasonId, plantingSeasonName);

    private sealed record CronSpec(int? Minute, int? Hour, string Expression)
    {
        public static CronSpec Parse(string value) { var parts = value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries); if (parts.Length != 5 || parts.Skip(2).Any(x => x != "*")) throw new RequestValidationException("cronExpression", "Control v1 requires five fields with wildcard day, month and weekday."); return new(ParsePart(parts[0], 0, 59), ParsePart(parts[1], 0, 23), string.Join(' ', parts)); }
        private static int? ParsePart(string value, int min, int max) { if (value == "*") return null; if (!int.TryParse(value, out var number) || number < min || number > max) throw new RequestValidationException("cronExpression", "Minute or hour is outside its valid range."); return number; }
        public DateTime Next(DateTime afterUtc, string zoneId) { var tz = GetTimeZone(zoneId); var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(afterUtc, DateTimeKind.Utc), tz); var probe = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0, DateTimeKind.Unspecified).AddMinutes(1); for (var i = 0; i < 60 * 24 * 370; i++, probe = probe.AddMinutes(1)) if ((!Minute.HasValue || probe.Minute == Minute) && (!Hour.HasValue || probe.Hour == Hour)) return TimeZoneInfo.ConvertTimeToUtc(probe, tz); throw new RequestValidationException("cronExpression", "No occurrence found in the next year."); }
        public List<DateTime> NextMany(DateTime afterUtc, string zoneId, int count) { var result = new List<DateTime>(); var cursor = afterUtc; for (var i = 0; i < count; i++) { cursor = Next(cursor, zoneId); result.Add(cursor); } return result; }
        private static TimeZoneInfo GetTimeZone(string id) { try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch (TimeZoneNotFoundException) { throw new RequestValidationException("timeZone", "Farm timezone is not recognized by the server."); } }
    }
}
