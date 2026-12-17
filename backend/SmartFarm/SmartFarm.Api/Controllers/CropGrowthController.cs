using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SmartFarm.Api.Extensions;
using SmartFarm.Application.Common.Interfaces;
using SmartFarm.Application.Features.CropGrowth;
using SmartFarm.Domain.Enums;

namespace SmartFarm.Api.Controllers;

[ApiController, Authorize]
public sealed class CropGrowthController(ICropGrowthService service) : ControllerBase
{
    // API catalog #33
    [HttpGet("api/v1/crops")]
    public async Task<ActionResult<IReadOnlyList<CropView>>> Crops([FromQuery] bool? systemDefined, CancellationToken ct) => Ok(await service.ListCropsAsync(User.GetUserId(), User.GetOptionalTenantId(), systemDefined, ct));

    // API catalog #34
    [HttpPost("api/v1/crops"), Authorize(Roles = "FarmOwner,PlatformAdmin")]
    public async Task<ActionResult<CropView>> CreateCrop(CreateCropRequest request, CancellationToken ct)
    { var result = await service.CreateCropAsync(User.GetUserId(), User.GetOptionalTenantId(), request.ToCommand(), ct); return Created($"/api/v1/crops/{result.CropId}", result); }

    [HttpPut("api/v1/crops/{cropId:guid}"), Authorize(Roles = "FarmOwner,PlatformAdmin")]
    public async Task<ActionResult<CropView>> UpdateCrop(Guid cropId, UpdateCropRequest request, CancellationToken ct)
    { var result = await service.UpdateCropAsync(User.GetUserId(), User.GetOptionalTenantId(), cropId, request.ToCommand(), ct); return Ok(result); }

    [HttpDelete("api/v1/crops/{cropId:guid}"), Authorize(Roles = "FarmOwner,PlatformAdmin")]
    public async Task<IActionResult> DeleteCrop(Guid cropId, CancellationToken ct)
    { await service.DeleteCropAsync(User.GetUserId(), User.GetOptionalTenantId(), cropId, ct); return NoContent(); }

    // API catalog #35
    [HttpGet("api/v1/crops/{cropId:guid}/varieties")]
    public async Task<ActionResult<IReadOnlyList<VarietyView>>> Varieties(Guid cropId, CancellationToken ct) => Ok(await service.ListVarietiesAsync(User.GetUserId(), User.GetOptionalTenantId(), cropId, ct));

    // API catalog #36
    [HttpPost("api/v1/crops/{cropId:guid}/varieties"), Authorize(Roles = "FarmOwner,PlatformAdmin")]
    public async Task<ActionResult<VarietyView>> CreateVariety(Guid cropId, CreateVarietyRequest request, CancellationToken ct)
    { var result = await service.CreateVarietyAsync(User.GetUserId(), User.GetOptionalTenantId(), cropId, new(request.Name, request.Description), ct); return Created($"/api/v1/crops/{cropId}/varieties/{result.VarietyId}", result); }

    [HttpGet("api/v1/varieties")]
    public async Task<ActionResult<IReadOnlyList<VarietyView>>> AllVarieties([FromQuery] Guid? cropId, CancellationToken ct)
    {
        if (cropId.HasValue) return Ok(await service.ListVarietiesAsync(User.GetUserId(), User.GetOptionalTenantId(), cropId.Value, ct));
        return Ok(await service.ListAllVarietiesAsync(User.GetUserId(), User.GetOptionalTenantId(), ct));
    }

        // API catalog: All growth profiles with filters
    [HttpGet("api/v1/growth-profiles")]
    public async Task<ActionResult<IReadOnlyList<GrowthProfileView>>> AllProfiles(
        [FromQuery] Guid? cropId,
        [FromQuery] Guid? varietyId,
        [FromQuery] bool? isSystemDefined,
        [FromQuery] string? search,
        CancellationToken ct) => Ok(await service.ListAllProfilesAsync(User.GetUserId(), User.GetOptionalTenantId(), cropId, varietyId, isSystemDefined, search, ct));

// API catalog #37
    [HttpGet("api/v1/crops/{cropId:guid}/growth-profiles")]
    public async Task<ActionResult<IReadOnlyList<GrowthProfileView>>> Profiles(Guid cropId, [FromQuery] Guid? varietyId, CancellationToken ct) => Ok(await service.ListProfilesAsync(User.GetUserId(), User.GetOptionalTenantId(), cropId, varietyId, ct));

    // API catalog #38
    // PlatformAdmin tạo profile hệ thống; FarmOwner chỉ được sao chép một profile hệ thống thành profile riêng của trang trại (sourceProfileId).
    [HttpPost("api/v1/growth-profiles"), Authorize(Roles = "PlatformAdmin,FarmOwner")]
    public async Task<ActionResult<GrowthProfileView>> CreateProfile(CreateGrowthProfileRequest request, CancellationToken ct)
    { var result = await service.CreateProfileAsync(User.GetUserId(), User.GetOptionalTenantId(), request.ToCommand(), ct); return Created($"/api/v1/growth-profiles/{result.ProfileId}/stages", result); }

    // Sửa tên, mô tả và profile mặc định (chưa có trong API catalog; giai đoạn/ngưỡng sửa qua #40).
    [HttpPut("api/v1/growth-profiles/{profileId:guid}"), Authorize(Roles = "PlatformAdmin,FarmOwner")]
    public async Task<ActionResult<GrowthProfileView>> UpdateProfile(Guid profileId, UpdateGrowthProfileRequest request, CancellationToken ct) =>
        Ok(await service.UpdateProfileAsync(User.GetUserId(), User.GetOptionalTenantId(), profileId, new(request.Name, request.Description, request.IsDefault), ct));

    // API catalog #39
    [HttpGet("api/v1/growth-profiles/{profileId:guid}/stages")]
    public async Task<ActionResult<IReadOnlyList<GrowthStageView>>> Stages(Guid profileId, CancellationToken ct) => Ok((await service.GetProfileAsync(User.GetUserId(), User.GetOptionalTenantId(), profileId, ct)).Stages);

    // Lịch tưới của profile (theo giai đoạn). Mọi vai trò xem được profile hiển thị với Tenant; chỉ Owner sửa bản sao của Tenant mình, profile hệ thống không sửa được.
    [HttpGet("api/v1/growth-profiles/{profileId:guid}/irrigation-schedule")]
    public async Task<ActionResult<ProfileIrrigationView>> ProfileIrrigation(Guid profileId, CancellationToken ct) =>
        Ok(await service.GetProfileIrrigationAsync(User.GetUserId(), User.GetOptionalTenantId(), profileId, ct));

    [HttpPut("api/v1/growth-profiles/{profileId:guid}/irrigation-schedule"), Authorize(Roles = "PlatformAdmin,FarmOwner")]
    public async Task<ActionResult<ProfileIrrigationView>> UpdateProfileIrrigation(Guid profileId, UpdateProfileIrrigationRequest request, CancellationToken ct) =>
        Ok(await service.UpdateProfileIrrigationAsync(User.GetUserId(), User.GetOptionalTenantId(), profileId, request.ToCommand(), ct));

    // Đổi số ngày kế hoạch của một giai đoạn: PlatformAdmin cho profile hệ thống, FarmOwner chỉ cho bản sao của trang trại mình.
    [HttpPut("api/v1/growth-stages/{stageId:guid}"), Authorize(Roles = "PlatformAdmin,FarmOwner")]
    public async Task<ActionResult<StageDurationView>> StageDuration(Guid stageId, UpdateStageDurationRequest request, CancellationToken ct) =>
        Ok(await service.UpdateStageDurationAsync(User.GetUserId(), User.GetOptionalTenantId(), stageId, request.DurationDays, ct));

    // Thêm giai đoạn mới vào hồ sơ có sẵn (cùng quyền như đổi số ngày): PlatformAdmin cho profile hệ thống, FarmOwner chỉ cho bản sao của trang trại mình.
    // Giai đoạn mới chưa có ngưỡng; đặt ngưỡng qua PUT /growth-stages/{id}/requirements. Vụ đang chạy giữ nguyên giai đoạn hiện tại của nó.
    [HttpPost("api/v1/growth-profiles/{profileId:guid}/stages"), Authorize(Roles = "PlatformAdmin,FarmOwner")]
    public async Task<ActionResult<GrowthStageView>> AddStage(Guid profileId, AddStageRequest request, CancellationToken ct)
    {
        var result = await service.AddStageAsync(User.GetUserId(), User.GetOptionalTenantId(), profileId, new(request.Name, request.DurationDays, request.InsertAtOrder, request.Description), ct);
        return Created($"/api/v1/growth-profiles/{profileId}/stages", result);
    }

    // API catalog #40
    [HttpPut("api/v1/growth-stages/{stageId:guid}/requirements"), Authorize(Roles = "PlatformAdmin,FarmOwner")]
    public async Task<ActionResult<RequirementUpdateView>> Requirements(Guid stageId, UpdateRequirementsRequest request, CancellationToken ct) => Ok(await service.UpdateRequirementsAsync(User.GetUserId(), User.GetOptionalTenantId(), stageId, request.Requirements.Select(x => x.ToInput()).ToList(), ct));
}

public sealed class CreateCropRequest
{
    [Required, StringLength(150, MinimumLength = 1)] public string Name { get; init; } = "";
    [StringLength(200)] public string? ScientificName { get; init; }
    [StringLength(4000)] public string? Description { get; init; }
    [StringLength(100)] public string? Category { get; init; }
    [Range(1, 1000)] public int? GrowthCycleDays { get; init; }
    public decimal? OptimalTemperatureMin { get; init; }
    public decimal? OptimalTemperatureMax { get; init; }
    public decimal? OptimalSoilMoistureMin { get; init; }
    public decimal? OptimalSoilMoistureMax { get; init; }
    public decimal? OptimalPhMin { get; init; }
    public decimal? OptimalPhMax { get; init; }
    public decimal? OptimalEcMin { get; init; }
    public decimal? OptimalEcMax { get; init; }
    public decimal? OptimalLux { get; init; }
    public object? CalendarIrrigationPlan { get; init; }

    internal CreateCropCommand ToCommand() => new(
        Name, ScientificName, Description, Category, GrowthCycleDays,
        OptimalTemperatureMin, OptimalTemperatureMax,
        OptimalSoilMoistureMin, OptimalSoilMoistureMax,
        OptimalPhMin, OptimalPhMax,
        OptimalEcMin, OptimalEcMax,
        OptimalLux,
        CalendarIrrigationPlan is null ? null : (CalendarIrrigationPlan is string s ? s : System.Text.Json.JsonSerializer.Serialize(CalendarIrrigationPlan))
    );
}

public sealed class UpdateCropRequest
{
    [Required, StringLength(150, MinimumLength = 1)] public string Name { get; init; } = "";
    [StringLength(200)] public string? ScientificName { get; init; }
    [StringLength(4000)] public string? Description { get; init; }
    [StringLength(100)] public string? Category { get; init; }
    [Range(1, 1000)] public int? GrowthCycleDays { get; init; }
    public decimal? OptimalTemperatureMin { get; init; }
    public decimal? OptimalTemperatureMax { get; init; }
    public decimal? OptimalSoilMoistureMin { get; init; }
    public decimal? OptimalSoilMoistureMax { get; init; }
    public decimal? OptimalPhMin { get; init; }
    public decimal? OptimalPhMax { get; init; }
    public decimal? OptimalEcMin { get; init; }
    public decimal? OptimalEcMax { get; init; }
    public decimal? OptimalLux { get; init; }
    public object? CalendarIrrigationPlan { get; init; }

    internal UpdateCropCommand ToCommand() => new(
        Name, ScientificName, Description, Category, GrowthCycleDays,
        OptimalTemperatureMin, OptimalTemperatureMax,
        OptimalSoilMoistureMin, OptimalSoilMoistureMax,
        OptimalPhMin, OptimalPhMax,
        OptimalEcMin, OptimalEcMax,
        OptimalLux,
        CalendarIrrigationPlan is null ? null : (CalendarIrrigationPlan is string s ? s : System.Text.Json.JsonSerializer.Serialize(CalendarIrrigationPlan))
    );
}

public sealed class CreateVarietyRequest { [Required, StringLength(150, MinimumLength = 1)] public string Name { get; init; } = ""; [StringLength(4000)] public string? Description { get; init; } }
public sealed class RequirementRequest { [Required] public EnvironmentalParameterCode ParameterCode { get; init; } public decimal MinValue { get; init; } public decimal MaxValue { get; init; } public decimal TargetValue { get; init; } [Required, StringLength(30)] public string Unit { get; init; } = ""; internal RequirementInput ToInput() => new(ParameterCode, MinValue, MaxValue, TargetValue, Unit); }
public sealed class StageRequest { [Required, StringLength(150)] public string Name { get; init; } = ""; [Range(1, 100)] public int StageOrder { get; init; } [Range(1, 1000)] public int DurationDays { get; init; } [Required, MinLength(1)] public List<RequirementRequest> Requirements { get; init; } = []; [StringLength(4000)] public string? Description { get; init; } [StringLength(2000)] public string? FertilizerAction { get; init; } [StringLength(2000)] public string? IpmAction { get; init; } internal StageInput ToInput() => new(Name, StageOrder, DurationDays, Requirements.Select(x => x.ToInput()).ToList(), Description, FertilizerAction, IpmAction); }
public sealed class CreateGrowthProfileRequest { public Guid CropId { get; init; } public Guid? VarietyId { get; init; } [Required, StringLength(200)] public string Name { get; init; } = ""; [StringLength(4000)] public string? Description { get; init; } public bool IsDefault { get; init; } public Guid? SourceProfileId { get; init; } public List<StageRequest>? Stages { get; init; } internal CreateGrowthProfileCommand ToCommand() => new(CropId, VarietyId, Name, Description, IsDefault, SourceProfileId, Stages?.Select(x => x.ToInput()).ToList()); }
public sealed class UpdateGrowthProfileRequest { [Required, StringLength(200, MinimumLength = 1)] public string Name { get; init; } = ""; [StringLength(4000)] public string? Description { get; init; } public bool IsDefault { get; init; } }
public sealed class UpdateStageDurationRequest { [Range(1, 365)] public int DurationDays { get; init; } }
public sealed class AddStageRequest { [Required, StringLength(150, MinimumLength = 1)] public string Name { get; init; } = ""; [Range(1, 365)] public int DurationDays { get; init; } [Range(1, 100)] public int? InsertAtOrder { get; init; } [StringLength(4000)] public string? Description { get; init; } }
public sealed class UpdateRequirementsRequest { [Required, MinLength(1)] public List<RequirementRequest> Requirements { get; init; } = []; }

[ApiController, Authorize(Roles = "FarmOwner,Farmer,PlatformAdmin")]
public sealed class PlantingSeasonsController(ICropGrowthService service) : ControllerBase
{
    // CF1 extension to catalog #41: explicitly activate a Zone's planned season.
    [HttpPost("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}/start"), Authorize(Roles = "FarmOwner")]
    public async Task<ActionResult<PlantingSeasonView>> Start(Guid zoneId, Guid seasonId, CancellationToken ct) => Ok(await service.StartSeasonAsync(User.GetUserId(), User.GetTenantId(), zoneId, seasonId, ct));
    // API catalog #41
    [HttpGet("api/v1/zones/{zoneId:guid}/planting-seasons")]
    public async Task<ActionResult<IReadOnlyList<PlantingSeasonView>>> List(Guid zoneId, CancellationToken ct) => Ok(await service.ListSeasonsAsync(User.GetUserId(), User.GetOptionalTenantId() ?? Guid.Empty, zoneId, ct));
    // API catalog #42
    [HttpPost("api/v1/zones/{zoneId:guid}/planting-seasons"), Authorize(Roles = "FarmOwner")]
    public async Task<ActionResult<PlantingSeasonView>> Create(Guid zoneId, CreateSeasonRequest request, CancellationToken ct) { var result = await service.CreateSeasonAsync(User.GetUserId(), User.GetTenantId(), zoneId, request.ToCommand(), ct); return CreatedAtAction(nameof(Get), new { zoneId, seasonId = result.SeasonId }, result); }
    // Tạo vụ hàng loạt: mỗi Zone một PlantingSeason riêng, cùng FarmingSeason. DryRun chỉ kiểm tra; không SkipInvalid thì tất cả hoặc không tạo gì.
    [HttpPost("api/v1/farming-seasons/{farmingSeasonId:guid}/planting-seasons/bulk"), Authorize(Roles = "FarmOwner")]
    public async Task<ActionResult<BulkCreateSeasonsResult>> BulkCreate(Guid farmingSeasonId, BulkCreateSeasonsRequest request, CancellationToken ct) =>
        Ok(await service.BulkCreateSeasonsAsync(User.GetUserId(), User.GetTenantId(), request.ToCommand(farmingSeasonId), ct));
    // API catalog #43
    [HttpGet("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}")]
    public async Task<ActionResult<PlantingSeasonView>> Get(Guid zoneId, Guid seasonId, CancellationToken ct) => Ok(await service.GetSeasonAsync(User.GetUserId(), User.GetOptionalTenantId() ?? Guid.Empty, zoneId, seasonId, ct));
    // API catalog extension SEASON-ACTIVITY-01 (#43).
    [HttpGet("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}/activity"), Authorize(Roles = "FarmOwner,Farmer")]
    public async Task<ActionResult<SeasonActivityView>> Activity(Guid zoneId, Guid seasonId, CancellationToken ct,
        [FromQuery] SeasonActivityCategory? category = null, [FromQuery, Range(0, int.MaxValue - 100)] int offset = 0,
        [FromQuery, Range(1, 100)] int limit = 30, [FromQuery] FarmTaskType? taskType = null,
        [FromQuery, StringLength(200)] string? excludeCategories = null)
    {
        List<SeasonActivityCategory>? excluded = null;
        if (!string.IsNullOrWhiteSpace(excludeCategories))
        {
            excluded = [];
            foreach (var raw in excludeCategories.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (Enum.TryParse<SeasonActivityCategory>(raw, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
                    excluded.Add(parsed);
            }
        }
        return Ok(await service.GetSeasonActivityAsync(User.GetUserId(), User.GetTenantId(), zoneId, seasonId, category, taskType, offset, limit, ct, excluded));
    }

    // API catalog extension SEASON-ACTIVITY-PILOT (#43).
    [HttpGet("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}/activity-pilot"), Authorize(Roles = "FarmOwner,Farmer")]
    public async Task<ActionResult<SeasonActivityView>> ActivityPilot(Guid zoneId, Guid seasonId, CancellationToken ct,
        [FromQuery] SeasonActivityCategory? category = null, [FromQuery, Range(0, int.MaxValue - 100)] int offset = 0,
        [FromQuery, Range(1, 100)] int limit = 30, [FromQuery] FarmTaskType? taskType = null,
        [FromQuery, StringLength(160)] string? cursor = null) =>
        Ok(await service.GetSeasonActivityPilotAsync(User.GetUserId(), User.GetTenantId(), zoneId, seasonId, category, taskType, offset, limit, cursor, ct));

    // API catalog #44
    [HttpPut("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}/stage"), Authorize(Roles = "FarmOwner")]
    public async Task<ActionResult<PlantingSeasonView>> Stage(Guid zoneId, Guid seasonId, TransitionStageRequest request, CancellationToken ct) => Ok(await service.TransitionStageAsync(User.GetUserId(), User.GetTenantId(), zoneId, seasonId, new(request.GrowthStageId, request.Notes), ct));
    // API catalog #45
    [HttpPut("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}/close"), Authorize(Roles = "FarmOwner")]
    public async Task<ActionResult<PlantingSeasonView>> Close(Guid zoneId, Guid seasonId, CloseSeasonRequest request, CancellationToken ct) => Ok(await service.CloseSeasonAsync(User.GetUserId(), User.GetTenantId(), zoneId, seasonId, new(request.ActualEndDate, request.ActualYieldKg, request.Notes), ct));
    // Lịch tưới tùy chỉnh theo ngày của vụ (Zone + mùa vụ). Mọi vai trò có quyền đọc Zone đều xem được; chỉ FarmOwner của Tenant sửa/khôi phục.
    [HttpGet("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}/irrigation-calendar")]
    public async Task<ActionResult<SeasonIrrigationCalendarView>> IrrigationCalendar(Guid zoneId, Guid seasonId, CancellationToken ct) =>
        Ok(await service.GetSeasonIrrigationAsync(User.GetUserId(), User.GetOptionalTenantId() ?? Guid.Empty, zoneId, seasonId, ct));

    [HttpPut("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}/irrigation-calendar"), Authorize(Roles = "FarmOwner")]
    public async Task<ActionResult<SeasonIrrigationCalendarView>> UpdateIrrigationCalendar(Guid zoneId, Guid seasonId, UpdateSeasonIrrigationRequest request, CancellationToken ct) =>
        Ok(await service.UpdateSeasonIrrigationAsync(User.GetUserId(), User.GetTenantId(), zoneId, seasonId, request.ToCommand(), ct));

    /// <summary>Khôi phục TOÀN BỘ mùa vụ về lịch mẫu của profile (xóa mọi ngày override của vụ này).</summary>
    [HttpDelete("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}/irrigation-calendar"), Authorize(Roles = "FarmOwner")]
    public async Task<ActionResult<SeasonIrrigationCalendarView>> ResetIrrigationCalendar(Guid zoneId, Guid seasonId, CancellationToken ct) =>
        Ok(await service.ResetSeasonIrrigationAsync(User.GetUserId(), User.GetTenantId(), zoneId, seasonId, null, ct));

    /// <summary>Khôi phục RIÊNG một ngày về lịch mẫu của profile.</summary>
    [HttpDelete("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}/irrigation-calendar/days/{dayNumber:int}"), Authorize(Roles = "FarmOwner")]
    public async Task<ActionResult<SeasonIrrigationCalendarView>> ResetIrrigationDay(Guid zoneId, Guid seasonId, int dayNumber, CancellationToken ct) =>
        Ok(await service.ResetSeasonIrrigationAsync(User.GetUserId(), User.GetTenantId(), zoneId, seasonId, dayNumber, ct));

    // Đợt thu hoạch: tổng sản lượng của vụ = tổng các đợt.
    [HttpGet("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}/harvests"), Authorize(Roles = "FarmOwner,Farmer")]
    public async Task<ActionResult<SeasonHarvestView>> Harvests(Guid zoneId, Guid seasonId, CancellationToken ct) =>
        Ok(await service.GetSeasonHarvestsAsync(User.GetUserId(), User.GetTenantId(), zoneId, seasonId, ct));

    [HttpPost("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}/harvests"), Authorize(Roles = "FarmOwner,Farmer")]
    public async Task<ActionResult<SeasonHarvestView>> AddHarvest(Guid zoneId, Guid seasonId, SaveHarvestRequest request, CancellationToken ct) =>
        Ok(await service.AddSeasonHarvestAsync(User.GetUserId(), User.GetTenantId(), zoneId, seasonId, request.ToCommand(), ct));

    [HttpPut("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}/harvests/{batchId:guid}"), Authorize(Roles = "FarmOwner,Farmer")]
    public async Task<ActionResult<SeasonHarvestView>> UpdateHarvest(Guid zoneId, Guid seasonId, Guid batchId, SaveHarvestRequest request, CancellationToken ct) =>
        Ok(await service.UpdateSeasonHarvestAsync(User.GetUserId(), User.GetTenantId(), zoneId, seasonId, batchId, request.ToCommand(), ct));

    [HttpDelete("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}/harvests/{batchId:guid}"), Authorize(Roles = "FarmOwner,Farmer")]
    public async Task<ActionResult<SeasonHarvestView>> DeleteHarvest(Guid zoneId, Guid seasonId, Guid batchId, CancellationToken ct) =>
        Ok(await service.DeleteSeasonHarvestAsync(User.GetUserId(), User.GetTenantId(), zoneId, seasonId, batchId, ct));

    // Yield entry endpoint
    [HttpPut("api/v1/zones/{zoneId:guid}/planting-seasons/{seasonId:guid}/yield"), Authorize(Roles = "FarmOwner,Farmer")]
    public async Task<ActionResult<PlantingSeasonView>> RecordYield(Guid zoneId, Guid seasonId, RecordYieldRequest request, CancellationToken ct) => Ok(await service.RecordSeasonYieldAsync(User.GetUserId(), User.GetTenantId(), zoneId, seasonId, new(request.ActualYieldKg, request.ActualEndDate, request.Notes, request.MarkCompleted), ct));
}

public sealed class BulkSeasonZoneRequest { public Guid ZoneId { get; init; } public DateOnly? StartDate { get; init; } public DateOnly? ExpectedEndDate { get; init; } public bool SetZoneCrop { get; init; } }
public sealed class BulkCreateSeasonsRequest
{
    public Guid CropId { get; init; } public Guid? VarietyId { get; init; } public Guid GrowthProfileId { get; init; }
    [Required, StringLength(150)] public string NamePrefix { get; init; } = "";
    public DateOnly StartDate { get; init; } public DateOnly ExpectedEndDate { get; init; }
    [Required] public List<BulkSeasonZoneRequest> Zones { get; init; } = [];
    public bool DryRun { get; init; } public bool SkipInvalid { get; init; }
    internal BulkCreateSeasonsCommand ToCommand(Guid farmingSeasonId) => new(farmingSeasonId, CropId, VarietyId, GrowthProfileId, NamePrefix, StartDate, ExpectedEndDate,
        Zones.Select(z => new BulkSeasonZoneItem(z.ZoneId, z.StartDate, z.ExpectedEndDate, z.SetZoneCrop)).ToList(), DryRun, SkipInvalid);
}
public sealed class CreateSeasonRequest { public Guid CropId { get; init; } public Guid? VarietyId { get; init; } public Guid GrowthProfileId { get; init; } public Guid? FarmingSeasonId { get; init; } public bool SetZoneCrop { get; init; } [Required, StringLength(200)] public string Name { get; init; } = ""; public DateOnly StartDate { get; init; } public DateOnly ExpectedEndDate { get; init; } internal CreatePlantingSeasonCommand ToCommand() => new(CropId, VarietyId, GrowthProfileId, Name, StartDate, ExpectedEndDate, FarmingSeasonId, SetZoneCrop); }
public sealed class TransitionStageRequest { public Guid GrowthStageId { get; init; } [StringLength(1000)] public string? Notes { get; init; } }
public sealed class CloseSeasonRequest { public DateOnly ActualEndDate { get; init; } [Range(typeof(decimal), "0", "999999999", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)] public decimal? ActualYieldKg { get; init; } [StringLength(1000)] public string? Notes { get; init; } }
public sealed class SaveHarvestRequest
{
    public DateOnly HarvestDate { get; init; }
    [Range(typeof(decimal), "0.01", "999999999", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)] public decimal QuantityKg { get; init; }
    [StringLength(100)] public string? QualityGrade { get; init; }
    [StringLength(1000)] public string? Notes { get; init; }
    public Guid? FarmTaskId { get; init; }
    public SaveSeasonHarvestCommand ToCommand() => new(HarvestDate, QuantityKg, QualityGrade, Notes, FarmTaskId);
}
public sealed class RecordYieldRequest { [Range(typeof(decimal), "0", "999999999", ParseLimitsInInvariantCulture = true, ConvertValueInInvariantCulture = true)] public decimal ActualYieldKg { get; init; } public DateOnly? ActualEndDate { get; init; } [StringLength(1000)] public string? Notes { get; init; } public bool MarkCompleted { get; init; } }

public sealed class IrrigationSessionRequest
{
    [Required, StringLength(150, MinimumLength = 1)] public string Title { get; init; } = "";
    /// <summary>"HH:mm", giờ địa phương theo múi giờ Farm.</summary>
    [Required] public string StartTime { get; init; } = "";
    /// <summary>Giây, 1..1800 (tối đa 30 phút).</summary>
    [Range(1, 1800)] public int DurationSeconds { get; init; }
    public bool Enabled { get; init; } = true;
    [StringLength(100)] public string? Method { get; init; }
    /// <summary>Lượng nước dự kiến mỗi gốc, ml.</summary>
    [Range(0, 100000)] public int? WaterPerPlantMl { get; init; }
    internal IrrigationSessionInput ToInput() => new(Title, StartTime, DurationSeconds, Enabled, Method, WaterPerPlantMl);
}

public sealed class StageIrrigationRequest
{
    [Required] public Guid StageId { get; init; }
    [Required] public List<IrrigationSessionRequest> Sessions { get; init; } = [];
    internal StageIrrigationInput ToInput() => new(StageId, Sessions.Select(x => x.ToInput()).ToList());
}

public sealed class DayIrrigationRequest
{
    /// <summary>Số ngày canh tác, 1 = ngày bắt đầu vụ.</summary>
    [Range(1, 1000)] public int DayNumber { get; init; }
    [Required] public List<IrrigationSessionRequest> Sessions { get; init; } = [];
    internal DayIrrigationInput ToInput() => new(DayNumber, Sessions.Select(x => x.ToInput()).ToList());
}

public sealed class UpdateSeasonIrrigationRequest
{
    [Required, MinLength(1), MaxLength(400)] public List<DayIrrigationRequest> Days { get; init; } = [];
    internal UpdateSeasonIrrigationCommand ToCommand() => new(Days.Select(x => x.ToInput()).ToList());
}

public sealed class UpdateProfileIrrigationRequest
{
    [Required, MinLength(1)] public List<StageIrrigationRequest> Stages { get; init; } = [];
    internal UpdateProfileIrrigationCommand ToCommand() => new(Stages.Select(x => x.ToInput()).ToList());
}
