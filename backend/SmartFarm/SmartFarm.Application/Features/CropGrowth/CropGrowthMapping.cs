using System.Linq.Expressions;
using SmartFarm.Domain.Entities;

namespace SmartFarm.Application.Features.CropGrowth;

public static class CropGrowthMapping
{
    public static CropView ToView(this Crop x) => new(
        x.Id, x.Name, x.ScientificName, x.Description, x.IsSystemDefined, x.TenantId,
        x.Category, x.GrowthCycleDays,
        x.OptimalTemperatureMin, x.OptimalTemperatureMax,
        x.OptimalSoilMoistureMin, x.OptimalSoilMoistureMax,
        x.OptimalPhMin, x.OptimalPhMax,
        x.OptimalEcMin, x.OptimalEcMax,
        x.OptimalLux, x.CalendarIrrigationPlan
    );

    public static VarietyView ToView(this CropVariety x) => new(x.Id, x.CropId, x.Name, x.Description, x.IsSystemDefined, x.TenantId);
    public static RequirementView ToView(this EnvironmentalRequirement x) => new(x.ParameterCode, x.MinValue, x.MaxValue, x.TargetValue, x.Unit);
    public static RequirementView ToView(this SeasonAppliedRequirement x) => new(x.ParameterCode, x.MinValue, x.MaxValue, x.TargetValue, x.Unit);
    public static GrowthStageView ToView(this GrowthStage x) => new(x.Id, x.Name, x.StageOrder, x.DurationDays, x.Requirements.OrderBy(r => r.ParameterCode).Select(r => r.ToView()).ToList(), x.Description, x.FertilizerAction, x.IpmAction);
    public static GrowthProfileView ToView(this GrowthProfile x) => new(x.Id, x.CropId, x.Crop?.Name ?? "Cây trồng", x.VarietyId, x.Variety?.Name, x.Name, x.Description, x.IsDefault, x.IsSystemDefined, x.TenantId, x.SourceProfileId, x.Stages.OrderBy(s => s.StageOrder).Select(s => s.ToView()).ToList());
    public static Expression<Func<PlantingSeason, PlantingSeasonView>> PlantingSeasonProjection { get; } =
        x => new PlantingSeasonView(
            x.Id, x.ZoneId, x.CropId, x.Crop.Name, x.VarietyId, x.Variety == null ? null : x.Variety.Name,
            x.GrowthProfileId, x.GrowthProfile.Name, x.CurrentGrowthStageId, x.CurrentGrowthStage.Name,
            x.Name, x.StartDate, x.ExpectedEndDate, x.ActualEndDate, x.ActualYieldKg, x.Status,
            x.AppliedRequirements
                .Select(r => new RequirementView(r.ParameterCode, r.MinValue, r.MaxValue, r.TargetValue, r.Unit)).ToList(),
            x.StageTransitions.OrderBy(t => t.CreatedAtUtc)
                .Select(t => new StageTransitionView(t.Id, t.PreviousGrowthStageId, t.CurrentGrowthStageId, t.CreatedAtUtc, t.Notes)).ToList(),
            x.FarmingSeasonId, x.FarmingSeason == null ? null : x.FarmingSeason.Name);

    private static readonly Func<PlantingSeason, PlantingSeasonView> MapPlantingSeason = PlantingSeasonProjection.Compile();

    // The API orders by enum value. PostgreSQL stores ParameterCode as text.
    public static PlantingSeasonView OrderRequirements(this PlantingSeasonView season) =>
        season with { AppliedRequirements = season.AppliedRequirements.OrderBy(r => r.ParameterCode).ToList() };

    public static PlantingSeasonView ToView(this PlantingSeason season) => MapPlantingSeason(season).OrderRequirements();
}
