namespace SmartFarm.Domain.Entities;

public static class SeasonActivityKinds
{
    public const string Schedule = "Schedule";
    public const string ScheduleZoneLink = "ScheduleZoneLink";
    public const string ScheduleEvent = "ScheduleEvent";
    public const string Run = "Run";
    public const string Stop = "Stop";
    public const string Issued = "Issued";
    public const string IssuedToZone = "IssuedToZone";
    public const string TaskLink = "TaskLink";
    public const string TaskEvent = "TaskEvent";
    public const string AlertEvent = "AlertEvent";
    public const string YieldRecorded = "YieldRecorded";
    public const string SeasonStarted = "SeasonStarted";
    public const string SeasonClosed = "SeasonClosed";
    public const string StageChanged = "StageChanged";
    public const string PlanEvent = "PlanEvent";
}

/// <summary>
/// Bảng liên kết và chỉ mục lịch sử mùa vụ (Code-First).
/// Lưu liên kết mùa vụ (ScopeId = PlantingSeasonId) cho FarmTask, ControlSchedule, ActuatorCommand
/// và các sự kiện lịch sử hoạt động của mùa vụ.
/// </summary>
public sealed class SeasonActivityIndex
{
    public string Kind { get; set; } = string.Empty;
    public Guid SourceId { get; set; }
    public Guid ScopeId { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public Guid? TenantId { get; set; }
    public Guid? ZoneId { get; set; }
    public Guid? ActuatorId { get; set; }
    public Guid? ScheduleId { get; set; }
    public Guid? ActorUserId { get; set; }
    public string? EventType { get; set; }
    public string? Detail { get; set; }
    public decimal? Quantity { get; set; }
}
