using Microsoft.EntityFrameworkCore;
using SmartFarm.Api.HostedServices;
using SmartFarm.Application.Features.Control;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;

namespace SmartFarm.Api.Extensions;

public static class SimulationMonitorEndpoints
{
    private const int PageSize = 100;
    private const int CommandPageSize = 50;

    public static void MapSimulationMonitor(this WebApplication app)
    {
        var monitor = app.MapGroup("/api/dev/simulation-monitor")
            .RequireAuthorization(policy => policy.RequireRole("PlatformAdmin"));
        monitor.MapGet("", ReadAsync);
        monitor.MapGet("/events", StreamAsync);
        monitor.MapPut("/test-mode", SetTestMode);
        monitor.MapPut("/mqtt-mode", SetMqttMode);
        monitor.MapPut("/zones/{zoneId:guid}/parameters", SetParameterAsync);
        monitor.MapPut("/zones/{zoneId:guid}/nodes/{deviceId:guid}/signal", SetNodeSignalAsync);
    }

    private static IQueryable<Guid> SimulatedZoneIds(SmartFarmDbContext db) =>
        db.Zones.Where(z => z.ArchivedAtUtc == null &&
            db.ZoneContracts.Any(c => c.ZoneId == z.Id &&
                (c.Status == ZoneContractStatus.Active || c.Status == ZoneContractStatus.ExpiringSoon)) &&
            (db.DeploymentRequests.Any(r => r.ZoneId == z.Id && r.Status == DeploymentRequestStatus.Completed) ||
             db.ServiceRequests.Any(r => r.ZoneId == z.Id &&
                (r.Status == ServiceRequestStatus.WorkCompleted || r.Status == ServiceRequestStatus.Verified ||
                 r.Status == ServiceRequestStatus.Resolved || r.Status == ServiceRequestStatus.Closed))))
        .Select(z => z.Id);

    private static async Task<IResult> SetParameterAsync(Guid zoneId, ParameterRequest request,
        SmartFarmDbContext db, SimulationMonitorState state, CancellationToken ct)
    {
        if (!Enum.TryParse<EnvironmentalParameterCode>(request.Parameter, out var parameter) ||
            !SimulationMonitorState.SelectableParameters.Contains(parameter) ||
            request.Parameter != parameter.ToString())
            return Results.BadRequest(new { message = "Chỉ số mô phỏng không hợp lệ." });
        if (!await SimulatedZoneIds(db).ContainsAsync(zoneId, ct))
            return Results.NotFound(new { message = "Khu vực không thuộc danh sách mô phỏng." });
        state.SetParameter(zoneId, parameter, request.Enabled);
        return Results.Ok(new { request.Parameter, request.Enabled });
    }

    private static IQueryable<Device> SwitchableNodes(SmartFarmDbContext db) =>
        db.Devices.Where(d => (d.DeviceType == DeviceType.SensorNode || d.DeviceType == DeviceType.ActuatorNode) &&
            (d.Status == DeviceStatus.Online || d.Status == DeviceStatus.Offline) &&
            (d.HardwareAddress.StartsWith("SIM-NODE-") || d.HardwareAddress.StartsWith(SimulationMonitorState.DemoTelemetryPrefix)));

    private static async Task<IResult> SetNodeSignalAsync(Guid zoneId, Guid deviceId, NodeSignalRequest request,
        IConfiguration config, SmartFarmDbContext db, SimulationMonitorState state, CancellationToken ct)
    {
        if (!config.GetValue<bool>("SimulatedIot:Enabled"))
            return Results.Conflict(new { message = "Bộ mô phỏng IoT đang tắt." });
        if (request.Enabled is not bool enabled)
            return Results.BadRequest(new { message = "Cần cung cấp trạng thái tín hiệu enabled." });

        await state.NodeSignalGate.WaitAsync(ct);
        try
        {
            var device = await SwitchableNodes(db).FirstOrDefaultAsync(d => d.Id == deviceId &&
                d.ZoneId == zoneId && SimulatedZoneIds(db).Contains(zoneId), ct);
            if (device is null)
                return Results.NotFound(new { message = "Node không thuộc nhóm thiết bị mô phỏng có thể ngắt tín hiệu của Zone này." });

            if (enabled)
            {
                device.Status = DeviceStatus.Online;
                device.LastSeenAtUtc = DateTime.UtcNow;
            }
            else
            {
                device.Status = DeviceStatus.Offline;
            }
            await db.SaveChangesAsync(ct);
            state.SetNodeSignal(deviceId, enabled);
            return Results.Ok(new { deviceId, enabled });
        }
        finally { state.NodeSignalGate.Release(); }
    }

    private static IResult SetMqttMode(
        TestModeRequest request, IConfiguration config, SimulationMonitorState state, MqttBrokerHost broker)
    {
        if (!config.GetValue<bool>("SimulatedIot:Enabled"))
            return Results.Conflict(new { message = "Bộ mô phỏng IoT đang tắt." });
        if (request.Enabled && (!state.MqttGatewayReady || !broker.IsConnected(SimulationMonitorState.DemoMqttClientId)))
            return Results.Conflict(new { message = "Gateway MQTT demo chưa kết nối với broker." });
        state.SetMqttMode(request.Enabled);
        return Results.Ok(new { mqttGatewayEnabled = state.UseMqttGateway });
    }

    private static async Task<IResult> SetTestMode(
        TestModeRequest request, IConfiguration config, SimulationMonitorState state,
        SmartFarmDbContext db, CancellationToken ct)
    {
        if (!config.GetValue<bool>("SimulatedIot:Enabled"))
            return Results.Conflict(new { message = "Bộ mô phỏng IoT đang tắt." });
        if (request.Enabled && !await (
            from device in db.Devices
            join season in db.PlantingSeasons on device.ZoneId equals season.ZoneId
            join requirement in db.EnvironmentalRequirements on season.CurrentGrowthStageId equals requirement.GrowthStageId
            where device.Id == SimulationMonitorState.DemoDeviceId &&
                  device.GatewayId == SimulationMonitorState.DemoGatewayId &&
                  device.Status != DeviceStatus.Decommissioned &&
                  season.Status == PlantingSeasonStatus.InProgress &&
                  requirement.ParameterCode == EnvironmentalParameterCode.SoilMoisture &&
                  requirement.MinValue > 0
            select device.Id).AnyAsync(ct))
            return Results.Conflict(new { message = "Lô C3 cần node demo và vụ đang có ngưỡng độ ẩm đất để chạy test." });

        var requested = state.SetAbnormal(request.Enabled);
        return Results.Accepted(value: new
        {
            monitorInstance = state.InstanceId, testMode = requested.Enabled, testModeRevision = requested.Revision
        });
    }

    private static async Task StreamAsync(HttpContext http, SimulationMonitorState state, CancellationToken ct)
    {
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-store";
        while (!ct.IsCancellationRequested)
        {
            var changed = state.WaitForChangeAsync();
            await http.Response.WriteAsync("data: refresh\n\n", ct);
            await http.Response.Body.FlushAsync(ct);
            try { await changed.WaitAsync(TimeSpan.FromSeconds(5), ct); }
            catch (TimeoutException) { }
        }
    }

    private static async Task<IResult> ReadAsync(
        SmartFarmDbContext db, IConfiguration configuration, HttpContext http, SimulationMonitorState state,
        MqttBrokerHost broker,
        int page = 1, int commandPage = 1, Guid? zoneId = null, CancellationToken ct = default)
    {
        if (page is < 1 or > int.MaxValue / PageSize ||
            commandPage is < 1 or > int.MaxValue / CommandPageSize)
            return Results.BadRequest(new { message = "Số trang không hợp lệ." });

        http.Response.Headers.CacheControl = "no-store";
        var modeAtStart = state.ReadMode();
        var demoZoneId = await db.Devices.Where(d => d.Id == SimulationMonitorState.DemoDeviceId)
            .Select(d => d.ZoneId).SingleOrDefaultAsync(ct);
        var zones = await db.Zones.Where(z => SimulatedZoneIds(db).Contains(z.Id))
            .OrderBy(z => z.Name).ThenBy(z => z.Id)
            .Select(z => new { z.Id, z.Name }).ToListAsync(ct);
        if (zoneId.HasValue && !zones.Any(z => z.Id == zoneId))
            return Results.NotFound(new { message = "Khu vực không thuộc danh sách mô phỏng." });
        var selectedZone = zones.FirstOrDefault(z => z.Id == (zoneId ?? demoZoneId)) ?? zones.FirstOrDefault();
        var selectedZoneId = selectedZone?.Id;
        var selectedParameters = SimulationMonitorState.SelectableParameters.Select(parameter => new
        {
            parameter = parameter.ToString(),
            enabled = selectedZoneId.HasValue && state.SendsParameter(selectedZoneId.Value, parameter)
        }).ToList();
        var allSimulated = db.TelemetryReadings.AsNoTracking().Where(r =>
            r.MessageId.StartsWith(SimulationMonitorState.TelemetryPrefix) ||
            r.MessageId.StartsWith(SimulationMonitorState.DemoTelemetryPrefix));
        var simulated = allSimulated.Where(r => r.ZoneId == selectedZoneId);
        var overallTotal = await allSimulated.CountAsync(ct);
        var total = await simulated.CountAsync(ct);
        var readings = await (
            from reading in simulated
            join device in db.Devices on reading.DeviceId equals device.Id
            join zone in db.Zones on reading.ZoneId equals zone.Id
            join gateway in db.Gateways on reading.GatewayId equals gateway.Id
            orderby reading.CapturedAtUtc descending, reading.Id descending
            select new
            {
                reading.MessageId, reading.CapturedAtUtc, reading.ReceivedAtUtc,
                isTestSample = reading.MessageId.StartsWith(SimulationMonitorState.TestTelemetryPrefix),
                parameter = reading.ParameterCode.ToString(), reading.Value, reading.Unit,
                zone = zone.Name, device = device.HardwareAddress, gateway = gateway.GatewaySerial
            }).Skip((page - 1) * PageSize).Take(PageSize).ToListAsync(ct);

        var devices = await db.Devices.AsNoTracking()
            .Where(d => d.ZoneId == selectedZoneId && selectedZoneId != null &&
                d.Status != DeviceStatus.Decommissioned)
            .OrderBy(d => d.DeviceType).ThenBy(d => d.HardwareAddress)
            .Select(d => new
            {
                d.Id, d.HardwareAddress, deviceType = d.DeviceType.ToString(), status = d.Status.ToString(),
                canSwitchSignal = SwitchableNodes(db).Any(node => node.Id == d.Id),
                d.BatteryLevel, d.Rssi, d.LastSeenAtUtc,
                d.Gateway.GatewaySerial, gatewayStatus = d.Gateway.Status.ToString(),
                gatewayLastSeenUtc = d.Gateway.LastSeenAtUtc,
                lastSimulatedReadingUtc = simulated.Where(r => r.DeviceId == d.Id)
                    .Max(r => (DateTime?)r.CapturedAtUtc)
            }).ToListAsync(ct);

        var relays = await db.DeviceActuators.AsNoTracking()
            .Where(a => a.Device.ZoneId == selectedZoneId && selectedZoneId != null &&
                a.Device.Status != DeviceStatus.Decommissioned)
            .OrderBy(a => a.RelayChannel)
            .Select(a => new
            {
                a.RelayChannel, a.ActuatorType, device = a.Device.HardwareAddress,
                deviceStatus = a.Device.Status.ToString(),
                gatewayStatus = a.Device.Gateway.Status.ToString(),
                gatewayLastSeenUtc = a.Device.Gateway.LastSeenAtUtc
            }).ToListAsync(ct);

        var latestSamples = await simulated
            .GroupBy(r => r.ParameterCode)
            .Select(group => group.OrderByDescending(r => r.CapturedAtUtc)
                .ThenByDescending(r => r.ReceivedAtUtc).ThenByDescending(r => r.Id).First())
            .ToListAsync(ct);
        var requirements = await (
            from season in db.PlantingSeasons.AsNoTracking()
            join requirement in db.EnvironmentalRequirements on season.CurrentGrowthStageId equals requirement.GrowthStageId
            where season.ZoneId == selectedZoneId && season.Status == PlantingSeasonStatus.InProgress
            select requirement).ToDictionaryAsync(r => r.ParameterCode, ct);
        var latestParameters = latestSamples.Select(r =>
        {
            requirements.TryGetValue(r.ParameterCode, out var requirement);
            return new
            {
                parameter = r.ParameterCode.ToString(),
                r.Value, r.Unit, r.CapturedAtUtc, r.ReceivedAtUtc,
                minValue = requirement?.MinValue, maxValue = requirement?.MaxValue,
                rangeUnit = requirement?.Unit,
                isTestSample = r.MessageId.StartsWith(SimulationMonitorState.TestTelemetryPrefix, StringComparison.Ordinal)
            };
        }).ToList();
        var soilRules = await db.AlertRules.AsNoTracking()
            .Where(r => r.ZoneId == selectedZoneId && r.ParameterCode == EnvironmentalParameterCode.SoilMoisture &&
                        r.IsActive && r.ArchivedAtUtc == null)
            .Select(r => new { r.MinThreshold, r.MaxThreshold }).ToListAsync(ct);
        var alerts = await db.Alerts.AsNoTracking().Where(a => a.ZoneId == selectedZoneId)
            .OrderByDescending(a => a.ResolvedAtUtc ?? a.AcknowledgedAtUtc ?? a.CreatedAtUtc)
            .ThenByDescending(a => a.Id).Take(20)
            .Select(a => new
            {
                a.Title, a.ObservedValue, a.Unit, a.MinThreshold, a.MaxThreshold, a.CreatedAtUtc,
                updatedAtUtc = a.ResolvedAtUtc ?? a.AcknowledgedAtUtc ?? a.CreatedAtUtc,
                status = a.Status.ToString()
            }).ToListAsync(ct);

        var zoneCommands = db.ActuatorCommands.AsNoTracking().Where(c => c.ZoneId == selectedZoneId);
        var commandTotal = await zoneCommands.CountAsync(ct);
        var commands = await (
            from command in zoneCommands
            join actuator in db.DeviceActuators on command.ActuatorId equals actuator.Id
            orderby command.QueuedAtUtc descending, command.Id descending
            select new
            {
                command.Id, actuator.RelayChannel, actuator.ActuatorType,
                action = command.Action.ToString(), source = command.TriggerSource.ToString(),
                status = command.Status.ToString(), command.DurationSeconds, command.QueuedAtUtc,
                deliveryPath = command.Events.Where(e => e.EventKind == CommandEventKind.Published && e.Detail != null)
                    .OrderByDescending(e => e.OccurredAtUtc)
                    .Select(e => e.Detail!.StartsWith(CommandDeliveryAudit.MqttPrefix) ? "MQTT"
                        : e.Detail.StartsWith(CommandDeliveryAudit.DirectSimulationPrefix) ? "DIRECT_SIMULATION" : null)
                    .FirstOrDefault(),
                command.SentAtUtc, command.AcknowledgedAtUtc, command.ExecutionEndsAtUtc,
                command.ObservedState, command.ErrorCode, command.ErrorMessage,
                events = command.Events.OrderBy(e => e.OccurredAtUtc).Select(e => new
                {
                    kind = e.EventKind.ToString(), status = e.Status.ToString(),
                    e.OccurredAtUtc, e.Detail, e.ObservedState
                }).ToList()
            }).Skip((commandPage - 1) * CommandPageSize).Take(CommandPageSize).ToListAsync(ct);

        var mode = state.ReadMode();
        return Results.Ok(new
        {
            enabled = configuration.GetValue<bool>("SimulatedIot:Enabled"),
            mqttGatewayEnabled = state.UseMqttGateway,
            mqttGatewayConnected = state.MqttGatewayReady && broker.IsConnected(SimulationMonitorState.DemoMqttClientId),
            monitorInstance = state.InstanceId,
            zones, selectedZone, selectedParameters, demoZoneId,
            testMode = mode.Requested.Enabled, testModeRevision = mode.Requested.Revision,
            appliedTestMode = mode.Applied?.Enabled, appliedTestModeRevision = mode.Applied?.Revision,
            modePending = mode != modeAtStart || mode.Requested != mode.Applied,
            intervalSeconds = Math.Max(10, configuration.GetValue("SimulatedIot:IntervalSeconds", 90)),
            serverTimeUtc = DateTime.UtcNow, page, pageSize = PageSize, total, overallTotal,
            commandPage, commandPageSize = CommandPageSize, commandTotal,
            readings, devices, relays, commands, soilRules, alerts, latestParameters,
            latestSoil = latestParameters.FirstOrDefault(r => r.parameter == nameof(EnvironmentalParameterCode.SoilMoisture))
        });
    }

    private sealed record TestModeRequest(bool Enabled);
    private sealed record NodeSignalRequest(bool? Enabled);
    private sealed record ParameterRequest(string Parameter, bool Enabled);
}
