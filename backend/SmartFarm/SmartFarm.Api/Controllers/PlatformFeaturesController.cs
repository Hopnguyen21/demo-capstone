using SmartFarm.Application.Common.Interfaces;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartFarm.Api.Extensions;
using SmartFarm.Application.Features.Platform;

namespace SmartFarm.Api.Controllers;

[ApiController]
[Authorize]
public sealed class PlatformFeaturesController(
    IPlatformAdminService adminService,
    IBackupService backupService,
    IQuotationService quotationService,
    IGisService gisService,
    IFarmWizardService farmWizardService,
    IWeatherService weatherService,
    IFarmerService farmerService,
    IScheduleSyncService scheduleSyncService,
    IControlAutomationService controlAutomationService,
    IGeocodingService geocodingService) : ControllerBase
{
    // ─── 0. Platform Backup & Restore ─────────────────────────────────────────
    [HttpGet("api/v1/platform/backups")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<ActionResult<IReadOnlyList<BackupMetadataView>>> ListBackups(CancellationToken ct)
    {
        return Ok(await backupService.ListBackupsAsync(ct));
    }

    [HttpGet("api/v1/platform/backups/status")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<ActionResult<BackupSystemStatusView>> GetBackupSystemStatus(CancellationToken ct)
    {
        return Ok(await backupService.GetSystemStatusAsync(ct));
    }

    [HttpPost("api/v1/platform/backups")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<ActionResult<CreateBackupResult>> CreateBackup(CancellationToken ct)
    {
        return Ok(await backupService.CreateBackupAsync(User.GetUserId(), ct));
    }

    [HttpGet("api/v1/platform/backups/{fileName}/download")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<IActionResult> DownloadBackup(string fileName, CancellationToken ct)
    {
        var result = await backupService.DownloadBackupAsync(fileName, User.GetUserId(), ct);
        return File(result.Content, result.ContentType, result.FileName);
    }

    [HttpPost("api/v1/platform/backups/{fileName}/verify")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<ActionResult<VerifyBackupResult>> VerifyBackup(string fileName, CancellationToken ct)
    {
        return Ok(await backupService.VerifyBackupAsync(fileName, User.GetUserId(), ct));
    }

    [HttpPost("api/v1/platform/backups/{fileName}/restore")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<ActionResult<RestoreBackupResult>> RestoreBackup(
        string fileName,
        [FromBody] RestoreBackupRequest request,
        CancellationToken ct)
    {
        return Ok(await backupService.RestoreBackupAsync(fileName, request, User.GetUserId(), ct));
    }

    // ─── 1. Audit Logs ────────────────────────────────────────────────────────
    [HttpGet("api/v1/audit-logs")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<ActionResult<AuditLogPagedResult>> GetAuditLogs(
        [FromQuery, Range(1, int.MaxValue)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 50,
        [FromQuery] string? search = null,
        [FromQuery] string? action = null,
        [FromQuery] string? entity = null,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        CancellationToken ct = default)
    {
        return Ok(await adminService.GetAuditLogsAsync(page, pageSize, search, action, entity, fromDate, toDate, ct));
    }

    // ─── 2. System Health Report ──────────────────────────────────────────────
    [HttpGet("api/v1/reports/system-health")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<ActionResult<SystemHealthView>> GetSystemHealth(CancellationToken ct)
    {
        return Ok(await adminService.GetSystemHealthAsync(ct));
    }

    // ─── 3. Platform Settings ─────────────────────────────────────────────────
    [HttpGet("api/v1/platform/settings")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<ActionResult<IReadOnlyList<PlatformSettingView>>> GetSettings(CancellationToken ct)
    {
        return Ok(await adminService.GetSettingsAsync(ct));
    }

    /// <summary>Tham số nghiệp vụ hiện hành (tỷ lệ cọc, ngưỡng mưa, giảm giá); công khai (trang giới thiệu cần hiển thị tỷ lệ cọc), chỉ gồm 4 con số không bí mật.</summary>
    [HttpGet("api/v1/platform/business-parameters"), AllowAnonymous]
    public async Task<ActionResult<BusinessParametersView>> GetBusinessParameters(CancellationToken ct)
    {
        return Ok(await adminService.GetBusinessParametersAsync(ct));
    }

    [HttpPut("api/v1/platform/settings")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<ActionResult<IReadOnlyList<PlatformSettingView>>> UpdateSettings(
        [FromBody] IReadOnlyList<UpdatePlatformSettingItem> updates,
        CancellationToken ct)
    {
        return Ok(await adminService.UpdateSettingsAsync(updates, User.GetUserId(), ct));
    }

    // ─── 4. Platform Hardware Items (Central Catalog & Inventory) ─────────────
    [HttpGet("api/v1/platform/hardware-items")]
    [Authorize(Roles = "PlatformAdmin,PlatformTechnician,FarmOwner")]
    public async Task<ActionResult<IReadOnlyList<PlatformHardwareItemView>>> ListHardwareItems(CancellationToken ct)
    {
        return Ok(await adminService.ListHardwareItemsAsync(ct));
    }

    [HttpPost("api/v1/platform/hardware-items")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<ActionResult<PlatformHardwareItemView>> CreateHardwareItem(
        [FromBody] CreateHardwareItemCommand command,
        CancellationToken ct)
    {
        var result = await adminService.CreateHardwareItemAsync(command, ct);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [HttpPut("api/v1/platform/hardware-items/{id:guid}")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<ActionResult<PlatformHardwareItemView>> UpdateHardwareItem(
        Guid id,
        [FromBody] UpdateHardwareItemCommand command,
        CancellationToken ct)
    {
        return Ok(await adminService.UpdateHardwareItemAsync(id, command, ct));
    }

    [HttpPost("api/v1/platform/hardware-items/{id:guid}/assign")]
    [Authorize(Roles = "PlatformAdmin,PlatformTechnician")]
    public async Task<ActionResult<PlatformHardwareItemView>> AssignHardwareItem(Guid id, [FromBody] AssignHardwareItemCommand command, CancellationToken ct)
        => Ok(await adminService.AssignHardwareItemAsync(id, command with { TechnicianUserId = User.IsInRole("PlatformTechnician") ? User.GetUserId() : command.TechnicianUserId }, ct));

    [HttpPost("api/v1/platform/technicians/me/hardware-requests")]
    [Authorize(Roles = "PlatformTechnician")]
    public async Task<ActionResult<HardwareAllocationRequestView>> RequestHardwareAllocation([FromBody] IReadOnlyList<HardwareAllocationRequestItem> items, CancellationToken ct)
        => StatusCode(StatusCodes.Status201Created, await adminService.RequestHardwareAllocationAsync(User.GetUserId(), items, ct));

    [HttpGet("api/v1/platform/hardware-requests")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<ActionResult<IReadOnlyList<HardwareAllocationRequestView>>> ListHardwareAllocationRequests(CancellationToken ct)
        => Ok(await adminService.ListHardwareAllocationRequestsAsync(ct));

    [HttpPost("api/v1/platform/hardware-requests/{requestId:guid}/approve")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<ActionResult<HardwareAllocationRequestView>> ApproveHardwareAllocationRequest(Guid requestId, CancellationToken ct)
        => Ok(await adminService.ApproveHardwareAllocationRequestAsync(requestId, User.GetUserId(), ct));
    [HttpPost("api/v1/platform/hardware-requests/{requestId:guid}/reject")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<ActionResult<HardwareAllocationRequestView>> RejectHardwareAllocationRequest(Guid requestId, [FromBody] RejectHardwareRequest body, CancellationToken ct)
        => Ok(await adminService.RejectHardwareAllocationRequestAsync(requestId, User.GetUserId(), body.Reason, ct));

    [HttpPost("api/v1/platform/hardware-items/{id:guid}/return")]
    [Authorize(Roles = "PlatformTechnician,PlatformAdmin")]
    public async Task<ActionResult<PlatformHardwareItemView>> ReturnHardwareItem(Guid id, CancellationToken ct)
    {
        return Ok(await adminService.ReturnHardwareItemAsync(id, User.IsInRole("PlatformTechnician") ? User.GetUserId() : null, ct));
    }

    [HttpPost("api/v1/platform/hardware-items/{id:guid}/report-fault")]
    [Authorize(Roles = "PlatformTechnician")]
    public async Task<ActionResult<PlatformHardwareItemView>> ReportHardwareFault(Guid id, CancellationToken ct)
        => Ok(await adminService.ReportHardwareFaultAsync(id, User.GetUserId(), ct));

    [HttpDelete("api/v1/platform/hardware-items/{id:guid}")]
    [Authorize(Roles = "PlatformAdmin")]
    public async Task<IActionResult> DeleteHardwareItem(Guid id, CancellationToken ct)
    {
        await adminService.DeleteHardwareItemAsync(id, ct);
        return NoContent();
    }

    // ─── 5. Global Growth Profiles ────────────────────────────────────────────
    [HttpGet("api/v1/platform/growth-profiles")]
    [Authorize(Roles = "PlatformAdmin,FarmOwner")]
    public async Task<ActionResult<IReadOnlyList<AllGrowthProfileView>>> GetAllGrowthProfiles(
        [FromQuery] bool? isSystemDefined = null,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
    {
        return Ok(await adminService.GetAllGrowthProfilesAsync(isSystemDefined, search, ct));
    }

    // ─── 6. Service Request Quotations & Contracts ────────────────────────────
    [HttpPost("api/v1/service-requests/{id:guid}/quotation")]
    [Authorize(Roles = "PlatformTechnician")]
    public async Task<ActionResult<QuotationView>> CreateQuotation(
        Guid id,
        [FromBody] CreateQuotationCommand command,
        CancellationToken ct)
    {
        var result = await quotationService.CreateAsync(User.GetUserId(), id, command, ct);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    /// <summary>Bản nháp báo giá dựng từ dự toán thiết bị Owner đã lưu (kỹ thuật viên được giao). Chỉnh sửa rồi gửi bằng POST quotation.</summary>
    [HttpGet("api/v1/service-requests/{id:guid}/quotation/estimate-draft")]
    [Authorize(Roles = "PlatformTechnician")]
    public async Task<ActionResult<QuotationEstimateDraftView>> GetQuotationEstimateDraft(
        Guid id,
        [FromQuery] decimal? vatPercent,
        CancellationToken ct)
    {
        return Ok(await quotationService.GetEstimateDraftAsync(User.GetUserId(), id, vatPercent ?? QuotationDefaults.VatPercent, ct));
    }

    [HttpGet("api/v1/service-requests/{id:guid}/quotation")]
    [Authorize(Roles = "PlatformTechnician,FarmOwner,PlatformAdmin")]
    public async Task<ActionResult<QuotationView?>> GetQuotation(Guid id, CancellationToken ct)
    {
        return Ok(await quotationService.GetAsync(User.GetUserId(), id, ct));
    }

    [HttpPost("api/v1/service-requests/{id:guid}/sign-contract-deposit")]
    [Authorize(Roles = "FarmOwner")]
    public async Task<ActionResult<ServiceRequestPaymentView>> SignContractDeposit(
        Guid id,
        [FromBody] SignContractDepositCommand command,
        CancellationToken ct)
    {
        return Ok(await quotationService.SignContractDepositAsync(User.GetUserId(), id, command, ct));
    }

    [HttpPost("api/v1/service-requests/{id:guid}/sign-acceptance-final")]
    [Authorize(Roles = "FarmOwner")]
    public async Task<ActionResult<ServiceRequestPaymentView>> SignAcceptanceFinal(
        Guid id,
        [FromBody] SignAcceptanceFinalCommand command,
        CancellationToken ct)
    {
        return Ok(await quotationService.SignAcceptanceFinalAsync(User.GetUserId(), id, command, ct));
    }

    // ─── 7. GIS Node Placement & Mapping ──────────────────────────────────────
    [HttpPut("api/v1/zones/{zoneId:guid}/devices/bulk-locations")]
    [Authorize(Roles = "PlatformTechnician,FarmOwner,PlatformAdmin")]
    public async Task<IActionResult> BulkUpdateNodeLocations(
        Guid zoneId,
        [FromBody] BulkUpdateNodeLocationsCommand command,
        CancellationToken ct)
    {
        await gisService.BulkUpdateNodeLocationsAsync(User.GetUserId(), zoneId, command, ct);
        return NoContent();
    }

    [HttpGet("api/v1/zones/{zoneId:guid}/devices/map-locations")]
    [Authorize(Roles = "PlatformTechnician,FarmOwner,PlatformAdmin,Farmer")]
    public async Task<ActionResult<IReadOnlyList<DeviceMapLocationView>>> GetMapLocations(Guid zoneId, CancellationToken ct)
    {
        return Ok(await gisService.GetMapLocationsAsync(User.GetUserId(), zoneId, ct));
    }

    // ─── 8. Technician Spare Parts ────────────────────────────────────────────
    [HttpGet("api/v1/platform/technicians/me/spare-parts")]
    [HttpGet("api/v1/platform/hardware-items/my-spare-parts")]
    [Authorize(Roles = "PlatformTechnician,FarmOwner,PlatformAdmin")]
    public async Task<ActionResult<IReadOnlyList<PlatformHardwareItemView>>> GetMySpareParts(CancellationToken ct)
    {
        return Ok(await farmerService.GetMySparePartsAsync(User.GetUserId(), ct));
    }

    // ─── 9. Create Farm Wizard (Atomic Bulk Setup) ────────────────────────────
    [HttpPost("api/v1/farms/wizard-setup")]
    [Authorize(Roles = "FarmOwner")]
    public async Task<ActionResult<FarmWizardResult>> WizardSetup(
        [FromBody] FarmWizardSetupCommand command,
        CancellationToken ct)
    {
        var result = await farmWizardService.SetupAsync(User.GetUserId(), User.GetTenantId(), command, ct);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    // ─── 10. Farm Weather Forecast ────────────────────────────────────────────
    [HttpGet("api/v1/farms/{farmId:guid}/weather")]
    [Authorize(Roles = "Farmer,FarmOwner,PlatformAdmin,PlatformTechnician")]
    public async Task<ActionResult<FarmWeatherView>> GetFarmWeather(Guid farmId, CancellationToken ct)
    {
        return Ok(await weatherService.GetFarmWeatherAsync(User.GetUserId(), User.GetOptionalTenantId() ?? Guid.Empty, farmId, ct));
    }

    // ─── 11. Farmer Tasks & Assigned Zones ────────────────────────────────────
    [HttpGet("api/v1/farmer/my-tasks")]
    [Authorize(Roles = "Farmer,FarmOwner,PlatformAdmin")]
    public async Task<ActionResult<IReadOnlyList<object>>> GetFarmerTasks(CancellationToken ct)
    {
        return Ok(await farmerService.GetMyTasksAsync(User.GetUserId(), ct));
    }

    [HttpPut("api/v1/farmer/tasks/{taskId:guid}/complete")]
    [Authorize(Roles = "Farmer,FarmOwner")]
    public async Task<IActionResult> CompleteFarmerTask(
        Guid taskId,
        [FromBody] FarmerCompleteTaskCommand command,
        CancellationToken ct)
    {
        await farmerService.CompleteTaskAsync(User.GetUserId(), taskId, command, ct);
        return NoContent();
    }

    [HttpGet("api/v1/farmer/my-zones")]
    [Authorize(Roles = "Farmer,FarmOwner,PlatformAdmin")]
    public async Task<ActionResult<IReadOnlyList<FarmerZoneView>>> GetFarmerZones(CancellationToken ct)
    {
        return Ok(await farmerService.GetMyZonesAsync(User.GetUserId(), ct));
    }

    // ─── 12. Schedule Sync from Crop Profile ──────────────────────────────────
    [HttpPost("api/v1/zones/{zoneId:guid}/schedules/sync-from-crop")]
    // Đồng bộ thay toàn bộ lịch tưới [AutoSync] của Zone: chỉ chủ trang trại (và Admin) quản lý lịch, Farmer chỉ xem.
    [Authorize(Roles = "FarmOwner,PlatformAdmin")]
    public async Task<ActionResult<IReadOnlyList<object>>> SyncCropSchedule(
        Guid zoneId,
        [FromBody] SyncCropScheduleRequest request,
        CancellationToken ct)
    {
        var result = await scheduleSyncService.SyncFromCropAsync(User.GetUserId(), User.GetOptionalTenantId() ?? Guid.Empty, zoneId, request.CropId, request.ActuatorId, ct);
        return Ok(result);
    }

    // ─── 12b. Đồng bộ lịch tưới từ HỒ SƠ đang gắn trên Zone (không nhận cây tùy ý) ──────────────────
    [HttpPost("api/v1/zones/{zoneId:guid}/schedules/sync-from-profile")]
    [Authorize(Roles = "FarmOwner")]
    public async Task<ActionResult<ProfileScheduleSyncResult>> SyncProfileSchedule(
        Guid zoneId,
        [FromBody] SyncProfileScheduleRequest request,
        CancellationToken ct) =>
        Ok(await scheduleSyncService.SyncFromProfileAsync(User.GetUserId(), User.GetOptionalTenantId() ?? Guid.Empty, zoneId, request.ActuatorId, request.GrowthStageId, ct));

    // ─── 13. Emergency Stop (All Actuators) ──────────────────────────────────
    [HttpPost("api/v1/control/emergency-stop")]
    [Authorize(Roles = "FarmOwner,Farmer")]
    public async Task<ActionResult<EmergencyStopResult>> EmergencyStop(
        [FromBody] EmergencyStopRequest request,
        CancellationToken ct)
    {
        var result = await controlAutomationService.EmergencyStopAllAsync(User.GetUserId(), User.GetTenantId(), request.ZoneId, ct);
        return Ok(result);
    }

    [HttpPost("api/v1/control/resume")]
    [Authorize(Roles = "FarmOwner")]
    public async Task<ActionResult<EmergencyStopResult>> Resume([FromBody] EmergencyStopRequest request, CancellationToken ct) =>
        Ok(await controlAutomationService.ResumeAsync(User.GetUserId(), User.GetTenantId(), request.ZoneId, ct));

    // ─── 14. Environmental Target Configurations ──────────────────────────────
    [HttpGet("api/v1/control/environmental-configs")]
    [Authorize(Roles = "FarmOwner,Farmer,PlatformAdmin")]
    public async Task<ActionResult<IReadOnlyList<EnvironmentalTargetConfigView>>> GetEnvironmentalConfigs(
        [FromQuery] Guid? zoneId = null,
        CancellationToken ct = default)
    {
        return Ok(await controlAutomationService.GetEnvironmentalConfigsAsync(User.GetUserId(), User.GetOptionalTenantId() ?? Guid.Empty, zoneId, ct));
    }

    [HttpPut("api/v1/control/environmental-configs")]
    [Authorize(Roles = "FarmOwner,PlatformAdmin")]
    public async Task<ActionResult<EnvironmentalTargetConfigView>> UpdateEnvironmentalConfig(
        [FromBody] UpdateEnvironmentalTargetConfigCommand command,
        CancellationToken ct)
    {
        return Ok(await controlAutomationService.UpdateEnvironmentalConfigAsync(User.GetUserId(), User.GetOptionalTenantId() ?? Guid.Empty, command, ct));
    }

    // ─── 15. GIS Geocoding Proxy ──────────────────────────────────────────────
    [HttpPost("api/v1/gis/reverse-geocode")]
    [Authorize]
    public async Task<ActionResult<GeocodingAddressView>> ReverseGeocode(
        [FromBody] ReverseGeocodeRequest request,
        CancellationToken ct)
    {
        if (request is null || request.Latitude is < -90 or > 90 || request.Longitude is < -180 or > 180 || (request.Latitude == 0 && request.Longitude == 0))
            return BadRequest(new { message = "Tọa độ không hợp lệ." });

        try
        {
            var result = await geocodingService.ReverseGeocodeAsync(request.Latitude, request.Longitude, ct);
            return result is not null
                ? Ok(result)
                : NotFound(new { message = "Không tìm thấy địa chỉ cho tọa độ này.", code = "GEOCODE_NOT_FOUND" });
        }
        catch (GeocodingProviderException ex)
        {
            // Lỗi nhà cung cấp KHÔNG được báo là "không tìm thấy": trả mã phù hợp để client chẩn đoán/thử lại.
            var status = ex.Kind switch
            {
                GeocodingFailureKind.Timeout => StatusCodes.Status504GatewayTimeout,
                GeocodingFailureKind.RateLimited => StatusCodes.Status429TooManyRequests,
                _ => StatusCodes.Status502BadGateway
            };
            return StatusCode(status, new { message = ex.Message, code = "GEOCODE_" + ex.Kind.ToString().ToUpperInvariant() });
        }
    }

    [HttpPost("api/v1/gis/search-location")]
    [Authorize]
    public async Task<ActionResult<IReadOnlyList<GeocodingAddressView>>> SearchLocation(
        [FromBody] SearchLocationRequest request,
        CancellationToken ct)
    {
        var cleanQuery = request?.Query?.Trim();
        if (string.IsNullOrWhiteSpace(cleanQuery) || cleanQuery.Length < 2 || cleanQuery.Length > 200)
            return Ok(Array.Empty<GeocodingAddressView>());
        return Ok(await geocodingService.SearchLocationAsync(cleanQuery, ct));
    }
}

public sealed class EmergencyStopRequest
{
    public Guid? ZoneId { get; init; }
    public string? Notes { get; init; }
}

public sealed class SyncProfileScheduleRequest
{
    /// <summary>Thiết bị tưới (bơm/van) của Zone; Guid rỗng = tự chọn bơm/van đầu tiên của Zone.</summary>
    public Guid ActuatorId { get; init; }

    /// <summary>Giai đoạn cần lấy lịch; bỏ trống = giai đoạn hiện tại của vụ đang chạy (cùng hồ sơ) hoặc giai đoạn đầu tiên.</summary>
    public Guid? GrowthStageId { get; init; }
}

public sealed class SyncCropScheduleRequest
{
    [Required]
    public Guid CropId { get; init; }

    [Required]
    public Guid ActuatorId { get; init; }
}

public sealed class ReverseGeocodeRequest
{
    public decimal Latitude { get; init; }
    public decimal Longitude { get; init; }
}

public sealed class SearchLocationRequest
{
    public string Query { get; init; } = string.Empty;
}

public sealed class RejectHardwareRequest
{
    public string Reason { get; init; } = string.Empty;
}
