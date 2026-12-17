using System.Threading.Channels;
using System.Collections.Concurrent;
using SmartFarm.Domain.Enums;

namespace SmartFarm.Api.HostedServices;

public sealed class SimulationMonitorState(IConfiguration configuration)
{
    public static readonly Guid DemoSoilRuleId = new("cf400000-0000-4000-8000-000000000008");
    public static readonly Guid DemoGatewayId = new("cf400000-0000-4000-8000-000000000001");
    public static readonly Guid DemoDeviceId = new("cf400000-0000-4000-8000-000000000002");
    public const string DemoMqttClientId = "cf4-sim-c3-gateway";
    public const string MqttGatewaySetting = "SimulatedIot:UseMqttGateway";
    public const string DemoTelemetryPrefix = "CF4-SIM-C3-";
    public const string TelemetryPrefix = "sim-";
    public const string TestTelemetryPrefix = TelemetryPrefix + "test-";
    internal static readonly EnvironmentalParameterCode[] SelectableParameters =
    [
        EnvironmentalParameterCode.SoilMoisture, EnvironmentalParameterCode.Temperature,
        EnvironmentalParameterCode.AirHumidity, EnvironmentalParameterCode.LightIntensity,
        EnvironmentalParameterCode.Ph, EnvironmentalParameterCode.Ec
    ];
    private readonly ConcurrentDictionary<(Guid Zone, EnvironmentalParameterCode Parameter), byte> disabledParameters = new();
    private readonly ConcurrentDictionary<Guid, byte> disconnectedNodes = new();
    internal SemaphoreSlim NodeSignalGate { get; } = new(1);

    public bool IsNodeDisconnected(Guid deviceId) => disconnectedNodes.ContainsKey(deviceId);

    public void SetNodeSignal(Guid deviceId, bool enabled)
    {
        if (enabled) disconnectedNodes.TryRemove(deviceId, out _);
        else disconnectedNodes.TryAdd(deviceId, 0);
        wake.Writer.TryWrite(true);
        NotifyChanged();
    }

    public bool SendsParameter(Guid zoneId, EnvironmentalParameterCode parameter) =>
        !disabledParameters.ContainsKey((zoneId, parameter));

    public void SetParameter(Guid zoneId, EnvironmentalParameterCode parameter, bool enabled)
    {
        if (enabled) disabledParameters.TryRemove((zoneId, parameter), out _);
        else disabledParameters.TryAdd((zoneId, parameter), 0);
        NotifyChanged();
    }

    private readonly Channel<bool> wake = Channel.CreateBounded<bool>(1);
    private readonly object sync = new();
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private SimulationMode requested = new(false, 0);
    private SimulationMode? applied;
    private volatile bool useMqttGateway = configuration.GetValue<bool>(MqttGatewaySetting);
    private volatile bool mqttGatewayReady;
    public Guid InstanceId { get; } = Guid.NewGuid();
    public bool UseMqttGateway => useMqttGateway;
    public bool MqttGatewayReady => mqttGatewayReady;

    public void SetMqttMode(bool enabled)
    {
        useMqttGateway = enabled;
        NotifyChanged();
    }

    public void SetMqttGatewayReady(bool ready)
    {
        mqttGatewayReady = ready;
        NotifyChanged();
    }

    public (SimulationMode Requested, SimulationMode? Applied) ReadMode()
    {
        lock (sync) return (requested, applied);
    }

    public SimulationMode SetAbnormal(bool enabled)
    {
        SimulationMode mode;
        lock (sync)
        {
            if (requested.Enabled == enabled)
                return requested;
            requested = mode = new(enabled, requested.Revision + 1);
        }
        wake.Writer.TryWrite(true);
        NotifyChanged();
        return mode;
    }

    public async Task WaitForCycleAsync(TimeSpan interval, CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(interval);
        try { await wake.Reader.ReadAsync(timeout.Token); }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }
    }

    public Task WaitForChangeAsync()
    {
        lock (sync) return changed.Task;
    }

    public void CycleCompleted(SimulationMode mode)
    {
        lock (sync) applied = mode;
        NotifyChanged();
    }

    public void NotifyChanged()
    {
        lock (sync)
        {
            changed.TrySetResult();
            changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}

public sealed record SimulationMode(bool Enabled, long Revision);
