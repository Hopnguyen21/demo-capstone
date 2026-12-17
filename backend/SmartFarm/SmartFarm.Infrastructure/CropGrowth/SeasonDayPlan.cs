using Microsoft.EntityFrameworkCore;
using SmartFarm.Domain.Entities;
using SmartFarm.Infrastructure.Persistence;
using SmartFarm.Infrastructure.Platform;

namespace SmartFarm.Infrastructure.CropGrowth;

/// <summary>
/// Các ca tưới của MỘT ngày trong lịch tưới theo ngày của vụ, theo đúng thứ tự ưu tiên của màn lịch:
/// ngày tùy chỉnh → ca của giai đoạn (theo số ngày) trong hồ sơ → lịch mẫu của cây → không tưới.
/// </summary>
internal static class SeasonDayPlan
{
    internal sealed record Result(int DayNumber, string Source, GrowthStage? Stage, IReadOnlyList<CropIrrigationPlanReader.Session> Sessions);

    /// <summary>Ngày canh tác (1-based) của vụ tại thời điểm <paramref name="nowUtc"/> theo múi giờ của Farm.</summary>
    internal static int DayNumber(PlantingSeason season, string timeZoneId, DateTime nowUtc)
    {
        TimeZoneInfo tz;
        try { tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { tz = TimeZoneInfo.Utc; }
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tz)).DayNumber - season.StartDate.DayNumber + 1;
    }

    /// <summary>
    /// Kế hoạch của ngày hiện tại; null khi vụ chưa bắt đầu. Quá ngày kết thúc dự kiến thì dùng giai đoạn cuối. Vụ phải được nạp kèm GrowthProfile.Crop và
    /// GrowthProfile.Stages.IrrigationSessions.
    /// </summary>
    internal static async Task<Result?> ResolveAsync(SmartFarmDbContext db, PlantingSeason season, string timeZoneId, DateTime nowUtc, CancellationToken ct)
    {
        var n = DayNumber(season, timeZoneId, nowUtc);
        if (n < 1) return null;
        // Vụ còn canh tác quá ngày kết thúc dự kiến, hoặc quá tổng số ngày các giai đoạn của hồ sơ: cây vẫn ngoài ruộng nên tiếp tục
        // tưới theo giai đoạn cuối, không để Zone mất lịch tưới mà không ai hay. Ngày tùy chỉnh chỉ áp dụng trong thời gian của vụ.
        var stage = CropGrowthService.StageForDayOrLast(season.GrowthProfile.Stages, n);
        var custom = n > CropGrowthService.SeasonTotalDays(season) ? null : await db.SeasonIrrigationDays.AsNoTracking().Include(x => x.Sessions)
            .FirstOrDefaultAsync(x => x.Plan.PlantingSeasonId == season.Id && x.DayNumber == n, ct);
        if (custom is not null)
            return new(n, "SeasonOverride", stage, custom.Sessions.Where(x => x.Enabled).OrderBy(x => x.SortOrder)
                .Select(x => new CropIrrigationPlanReader.Session(x.Title, x.StartTime.Hour, x.StartTime.Minute, x.DurationSeconds)).ToList());
        if (stage is null) return new(n, "None", null, []);
        if (stage.IrrigationSessions.Count > 0)
            return new(n, "Profile", stage, stage.IrrigationSessions.Where(x => x.Enabled).OrderBy(x => x.SortOrder)
                .Select(x => new CropIrrigationPlanReader.Session(x.Title, x.StartTime.Hour, x.StartTime.Minute, x.DurationSeconds)).ToList());
        var crop = CropGrowthService.ReadCropSessions(season.GrowthProfile.Crop?.CalendarIrrigationPlan, season.GrowthProfile.Crop?.Name ?? "profile");
        return new(n, crop.Count > 0 ? "Crop" : "None", stage, crop);
    }
}
