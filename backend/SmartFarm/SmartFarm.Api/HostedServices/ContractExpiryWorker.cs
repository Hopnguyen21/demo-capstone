using Microsoft.EntityFrameworkCore;
using SmartFarm.Application.Common.Interfaces;
using SmartFarm.Application.Features.Notifications;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;
using SmartFarm.Infrastructure.Platform;

namespace SmartFarm.Api.HostedServices;

/// <summary>
/// Gửi thông báo khi hợp đồng Zone sắp hết hạn hoặc vừa hết hạn, cho Chủ trang trại của Tenant và các Admin (Admin là người gia hạn).
/// Mốc nhắc: còn xx ngày (cấu hình qua contract.expiry_warning_days, mặc định 30), 14, 7 ngày và khi đã hết hạn (trong 7 ngày đầu).
/// Mỗi (hợp đồng, ngày hết hạn, mốc, người nhận) chỉ nhắc MỘT lần, kể cả khi đã đọc; gia hạn xong ngày hết hạn đổi nên kỳ sau nhắc lại từ đầu.
/// </summary>
public sealed class ContractExpiryWorker(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<ContractExpiryWorker> logger) : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    /// <summary>Các mốc còn lại (ngày) theo thứ tự giảm dần; 0 = đã hết hạn.</summary>
    public static readonly int[] Milestones = [30, 14, 7, 0];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
                var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();
                var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
                var created = await NotifyOnceAsync(db, notifications, today, stoppingToken);
                if (created > 0) logger.LogInformation("Đã gửi {Count} thông báo hợp đồng sắp hết hạn.", created);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Contract expiry check failed");
            }

            await Task.Delay(CheckInterval, stoppingToken);
        }
    }

    /// <summary>Một lượt quét (gọi trực tiếp được khi kiểm thử với đồng hồ giả). Trả số thông báo MỚI được tạo.</summary>
    public static async Task<int> NotifyOnceAsync(SmartFarmDbContext db, INotificationService notifications, DateOnly today, CancellationToken ct)
    {
        var configuredDays = await PlatformSettingsStore.GetDecimalAsync(db, PlatformSettingKeys.ContractExpiryWarningDays, ct);
        var warningDays = Math.Clamp((int)Math.Round(configuredDays, MidpointRounding.AwayFromZero), 1, 365);
        var limit = today.AddDays(warningDays);
        var oldest = today.AddDays(-7);
        var contracts = await db.ZoneContracts.AsNoTracking()
            .Include(c => c.Zone)
            .Where(c => c.Status != ZoneContractStatus.Terminated && c.Status != ZoneContractStatus.Renewed
                        && c.EndDate <= limit && c.EndDate >= oldest)
            .ToListAsync(ct);
        if (contracts.Count == 0) return 0;

        // Hợp đồng lắp đặt chưa nghiệm thu (IsAcceptanceSigned == false) chưa bắt đầu mốc thời hạn chính thức → không gửi cảnh báo hết hạn sớm.
        var zoneIds = contracts.Select(c => c.ZoneId).Distinct().ToList();
        var pendingAcceptanceSrTags = (await db.ServiceRequests.AsNoTracking()
            .Where(sr => zoneIds.Contains(sr.ZoneId)
                         && sr.IsDepositPaid
                         && !sr.IsAcceptanceSigned
                         && sr.Status != ServiceRequestStatus.Closed
                         && sr.Status != ServiceRequestStatus.Resolved
                         && sr.Status != ServiceRequestStatus.Cancelled)
            .Select(sr => new { sr.Id, sr.ZoneId })
            .ToListAsync(ct))
            .Select(sr => (sr.ZoneId, Tag: $"#{sr.Id.ToString()[..8].ToUpper()}"))
            .ToList();

        if (pendingAcceptanceSrTags.Count > 0)
        {
            contracts = contracts
                .Where(c => !pendingAcceptanceSrTags.Any(p =>
                    p.ZoneId == c.ZoneId
                    && c.Notes != null
                    && c.Notes.Contains(p.Tag, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (contracts.Count == 0) return 0;
        }

        var tenantIds = contracts.Select(c => c.TenantId).Distinct().ToList();
        var owners = await db.AppUsers.AsNoTracking()
            .Where(u => u.Role == UserRole.FarmOwner && u.Status == AccountStatus.Active && u.TenantId != null && tenantIds.Contains(u.TenantId.Value))
            .Select(u => new { u.Id, TenantId = u.TenantId!.Value })
            .ToListAsync(ct);
        var adminIds = await db.AppUsers.AsNoTracking()
            .Where(u => u.Role == UserRole.PlatformAdmin && u.Status == AccountStatus.Active)
            .Select(u => u.Id).ToListAsync(ct);

        var created = 0;
        foreach (var c in contracts)
        {
            var days = c.EndDate.DayNumber - today.DayNumber;
            var milestone = MilestoneFor(days, warningDays);
            var expired = days < 0;
            var title = expired ? "Hợp đồng đã hết hạn" : "Hợp đồng sắp hết hạn";
            var zone = c.Zone?.Name ?? "Zone";
            var when = c.EndDate.ToString("dd/MM/yyyy");
            var message = expired
                ? $"Hợp đồng {c.ContractNumber} ({zone}) đã hết hạn từ {when}. Cần gia hạn hoặc tái ký."
                : days == 0
                    ? $"Hợp đồng {c.ContractNumber} ({zone}) hết hạn hôm nay ({when}). Cần gia hạn ngay."
                    : $"Hợp đồng {c.ContractNumber} ({zone}) còn {days} ngày, hết hạn {when}. Hãy gửi yêu cầu gia hạn.";
            var severity = days <= 7 ? AlertSeverity.Critical : AlertSeverity.Warning;
            var reference = $"contract-expiry:{c.Id}:{c.EndDate:yyyyMMdd}:{milestone}";

            var recipients = owners.Where(o => o.TenantId == c.TenantId).Select(o => (o.Id, (Guid?)c.TenantId))
                .Concat(adminIds.Select(a => (a, (Guid?)null)));
            foreach (var (userId, tenantId) in recipients)
            {
                var before = await db.Notifications.AsNoTracking().AnyAsync(n => n.UserId == userId && n.Type == NotificationType.Contract && n.ReferenceId == reference, ct);
                if (before) continue;
                await notifications.CreateNotificationAsync(new CreateNotificationCommand(
                    userId, tenantId, title, message, NotificationType.Contract, severity,
                    TargetUrl: "/zone-contracts", ReferenceId: reference, DeduplicateByReference: true), ct);
                created++;
            }
        }
        return created;
    }

    /// <summary>Danh sách mốc nhắc (giảm dần) theo ngưỡng cảnh báo xx ngày của Admin.</summary>
    public static int[] BuildMilestones(int warningDays)
    {
        var clamped = Math.Clamp(warningDays, 1, 365);
        var list = new List<int> { clamped };
        if (clamped > 14) list.Add(14);
        if (clamped > 7) list.Add(7);
        list.Add(0);
        return [.. list];
    }

    /// <summary>Mốc đang áp dụng cho số ngày còn lại: mốc nhỏ nhất mà ngày còn lại đã chạm tới (xx → 14 → 7 → 0).</summary>
    public static int MilestoneFor(int daysRemaining, int warningDays = 30)
    {
        var milestones = BuildMilestones(warningDays);
        var current = milestones[0];
        foreach (var m in milestones)
            if (daysRemaining <= m) current = m;
        return current;
    }
}
