using SmartFarm.Domain.Enums;
using SmartFarm.Application.Features.CropGrowth;

namespace SmartFarm.Application.Common.Interfaces;

public interface ICropGrowthService
{
    Task<PlantingSeasonView> StartSeasonAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, CancellationToken cancellationToken);
    Task<IReadOnlyList<CropView>> ListCropsAsync(Guid userId, Guid? tenantId, bool? systemDefined, CancellationToken cancellationToken);
    Task<CropView> CreateCropAsync(Guid userId, Guid? tenantId, CreateCropCommand command, CancellationToken cancellationToken);
    Task<CropView> UpdateCropAsync(Guid userId, Guid? tenantId, Guid cropId, UpdateCropCommand command, CancellationToken cancellationToken);
    Task DeleteCropAsync(Guid userId, Guid? tenantId, Guid cropId, CancellationToken cancellationToken);
    Task<IReadOnlyList<VarietyView>> ListVarietiesAsync(Guid userId, Guid? tenantId, Guid cropId, CancellationToken cancellationToken);
    Task<IReadOnlyList<VarietyView>> ListAllVarietiesAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken);
    Task<VarietyView> CreateVarietyAsync(Guid userId, Guid? tenantId, Guid cropId, CreateVarietyCommand command, CancellationToken cancellationToken);
    Task<IReadOnlyList<GrowthProfileView>> ListProfilesAsync(Guid userId, Guid? tenantId, Guid cropId, Guid? varietyId, CancellationToken cancellationToken);
    Task<IReadOnlyList<GrowthProfileView>> ListAllProfilesAsync(Guid userId, Guid? tenantId, Guid? cropId, Guid? varietyId, bool? isSystemDefined, string? search, CancellationToken cancellationToken);
    Task<GrowthProfileView> CreateProfileAsync(Guid userId, Guid? tenantId, CreateGrowthProfileCommand command, CancellationToken cancellationToken);
    Task<GrowthProfileView> GetProfileAsync(Guid userId, Guid? tenantId, Guid profileId, CancellationToken cancellationToken);
    Task<GrowthProfileView> UpdateProfileAsync(Guid userId, Guid? tenantId, Guid profileId, UpdateGrowthProfileCommand command, CancellationToken cancellationToken);
    Task<ProfileIrrigationView> GetProfileIrrigationAsync(Guid userId, Guid? tenantId, Guid profileId, CancellationToken cancellationToken);
    Task<ProfileIrrigationView> UpdateProfileIrrigationAsync(Guid userId, Guid? tenantId, Guid profileId, UpdateProfileIrrigationCommand command, CancellationToken cancellationToken);
    Task<SeasonIrrigationCalendarView> GetSeasonIrrigationAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, CancellationToken cancellationToken);
    Task<SeasonIrrigationCalendarView> UpdateSeasonIrrigationAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, UpdateSeasonIrrigationCommand command, CancellationToken cancellationToken);
    Task<SeasonIrrigationCalendarView> ResetSeasonIrrigationAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, int? dayNumber, CancellationToken cancellationToken);
    Task<StageDurationView> UpdateStageDurationAsync(Guid userId, Guid? tenantId, Guid stageId, int durationDays, CancellationToken cancellationToken);
    Task<GrowthStageView> AddStageAsync(Guid userId, Guid? tenantId, Guid profileId, AddStageCommand command, CancellationToken cancellationToken);
    Task<RequirementUpdateView> UpdateRequirementsAsync(Guid userId, Guid? tenantId, Guid stageId, IReadOnlyList<RequirementInput> requirements, CancellationToken cancellationToken);
    Task<IReadOnlyList<PlantingSeasonView>> ListSeasonsAsync(Guid userId, Guid tenantId, Guid zoneId, CancellationToken cancellationToken);
    Task<BulkCreateSeasonsResult> BulkCreateSeasonsAsync(Guid userId, Guid tenantId, BulkCreateSeasonsCommand command, CancellationToken cancellationToken);
    Task<PlantingSeasonView> CreateSeasonAsync(Guid userId, Guid tenantId, Guid zoneId, CreatePlantingSeasonCommand command, CancellationToken cancellationToken);
    Task<PlantingSeasonView> GetSeasonAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, CancellationToken cancellationToken);
    /// <summary>Tự chuyển giai đoạn của các vụ đang canh tác theo số ngày (chỉ tiến). Trả về số vụ đã chuyển.</summary>
    Task<int> AdvanceSeasonStagesByDayAsync(DateTime nowUtc, CancellationToken cancellationToken);
    Task<SeasonActivityView> GetSeasonActivityAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, SeasonActivityCategory? category, FarmTaskType? taskType, int offset, int limit, CancellationToken cancellationToken, IReadOnlyCollection<SeasonActivityCategory>? excludeCategories = null);
    Task<SeasonActivityView> GetSeasonActivityPilotAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, SeasonActivityCategory? category, FarmTaskType? taskType, int offset, int limit, string? cursor, CancellationToken cancellationToken);
    Task<PlantingSeasonView> TransitionStageAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, TransitionStageCommand command, CancellationToken cancellationToken);
    Task<PlantingSeasonView> CloseSeasonAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, CloseSeasonCommand command, CancellationToken cancellationToken);
    Task<SeasonHarvestView> GetSeasonHarvestsAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, CancellationToken cancellationToken);
    Task<SeasonHarvestView> AddSeasonHarvestAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, SaveSeasonHarvestCommand command, CancellationToken cancellationToken);
    Task<SeasonHarvestView> UpdateSeasonHarvestAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, Guid batchId, SaveSeasonHarvestCommand command, CancellationToken cancellationToken);
    Task<SeasonHarvestView> DeleteSeasonHarvestAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, Guid batchId, CancellationToken cancellationToken);
    Task<PlantingSeasonView> RecordSeasonYieldAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, RecordSeasonYieldCommand command, CancellationToken cancellationToken);
}
