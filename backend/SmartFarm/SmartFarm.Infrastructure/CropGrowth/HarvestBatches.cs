using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SmartFarm.Application.Common.Exceptions;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;

namespace SmartFarm.Infrastructure.CropGrowth;

/// <summary>Quy tắc chung của đợt thu hoạch, dùng cho màn sản lượng và cho việc "Thu hoạch" khi Farmer nộp kết quả.</summary>
internal static class HarvestBatches
{
    internal const decimal MaxKg = 999_999_999m;

    internal static DateOnly FarmToday(string timeZoneId, DateTime nowUtc)
    {
        TimeZoneInfo tz;
        try { tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { tz = TimeZoneInfo.Utc; }
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz));
    }

    internal static string Describe(SeasonHarvestBatch b) =>
        $"{b.HarvestDate:dd/MM/yyyy}: {b.QuantityKg:0.##} kg{(string.IsNullOrWhiteSpace(b.QualityGrade) ? "" : $" ({b.QualityGrade})")}";

    /// <summary>
    /// Lưu các thay đổi đợt đang chờ, rồi đặt tổng sản lượng của vụ = tổng các đợt còn hiệu lực (null nếu không còn đợt nào)
    /// và ghi một mốc "tổng sản lượng" kèm mô tả thay đổi vào lịch sử mùa vụ.
    /// </summary>
    internal static async Task SaveAndRecalculateAsync(SmartFarmDbContext db, PlantingSeason season, Guid actorUserId, string change, CancellationToken ct)
    {
        await using var tx = await LockSeasonAsync(db, season.Id, ct);
        await RecalculateAsync(db, season, actorUserId, change, ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Khóa hàng của vụ (FOR UPDATE) trong một transaction mới. Mọi thao tác đổi sản lượng hoặc trạng thái vụ (thêm/sửa/xóa đợt,
    /// nộp việc Thu hoạch, kết thúc vụ) phải lấy khóa này TRƯỚC khi đọc trạng thái vụ, để không ghi đợt vào vụ vừa bị đóng.
    /// Nếu đang có transaction (người gọi đã khóa) thì không mở thêm.
    /// </summary>
    internal static async Task<IDbContextTransaction?> LockSeasonAsync(SmartFarmDbContext db, Guid seasonId, CancellationToken ct)
    {
        if (!db.Database.IsRelational() || db.Database.CurrentTransaction is not null) return null;

        var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM planting_seasons WHERE id = {seasonId} FOR UPDATE", ct);
            return tx;
        }
        catch
        {
            await tx.DisposeAsync();
            throw;
        }
    }

    internal static async Task RecalculateAsync(SmartFarmDbContext db, PlantingSeason season, Guid actorUserId, string change, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        var active = await db.SeasonHarvestBatches.Where(x => x.PlantingSeasonId == season.Id && x.ArchivedAtUtc == null)
            .Select(x => x.QuantityKg).ToListAsync(ct);
        season.ActualYieldKg = active.Count == 0 ? null : active.Sum();
        db.Entry(season).Property(x => x.ActualYieldKg).IsModified = true;
        SeasonLinkIndex.RecordHarvest(db, season.Id, actorUserId, season.ActualYieldKg ?? 0, change);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Farmer nộp kết quả việc "Thu hoạch" kèm số kg: ghi (hoặc cập nhật, nếu nộp lại) đúng MỘT đợt của Farmer này cho việc đó.
    /// Không có số kg thì không làm gì. Việc phải là Thu hoạch và thuộc vụ đang canh tác.
    /// </summary>
    internal static async Task RecordFromTaskAsync(SmartFarmDbContext db, FarmTask task, FarmTaskAssignment assignment,
        FarmTaskStatus previousStatus, decimal? harvestedKg, string? qualityGrade, DateTime nowUtc, CancellationToken ct)
    {
        if (harvestedKg is null) return;
        if (task.TaskType != FarmTaskType.Harvesting)
            throw new RequestValidationException("harvestedKg", "Chỉ công việc loại Thu hoạch mới ghi được số kg thu hoạch.");
        if (harvestedKg <= 0 || harvestedKg > MaxKg)
            throw new RequestValidationException("harvestedKg", "Số kg thu hoạch phải lớn hơn 0 và tối đa 999.999.999.");
        var taskSeasonId = await SeasonLinkIndex.GetTaskSeasonIdAsync(db, task.Id, ct);
        if (!taskSeasonId.HasValue)
            throw new ResourceConflictException("Công việc không gắn với vụ nào nên không ghi được sản lượng.");
        var grade = string.IsNullOrWhiteSpace(qualityGrade) ? null : qualityGrade.Trim();
        if (grade?.Length > 100) throw new RequestValidationException("harvestQualityGrade", "Phân loại chất lượng tối đa 100 ký tự.");

        await using var tx = await LockSeasonAsync(db, taskSeasonId.Value, ct);
        var season = await db.PlantingSeasons.Include(x => x.Zone).ThenInclude(x => x.Field).ThenInclude(x => x.Farm)
            .SingleAsync(x => x.Id == taskSeasonId.Value, ct);
        // Đọc trạng thái mới nhất sau khi khóa: vụ có thể đã được tải (đã theo dõi) cùng công việc trước khi khóa.
        var status = await db.PlantingSeasons.AsNoTracking().Where(x => x.Id == season.Id).Select(x => x.Status).SingleAsync(ct);
        if (status != PlantingSeasonStatus.InProgress)
            throw new ResourceConflictException("Vụ của công việc không còn canh tác nên không ghi thêm sản lượng.");
        if (!await db.FarmTaskAssignments.AsNoTracking().AnyAsync(x => x.Id == assignment.Id && x.Status == previousStatus &&
            x.AssignmentVersion == assignment.AssignmentVersion, ct))
            throw new ResourceConflictException("Phân công đã thay đổi hoặc kết quả thu hoạch đã được nộp.");

        var farmerId = assignment.FarmerId;
        var batch = await db.SeasonHarvestBatches.Where(x => x.FarmTaskId == task.Id && x.RecordedByUserId == farmerId && x.ArchivedAtUtc == null)
            .OrderBy(x => x.CreatedAtUtc).FirstOrDefaultAsync(ct);
        string change;
        if (batch is null)
        {
            var today = FarmToday(season.Zone.Field.Farm.TimeZone, nowUtc);
            var harvestDate = today < season.StartDate ? season.StartDate : today;
            batch = new SeasonHarvestBatch
            {
                PlantingSeasonId = season.Id, FarmTaskId = task.Id, RecordedByUserId = farmerId,
                HarvestDate = harvestDate, QuantityKg = harvestedKg.Value, QualityGrade = grade,
                Notes = $"Từ công việc: {task.Title}"
            };
            db.SeasonHarvestBatches.Add(batch);
            change = $"Thêm đợt {Describe(batch)} từ công việc “{task.Title}”.";
        }
        else
        {
            var before = Describe(batch);
            batch.QuantityKg = harvestedKg.Value; batch.QualityGrade = grade;
            change = $"Sửa đợt {before} → {Describe(batch)} (nộp lại công việc “{task.Title}”).";
        }
        await RecalculateAsync(db, season, farmerId, change, ct);
        if (tx is not null) await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Chủ trang trại gỡ Farmer khỏi việc Thu hoạch khi kết quả chưa được duyệt: kết quả đó bị bỏ, nên số kg Farmer đã ghi
    /// từ việc này cũng không còn tính vào sản lượng (đợt được lưu trữ, lịch sử ghi lại). Lưu cùng các thay đổi đang chờ.
    /// </summary>
    internal static async Task SaveWithdrawingTaskHarvestAsync(SmartFarmDbContext db, FarmTask task, Guid farmerId, Guid actorUserId, DateTime nowUtc, CancellationToken ct)
    {
        var batches = task.TaskType != FarmTaskType.Harvesting ? [] : await db.SeasonHarvestBatches
            .Where(x => x.FarmTaskId == task.Id && x.RecordedByUserId == farmerId && x.ArchivedAtUtc == null).ToListAsync(ct);
        var season = batches.Count == 0 ? null : await db.PlantingSeasons.SingleAsync(x => x.Id == batches[0].PlantingSeasonId, ct);
        if (season is null || season.Status != PlantingSeasonStatus.InProgress) { await db.SaveChangesAsync(ct); return; }
        foreach (var b in batches) { b.ArchivedAtUtc = nowUtc; b.ArchivedByUserId = actorUserId; }
        await SaveAndRecalculateAsync(db, season, actorUserId,
            $"Xóa đợt {string.Join("; ", batches.Select(Describe))} (gỡ người làm khỏi công việc “{task.Title}”).", ct);
    }
}
