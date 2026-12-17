namespace SmartFarm.Domain.Enums;

public enum SeasonIrrigationPlanEventType
{
    DaysUpdated,
    DayReset,
    PlanReset,
    /// <summary>Tắt tự đồng bộ lịch tưới hằng ngày: Owner tự chỉnh lịch đồng bộ, hoặc thiết bị tưới đã gỡ khỏi Zone.</summary>
    AutoSyncStopped
}
