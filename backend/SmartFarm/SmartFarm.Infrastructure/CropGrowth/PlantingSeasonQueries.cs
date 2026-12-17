using Microsoft.EntityFrameworkCore;
using SmartFarm.Application.Features.CropGrowth;
using SmartFarm.Domain.Entities;

namespace SmartFarm.Infrastructure.CropGrowth;

public static class PlantingSeasonQueries
{
    public static async Task<IReadOnlyList<PlantingSeasonView>> ReadViewsAsync(
        this IQueryable<PlantingSeason> seasons, CancellationToken cancellationToken)
    {
        var views = await seasons.AsNoTracking().AsSplitQuery()
            .OrderByDescending(x => x.StartDate)
            .Select(CropGrowthMapping.PlantingSeasonProjection)
            .ToListAsync(cancellationToken);
        return views.Select(view => view.OrderRequirements()).ToList();
    }
}
