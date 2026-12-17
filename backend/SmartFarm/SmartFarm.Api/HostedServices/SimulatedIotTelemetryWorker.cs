using Microsoft.EntityFrameworkCore;
using SmartFarm.Application.Common.Interfaces;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;

namespace SmartFarm.Api.HostedServices;

/// <summary>
/// Generates synthetic sensor telemetry for local development demonstrations only.
/// This worker is disabled outside the Development host environment and requires
/// SimulatedIot:Enabled=true. Generated readings are not measurements from hardware.
/// </summary>
public sealed class SimulatedIotTelemetryWorker(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    IHostEnvironment hostEnvironment,
    SimulationMonitorState monitor,
    ILogger<SimulatedIotTelemetryWorker> logger) : BackgroundService
{
    private static readonly Random Rnd = new();
    private static int _cycleCount = 0;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!hostEnvironment.IsDevelopment())
        {
            logger.LogInformation("Simulated IoT Telemetry Worker is disabled outside Development.");
            return;
        }

        var isEnabled = configuration.GetValue<bool>("SimulatedIot:Enabled", false);
        if (!isEnabled)
        {
            logger.LogInformation("Simulated IoT Telemetry Worker is disabled via configuration (SimulatedIot:Enabled = false).");
            return;
        }

        var intervalSeconds = configuration.GetValue<int>("SimulatedIot:IntervalSeconds", 90);
        if (intervalSeconds < 10) intervalSeconds = 10;

        logger.LogInformation("Simulated IoT Telemetry Worker started (Interval: {Interval} seconds).", intervalSeconds);

        // Chờ 5 giây ban đầu sau khi app khởi động để database migration hoàn tất
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        // Định kỳ sinh dữ liệu ngẫu nhiên theo cấu hình
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var mode = monitor.ReadMode().Requested;
                await monitor.NodeSignalGate.WaitAsync(stoppingToken);
                try
                {
                    await GenerateRandomTelemetryAsync(mode.Enabled, intervalSeconds, stoppingToken);
                }
                finally
                {
                    monitor.NodeSignalGate.Release();
                }
                monitor.CycleCompleted(mode);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error occurred during IoT simulation telemetry cycle.");
            }

            try
            {
                await monitor.WaitForCycleAsync(TimeSpan.FromSeconds(intervalSeconds), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        logger.LogInformation("Simulated IoT Telemetry Worker stopped.");
    }

    private async Task GenerateRandomTelemetryAsync(bool abnormal, int intervalSeconds, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var now = DateTime.UtcNow;
        var readingsToAdd = new List<TelemetryReading>();

        // Tìm tất cả các Zone đang có trong hệ thống kèm thông tin Farm
        var zones = await db.Zones
            .AsNoTracking()
            .Include(z => z.Field)
            .ThenInclude(f => f.Farm)
            .Where(z => z.ArchivedAtUtc == null)
            .ToListAsync(ct);

        if (zones.Count == 0)
        {
            // Nếu chưa có zone nào, bỏ qua chu kỳ này
            return;
        }

        _cycleCount++;
        var faultSimulationConfig = configuration.GetValue<bool>("SimulatedIot:EnableFaultSimulation", false);
        // Cứ mỗi 5 chu kỳ nếu bật EnableFaultSimulation thì mới giả lập sự cố
        var isFaultCycle = faultSimulationConfig && ((_cycleCount % 5 == 0) || (_cycleCount % 5 == 1 && _cycleCount > 1));

        if (isFaultCycle)
        {
            logger.LogWarning(">>> [FAULT SIMULATION] Cycle {Cycle}: Simulating sensor hardware faults and threshold breaches for alert testing.", _cycleCount);
        }

        var demoActuator = await db.Devices.AsNoTracking()
            .Where(d => d.Id == SimulationMonitorState.DemoDeviceId &&
                        d.DeviceType == DeviceType.ActuatorNode &&
                        d.Status != DeviceStatus.Decommissioned &&
                        d.GatewayId == SimulationMonitorState.DemoGatewayId)
            .Select(d => new { d.ZoneId, d.GatewayId })
            .SingleOrDefaultAsync(ct);

        var activeRequirements = await (
            from season in db.PlantingSeasons.AsNoTracking()
            join requirement in db.EnvironmentalRequirements.AsNoTracking()
                on season.CurrentGrowthStageId equals requirement.GrowthStageId
            where season.Status == PlantingSeasonStatus.InProgress
            select new { season.ZoneId, Requirement = requirement }).ToListAsync(ct);
        var requirementsByZone = activeRequirements.ToLookup(row => row.ZoneId, row => row.Requirement);
        var demoSoilRequirement = demoActuator?.ZoneId is Guid demoRequirementZoneId
            ? requirementsByZone[demoRequirementZoneId].FirstOrDefault(r =>
                r.ParameterCode == EnvironmentalParameterCode.SoilMoisture)
            : null;

        var demoSoilRules = demoActuator is null ? [] : await db.AlertRules
            .Where(r => r.ZoneId == demoActuator.ZoneId && r.ParameterCode == EnvironmentalParameterCode.SoilMoisture &&
                        (r.ArchivedAtUtc == null || r.Id == SimulationMonitorState.DemoSoilRuleId))
            .OrderBy(r => r.Id).ToListAsync(ct);
        var temporaryRule = demoSoilRules.FirstOrDefault(r => r.Id == SimulationMonitorState.DemoSoilRuleId);
        var demoSoilRule = demoSoilRules.FirstOrDefault(r => r.IsActive && r.ArchivedAtUtc == null &&
            r.Id != SimulationMonitorState.DemoSoilRuleId);
        if (abnormal && demoSoilRule is null &&
            !demoSoilRules.Any(r => r.Id != SimulationMonitorState.DemoSoilRuleId && r.ArchivedAtUtc == null) &&
            demoActuator?.ZoneId is Guid demoZoneId &&
            demoSoilRequirement is not null)
        {
            var occupied = demoSoilRules.Where(r => r != temporaryRule && r.ArchivedAtUtc == null)
                .Select(r => r.Severity).ToHashSet();
            var severity = new[] { AlertSeverity.Warning, AlertSeverity.Info, AlertSeverity.Critical }
                .Where(s => !occupied.Contains(s)).Select(s => (AlertSeverity?)s).FirstOrDefault();
            if (severity.HasValue)
            {
                if (temporaryRule is null)
                {
                    temporaryRule = new AlertRule
                    {
                        Id = SimulationMonitorState.DemoSoilRuleId, ZoneId = demoZoneId,
                        ParameterCode = EnvironmentalParameterCode.SoilMoisture, IsSystemGenerated = true
                    };
                    db.AlertRules.Add(temporaryRule);
                }
                temporaryRule.GrowthStageId = demoSoilRequirement.GrowthStageId;
                temporaryRule.MinThreshold = demoSoilRequirement.MinValue;
                temporaryRule.MaxThreshold = demoSoilRequirement.MaxValue;
                temporaryRule.Severity = severity.Value;
                temporaryRule.IsActive = true;
                temporaryRule.ArchivedAtUtc = null;
                await db.SaveChangesAsync(ct);
            }
        }
        demoSoilRule ??= temporaryRule is { IsActive: true, ArchivedAtUtc: null } ? temporaryRule : null;

        foreach (var zone in zones)
        {
            var farm = zone.Field?.Farm;
            if (farm == null) continue;

            // Chỉ mô phỏng thiết bị & sinh số liệu cho Zone đã có hợp đồng hiệu lực VÀ đã hoàn tất yêu cầu kỹ thuật/triển khai.
            var hasActiveContract = await db.ZoneContracts.AsNoTracking().AnyAsync(
                c => c.ZoneId == zone.Id &&
                     (c.Status == ZoneContractStatus.Active || c.Status == ZoneContractStatus.ExpiringSoon),
                ct);
            var hasCompletedWorkflow = await db.DeploymentRequests.AsNoTracking().AnyAsync(
                r => r.ZoneId == zone.Id && r.Status == DeploymentRequestStatus.Completed,
                ct) || await db.ServiceRequests.AsNoTracking().AnyAsync(
                s => s.ZoneId == zone.Id &&
                     (s.Status == ServiceRequestStatus.WorkCompleted ||
                      s.Status == ServiceRequestStatus.Verified ||
                      s.Status == ServiceRequestStatus.Resolved ||
                      s.Status == ServiceRequestStatus.Closed),
                ct);
            if (!hasActiveContract || !hasCompletedWorkflow) continue;

            var simulatedSensors = db.Devices.Where(d => d.FarmId == farm.Id &&
                d.DeviceType == DeviceType.SensorNode && d.Status != DeviceStatus.Decommissioned &&
                (d.HardwareAddress.StartsWith("SIM-NODE-") ||
                 d.HardwareAddress.StartsWith(SimulationMonitorState.DemoTelemetryPrefix)));
            var device = await simulatedSensors.FirstOrDefaultAsync(d => d.ZoneId == zone.Id, ct);

            // Chỉ dùng gateway của đúng farm; không gán chéo thiết bị giữa các farm/tenant.
            var gateway = await db.Gateways.FirstOrDefaultAsync(g =>
                g.FarmId == farm.Id && (demoActuator == null || g.Id != demoActuator.GatewayId), ct);

            // Only simulated nodes in eligible zones may publish synthetic telemetry.
            var allowAutoCreate = configuration.GetValue<bool>("SimulatedIot:AutoCreateDevices", false);
            if (!allowAutoCreate && (device == null || gateway == null))
            {
                continue;
            }

            // Nếu Zone chưa có device, kiểm tra xem farm có device sensor nào sẵn có để gán vào zone hoặc tạo mới
            if (device == null && gateway?.DeploymentRequestId is Guid deploymentRequestId)
            {
                // Kiểm tra xem farm có device unassigned nào không
                device = await simulatedSensors.FirstOrDefaultAsync(d => d.ZoneId == null, ct);
                if (device != null)
                {
                    device.ZoneId = zone.Id;
                    device.Status = DeviceStatus.Online;
                    await db.SaveChangesAsync(ct);
                }
                else
                {
                    // Tạo một virtual IoT device gắn vào zone
                    var simHw = $"SIM-NODE-{zone.Id.ToString()[..8].ToUpperInvariant()}";
                    var existingDev = await db.Devices.FirstOrDefaultAsync(d => d.HardwareAddress == simHw, ct);
                    if (existingDev != null)
                    {
                        device = existingDev;
                    }
                    else
                    {
                        device = new Device
                        {
                            Id = Guid.NewGuid(),
                            FarmId = farm.Id,
                            GatewayId = gateway.Id,
                            DeploymentRequestId = deploymentRequestId,
                            ZoneId = zone.Id,
                            HardwareAddress = simHw,
                            DeviceType = DeviceType.SensorNode,
                            Status = DeviceStatus.Online,
                            InstallationNotes = "Auto-provisioned virtual IoT telemetry simulator node.",
                            CreatedAtUtc = now
                        };
                        db.Devices.Add(device);
                        try
                        {
                            await db.SaveChangesAsync(ct);
                        }
                        catch (DbUpdateException)
                        {
                            db.Entry(device).State = EntityState.Detached;
                            device = await simulatedSensors.FirstOrDefaultAsync(d => d.ZoneId == zone.Id, ct);
                        }
                    }
                }
            }
            else if (device == null && gateway == null)
            {
                // Tìm bất kỳ deployment request nào của farm hoặc zone
                var deployReq = await db.DeploymentRequests.FirstOrDefaultAsync(dr => dr.FarmId == farm.Id, ct);
                if (deployReq != null)
                {
                    var gwId = Guid.NewGuid();
                    var devId = Guid.NewGuid();
                    gateway = new Gateway
                    {
                        Id = gwId,
                        FarmId = farm.Id,
                        DeploymentRequestId = deployReq.Id,
                        MacAddress = $"SIM-GW-{gwId.ToString()[..8].ToUpperInvariant()}",
                        GatewaySerial = $"SIM-GW-SN-{gwId.ToString()[..8].ToUpperInvariant()}",
                        FrequencyBand = "AS923",
                        FirmwareVersion = "v2.0.0-sim",
                        MqttClientId = $"sim-gw-{gwId:N}",
                        ClientCertificateFingerprint = new string('F', 64),
                        Status = GatewayStatus.Online,
                        LastSeenAtUtc = now,
                        CreatedAtUtc = now
                    };
                    device = new Device
                    {
                        Id = devId,
                        FarmId = farm.Id,
                        GatewayId = gwId,
                        DeploymentRequestId = deployReq.Id,
                        ZoneId = zone.Id,
                        HardwareAddress = $"SIM-NODE-{zone.Id.ToString()[..8].ToUpperInvariant()}",
                        DeviceType = DeviceType.SensorNode,
                        Status = DeviceStatus.Online,
                        InstallationNotes = "Auto-provisioned virtual IoT telemetry simulator node.",
                        CreatedAtUtc = now
                    };
                    db.Gateways.Add(gateway);
                    db.Devices.Add(device);
                    await db.SaveChangesAsync(ct);
                }
            }

            if (device == null || gateway == null)
            {
                // Không thể tìm hoặc tạo thiết bị hợp lệ cho zone này mà không vi phạm FK
                continue;
            }

            var deviceId = device.Id;

            // Nếu đang trong chu kỳ sự cố (Fault cycle):
            // 1. Giả lập lỗi phần cứng cảm biến (Device Status -> MaintenanceRequired)
            // 2. Tạo giá trị vi phạm ngưỡng môi trường (độ ẩm đất < 35%, nhiệt độ > 42°C, pH < 4.5)
            // Khi hết chu kỳ lỗi, khôi phục trạng thái thiết bị về Online
            if (isFaultCycle)
            {
                if (device.Status != DeviceStatus.MaintenanceRequired)
                {
                    device.Status = DeviceStatus.MaintenanceRequired;
                    await db.SaveChangesAsync(ct);

                    // Gửi thông báo sự cố thiết bị đến Chủ nông trại (Owner) và Nông dân (Farmer phụ trách)
                    try
                    {
                        var notifSvc = scope.ServiceProvider.GetRequiredService<INotificationService>();
                        var recipients = await db.AppUsers.AsNoTracking()
                            .Where(u => u.TenantId == farm.TenantId && (
                                u.Role == UserRole.FarmOwner ||
                                (u.Role == UserRole.Farmer && u.ZoneAccesses.Any(za => za.ZoneId == zone.Id))
                            ))
                            .Select(u => new { u.Id, u.Role })
                            .ToListAsync(ct);

                        foreach (var target in recipients)
                        {
                            var baseUrl = target.Role == UserRole.Farmer ? "/farmer/alerts" : "/owner/alerts";
                            var targetUrl = $"{baseUrl}?zoneId={zone.Id}";
                            await notifSvc.CreateNotificationAsync(new(
                                UserId: target.Id,
                                TenantId: farm.TenantId,
                                Title: $"[SỰ CỐ THIẾT BỊ] Cảm biến tại {zone.Name} gặp trục trặc",
                                Message: $"Node cảm biến tại {zone.Name} gửi tín hiệu bất thường liên tiếp. Trạng thái chuyển sang Cần bảo trì.",
                                Type: NotificationType.Alert,
                                Severity: AlertSeverity.Critical,
                                TargetUrl: targetUrl,
                                ReferenceId: device.Id.ToString(),
                                SuppressIfUnread: true
                            ), ct);
                        }
                        logger.LogWarning("Dispatched Device Fault alert for node {Dev} in zone {Zone}.", device.HardwareAddress, zone.Name);
                    }
                    catch (Exception exNotif)
                    {
                        logger.LogError(exNotif, "Failed to send device fault notification.");
                    }
                }
            }
            else
            {
                if (device.Status == DeviceStatus.MaintenanceRequired)
                {
                    device.Status = DeviceStatus.Online;
                    await db.SaveChangesAsync(ct);
                }
            }

            decimal temp, soilMoisture, airHumidity, light, ph, ec;

            if (isFaultCycle)
            {
                temp = Math.Round((decimal)(38.0 + Rnd.NextDouble() * 6.5), 1);          // Nhiệt độ quá cao (38 - 44.5 °C)
                soilMoisture = Math.Round((decimal)(20.0 + Rnd.NextDouble() * 14.0), 1);   // Độ ẩm đất tụt khô cằn (20 - 34 %)
                airHumidity = Math.Round((decimal)(35.0 + Rnd.NextDouble() * 12.0), 1);    // Độ ẩm không khí khô khốc (35 - 47 %)
                light = Math.Round((decimal)(55000 + Rnd.Next(0, 20000)), 0);             // Ánh sáng gắt (> 55,000 Lux)
                ph = Math.Round((decimal)(4.0 + Rnd.NextDouble() * 0.8), 2);              // Đất bị chua / axit hóa (4.0 - 4.8 pH)
                ec = Math.Round((decimal)(3.2 + Rnd.NextDouble() * 1.0), 2);              // Độc tố phân bón / cháy rễ (3.2 - 4.2 mS/cm)
            }
            else
            {
                temp = SimulateWithinRange(zone.Id, EnvironmentalParameterCode.Temperature, now, 27.5m, 24m, 31m, 1);
                soilMoisture = SimulateWithinRange(zone.Id, EnvironmentalParameterCode.SoilMoisture, now, 68m, 62m, 74m, 1);
                airHumidity = SimulateWithinRange(zone.Id, EnvironmentalParameterCode.AirHumidity, now, 75m, 68m, 82m, 1);
                light = SimulateWithinRange(zone.Id, EnvironmentalParameterCode.LightIntensity, now, 25500m, 18000m, 33000m, 0);
                ph = SimulateWithinRange(zone.Id, EnvironmentalParameterCode.Ph, now, 6.25m, 6m, 6.5m);
                ec = SimulateWithinRange(zone.Id, EnvironmentalParameterCode.Ec, now, 2m, 1.8m, 2.2m);
            }

            var sensorDevices = await simulatedSensors
                .Include(d => d.Sensors)
                .Where(d => d.ZoneId == zone.Id)
                .OrderBy(d => d.HardwareAddress)
                .ToListAsync(ct);

            if (sensorDevices.Count == 0 && device != null)
            {
                sensorDevices.Add(device);
            }

            // Đồng bộ cấu hình cảm biến thực tế trong DB cho từng trạm đo (DeviceSensor)
            foreach (var devItem in sensorDevices)
            {
                await EnsureDeviceSensorsAsync(db, devItem, zone, now, ct);
            }

            var zoneRequirements = requirementsByZone[zone.Id].ToDictionary(r => r.ParameterCode);
            for (var devIdx = 0; devIdx < sensorDevices.Count; devIdx++)
            {
                var curDev = sensorDevices[devIdx];
                if (monitor.IsNodeDisconnected(curDev.Id)) continue;
                var curDevId = curDev.Id;
                var curTemp = temp;
                var curSoil = soilMoisture;
                var curHum = airHumidity;
                var curLight = light;
                var curPh = ph;
                var curEc = ec;

                // Node thứ 2 trở đi lệch dần theo vị trí trên luống (đầu → cuối luống) cộng nhiễu riêng từng node, để các node không báo giá trị trùng hệt nhau.
                if (devIdx > 0 && !isFaultCycle)
                {
                    decimal Jitter(double span) => (decimal)((Rnd.NextDouble() - 0.5) * span);
                    curTemp = Math.Round(temp + 0.8m * devIdx + Jitter(0.6), 1);
                    curSoil = Math.Round(Math.Max(35m, soilMoisture - 8.2m * devIdx + Jitter(2.0)), 1); // Cuối luống khô hơn do áp lực nước tưới nhỏ giọt giảm
                    curHum = Math.Round(Math.Max(40m, airHumidity - 3.2m * devIdx + Jitter(1.6)), 1);
                    curLight = Math.Round(light + 1150m * devIdx + Jitter(600), 0);
                    curEc = Math.Round(ec + 0.12m * devIdx + Jitter(0.06), 2);
                }

                var isDemoZone = demoActuator?.ZoneId == zone.Id;
                if (isDemoZone && demoSoilRequirement is not null)
                {
                    var min = demoSoilRequirement.MinValue;
                    var max = demoSoilRequirement.MaxValue;
                    if (!abnormal && demoSoilRule is not null &&
                        Math.Max(min, demoSoilRule.MinThreshold) <= Math.Min(max, demoSoilRule.MaxThreshold))
                    {
                        min = Math.Max(min, demoSoilRule.MinThreshold);
                        max = Math.Min(max, demoSoilRule.MaxThreshold);
                    }
                    curSoil = abnormal
                        ? Math.Max(0m, Math.Min(min, demoSoilRule?.MinThreshold ?? min) - 15m)
                        : SimulateWithinRange(zone.Id, EnvironmentalParameterCode.SoilMoisture, now, demoSoilRequirement.TargetValue, min, max);
                }

                var prefix = abnormal && isDemoZone
                    ? SimulationMonitorState.TestTelemetryPrefix : SimulationMonitorState.TelemetryPrefix;
                var messageId = $"{prefix}{now.Ticks}-{Rnd.Next(1000, 9999)}-n{devIdx}";
                var configuredParams = GetConfiguredParametersForDevice(curDev, zone).Distinct().ToList();
                var devNow = DateTime.UtcNow.AddMilliseconds(devIdx * 100);

                foreach (var param in configuredParams)
                {
                    if (!monitor.SendsParameter(zone.Id, param)) continue;
                    decimal val;
                    string unit;
                    string codeKey;
                    switch (param)
                    {
                        case EnvironmentalParameterCode.Temperature:
                            val = curTemp; unit = "°C"; codeKey = "temp"; break;
                        case EnvironmentalParameterCode.SoilMoisture:
                            val = curSoil; unit = isDemoZone ? demoSoilRequirement?.Unit ?? "%" : "%";
                            codeKey = "soil"; break;
                        case EnvironmentalParameterCode.AirHumidity:
                            val = curHum; unit = "%"; codeKey = "hum"; break;
                        case EnvironmentalParameterCode.LightIntensity:
                            val = curLight; unit = "Lux"; codeKey = "light"; break;
                        case EnvironmentalParameterCode.Ph:
                            val = curPh; unit = "pH"; codeKey = "ph"; break;
                        case EnvironmentalParameterCode.Ec:
                            val = curEc; unit = "mS/cm"; codeKey = "ec"; break;
                        default:
                            continue;
                    }

                    if (!isFaultCycle && zoneRequirements.TryGetValue(param, out var requirement))
                    {
                        if (!isDemoZone || param != EnvironmentalParameterCode.SoilMoisture || demoSoilRequirement is null)
                            val = SimulateWithinRange(zone.Id, param, now, requirement.TargetValue, requirement.MinValue,
                                requirement.MaxValue, param == EnvironmentalParameterCode.LightIntensity ? 0 : 2);
                        unit = requirement.Unit;
                    }

                    if (readingsToAdd.Any(r => r.DeviceId == curDevId && r.ParameterCode == param && r.CapturedAtUtc == devNow))
                        continue;

                    readingsToAdd.Add(new TelemetryReading
                    {
                        TenantId = farm.TenantId,
                        FarmId = farm.Id,
                        ZoneId = zone.Id,
                        DeviceId = curDevId,
                        GatewayId = curDev.GatewayId,
                        MessageId = $"{messageId}-{codeKey}",
                        ParameterCode = param,
                        Value = val,
                        Unit = unit,
                        CapturedAtUtc = devNow,
                        ReceivedAtUtc = devNow
                    });
                }
            }
        }

        if (readingsToAdd.Count > 0)
        {
            await db.TelemetryReadings.AddRangeAsync(readingsToAdd, ct);
            // Gateway gửi số đo thì được ghi nhận là đang hoạt động.
            var sendingGatewayIds = readingsToAdd.Select(r => r.GatewayId).Distinct().ToList();
            if (demoActuator?.ZoneId is Guid demoGatewayZone && readingsToAdd.Any(r => r.ZoneId == demoGatewayZone) &&
                (!monitor.UseMqttGateway || monitor.MqttGatewayReady))
            {
                sendingGatewayIds.Add(demoActuator.GatewayId);
            }
            foreach (var gateway in await db.Gateways.Where(g => sendingGatewayIds.Contains(g.Id) &&
                (g.Id == SimulationMonitorState.DemoGatewayId || g.MacAddress.StartsWith("SIM-GW-"))).ToListAsync(ct))
            {
                gateway.LastSeenAtUtc = now;
                gateway.Status = GatewayStatus.Online;
                if (gateway.Id == SimulationMonitorState.DemoGatewayId)
                    gateway.TelemetryIntervalSec = Math.Max(gateway.TelemetryIntervalSec, intervalSeconds);
            }

            var sendingDeviceIds = readingsToAdd.Select(r => r.DeviceId).Distinct().ToList();
            if (demoActuator?.ZoneId is Guid demoHeartbeatZone &&
                readingsToAdd.Any(r => r.ZoneId == demoHeartbeatZone) &&
                !monitor.IsNodeDisconnected(SimulationMonitorState.DemoDeviceId) &&
                (!monitor.UseMqttGateway || monitor.MqttGatewayReady))
                sendingDeviceIds.Add(SimulationMonitorState.DemoDeviceId);
            var allZoneDevices = await db.Devices.Where(d => sendingDeviceIds.Contains(d.Id)).ToListAsync(ct);

            var techUser = await db.AppUsers.FirstOrDefaultAsync(u => u.Role == UserRole.PlatformTechnician, ct);
            var techId = techUser?.Id ?? Guid.Parse("20000000-0000-0000-0000-000000000004");
            foreach (var dev in allZoneDevices)
            {
                if (dev.Status != DeviceStatus.MaintenanceRequired && dev.Status != DeviceStatus.Decommissioned && dev.Status != DeviceStatus.Unassigned)
                {
                    dev.Status = DeviceStatus.Online;
                }
                dev.LastSeenAtUtc = now;
                if (dev.DeviceType == DeviceType.SensorNode || dev.Id == SimulationMonitorState.DemoDeviceId)
                    dev.HeartbeatIntervalSeconds = Math.Max(dev.HeartbeatIntervalSeconds ?? 0, intervalSeconds);
                if (!dev.BatteryLevel.HasValue || dev.BatteryLevel.Value <= 0)
                {
                    dev.BatteryLevel = Rnd.Next(88, 99);
                }
                if (!dev.Rssi.HasValue || dev.Rssi.Value == 0)
                {
                    dev.Rssi = -(decimal)Rnd.Next(65, 80);
                }

                if (dev.DeviceType == DeviceType.ActuatorNode && !await db.DeviceConnectionTests.AnyAsync(t => t.DeviceId == dev.Id && t.Succeeded, ct))
                {
                    db.DeviceConnectionTests.Add(new DeviceConnectionTest
                    {
                        DeviceId = dev.Id,
                        DeploymentRequestId = dev.DeploymentRequestId,
                        TechnicianUserId = techId,
                        Succeeded = true,
                        ObservedAtUtc = now
                    });
                }
            }
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Generated {Count} simulated IoT telemetry readings across {Zones} zones.",
                readingsToAdd.Count, readingsToAdd.Select(r => r.ZoneId).Distinct().Count());

        // ══════════════════════════════════════════════════════════════════════════════
        // ĐÁNH GIÁ CẢNH BÁO MÔI TRƯỜNG & THÔNG BÁO CHO OWNER & FARMER
        // ══════════════════════════════════════════════════════════════════════════════
        try
        {
            var notifService = scope.ServiceProvider.GetRequiredService<INotificationService>();

            foreach (var zone in zones)
            {
                var farm = zone.Field?.Farm;
                if (farm == null) continue;

                var currentSeason = await db.PlantingSeasons
                    .Include(s => s.AppliedRequirements)
                    .FirstOrDefaultAsync(ps => ps.ZoneId == zone.Id && ps.Status == PlantingSeasonStatus.InProgress, ct);
                if (currentSeason == null) continue;

                // Evaluate only enabled rules in the active growing stage.
                var zoneRules = await db.AlertRules
                    .Where(r => r.ZoneId == zone.Id && r.GrowthStageId == currentSeason.CurrentGrowthStageId &&
                        r.IsActive && r.ArchivedAtUtc == null)
                    .ToListAsync(ct);

                // Các thông số cần kiểm tra
                var checkConfigs = new (EnvironmentalParameterCode Param, string Label)[]
                {
                    (EnvironmentalParameterCode.SoilMoisture, "Độ ẩm đất"),
                    (EnvironmentalParameterCode.Temperature, "Nhiệt độ không khí"),
                    (EnvironmentalParameterCode.AirHumidity, "Độ ẩm không khí"),
                    (EnvironmentalParameterCode.Ph, "Độ pH"),
                    (EnvironmentalParameterCode.LightIntensity, "Ánh sáng quang hợp"),
                    (EnvironmentalParameterCode.Ec, "Dinh dưỡng EC")
                };

                foreach (var customRule in zoneRules)
                {
                    var cfg = checkConfigs.FirstOrDefault(c => c.Param == customRule.ParameterCode);
                    if (cfg.Label == null) continue;
                    var min = customRule.MinThreshold;
                    var max = customRule.MaxThreshold;
                    var sev = customRule.Severity;

                    var reading = readingsToAdd
                        .Where(r => r.ZoneId == zone.Id && r.ParameterCode == cfg.Param)
                        .OrderByDescending(r => r.CapturedAtUtc)
                        .FirstOrDefault();

                    if (reading == null) continue;

                    var evaluation = await db.AlertRuleEvaluationStates.FindAsync([customRule.Id, reading.DeviceId], ct);
                    if (evaluation == null)
                    {
                        evaluation = new AlertRuleEvaluationState { AlertRuleId = customRule.Id, DeviceId = reading.DeviceId };
                        db.AlertRuleEvaluationStates.Add(evaluation);
                    }
                    if (evaluation.LastMessageId == reading.MessageId) continue;
                    evaluation.LastMessageId = reading.MessageId;
                    var isViolating = reading.Value < min || reading.Value > max;
                    if (!isViolating)
                    {
                        evaluation.ConsecutiveViolationCount = 0;
                        evaluation.LastViolationAtUtc = null;
                        // Nếu chỉ số đã về bình thường, tự động Resolve các cảnh báo cũ đang mở
                        var openAlerts = await db.Alerts
                            .Where(a => a.ZoneId == zone.Id && a.ParameterCode == cfg.Param &&
                                        a.Status != AlertStatus.Resolved &&
                                        a.AlertRuleId == customRule.Id && a.DeviceId == reading.DeviceId)
                            .ToListAsync(ct);
                        foreach (var oa in openAlerts)
                        {
                            oa.Status = AlertStatus.Resolved;
                            oa.ResolvedAtUtc = now;
                            db.AlertHistoryEvents.Add(new AlertHistoryEvent
                            {
                                Id = Guid.NewGuid(),
                                AlertId = oa.Id,
                                EventType = AlertEventType.Resolved,
                                Notes = $"Chỉ số {cfg.Label} đã trở về dải an toàn ({reading.Value}{reading.Unit}).",
                                CreatedAtUtc = now
                            });
                        }
                        if (openAlerts.Count > 0)
                        {
                            try { await db.SaveChangesAsync(ct); }
                            catch (DbUpdateConcurrencyException)
                            {
                                foreach (var oa in openAlerts)
                                {
                                    db.Entry(oa).State = EntityState.Detached;
                                }
                            }
                        }
                        continue;
                    }

                    evaluation.ConsecutiveViolationCount++;
                    evaluation.LastViolationAtUtc = reading.CapturedAtUtc;
                    if (evaluation.ConsecutiveViolationCount < customRule.TriggerAfterViolations ||
                        await db.Alerts.AnyAsync(a => a.AlertRuleId == customRule.Id && a.Status != AlertStatus.Resolved, ct)) continue;

                    var lastAlertAt = await db.Alerts
                        .Where(a => a.AlertRuleId == customRule.Id)
                        .Select(a => (DateTime?)a.CreatedAtUtc)
                        .MaxAsync(ct);
                    if (lastAlertAt?.AddMinutes(customRule.CooldownMinutes) > now) continue;

                    // Xác định mùa vụ và giai đoạn sinh trưởng hợp lệ trước khi tạo cảnh báo
                    var effectiveSeason = currentSeason;
                    if (effectiveSeason == null || effectiveSeason.CurrentGrowthStageId == Guid.Empty)
                    {
                        effectiveSeason = await db.PlantingSeasons.FirstOrDefaultAsync(s => s.ZoneId == zone.Id && s.CurrentGrowthStageId != Guid.Empty, ct);
                    }
                    if (effectiveSeason == null || effectiveSeason.CurrentGrowthStageId == Guid.Empty)
                    {
                        // Zone chưa có mùa vụ hoặc giai đoạn sinh trưởng để liên kết khóa ngoại
                        continue;
                    }

                    var effectiveGrowthStageId = customRule?.GrowthStageId ?? effectiveSeason.CurrentGrowthStageId;
                    if (effectiveGrowthStageId == Guid.Empty)
                    {
                        continue;
                    }

                    // Chỉ tạo cảnh báo cho luật tùy chỉnh đang tồn tại.
                    var ruleId = customRule!.Id;
                    evaluation.LastAlertAtUtc = now;
                    evaluation.ConsecutiveViolationCount = 0;

                    // Tạo bản ghi Cảnh báo Alert mới với đầy đủ FK hợp lệ
                    var alert = new Alert
                    {
                        Id = Guid.NewGuid(),
                        TenantId = farm.TenantId,
                        FarmId = farm.Id,
                        ZoneId = zone.Id,
                        DeviceId = reading.DeviceId,
                        AlertRuleId = ruleId,
                        PlantingSeasonId = effectiveSeason.Id,
                        GrowthStageId = effectiveGrowthStageId,
                        ParameterCode = cfg.Param,
                        ObservedValue = reading.Value,
                        MinThreshold = min,
                        MaxThreshold = max,
                        Unit = reading.Unit,
                        Severity = sev,
                        Status = AlertStatus.Open,
                        Title = $"Cảnh báo {cfg.Label} vượt ngưỡng ({zone.Name})",
                        CreatedAtUtc = now
                    };
                    alert.History.Add(new AlertHistoryEvent
                    {
                        Id = Guid.NewGuid(),
                        AlertId = alert.Id,
                        EventType = AlertEventType.Created,
                        Notes = $"Tự động phát hiện vi phạm: {reading.Value}{reading.Unit} ngoài phạm vi [{min} - {max}{reading.Unit}]",
                        CreatedAtUtc = now
                    });

                    if (alert.PlantingSeasonId != Guid.Empty && alert.GrowthStageId != Guid.Empty)
                    {
                        try
                        {
                            db.Alerts.Add(alert);
                            await db.SaveChangesAsync(ct);
                        }
                        catch (DbUpdateConcurrencyException)
                        {
                            db.Entry(alert).State = EntityState.Detached;
                            continue;
                        }

                        // Gửi Notification cho cả Owner và Farmer phụ trách (chỉ sau khi lưu alert thành công)
                        var targets = await db.AppUsers.AsNoTracking()
                            .Where(u => u.TenantId == farm.TenantId && (
                                u.Role == UserRole.FarmOwner ||
                                (u.Role == UserRole.Farmer && u.ZoneAccesses.Any(za => za.ZoneId == zone.Id))
                            ))
                            .Select(u => new { u.Id, u.Role })
                            .ToListAsync(ct);

                        var valText = reading.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                        var minText = min.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                        var maxText = max.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

                        foreach (var target in targets)
                        {
                            var baseUrl = target.Role == UserRole.Farmer ? "/farmer/alerts" : "/owner/alerts";
                            var targetUrl = $"{baseUrl}?zoneId={zone.Id}";
                            await notifService.CreateNotificationAsync(new(
                                UserId: target.Id,
                                TenantId: farm.TenantId,
                                Title: $"[CẢNH BÁO MÔI TRƯỜNG] {cfg.Label} bất thường tại {zone.Name}",
                                Message: $"{cfg.Label} ghi nhận mức {valText}{reading.Unit} (vượt ngưỡng cho phép {minText} - {maxText}{reading.Unit}). Vui lòng kiểm tra hệ thống điều hòa & tưới tiêu.",
                                Type: NotificationType.Alert,
                                Severity: sev,
                                TargetUrl: targetUrl,
                                ReferenceId: alert.Id.ToString(),
                                SuppressIfUnread: true
                            ), ct);
                        }

                        logger.LogWarning("Dispatched Environmental Alert: {Label} in {Zone} ({Val}{Unit}) to {Count} users.", cfg.Label, zone.Name, reading.Value, reading.Unit, targets.Count);
                    }

                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to evaluate environmental alert rules or dispatch notifications.");
        }
        }
        await db.SaveChangesAsync(ct);
        if (!abnormal && temporaryRule is { IsActive: true })
        {
            temporaryRule.IsActive = false;
            await db.SaveChangesAsync(ct);
        }

        if (demoActuator?.ZoneId is Guid controlZoneId)
        {
            var sampled = readingsToAdd.Where(r => r.ZoneId == controlZoneId)
                .Select(r => r.ParameterCode).ToHashSet();
            if (sampled.Count > 0)
            {
                using var controlScope = scopes.CreateScope();
                var control = controlScope.ServiceProvider.GetRequiredService<IControlService>();
                await control.EvaluateRulesAsync(controlZoneId, ct, SimulationMonitorState.DemoDeviceId, sampled);
            }
        }
    }

    private static decimal SimulateWithinRange(Guid zoneId, EnvironmentalParameterCode parameter,
        DateTime now, decimal target, decimal min, decimal max, int decimals = 2)
    {
        // Stable profiles keep adjacent zones from following the same phase, period, or amplitude.
        var seed = BitConverter.ToUInt32(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{zoneId:N}:{parameter}")));
        var span = max - min;
        var offset = (seed % 101 / 100m - 0.5m) * span * 0.16m;
        var amplitude = span * (0.04m + (seed >> 8) % 101 / 100m * 0.11m);
        var periodMinutes = 12 + (seed >> 16) % 19;
        var phase = (seed >> 24) / 256d;
        var minutes = now.Ticks / (double)TimeSpan.TicksPerMinute;
        var wave = (decimal)Math.Sin(2 * Math.PI * (minutes / periodMinutes + phase));
        var noise = ((decimal)Rnd.NextDouble() - 0.5m) * span * 0.02m;
        var value = Math.Clamp(target, min, max) + offset + amplitude * wave + noise;
        return Math.Clamp(Math.Round(value, decimals), min, max);
    }

    private static List<EnvironmentalParameterCode> GetConfiguredParametersForDevice(Device dev, Zone zone)
    {
        // 1. Nếu thiết bị đã có cấu hình trong DB (dev.Sensors), dùng trực tiếp
        if (dev.Sensors != null && dev.Sensors.Count > 0)
        {
            var result = new List<EnvironmentalParameterCode>();
            foreach (var s in dev.Sensors)
            {
                if (Enum.TryParse<EnvironmentalParameterCode>(s.SensorType, true, out var p))
                    result.Add(p);
            }
            if (result.Count > 0) return result;
        }

        // 2. Dựa theo tên Zone hoặc HardwareAddress để phân bổ thực tế khác nhau:
        var zoneName = (zone.Name ?? string.Empty).ToLowerInvariant();
        var devName = (dev.HardwareAddress ?? string.Empty).ToLowerInvariant();

        // Zone Xà lách cuộn (Luong 01): 3 cảm biến cơ bản ngoài đồng đất (Nhiệt độ, Ẩm không khí, Ẩm đất)
        if (zoneName.Contains("xa lach") || zoneName.Contains("xà lách"))
        {
            return new List<EnvironmentalParameterCode>
            {
                EnvironmentalParameterCode.Temperature,
                EnvironmentalParameterCode.AirHumidity,
                EnvironmentalParameterCode.SoilMoisture
            };
        }

        // Zone Dâu tây (Luong 02): 4 cảm biến (Nhiệt độ, Ẩm không khí, Ẩm đất, Ánh sáng)
        if (zoneName.Contains("dau tay") || zoneName.Contains("dâu tây") || devName.Contains("strawberry"))
        {
            return new List<EnvironmentalParameterCode>
            {
                EnvironmentalParameterCode.Temperature,
                EnvironmentalParameterCode.AirHumidity,
                EnvironmentalParameterCode.SoilMoisture,
                EnvironmentalParameterCode.LightIntensity
            };
        }

        // Zone Cà chua chuông (Luong 03): 5 cảm biến (+ Dinh dưỡng EC)
        if (zoneName.Contains("ca chua chuong") || zoneName.Contains("cà chua chuông") || devName.Contains("bellpepper"))
        {
            return new List<EnvironmentalParameterCode>
            {
                EnvironmentalParameterCode.Temperature,
                EnvironmentalParameterCode.AirHumidity,
                EnvironmentalParameterCode.SoilMoisture,
                EnvironmentalParameterCode.LightIntensity,
                EnvironmentalParameterCode.Ec
            };
        }

        // Node 2 cuối luống của Líp 00 (Dưa leo màu): trạm đo chuyên sâu độ ẩm và dinh dưỡng đất (3 cảm biến)
        if (devName.Contains("demo-002"))
        {
            return new List<EnvironmentalParameterCode>
            {
                EnvironmentalParameterCode.Temperature,
                EnvironmentalParameterCode.SoilMoisture,
                EnvironmentalParameterCode.Ec
            };
        }

        // Mặc định hoặc Zone Nhà màng Z01 / Dưa leo trạm chính: đầy đủ 6 thông số
        return new List<EnvironmentalParameterCode>
        {
            EnvironmentalParameterCode.Temperature,
            EnvironmentalParameterCode.SoilMoisture,
            EnvironmentalParameterCode.AirHumidity,
            EnvironmentalParameterCode.LightIntensity,
            EnvironmentalParameterCode.Ph,
            EnvironmentalParameterCode.Ec
        };
    }

    private static async Task EnsureDeviceSensorsAsync(SmartFarmDbContext db, Device dev, Zone zone, DateTime now, CancellationToken ct)
    {
        var configuredParams = GetConfiguredParametersForDevice(dev, zone);
        var existingSensors = await db.DeviceSensors.Where(s => s.DeviceId == dev.Id).ToListAsync(ct);
        var existingTypes = existingSensors.Select(s => s.SensorType).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Xóa những cảm biến cũ không thuộc cấu hình thực tế của Zone
        var invalidSensors = existingSensors.Where(s => !configuredParams.Any(p => string.Equals(p.ToString(), s.SensorType, StringComparison.OrdinalIgnoreCase))).ToList();
        if (invalidSensors.Count > 0)
        {
            db.DeviceSensors.RemoveRange(invalidSensors);
            await db.SaveChangesAsync(ct);
        }

        bool hasNew = false;
        foreach (var param in configuredParams)
        {
            if (existingTypes.Contains(param.ToString())) continue;

            string unit;
            decimal minVal;
            decimal maxVal;
            switch (param)
            {
                case EnvironmentalParameterCode.Temperature:
                    unit = "°C"; minVal = 10m; maxVal = 50m; break;
                case EnvironmentalParameterCode.SoilMoisture:
                    unit = "%"; minVal = 0m; maxVal = 100m; break;
                case EnvironmentalParameterCode.AirHumidity:
                    unit = "%"; minVal = 0m; maxVal = 100m; break;
                case EnvironmentalParameterCode.LightIntensity:
                    unit = "Lux"; minVal = 0m; maxVal = 100000m; break;
                case EnvironmentalParameterCode.Ph:
                    unit = "pH"; minVal = 0m; maxVal = 14m; break;
                case EnvironmentalParameterCode.Ec:
                    unit = "mS/cm"; minVal = 0m; maxVal = 10m; break;
                default:
                    unit = ""; minVal = 0m; maxVal = 100m; break;
            }

            var sensorEntity = new DeviceSensor
            {
                Id = Guid.NewGuid(),
                DeviceId = dev.Id,
                SensorType = param.ToString(),
                Unit = unit,
                MinValue = minVal,
                MaxValue = maxVal,
                SamplingIntervalSec = 60,
                CreatedAtUtc = now
            };
            db.DeviceSensors.Add(sensorEntity);
            dev.Sensors?.Add(sensorEntity);
            hasNew = true;
        }

        if (hasNew)
        {
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Bỏ qua nếu đã được seed đồng thời
            }
        }
    }
}
