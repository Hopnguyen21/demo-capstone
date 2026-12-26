using SmartFarm.Domain.Enums;

namespace SmartFarm.Application.Features.Finance;

public sealed record ZoneContractView(
    Guid Id,
    Guid TenantId,
    Guid FarmId,
    string FarmName,
    Guid ZoneId,
    string ZoneName,
    Guid CreatedByOwnerId,
    Guid? ParentContractId,
    string? ParentContractNumber,
    string ContractNumber,
    string? CropType,
    decimal MonthlyRentVnd,
    decimal DepositVnd,
    decimal TotalContractValueVnd,
    DateOnly StartDate,
    DateOnly EndDate,
    ZoneContractStatus Status,
    string StatusText,
    int DaysRemaining,
    string LesseeName,
    string? LesseePhone,
    string? LesseeIdentityNumber,
    string? LesseeAddress,
    string? SpecialTerms,
    string? Notes,
    DateTime? SignedAtUtc,
    IReadOnlyList<ZoneContractRenewalView> Renewals,
    DateTime CreatedAtUtc,
    decimal SubtotalVnd = 0,
    decimal DiscountPercent = 0,
    decimal DiscountVnd = 0,
    decimal VatPercent = 0,
    decimal VatAmountVnd = 0,
    IReadOnlyList<ZoneContractEquipmentView>? Equipment = null,
    Guid? ContractPackageId = null,
    string? ContractPackageName = null,
    bool? IsCustomPackage = null,
    int WarrantyMonths = 12,
    DateOnly? WarrantyStartDate = null,
    DateOnly? WarrantyEndDate = null,
    bool IsPendingAcceptance = false);

/// <summary>Yêu cầu tạo gói hợp đồng tùy chỉnh riêng cho khách hàng.</summary>
public sealed record CustomPackageRequest(
    string PackageName,
    string? Description = null,
    int DurationMonths = 12,
    int MaxZones = 1,
    decimal Price = 0,
    string Currency = "VND");

/// <summary>Một dòng thiết bị trong hợp đồng.</summary>
public sealed record ZoneContractEquipmentView(string Code, string Name, string Category, string Unit, int Quantity, decimal UnitPrice);

public sealed record ZoneContractRenewalView(
    Guid Id,
    Guid ContractId,
    Guid CreatedByOwnerId,
    DateOnly NewEndDate,
    decimal? NewMonthlyRentVnd,
    decimal RenewalValueVnd,
    string? Notes,
    DateTime CreatedAtUtc);

public sealed record CreateZoneContractCommand(
    Guid FarmId = default,
    Guid? ParentContractId = null,
    string? ContractNumber = null,
    string? CropType = null,
    decimal MonthlyRentVnd = 0,
    decimal DepositVnd = 0,
    decimal TotalContractValueVnd = 0,
    decimal? DiscountPercent = null,
    decimal? DiscountAmount = null,
    DateOnly StartDate = default,
    DateOnly EndDate = default,
    string LesseeName = "",
    string? LesseePhone = null,
    string? LesseeIdentityNumber = null,
    string? LesseeAddress = null,
    string? SpecialTerms = null,
    string? Notes = null,
    Guid? ContractPackageId = null,
    CustomPackageRequest? CustomPackage = null);

public sealed record RenewZoneContractCommand(
    string DurationPreset = "1_YEAR", // "6_MONTHS", "1_YEAR", "3_YEARS", "CUSTOM"
    DateOnly? CustomEndDate = null,
    decimal? NewMonthlyRentVnd = null,
    decimal? DiscountPercent = null,
    decimal? DiscountAmount = null,
    string? Notes = null,
    Guid? ContractPackageId = null);

public sealed record RenewPackageRequestCommand(
    Guid ContractPackageId,
    decimal? DiscountPercent = null,
    decimal? DiscountAmount = null,
    string? DiscountCode = null,
    string? PaymentMethod = null,
    string? Notes = null);

public sealed record RenewPackageBillResult(
    ZoneContractView Contract,
    BillView Bill,
    string PackageName,
    int DurationMonths,
    DateOnly ProposedEndDate,
    decimal RenewalAmount);

public sealed record DeviceDepreciationView(
    Guid Id,
    Guid ZoneId,
    string ZoneName,
    Guid DeviceId,
    string DeviceName,
    string HardwareAddress,
    string DeviceType,
    decimal OriginalCostVnd,
    decimal MonthlyDepreciationVnd,
    decimal AccumulatedDepreciationVnd,
    decimal CurrentBookValueVnd,
    int DepreciationLifetimeMonths,
    int MonthsElapsed,
    int RemainingMonths,
    string Method,
    DateOnly StartDate,
    string DepreciationStatus, // "Active", "ExpiringSoon", "FullyDepreciated"
    bool IsNearContractRenewal,
    string? Notes,
    DateTime CreatedAtUtc);

public sealed record CreateDeviceDepreciationCommand(
    Guid DeviceId,
    decimal OriginalCostVnd,
    int DepreciationLifetimeMonths,
    DateOnly StartDate,
    string? Notes);

public sealed record ExpiringContractAlertView(
    Guid ContractId,
    string ContractNumber,
    Guid FarmId,
    string FarmName,
    Guid ZoneId,
    string ZoneName,
    string? CropType,
    DateOnly EndDate,
    int DaysRemaining,
    ZoneContractStatus Status,
    decimal TotalContractValueVnd);

public interface IZoneContractService
{
    Task<IReadOnlyList<ZoneContractView>> GetAllContractsAsync(Guid ownerId, Guid? tenantId, CancellationToken ct);
    Task<IReadOnlyList<ZoneContractView>> GetContractsByZoneAsync(Guid ownerId, Guid? tenantId, Guid zoneId, CancellationToken ct);
    Task<IReadOnlyList<ZoneContractView>> GetContractsByFarmAsync(Guid ownerId, Guid? tenantId, Guid farmId, CancellationToken ct);
    Task<ZoneContractView> GetContractByIdAsync(Guid ownerId, Guid? tenantId, Guid contractId, CancellationToken ct);
    Task<ZoneContractView> CreateContractAsync(Guid ownerId, Guid? tenantId, Guid zoneId, CreateZoneContractCommand command, CancellationToken ct);
    Task<ZoneContractView> RenewContractAsync(Guid ownerId, Guid? tenantId, Guid contractId, RenewZoneContractCommand command, CancellationToken ct);
    Task<RenewPackageBillResult> RequestPackageRenewalAsync(Guid userId, Guid? tenantId, Guid contractId, RenewPackageRequestCommand command, CancellationToken ct);
    Task<IReadOnlyList<ExpiringContractAlertView>> GetExpiringContractsAsync(Guid ownerId, Guid? tenantId, Guid? farmId, int daysThreshold, CancellationToken ct, Guid? zoneId = null);
    Task<IReadOnlyList<DeviceDepreciationView>> GetDepreciationsByZoneAsync(Guid ownerId, Guid? tenantId, Guid zoneId, CancellationToken ct);
    Task<IReadOnlyList<DeviceDepreciationView>> GetDepreciationsByFarmAsync(Guid ownerId, Guid? tenantId, Guid farmId, CancellationToken ct);
    Task<DeviceDepreciationView> CreateDepreciationAsync(Guid ownerId, Guid? tenantId, Guid zoneId, CreateDeviceDepreciationCommand command, CancellationToken ct);
}
