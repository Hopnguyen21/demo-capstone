using SmartFarm.Domain.Enums;

namespace SmartFarm.Infrastructure.TelemetryAlerts;

public sealed class TelemetryReadOptions
{
    public bool AllowSimulation { get; set; }
    public Func<Guid, EnvironmentalParameterCode, bool>? SendsSimulatedParameter { get; set; }
}
