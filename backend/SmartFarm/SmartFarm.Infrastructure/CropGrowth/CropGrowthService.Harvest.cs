using Microsoft.EntityFrameworkCore;
using SmartFarm.Application.Common.Exceptions;
using SmartFarm.Application.Features.CropGrowth;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;

namespace SmartFarm.Infrastructure.CropGrowth;

internal sealed partial class CropGrowthService
{
    public async Task<SeasonHarvestView> GetSeasonHarvestsAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, CancellationToken ct)
    {
        var user = await HarvestUserAsync(userId, tenantId, zoneId, ct);
        var season = await HarvestSeasonAsync(zoneId, seasonId, ct);
        return await HarvestViewAsync(user, season, ct);
    }

    public async Task<SeasonHarvestView> AddSeasonHarvestAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, SaveSeasonHarvestCommand command, CancellationToken ct)
    {
        var user = await HarvestUserAsync(userId, tenantId, zoneId, ct);
        // Khóa vụ trước rồi mới đọc trạng thái, để không ghi đợt vào vụ vừa được kết thúc song song.
        await using var tx = await HarvestBatches.LockSeasonAsync(dbContext, seasonId, ct);
        var season = await HarvestSeasonAsync(zoneId, seasonId, ct);
        EnsureHarvestWritable(user, season, null);
        var batch = new SeasonHarvestBatch { PlantingSeasonId = season.Id, RecordedByUserId = userId };
        await ApplyHarvestAsync(user, season, batch, command, ct);
        dbContext.SeasonHarvestBatches.Add(batch);
        await HarvestBatches.RecalculateAsync(dbContext, season, userId, $"Thêm đợt {HarvestBatches.Describe(batch)}.", ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await HarvestViewAsync(user, season, ct);
    }

    public async Task<SeasonHarvestView> UpdateSeasonHarvestAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, Guid batchId, SaveSeasonHarvestCommand command, CancellationToken ct)
    {
        var user = await HarvestUserAsync(userId, tenantId, zoneId, ct);
        await using var tx = await HarvestBatches.LockSeasonAsync(dbContext, seasonId, ct);
        var season = await HarvestSeasonAsync(zoneId, seasonId, ct);
        var batch = await HarvestBatchAsync(season.Id, batchId, ct);
        EnsureHarvestWritable(user, season, batch);
        var before = HarvestBatches.Describe(batch);
        await ApplyHarvestAsync(user, season, batch, command, ct);
        await HarvestBatches.RecalculateAsync(dbContext, season, userId, $"Sửa đợt {before} → {HarvestBatches.Describe(batch)}.", ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await HarvestViewAsync(user, season, ct);
    }

    public async Task<SeasonHarvestView> DeleteSeasonHarvestAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, Guid batchId, CancellationToken ct)
    {
        var user = await HarvestUserAsync(userId, tenantId, zoneId, ct);
        await using var tx = await HarvestBatches.LockSeasonAsync(dbContext, seasonId, ct);
        var season = await HarvestSeasonAsync(zoneId, seasonId, ct);
        var batch = await HarvestBatchAsync(season.Id, batchId, ct);
        EnsureHarvestWritable(user, season, batch);
        batch.ArchivedAtUtc = DateTime.UtcNow; batch.ArchivedByUserId = userId;
        await HarvestBatches.RecalculateAsync(dbContext, season, userId, $"Xóa đợt {HarvestBatches.Describe(batch)}.", ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return await HarvestViewAsync(user, season, ct);
    }

    /// <summary>Kiểm tra quyền xem Zone (Tenant, Farmer được giao) trước khi khóa bất kỳ hàng nào.</summary>
    private async Task<AppUser> HarvestUserAsync(Guid userId, Guid tenantId, Guid zoneId, CancellationToken ct)
    {
        await EnsureZoneReadAsync(userId, tenantId, zoneId, ct);
        return await dbContext.AppUsers.AsNoTracking().SingleAsync(x => x.Id == userId, ct);
    }

    private async Task<PlantingSeason> HarvestSeasonAsync(Guid zoneId, Guid seasonId, CancellationToken ct) =>
        await dbContext.PlantingSeasons.Include(x => x.Zone).ThenInclude(x => x.Field).ThenInclude(x => x.Farm)
            .SingleOrDefaultAsync(x => x.Id == seasonId && x.ZoneId == zoneId, ct)
        ?? throw new ResourceNotFoundException("Planting Season was not found under this Zone in the current Tenant.");

    private async Task<SeasonHarvestBatch> HarvestBatchAsync(Guid seasonId, Guid batchId, CancellationToken ct) =>
        await dbContext.SeasonHarvestBatches.SingleOrDefaultAsync(x => x.Id == batchId && x.PlantingSeasonId == seasonId && x.ArchivedAtUtc == null, ct)
        ?? throw new ResourceNotFoundException("Không tìm thấy đợt thu hoạch trong vụ này.");

    /// <summary>
    /// Vụ đang canh tác: Owner và Farmer được giao Zone ghi đợt; Farmer chỉ sửa/xóa đợt của chính mình.
    /// Vụ đã hoàn thành: chỉ Owner được sửa (đính chính). Vụ dự kiến/đã hủy: không ghi sản lượng.
    /// </summary>
    private static void EnsureHarvestWritable(AppUser user, PlantingSeason season, SeasonHarvestBatch? batch)
    {
        var owner = user.Role is UserRole.FarmOwner or UserRole.PlatformAdmin;
        switch (season.Status)
        {
            case PlantingSeasonStatus.InProgress:
                if (!owner && batch is not null && batch.RecordedByUserId != user.Id)
                    throw new AuthorizationException("Farmer chỉ được sửa hoặc xóa đợt thu hoạch do chính mình ghi.");
                return;
            case PlantingSeasonStatus.Completed:
                if (!owner) throw new AuthorizationException("Vụ đã kết thúc: chỉ chủ trang trại được sửa sản lượng.");
                return;
            default:
                throw new ResourceConflictException("Chỉ ghi sản lượng cho vụ đang canh tác hoặc đã kết thúc (vụ dự kiến/đã hủy không có thu hoạch).");
        }
    }

    private static bool CanWriteHarvest(AppUser user, PlantingSeason season) =>
        season.Status == PlantingSeasonStatus.InProgress
        || (season.Status == PlantingSeasonStatus.Completed && user.Role is UserRole.FarmOwner or UserRole.PlatformAdmin);

    private async Task ApplyHarvestAsync(AppUser user, PlantingSeason season, SeasonHarvestBatch batch, SaveSeasonHarvestCommand c, CancellationToken ct)
    {
        if (c.QuantityKg <= 0 || c.QuantityKg > HarvestBatches.MaxKg)
            throw new RequestValidationException("quantityKg", "Số kg phải lớn hơn 0 và tối đa 999.999.999.");
        var today = HarvestBatches.FarmToday(season.Zone.Field.Farm.TimeZone, DateTime.UtcNow);
        if (c.HarvestDate < season.StartDate) throw new RequestValidationException("harvestDate", "Ngày thu hoạch không được trước ngày bắt đầu vụ.");
        if (c.HarvestDate > today) throw new RequestValidationException("harvestDate", "Ngày thu hoạch không được ở tương lai.");
        if (season.ActualEndDate.HasValue && season.Status == PlantingSeasonStatus.Completed && c.HarvestDate > season.ActualEndDate.Value)
            throw new RequestValidationException("harvestDate", "Ngày thu hoạch không được sau ngày kết thúc vụ.");
        if (c.FarmTaskId.HasValue && c.FarmTaskId != batch.FarmTaskId)
        {
            var isLinkedToSeason = await dbContext.SeasonActivityIndexes.AsNoTracking()
                .AnyAsync(l => l.Kind == SeasonActivityKinds.TaskLink && l.SourceId == c.FarmTaskId.Value && l.ScopeId == season.Id, ct);
            var task = isLinkedToSeason
                ? await dbContext.FarmTasks.AsNoTracking().Include(x => x.Assignments).SingleOrDefaultAsync(x => x.Id == c.FarmTaskId.Value, ct)
                : null;
            if (task is null)
                throw new RequestValidationException("farmTaskId", "Công việc không thuộc vụ này.");
            if (task.TaskType != FarmTaskType.Harvesting) throw new RequestValidationException("farmTaskId", "Chỉ gắn được với công việc loại Thu hoạch.");
            if (user.Role == UserRole.Farmer && !task.Assignments.Any(a => a.FarmerId == user.Id && a.Status != FarmTaskStatus.Cancelled && a.Status != FarmTaskStatus.Declined))
                throw new AuthorizationException("Farmer chỉ gắn đợt thu hoạch với công việc được giao cho mình.");
        }
        batch.HarvestDate = c.HarvestDate;
        batch.QuantityKg = c.QuantityKg;
        batch.QualityGrade = Optional(c.QualityGrade, 100);
        batch.Notes = Optional(c.Notes, 1000);
        batch.FarmTaskId = c.FarmTaskId;
    }

    private async Task<SeasonHarvestView> HarvestViewAsync(AppUser user, PlantingSeason season, CancellationToken ct)
    {
        var rows = await dbContext.SeasonHarvestBatches.AsNoTracking()
            .Where(x => x.PlantingSeasonId == season.Id && x.ArchivedAtUtc == null)
            .OrderByDescending(x => x.HarvestDate).ThenByDescending(x => x.CreatedAtUtc)
            .Select(x => new
            {
                x.Id, x.HarvestDate, x.QuantityKg, x.QualityGrade, x.Notes, x.FarmTaskId, x.RecordedByUserId, x.CreatedAtUtc, x.UpdatedAtUtc,
                TaskTitle = dbContext.FarmTasks.Where(t => t.Id == x.FarmTaskId).Select(t => t.Title).FirstOrDefault(),
                RecordedBy = dbContext.AppUsers.Where(u => u.Id == x.RecordedByUserId).Select(u => u.FullName).FirstOrDefault()
            }).ToListAsync(ct);
        var canAdd = CanWriteHarvest(user, season);
        var owner = user.Role is UserRole.FarmOwner or UserRole.PlatformAdmin;
        var batches = rows.Select(x => new SeasonHarvestBatchView(x.Id, x.HarvestDate, x.QuantityKg, x.QualityGrade, x.Notes, x.FarmTaskId, x.TaskTitle,
            x.RecordedByUserId, x.RecordedBy, x.CreatedAtUtc, x.UpdatedAtUtc, canAdd && (owner || x.RecordedByUserId == user.Id))).ToList();
        var byQuality = batches.GroupBy(x => x.QualityGrade)
            .Select(g => new SeasonHarvestQualityTotal(g.Key, g.Sum(x => x.QuantityKg), g.Count()))
            .OrderByDescending(x => x.QuantityKg).ToList();
        // Chưa có đợt: dùng tổng của vụ (vd. 0 kg đã chốt) để màn sản lượng khớp với báo cáo.
        return new SeasonHarvestView(season.Id, season.Status.ToString(), batches.Count == 0 ? season.ActualYieldKg : batches.Sum(x => x.QuantityKg),
            batches.Count, canAdd, byQuality, batches);
    }
}
