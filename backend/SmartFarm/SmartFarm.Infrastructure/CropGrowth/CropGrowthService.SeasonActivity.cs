using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartFarm.Application.Common.Exceptions;
using SmartFarm.Application.Features.CropGrowth;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;

namespace SmartFarm.Infrastructure.CropGrowth;

internal sealed partial class CropGrowthService
{
    // Khớp khóa idempotency của lệnh dừng khẩn cấp do PlatformServices tạo.
    private const string EmergencyStopKeyPrefix = "EMERGENCY-STOP-";

    private static bool IsIndexedActivityCategory(SeasonActivityCategory? category) =>
        category is SeasonActivityCategory.Irrigation
            or SeasonActivityCategory.Material
            or SeasonActivityCategory.Task
            or SeasonActivityCategory.Alert
            or SeasonActivityCategory.Harvest
            or SeasonActivityCategory.Growth
            or SeasonActivityCategory.IrrigationPlan;

    public async Task<SeasonActivityView> GetSeasonActivityAsync(
        Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, SeasonActivityCategory? category, FarmTaskType? taskType,
        int offset, int limit, CancellationToken ct, IReadOnlyCollection<SeasonActivityCategory>? excludeCategories = null)
    {
        if (dbContext.Database.IsNpgsql() && IsIndexedActivityCategory(category))
        {
            try
            {
                return await ReadSeasonActivityAsync(userId, tenantId, zoneId, seasonId, category, taskType, offset, limit,
                    useActivityIndex: true, cursor: null, ct, excludeCategories);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
            {
                // Rollback hoặc DB chưa chạy migration season_activity_index: tự động fallback sang truy vấn bảng nguồn.
            }
        }

        return await ReadSeasonActivityAsync(userId, tenantId, zoneId, seasonId, category, taskType, offset, limit,
            useActivityIndex: false, cursor: null, ct, excludeCategories);
    }

    public Task<SeasonActivityView> GetSeasonActivityPilotAsync(
        Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, SeasonActivityCategory? category, FarmTaskType? taskType,
        int offset, int limit, string? cursor, CancellationToken ct)
    {
        if (!IsIndexedActivityCategory(category))
            throw new RequestValidationException("category", "The activity index requires a supported category (Irrigation, Material, Task, Alert, Harvest, Growth, or IrrigationPlan).");

        if (cursor is not null && (category != SeasonActivityCategory.Irrigation || offset != 0))
            throw new RequestValidationException("cursor", "Cursor paging requires category Irrigation and offset zero.");

        return ReadSeasonActivityAsync(userId, tenantId, zoneId, seasonId, category, taskType, offset, limit, true, cursor, ct);
    }

    private async Task<SeasonActivityView> ReadSeasonActivityAsync(
        Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, SeasonActivityCategory? category, FarmTaskType? taskType,
        int offset, int limit, bool useActivityIndex, string? cursor, CancellationToken ct,
        IReadOnlyCollection<SeasonActivityCategory>? excludeCategories = null)
    {
        if (category.HasValue && !Enum.IsDefined(category.Value))
            throw new RequestValidationException("category", "Unknown season activity category.");
        if (taskType.HasValue && !Enum.IsDefined(taskType.Value))
            throw new RequestValidationException("taskType", "Unknown task type.");
        // Lọc theo loại việc chỉ có nghĩa với Công việc và Vật tư xuất cho công việc.
        if (taskType.HasValue && category is not (null or SeasonActivityCategory.Task or SeasonActivityCategory.Material))
            throw new RequestValidationException("taskType", "Task type filter applies to Task and Material categories only.");

        var role = await EnsureZoneReadAsync(userId, tenantId, zoneId, ct);
        var season = await dbContext.PlantingSeasons.AsNoTracking()
            .Where(x => x.Id == seasonId && x.ZoneId == zoneId && x.Zone.Field.Farm.TenantId == tenantId)
            .Select(x => new { x.Zone.Field.Farm.TimeZone, x.ActualYieldKg, StartedAtUtc = x.ActivatedAtUtc ?? x.CreatedAtUtc, x.ClosedAtUtc, x.ActualEndDate, x.Status })
            .SingleOrDefaultAsync(ct) ?? throw new ResourceNotFoundException("Planting season was not found in this Zone.");
        var isOwner = useActivityIndex
            ? role is UserRole.FarmOwner or UserRole.PlatformAdmin
            : await dbContext.AppUsers.AnyAsync(x => x.Id == userId && (x.Role == UserRole.FarmOwner || x.Role == UserRole.PlatformAdmin), ct);
        var seasonTaskIds = dbContext.SeasonActivityIndexes.AsNoTracking()
            .Where(l => l.Kind == SeasonActivityKinds.TaskLink && l.ScopeId == seasonId)
            .Select(l => l.SourceId);
        var tasks = dbContext.FarmTasks.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ZoneId == zoneId && seasonTaskIds.Contains(x.Id) &&
                (isOwner || x.Assignments.Any(a => a.FarmerId == userId && a.Status != FarmTaskStatus.Cancelled)) &&
                (taskType == null || x.TaskType == taskType));
        // Vật tư xuất thẳng cho Zone (không gắn công việc) thuộc vụ theo thời điểm xuất, trong khoảng vụ chạy.
        // Chỉ vụ đã bắt đầu (đang canh tác/đã kết thúc) mới có khoảng chạy; vụ dự kiến không nhận, tránh tính trùng với vụ đang chạy.
        // Vụ đã kết thúc nhưng dữ liệu cũ thiếu ClosedAtUtc thì chặn theo cuối ngày ActualEndDate để không lọt xuất kho của vụ sau.
        // Farmer chỉ thấy lần xuất do chính mình thực hiện.
        var seasonHasRun = season.Status is PlantingSeasonStatus.InProgress or PlantingSeasonStatus.Completed;
        // Cuối ngày ActualEndDate theo giờ của trang trại (nửa đêm ngày kế tiếp trừ 1 tick), không phải theo UTC.
        var seasonClosedBoundUtc = season.ClosedAtUtc ?? (season.Status == PlantingSeasonStatus.Completed && season.ActualEndDate.HasValue
            ? LocalMidnightUtc(season.ActualEndDate.Value.AddDays(1), season.TimeZone).AddTicks(-1)
            : (DateTime?)null);
        var zoneIssues = dbContext.InventoryTransactions.AsNoTracking()
            .Where(x => seasonHasRun && taskType == null && x.TenantId == tenantId && x.ZoneId == zoneId && x.FarmTaskId == null &&
                x.MovementType == InventoryMovementType.Issue &&
                x.CreatedAtUtc >= season.StartedAtUtc &&
                (season.Status == PlantingSeasonStatus.InProgress || (seasonClosedBoundUtc.HasValue && x.CreatedAtUtc <= seasonClosedBoundUtc.Value)) &&
                (isOwner || x.ActorUserId == userId));
        var taskIssues = from x in dbContext.InventoryTransactions.AsNoTracking()
            join task in tasks on x.FarmTaskId equals task.Id
            where x.TenantId == tenantId && x.ZoneId == zoneId && x.MovementType == InventoryMovementType.Issue
            select new { Issue = x, Task = task };

        if (useActivityIndex)
        {
            var selectedCategory = category!.Value;
            var after = cursor is null or "start" ? null : IrrigationActivityCursor.Decode(cursor, seasonId);
            var pageQuery = QueryPilotActivityKeys(tenantId, zoneId, seasonId, selectedCategory, tasks,
                    seasonHasRun && taskType == null, season.StartedAtUtc, season.Status == PlantingSeasonStatus.InProgress,
                    seasonClosedBoundUtc, isOwner, userId, offset, limit, after)
                .OrderByDescending(x => x.OccurredAtUtc).ThenBy(x => x.Kind).ThenBy(x => x.Id);
            var pagedKeys = offset == 0 ? pageQuery.Take(limit + 1) : pageQuery.Skip(offset).Take(limit + 1);
            var rows = await QueryPilotPage(pagedKeys, selectedCategory).ToListAsync(ct);
            var hasMore = rows.Count > limit;
            var pageRows = rows.Take(limit).ToList();
            List<SeasonActivityEntry> indexedEntries;
            if (selectedCategory == SeasonActivityCategory.Task && pageRows.Count > 0)
            {
                var subjectIds = pageRows
                    .Where(r => r.SubjectFarmerId.HasValue)
                    .Select(r => r.SubjectFarmerId!.Value)
                    .Distinct()
                    .ToArray();
                var indexedUserNameById = subjectIds.Length == 0
                    ? new Dictionary<Guid, string>()
                    : await dbContext.AppUsers.AsNoTracking()
                        .Where(u => subjectIds.Contains(u.Id))
                        .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
                var fallbackTaskIds = pageRows
                    .Where(r => !r.SubjectFarmerId.HasValue)
                    .Select(r => r.SourceId)
                    .Distinct()
                    .ToArray();
                var indexedAssigneesByTaskId = new Dictionary<Guid, string>();
                if (fallbackTaskIds.Length > 0)
                {
                    var taskAssignments = await dbContext.FarmTaskAssignments.AsNoTracking()
                        .Where(a => fallbackTaskIds.Contains(a.FarmTaskId) && a.Status != FarmTaskStatus.Cancelled && (isOwner || a.FarmerId == userId))
                        .Select(a => new { a.FarmTaskId, a.Farmer.FullName })
                        .ToListAsync(ct);
                    indexedAssigneesByTaskId = taskAssignments
                        .GroupBy(a => a.FarmTaskId)
                        .ToDictionary(g => g.Key, g => string.Join(", ", g.Select(x => x.FullName).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct()));
                }
                indexedEntries = pageRows.Select(row =>
                {
                    string? assigneeName = null;
                    if (row.SubjectFarmerId.HasValue && indexedUserNameById.TryGetValue(row.SubjectFarmerId.Value, out var name) && !string.IsNullOrWhiteSpace(name))
                        assigneeName = name;
                    else if (indexedAssigneesByTaskId.TryGetValue(row.SourceId, out var names) && !string.IsNullOrWhiteSpace(names))
                        assigneeName = names;
                    return row.ToEntry(assigneeName);
                }).ToList();
            }
            else
            {
                indexedEntries = pageRows.Select(x => x.ToEntry()).ToList();
            }

            IReadOnlyList<SeasonMaterialUsage>? totals = null;
            if (selectedCategory == SeasonActivityCategory.Material && offset == 0)
            {
                var issueAmounts = taskIssues.Select(r => new { r.Issue.InventoryItemId, r.Issue.Quantity })
                    .Concat(zoneIssues.Select(x => new { x.InventoryItemId, x.Quantity }));
                var byItem = issueAmounts.GroupBy(x => x.InventoryItemId)
                    .Select(g => new { ItemId = g.Key, Total = g.Sum(x => x.Quantity), Count = g.Count() });
                var grouped = await (from usage in byItem
                                     join item in dbContext.InventoryItems.AsNoTracking() on usage.ItemId equals item.Id
                                     select new SeasonMaterialUsage(item.Id, item.Name, item.MaterialType, item.Unit,
                                         usage.Total, usage.Count)).ToListAsync(ct);
                totals = grouped.OrderBy(x => x.MaterialType).ThenByDescending(x => x.TotalQuantity).ToList();
            }
            decimal? indexedLegacyYield = null;
            if (selectedCategory == SeasonActivityCategory.Harvest && season.ActualYieldKg.HasValue &&
                !await dbContext.SeasonActivityIndexes.AnyAsync(x => x.Kind == SeasonActivityKinds.YieldRecorded && x.ScopeId == seasonId, ct))
            {
                indexedLegacyYield = season.ActualYieldKg;
            }
            return new SeasonActivityView(seasonId, season.TimeZone, indexedEntries,
                hasMore, indexedLegacyYield, totals)
            {
                // Schedule-event DTO kinds are display values. The cursor uses the original sort key.
                NextCursor = cursor is not null && hasMore
                    ? IrrigationActivityCursor.Encode(seasonId, pageRows[limit - 1])
                    : null,
            };
        }

        var sources = new List<(SeasonActivityCategory Category, string Kind, IQueryable<ActivityRow> Rows)>();

        var seasonScheduleIds = dbContext.SeasonActivityIndexes.AsNoTracking()
            .Where(l => (l.Kind == SeasonActivityKinds.Schedule || l.Kind == SeasonActivityKinds.ScheduleZoneLink) && l.ScopeId == seasonId)
            .Select(l => l.SourceId);
        var seasonRunIds = dbContext.SeasonActivityIndexes.AsNoTracking()
            .Where(l => l.Kind == SeasonActivityKinds.Run && l.ScopeId == seasonId)
            .Select(l => l.SourceId);
        var seasonSchedules = dbContext.ControlSchedules.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ZoneId == zoneId && seasonScheduleIds.Contains(x.Id));
        var seasonTurnOns = dbContext.ActuatorCommands.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ZoneId == zoneId && seasonRunIds.Contains(x.Id) &&
                x.Action == ActuatorCommandAction.TurnOn);
        // Bơm (tưới) nằm ở mục Tưới; quạt, đèn, van nằm ở mục Điều khiển thiết bị.
        var pumpSchedules = seasonSchedules.Where(x => x.Actuator.ActuatorType.ToLower().Contains("pump") || x.Actuator.ActuatorType.ToLower().Contains("water"));
        var otherSchedules = seasonSchedules.Where(x => !(x.Actuator.ActuatorType.ToLower().Contains("pump") || x.Actuator.ActuatorType.ToLower().Contains("water")));
        var pumpTurnOns = seasonTurnOns.Where(x => x.Actuator.ActuatorType.ToLower().Contains("pump") || x.Actuator.ActuatorType.ToLower().Contains("water"));
        var scheduleEvents = from ev in dbContext.SeasonActivityIndexes.AsNoTracking()
                             join sched in dbContext.ControlSchedules.AsNoTracking() on ev.ScheduleId equals sched.Id
                             where ev.Kind == SeasonActivityKinds.ScheduleEvent && ev.ScopeId == seasonId &&
                                   sched.TenantId == tenantId && sched.ZoneId == zoneId
                             select new { Event = ev, Schedule = sched };
        var pumpScheduleEvents = scheduleEvents.Where(x => x.Schedule.Actuator.ActuatorType.ToLower().Contains("pump") || x.Schedule.Actuator.ActuatorType.ToLower().Contains("water"));
        var otherScheduleEvents = scheduleEvents.Where(x => !(x.Schedule.Actuator.ActuatorType.ToLower().Contains("pump") || x.Schedule.Actuator.ActuatorType.ToLower().Contains("water")));
        var otherTurnOns = seasonTurnOns.Where(x => !(x.Actuator.ActuatorType.ToLower().Contains("pump") || x.Actuator.ActuatorType.ToLower().Contains("water")));

        var onlyTaskData = taskType.HasValue;
        if (category is null or SeasonActivityCategory.Irrigation)
            sources.Add((SeasonActivityCategory.Irrigation, "Schedule", pumpSchedules
                .Select(x => new ActivityRow
                {
                    Id = x.Id,
                    SourceId = x.Id,
                    Category = SeasonActivityCategory.Irrigation,
                    Kind = "Schedule",
                    OccurredAtUtc = x.CreatedAtUtc,
                    Title = x.Name,
                    DurationSeconds = x.DurationSeconds,
                    Status = x.ArchivedAtUtc != null ? "Archived" : x.IsActive ? "Active" : "Inactive",
                })));

        if (category is null or SeasonActivityCategory.Irrigation)
            sources.Add((SeasonActivityCategory.Irrigation, "ScheduleEvent", pumpScheduleEvents
                .Select(x => new ActivityRow
                {
                    Id = x.Event.SourceId,
                    SourceId = x.Schedule.Id,
                    Category = SeasonActivityCategory.Irrigation,
                    Kind = "ScheduleEvent",
                    OccurredAtUtc = x.Event.OccurredAtUtc,
                    Title = x.Schedule.Name,
                    Detail = x.Event.Detail,
                    EventTypeName = x.Event.EventType,
                    ActorUserId = x.Event.ActorUserId,
                })));

        if (category is null or SeasonActivityCategory.Irrigation)
            sources.Add((SeasonActivityCategory.Irrigation, "Run", pumpTurnOns
                .Select(x => new ActivityRow
                {
                    Id = x.Id,
                    SourceId = x.Id,
                    Category = SeasonActivityCategory.Irrigation,
                    Kind = "Run",
                    OccurredAtUtc = x.ScheduledAtUtc ?? x.QueuedAtUtc,
                    Title = x.Schedule != null ? x.Schedule.Name : null,
                    Detail = x.ErrorMessage,
                    ErrorCode = x.ErrorCode,
                    ConfirmedStartedAtUtc = x.ConfirmedStartedAtUtc,
                    ConfirmedStoppedAtUtc = x.ConfirmedStoppedAtUtc,
                    CommandStatus = x.Status,
                    DurationSeconds = x.DurationSeconds,
                    TriggerSource = x.TriggerSource,
                    ActorUserId = x.TriggeredByUserId,
                })));

        if (category is null or SeasonActivityCategory.Control)
        {
            sources.Add((SeasonActivityCategory.Control, "DeviceSchedule", otherSchedules
                .Select(x => new ActivityRow
                {
                    Id = x.Id,
                    SourceId = x.Id,
                    Category = SeasonActivityCategory.Control,
                    Kind = "DeviceSchedule",
                    OccurredAtUtc = x.CreatedAtUtc,
                    Title = x.Actuator.ActuatorType,
                    Detail = "Lịch: " + x.Name,
                    DurationSeconds = x.DurationSeconds,
                    Status = x.ArchivedAtUtc != null ? "Archived" : x.IsActive ? "Active" : "Inactive",
                })));
            sources.Add((SeasonActivityCategory.Control, "DeviceScheduleEvent", otherScheduleEvents
                .Select(x => new ActivityRow
                {
                    Id = x.Event.SourceId,
                    SourceId = x.Schedule.Id,
                    Category = SeasonActivityCategory.Control,
                    Kind = "DeviceScheduleEvent",
                    OccurredAtUtc = x.Event.OccurredAtUtc,
                    Title = x.Schedule.Actuator.ActuatorType,
                    Detail = x.Event.Detail == null ? "Lịch: " + x.Schedule.Name : "Lịch: " + x.Schedule.Name + "\n" + x.Event.Detail,
                    EventTypeName = x.Event.EventType,
                })));
            sources.Add((SeasonActivityCategory.Control, "DeviceOn", otherTurnOns
                .Select(x => new ActivityRow
                {
                    Id = x.Id,
                    SourceId = x.Id,
                    Category = SeasonActivityCategory.Control,
                    Kind = "DeviceOn",
                    OccurredAtUtc = x.ScheduledAtUtc ?? x.QueuedAtUtc,
                    Title = x.Actuator.ActuatorType,
                    Detail = x.ErrorMessage ?? (x.Schedule != null ? "Lịch: " + x.Schedule.Name : x.Notes),
                    ErrorCode = x.ErrorCode,
                    ConfirmedStartedAtUtc = x.ConfirmedStartedAtUtc,
                    ConfirmedStoppedAtUtc = x.ConfirmedStoppedAtUtc,
                    CommandStatus = x.Status,
                    DurationSeconds = x.DurationSeconds,
                    TriggerSource = x.TriggerSource,
                })));
        }

        if (category is null or SeasonActivityCategory.Task)
            sources.Add((SeasonActivityCategory.Task, "TaskEvent", from x in dbContext.FarmTaskHistory.AsNoTracking()
             join task in tasks on x.FarmTaskId equals task.Id
             where isOwner || x.SubjectFarmerId == null || x.SubjectFarmerId == userId
             select new ActivityRow
                {
                    Id = x.Id,
                    SourceId = task.Id,
                    Category = SeasonActivityCategory.Task,
                    Kind = "TaskEvent",
                    OccurredAtUtc = x.CreatedAtUtc,
                    Title = task.Title,
                    Detail = x.Notes,
                    TaskType = task.TaskType,
                    TaskEvent = x.EventType,
                    TaskStatus = x.ToStatus,
                    SubjectFarmerId = x.SubjectFarmerId ?? x.NewAssigneeId,
                }));

        if (category is null or SeasonActivityCategory.Material)
        {
            sources.Add((SeasonActivityCategory.Material, "Issued", taskIssues.Select(r => new ActivityRow
                {
                    Id = r.Issue.Id,
                    SourceId = r.Task.Id,
                    Category = SeasonActivityCategory.Material,
                    Kind = "Issued",
                    OccurredAtUtc = r.Issue.CreatedAtUtc,
                    Title = r.Issue.InventoryItem.Name,
                    Detail = r.Task.Title,
                    Quantity = r.Issue.Quantity,
                    Unit = r.Issue.InventoryItem.Unit,
                    TaskType = r.Task.TaskType,
                    ActorUserId = r.Issue.ActorUserId,
                })));
            if (!onlyTaskData)
                sources.Add((SeasonActivityCategory.Material, "IssuedToZone", zoneIssues.Select(x => new ActivityRow
                    {
                        Id = x.Id,
                        SourceId = x.InventoryItemId,
                        Category = SeasonActivityCategory.Material,
                        Kind = "IssuedToZone",
                        OccurredAtUtc = x.CreatedAtUtc,
                        Title = x.InventoryItem.Name,
                        Detail = x.Notes,
                        Quantity = x.Quantity,
                        Unit = x.InventoryItem.Unit,
                        ActorUserId = x.ActorUserId,
                    })));
        }

        if (category is null or SeasonActivityCategory.Alert)
            sources.Add((SeasonActivityCategory.Alert, "AlertEvent", dbContext.AlertHistoryEvents.AsNoTracking()
                .Where(x => x.Alert.TenantId == tenantId && x.Alert.ZoneId == zoneId && x.Alert.PlantingSeasonId == seasonId)
                .Select(x => new ActivityRow
                {
                    Id = x.Id,
                    SourceId = x.AlertId,
                    Category = SeasonActivityCategory.Alert,
                    Kind = "AlertEvent",
                    OccurredAtUtc = x.CreatedAtUtc,
                    Title = x.Alert.Title,
                    Detail = x.Notes ?? x.ActionTaken,
                    AlertEvent = x.EventType,
                    ActorUserId = x.ActorUserId,
                })));

        if (category is null or SeasonActivityCategory.Harvest)
            sources.Add((SeasonActivityCategory.Harvest, "YieldRecorded", dbContext.SeasonActivityIndexes.AsNoTracking()
                .Where(x => x.Kind == SeasonActivityKinds.YieldRecorded && x.ScopeId == seasonId)
                .Select(x => new ActivityRow
                {
                    Id = x.SourceId,
                    SourceId = x.SourceId,
                    Category = SeasonActivityCategory.Harvest,
                    Kind = "YieldRecorded",
                    OccurredAtUtc = x.OccurredAtUtc,
                    Detail = x.Detail,
                    Quantity = x.Quantity,
                    Unit = "kg",
                    ActorUserId = x.ActorUserId,
                })));

        if (category is null or SeasonActivityCategory.Control)
        {
            var seasonStopIds = dbContext.SeasonActivityIndexes.AsNoTracking()
                .Where(l => l.Kind == SeasonActivityKinds.Stop && l.ScopeId == seasonId)
                .Select(l => l.SourceId);
            var seasonAnyCommandIds = dbContext.SeasonActivityIndexes.AsNoTracking()
                .Where(l => (l.Kind == SeasonActivityKinds.Run || l.Kind == SeasonActivityKinds.Stop) && l.ScopeId == seasonId)
                .Select(l => l.SourceId);
            var stops = dbContext.ActuatorCommands.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.ZoneId == zoneId && seasonStopIds.Contains(x.Id) &&
                    x.Action == ActuatorCommandAction.TurnOff);
            sources.Add((SeasonActivityCategory.Control, "Stop", stops
                .Where(x => !x.IdempotencyKey.StartsWith(EmergencyStopKeyPrefix))
                .Select(x => new ActivityRow
                {
                    Id = x.Id,
                    SourceId = x.Id,
                    Category = SeasonActivityCategory.Control,
                    Kind = "Stop",
                    OccurredAtUtc = x.QueuedAtUtc,
                    Title = x.Actuator.ActuatorType,
                    Detail = x.ErrorMessage ?? x.Notes,
                    ErrorCode = x.ErrorCode,
                    CommandStatus = x.Status,
                })));
            sources.Add((SeasonActivityCategory.Control, "EmergencyStop", stops
                .Where(x => x.IdempotencyKey.StartsWith(EmergencyStopKeyPrefix))
                .Select(x => new ActivityRow
                {
                    Id = x.Id,
                    SourceId = x.Id,
                    Category = SeasonActivityCategory.Control,
                    Kind = "EmergencyStop",
                    OccurredAtUtc = x.QueuedAtUtc,
                    Title = x.Actuator.ActuatorType,
                    Detail = x.ErrorMessage ?? x.Notes,
                    ErrorCode = x.ErrorCode,
                    CommandStatus = x.Status,
                })));
            // Yêu cầu dừng một lượt bơm đang chạy (hủy lệnh, dừng khẩn cấp, bị lệnh thủ công chiếm quyền).
            sources.Add((SeasonActivityCategory.Control, "StopRequested", dbContext.ActuatorCommandEvents.AsNoTracking()
                .Where(x => x.EventKind == CommandEventKind.CancellationRequested && x.Command.TenantId == tenantId &&
                    x.Command.ZoneId == zoneId && seasonAnyCommandIds.Contains(x.CommandId))
                .Select(x => new ActivityRow
                {
                    Id = x.Id,
                    SourceId = x.CommandId,
                    Category = SeasonActivityCategory.Control,
                    Kind = "StopRequested",
                    OccurredAtUtc = x.OccurredAtUtc,
                    Title = x.Command.Schedule != null ? x.Command.Schedule.Name : x.Command.Actuator.ActuatorType,
                    Detail = x.Detail,
                })));
        }

        if (category is null or SeasonActivityCategory.Growth)
        {
            sources.Add((SeasonActivityCategory.Growth, "SeasonStarted", dbContext.PlantingSeasons.AsNoTracking()
                .Where(x => x.Id == seasonId && (x.Status == PlantingSeasonStatus.InProgress || x.Status == PlantingSeasonStatus.Completed || x.ActivatedAtUtc != null))
                .Select(x => new ActivityRow
                {
                    Id = x.Id,
                    SourceId = x.Id,
                    Category = SeasonActivityCategory.Growth,
                    Kind = "SeasonStarted",
                    OccurredAtUtc = x.ActivatedAtUtc ?? x.CreatedAtUtc,
                    Title = x.Name,
                    Date = x.StartDate,
                })));
            sources.Add((SeasonActivityCategory.Growth, "SeasonClosed", dbContext.PlantingSeasons.AsNoTracking()
                .Where(x => x.Id == seasonId && x.ClosedAtUtc != null)
                .Select(x => new ActivityRow
                {
                    Id = x.Id,
                    SourceId = x.Id,
                    Category = SeasonActivityCategory.Growth,
                    Kind = "SeasonClosed",
                    OccurredAtUtc = x.ClosedAtUtc!.Value,
                    Title = x.Name,
                    Detail = x.CloseNotes,
                    Date = x.ActualEndDate,
                })));
            sources.Add((SeasonActivityCategory.Growth, "StageChanged", dbContext.SeasonStageTransitions.AsNoTracking()
                .Where(x => x.PlantingSeasonId == seasonId)
                .Select(x => new ActivityRow
                {
                    Id = x.Id,
                    SourceId = x.Id,
                    Category = SeasonActivityCategory.Growth,
                    Kind = "StageChanged",
                    OccurredAtUtc = x.CreatedAtUtc,
                    Title = x.PreviousGrowthStage.Name + " → " + x.CurrentGrowthStage.Name,
                    Detail = x.Notes,
                })));
        }

        if (category is null or SeasonActivityCategory.IrrigationPlan)
            sources.Add((SeasonActivityCategory.IrrigationPlan, "PlanEvent", dbContext.SeasonActivityIndexes.AsNoTracking()
                .Where(x => x.Kind == SeasonActivityKinds.PlanEvent && x.ScopeId == seasonId)
                .Select(x => new ActivityRow
                {
                    Id = x.SourceId,
                    SourceId = x.ScopeId,
                    Category = SeasonActivityCategory.IrrigationPlan,
                    Kind = "PlanEvent",
                    OccurredAtUtc = x.OccurredAtUtc,
                    DayNumbers = x.Detail,
                    EventTypeName = x.EventType,
                    ActorUserId = x.ActorUserId,
                })));

        if (onlyTaskData)
            sources.RemoveAll(x => x.Category is not (SeasonActivityCategory.Task or SeasonActivityCategory.Material));
        if (category is null && excludeCategories is { Count: > 0 })
            sources.RemoveAll(x => excludeCategories.Contains(x.Category));
        if (sources.Count == 0)
            return new SeasonActivityView(seasonId, season.TimeZone, Array.Empty<SeasonActivityEntry>(), false, null, null);

        // Page on the shared columns, then load details for the selected keys only.
        // PostgreSQL otherwise resolves unrelated nullable columns across UNION branches to incompatible types.
        var keysQuery = sources
            .Select(source => source.Rows.Select(x => new ActivityKey
            {
                Id = x.Id, Category = x.Category, Kind = x.Kind, OccurredAtUtc = x.OccurredAtUtc
            }))
            .Aggregate((left, right) => left.Concat(right));
        var keys = await keysQuery
            .OrderByDescending(x => x.OccurredAtUtc).ThenBy(x => x.Category).ThenBy(x => x.Kind).ThenBy(x => x.Id)
            .Skip(offset).Take(limit + 1).ToListAsync(ct);
        var page = keys.Take(limit).ToList();
        var loadedRows = new List<ActivityRow>();
        foreach (var source in sources)
        {
            var ids = page.Where(x => x.Category == source.Category && x.Kind == source.Kind).Select(x => x.Id).ToArray();
            if (ids.Length == 0) continue;
            loadedRows.AddRange(await source.Rows.Where(x => ids.Contains(x.Id)).ToListAsync(ct));
        }

        // Batch-resolve tên người nhận công việc & người xuất vật tư cho các dòng trên trang hiện tại.
        var taskRows = loadedRows.Where(r => r.Category == SeasonActivityCategory.Task).ToList();
        var userIdsToLookup = loadedRows
            .SelectMany(r => new[] { r.SubjectFarmerId, r.ActorUserId })
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        var userNameById = userIdsToLookup.Length == 0
            ? new Dictionary<Guid, string>()
            : await dbContext.AppUsers.AsNoTracking()
                .Where(u => userIdsToLookup.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var assigneesByTaskId = new Dictionary<Guid, string>();
        if (taskRows.Count > 0)
        {
            var fallbackTaskIds = taskRows.Where(r => !r.SubjectFarmerId.HasValue).Select(r => r.SourceId).Distinct().ToArray();
            if (fallbackTaskIds.Length > 0)
            {
                var taskAssignments = await dbContext.FarmTaskAssignments.AsNoTracking()
                    .Where(a => fallbackTaskIds.Contains(a.FarmTaskId) && a.Status != FarmTaskStatus.Cancelled && (isOwner || a.FarmerId == userId))
                    .Select(a => new { a.FarmTaskId, a.Farmer.FullName })
                    .ToListAsync(ct);
                assigneesByTaskId = taskAssignments
                    .GroupBy(a => a.FarmTaskId)
                    .ToDictionary(g => g.Key, g => string.Join(", ", g.Select(x => x.FullName).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct()));
            }
        }

        var details = new Dictionary<(SeasonActivityCategory, string, Guid), SeasonActivityEntry>();
        foreach (var row in loadedRows)
        {
            string? assigneeName = null;
            if (row.Category == SeasonActivityCategory.Task)
            {
                if (row.SubjectFarmerId.HasValue && userNameById.TryGetValue(row.SubjectFarmerId.Value, out var name) && !string.IsNullOrWhiteSpace(name))
                    assigneeName = name;
                else if (assigneesByTaskId.TryGetValue(row.SourceId, out var names) && !string.IsNullOrWhiteSpace(names))
                    assigneeName = names;
            }
            string? actorName = row.ActorUserId.HasValue && userNameById.TryGetValue(row.ActorUserId.Value, out var actor) && !string.IsNullOrWhiteSpace(actor)
                ? actor
                : null;
            details.Add((row.Category, row.Kind, row.Id), row.ToEntry(assigneeName, actorName));
        }
        var legacyYield = !onlyTaskData && (category is null or SeasonActivityCategory.Harvest) && season.ActualYieldKg.HasValue &&
            !await dbContext.SeasonActivityIndexes.AnyAsync(x => x.Kind == SeasonActivityKinds.YieldRecorded && x.ScopeId == seasonId, ct)
            ? season.ActualYieldKg : null;
        var entries = page.Select(x => details.GetValueOrDefault((x.Category, x.Kind, x.Id))).OfType<SeasonActivityEntry>().ToList();

        // Tổng vật tư đã xuất trong vụ (theo bộ lọc loại việc), chỉ tính ở trang đầu và khi Material không bị loại trừ.
        var materialExcluded = excludeCategories is not null && excludeCategories.Contains(SeasonActivityCategory.Material);
        IReadOnlyList<SeasonMaterialUsage>? materialUsage = null;
        if (offset == 0 && !materialExcluded && category is null or SeasonActivityCategory.Material)
        {
            var issued = await taskIssues.Select(r => new { r.Issue.InventoryItemId, r.Issue.InventoryItem.Name, r.Issue.InventoryItem.MaterialType, r.Issue.InventoryItem.Unit, r.Issue.Quantity })
                .Concat(zoneIssues.Select(x => new { x.InventoryItemId, x.InventoryItem.Name, x.InventoryItem.MaterialType, x.InventoryItem.Unit, x.Quantity }))
                .ToListAsync(ct);
            materialUsage = issued.GroupBy(x => x.InventoryItemId)
                .Select(g => new SeasonMaterialUsage(g.Key, g.First().Name, g.First().MaterialType, g.First().Unit, g.Sum(x => x.Quantity), g.Count()))
                .OrderBy(x => x.MaterialType).ThenByDescending(x => x.TotalQuantity).ToList();
        }
        return new SeasonActivityView(seasonId, season.TimeZone, entries, keys.Count > limit, legacyYield, materialUsage);
    }

    private void RecordHarvest(Guid seasonId, Guid userId, decimal yieldKg, string? notes) =>
        SeasonLinkIndex.RecordHarvest(dbContext, seasonId, userId, yieldKg, Optional(notes, 1000));

    private sealed class ActivityRow
    {
        public Guid Id { get; init; }
        public Guid SourceId { get; init; }
        public SeasonActivityCategory Category { get; init; }
        public string Kind { get; init; } = "";
        public DateTime OccurredAtUtc { get; init; }
        public string? Title { get; init; }
        public string? Detail { get; init; }
        public string? Status { get; init; }
        public string? ErrorCode { get; init; }
        public decimal? Quantity { get; init; }
        public string? Unit { get; init; }
        public DateTime? ConfirmedStartedAtUtc { get; init; }
        public DateTime? ConfirmedStoppedAtUtc { get; init; }
        public ActuatorCommandStatus? CommandStatus { get; init; }
        public FarmTaskEventType? TaskEvent { get; init; }
        public FarmTaskStatus? TaskStatus { get; init; }
        public AlertEventType? AlertEvent { get; init; }
        public SeasonIrrigationPlanEventType? PlanEvent { get; init; }
        public ControlScheduleEventType? ScheduleEvent { get; init; }
        public string? EventTypeName { get; init; }
        public string? DayNumbers { get; init; }
        public int? DurationSeconds { get; init; }
        public CommandTriggerSource? TriggerSource { get; init; }
        public DateOnly? Date { get; init; }
        public FarmTaskType? TaskType { get; init; }
        public Guid? SubjectFarmerId { get; init; }
        public Guid? ActorUserId { get; init; }
        public string? ActorName { get; init; }

        private static readonly Regex AlertViolationDetailRegex = new(
            @"^Created after (\d+) consecutive violating samples\.?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static string? NormalizeDetail(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var trimmed = raw.Trim();
            if (trimmed.Equals("Deadline elapsed.", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("Deadline elapsed", StringComparison.OrdinalIgnoreCase))
                return null;
            if (trimmed.Equals("No authenticated actuator feedback arrived before the deadline.", StringComparison.OrdinalIgnoreCase))
                return "Thiết bị không phản hồi trước thời hạn.";
            var alertMatch = AlertViolationDetailRegex.Match(trimmed);
            if (alertMatch.Success)
                return $"Phát sinh sau {alertMatch.Groups[1].Value} mẫu đo vi phạm liên tiếp.";
            return trimmed;
        }

        private string? FormatDetail()
        {
            if (DayNumbers is not null) return "Ngày " + DayNumbers.Replace(",", ", ");
            var detail = NormalizeDetail(Detail);
            if (Date is null) return detail;
            var label = (Kind == "SeasonClosed" ? "Ngày kết thúc: " : "Ngày bắt đầu: ") + Date.Value.ToString("dd/MM/yyyy");
            return string.IsNullOrWhiteSpace(detail) ? label : label + "\n" + detail;
        }

        public SeasonActivityEntry ToEntry(string? assigneeName = null, string? actorName = null) => new()
        {
            Id = Id,
            SourceId = SourceId,
            Category = Category,
            Kind = EventTypeName ?? TaskEvent?.ToString() ?? AlertEvent?.ToString() ?? PlanEvent?.ToString() ?? ScheduleEvent?.ToString() ?? Kind,
            OccurredAtUtc = OccurredAtUtc,
            Title = Title,
            Detail = FormatDetail(),
            Status = CommandStatus?.ToString() ?? TaskStatus?.ToString() ?? Status,
            ErrorCode = ErrorCode,
            Quantity = Quantity,
            Unit = Unit,
            ConfirmedStartedAtUtc = ConfirmedStartedAtUtc,
            ConfirmedStoppedAtUtc = ConfirmedStoppedAtUtc,
            DurationSeconds = DurationSeconds,
            TriggerSource = TriggerSource?.ToString(),
            TaskType = TaskType?.ToString(),
            AssigneeName = assigneeName,
            ActorName = string.IsNullOrWhiteSpace(actorName ?? ActorName) ? null : actorName ?? ActorName
        };
    }

    private sealed class ActivityKey
    {
        public Guid Id { get; init; }
        public SeasonActivityCategory Category { get; init; }
        public string Kind { get; init; } = "";
        public DateTime OccurredAtUtc { get; init; }
    }
}
