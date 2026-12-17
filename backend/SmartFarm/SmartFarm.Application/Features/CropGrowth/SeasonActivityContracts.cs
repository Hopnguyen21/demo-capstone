using System.Text.Json.Serialization;
using SmartFarm.Domain.Enums;
namespace SmartFarm.Application.Features.CropGrowth;

public enum SeasonActivityCategory { Irrigation, Task, Material, Alert, Harvest, Control, Growth, IrrigationPlan }

public sealed record SeasonActivityView(
    Guid SeasonId, string TimeZone, IReadOnlyList<SeasonActivityEntry> Entries,
    bool HasMore, decimal? LegacyYieldKg, IReadOnlyList<SeasonMaterialUsage>? MaterialUsage = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NextCursor { get; init; }
}

/// <summary>Tổng một vật tư đã xuất trong vụ (cho công việc của vụ và xuất thẳng cho Zone trong khoảng vụ chạy).</summary>
public sealed record SeasonMaterialUsage(Guid InventoryItemId, string ItemName, MaterialType MaterialType, string Unit, decimal TotalQuantity, int IssueCount);

public sealed class SeasonActivityEntry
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
    /// <summary>Thời lượng đặt (giây) của lượt tưới / lịch tưới.</summary>
    public int? DurationSeconds { get; init; }
    /// <summary>Nguồn kích hoạt lượt tưới: Manual, Schedule, AutoRule, AI_APPROVED.</summary>
    public string? TriggerSource { get; init; }
    /// <summary>Loại công việc (Fertilizing, Spraying...) của mục Công việc / Vật tư xuất cho công việc.</summary>
    public string? TaskType { get; init; }
    /// <summary>Tên người nhận công việc (nông dân được giao / thực hiện sự kiện công việc).</summary>
    public string? AssigneeName { get; init; }
    /// <summary>Tên người thực hiện (vd. người xuất vật tư).</summary>
    public string? ActorName { get; init; }
}
