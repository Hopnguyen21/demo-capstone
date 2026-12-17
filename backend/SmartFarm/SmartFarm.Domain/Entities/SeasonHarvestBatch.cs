using SmartFarm.Domain.Common;

namespace SmartFarm.Domain.Entities;

/// <summary>
/// Một đợt thu hoạch của vụ: ngày hái, số kg, phân loại chất lượng. Tổng sản lượng của vụ (PlantingSeason.ActualYieldKg)
/// luôn bằng tổng các đợt còn hiệu lực. Xóa đợt = lưu trữ (ArchivedAtUtc) để giữ lịch sử.
/// </summary>
public sealed class SeasonHarvestBatch : AuditableEntity
{
    public Guid PlantingSeasonId { get; set; }
    public DateOnly HarvestDate { get; set; }
    public decimal QuantityKg { get; set; }
    public string? QualityGrade { get; set; }
    public string? Notes { get; set; }
    /// <summary>Công việc "Thu hoạch" sinh ra đợt này (Farmer nộp kết quả kèm số kg), nếu có.</summary>
    public Guid? FarmTaskId { get; set; }
    public Guid RecordedByUserId { get; set; }
    public DateTime? ArchivedAtUtc { get; set; }
    public Guid? ArchivedByUserId { get; set; }
}
