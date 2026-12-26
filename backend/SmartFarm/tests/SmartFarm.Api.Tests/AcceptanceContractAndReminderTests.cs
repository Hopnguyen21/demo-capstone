using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartFarm.Api.HostedServices;
using SmartFarm.Application.Common.Interfaces;
using SmartFarm.Application.Features.Finance;
using SmartFarm.Application.Features.Platform;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;
using Xunit;

namespace SmartFarm.Api.Tests;

/// <summary>
/// Kiểm thử:
/// 1) Mốc thời hạn hợp đồng & bảo hành thiết bị chốt lại bắt đầu từ ngày nghiệm thu bàn giao (theo số tháng gói, không fix cứng 12 tháng).
/// 2) AcceptanceReminderWorker nhắc tự động Chủ trang trại sau 3 ngày và cảnh báo Admin + KTV phụ trách sau 7 ngày khi khách quên bấm nghiệm thu.
/// </summary>
public sealed class AcceptanceContractAndReminderTests
{
    private static async Task<(Guid ServiceRequestId, Guid OwnerId, Guid TechId, Guid ContractId, DateTime CompletedAtUtc)> SeedCompletedInstallationWaitingAcceptanceAsync(
        TestApplicationFactory f,
        SeedData seed,
        DateTime completedAtUtc,
        int packageDurationMonths = 24)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var zone = await db.Zones.Include(z => z.Field).ThenInclude(x => x.Farm).SingleAsync(z => z.Id == seed.ZoneAId);
        var owner = await db.AppUsers.SingleAsync(u => u.Email == "owner-a@example.com");
        var tech = await db.AppUsers.FirstAsync(u => u.Role == UserRole.PlatformTechnician);

        var pkg = new ContractPackage
        {
            Id = Guid.NewGuid(),
            PackageName = $"Gói {packageDurationMonths} tháng Test",
            Description = "Gói kiểm thử",
            DurationMonths = packageDurationMonths,
            MaxZones = 1,
            Price = 12_000_000m,
            IsCustom = false
        };
        db.ContractPackages.Add(pkg);

        var dep = new DeploymentRequest
        {
            Id = Guid.NewGuid(),
            TenantId = zone.Field.Farm.TenantId,
            FarmId = zone.Field.FarmId,
            ZoneId = zone.Id,
            OwnerUserId = owner.Id,
            TechnicianUserId = tech.Id,
            Status = DeploymentRequestStatus.Completed,
            CompletedAtUtc = completedAtUtc,
            CreatedAtUtc = completedAtUtc.AddDays(-10),
            UpdatedAtUtc = completedAtUtc
        };
        dep.Decisions.Add(new DeploymentDecisionHistory
        {
            DeploymentRequestId = dep.Id,
            ActorUserId = tech.Id,
            DecisionType = "DeploymentCompleted",
            FromStatus = nameof(DeploymentRequestStatus.Installing),
            ToStatus = nameof(DeploymentRequestStatus.Completed),
            Notes = "Hoàn tất lắp đặt",
            CreatedAtUtc = completedAtUtc
        });
        db.DeploymentRequests.Add(dep);

        var sr = new ServiceRequest
        {
            Id = Guid.NewGuid(),
            TenantId = zone.Field.Farm.TenantId,
            FarmId = zone.Field.FarmId,
            ZoneId = zone.Id,
            DeploymentRequestId = dep.Id,
            Source = "OwnerPortal",
            FailureCode = "NEW_INSTALL",
            Description = "Lắp đặt mới IoT",
            Status = ServiceRequestStatus.InProgress,
            CreatedByOwnerId = owner.Id,
            AssignedTechnicianId = tech.Id,
            IsContractSigned = true,
            IsDepositPaid = true,
            IsAcceptanceSigned = false,
            IsFullyPaid = false
        };
        db.ServiceRequests.Add(sr);

        var quote = new ServiceRequestQuotation
        {
            Id = Guid.NewGuid(),
            ServiceRequestId = sr.Id,
            TechnicianUserId = tech.Id,
            Status = "DepositPaid",
            TotalAmount = 10_000_000m,
            Deposit30Percent = 3_000_000m,
            Remaining70Percent = 7_000_000m,
            Notes = "Báo giá test"
        };
        db.ServiceRequestQuotations.Add(quote);

        var signedDate = DateOnly.FromDateTime(completedAtUtc.AddDays(-20));
        var contract = new ZoneContract
        {
            Id = Guid.NewGuid(),
            TenantId = zone.Field.Farm.TenantId,
            FarmId = zone.Field.FarmId,
            ZoneId = zone.Id,
            CreatedByOwnerId = owner.Id,
            ContractPackageId = pkg.Id,
            ContractNumber = $"HD-ACC-{sr.Id.ToString()[..6].ToUpper()}",
            StartDate = signedDate,
            EndDate = signedDate.AddMonths(packageDurationMonths),
            Status = ZoneContractStatus.Active,
            LesseeName = owner.FullName,
            MonthlyRentVnd = 0m,
            DepositVnd = 3_000_000m,
            TotalContractValueVnd = 10_000_000m,
            SignedAtUtc = completedAtUtc.AddDays(-20),
            Notes = $"[Hợp đồng ký từ Cổng Dịch vụ #{sr.Id.ToString()[..8].ToUpper()}]"
        };
        db.ZoneContracts.Add(contract);
        await db.SaveChangesAsync();

        var persistedCompletedAt = dep.CompletedAtUtc ?? dep.Decisions.First().CreatedAtUtc;
        return (sr.Id, owner.Id, tech.Id, contract.Id, persistedCompletedAt);
    }

    [Fact]
    public async Task SignAcceptanceFinal_shifts_contract_and_warranty_dates_to_acceptance_date_using_package_duration()
    {
        using var f = new TestApplicationFactory();
        var seed = await f.SeedAsync();
        var completedAtUtc = DateTime.UtcNow.AddDays(-5);
        var (srId, ownerId, _, contractId, _) = await SeedCompletedInstallationWaitingAcceptanceAsync(f, seed, completedAtUtc, packageDurationMonths: 24);

        using (var scope = f.Services.CreateScope())
        {
            var contractSvc = scope.ServiceProvider.GetRequiredService<IZoneContractService>();
            var beforeView = await contractSvc.GetContractByIdAsync(ownerId, null, contractId, CancellationToken.None);
            Assert.True(beforeView.IsPendingAcceptance);
            Assert.Equal(24, beforeView.WarrantyMonths);
            Assert.Null(beforeView.WarrantyStartDate);
            Assert.Null(beforeView.WarrantyEndDate);

            // Chưa nghiệm thu thì không cho gia hạn hợp đồng
            await Assert.ThrowsAsync<SmartFarm.Application.Common.Exceptions.ResourceConflictException>(() =>
                contractSvc.RenewContractAsync(ownerId, null, contractId, new RenewZoneContractCommand("1_YEAR"), CancellationToken.None));

            var quotationSvc = scope.ServiceProvider.GetRequiredService<IQuotationService>();
            await quotationSvc.SignAcceptanceFinalAsync(
                ownerId,
                srId,
                new SignAcceptanceFinalCommand("Chủ Trang Trại A", "BankTransfer", "TX-ACC-70-001", "Hệ thống chạy tốt"),
                CancellationToken.None);

            var afterView = await contractSvc.GetContractByIdAsync(ownerId, null, contractId, CancellationToken.None);
            var expectedAfterStart = DateOnly.FromDateTime(DateTime.UtcNow);
            Assert.False(afterView.IsPendingAcceptance);
            Assert.Equal(24, afterView.WarrantyMonths);
            Assert.Equal(expectedAfterStart, afterView.WarrantyStartDate);
            Assert.Equal(expectedAfterStart.AddMonths(24), afterView.WarrantyEndDate);
        }

        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var contract = await db.ZoneContracts.AsNoTracking().SingleAsync(c => c.Id == contractId);
            var expectedStart = DateOnly.FromDateTime(DateTime.UtcNow);
            Assert.Equal(expectedStart, contract.StartDate);
            Assert.Equal(expectedStart.AddMonths(24), contract.EndDate);
            Assert.Equal(ZoneContractStatus.Active, contract.Status);
            Assert.Contains("Nghiệm thu bàn giao ngày", contract.SpecialTerms);
            Assert.Contains("bảo hành thiết bị", contract.SpecialTerms);
        }
    }

    [Fact]
    public async Task AcceptanceReminderWorker_reminds_owner_at_day_3_and_escalates_to_admin_and_technician_at_day_7_without_duplicates()
    {
        using var f = new TestApplicationFactory();
        var seed = await f.SeedAsync();
        var (srId, ownerId, techId, _, completedAt) = await SeedCompletedInstallationWaitingAcceptanceAsync(f, seed, DateTime.UtcNow);

        async Task<int> RunAtAsync(DateTime nowUtc)
        {
            using var scope = f.Services.CreateScope();
            return await AcceptanceReminderWorker.NotifyOnceAsync(
                scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>(),
                scope.ServiceProvider.GetRequiredService<INotificationService>(),
                nowUtc,
                CancellationToken.None);
        }

        async Task<List<Notification>> NotesForUserAsync(Guid userId)
        {
            using var scope = f.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            return await db.Notifications.AsNoTracking()
                .Where(n => n.UserId == userId && n.Type == NotificationType.Contract)
                .OrderBy(n => n.CreatedAtUtc)
                .ToListAsync();
        }

        Guid adminId;
        Guid otherOwnerId;
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            adminId = (await db.AppUsers.SingleAsync(u => u.Email == "admin@example.com")).Id;
            otherOwnerId = (await db.AppUsers.SingleAsync(u => u.Email == "owner-b@example.com")).Id;
        }

        // Ngày 2 (< 3 ngày): chưa nhắc
        Assert.Equal(0, await RunAtAsync(completedAt.AddDays(2)));

        // Ngày 3: nhắc Chủ trang trại (Warning), chưa cảnh báo nhân sự
        Assert.Equal(1, await RunAtAsync(completedAt.AddDays(3)));
        var ownerNotes = await NotesForUserAsync(ownerId);
        Assert.Single(ownerNotes);
        Assert.Equal(AlertSeverity.Warning, ownerNotes[0].Severity);
        Assert.Contains("nghiệm thu", ownerNotes[0].Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await NotesForUserAsync(adminId));
        Assert.Empty(await NotesForUserAsync(techId));
        Assert.Empty(await NotesForUserAsync(otherOwnerId));

        // Ngày 4: không gửi trùng mốc ngày 3
        Assert.Equal(0, await RunAtAsync(completedAt.AddDays(4)));

        // Ngày 7: nhắc khẩn Chủ trang trại + cảnh báo Admin & KTV phụ trách
        Assert.True(await RunAtAsync(completedAt.AddDays(7)) >= 3);
        ownerNotes = await NotesForUserAsync(ownerId);
        Assert.Equal(2, ownerNotes.Count);
        Assert.Equal(AlertSeverity.Critical, ownerNotes[1].Severity);

        var adminNotes = await NotesForUserAsync(adminId);
        Assert.Single(adminNotes);
        Assert.Equal(AlertSeverity.Critical, adminNotes[0].Severity);
        Assert.Contains("chưa nghiệm thu", adminNotes[0].Title, StringComparison.OrdinalIgnoreCase);

        var techNotes = await NotesForUserAsync(techId);
        Assert.Single(techNotes);
        Assert.Equal(AlertSeverity.Critical, techNotes[0].Severity);
        Assert.Empty(await NotesForUserAsync(otherOwnerId));

        // Ngày 8: không gửi trùng mốc ngày 7
        Assert.Equal(0, await RunAtAsync(completedAt.AddDays(8)));

        // Đánh dấu đã nghiệm thu → không còn gửi thông báo nào nữa
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var sr = await db.ServiceRequests.SingleAsync(x => x.Id == srId);
            sr.IsAcceptanceSigned = true;
            await db.SaveChangesAsync();
        }
        Assert.Equal(0, await RunAtAsync(completedAt.AddDays(15)));
    }

    [Fact]
    public async Task ContractExpiryWorker_skips_unaccepted_installation_contract_until_acceptance_signed()
    {
        using var f = new TestApplicationFactory();
        var seed = await f.SeedAsync();
        var completedAtUtc = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        var (_, _, _, contractId, _) = await SeedCompletedInstallationWaitingAcceptanceAsync(f, seed, completedAtUtc, packageDurationMonths: 1);

        DateOnly contractEndDate;
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            contractEndDate = (await db.ZoneContracts.AsNoTracking().SingleAsync(c => c.Id == contractId)).EndDate;
        }

        // Trước khi nghiệm thu (IsAcceptanceSigned = false): dù đã tới gần ngày EndDate tạm tính, không gửi cảnh báo hết hạn sớm.
        using (var scope = f.Services.CreateScope())
        {
            var created = await ContractExpiryWorker.NotifyOnceAsync(
                scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>(),
                scope.ServiceProvider.GetRequiredService<INotificationService>(),
                contractEndDate.AddDays(-5),
                CancellationToken.None);
            Assert.Equal(0, created);

            // API lấy danh sách hợp đồng sắp hết hạn (dùng trên Topbar Web & Mobile) cũng không cảnh báo sớm.
            var contractSvc = scope.ServiceProvider.GetRequiredService<IZoneContractService>();
            var owner = await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>()
                .AppUsers.SingleAsync(u => u.Email == "owner-a@example.com");
            var expiring = await contractSvc.GetExpiringContractsAsync(owner.Id, owner.TenantId, null, 365, CancellationToken.None);
            Assert.DoesNotContain(expiring, x => x.ContractId == contractId);
        }
    }
}
