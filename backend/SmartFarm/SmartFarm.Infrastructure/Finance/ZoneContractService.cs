using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SmartFarm.Application.Common.Exceptions;
using SmartFarm.Application.Features.Finance;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Inventory;
using SmartFarm.Infrastructure.Persistence;
using SmartFarm.Infrastructure.Platform;

namespace SmartFarm.Infrastructure.Finance;

public sealed class ZoneContractService(SmartFarmDbContext db, TimeProvider clock) : IZoneContractService
{
    private async Task<List<Guid>?> VisibleZoneIdsAsync(Guid userId, CancellationToken ct)
    {
        var user = await db.AppUsers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == userId && x.Status == AccountStatus.Active, ct) ?? throw new AuthorizationException();
        if (user.Role == UserRole.PlatformAdmin) return null;
        if (user.Role == UserRole.FarmOwner) return await db.Zones.Where(x => x.Field.Farm.TenantId == user.TenantId).Select(x => x.Id).ToListAsync(ct);
        if (user.Role == UserRole.PlatformTechnician) return await db.Zones.Where(x => db.ServiceRequests.Any(s => s.ZoneId == x.Id && s.AssignedTechnicianId == userId) || db.DeploymentRequests.Any(d => d.ZoneId == x.Id && d.TechnicianUserId == userId)).Select(x => x.Id).ToListAsync(ct);
        throw new AuthorizationException();
    }

    /// <summary>Kỹ thuật viên chỉ thấy/tạo khấu hao cho Zone của yêu cầu được giao; Owner theo tenant; Admin toàn bộ.</summary>
    private async Task EnsureZoneVisibleAsync(Guid userId, Guid zoneId, CancellationToken ct)
    {
        var visible = await VisibleZoneIdsAsync(userId, ct);
        if (visible != null && !visible.Contains(zoneId))
            throw new UnauthorizedAccessException("Bạn không có quyền truy cập khấu hao của phân khu này.");
    }

    private static bool IsDevelopment() =>
        string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<ZoneContractView>> GetAllContractsAsync(Guid ownerId, Guid? tenantId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var query = db.ZoneContracts
            .Include(c => c.Farm)
            .Include(c => c.Zone)
            .Include(c => c.ParentContract)
            .Include(c => c.Renewals)
            .Include(c => c.ContractPackage)
            .AsNoTracking();

        if (tenantId.HasValue && tenantId.Value != Guid.Empty)
        {
            query = query.Where(c => c.TenantId == tenantId.Value);
        }

        var visible = await VisibleZoneIdsAsync(ownerId, ct);
        if (visible != null) query = query.Where(c => visible.Contains(c.ZoneId));
        var contracts = await query
            .OrderByDescending(c => c.CreatedAtUtc)
            .ToListAsync(ct);

        var pendingIds = await LoadPendingAcceptanceContractIdsAsync(contracts, ct);
        return contracts.Select(c => MapToView(c, today, pendingIds.Contains(c.Id))).ToList();
    }

    public async Task<IReadOnlyList<ZoneContractView>> GetContractsByZoneAsync(Guid ownerId, Guid? tenantId, Guid zoneId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var query = db.ZoneContracts
            .Include(c => c.Farm)
            .Include(c => c.Zone)
            .Include(c => c.ParentContract)
            .Include(c => c.Renewals)
            .Include(c => c.ContractPackage)
            .AsNoTracking()
            .Where(c => c.ZoneId == zoneId);

        if (tenantId.HasValue && tenantId.Value != Guid.Empty)
        {
            query = query.Where(c => c.TenantId == tenantId.Value);
        }

        var visible = await VisibleZoneIdsAsync(ownerId, ct);
        if (visible != null) query = query.Where(c => visible.Contains(c.ZoneId));
        var contracts = await query
            .OrderByDescending(c => c.CreatedAtUtc)
            .ToListAsync(ct);

        var pendingIds = await LoadPendingAcceptanceContractIdsAsync(contracts, ct);
        return contracts.Select(c => MapToView(c, today, pendingIds.Contains(c.Id))).ToList();
    }

    public async Task<IReadOnlyList<ZoneContractView>> GetContractsByFarmAsync(Guid ownerId, Guid? tenantId, Guid farmId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var query = db.ZoneContracts
            .Include(c => c.Farm)
            .Include(c => c.Zone)
            .Include(c => c.ParentContract)
            .Include(c => c.Renewals)
            .Include(c => c.ContractPackage)
            .AsNoTracking()
            .Where(c => c.FarmId == farmId);

        if (tenantId.HasValue && tenantId.Value != Guid.Empty)
        {
            query = query.Where(c => c.TenantId == tenantId.Value);
        }

        var visible = await VisibleZoneIdsAsync(ownerId, ct);
        if (visible != null) query = query.Where(c => visible.Contains(c.ZoneId));
        var contracts = await query
            .OrderByDescending(c => c.CreatedAtUtc)
            .ToListAsync(ct);

        var pendingIds = await LoadPendingAcceptanceContractIdsAsync(contracts, ct);
        return contracts.Select(c => MapToView(c, today, pendingIds.Contains(c.Id))).ToList();
    }

    public async Task<ZoneContractView> GetContractByIdAsync(Guid ownerId, Guid? tenantId, Guid contractId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var query = db.ZoneContracts
            .Include(c => c.Farm)
            .Include(c => c.Zone)
            .Include(c => c.ParentContract)
            .Include(c => c.Renewals)
            .Include(c => c.ContractPackage)
            .AsNoTracking();

        if (tenantId.HasValue && tenantId.Value != Guid.Empty)
        {
            query = query.Where(c => c.TenantId == tenantId.Value);
        }

        var visible = await VisibleZoneIdsAsync(ownerId, ct);
        if (visible != null) query = query.Where(c => visible.Contains(c.ZoneId));
        var contract = await query.FirstOrDefaultAsync(c => c.Id == contractId, ct)
            ?? throw new KeyNotFoundException($"Không tìm thấy hợp đồng #{contractId}");

        var pendingIds = await LoadPendingAcceptanceContractIdsAsync([contract], ct);
        return MapToView(contract, today, pendingIds.Contains(contract.Id));
    }

    public async Task<ZoneContractView> CreateContractAsync(Guid ownerId, Guid? tenantId, Guid zoneId, CreateZoneContractCommand command, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(command.LesseeName))
            throw new RequestValidationException("lesseeName", "Tên bên thuê là bắt buộc.");

        ContractPackage? package = null;
        if (command.CustomPackage != null)
        {
            var custom = command.CustomPackage;
            if (string.IsNullOrWhiteSpace(custom.PackageName))
                throw new RequestValidationException("customPackage.packageName", "Tên gói riêng là bắt buộc.");
            if (custom.DurationMonths <= 0)
                throw new RequestValidationException("customPackage.durationMonths", "Thời hạn gói riêng phải lớn hơn 0 tháng.");
            if (custom.Price < 0)
                throw new RequestValidationException("customPackage.price", "Giá gói riêng không được âm.");

            package = new ContractPackage
            {
                Id = Guid.NewGuid(),
                PackageName = custom.PackageName.Trim(),
                Description = string.IsNullOrWhiteSpace(custom.Description)
                    ? $"Gói dịch vụ tùy chỉnh riêng cho khách hàng {command.LesseeName.Trim()}"
                    : custom.Description.Trim(),
                DurationMonths = custom.DurationMonths,
                MaxZones = custom.MaxZones > 0 ? custom.MaxZones : 1,
                Price = custom.Price,
                Currency = string.IsNullOrWhiteSpace(custom.Currency) ? "VND" : custom.Currency.Trim(),
                Status = PackageStatus.Active,
                IsCustom = true,
                CustomerName = command.LesseeName.Trim(),
                CreatedByUserId = ownerId,
                CreatedAtUtc = DateTime.UtcNow
            };
            db.ContractPackages.Add(package);
        }
        else if (command.ContractPackageId.HasValue && command.ContractPackageId.Value != Guid.Empty)
        {
            package = await db.ContractPackages.FirstOrDefaultAsync(p => p.Id == command.ContractPackageId.Value, ct)
                ?? throw new RequestValidationException("contractPackageId", "Gói hợp đồng không tồn tại.");
            if (package.Status != PackageStatus.Active)
            {
                throw new RequestValidationException("contractPackageId", "Gói hợp đồng đã chọn hiện đang bị vô hiệu hóa.");
            }
        }

        var startDate = command.StartDate != default ? command.StartDate : DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var endDate = command.EndDate;
        if (endDate <= startDate)
        {
            if (package != null && package.DurationMonths > 0)
            {
                endDate = startDate.AddMonths(package.DurationMonths);
            }
            else
            {
                throw new RequestValidationException("endDate", "Ngày kết thúc phải sau ngày bắt đầu.");
            }
        }

        if (command.MonthlyRentVnd < 0 || command.DepositVnd < 0 || command.TotalContractValueVnd < 0)
            throw new RequestValidationException("amount", "Giá trị tiền không được âm.");
        if (command.DiscountPercent is < 0 or > 50)
            throw new RequestValidationException("discountPercent", "Chiết khấu phải từ 0 đến 50%.");

        var zone = await db.Zones.Include(z => z.Field).ThenInclude(f => f.Farm).FirstOrDefaultAsync(z => z.Id == zoneId, ct)
            ?? throw new KeyNotFoundException($"Không tìm thấy Zone #{zoneId}");

        if (tenantId.HasValue && tenantId.Value != Guid.Empty && zone.Field.Farm.TenantId != tenantId.Value)
        {
            throw new UnauthorizedAccessException("Khu vực canh tác này không thuộc về Trang trại của Tenant bạn.");
        }

        var effectiveTenantId = (tenantId.HasValue && tenantId.Value != Guid.Empty)
            ? tenantId.Value
            : zone.Field.Farm.TenantId;
        var farmId = command.FarmId != Guid.Empty ? command.FarmId : zone.Field.FarmId;

        if (package != null && package.IsCustom && package.TenantId == null)
        {
            package.TenantId = effectiveTenantId;
        }

        // Auto-generate Contract Number if not provided, ensuring no collision
        var contractNumber = !string.IsNullOrWhiteSpace(command.ContractNumber)
            ? command.ContractNumber.Trim()
            : $"HD-ZN-{DateTime.UtcNow:yyyyMM}-{Random.Shared.Next(100, 999)}";

        while (await db.ZoneContracts.AnyAsync(c => c.TenantId == effectiveTenantId && c.ContractNumber == contractNumber, ct))
        {
            contractNumber = $"HD-ZN-{DateTime.UtcNow:yyyyMM}-{Random.Shared.Next(100, 999)}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
        }

        // Auto calculate financials
        var totalMonths = Math.Max(1, ((endDate.Year - startDate.Year) * 12) + endDate.Month - startDate.Month);
        var rawTotal = command.TotalContractValueVnd > 0
            ? command.TotalContractValueVnd
            : ((command.MonthlyRentVnd * totalMonths) + (package != null ? package.Price : 0m));

        // Check if the same lessee is purchasing for the 2nd time within 2 months (60 days) in the same tenant
        var twoMonthsAgo = DateTime.UtcNow.AddDays(-60);
        var trimmedLessee = command.LesseeName.Trim();
        var previousRecentContract = await db.ZoneContracts
            .Where(c => c.TenantId == effectiveTenantId
                     && c.LesseeName == trimmedLessee
                     && (c.CreatedAtUtc >= twoMonthsAgo || (c.SignedAtUtc.HasValue && c.SignedAtUtc.Value >= twoMonthsAgo)))
            .OrderByDescending(c => c.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);

        var isRepeatPurchaseInTwoMonths = previousRecentContract != null;
        var repeatDiscountPercent = await PlatformSettingsStore.GetDecimalAsync(db, PlatformSettingKeys.RepeatPurchaseDiscountPercent, ct);
        var renewalDiscountPercent = await PlatformSettingsStore.GetDecimalAsync(db, PlatformSettingKeys.RenewalDiscountPercent, ct);
        var discountPercent = command.DiscountPercent ?? (isRepeatPurchaseInTwoMonths ? repeatDiscountPercent : (command.ParentContractId.HasValue ? renewalDiscountPercent : 0m));

        var discount = command.DiscountAmount ?? (discountPercent > 0 ? rawTotal * (discountPercent / 100m) : 0m);
        var finalTotal = Math.Max(0, rawTotal - discount);
        var depositPercent = await PlatformSettingsStore.GetDecimalAsync(db, PlatformSettingKeys.DepositPercent, ct);
        var deposit = command.DepositVnd > 0 ? command.DepositVnd : Math.Round(finalTotal * depositPercent / 100m);

        var notes = command.Notes;
        if (isRepeatPurchaseInTwoMonths && (notes == null || !notes.Contains("lần 2 trong 2 tháng")))
        {
            var notePrefix = $"[Ưu đãi Tri ân: Giảm {discountPercent}% cho khách hàng {trimmedLessee} mua/ký hợp đồng lần thứ 2 trong vòng 2 tháng (HĐ trước: #{previousRecentContract!.ContractNumber})]. ";
            notes = notePrefix + (notes ?? string.Empty);
        }

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var status = endDate < today
            ? ZoneContractStatus.Expired
            : (endDate.DayNumber - today.DayNumber <= 30 ? ZoneContractStatus.ExpiringSoon : ZoneContractStatus.Active);

        var contract = new ZoneContract
        {
            TenantId = effectiveTenantId,
            FarmId = farmId,
            ZoneId = zoneId,
            CreatedByOwnerId = ownerId,
            ParentContractId = command.ParentContractId,
            ContractNumber = contractNumber,
            CropType = command.CropType ?? zone.Notes ?? "Rau màu VietGAP",
            MonthlyRentVnd = command.MonthlyRentVnd,
            DepositVnd = deposit,
            TotalContractValueVnd = finalTotal,
            DiscountPercent = discountPercent,
            DiscountVnd = discount,
            StartDate = startDate,
            EndDate = endDate,
            Status = status,
            LesseeName = command.LesseeName,
            LesseePhone = command.LesseePhone,
            LesseeIdentityNumber = command.LesseeIdentityNumber,
            LesseeAddress = command.LesseeAddress,
            SpecialTerms = command.SpecialTerms,
            Notes = notes,
            SignedAtUtc = DateTime.UtcNow,
            ContractPackageId = package?.Id
        };

        // If this replaces an existing contract, update parent contract status to Renewed
        if (command.ParentContractId.HasValue)
        {
            var parent = await db.ZoneContracts.FirstOrDefaultAsync(c => c.Id == command.ParentContractId.Value && c.TenantId == effectiveTenantId, ct);
            if (parent != null && parent.Status != ZoneContractStatus.Renewed)
            {
                parent.Status = ZoneContractStatus.Renewed;
                parent.UpdatedAtUtc = DateTime.UtcNow;
            }
        }

        if (package != null && package.IsCustom)
        {
            package.ContractId = contract.Id;
        }

        db.ZoneContracts.Add(contract);
        await db.SaveChangesAsync(ct);

        return await GetContractByIdAsync(ownerId, tenantId, contract.Id, ct);
    }

    public async Task<ZoneContractView> RenewContractAsync(Guid ownerId, Guid? tenantId, Guid contractId, RenewZoneContractCommand command, CancellationToken ct)
    {
        var query = db.ZoneContracts.Include(c => c.Renewals).AsQueryable();
        if (tenantId.HasValue && tenantId.Value != Guid.Empty)
        {
            query = query.Where(c => c.TenantId == tenantId.Value);
        }

        var visible = await VisibleZoneIdsAsync(ownerId, ct);
        if (visible != null) query = query.Where(c => visible.Contains(c.ZoneId));
        var contract = await query.FirstOrDefaultAsync(c => c.Id == contractId, ct)
            ?? throw new KeyNotFoundException($"Không tìm thấy hợp đồng #{contractId} hoặc bạn không có quyền thao tác.");

        var isAdminActor = await db.AppUsers.AsNoTracking()
            .AnyAsync(u => u.Id == ownerId && u.Role == UserRole.PlatformAdmin, ct);
        if (!isAdminActor && (await LoadPendingAcceptanceContractIdsAsync([contract], ct)).Contains(contract.Id))
            throw new ResourceConflictException("Hợp đồng đang chờ nghiệm thu bàn giao, chưa thể gia hạn.");

        var baseEndDate = contract.EndDate;
        ContractPackage? renewalPackage = null;
        if (command.ContractPackageId.HasValue && command.ContractPackageId.Value != Guid.Empty)
        {
            renewalPackage = await db.ContractPackages.FirstOrDefaultAsync(p => p.Id == command.ContractPackageId.Value, ct)
                ?? throw new ResourceNotFoundException($"Không tìm thấy gói dịch vụ #{command.ContractPackageId.Value}.");
        }

        DateOnly newEndDate = renewalPackage != null
            ? baseEndDate.AddMonths(Math.Max(1, renewalPackage.DurationMonths))
            : command.DurationPreset switch
            {
                "6_MONTHS" => baseEndDate.AddMonths(6),
                "1_YEAR" => baseEndDate.AddYears(1),
                "3_YEARS" => baseEndDate.AddYears(3),
                "CUSTOM" => command.CustomEndDate ?? baseEndDate.AddMonths(6),
                _ => command.CustomEndDate ?? baseEndDate.AddYears(1)
            };

        // Check if renewing / purchasing for 2nd time within 2 months (60 days)
        var twoMonthsAgo = DateTime.UtcNow.AddDays(-60);
        var isRepeatWithinTwoMonths = contract.CreatedAtUtc >= twoMonthsAgo ||
            (contract.SignedAtUtc.HasValue && contract.SignedAtUtc.Value >= twoMonthsAgo) ||
            (contract.Renewals != null && contract.Renewals.Any(r => r.CreatedAtUtc >= twoMonthsAgo));

        var repeatDiscountPercent = await PlatformSettingsStore.GetDecimalAsync(db, PlatformSettingKeys.RepeatPurchaseDiscountPercent, ct);
        var renewalDiscountPercent = await PlatformSettingsStore.GetDecimalAsync(db, PlatformSettingKeys.RenewalDiscountPercent, ct);
        var discountPercent = command.DiscountPercent ?? (isRepeatWithinTwoMonths ? repeatDiscountPercent : renewalDiscountPercent);
        var monthsAdded = Math.Max(1, ((newEndDate.Year - baseEndDate.Year) * 12) + newEndDate.Month - baseEndDate.Month);
        var rentPerMonth = command.NewMonthlyRentVnd ?? contract.MonthlyRentVnd;
        decimal rawRenewalValue;
        if (renewalPackage != null)
        {
            rawRenewalValue = renewalPackage.Price;
        }
        else
        {
            // Hợp đồng sinh từ báo giá lắp đặt chưa có phí dịch vụ/tháng (không còn suy từ tổng báo giá): phải nhập phí mới để gia hạn,
            // tránh gia hạn thu lại tiền thiết bị hay gia hạn 0 đồng.
            if (rentPerMonth <= 0)
                throw new RequestValidationException("newMonthlyRentVnd", "Hợp đồng chưa có phí dịch vụ/tháng. Nhập phí dịch vụ/tháng hoặc chọn gói dịch vụ để gia hạn.");
            rawRenewalValue = rentPerMonth * monthsAdded;
        }
        var discount = command.DiscountAmount ?? (discountPercent > 0 ? rawRenewalValue * (discountPercent / 100m) : 0m);
        var finalRenewalValue = Math.Max(0, rawRenewalValue - discount);

        var notes = command.Notes;
        if (isRepeatWithinTwoMonths && (notes == null || !notes.Contains("lần 2 trong 2 tháng")))
        {
            var notePrefix = $"[Ưu đãi Tái ký / Mua lần 2 trong 2 tháng: Chiết khấu {discountPercent}%]. ";
            notes = notePrefix + (notes ?? string.Empty);
        }

        var renewal = new ZoneContractRenewal
        {
            ContractId = contract.Id,
            CreatedByOwnerId = ownerId,
            NewEndDate = newEndDate,
            NewMonthlyRentVnd = command.NewMonthlyRentVnd,
            RenewalValueVnd = finalRenewalValue,
            Notes = notes ?? (renewalPackage != null
                ? $"Gia hạn gói dịch vụ \"{renewalPackage.PackageName}\" (+{monthsAdded} tháng, đến {newEndDate:dd/MM/yyyy}). Chiết khấu: {discount:N0} VNĐ."
                : $"Gia hạn thêm {monthsAdded} tháng (đến {newEndDate:dd/MM/yyyy}). Chiết khấu: {discount:N0} VNĐ.")
        };

        db.ZoneContractRenewals.Add(renewal);

        // Update contract end date, package and active status
        contract.EndDate = newEndDate;
        if (renewalPackage != null)
        {
            contract.ContractPackageId = renewalPackage.Id;
        }
        if (command.NewMonthlyRentVnd.HasValue && command.NewMonthlyRentVnd.Value > 0)
        {
            contract.MonthlyRentVnd = command.NewMonthlyRentVnd.Value;
        }
        contract.TotalContractValueVnd += finalRenewalValue;

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        contract.Status = newEndDate < today
            ? ZoneContractStatus.Expired
            : (newEndDate.DayNumber - today.DayNumber <= 30 ? ZoneContractStatus.ExpiringSoon : ZoneContractStatus.Active);
        contract.UpdatedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);

        return await GetContractByIdAsync(ownerId, tenantId, contract.Id, ct);
    }

    public async Task<RenewPackageBillResult> RequestPackageRenewalAsync(Guid userId, Guid? tenantId, Guid contractId, RenewPackageRequestCommand command, CancellationToken ct)
    {
        var query = db.ZoneContracts.Include(c => c.Renewals).AsQueryable();
        if (tenantId.HasValue && tenantId.Value != Guid.Empty)
        {
            query = query.Where(c => c.TenantId == tenantId.Value);
        }

        var visible = await VisibleZoneIdsAsync(userId, ct);
        if (visible != null) query = query.Where(c => visible.Contains(c.ZoneId));
        var contract = await query.FirstOrDefaultAsync(c => c.Id == contractId, ct)
            ?? throw new KeyNotFoundException($"Không tìm thấy hợp đồng #{contractId} hoặc bạn không có quyền thao tác.");

        if ((await LoadPendingAcceptanceContractIdsAsync([contract], ct)).Contains(contract.Id))
            throw new ResourceConflictException("Hợp đồng đang chờ nghiệm thu bàn giao, chưa thể gia hạn.");

        var package = await db.ContractPackages.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == command.ContractPackageId && p.Status == PackageStatus.Active, ct)
            ?? throw new ResourceNotFoundException($"Không tìm thấy gói dịch vụ #{command.ContractPackageId} đang hoạt động.");

        var monthsAdded = Math.Max(1, package.DurationMonths);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var effectiveBaseDate = contract.EndDate >= today ? contract.EndDate : today;
        var proposedEndDate = effectiveBaseDate.AddMonths(monthsAdded);

        var twoMonthsAgo = DateTime.UtcNow.AddDays(-60);
        var isRepeatWithinTwoMonths = contract.CreatedAtUtc >= twoMonthsAgo ||
            (contract.SignedAtUtc.HasValue && contract.SignedAtUtc.Value >= twoMonthsAgo) ||
            (contract.Renewals != null && contract.Renewals.Any(r => r.CreatedAtUtc >= twoMonthsAgo));

        var isPlatformAdmin = await db.AppUsers.AsNoTracking()
            .AnyAsync(u => u.Id == userId && u.Role == UserRole.PlatformAdmin, ct);

        var repeatDiscountPercent = await PlatformSettingsStore.GetDecimalAsync(db, PlatformSettingKeys.RepeatPurchaseDiscountPercent, ct);
        var renewalDiscountPercent = await PlatformSettingsStore.GetDecimalAsync(db, PlatformSettingKeys.RenewalDiscountPercent, ct);
        var defaultDiscountPercent = isRepeatWithinTwoMonths ? repeatDiscountPercent : renewalDiscountPercent;

        decimal discountPercent;
        if (isPlatformAdmin && command.DiscountPercent.HasValue)
        {
            if (command.DiscountPercent.Value < 0m || command.DiscountPercent.Value > 100m)
                throw new RequestValidationException(nameof(command.DiscountPercent), "Phần trăm giảm giá phải nằm trong khoảng 0 đến 100.");
            discountPercent = command.DiscountPercent.Value;
        }
        else
        {
            discountPercent = defaultDiscountPercent;
        }

        var rawAmount = package.Price;
        decimal discount;
        if (isPlatformAdmin && command.DiscountAmount.HasValue)
        {
            if (command.DiscountAmount.Value < 0m || command.DiscountAmount.Value > rawAmount)
                throw new RequestValidationException(nameof(command.DiscountAmount), "Số tiền giảm giá không hợp lệ.");
            discount = command.DiscountAmount.Value;
        }
        else
        {
            discount = discountPercent > 0 ? Math.Round(rawAmount * (discountPercent / 100m)) : 0m;
        }
        var finalAmount = Math.Max(0m, rawAmount - discount);

        var now = clock.GetUtcNow().UtcDateTime;
        var prefix = $"BILL-{now:yyyyMM}";
        var billCode = $"{prefix}-{Random.Shared.Next(100, 999)}";
        while (await db.Bills.AnyAsync(b => b.TenantId == contract.TenantId && b.BillCode == billCode, ct))
        {
            billCode = $"{prefix}-{Random.Shared.Next(100, 999)}-{Guid.NewGuid().ToString("N")[..3].ToUpperInvariant()}";
        }

        var metaPayload = JsonSerializer.Serialize(new PackageRenewalBillMeta(
            package.Id,
            package.PackageName,
            monthsAdded,
            proposedEndDate.ToString("yyyy-MM-dd"),
            discount,
            command.Notes?.Trim()));

        var readableNote = $"Gia hạn gói dịch vụ \"{package.PackageName}\" (+{monthsAdded} tháng, đến {proposedEndDate:dd/MM/yyyy}) cho HĐ #{contract.ContractNumber}.";
        if (!string.IsNullOrWhiteSpace(command.Notes))
            readableNote += $" {command.Notes.Trim()}";

        var bill = new Bill
        {
            TenantId = contract.TenantId,
            BillCode = billCode,
            ContractId = contract.Id,
            CustomerTenantId = contract.TenantId,
            LesseeName = contract.LesseeName,
            Amount = finalAmount,
            PaidAmount = finalAmount == 0m ? 0m : 0m,
            RemainingAmount = finalAmount,
            Status = finalAmount == 0m ? BillStatus.Paid : BillStatus.Issued,
            IssueDate = today,
            DueDate = today.AddDays(7),
            PaidDate = finalAmount == 0m ? now : null,
            PaymentMethod = string.IsNullOrWhiteSpace(command.PaymentMethod) ? "PayOS (VietQR)" : command.PaymentMethod.Trim(),
            Notes = $"{readableNote} [RENEW_PACKAGE:{metaPayload}]",
            CreatedByUserId = userId
        };

        db.Bills.Add(bill);
        if (bill.Status == BillStatus.Paid)
        {
            await ApplyPackageRenewalIfApplicableAsync(db, bill, userId, now, ct);
        }
        await db.SaveChangesAsync(ct);

        var createdBill = await db.Bills.Include(b => b.Contract).Include(b => b.CreatedByUser).AsNoTracking()
            .FirstAsync(b => b.Id == bill.Id, ct);
        var billView = new BillView(
            createdBill.Id,
            createdBill.TenantId,
            createdBill.BillCode,
            createdBill.ContractId,
            createdBill.Contract?.ContractNumber ?? contract.ContractNumber,
            createdBill.CustomerTenantId,
            createdBill.LesseeName,
            createdBill.Amount,
            createdBill.PaidAmount,
            createdBill.RemainingAmount,
            createdBill.Status,
            createdBill.Status == BillStatus.Paid ? "Đã thanh toán đủ" : "Đã phát hành / Chờ thanh toán",
            createdBill.IssueDate,
            createdBill.DueDate,
            createdBill.PaidDate,
            createdBill.PaymentMethod,
            createdBill.Notes,
            createdBill.CreatedByUserId,
            createdBill.CreatedByUser?.FullName ?? "Hệ thống",
            createdBill.CreatedAtUtc,
            createdBill.UpdatedAtUtc);

        var contractView = await GetContractByIdAsync(userId, tenantId, contract.Id, ct);
        return new RenewPackageBillResult(contractView, billView, package.PackageName, monthsAdded, proposedEndDate, finalAmount);
    }

    public static async Task ApplyPackageRenewalIfApplicableAsync(SmartFarmDbContext db, Bill bill, Guid actorUserId, DateTime now, CancellationToken ct)
    {
        if (bill.Status != BillStatus.Paid || string.IsNullOrWhiteSpace(bill.Notes)) return;
        const string marker = "[RENEW_PACKAGE:";
        if (bill.Notes.Contains("[RENEWED_APPLIED]", StringComparison.Ordinal)) return;

        var startIdx = bill.Notes.IndexOf(marker, StringComparison.Ordinal);
        if (startIdx < 0) return;
        var jsonStart = startIdx + marker.Length;
        var endIdx = bill.Notes.IndexOf(']', jsonStart);
        if (endIdx < 0) return;

        var json = bill.Notes[jsonStart..endIdx];
        PackageRenewalBillMeta? meta;
        try { meta = JsonSerializer.Deserialize<PackageRenewalBillMeta>(json); }
        catch { return; }
        if (meta is null || !DateOnly.TryParse(meta.NewEndDate, out var newEndDate)) return;

        var contract = await db.ZoneContracts.FirstOrDefaultAsync(c => c.Id == bill.ContractId, ct);
        if (contract is null) return;

        var renewalNote = $"Thanh toán thành công HĐ #{bill.BillCode}: Gia hạn gói dịch vụ \"{meta.PackageName}\" (+{meta.DurationMonths} tháng, đến {newEndDate:dd/MM/yyyy}). Chiết khấu: {meta.DiscountAmount:N0} VNĐ.";
        if (!string.IsNullOrWhiteSpace(meta.UserNotes)) renewalNote += $" {meta.UserNotes}";

        db.ZoneContractRenewals.Add(new ZoneContractRenewal
        {
            ContractId = contract.Id,
            CreatedByOwnerId = actorUserId == Guid.Empty ? contract.CreatedByOwnerId : actorUserId,
            NewEndDate = newEndDate,
            NewMonthlyRentVnd = null,
            RenewalValueVnd = bill.Amount,
            Notes = renewalNote
        });

        contract.ContractPackageId = meta.PackageId;
        contract.EndDate = newEndDate;
        contract.TotalContractValueVnd += bill.Amount;
        var today = DateOnly.FromDateTime(now);
        contract.Status = newEndDate < today
            ? ZoneContractStatus.Expired
            : (newEndDate.DayNumber - today.DayNumber <= 30 ? ZoneContractStatus.ExpiringSoon : ZoneContractStatus.Active);
        contract.UpdatedAtUtc = now;

        bill.Notes += " [RENEWED_APPLIED]";
    }

    private sealed record PackageRenewalBillMeta(
        Guid PackageId,
        string PackageName,
        int DurationMonths,
        string NewEndDate,
        decimal DiscountAmount,
        string? UserNotes);

    public async Task<IReadOnlyList<ExpiringContractAlertView>> GetExpiringContractsAsync(Guid ownerId, Guid? tenantId, Guid? farmId, int daysThreshold, CancellationToken ct, Guid? zoneId = null)
    {
        var effectiveDays = daysThreshold > 0
            ? daysThreshold
            : (int)Math.Round(await Platform.PlatformSettingsStore.GetDecimalAsync(db, Platform.PlatformSettingKeys.ContractExpiryWarningDays, ct), MidpointRounding.AwayFromZero);
        effectiveDays = Math.Clamp(effectiveDays, 1, 365);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var thresholdDate = today.AddDays(effectiveDays);

        var query = db.ZoneContracts
            .Include(c => c.Farm)
            .Include(c => c.Zone)
            .AsNoTracking()
            .Where(c => c.Status != ZoneContractStatus.Terminated 
                     && c.Status != ZoneContractStatus.Renewed 
                     && c.Status != ZoneContractStatus.Expired)
            .Where(c => c.EndDate >= today && c.EndDate <= thresholdDate);

        if (tenantId.HasValue && tenantId.Value != Guid.Empty)
        {
            query = query.Where(c => c.TenantId == tenantId.Value);
        }

        if (farmId.HasValue && farmId.Value != Guid.Empty)
        {
            query = query.Where(c => c.FarmId == farmId.Value);
        }

        // Lọc theo Zone (màn hợp đồng mở từ Zone Detail): chỉ cảnh báo của đúng Zone, vẫn trong phạm vi Tenant ở trên.
        if (zoneId.HasValue && zoneId.Value != Guid.Empty)
        {
            query = query.Where(c => c.ZoneId == zoneId.Value);
        }

        var list = await query.OrderBy(c => c.EndDate).ToListAsync(ct);

        // Hợp đồng lắp đặt chưa nghiệm thu (IsAcceptanceSigned == false) chưa bắt đầu mốc thời hạn chính thức → bỏ khỏi cảnh báo sắp hết hạn.
        if (list.Count > 0)
        {
            var zoneIds = list.Select(c => c.ZoneId).Distinct().ToList();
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
                list = list
                    .Where(c => !pendingAcceptanceSrTags.Any(p =>
                        p.ZoneId == c.ZoneId
                        && c.Notes != null
                        && c.Notes.Contains(p.Tag, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }
        }

        return list.Select(c => new ExpiringContractAlertView(
            c.Id,
            c.ContractNumber,
            c.FarmId,
            c.Farm?.Name ?? "Trang trại",
            c.ZoneId,
            c.Zone?.Name ?? "Zone",
            c.CropType,
            c.EndDate,
            c.EndDate.DayNumber - today.DayNumber,
            c.EndDate < today ? ZoneContractStatus.Expired : ZoneContractStatus.ExpiringSoon,
            c.TotalContractValueVnd
        )).ToList();
    }

    public async Task<IReadOnlyList<DeviceDepreciationView>> GetDepreciationsByZoneAsync(Guid ownerId, Guid? tenantId, Guid zoneId, CancellationToken ct)
    {
        var zone = await db.Zones.Include(z => z.Field).ThenInclude(f => f.Farm).FirstOrDefaultAsync(z => z.Id == zoneId, ct)
            ?? throw new KeyNotFoundException($"Không tìm thấy phân khu #{zoneId}");

        if (tenantId.HasValue && tenantId.Value != Guid.Empty && zone.Field.Farm.TenantId != tenantId.Value)
        {
            throw new UnauthorizedAccessException("Bạn không có quyền truy cập dữ liệu phân khu này.");
        }

        await EnsureZoneVisibleAsync(ownerId, zoneId, ct);

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var activeContract = await db.ZoneContracts
            .Where(c => c.ZoneId == zoneId && (c.Status == ZoneContractStatus.Active || c.Status == ZoneContractStatus.ExpiringSoon))
            .OrderBy(c => c.EndDate)
            .FirstOrDefaultAsync(ct);

        var isNearContractRenewal = activeContract != null && (activeContract.EndDate.DayNumber - today.DayNumber <= 45);

        // Chỉ trả hồ sơ khấu hao ĐÃ LẬP (thủ công hoặc theo hợp đồng). Không tự sinh hồ sơ cho thiết bị chưa có: trước đây giá gốc
        // cố định (3,5/4,8 triệu), số tháng khấu hao và NGÀY BẮT ĐẦU ngẫu nhiên (suy từ mã thiết bị) được lưu như dữ liệu thật.

        var query = db.DeviceDepreciations
            .Include(d => d.Zone)
            .Include(d => d.Device)
            .Where(d => d.ZoneId == zoneId);

        if (tenantId.HasValue && tenantId.Value != Guid.Empty)
        {
            query = query.Where(d => d.TenantId == tenantId.Value);
        }

        var list = await query.OrderBy(d => d.StartDate).ToListAsync(ct);

        return list.Select(d => MapToDepreciationView(d, today, isNearContractRenewal)).ToList();
    }

    public async Task<IReadOnlyList<DeviceDepreciationView>> GetDepreciationsByFarmAsync(Guid ownerId, Guid? tenantId, Guid farmId, CancellationToken ct)
    {
        var farm = await db.Farms.FirstOrDefaultAsync(f => f.Id == farmId, ct)
            ?? throw new KeyNotFoundException($"Không tìm thấy trang trại #{farmId}");

        if (tenantId.HasValue && tenantId.Value != Guid.Empty && farm.TenantId != tenantId.Value)
        {
            throw new UnauthorizedAccessException("Bạn không có quyền truy cập dữ liệu trang trại này.");
        }

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var visibleZones = await VisibleZoneIdsAsync(ownerId, ct);
        var zonesInFarm = await db.Zones
            .Where(z => z.Field.FarmId == farmId && (visibleZones == null || visibleZones.Contains(z.Id)))
            .Select(z => z.Id).ToListAsync(ct);

        var query = db.DeviceDepreciations
            .Include(d => d.Zone)
            .Include(d => d.Device)
            .Where(d => zonesInFarm.Contains(d.ZoneId));

        if (tenantId.HasValue && tenantId.Value != Guid.Empty)
        {
            query = query.Where(d => d.TenantId == tenantId.Value);
        }

        var list = await query.OrderBy(d => d.StartDate).ToListAsync(ct);

        return list.Select(d => MapToDepreciationView(d, today, false)).ToList();
    }

    public async Task<DeviceDepreciationView> CreateDepreciationAsync(Guid ownerId, Guid? tenantId, Guid zoneId, CreateDeviceDepreciationCommand command, CancellationToken ct)
    {
        if (command.OriginalCostVnd <= 0)
            throw new RequestValidationException("originalCostVnd", "Giá trị thiết bị phải lớn hơn 0.");
        if (command.DepreciationLifetimeMonths is < 1 or > 120)
            throw new RequestValidationException("depreciationLifetimeMonths", "Thời gian khấu hao phải từ 1 đến 120 tháng.");
        if (command.StartDate > DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))
            throw new RequestValidationException("startDate", "Ngày bắt đầu khấu hao không được ở tương lai.");

        var zone = await db.Zones.Include(z => z.Field).ThenInclude(f => f.Farm).FirstOrDefaultAsync(z => z.Id == zoneId, ct)
            ?? throw new KeyNotFoundException($"Không tìm thấy phân khu #{zoneId}");

        if (tenantId.HasValue && tenantId.Value != Guid.Empty && zone.Field.Farm.TenantId != tenantId.Value)
        {
            throw new UnauthorizedAccessException("Bạn không có quyền tạo hồ sơ khấu hao cho phân khu thuộc Tenant khác.");
        }
        await EnsureZoneVisibleAsync(ownerId, zoneId, ct);

        var device = await db.Devices.FirstOrDefaultAsync(d =>
                d.Id == command.DeviceId && d.ZoneId == zoneId &&
                d.FarmId == zone.Field.FarmId && d.DecommissionedAtUtc == null, ct)
            ?? throw new ResourceNotFoundException("Thiết bị không tồn tại trong khu vực này.");

        if (await db.DeviceDepreciations.AnyAsync(d => d.DeviceId == device.Id, ct))
            throw new ResourceConflictException("Thiết bị này đã có hồ sơ khấu hao.");

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var lifetime = Math.Max(1, command.DepreciationLifetimeMonths);
        var monthly = Math.Round(command.OriginalCostVnd / lifetime, 0);

        var monthsElapsed = Math.Max(0, ((today.Year - command.StartDate.Year) * 12) + today.Month - command.StartDate.Month);
        var accumulated = Math.Min(command.OriginalCostVnd, monthly * monthsElapsed);
        var bookValue = Math.Max(0, command.OriginalCostVnd - accumulated);

        var effectiveTenantId = tenantId.HasValue && tenantId.Value != Guid.Empty
            ? tenantId.Value
            : zone.Field.Farm.TenantId;

        var dep = new DeviceDepreciation
        {
            TenantId = effectiveTenantId,
            ZoneId = zoneId,
            DeviceId = device.Id,
            CreatedByOwnerId = ownerId,
            OriginalCostVnd = command.OriginalCostVnd,
            MonthlyDepreciationVnd = monthly,
            AccumulatedDepreciationVnd = accumulated,
            CurrentBookValueVnd = bookValue,
            DepreciationLifetimeMonths = lifetime,
            Method = "STRAIGHT_LINE",
            StartDate = command.StartDate,
            Notes = command.Notes
        };

        db.DeviceDepreciations.Add(dep);
        await db.SaveChangesAsync(ct);

        return MapToDepreciationView(dep, today, false);
    }

    private static string? MaskIdentityNumber(string? idNumber)
    {
        if (string.IsNullOrWhiteSpace(idNumber)) return idNumber;
        var trimmed = idNumber.Trim();
        if (trimmed.Length <= 6) return new string('*', trimmed.Length);
        return string.Concat(trimmed.AsSpan(0, 3), new string('*', trimmed.Length - 6), trimmed.AsSpan(trimmed.Length - 3));
    }

    private async Task<HashSet<Guid>> LoadPendingAcceptanceContractIdsAsync(IReadOnlyList<ZoneContract> contracts, CancellationToken ct)
    {
        if (contracts.Count == 0) return [];
        var zoneIds = contracts.Select(c => c.ZoneId).Distinct().ToList();
        var pendingSrs = await db.ServiceRequests.AsNoTracking()
            .Where(sr => zoneIds.Contains(sr.ZoneId)
                         && sr.IsDepositPaid
                         && !sr.IsAcceptanceSigned
                         && sr.Status != ServiceRequestStatus.Closed
                         && sr.Status != ServiceRequestStatus.Resolved
                         && sr.Status != ServiceRequestStatus.Cancelled)
            .Select(sr => new { sr.Id, sr.ZoneId })
            .ToListAsync(ct);
        if (pendingSrs.Count == 0) return [];

        var srTags = pendingSrs.Select(sr => (sr.ZoneId, Tag: $"#{sr.Id.ToString()[..8].ToUpper()}")).ToList();
        var result = new HashSet<Guid>();
        foreach (var c in contracts)
        {
            if (c.Status is ZoneContractStatus.Terminated or ZoneContractStatus.Renewed) continue;
            if (c.Notes != null && srTags.Any(p => p.ZoneId == c.ZoneId && c.Notes.Contains(p.Tag, StringComparison.OrdinalIgnoreCase)))
                result.Add(c.Id);
        }
        return result;
    }

    private static ZoneContractView MapToView(ZoneContract c, DateOnly today, bool isPendingAcceptance = false)
    {
        var daysRemaining = c.EndDate.DayNumber - today.DayNumber;
        var status = c.Status;
        if (!isPendingAcceptance && (status == ZoneContractStatus.Active || status == ZoneContractStatus.ExpiringSoon))
        {
            if (daysRemaining < 0) status = ZoneContractStatus.Expired;
            else if (daysRemaining <= 30) status = ZoneContractStatus.ExpiringSoon;
            else status = ZoneContractStatus.Active;
        }

        var statusText = isPendingAcceptance
            ? "Chờ nghiệm thu (đã cọc)"
            : status switch
            {
                ZoneContractStatus.Active => "Còn hiệu lực",
                ZoneContractStatus.ExpiringSoon => $"Sắp hết hạn (còn {daysRemaining} ngày)",
                ZoneContractStatus.Expired => "Đã hết hạn",
                ZoneContractStatus.Terminated => "Đã thanh lý / Chấm dứt",
                ZoneContractStatus.Renewed => "Đã tái ký gia hạn",
                _ => "Không xác định"
            };

        var warrantyMonths = c.ContractPackage?.DurationMonths is > 0
            ? c.ContractPackage.DurationMonths
            : Math.Max(1, ((c.EndDate.Year - c.StartDate.Year) * 12) + c.EndDate.Month - c.StartDate.Month);
        DateOnly? warrantyStartDate = isPendingAcceptance ? null : c.StartDate;
        DateOnly? warrantyEndDate = isPendingAcceptance ? null : c.EndDate;

        return new ZoneContractView(
            c.Id,
            c.TenantId,
            c.FarmId,
            c.Farm?.Name ?? "Trang trại",
            c.ZoneId,
            c.Zone?.Name ?? "Zone",
            c.CreatedByOwnerId,
            c.ParentContractId,
            c.ParentContract?.ContractNumber,
            c.ContractNumber,
            c.CropType,
            c.MonthlyRentVnd,
            c.DepositVnd,
            c.TotalContractValueVnd,
            c.StartDate,
            c.EndDate,
            status,
            statusText,
            daysRemaining,
            c.LesseeName,
            c.LesseePhone,
            MaskIdentityNumber(c.LesseeIdentityNumber),
            c.LesseeAddress,
            c.SpecialTerms,
            c.Notes,
            c.SignedAtUtc,
            c.Renewals.Select(r => new ZoneContractRenewalView(
                r.Id,
                r.ContractId,
                r.CreatedByOwnerId,
                r.NewEndDate,
                r.NewMonthlyRentVnd,
                r.RenewalValueVnd,
                r.Notes,
                r.CreatedAtUtc
            )).OrderByDescending(r => r.CreatedAtUtc).ToList(),
            c.CreatedAtUtc,
            // Giá gốc = tổng thanh toán - VAT + chiết khấu (tổng đã gồm VAT và đã trừ chiết khấu).
            c.TotalContractValueVnd - c.VatAmountVnd + c.DiscountVnd,
            c.DiscountPercent,
            c.DiscountVnd,
            c.VatPercent,
            c.VatAmountVnd,
            ParseEquipment(c.EquipmentJson),
            c.ContractPackageId,
            c.ContractPackage?.PackageName,
            c.ContractPackage?.IsCustom,
            warrantyMonths,
            warrantyStartDate,
            warrantyEndDate,
            isPendingAcceptance
        );
    }

    private static IReadOnlyList<ZoneContractEquipmentView> ParseEquipment(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<ZoneContractEquipmentView>>(json, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    private static DeviceDepreciationView MapToDepreciationView(DeviceDepreciation d, DateOnly today, bool isNearContractRenewal)
    {
        var monthsElapsed = Math.Max(0, ((today.Year - d.StartDate.Year) * 12) + today.Month - d.StartDate.Month);
        var remainingMonths = Math.Max(0, d.DepreciationLifetimeMonths - monthsElapsed);
        var monthly = d.MonthlyDepreciationVnd > 0 ? d.MonthlyDepreciationVnd : Math.Round(d.OriginalCostVnd / Math.Max(1, d.DepreciationLifetimeMonths), 0);
        var accumulated = Math.Min(d.OriginalCostVnd, monthly * monthsElapsed);
        var bookValue = Math.Max(0, d.OriginalCostVnd - accumulated);

        string depStatus = remainingMonths switch
        {
            <= 0 => "FullyDepreciated",
            <= 3 => "ExpiringSoon",
            _ => "Active"
        };

        var friendlyType = d.Device?.DeviceType switch
        {
            SmartFarm.Domain.Enums.DeviceType.SensorNode => "Cảm biến vi khí hậu",
            SmartFarm.Domain.Enums.DeviceType.ActuatorNode => "Bộ điều khiển tưới / Rơ-le",
            _ => d.Device?.DeviceType.ToString() ?? "Thiết bị IoT"
        };
        var deviceName = d.Device?.HardwareAddress != null
            ? $"{friendlyType} ({d.Device.HardwareAddress})"
            : friendlyType;

        return new DeviceDepreciationView(
            d.Id,
            d.ZoneId,
            d.Zone?.Name ?? "Phân khu",
            d.DeviceId,
            deviceName,
            d.Device?.HardwareAddress ?? "HW-LORA-NODE",
            friendlyType,
            d.OriginalCostVnd,
            monthly,
            accumulated,
            bookValue,
            d.DepreciationLifetimeMonths,
            monthsElapsed,
            remainingMonths,
            d.Method ?? "STRAIGHT_LINE",
            d.StartDate,
            depStatus,
            isNearContractRenewal && (depStatus == "ExpiringSoon" || depStatus == "FullyDepreciated"),
            d.Notes,
            d.CreatedAtUtc
        );
    }

    private static bool _contractsSeedChecked;

    // Nhiều yêu cầu song song cùng thấy bảng rỗng và cùng chèn dữ liệu mẫu (đã sinh hợp đồng trùng): chỉ một yêu cầu được tạo mỗi lần.
    private static readonly SemaphoreSlim SeedLock = new(1, 1);

    private async Task EnsureSeedDataAsync(Guid ownerId, Guid? tenantId, CancellationToken ct)
    {
        if (!IsDevelopment() || _contractsSeedChecked) return;
        await SeedLock.WaitAsync(ct);
        try
        {
            if (_contractsSeedChecked) return;
            await EnsureSeedDataCoreAsync(ownerId, tenantId, ct);
        }
        finally
        {
            SeedLock.Release();
        }
    }

    private async Task EnsureSeedDataCoreAsync(Guid ownerId, Guid? tenantId, CancellationToken ct)
    {
        if (await db.ZoneContracts.AnyAsync(ct))
        {
            _contractsSeedChecked = true;
            return;
        }

        var zonesQuery = db.Zones.Include(z => z.Field).ThenInclude(f => f.Farm).AsQueryable();
        if (tenantId.HasValue && tenantId.Value != Guid.Empty)
        {
            zonesQuery = zonesQuery.Where(z => z.Field.Farm.TenantId == tenantId.Value);
        }

        var zones = await zonesQuery.Take(6).ToListAsync(ct);
        if (zones.Count == 0) return;

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var targetTenantId = (tenantId.HasValue && tenantId.Value != Guid.Empty)
            ? tenantId.Value
            : zones[0].Field.Farm.TenantId;

        // Contract 1: Active
        var z1 = zones[0];
        var c1 = new ZoneContract
        {
            TenantId = targetTenantId,
            FarmId = z1.Field.FarmId,
            ZoneId = z1.Id,
            CreatedByOwnerId = ownerId,
            ContractNumber = "HD-ZN-2026-001",
            CropType = "Cà chua Cherry Đà Lạt (VietGAP)",
            MonthlyRentVnd = 12000000m,
            DepositVnd = 36000000m,
            TotalContractValueVnd = 144000000m,
            StartDate = today.AddMonths(-6),
            EndDate = today.AddMonths(6),
            Status = ZoneContractStatus.Active,
            LesseeName = "Hợp tác xã Nông nghiệp Công nghệ cao LangBiang",
            LesseePhone = "0912345678",
            LesseeIdentityNumber = "049***001234",
            LesseeAddress = "Phường 7, TP. Đà Lạt, Tỉnh Lâm Đồng",
            SpecialTerms = "Cung cấp trọn gói hạ tầng LoRa, cảm biến độ ẩm đất và hệ thống châm phân tự động.",
            Notes = "Hợp đồng triển khai trọn gói 12 tháng, bảo hành thiết bị 2 năm.",
            SignedAtUtc = DateTime.UtcNow.AddMonths(-6)
        };
        db.ZoneContracts.Add(c1);

        // Contract 2: Expiring Soon (ends in 18 days)
        if (zones.Count > 1)
        {
            var z2 = zones[1];
            var c2 = new ZoneContract
            {
                TenantId = targetTenantId,
                FarmId = z2.Field.FarmId,
                ZoneId = z2.Id,
                CreatedByOwnerId = ownerId,
                ContractNumber = "HD-ZN-2026-002",
                CropType = "Dâu tây Hana Nhật Bản (Nhà màng)",
                MonthlyRentVnd = 15000000m,
                DepositVnd = 45000000m,
                TotalContractValueVnd = 90000000m,
                StartDate = today.AddMonths(-5).AddDays(-12),
                EndDate = today.AddDays(18),
                Status = ZoneContractStatus.ExpiringSoon,
                LesseeName = "Công ty TNHH Nông sản Sạch GreenValley",
                LesseePhone = "0987654321",
                LesseeIdentityNumber = "049***005678",
                LesseeAddress = "Xã Lát, Huyện Lạc Dương, Tỉnh Lâm Đồng",
                SpecialTerms = "Giữ nguyên đơn giá trong suốt thời hạn hợp đồng. Đạt chuẩn VietGAP.",
                Notes = "Sắp đến kỳ gia hạn hợp đồng! Khách hàng thân thiết đủ điều kiện nhận chiết khấu 10% khi tái ký.",
                SignedAtUtc = DateTime.UtcNow.AddMonths(-5).AddDays(-12)
            };
            db.ZoneContracts.Add(c2);
        }

        // Contract 3: Historical Expired Contract
        var cOld = new ZoneContract
        {
            TenantId = targetTenantId,
            FarmId = z1.Field.FarmId,
            ZoneId = z1.Id,
            CreatedByOwnerId = ownerId,
            ContractNumber = "HD-ZN-2025-089",
            CropType = "Ớt chuông Sweet Pepper (Hà Lan)",
            MonthlyRentVnd = 10000000m,
            DepositVnd = 30000000m,
            TotalContractValueVnd = 120000000m,
            StartDate = today.AddYears(-2),
            EndDate = today.AddYears(-1),
            Status = ZoneContractStatus.Expired,
            LesseeName = "Trang trại Hữu cơ An Nhiên",
            LesseePhone = "0903112233",
            LesseeIdentityNumber = "049***009876",
            LesseeAddress = "TP. Đà Lạt, Tỉnh Lâm Đồng",
            SpecialTerms = "Thử nghiệm mô hình cảm biến vi khí hậu SHT30.",
            Notes = "Hợp đồng đã kết thúc đúng hạn và bàn giao lại mặt bằng phân khu.",
            SignedAtUtc = DateTime.UtcNow.AddYears(-2)
        };
        db.ZoneContracts.Add(cOld);

        await db.SaveChangesAsync(ct);
    }
}
