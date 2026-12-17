using Microsoft.EntityFrameworkCore;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;

namespace SmartFarm.Infrastructure.Control;

/// <summary>Ghi nhật ký thay đổi lịch điều khiển để lịch sử mùa vụ còn dấu vết sau khi lịch bị sửa/lưu trữ.</summary>
internal static class ControlScheduleHistory
{
    /// <summary>Ảnh chụp các trường của lịch mà người dùng sửa được.</summary>
    internal sealed record Snapshot(string Name, string Cron, int DurationSeconds, bool RainDelay, decimal? RainThreshold, bool IsActive)
    {
        public static Snapshot Of(ControlSchedule x) => new(x.Name, x.CronExpression, x.DurationSeconds, x.EnableRainDelay, x.RainThresholdPercent, x.IsActive);
    }

    /// <summary>Ghi sự kiện sau khi sửa: chỉ bật/tắt thì là Tạm dừng/Bật lại, có đổi nội dung thì là Sửa lịch (kèm các thay đổi).</summary>
    public static async Task RecordUpdateAsync(SmartFarmDbContext db, ControlSchedule schedule, Snapshot before, Guid actorUserId, CancellationToken ct)
    {
        var after = Snapshot.Of(schedule);
        var changes = new List<string>();
        if (before.Name != after.Name) changes.Add($"Tên “{before.Name}” → “{after.Name}”");
        if (before.Cron != after.Cron) changes.Add($"Giờ chạy {FormatCron(before.Cron)} → {FormatCron(after.Cron)}");
        if (before.DurationSeconds != after.DurationSeconds) changes.Add($"Thời lượng {FormatDuration(before.DurationSeconds)} → {FormatDuration(after.DurationSeconds)}");
        if (before.RainDelay != after.RainDelay || before.RainThreshold != after.RainThreshold)
            changes.Add($"Hoãn khi mưa {FormatRain(before.RainDelay, before.RainThreshold)} → {FormatRain(after.RainDelay, after.RainThreshold)}");
        var toggled = before.IsActive != after.IsActive;
        if (changes.Count == 0 && !toggled) return;
        if (changes.Count == 0)
        {
            await RecordAsync(db, schedule, after.IsActive ? ControlScheduleEventType.ScheduleResumed : ControlScheduleEventType.SchedulePaused, actorUserId, null, ct);
            return;
        }
        if (toggled) changes.Add(after.IsActive ? "Bật lại lịch" : "Tạm dừng lịch");
        await RecordAsync(db, schedule, ControlScheduleEventType.ScheduleUpdated, actorUserId, string.Join("\n", changes), ct);
    }

    public static async Task RecordAsync(SmartFarmDbContext db, ControlSchedule schedule, ControlScheduleEventType type, Guid? actorUserId, string? detail, CancellationToken ct)
    {
        // Lịch của vụ thuộc vụ đó; lịch chung Zone thuộc vụ đang canh tác của Zone lúc thay đổi (nếu có).
        var scheduleSeasonId = await SeasonLinkIndex.GetScheduleSeasonIdAsync(db, schedule.Id, ct);
        var seasonId = scheduleSeasonId ?? await db.PlantingSeasons.AsNoTracking()
            .Where(x => x.ZoneId == schedule.ZoneId && x.Status == PlantingSeasonStatus.InProgress)
            .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        SeasonLinkIndex.RecordScheduleEvent(db, schedule, seasonId, type, actorUserId, detail);
    }

    private static string FormatCron(string cron)
    {
        var parts = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 5 && int.TryParse(parts[0], out var minute) && int.TryParse(parts[1], out var hour) &&
            parts[2] == "*" && parts[3] == "*" && parts[4] == "*"
            ? $"{hour:00}:{minute:00} hằng ngày"
            : cron;
    }

    private static string FormatDuration(int seconds) =>
        seconds % 60 == 0 ? $"{seconds / 60} phút" : seconds >= 60 ? $"{seconds / 60} phút {seconds % 60} giây" : $"{seconds} giây";

    private static string FormatRain(bool enabled, decimal? threshold) =>
        !enabled ? "tắt" : threshold.HasValue ? $"bật ({threshold.Value:0.#}%)" : "bật";
}
