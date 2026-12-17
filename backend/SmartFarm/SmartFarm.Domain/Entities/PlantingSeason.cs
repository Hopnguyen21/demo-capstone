using SmartFarm.Domain.Common;
using SmartFarm.Domain.Enums;

namespace SmartFarm.Domain.Entities;

public sealed class PlantingSeason : AuditableEntity
{
    public Guid ZoneId { get; set; }
    public Zone Zone { get; set; } = null!;
    public Guid CropId { get; set; }
    public Crop Crop { get; set; } = null!;
    public Guid? VarietyId { get; set; }
    public CropVariety? Variety { get; set; }
    public Guid GrowthProfileId { get; set; }
    public GrowthProfile GrowthProfile { get; set; } = null!;
    public Guid CurrentGrowthStageId { get; set; }
    public GrowthStage CurrentGrowthStage { get; set; } = null!;
    public Guid? FarmingSeasonId { get; set; }
    public FarmingSeason? FarmingSeason { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    // Set when a planned season is activated. Immediately active seasons use CreatedAtUtc.
    public DateTime? ActivatedAtUtc { get; set; }
    public DateOnly ExpectedEndDate { get; set; }
    public DateOnly? ActualEndDate { get; set; }
    // Thời điểm vụ được kết thúc trên hệ thống (mốc cuối của lịch sử mùa vụ).
    public DateTime? ClosedAtUtc { get; set; }
    /// <summary>
    /// Bật khi Owner "Đồng bộ lịch" theo kế hoạch của vụ: mỗi ngày hệ thống tự thay lịch [AutoSync] của Zone bằng các ca của
    /// ngày hôm đó trong lịch tưới theo ngày. Tắt khi Owner đồng bộ theo một giai đoạn cố định hoặc tự lưu trữ lịch đồng bộ.
    /// </summary>
    public bool IrrigationAutoSync { get; set; }
    /// <summary>Thiết bị tưới mà lịch tự đồng bộ chạy trên đó.</summary>
    public Guid? IrrigationAutoSyncActuatorId { get; set; }
    public decimal? ActualYieldKg { get; set; }
    public string? CloseNotes { get; set; }
    public PlantingSeasonStatus Status { get; set; } = PlantingSeasonStatus.InProgress;
    public ICollection<SeasonAppliedRequirement> AppliedRequirements { get; } = new List<SeasonAppliedRequirement>();
    public ICollection<SeasonStageTransition> StageTransitions { get; } = new List<SeasonStageTransition>();
}
