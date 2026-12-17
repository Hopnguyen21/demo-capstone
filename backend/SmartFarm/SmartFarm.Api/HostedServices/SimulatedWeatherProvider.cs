using SmartFarm.Application.Common.Interfaces;
using SmartFarm.Application.Features.Ai;

namespace SmartFarm.Api.HostedServices;

internal sealed class SimulatedWeatherProvider(decimal rainProbability, TimeProvider clock) : IAiWeatherProvider
{
    public Task<AiWeatherResult> GetAsync(Guid farmId, Guid zoneId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new AiWeatherResult(
            true, "Dự báo mô phỏng local", rainProbability, 27m, clock.GetUtcNow().UtcDateTime, null));
    }
}
