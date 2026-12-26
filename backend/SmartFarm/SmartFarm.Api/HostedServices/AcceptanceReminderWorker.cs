using Microsoft.EntityFrameworkCore;
using SmartFarm.Application.Common.Interfaces;
using SmartFarm.Application.Features.Notifications;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;

namespace SmartFarm.Api.HostedServices;

/// <summary>
/// Tự động nhắc Chủ trang trại bấm nghiệm thu sau khi KTV đã hoàn tất lắp đặt (DeploymentRequest = Completed),
/// và gửi cảnh báo cho nhân sự theo dõi (Admin + KTV phụ trách) khi khách quên nghiệm thu quá hạn.
/// Mốc nhắc:
/// - Từ ngày thứ 3: nhắc Chủ trang trại (Warning).
/// - Từ ngày thứ 7: nhắc khẩn Chủ trang trại (Critical) + cảnh báo Admin & KTV phụ trách theo dõi (Critical).
/// Mỗi (yêu cầu, mốc, người nhận) chỉ gửi đúng 1 lần nhờ ReferenceId.
/// </summary>
public sealed class AcceptanceReminderWorker(
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<AcceptanceReminderWorker> logger) : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);
    public const int OwnerReminderDays = 3;
    public const int StaffEscalationDays = 7;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
                var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();
                var nowUtc = clock.GetUtcNow().UtcDateTime;
                var created = await NotifyOnceAsync(db, notifications, nowUtc, stoppingToken);
                if (created > 0)
                    logger.LogInformation("Đã gửi {Count} thông báo nhắc nghiệm thu / cảnh báo theo dõi.", created);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Acceptance reminder check failed");
            }

            await Task.Delay(CheckInterval, stoppingToken);
        }
    }

    /// <summary>Một lượt quét (gọi trực tiếp được trong kiểm thử với đồng hồ giả). Trả số thông báo mới được tạo.</summary>
    public static async Task<int> NotifyOnceAsync(
        SmartFarmDbContext db,
        INotificationService notifications,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var pending = await db.ServiceRequests.AsNoTracking()
            .Include(sr => sr.Zone)
            .Include(sr => sr.Farm)
            .Include(sr => sr.DeploymentRequest)
                .ThenInclude(d => d.Decisions)
            .Where(sr =>
                sr.IsDepositPaid &&
                !sr.IsAcceptanceSigned &&
                sr.Status != ServiceRequestStatus.Closed &&
                sr.Status != ServiceRequestStatus.Resolved &&
                sr.Status != ServiceRequestStatus.Cancelled &&
                sr.DeploymentRequest.Status == DeploymentRequestStatus.Completed)
            .ToListAsync(ct);

        var candidates = pending
            .Where(sr => IsInstallationCode(sr.FailureCode))
            .ToList();
        if (candidates.Count == 0) return 0;

        var tenantIds = candidates.Select(c => c.TenantId).Distinct().ToList();
        var owners = await db.AppUsers.AsNoTracking()
            .Where(u => u.Role == UserRole.FarmOwner && u.Status == AccountStatus.Active && u.TenantId != null && tenantIds.Contains(u.TenantId.Value))
            .Select(u => new { u.Id, TenantId = u.TenantId!.Value })
            .ToListAsync(ct);
        var adminIds = await db.AppUsers.AsNoTracking()
            .Where(u => u.Role == UserRole.PlatformAdmin && u.Status == AccountStatus.Active)
            .Select(u => u.Id)
            .ToListAsync(ct);

        var created = 0;
        foreach (var sr in candidates)
        {
            var completedAtUtc = sr.DeploymentRequest.CompletedAtUtc
                ?? sr.DeploymentRequest.Decisions
                    .Where(d => string.Equals(d.DecisionType, "DeploymentCompleted", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(d.DecisionType, "Completed", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(d.ToStatus, nameof(DeploymentRequestStatus.Completed), StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(d => d.CreatedAtUtc)
                    .Select(d => (DateTime?)d.CreatedAtUtc)
                    .FirstOrDefault()
                ?? sr.DeploymentRequest.UpdatedAtUtc
                ?? sr.DeploymentRequest.CreatedAtUtc;

            var daysWaiting = (int)Math.Floor((nowUtc - completedAtUtc).TotalDays);
            if (daysWaiting < OwnerReminderDays) continue;

            var zoneName = string.IsNullOrWhiteSpace(sr.Zone?.Name) ? "Khu vực" : sr.Zone.Name;
            var farmName = string.IsNullOrWhiteSpace(sr.Farm?.Name) ? "Trang trại" : sr.Farm.Name;
            var ownerTargetUrl = $"/owner/support?requestId={sr.Id}";
            var tenantOwners = owners.Where(o => o.TenantId == sr.TenantId).ToList();

            // Mốc 1 (>= 3 ngày) hoặc Mốc 2 (>= 7 ngày) cho Chủ trang trại
            var ownerMilestone = daysWaiting >= StaffEscalationDays ? StaffEscalationDays : OwnerReminderDays;
            var ownerRef = $"acceptance-reminder:owner:{sr.Id}:d{ownerMilestone}";
            var ownerTitle = ownerMilestone >= StaffEscalationDays
                ? "Nhắc nhở khẩn: Vui lòng xác nhận nghiệm thu IoT"
                : "Nhắc nhở nghiệm thu bàn giao hệ thống IoT";
            var ownerMessage = $"Hệ thống IoT tại {zoneName} ({farmName}) đã hoàn tất lắp đặt {daysWaiting} ngày trước. Vui lòng kiểm tra và bấm xác nhận nghiệm thu để kích hoạt mốc thời hạn hợp đồng và bảo hành thiết bị.";
            var ownerSeverity = ownerMilestone >= StaffEscalationDays ? AlertSeverity.Critical : AlertSeverity.Warning;

            foreach (var owner in tenantOwners)
            {
                if (await AlreadySentAsync(db, owner.Id, ownerRef, ct)) continue;
                await notifications.CreateNotificationAsync(new CreateNotificationCommand(
                    owner.Id, sr.TenantId, ownerTitle, ownerMessage, NotificationType.Contract, ownerSeverity,
                    TargetUrl: ownerTargetUrl, ReferenceId: ownerRef, DeduplicateByReference: true), ct);
                created++;
            }

            // Mốc 2 (>= 7 ngày): cảnh báo nhân sự theo dõi (Admin + KTV phụ trách)
            if (daysWaiting >= StaffEscalationDays)
            {
                var staffRef = $"acceptance-reminder:staff:{sr.Id}:d{StaffEscalationDays}";
                var staffTitle = $"Cảnh báo khách chưa nghiệm thu ({daysWaiting} ngày)";
                var staffMessage = $"Khu vực {zoneName} ({farmName}) đã hoàn tất lắp đặt {daysWaiting} ngày nhưng Chủ trang trại chưa bấm nghiệm thu. Vui lòng liên hệ hỗ trợ khách hàng hoàn tất nghiệm thu.";

                var staffRecipients = new List<(Guid UserId, string TargetUrl)>();
                foreach (var adminId in adminIds)
                    staffRecipients.Add((adminId, "/admin/requests"));
                var techRecipientId = sr.AssignedTechnicianId ?? sr.DeploymentRequest.TechnicianUserId;
                if (techRecipientId is { } techId && !staffRecipients.Any(r => r.UserId == techId))
                    staffRecipients.Add((techId, "/technician/provisioning"));

                foreach (var (staffUserId, targetUrl) in staffRecipients)
                {
                    if (await AlreadySentAsync(db, staffUserId, staffRef, ct)) continue;
                    await notifications.CreateNotificationAsync(new CreateNotificationCommand(
                        staffUserId, null, staffTitle, staffMessage, NotificationType.Contract, AlertSeverity.Critical,
                        TargetUrl: targetUrl, ReferenceId: staffRef, DeduplicateByReference: true), ct);
                    created++;
                }
            }
        }

        return created;
    }

    private static bool IsInstallationCode(string? code) =>
        string.Equals(code, "NEW_INSTALL", StringComparison.OrdinalIgnoreCase)
        || string.Equals(code, "INSTALLATION", StringComparison.OrdinalIgnoreCase)
        || string.Equals(code, "INITIAL_SETUP", StringComparison.OrdinalIgnoreCase);

    private static Task<bool> AlreadySentAsync(SmartFarmDbContext db, Guid userId, string referenceId, CancellationToken ct) =>
        db.Notifications.AsNoTracking().AnyAsync(
            n => n.UserId == userId && n.Type == NotificationType.Contract && n.ReferenceId == referenceId, ct);
}
