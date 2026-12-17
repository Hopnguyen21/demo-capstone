using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;

namespace SmartFarm.Application.Features.IoTDeployment;

public static class IoTDeploymentMapping
{
    public static DeploymentRequestView ToView(this DeploymentRequest x) => new(x.Id, x.TenantId, x.FarmId, x.ZoneId, x.PlantingSeasonId, x.OwnerUserId, x.TechnicianUserId, x.Status, ParseParameters(x.RequiredParametersCsv), x.OwnerNotes, x.FailureCode, x.FailureDescription, x.PlanItems.OrderBy(i => i.CreatedAtUtc).Select(i => new PlanItemView(i.Id, i.DeviceModelDefinitionId, i.DeviceModelDefinition.Name, i.DeviceModelDefinition.DeviceType, i.Quantity, i.InstallationNotes)).ToList(), x.Surveys.OrderBy(s => s.CreatedAtUtc).Select(s => new SurveyView(s.Id, s.TechnicianUserId, s.IsFeasible, s.SiteConditions, s.Notes, s.CreatedAtUtc)).ToList(), x.Decisions.OrderBy(d => d.CreatedAtUtc).Select(d => new DecisionView(d.Id, d.ActorUserId, d.DecisionType, d.FromStatus, d.ToStatus, d.Notes, d.CreatedAtUtc)).ToList(), x.EstimateItems.OrderBy(i => i.SortOrder).Select(i => new EstimateItemView(i.Id, i.HardwareItemId, i.Code, i.Name, i.Model, i.Role, i.Quantity, i.UnitPrice, i.Quantity * i.UnitPrice, i.Notes)).ToList(), ContextOf(x), x.EstimateSnapshotJson);
    public static GatewayView ToView(this Gateway x) => new(x.Id, x.FarmId, x.DeploymentRequestId, x.MacAddress, x.GatewaySerial, x.FrequencyBand, x.FirmwareVersion, x.MqttClientId, x.Status, x.LastSeenAtUtc, x.Devices.Count(d => d.Status != DeviceStatus.Decommissioned), x.TelemetryIntervalSec, x.SamplesPerInterval, x.InstallationLocation, ParseIds(x.ConfiguredNodeIdsCsv), x.ConfiguredAtUtc, x.ConfigVersion, x.PollingIntervalSeconds, x.HeartbeatIntervalSeconds, x.ResponseTimeoutMs, x.RetryCount, x.ConfigSyncStatus, x.Farm?.Name, x.DeploymentRequest?.ZoneId);
    public static DeviceView ToView(this Device x)
    {
        var test = x.ConnectionTests.OrderByDescending(t => t.ObservedAtUtc).FirstOrDefault();
        return new(x.Id, x.FarmId, x.GatewayId, x.DeploymentRequestId, x.ZoneId, x.DeviceModelDefinitionId, x.HardwareAddress, x.DeviceType, x.Status, x.InstallationNotes, x.Sensors.Select(s => s.SensorType).ToList(), x.Actuators.Select(a => a.ActuatorType).ToList(), test is null ? null : new(test.Id, test.Succeeded, test.Rssi, test.Snr, test.RoundTripLatencyMs, test.ObservedAtUtc, test.ErrorCode, test.ErrorMessage), x.LastSeenAtUtc, x.HeartbeatIntervalSeconds, x.GpsLatitude, x.GpsLongitude, x.HardwareItemId, x.LoRaAddress,
            x.Sensors.OrderBy(s => s.Id).Select(s => new DeviceSensorConfigurationView(s.Id, s.SensorType, s.Pin, s.Model, s.Interface, s.Unit, s.MinValue, s.MaxValue, s.SamplingIntervalSec)).ToList(),
            x.Actuators.OrderBy(a => a.RelayChannel).Select(a => new DeviceActuatorConfigurationView(a.Id, a.ActuatorType, a.RelayChannel, a.RatedPowerWatt, a.FlowRateLitersPerMinute, a.MaxDurationMinutes)).ToList());
    }
    /// <summary>Null-safe: chỉ dựng ngữ cảnh khi đủ dữ liệu liên quan đã được nạp (Farm, Zone → Field, PlantingSeason).</summary>
    private static DeploymentContextView? ContextOf(DeploymentRequest x) =>
        x.Farm is null || x.Zone?.Field is null || x.PlantingSeason is null
            ? null
            : new DeploymentContextView(x.Farm.Name, x.Farm.LocationText, x.Zone.Field.Name, x.Zone.Field.SoilType, x.Zone.Name, x.Zone.ZoneType, x.Zone.AreaM2, x.PlantingSeason.Crop?.Name, x.PlantingSeason.Variety?.Name, x.PlantingSeason.Name, x.PlantingSeason.Status.ToString(), x.PlantingSeason.StartDate, x.PlantingSeason.ExpectedEndDate);
    private static IReadOnlyList<EnvironmentalParameterCode> ParseParameters(string csv) => csv
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(ParseParameter)
        .Distinct()
        .ToList();

    private static EnvironmentalParameterCode ParseParameter(string value)
    {
        // Older deployment requests stored pH as "SoilPh"; the current enum
        // represents that measurement as "Ph". Keep those saved requests readable.
        if (value.Equals("SoilPh", StringComparison.OrdinalIgnoreCase)) return EnvironmentalParameterCode.Ph;
        if (Enum.TryParse<EnvironmentalParameterCode>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)) return parsed;
        throw new ArgumentException($"Unknown environmental parameter '{value}'.", nameof(value));
    }
    private static IReadOnlyList<Guid> ParseIds(string csv) => csv.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(x => Guid.TryParse(x, out _)).Select(Guid.Parse).ToList();
}
