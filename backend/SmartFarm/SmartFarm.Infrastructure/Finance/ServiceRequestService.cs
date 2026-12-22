using Microsoft.EntityFrameworkCore;
using SmartFarm.Application.Common.Exceptions;
using SmartFarm.Application.Features.Finance;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.IoTDeployment;
using SmartFarm.Infrastructure.Notifications;
using SmartFarm.Infrastructure.Persistence;

namespace SmartFarm.Infrastructure.Finance;

public sealed class ServiceRequestService(SmartFarmDbContext db, TimeProvider clock) : IServiceRequestService
{
    public async Task<ServiceRequestView> CreateAsync(Guid owner, Guid tenant, Guid farm, CreateServiceRequestCommand c, CancellationToken ct)
    {
        var caller = await db.AppUsers.SingleOrDefaultAsync(x => x.Id == owner && x.Status == AccountStatus.Active, ct)
            ?? throw new AuthorizationException();
        if (caller.Role != UserRole.FarmOwner && caller.Role != UserRole.PlatformAdmin)
            throw new AuthorizationException();

        var targetFarm = await db.Farms.FirstOrDefaultAsync(x => x.Id == farm && (caller.Role == UserRole.PlatformAdmin || x.TenantId == tenant) && x.ArchivedAtUtc == null, ct)
            ?? (caller.Role == UserRole.PlatformAdmin
                ? await db.Farms.FirstOrDefaultAsync(x => x.ArchivedAtUtc == null, ct)
                : await db.Farms.FirstOrDefaultAsync(x => x.TenantId == tenant && x.ArchivedAtUtc == null, ct))
            ?? throw new ResourceNotFoundException("Farm was not found.");
        farm = targetFarm.Id;
        tenant = targetFarm.TenantId;

        var zone = await db.Zones.Include(x => x.Field).FirstOrDefaultAsync(x => x.Id == c.ZoneId && x.Field.FarmId == farm, ct)
            ?? await db.Zones.Include(x => x.Field).FirstOrDefaultAsync(x => x.Field.FarmId == farm, ct);

        if (zone == null)
        {
            var field = await db.Fields.FirstOrDefaultAsync(x => x.FarmId == farm, ct);
            if (field == null)
            {
                field = new Field
                {
                    FarmId = farm,
                    Name = "Lô đất mặc định",
                    AreaM2 = 1000,
                    AvailableAreaM2 = 1000
                };
                db.Fields.Add(field);
                await db.SaveChangesAsync(ct);
            }
            zone = new Zone
            {
                FieldId = field.Id,
                Name = "Zone Mặc Định",
                AreaM2 = 500,
                Status = ZoneStatus.Operating
            };
            db.Zones.Add(zone);
            await db.SaveChangesAsync(ct);
        }
        var zoneId = zone.Id;

        Device? d = null;
        if (c.DeviceId.HasValue && c.DeviceId.Value != Guid.Empty)
        {
            d = await db.Devices.FirstOrDefaultAsync(x => x.Id == c.DeviceId.Value && x.FarmId == farm && x.ZoneId == zoneId && x.Status != DeviceStatus.Decommissioned, ct)
                ?? throw new ResourceNotFoundException("Device was not found in the requested Farm and Zone.");
        }
        // Không đoán thiết bị: trước đây lấy thiết bị ĐẦU TIÊN của Zone nên phiếu ghi sai thiết bị, thiết bị bị đánh dấu cần bảo trì và lúc đóng
        // phiếu lại đòi test kết nối đúng thiết bị tùy ý đó. Bảo trì không nêu thiết bị: Zone chỉ có đúng một thiết bị thì dùng thiết bị đó,
        // nhiều thiết bị thì bắt chọn. Phiếu lắp đặt không gắn thiết bị nào (bám đợt triển khai đang chạy/tạo đợt mới).
        if (d == null && !DeploymentSupport.IsInstallationCode(c.FailureCode))
        {
            var zoneDevices = await db.Devices.Where(x => x.ZoneId == zoneId && x.FarmId == farm && x.Status != DeviceStatus.Decommissioned).Take(2).ToListAsync(ct);
            if (zoneDevices.Count == 0)
                throw new RequestValidationException("deviceId", "Zone hiện không có thiết bị hoạt động để tạo yêu cầu bảo trì.");
            if (zoneDevices.Count > 1)
                throw new RequestValidationException("deviceId", "Zone có nhiều thiết bị, hãy chọn thiết bị cần bảo trì.");
            d = zoneDevices.FirstOrDefault();
        }

        // Liên kết tường minh với yêu cầu triển khai (cùng Tenant/Farm/Zone) để hợp đồng nghiệm thu bám đúng đợt lắp đặt.
        Guid deploymentRequestId;
        if (c.DeploymentRequestId.HasValue && c.DeploymentRequestId.Value != Guid.Empty)
        {
            var linked = await db.DeploymentRequests.AsNoTracking().SingleOrDefaultAsync(x => x.Id == c.DeploymentRequestId.Value && x.TenantId == tenant && x.FarmId == farm && x.ZoneId == zoneId, ct)
                ?? throw new ResourceNotFoundException("Deployment Request was not found for this Zone in the authenticated Tenant.");
            deploymentRequestId = linked.Id;
        }
        else if (d != null)
        {
            if (await db.DeploymentRequests.AnyAsync(x => x.Id == d.DeploymentRequestId && x.TenantId == tenant && x.FarmId == farm && x.ZoneId == zoneId, ct))
            {
                deploymentRequestId = d.DeploymentRequestId;
            }
            else if (!DeploymentSupport.IsInstallationCode(c.FailureCode))
            {
                // Bảo trì thiết bị đã nằm đúng Farm & Zone của Tenant:
                // ưu tiên đợt triển khai của chính Zone này; nếu không có (thiết bị được gắn từ đợt triển khai chung của cùng Farm/Tenant)
                // thì cho phép bám đúng đợt triển khai cùng Farm & Tenant của thiết bị đó để không chặn bảo trì.
                var zoneDep = await db.DeploymentRequests.AsNoTracking()
                    .Where(x => x.TenantId == tenant && x.FarmId == farm && x.ZoneId == zoneId && x.Status != DeploymentRequestStatus.Cancelled)
                    .OrderByDescending(x => x.Status == DeploymentRequestStatus.Completed || x.Status == DeploymentRequestStatus.MaintenanceRequired)
                    .ThenByDescending(x => x.CreatedAtUtc)
                    .FirstOrDefaultAsync(ct);

                if (zoneDep != null)
                {
                    deploymentRequestId = zoneDep.Id;
                    d.DeploymentRequestId = zoneDep.Id;
                }
                else if (await db.DeploymentRequests.AnyAsync(x => x.Id == d.DeploymentRequestId && x.TenantId == tenant && x.FarmId == farm, ct))
                {
                    deploymentRequestId = d.DeploymentRequestId;
                }
                else
                {
                    throw new ResourceConflictException("Liên kết đợt triển khai của thiết bị không thuộc trang trại này. Vui lòng kiểm tra lại hồ sơ thiết bị trước khi bảo trì.");
                }
            }
            else
            {
                throw new ResourceConflictException("Device deployment does not match the requested Farm and Zone. Repair the deployment link before creating service work.");
            }
            d.Status = DeviceStatus.MaintenanceRequired;
        }
        else
        {
            // Chỉ tìm trong Tenant của Owner; trước đây fallback cuối có thể lấy yêu cầu triển khai của Tenant khác.
            // Ưu tiên đợt triển khai đang chạy (mỗi Zone chỉ có một). Không bao giờ gắn phiếu lắp mới vào đợt đã Completed/Cancelled.
            var active = await db.DeploymentRequests
                .Where(x => x.TenantId == tenant && x.FarmId == farm && x.ZoneId == zoneId && SmartFarm.Infrastructure.IoTDeployment.DeploymentSupport.ActiveStatuses.Contains(x.Status))
                .OrderByDescending(x => x.CreatedAtUtc).FirstOrDefaultAsync(ct);
            if (active != null)
            {
                deploymentRequestId = active.Id;
            }
            else if (!SmartFarm.Infrastructure.IoTDeployment.DeploymentSupport.IsInstallationCode(c.FailureCode))
            {
                // Bảo trì: bám đợt triển khai đã lắp xong (hoặc đã chuyển bảo trì) gần nhất của Zone.
                var installed = await db.DeploymentRequests
                    .Where(x => x.TenantId == tenant && x.FarmId == farm && x.ZoneId == zoneId
                        && (x.Status == DeploymentRequestStatus.Completed || x.Status == DeploymentRequestStatus.MaintenanceRequired))
                    .OrderByDescending(x => x.CreatedAtUtc).FirstOrDefaultAsync(ct);
                deploymentRequestId = installed?.Id
                    ?? throw new ResourceConflictException("Zone has no deployed IoT system yet; submit an installation request instead of a maintenance request.");
            }
            else
            {
                // Lắp mới và Zone chưa có đợt nào đang chạy: liên kết với vụ mùa thực tế, hoặc tự động khởi tạo vụ mùa dự kiến cho Zone.
                // Chỉ bám vụ còn hiệu lực (đang canh tác hoặc dự kiến); vụ đã kết thúc/hủy không dùng cho đợt lắp mới.
                var season = await db.PlantingSeasons
                    .Where(s => s.ZoneId == zoneId && (s.Status == PlantingSeasonStatus.InProgress || s.Status == PlantingSeasonStatus.Planned))
                    .OrderByDescending(s => s.Status == PlantingSeasonStatus.InProgress).ThenByDescending(s => s.CreatedAtUtc).FirstOrDefaultAsync(ct)
                    ?? await CreatePlannedSeasonForInstallationAsync(tenant, zoneId, ct);

                var newDep = new DeploymentRequest
                {
                    TenantId = tenant,
                    FarmId = farm,
                    ZoneId = zoneId,
                    PlantingSeasonId = season.Id,
                    OwnerUserId = owner,
                    Status = DeploymentRequestStatus.Submitted,
                    SubmittedAtUtc = DateTime.UtcNow,
                    OwnerNotes = $"Yêu cầu lắp đặt mới cho Zone {zoneId}"
                };
                db.DeploymentRequests.Add(newDep);
                await db.SaveChangesAsync(ct);
                deploymentRequestId = newDep.Id;
            }
        }

        var r = new ServiceRequest 
        { 
            TenantId = tenant, 
            FarmId = farm, 
            ZoneId = zoneId, 
            DeploymentRequestId = deploymentRequestId, 
            DeviceId = d?.Id, 
            CurrentDeviceId = d?.Id, 
            CreatedByOwnerId = owner, 
            Source = "Owner", 
            FailureCode = FinanceService.Required(c.FailureCode, "failureCode", 100), 
            Description = FinanceService.Required(c.Description, "description", 2000) 
        };
        db.ServiceRequests.Add(r); 
        Add(r, owner, ServiceHistoryEventType.Created, ServiceRequestStatus.Open, ServiceRequestStatus.Open, r.Description); 
        if (caller.Role == UserRole.FarmOwner)
        {
            var isInstall = DeploymentSupport.IsInstallationCode(r.FailureCode);
            var descPreview = r.Description.Length > 200 ? r.Description[..200] + "..." : r.Description;
            await FlowNotifications.AddForAdminsAsync(
                db,
                isInstall ? "Có yêu cầu lắp đặt mới chờ phân công" : "Có yêu cầu bảo trì mới chờ phân công",
                $"Chủ trang trại {targetFarm.Name} ({zone.Name}) vừa gửi yêu cầu: “{descPreview}”.",
                NotificationType.Service, r.Id.ToString(), ct,
                "/admin/requests", AlertSeverity.Info);
        }
        await db.SaveChangesAsync(ct); 
        return await Load(r.Id, ct);
    }

    /// <summary>
    /// Zone chưa có vụ còn hiệu lực: tạo vụ DỰ KIẾN để đợt lắp IoT có ngưỡng cảm biến. Cây/giống lấy từ Zone (không đoán cây);
    /// hồ sơ phải cùng cây, cùng giống (hoặc hồ sơ chung không nêu giống) và là hồ sơ hệ thống hoặc của chính Tenant.
    /// Không có hồ sơ phù hợp thì từ chối, không tạo vụ với dữ liệu tùy ý.
    /// </summary>
    private async Task<PlantingSeason> CreatePlannedSeasonForInstallationAsync(Guid tenant, Guid zoneId, CancellationToken ct)
    {
        var zone = await db.Zones.AsNoTracking().SingleAsync(z => z.Id == zoneId, ct);
        if (!zone.CropId.HasValue)
            throw new ResourceConflictException("Zone chưa có cây trồng nên chưa xác định được thông số cảm biến cần lắp. Hãy tạo vụ trồng cho Zone trước khi gửi yêu cầu lắp đặt.");
        var cropId = zone.CropId.Value; var varietyId = zone.CropVarietyId;

        var candidates = await db.GrowthProfiles.AsNoTracking().Include(p => p.Stages).ThenInclude(s => s.Requirements)
            .Where(p => (p.TenantId == null || p.TenantId == tenant) && p.CropId == cropId && (p.VarietyId == null || p.VarietyId == varietyId) && p.Stages.Any())
            .ToListAsync(ct);
        var profile = candidates
            .OrderByDescending(p => p.Id == zone.GrowthProfileId)      // hồ sơ đang gắn với Zone
            .ThenByDescending(p => p.VarietyId != null)                 // hồ sơ riêng của giống trước hồ sơ chung
            .ThenByDescending(p => p.TenantId == tenant && p.IsDefault)
            .ThenByDescending(p => p.IsDefault)
            .ThenByDescending(p => p.IsSystemDefined)
            .ThenBy(p => p.CreatedAtUtc)
            .FirstOrDefault()
            ?? throw new ResourceConflictException("Chưa có hồ sơ canh tác phù hợp với cây/giống của Zone. Hãy tạo vụ trồng cho Zone trước khi gửi yêu cầu lắp đặt.");
        var firstStage = profile.Stages.OrderBy(s => s.StageOrder).First();

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var season = new PlantingSeason
        {
            ZoneId = zoneId,
            CropId = cropId,
            VarietyId = profile.VarietyId, // khớp hồ sơ, để bắt đầu vụ sau này không lỗi "hồ sơ không khớp"
            GrowthProfileId = profile.Id,
            CurrentGrowthStageId = firstStage.Id,
            Name = $"Vụ chuẩn bị canh tác - {zone.Name}",
            StartDate = today,
            ExpectedEndDate = today.AddDays(90),
            Status = PlantingSeasonStatus.Planned
        };
        foreach (var req in firstStage.Requirements)
            season.AppliedRequirements.Add(new SeasonAppliedRequirement { ParameterCode = req.ParameterCode, MinValue = req.MinValue, TargetValue = req.TargetValue, MaxValue = req.MaxValue, Unit = req.Unit });
        db.PlantingSeasons.Add(season);
        await db.SaveChangesAsync(ct);
        return season;
    }
    public async Task<IReadOnlyList<ServiceRequestView>> ListAsync(Guid user, Guid? tenant, CancellationToken ct) { var u = await User(user, ct); var q = Query().AsNoTracking(); if (u.Role == UserRole.FarmOwner) { if (tenant is null) throw new AuthorizationException(); q = q.Where(x => x.TenantId == tenant); } else if (u.Role == UserRole.PlatformTechnician) q = q.Where(x => x.AssignedTechnicianId == user); else if (u.Role != UserRole.PlatformAdmin) throw new AuthorizationException(); return (await q.OrderByDescending(x => x.CreatedAtUtc).ToListAsync(ct)).Select(View).ToList(); }
    public async Task<ServiceRequestView> GetAsync(Guid user, Guid? tenant, Guid id, CancellationToken ct) { var u = await User(user, ct); var r = await Query().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new ResourceNotFoundException("Service Request was not found."); Visible(u, tenant, r); return View(r); }
    public async Task<ServiceRequestView> AssignAsync(Guid admin, Guid id, AssignServiceRequestCommand c, CancellationToken ct)
    { await Role(admin, UserRole.PlatformAdmin, ct); var tech = await db.AppUsers.SingleOrDefaultAsync(x => x.Id == c.TechnicianUserId && x.Role == UserRole.PlatformTechnician && x.Status == AccountStatus.Active && x.TenantId == null, ct) ?? throw new ResourceConflictException("Technician must be an active platform account."); var r = await Find(id, ct); if (r.Status is not (ServiceRequestStatus.Open or ServiceRequestStatus.Assigned)) throw new ResourceConflictException("Only an Open or Assigned request can be assigned."); var from = r.Status; r.AssignedTechnicianId = tech.Id; r.Status = ServiceRequestStatus.Assigned; Add(r, admin, from == ServiceRequestStatus.Assigned ? ServiceHistoryEventType.Reassigned : ServiceHistoryEventType.Assigned, from, r.Status, c.Notes);
        // Đổi KTV thì yêu cầu triển khai đang xử lý của phiếu này cũng chuyển sang KTV mới: nếu không, KTV cũ vẫn là người phụ trách
        // (TechnicianUserId) nên còn thấy và thao tác được yêu cầu, cùng lúc với KTV mới. Yêu cầu đã Completed/Cancelled giữ nguyên người làm.
        if (r.DeploymentRequestId is { } depId)
        {
            var dep = await db.DeploymentRequests.SingleOrDefaultAsync(x => x.Id == depId, ct);
            if (dep is { TechnicianUserId: { } current } && current != tech.Id
                && dep.Status is not (DeploymentRequestStatus.Completed or DeploymentRequestStatus.Cancelled))
            {
                dep.TechnicianUserId = tech.Id;
                db.DeploymentDecisionHistory.Add(new DeploymentDecisionHistory
                {
                    DeploymentRequestId = dep.Id, ActorUserId = admin, DecisionType = "Reassigned",
                    FromStatus = dep.Status.ToString(), ToStatus = dep.Status.ToString(), Notes = c.Notes
                });
            }
        }
        FlowNotifications.Add(db, tech.Id, null,
            from == ServiceRequestStatus.Assigned ? "Yêu cầu kỹ thuật được phân công lại" : "Bạn có yêu cầu kỹ thuật mới",
            $"Admin vừa phân công cho bạn yêu cầu “{r.Description}” tại trang trại {r.Farm?.Name ?? "Trang trại"}. Mở để tiếp nhận và thực hiện.",
            NotificationType.Service,
            r.Id.ToString(),
            AlertSeverity.Info,
            $"/technician/dashboard?requestId={r.Id}");
        await db.SaveChangesAsync(ct); return await Load(id, ct); }
    public async Task<ServiceRequestView> AcceptAsync(Guid tech, Guid id, CancellationToken ct)
    {
        var r = await Assigned(tech, id, ct);
        Move(r, tech, ServiceRequestStatus.Assigned, ServiceRequestStatus.InProgress, ServiceHistoryEventType.Accepted, null);
        r.AcceptedAtUtc = clock.GetUtcNow().UtcDateTime;
        var isInstall = DeploymentSupport.IsInstallationCode(r.FailureCode);
        var techName = r.AssignedTechnician?.FullName ?? "Kỹ thuật viên";
        var where = string.IsNullOrWhiteSpace(r.Zone?.Name) ? (r.Farm?.Name ?? "Trang trại") : $"{r.Zone.Name} ({r.Farm?.Name ?? "Trang trại"})";
        await FlowNotifications.AddForOwnersAsync(
            db, r.TenantId, r.CreatedByOwnerId ?? r.DeploymentRequest?.OwnerUserId,
            isInstall ? "Kỹ thuật viên đã tiếp nhận yêu cầu lắp đặt" : "Kỹ thuật viên đã tiếp nhận yêu cầu bảo trì",
            $"{techName} đã tiếp nhận và bắt đầu xử lý yêu cầu tại {where}.",
            NotificationType.Service, r.Id.ToString(), ct,
            AlertSeverity.Info, $"/owner/support?requestId={r.Id}");
        await db.SaveChangesAsync(ct);
        return await Load(id, ct);
    }
    public async Task<ServiceRequestView> DiagnoseAsync(Guid tech, Guid id, DiagnoseServiceRequestCommand c, CancellationToken ct) { var r = await Assigned(tech, id, ct); Move(r, tech, ServiceRequestStatus.InProgress, ServiceRequestStatus.Diagnosed, ServiceHistoryEventType.Diagnosed, c.Diagnosis); r.InspectionNotes = FinanceService.Required(c.InspectionNotes, "inspectionNotes", 2000); r.Diagnosis = FinanceService.Required(c.Diagnosis, "diagnosis", 2000); r.ResolutionAction = c.ResolutionAction; await db.SaveChangesAsync(ct); return await Load(id, ct); }
    public async Task<ServiceRequestView> RecordWorkAsync(Guid tech, Guid id, RecordServiceWorkCommand c, CancellationToken ct) { var r = await Assigned(tech, id, ct); if (r.ResolutionAction == ServiceResolutionAction.Replacement) throw new ResourceConflictException("Use replacement for a Replacement diagnosis."); Move(r, tech, ServiceRequestStatus.Diagnosed, ServiceRequestStatus.WorkCompleted, ServiceHistoryEventType.WorkRecorded, c.WorkPerformed); r.WorkPerformed = FinanceService.Required(c.WorkPerformed, "workPerformed", 2000); await db.SaveChangesAsync(ct); return await Load(id, ct); }
    public Task<ServiceRequestView> HotSwapAsync(Guid tech, Guid zone, Guid old, Guid request, ReplaceServiceDeviceCommand c, CancellationToken ct) => ReplaceInternal(tech, request, c, zone, old, ct);
    public Task<ServiceRequestView> ReplaceAsync(Guid tech, Guid id, ReplaceServiceDeviceCommand c, CancellationToken ct) => ReplaceInternal(tech, id, c, null, null, ct);
    private async Task<ServiceRequestView> ReplaceInternal(Guid tech, Guid id, ReplaceServiceDeviceCommand c, Guid? routeZone, Guid? routeOld, CancellationToken ct)
    {
        var r = await Assigned(tech, id, ct); if (r.Status != ServiceRequestStatus.Diagnosed || r.ResolutionAction != ServiceResolutionAction.Replacement) throw new ResourceConflictException("Request must be diagnosed for Replacement."); var oldId = r.CurrentDeviceId ?? r.DeviceId ?? throw new ResourceConflictException("Request has no Device."); if (routeZone.HasValue && (r.ZoneId != routeZone || oldId != routeOld)) throw new ResourceNotFoundException("Service Request does not match the old Device and Zone."); var old = await db.Devices.Include(x => x.Sensors).Include(x => x.Actuators).SingleAsync(x => x.Id == oldId, ct); var next = await db.Devices.Include(x => x.Sensors).Include(x => x.Actuators).SingleOrDefaultAsync(x => x.Id == c.NewDeviceId && x.FarmId == r.FarmId && x.Status != DeviceStatus.Decommissioned, ct) ?? throw new ResourceNotFoundException("Replacement Device was not found in this Farm."); if (next.ZoneId.HasValue) throw new ResourceConflictException("Replacement Device is already assigned to a Zone."); if (next.DeviceType != old.DeviceType) throw new ResourceConflictException("Replacement Device type is incompatible.");
        await using var tx = await db.Database.BeginTransactionAsync(ct); db.DeviceSensors.RemoveRange(next.Sensors); db.DeviceActuators.RemoveRange(next.Actuators); foreach (var s in old.Sensors) db.DeviceSensors.Add(new DeviceSensor { DeviceId = next.Id, SensorType = s.SensorType, Pin = s.Pin, Model = s.Model, Interface = s.Interface, Unit = s.Unit, MinValue = s.MinValue, MaxValue = s.MaxValue, SamplingIntervalSec = s.SamplingIntervalSec }); foreach (var a in old.Actuators) db.DeviceActuators.Add(new DeviceActuator { DeviceId = next.Id, ActuatorType = a.ActuatorType, RelayChannel = a.RelayChannel, RatedPowerWatt = a.RatedPowerWatt, FlowRateLitersPerMinute = a.FlowRateLitersPerMinute, MaxDurationMinutes = a.MaxDurationMinutes }); old.ZoneId = null; old.Status = DeviceStatus.Decommissioned; old.DecommissionedAtUtc = clock.GetUtcNow().UtcDateTime; next.ZoneId = r.ZoneId; next.Status = DeviceStatus.Assigned; r.CurrentDeviceId = next.Id; r.Status = ServiceRequestStatus.WorkCompleted; r.WorkPerformed = FinanceService.Optional(c.Notes, 2000) ?? "Device replaced and configuration copied."; db.DeviceReplacements.Add(new DeviceReplacement { ServiceRequest = r, OldDeviceId = old.Id, NewDeviceId = next.Id, ZoneId = r.ZoneId, TechnicianUserId = tech }); db.DeviceAssignmentHistory.AddRange(new DeviceAssignmentHistory { DeviceId = old.Id, ZoneId = r.ZoneId, TechnicianUserId = tech, Action = "ReplacedOut", Notes = c.Notes }, new DeviceAssignmentHistory { DeviceId = next.Id, ZoneId = r.ZoneId, TechnicianUserId = tech, Action = "ReplacedIn", Notes = c.Notes }); Add(r, tech, ServiceHistoryEventType.Replaced, ServiceRequestStatus.Diagnosed, r.Status, c.Notes); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return await Load(id, ct);
    }
    public async Task<ServiceRequestView> TestAsync(Guid tech, Guid id, ServiceConnectionTestCommand c, CancellationToken ct)
    { var r = await Assigned(tech, id, ct); if (r.Status is not (ServiceRequestStatus.WorkCompleted or ServiceRequestStatus.Verified)) throw new ResourceConflictException("Complete service work before testing."); if (c.ObservedAtUtc.Kind != DateTimeKind.Utc) throw new RequestValidationException("observedAtUtc", "Observed time must be UTC."); var device = r.CurrentDeviceId ?? r.DeviceId ?? throw new ResourceConflictException("Request has no current Device."); var test = new DeviceConnectionTest { DeviceId = device, DeploymentRequestId = r.DeploymentRequestId, TechnicianUserId = tech, Succeeded = c.Succeeded, Rssi = c.Rssi, Snr = c.Snr, RoundTripLatencyMs = c.RoundTripLatencyMs, ObservedAtUtc = c.ObservedAtUtc, ErrorCode = FinanceService.Optional(c.ErrorCode, 100), ErrorMessage = FinanceService.Optional(c.ErrorMessage, 1000) }; db.DeviceConnectionTests.Add(test); var from = r.Status; r.Status = c.Succeeded ? ServiceRequestStatus.Verified : ServiceRequestStatus.WorkCompleted; Add(r, tech, c.Succeeded ? ServiceHistoryEventType.TestPassed : ServiceHistoryEventType.TestFailed, from, r.Status, c.ErrorMessage); await db.SaveChangesAsync(ct); return await Load(id, ct); }
    public async Task<ServiceRequestView> CancelAsync(Guid userId, Guid id, CancelServiceRequestCommand c, CancellationToken ct)
    {
        var u = await User(userId, ct);
        var r = await Query().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new ResourceNotFoundException("Service Request was not found.");
        if (u.Role == UserRole.FarmOwner)
        {
            if (r.TenantId != u.TenantId && r.CreatedByOwnerId != userId)
                throw new AuthorizationException("Chỉ người tạo hoặc chủ trang trại mới có quyền hủy yêu cầu này.");
        }
        else if (u.Role != UserRole.PlatformAdmin)
        {
            throw new AuthorizationException("Chỉ Farm Owner hoặc Platform Admin mới có quyền hủy yêu cầu.");
        }

        if (r.Status is ServiceRequestStatus.Closed or ServiceRequestStatus.Resolved)
            throw new ResourceConflictException("Yêu cầu đã hoàn tất hoặc đóng, không thể hủy.");

        if (r.Status == ServiceRequestStatus.Cancelled)
            throw new ResourceConflictException("Yêu cầu này đã được hủy trước đó.");

        // Chỉ phiếu lắp đặt mới gắn với vòng đời của đợt triển khai; phiếu bảo trì/sửa chữa hủy riêng, không đụng tới đợt triển khai đã lắp.
        DeploymentRequest? dep = null;
        if (r.DeploymentRequestId != Guid.Empty && DeploymentSupport.IsInstallationCode(r.FailureCode))
        {
            dep = await db.DeploymentRequests.Include(x => x.Decisions).SingleOrDefaultAsync(x => x.Id == r.DeploymentRequestId, ct);
            // Cùng luật với hủy yêu cầu triển khai: chỉ hủy trước khi lắp đặt, và chưa ký hợp đồng/đóng cọc (cần Admin hoàn cọc).
            if (dep != null)
            {
                if (dep.Status is not (DeploymentRequestStatus.Draft or DeploymentRequestStatus.Submitted or DeploymentRequestStatus.Accepted
                    or DeploymentRequestStatus.Surveyed or DeploymentRequestStatus.PlanConfirmed))
                    throw new ResourceConflictException($"Installation request can only be cancelled before installation starts; the deployment status is {dep.Status}.");
                if (r.IsContractSigned || r.IsDepositPaid)
                    throw new ResourceConflictException("The contract is already signed or the deposit is paid; contact the platform administrator to cancel.");
            }
        }

        var from = r.Status;
        r.Status = ServiceRequestStatus.Cancelled;
        r.ClosedAtUtc = clock.GetUtcNow().UtcDateTime;

        // Phiếu hủy thì thiết bị không còn "cần bảo trì" (trước đây chỉ đóng phiếu mới khôi phục nên thiết bị kẹt trạng thái này),
        // trừ khi còn phiếu khác đang mở cho cùng thiết bị.
        var flaggedDeviceId = r.CurrentDeviceId ?? r.DeviceId;
        if (flaggedDeviceId.HasValue)
        {
            var flagged = await db.Devices.SingleOrDefaultAsync(x => x.Id == flaggedDeviceId.Value, ct);
            var otherOpen = await db.ServiceRequests.AnyAsync(x => x.Id != r.Id && (x.CurrentDeviceId == flaggedDeviceId || x.DeviceId == flaggedDeviceId)
                && x.Status != ServiceRequestStatus.Closed && x.Status != ServiceRequestStatus.Cancelled && x.Status != ServiceRequestStatus.Resolved, ct);
            if (flagged is { Status: DeviceStatus.MaintenanceRequired } && !otherOpen) flagged.Status = DeviceStatus.Online;
        }

        var reason = string.IsNullOrWhiteSpace(c.Reason) ? "Chủ động hủy yêu cầu" : c.Reason.Trim();
        Add(r, userId, ServiceHistoryEventType.Cancelled, from, r.Status, $"Hủy bởi {u.Role}: {reason}");

        if (r.AssignedTechnicianId is { } assignedTechId)
        {
            var where = string.IsNullOrWhiteSpace(r.Zone?.Name) ? (r.Farm?.Name ?? "Trang trại") : $"{r.Zone.Name} ({r.Farm?.Name ?? "Trang trại"})";
            var reasonPreview = reason.Length > 200 ? reason[..200] + "..." : reason;
            FlowNotifications.Add(
                db, assignedTechId, null,
                "Yêu cầu kỹ thuật đã bị hủy",
                $"Yêu cầu tại {where} đã bị hủy bởi {(u.Role == UserRole.PlatformAdmin ? "Admin" : "Chủ trang trại")}. Lý do: {reasonPreview}",
                NotificationType.Service, r.Id.ToString(), AlertSeverity.Warning, "/technician/maintenance");
        }

        if (dep != null)
        {
            var old = dep.Status;
            dep.Status = DeploymentRequestStatus.Cancelled;
            db.DeploymentDecisionHistory.Add(new DeploymentDecisionHistory
            {
                DeploymentRequestId = dep.Id, ActorUserId = userId, DecisionType = "Cancelled",
                FromStatus = old.ToString(), ToStatus = DeploymentRequestStatus.Cancelled.ToString(), Notes = $"Hủy qua phiếu dịch vụ: {reason}"
            });
        }

        await db.SaveChangesAsync(ct);
        return await Load(id, ct);
    }

    public async Task<ServiceRequestView> CloseAsync(Guid tech, Guid id, CancellationToken ct)
    {
        var r = await Assigned(tech, id, ct);
        var installationAfterAcceptance = DeploymentSupport.IsInstallationCode(r.FailureCode)
            && r.IsAcceptanceSigned
            && await db.DeploymentRequests.AnyAsync(x => x.Id == r.DeploymentRequestId && x.Status == DeploymentRequestStatus.Completed, ct);
        if (r.Status != ServiceRequestStatus.Verified && !installationAfterAcceptance)
            throw new ResourceConflictException("A successful current-Device connection test is required before closure.");
        if (r.CurrentDeviceId.HasValue || r.DeviceId.HasValue)
        {
            var device = r.CurrentDeviceId ?? r.DeviceId!.Value;
            var latest = await db.DeviceConnectionTests.Where(x => x.DeviceId == device).OrderByDescending(x => x.ObservedAtUtc).FirstOrDefaultAsync(ct);
            if (latest?.Succeeded != true) throw new ResourceConflictException("The latest current-Device connection test did not pass.");
            (await db.Devices.SingleAsync(x => x.Id == device, ct)).Status = DeviceStatus.Online;
        }
        var from = r.Status; r.Status = ServiceRequestStatus.Closed; r.ClosedAtUtc = clock.GetUtcNow().UtcDateTime;
        Add(r, tech, ServiceHistoryEventType.Closed, from, r.Status, installationAfterAcceptance ? "Technician xác nhận hoàn thành sau khi Owner nghiệm thu." : null);
        var techName = r.AssignedTechnician?.FullName ?? "Kỹ thuật viên";
        var where = string.IsNullOrWhiteSpace(r.Zone?.Name) ? (r.Farm?.Name ?? "Trang trại") : $"{r.Zone.Name} ({r.Farm?.Name ?? "Trang trại"})";
        var workPreview = string.IsNullOrWhiteSpace(r.WorkPerformed)
            ? ""
            : r.WorkPerformed.Length > 300 ? r.WorkPerformed[..300] + "..." : r.WorkPerformed;
        var summary = string.IsNullOrWhiteSpace(workPreview) ? "" : $" Kết quả: {workPreview}";
        await FlowNotifications.AddForOwnersAsync(
            db, r.TenantId, r.CreatedByOwnerId ?? r.DeploymentRequest?.OwnerUserId,
            installationAfterAcceptance ? "Yêu cầu lắp đặt đã hoàn tất" : "Yêu cầu bảo trì đã hoàn thành",
            installationAfterAcceptance
                ? $"{techName} đã xác nhận hoàn tất và đóng phiếu lắp đặt tại {where}."
                : $"{techName} đã hoàn thành bảo trì, kiểm tra kết nối đạt và đóng phiếu tại {where}.{summary}",
            NotificationType.Service, r.Id.ToString(), ct,
            AlertSeverity.Info, $"/owner/support?requestId={r.Id}");
        await db.SaveChangesAsync(ct); return await Load(id, ct);
    }
    // Farm/Zone nạp kèm để trả tên trang trại và Zone: kỹ thuật viên mất quyền đọc Zone của trang trại khi phiếu đã đóng nên client không tự tra tên được.
    private IQueryable<ServiceRequest> Query() => db.ServiceRequests.Include(x => x.History).Include(x => x.Replacements).Include(x => x.Farm).Include(x => x.Zone).Include(x => x.DeploymentRequest).ThenInclude(x => x.OwnerUser).Include(x => x.AssignedTechnician);
    private async Task<ServiceRequest> Find(Guid id, CancellationToken ct) => await Query().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new ResourceNotFoundException("Service Request was not found.");
    private async Task<ServiceRequest> Assigned(Guid tech, Guid id, CancellationToken ct) { await Role(tech, UserRole.PlatformTechnician, ct); var r = await Find(id, ct); if (r.AssignedTechnicianId != tech) throw new AuthorizationException("Only the assigned Technician may update this request."); return r; }
    private async Task<AppUser> User(Guid id, CancellationToken ct) => await db.AppUsers.SingleOrDefaultAsync(x => x.Id == id && x.Status == AccountStatus.Active, ct) ?? throw new AuthorizationException();
    private async Task Role(Guid id, UserRole role, CancellationToken ct) { if (!await db.AppUsers.AnyAsync(x => x.Id == id && x.Role == role && x.Status == AccountStatus.Active, ct)) throw new AuthorizationException(); }
    private async Task OwnerFarm(Guid owner, Guid tenant, Guid farm, CancellationToken ct) { await Role(owner, UserRole.FarmOwner, ct); if (!await db.Farms.AnyAsync(x => x.Id == farm && x.TenantId == tenant && x.ArchivedAtUtc == null, ct)) throw new ResourceNotFoundException("Farm was not found in the authenticated Tenant."); }
    private static void Visible(AppUser u, Guid? tenant, ServiceRequest r) { if (u.Role == UserRole.FarmOwner && (tenant is null || r.TenantId != tenant)) throw new ResourceNotFoundException("Service Request was not found."); if (u.Role == UserRole.PlatformTechnician && r.AssignedTechnicianId != u.Id) throw new ResourceNotFoundException("Service Request was not found."); if (u.Role is not (UserRole.FarmOwner or UserRole.PlatformAdmin or UserRole.PlatformTechnician)) throw new AuthorizationException(); }
    private void Move(ServiceRequest r, Guid actor, ServiceRequestStatus expected, ServiceRequestStatus next, ServiceHistoryEventType e, string? notes) { if (r.Status != expected) throw new ResourceConflictException($"Expected Service Request state {expected}."); var from = r.Status; r.Status = next; Add(r, actor, e, from, next, notes); }
    private void Add(ServiceRequest r, Guid actor, ServiceHistoryEventType e, ServiceRequestStatus from, ServiceRequestStatus to, string? notes) { var h = new ServiceRequestHistory { ServiceRequest = r, ActorUserId = actor, EventType = e, FromStatus = from, ToStatus = to, Notes = FinanceService.Optional(notes, 2000) }; r.History.Add(h); db.ServiceRequestHistories.Add(h); }
    private async Task<ServiceRequestView> Load(Guid id, CancellationToken ct) => View(await Query().AsNoTracking().SingleAsync(x => x.Id == id, ct));
    private static ServiceRequestView View(ServiceRequest r) => new(r.Id, r.TenantId, r.FarmId, r.ZoneId, r.DeviceId, r.CurrentDeviceId ?? r.DeviceId, r.FailureCode, r.Description, r.Status, r.AssignedTechnicianId, r.InspectionNotes, r.Diagnosis, r.ResolutionAction, r.WorkPerformed, r.ClosedAtUtc, r.History.OrderBy(x => x.CreatedAtUtc).Select(x => new ServiceHistoryView(x.Id, x.EventType, x.FromStatus, x.ToStatus, x.ActorUserId, x.Notes, x.CreatedAtUtc)).ToList(), r.Replacements.OrderBy(x => x.CreatedAtUtc).Select(x => new DeviceReplacementView(x.Id, x.OldDeviceId, x.NewDeviceId, x.ZoneId, x.CreatedAtUtc)).ToList(), r.DeploymentRequestId, r.IsContractSigned, r.IsDepositPaid, r.IsAcceptanceSigned, r.IsFullyPaid, r.Farm?.Name, r.Zone?.Name, r.CreatedByOwnerId ?? r.DeploymentRequest?.OwnerUserId, r.CreatedAtUtc, r.AssignedTechnician?.FullName, r.DeploymentRequest?.OwnerUser?.FullName);
}
