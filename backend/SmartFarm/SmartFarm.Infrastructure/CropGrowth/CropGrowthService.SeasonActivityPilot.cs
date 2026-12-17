using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using SmartFarm.Application.Common.Exceptions;
using SmartFarm.Application.Features.CropGrowth;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;

namespace SmartFarm.Infrastructure.CropGrowth;

internal sealed partial class CropGrowthService
{
    private IQueryable<ActivityKey> QueryPilotActivityKeys(
        Guid tenantId, Guid zoneId, Guid seasonId, SeasonActivityCategory category, IQueryable<FarmTask> tasks,
        bool includeZoneIssues, DateTime startedAtUtc, bool seasonInProgress, DateTime? closedAtUtc,
        bool isOwner, Guid userId, int offset, int limit, IrrigationActivityCursor? after)
    {
        const string indexSql = """
            SELECT kind AS "Kind", source_id AS "SourceId", scope_id AS "ScopeId", occurred_at_utc AS "OccurredAtUtc",
                   tenant_id AS "TenantId", zone_id AS "ZoneId", actuator_id AS "ActuatorId",
                   schedule_id AS "ScheduleId", actor_user_id AS "ActorUserId"
            FROM season_activity_index
            """;
        // Keep the timestamp range indexable and use PostgreSQL's own text and UUID order for ties.
        var index = after is null
            ? dbContext.Database.SqlQueryRaw<SeasonActivityIndexRow>(indexSql)
            : dbContext.Database.SqlQueryRaw<SeasonActivityIndexRow>(indexSql + "\n" + """
                WHERE occurred_at_utc <= {0}
                    AND (occurred_at_utc < {0} OR kind > {1} OR (kind = {1} AND source_id > {2}))
                """, after.OccurredAtUtc, after.Kind, after.Id);

        var pageEnd = (long)offset + limit + 1;
        IQueryable<SeasonActivityIndexRow> rows;
        if (category == SeasonActivityCategory.Irrigation)
        {
            var pumps = dbContext.DeviceActuators.AsNoTracking()
                .Where(x => x.ActuatorType.ToLower().Contains("pump") || x.ActuatorType.ToLower().Contains("water"));
            var zonePumpSchedules = dbContext.ControlSchedules.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.ZoneId == zoneId && pumps.Any(p => p.Id == x.ActuatorId));
            var seasonRows = index.Where(x => x.ScopeId == seasonId);
            var direct = from row in seasonRows
                         join pump in pumps on row.ActuatorId equals pump.Id
                         where row.TenantId == tenantId && row.ZoneId == zoneId
                         select row;
            var changes = from row in seasonRows
                          join schedule in zonePumpSchedules on row.ScheduleId equals schedule.Id
                          where row.Kind == "ScheduleEvent"
                          select row;
            // A branch cannot contribute any row after its own first pageEnd rows to the combined page.
            rows = TakeActivityPrefix(direct.Where(x => x.Kind == "Run"), pageEnd)
                .Concat(TakeActivityPrefix(direct.Where(x => x.Kind == "Schedule" || x.Kind == "ScheduleZoneLink"), pageEnd))
                .Concat(TakeActivityPrefix(changes, pageEnd));
        }
        else if (category == SeasonActivityCategory.Material)
        {
            var zoneRows = index.Where(x => x.TenantId == tenantId && x.ZoneId == zoneId);
            var issuesDirectlyToZone = includeZoneIssues && (seasonInProgress || closedAtUtc.HasValue);
            if (offset == 0)
            {
                // The time index can stop after a few qualifying rows on the first page.
                rows = zoneRows.Where(x => (x.Kind == "Issued" && tasks.Any(t => t.Id == x.ScopeId)) ||
                    (x.Kind == "IssuedToZone" && issuesDirectlyToZone && x.ScopeId == zoneId &&
                        x.OccurredAtUtc >= startedAtUtc && (seasonInProgress || x.OccurredAtUtc <= closedAtUtc) &&
                        (isOwner || x.ActorUserId == userId)));
            }
            else
            {
                var taskIssues = from task in tasks
                                 join issue in zoneRows.Where(x => x.Kind == "Issued") on task.Id equals issue.ScopeId
                                 select issue;
                rows = TakeActivityPrefix(taskIssues, pageEnd);
                if (issuesDirectlyToZone)
                {
                    var directIssues = zoneRows.Where(x => x.Kind == "IssuedToZone" && x.ScopeId == zoneId &&
                        x.OccurredAtUtc >= startedAtUtc && (seasonInProgress || x.OccurredAtUtc <= closedAtUtc) &&
                        (isOwner || x.ActorUserId == userId));
                    rows = rows.Concat(TakeActivityPrefix(directIssues, pageEnd));
                }
            }
        }
        else if (category == SeasonActivityCategory.Task)
        {
            var taskEvents = from row in index
                             where row.ScopeId == seasonId && row.Kind == "TaskEvent"
                                && row.TenantId == tenantId && row.ZoneId == zoneId
                             join history in dbContext.FarmTaskHistory.AsNoTracking() on row.SourceId equals history.Id
                             join task in tasks on history.FarmTaskId equals task.Id
                             where isOwner || history.SubjectFarmerId == null || history.SubjectFarmerId == userId
                             select row;
            rows = TakeActivityPrefix(taskEvents, pageEnd);
        }
        else if (category == SeasonActivityCategory.Alert)
        {
            rows = TakeActivityPrefix(
                index.Where(x => x.ScopeId == seasonId && x.Kind == "AlertEvent" && x.TenantId == tenantId && x.ZoneId == zoneId),
                pageEnd);
        }
        else if (category == SeasonActivityCategory.Harvest)
        {
            rows = TakeActivityPrefix(
                index.Where(x => x.ScopeId == seasonId && x.Kind == "YieldRecorded"),
                pageEnd);
        }
        else if (category == SeasonActivityCategory.Growth)
        {
            var seasonGrowth = index.Where(x => x.ScopeId == seasonId);
            rows = TakeActivityPrefix(seasonGrowth.Where(x => x.Kind == "SeasonStarted"), pageEnd)
                .Concat(TakeActivityPrefix(seasonGrowth.Where(x => x.Kind == "SeasonClosed"), pageEnd))
                .Concat(TakeActivityPrefix(seasonGrowth.Where(x => x.Kind == "StageChanged"), pageEnd));
        }
        else if (category == SeasonActivityCategory.IrrigationPlan)
        {
            rows = TakeActivityPrefix(
                index.Where(x => x.ScopeId == seasonId && x.Kind == "PlanEvent"),
                pageEnd);
        }
        else
        {
            throw new RequestValidationException("category", "Unsupported activity index category.");
        }

        return rows.Select(x => new ActivityKey
        {
            Id = x.SourceId,
            Category = category,
            Kind = x.Kind == SeasonActivityKinds.ScheduleZoneLink ? SeasonActivityKinds.Schedule : x.Kind,
            OccurredAtUtc = x.OccurredAtUtc,
        });
    }

    private static IQueryable<SeasonActivityIndexRow> TakeActivityPrefix(IQueryable<SeasonActivityIndexRow> rows, long count) =>
        count <= int.MaxValue ? rows.OrderByDescending(x => x.OccurredAtUtc).ThenBy(x => x.SourceId).Take((int)count) : rows;

    private sealed record IrrigationActivityCursor(DateTime OccurredAtUtc, string Kind, Guid Id)
    {
        internal static string Encode(Guid seasonId, ActivityRow row) =>
            Base64UrlEncoder.Encode(FormattableString.Invariant($"1|{seasonId:N}|{row.OccurredAtUtc.Ticks}|{row.Kind}|{row.Id:N}"));

        internal static IrrigationActivityCursor Decode(string token, Guid seasonId)
        {
            if (token.Length <= 160)
            {
                try
                {
                    var fields = Base64UrlEncoder.Decode(token).Split('|');
                    if (fields.Length == 5 && fields[0] == "1" &&
                        Guid.TryParseExact(fields[1], "N", out var scope) && scope == seasonId &&
                        long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) &&
                        ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks &&
                        fields[3] is "Run" or "Schedule" or "ScheduleEvent" &&
                        Guid.TryParseExact(fields[4], "N", out var id))
                        return new IrrigationActivityCursor(new DateTime(ticks, DateTimeKind.Utc), fields[3], id);
                }
                catch (FormatException)
                {
                    // Invalid base64url uses the same validation response as an invalid key.
                }
            }

            throw new RequestValidationException("cursor", "Invalid irrigation cursor for this planting season.");
        }
    }

    // Apply authorization and paging before hydrating the selected rows and actors in the same DB statement.
    private IQueryable<ActivityRow> QueryPilotPage(IQueryable<ActivityKey> keys, SeasonActivityCategory category)
    {
        if (category == SeasonActivityCategory.Material)
        {
            return from key in keys
                   join issue in dbContext.InventoryTransactions.AsNoTracking() on key.Id equals issue.Id
                   join task in dbContext.FarmTasks.AsNoTracking() on issue.FarmTaskId equals task.Id into taskMatch
                   from task in taskMatch.DefaultIfEmpty()
                   join actor in dbContext.AppUsers.AsNoTracking() on issue.ActorUserId equals actor.Id
                   orderby key.OccurredAtUtc descending, key.Kind, key.Id
                   select new ActivityRow
                   {
                       Id = key.Id,
                       SourceId = issue.FarmTaskId ?? issue.InventoryItemId,
                       Category = category,
                       Kind = key.Kind,
                       OccurredAtUtc = key.OccurredAtUtc,
                       Title = issue.InventoryItem.Name,
                       Detail = task == null ? issue.Notes : task.Title,
                       Quantity = issue.Quantity,
                       Unit = issue.InventoryItem.Unit,
                       TaskType = task == null ? null : (FarmTaskType?)task.TaskType,
                       ActorName = actor.FullName,
                   };
        }

        if (category == SeasonActivityCategory.Task)
        {
            return from key in keys
                   join history in dbContext.FarmTaskHistory.AsNoTracking() on key.Id equals history.Id
                   join task in dbContext.FarmTasks.AsNoTracking() on history.FarmTaskId equals task.Id
                   orderby key.OccurredAtUtc descending, key.Kind, key.Id
                   select new ActivityRow
                   {
                       Id = key.Id,
                       SourceId = task.Id,
                       Category = category,
                       Kind = key.Kind,
                       OccurredAtUtc = key.OccurredAtUtc,
                       Title = task.Title,
                       Detail = history.Notes,
                       TaskType = task.TaskType,
                       TaskEvent = history.EventType,
                       TaskStatus = history.ToStatus,
                       SubjectFarmerId = history.SubjectFarmerId ?? history.NewAssigneeId,
                   };
        }

        if (category == SeasonActivityCategory.Alert)
        {
            return from key in keys
                   join ev in dbContext.AlertHistoryEvents.AsNoTracking() on key.Id equals ev.Id
                   join alert in dbContext.Alerts.AsNoTracking() on ev.AlertId equals alert.Id
                   join actor in dbContext.AppUsers.AsNoTracking() on ev.ActorUserId equals actor.Id into actorMatch
                   from actor in actorMatch.DefaultIfEmpty()
                   orderby key.OccurredAtUtc descending, key.Kind, key.Id
                   select new ActivityRow
                   {
                       Id = key.Id,
                       SourceId = ev.AlertId,
                       Category = category,
                       Kind = key.Kind,
                       OccurredAtUtc = key.OccurredAtUtc,
                       Title = alert.Title,
                       Detail = ev.Notes ?? ev.ActionTaken,
                       AlertEvent = ev.EventType,
                       ActorName = actor == null ? null : actor.FullName,
                   };
        }

        if (category == SeasonActivityCategory.Harvest)
        {
            return from key in keys
                   join rec in dbContext.SeasonActivityIndexes.AsNoTracking()
                       on new { Id = key.Id, Kind = SeasonActivityKinds.YieldRecorded } equals new { Id = rec.SourceId, rec.Kind }
                   join actor in dbContext.AppUsers.AsNoTracking() on rec.ActorUserId equals actor.Id into actorMatch
                   from actor in actorMatch.DefaultIfEmpty()
                   orderby key.OccurredAtUtc descending, key.Kind, key.Id
                   select new ActivityRow
                   {
                       Id = key.Id,
                       SourceId = key.Id,
                       Category = category,
                       Kind = key.Kind,
                       OccurredAtUtc = key.OccurredAtUtc,
                       Detail = rec.Detail,
                       Quantity = rec.Quantity,
                       Unit = "kg",
                       ActorName = actor == null ? null : actor.FullName,
                   };
        }

        if (category == SeasonActivityCategory.Growth)
        {
            return from key in keys
                   join ps in dbContext.PlantingSeasons.AsNoTracking()
                       on key.Id equals ps.Id into psMatch
                   from ps in psMatch.DefaultIfEmpty()
                   join st in dbContext.SeasonStageTransitions.AsNoTracking()
                       on new { key.Id, key.Kind } equals new { st.Id, Kind = "StageChanged" } into stMatch
                   from st in stMatch.DefaultIfEmpty()
                   join prevStage in dbContext.GrowthStages.AsNoTracking()
                       on st.PreviousGrowthStageId equals prevStage.Id into prevMatch
                   from prevStage in prevMatch.DefaultIfEmpty()
                   join currStage in dbContext.GrowthStages.AsNoTracking()
                       on st.CurrentGrowthStageId equals currStage.Id into currMatch
                   from currStage in currMatch.DefaultIfEmpty()
                   orderby key.OccurredAtUtc descending, key.Kind, key.Id
                   select new ActivityRow
                   {
                       Id = key.Id,
                       SourceId = key.Id,
                       Category = category,
                       Kind = key.Kind,
                       OccurredAtUtc = key.OccurredAtUtc,
                       Title = key.Kind == "StageChanged"
                           ? (prevStage == null ? "" : prevStage.Name) + " → " + (currStage == null ? "" : currStage.Name)
                           : ps == null ? null : ps.Name,
                       Detail = key.Kind == "StageChanged"
                           ? (st == null ? null : st.Notes)
                           : key.Kind == "SeasonClosed" && ps != null ? ps.CloseNotes : null,
                       Date = key.Kind == "SeasonStarted" && ps != null
                           ? ps.StartDate
                           : key.Kind == "SeasonClosed" && ps != null ? ps.ActualEndDate : null,
                   };
        }

        if (category == SeasonActivityCategory.IrrigationPlan)
        {
            return from key in keys
                   join pe in dbContext.SeasonActivityIndexes.AsNoTracking()
                       on new { Id = key.Id, Kind = SeasonActivityKinds.PlanEvent } equals new { Id = pe.SourceId, pe.Kind }
                   join actor in dbContext.AppUsers.AsNoTracking() on pe.ActorUserId equals actor.Id into actorMatch
                   from actor in actorMatch.DefaultIfEmpty()
                   orderby key.OccurredAtUtc descending, key.Kind, key.Id
                   select new ActivityRow
                   {
                       Id = key.Id,
                       SourceId = pe.ScopeId,
                       Category = category,
                       Kind = key.Kind,
                       OccurredAtUtc = key.OccurredAtUtc,
                       DayNumbers = pe.Detail,
                       EventTypeName = pe.EventType,
                       ActorName = actor == null ? null : actor.FullName,
                   };
        }

        return from key in keys
               join run in dbContext.ActuatorCommands.AsNoTracking()
                   on new { key.Id, key.Kind } equals new { run.Id, Kind = "Run" } into runMatch
               from run in runMatch.DefaultIfEmpty()
               join change in dbContext.SeasonActivityIndexes.AsNoTracking()
                   on new { key.Id, key.Kind } equals new { Id = change.SourceId, change.Kind } into eventMatch
               from change in eventMatch.Where(c => c.Kind == SeasonActivityKinds.ScheduleEvent).DefaultIfEmpty()
               let scheduleId = key.Kind == "Schedule" ? key.Id : change != null ? change.ScheduleId : run.ScheduleId
               join schedule in dbContext.ControlSchedules.AsNoTracking() on scheduleId equals schedule.Id into scheduleMatch
               from schedule in scheduleMatch.DefaultIfEmpty()
               let actorId = change != null ? change.ActorUserId : run.TriggeredByUserId
               join actor in dbContext.AppUsers.AsNoTracking() on actorId equals actor.Id into actorMatch
               from actor in actorMatch.DefaultIfEmpty()
               orderby key.OccurredAtUtc descending, key.Kind, key.Id
               select new ActivityRow
               {
                   Id = key.Id,
                   SourceId = change == null ? key.Id : (change.ScheduleId ?? key.Id),
                   Category = category,
                   Kind = key.Kind,
                   OccurredAtUtc = key.OccurredAtUtc,
                   Title = schedule == null ? null : schedule.Name,
                   Detail = run != null ? run.ErrorMessage : change != null ? change.Detail : null,
                   ErrorCode = run == null ? null : run.ErrorCode,
                   ConfirmedStartedAtUtc = run == null ? null : run.ConfirmedStartedAtUtc,
                   ConfirmedStoppedAtUtc = run == null ? null : run.ConfirmedStoppedAtUtc,
                   Status = key.Kind != "Schedule" ? null : schedule.ArchivedAtUtc != null ? "Archived" : schedule.IsActive ? "Active" : "Inactive",
                   DurationSeconds = run != null ? run.DurationSeconds : key.Kind == "Schedule" ? schedule.DurationSeconds : null,
                   CommandStatus = run == null ? null : (ActuatorCommandStatus?)run.Status,
                   TriggerSource = run == null ? null : (CommandTriggerSource?)run.TriggerSource,
                   EventTypeName = change == null ? null : change.EventType,
                   ActorName = actor == null ? null : actor.FullName,
               };
    }

    private sealed class SeasonActivityIndexRow
    {
        public required string Kind { get; init; }
        public Guid SourceId { get; init; }
        public Guid ScopeId { get; init; }
        public DateTime OccurredAtUtc { get; init; }
        public Guid? TenantId { get; init; }
        public Guid? ZoneId { get; init; }
        public Guid? ActuatorId { get; init; }
        public Guid? ScheduleId { get; init; }
        public Guid? ActorUserId { get; init; }
    }
}
