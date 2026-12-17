using SmartFarm.Application.Common.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace SmartFarm.Api.HostedServices;

public sealed class ControlAutomationWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ControlAutomationWorker> logger) : BackgroundService
{
    // Đồng bộ lịch tưới theo kế hoạch ngày của vụ: đủ để đổi lịch ngay sau nửa đêm (giờ Farm) mà không quét mỗi 5 giây.
    private static readonly TimeSpan DailyPlanSyncInterval = TimeSpan.FromMinutes(1);
    private DateTime lastDailyPlanSyncUtc = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Schedules are minute-based, but a one-minute polling interval can
        // dispatch a one-minute irrigation run almost at its end. Poll more
        // frequently so a due schedule is dispatched within a few seconds.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var control = scope.ServiceProvider.GetRequiredService<IControlService>();
                var now = clock.GetUtcNow().UtcDateTime;
                // A stale command cleanup failure must not prevent schedules from running.
                try { await control.ExpireTimedOutAsync(now, stoppingToken); }
                catch (DbUpdateConcurrencyException exception)
                {
                    logger.LogError(exception, "Control command cleanup concurrency conflict on {Entries}.", DescribeEntries(exception));
                }
                catch (Exception exception) { logger.LogError(exception, "Control command cleanup failed; continuing scheduled automation."); }
                try { await control.DispatchPendingEmergencyStopsAsync(stoppingToken); }
                catch (Exception exception) { logger.LogError(exception, "Pending emergency stop dispatch failed."); }
                try { await control.DispatchPendingAiCommandsAsync(stoppingToken); }
                catch (Exception exception) { logger.LogError(exception, "Pending command dispatch failed; continuing scheduled automation."); }
                if (now - lastDailyPlanSyncUtc >= DailyPlanSyncInterval)
                {
                    lastDailyPlanSyncUtc = now;
                    // Chuyển giai đoạn trước, để ngưỡng cảnh báo của vụ khớp với ngày canh tác như lịch tưới.
                    try { await scope.ServiceProvider.GetRequiredService<ICropGrowthService>().AdvanceSeasonStagesByDayAsync(now, stoppingToken); }
                    catch (Exception exception) { logger.LogError(exception, "Automatic growth stage advance failed; continuing scheduled automation."); }
                    try { await scope.ServiceProvider.GetRequiredService<SmartFarm.Application.Features.Platform.IScheduleSyncService>().SyncSeasonDailyPlansAsync(now, stoppingToken); }
                    catch (Exception exception) { logger.LogError(exception, "Daily season irrigation plan sync failed; continuing scheduled automation."); }
                }
                await control.ProcessDueSchedulesAsync(now, stoppingToken);
            }
            catch (DbUpdateConcurrencyException exception)
            {
                logger.LogError(exception, "Control automation concurrency conflict on {Entries}.", DescribeEntries(exception));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception exception) { logger.LogError(exception, "Control automation cycle failed."); }
        }
    }

    private static string DescribeEntries(DbUpdateConcurrencyException exception) => string.Join(
        ", ",
        exception.Entries.Select(entry =>
        {
            var id = entry.Properties.FirstOrDefault(property => property.Metadata.Name == "Id")?.CurrentValue;
            return $"{entry.Metadata.ClrType.Name}#{id ?? "unknown"}:{entry.State}";
        }));
}
