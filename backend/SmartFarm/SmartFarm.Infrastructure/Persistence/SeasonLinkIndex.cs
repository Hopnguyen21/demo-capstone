using Microsoft.EntityFrameworkCore;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;

namespace SmartFarm.Infrastructure.Persistence;

/// <summary>
/// Helper Code-First để ghi và tra cứu liên kết mùa vụ (ScopeId = PlantingSeasonId) trong bảng season_activity_index
/// thay vì lưu cột planting_season_id trực tiếp trên FarmTask, ControlSchedule, ActuatorCommand.
/// </summary>
internal static class SeasonLinkIndex
{
    public static void LinkTask(SmartFarmDbContext db, FarmTask task, Guid? plantingSeasonId)
    {
        if (!plantingSeasonId.HasValue) return;
        db.SeasonActivityIndexes.Add(new SeasonActivityIndex
        {
            Kind = SeasonActivityKinds.TaskLink,
            SourceId = task.Id,
            ScopeId = plantingSeasonId.Value,
            OccurredAtUtc = task.CreatedAtUtc == default ? DateTime.UtcNow : task.CreatedAtUtc,
            TenantId = task.TenantId,
            ZoneId = task.ZoneId,
            ActorUserId = task.CreatedByOwnerId,
        });
    }

    public static void LinkSchedule(SmartFarmDbContext db, ControlSchedule schedule, Guid? plantingSeasonId, Guid? activeSeasonIdForZoneHistory = null)
    {
        var occurredAt = schedule.CreatedAtUtc == default ? DateTime.UtcNow : schedule.CreatedAtUtc;
        if (plantingSeasonId.HasValue)
        {
            db.SeasonActivityIndexes.Add(new SeasonActivityIndex
            {
                Kind = SeasonActivityKinds.Schedule,
                SourceId = schedule.Id,
                ScopeId = plantingSeasonId.Value,
                OccurredAtUtc = occurredAt,
                TenantId = schedule.TenantId,
                ZoneId = schedule.ZoneId,
                ActuatorId = schedule.ActuatorId,
            });
        }
        else if (activeSeasonIdForZoneHistory.HasValue)
        {
            db.SeasonActivityIndexes.Add(new SeasonActivityIndex
            {
                Kind = SeasonActivityKinds.ScheduleZoneLink,
                SourceId = schedule.Id,
                ScopeId = activeSeasonIdForZoneHistory.Value,
                OccurredAtUtc = occurredAt,
                TenantId = schedule.TenantId,
                ZoneId = schedule.ZoneId,
                ActuatorId = schedule.ActuatorId,
            });
        }
    }

    public static void LinkCommand(SmartFarmDbContext db, ActuatorCommand command, Guid? plantingSeasonId)
    {
        if (!plantingSeasonId.HasValue) return;
        var kind = command.Action == ActuatorCommandAction.TurnOn
            ? SeasonActivityKinds.Run
            : SeasonActivityKinds.Stop;
        var occurredAt = command.Action == ActuatorCommandAction.TurnOn
            ? (command.ScheduledAtUtc ?? (command.QueuedAtUtc == default ? DateTime.UtcNow : command.QueuedAtUtc))
            : (command.QueuedAtUtc == default ? DateTime.UtcNow : command.QueuedAtUtc);
        db.SeasonActivityIndexes.Add(new SeasonActivityIndex
        {
            Kind = kind,
            SourceId = command.Id,
            ScopeId = plantingSeasonId.Value,
            OccurredAtUtc = occurredAt,
            TenantId = command.TenantId,
            ZoneId = command.ZoneId,
            ActuatorId = command.ActuatorId,
            ScheduleId = command.ScheduleId,
            ActorUserId = command.TriggeredByUserId,
        });
    }

    public static void RecordScheduleEvent(SmartFarmDbContext db, ControlSchedule schedule, Guid? seasonId, ControlScheduleEventType type, Guid? actorUserId, string? detail)
    {
        if (!seasonId.HasValue) return;
        db.SeasonActivityIndexes.Add(new SeasonActivityIndex
        {
            Kind = SeasonActivityKinds.ScheduleEvent,
            SourceId = Guid.NewGuid(),
            ScopeId = seasonId.Value,
            OccurredAtUtc = DateTime.UtcNow,
            TenantId = schedule.TenantId,
            ZoneId = schedule.ZoneId,
            ActuatorId = schedule.ActuatorId,
            ScheduleId = schedule.Id,
            ActorUserId = actorUserId,
            EventType = type.ToString(),
            Detail = detail is { Length: > 1000 } ? detail[..1000] : detail,
        });
    }

    public static void RecordHarvest(SmartFarmDbContext db, Guid seasonId, Guid? actorUserId, decimal totalYieldKg, string? notes)
    {
        var trimmed = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        db.SeasonActivityIndexes.Add(new SeasonActivityIndex
        {
            Kind = SeasonActivityKinds.YieldRecorded,
            SourceId = Guid.NewGuid(),
            ScopeId = seasonId,
            OccurredAtUtc = DateTime.UtcNow,
            ActorUserId = actorUserId,
            Quantity = totalYieldKg,
            Detail = trimmed is { Length: > 1000 } ? trimmed[..1000] : trimmed,
        });
    }

    public static void RecordIrrigationPlanEvent(SmartFarmDbContext db, Guid seasonId, Guid? actorUserId, SeasonIrrigationPlanEventType type, IEnumerable<int>? dayNumbers = null)
    {
        var days = dayNumbers is null ? null : string.Join(",", dayNumbers.Distinct().OrderBy(x => x));
        db.SeasonActivityIndexes.Add(new SeasonActivityIndex
        {
            Kind = SeasonActivityKinds.PlanEvent,
            SourceId = Guid.NewGuid(),
            ScopeId = seasonId,
            OccurredAtUtc = DateTime.UtcNow,
            ActorUserId = actorUserId,
            EventType = type.ToString(),
            Detail = string.IsNullOrEmpty(days) ? null : days,
        });
    }

    public static Task<Guid?> GetTaskSeasonIdAsync(SmartFarmDbContext db, Guid taskId, CancellationToken ct) =>
        db.SeasonActivityIndexes.AsNoTracking()
            .Where(x => x.Kind == SeasonActivityKinds.TaskLink && x.SourceId == taskId)
            .Select(x => (Guid?)x.ScopeId)
            .FirstOrDefaultAsync(ct);

    public static Task<Guid?> GetScheduleSeasonIdAsync(SmartFarmDbContext db, Guid scheduleId, CancellationToken ct) =>
        db.SeasonActivityIndexes.AsNoTracking()
            .Where(x => x.Kind == SeasonActivityKinds.Schedule && x.SourceId == scheduleId)
            .Select(x => (Guid?)x.ScopeId)
            .FirstOrDefaultAsync(ct);

    public static Task<Guid?> GetCommandSeasonIdAsync(SmartFarmDbContext db, Guid commandId, CancellationToken ct) =>
        db.SeasonActivityIndexes.AsNoTracking()
            .Where(x => (x.Kind == SeasonActivityKinds.Run || x.Kind == SeasonActivityKinds.Stop) && x.SourceId == commandId)
            .Select(x => (Guid?)x.ScopeId)
            .FirstOrDefaultAsync(ct);

    public static async Task<Dictionary<Guid, Guid>> GetTaskSeasonIdsAsync(SmartFarmDbContext db, IReadOnlyCollection<Guid> taskIds, CancellationToken ct)
    {
        if (taskIds.Count == 0) return new Dictionary<Guid, Guid>();
        var rows = await db.SeasonActivityIndexes.AsNoTracking()
            .Where(x => x.Kind == SeasonActivityKinds.TaskLink && taskIds.Contains(x.SourceId))
            .Select(x => new { x.SourceId, x.ScopeId })
            .ToListAsync(ct);
        return rows.GroupBy(x => x.SourceId).ToDictionary(g => g.Key, g => g.First().ScopeId);
    }

    public static async Task<Dictionary<Guid, Guid>> GetScheduleSeasonIdsAsync(SmartFarmDbContext db, IReadOnlyCollection<Guid> scheduleIds, CancellationToken ct)
    {
        if (scheduleIds.Count == 0) return new Dictionary<Guid, Guid>();
        var rows = await db.SeasonActivityIndexes.AsNoTracking()
            .Where(x => x.Kind == SeasonActivityKinds.Schedule && scheduleIds.Contains(x.SourceId))
            .Select(x => new { x.SourceId, x.ScopeId })
            .ToListAsync(ct);
        return rows.GroupBy(x => x.SourceId).ToDictionary(g => g.Key, g => g.First().ScopeId);
    }

    public static async Task<Dictionary<Guid, Guid>> GetCommandSeasonIdsAsync(SmartFarmDbContext db, IReadOnlyCollection<Guid> commandIds, CancellationToken ct)
    {
        if (commandIds.Count == 0) return new Dictionary<Guid, Guid>();
        var rows = await db.SeasonActivityIndexes.AsNoTracking()
            .Where(x => (x.Kind == SeasonActivityKinds.Run || x.Kind == SeasonActivityKinds.Stop) && commandIds.Contains(x.SourceId))
            .Select(x => new { x.SourceId, x.ScopeId })
            .ToListAsync(ct);
        return rows.GroupBy(x => x.SourceId).ToDictionary(g => g.Key, g => g.First().ScopeId);
    }
}
