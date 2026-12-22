using System.Data;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SmartFarm.Application.Common.Exceptions;
using SmartFarm.Application.Common.Interfaces;
using SmartFarm.Application.Features.CropGrowth;
using SmartFarm.Application.Features.Inventory;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;

namespace SmartFarm.Infrastructure.CropGrowth;

internal sealed partial class CropGrowthService(SmartFarmDbContext dbContext) : ICropGrowthService
{
    private static readonly EnvironmentalParameterCode[] CoreParameters =
        [EnvironmentalParameterCode.Temperature, EnvironmentalParameterCode.SoilMoisture, EnvironmentalParameterCode.AirHumidity, EnvironmentalParameterCode.Ph];

    public async Task<IReadOnlyList<CropView>> ListCropsAsync(Guid userId, Guid? tenantId, bool? systemDefined, CancellationToken ct)
    {
        var user = await EnsureUserAsync(userId, tenantId, false, ct);
        // Quản trị nền tảng thấy cả cây do các Farm tự thêm (nhãn "của Farm" ở giao diện); người dùng Farm chỉ thấy cây hệ thống và cây của tenant mình.
        var query = user.Role == UserRole.PlatformAdmin
            ? dbContext.Crops.AsNoTracking()
            : dbContext.Crops.AsNoTracking().Where(x => x.TenantId == null || x.TenantId == tenantId);
        if (systemDefined.HasValue) query = query.Where(x => x.IsSystemDefined == systemDefined.Value);
        return (await query.OrderBy(x => x.Name).ToListAsync(ct)).Select(x => x.ToView()).ToList();
    }

    public async Task<CropView> CreateCropAsync(Guid userId, Guid? tenantId, CreateCropCommand command, CancellationToken ct)
    {
        var user = await EnsureUserAsync(userId, tenantId, true, ct);
        var name = Required(command.Name, nameof(command.Name), 150);
        var scientific = command.ScientificName?.Trim();
        if (string.IsNullOrWhiteSpace(scientific))
        {
            scientific = name;
        }
        var normalized = Normalize(name);
        if (await dbContext.Crops.AnyAsync(x => (x.TenantId == null || x.TenantId == tenantId) && x.NormalizedName == normalized, ct))
            throw new ResourceConflictException("A Crop with this name already exists in the visible catalog.");
        var isSystemDefined = user.Role == UserRole.PlatformAdmin || tenantId == null;
        var crop = new Crop
        {
            TenantId = isSystemDefined ? null : tenantId,
            CreatedByUserId = userId,
            Name = name,
            NormalizedName = normalized,
            ScientificName = scientific,
            Description = Optional(command.Description, 4000),
            IsSystemDefined = isSystemDefined,
            Category = Optional(command.Category, 100),
            GrowthCycleDays = command.GrowthCycleDays,
            OptimalTemperatureMin = command.OptimalTemperatureMin,
            OptimalTemperatureMax = command.OptimalTemperatureMax,
            OptimalSoilMoistureMin = command.OptimalSoilMoistureMin,
            OptimalSoilMoistureMax = command.OptimalSoilMoistureMax,
            OptimalPhMin = command.OptimalPhMin,
            OptimalPhMax = command.OptimalPhMax,
            OptimalEcMin = command.OptimalEcMin,
            OptimalEcMax = command.OptimalEcMax,
            OptimalLux = command.OptimalLux,
            CalendarIrrigationPlan = command.CalendarIrrigationPlan
        };
        dbContext.Crops.Add(crop); await dbContext.SaveChangesAsync(ct); return crop.ToView();
    }

    public async Task<CropView> UpdateCropAsync(Guid userId, Guid? tenantId, Guid cropId, UpdateCropCommand command, CancellationToken ct)
    {
        var user = await EnsureUserAsync(userId, tenantId, true, ct);
        var crop = await dbContext.Crops.SingleOrDefaultAsync(x => x.Id == cropId && (user.Role == UserRole.PlatformAdmin || x.TenantId == tenantId), ct)
            ?? throw new ResourceNotFoundException("Crop was not found.");
        var name = Required(command.Name, nameof(command.Name), 150);
        var normalized = Normalize(name);
        if (await dbContext.Crops.AnyAsync(x => x.Id != cropId && (x.TenantId == null || x.TenantId == tenantId) && x.NormalizedName == normalized, ct))
            throw new ResourceConflictException("A Crop with this name already exists in the visible catalog.");
        crop.Name = name;
        crop.NormalizedName = normalized;
        if (!string.IsNullOrWhiteSpace(command.ScientificName)) crop.ScientificName = command.ScientificName.Trim();
        crop.Description = Optional(command.Description, 4000);
        crop.Category = Optional(command.Category, 100);
        crop.GrowthCycleDays = command.GrowthCycleDays;
        crop.OptimalTemperatureMin = command.OptimalTemperatureMin;
        crop.OptimalTemperatureMax = command.OptimalTemperatureMax;
        crop.OptimalSoilMoistureMin = command.OptimalSoilMoistureMin;
        crop.OptimalSoilMoistureMax = command.OptimalSoilMoistureMax;
        crop.OptimalPhMin = command.OptimalPhMin;
        crop.OptimalPhMax = command.OptimalPhMax;
        crop.OptimalEcMin = command.OptimalEcMin;
        crop.OptimalEcMax = command.OptimalEcMax;
        crop.OptimalLux = command.OptimalLux;
        if (command.CalendarIrrigationPlan != null) crop.CalendarIrrigationPlan = command.CalendarIrrigationPlan;
        await dbContext.SaveChangesAsync(ct);
        return crop.ToView();
    }

    public async Task DeleteCropAsync(Guid userId, Guid? tenantId, Guid cropId, CancellationToken ct)
    {
        var user = await EnsureUserAsync(userId, tenantId, true, ct);
        var crop = await dbContext.Crops.SingleOrDefaultAsync(x => x.Id == cropId && (user.Role == UserRole.PlatformAdmin || x.TenantId == tenantId), ct)
            ?? throw new ResourceNotFoundException("Crop was not found.");
        var hasProfiles = await dbContext.GrowthProfiles.AnyAsync(p => p.CropId == cropId, ct);
        var hasVarieties = await dbContext.CropVarieties.AnyAsync(v => v.CropId == cropId, ct);
        var hasSeasons = await dbContext.PlantingSeasons.AnyAsync(s => s.CropId == cropId, ct);
        var hasZones = await dbContext.Zones.AnyAsync(z => z.CropId == cropId, ct);
        var hasMaterials = await dbContext.MaterialRequirementLinks.AnyAsync(m => m.CropId == cropId, ct);
        if (hasProfiles || hasVarieties || hasSeasons || hasZones || hasMaterials)
        {
            throw new ResourceConflictException("Không thể xóa cây trồng này vì đang có Hồ sơ sinh trưởng, Giống cây, Mùa vụ, Khu vực hoặc Định mức vật tư liên kết.");
        }

        dbContext.Crops.Remove(crop);
        await dbContext.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<VarietyView>> ListVarietiesAsync(Guid userId, Guid? tenantId, Guid cropId, CancellationToken ct)
    {
        await EnsureUserAsync(userId, tenantId, false, ct); await VisibleCropAsync(cropId, tenantId, ct);
        var rows = await dbContext.CropVarieties.AsNoTracking().Where(x => x.CropId == cropId && (x.TenantId == null || x.TenantId == tenantId)).OrderBy(x => x.Name).ToListAsync(ct);
        return rows.Select(x => x.ToView()).ToList();
    }

    public async Task<IReadOnlyList<VarietyView>> ListAllVarietiesAsync(Guid userId, Guid? tenantId, CancellationToken ct)
    {
        await EnsureUserAsync(userId, tenantId, false, ct);
        var rows = await dbContext.CropVarieties
            .AsNoTracking()
            .Where(x => x.Crop.TenantId == null || x.Crop.TenantId == tenantId)
            .Where(x => x.TenantId == null || x.TenantId == tenantId)
            .OrderBy(x => x.Name)
            .ToListAsync(ct);
        return rows.Select(x => x.ToView()).ToList();
    }

    public async Task<VarietyView> CreateVarietyAsync(Guid userId, Guid? tenantId, Guid cropId, CreateVarietyCommand command, CancellationToken ct)
    {
        var user = await EnsureUserAsync(userId, tenantId, true, ct); await VisibleCropAsync(cropId, tenantId, ct);
        var name = Required(command.Name, nameof(command.Name), 150); var normalized = Normalize(name);
        if (await dbContext.CropVarieties.AnyAsync(x => x.CropId == cropId && (x.TenantId == null || x.TenantId == tenantId) && x.NormalizedName == normalized, ct))
            throw new ResourceConflictException("A Variety with this name already exists for the Crop.");
        var isSystemDefined = user.Role == UserRole.PlatformAdmin || tenantId == null;
        var variety = new CropVariety { CropId = cropId, TenantId = isSystemDefined ? null : tenantId, CreatedByUserId = userId, Name = name, NormalizedName = normalized, Description = Optional(command.Description, 4000), IsSystemDefined = isSystemDefined };
        dbContext.CropVarieties.Add(variety); await dbContext.SaveChangesAsync(ct); return variety.ToView();
    }

    public async Task<IReadOnlyList<GrowthProfileView>> ListProfilesAsync(Guid userId, Guid? tenantId, Guid cropId, Guid? varietyId, CancellationToken ct)
    {
        await EnsureUserAsync(userId, tenantId, false, ct); await VisibleCropAsync(cropId, tenantId, ct);
        var query = ProfileQuery().Where(x => x.CropId == cropId && (x.TenantId == null || x.TenantId == tenantId));
        if (varietyId.HasValue) query = query.Where(x => x.VarietyId == null || x.VarietyId == varietyId);
        return (await query.AsNoTracking().OrderByDescending(x => x.IsDefault).ThenBy(x => x.Name).ToListAsync(ct)).Select(x => x.ToView()).ToList();
    }

        public async Task<IReadOnlyList<GrowthProfileView>> ListAllProfilesAsync(Guid userId, Guid? tenantId, Guid? cropId, Guid? varietyId, bool? isSystemDefined, string? search, CancellationToken ct)
    {
        await EnsureUserAsync(userId, tenantId, false, ct);
        var query = ProfileQuery().Where(x => x.TenantId == null || x.TenantId == tenantId);
        if (cropId.HasValue) query = query.Where(x => x.CropId == cropId.Value);
        if (varietyId.HasValue) query = query.Where(x => x.VarietyId == null || x.VarietyId == varietyId.Value);
        if (isSystemDefined.HasValue) query = query.Where(x => x.IsSystemDefined == isSystemDefined.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToUpperInvariant();
            query = query.Where(x => x.NormalizedName.Contains(term) || x.Crop.NormalizedName.Contains(term));
        }

        return (await query.AsNoTracking().OrderByDescending(x => x.IsDefault).ThenBy(x => x.Name).ToListAsync(ct))
            .Select(x => x.ToView()).ToList();
    }

public async Task<GrowthProfileView> CreateProfileAsync(Guid userId, Guid? tenantId, CreateGrowthProfileCommand command, CancellationToken ct)
    {
        var user = await EnsureUserAsync(userId, tenantId, true, ct); await VisibleCropAsync(command.CropId, tenantId, ct);
        if (command.VarietyId.HasValue) await VisibleVarietyAsync(command.VarietyId.Value, command.CropId, tenantId, ct);
        if (command.SourceProfileId.HasValue == (command.Stages is { Count: > 0 }))
            throw new RequestValidationException("sourceProfileId", "Provide exactly one of sourceProfileId or stages.");
        var name = Required(command.Name, nameof(command.Name), 200); var normalized = Normalize(name);
        var isSystemDefined = user.Role == UserRole.PlatformAdmin || tenantId == null;
        var effectiveTenantId = isSystemDefined ? null : tenantId;
        if (await dbContext.GrowthProfiles.AnyAsync(x => x.TenantId == effectiveTenantId && x.CropId == command.CropId && x.VarietyId == command.VarietyId && x.NormalizedName == normalized, ct))
            throw new ResourceConflictException("A Growth Profile with this name already exists.");
        GrowthProfile profile;
        // Owner không tự dựng profile từ đầu: chỉ sao chép profile hệ thống rồi chỉnh bản sao của trang trại mình.
        if (!isSystemDefined && !command.SourceProfileId.HasValue)
            throw new RequestValidationException("sourceProfileId", "Chủ trang trại chỉ có thể sao chép một profile hệ thống để chỉnh sửa.");
        if (command.SourceProfileId.HasValue)
        {
            var source = await ProfileWithScheduleQuery().AsNoTracking().SingleOrDefaultAsync(x => x.Id == command.SourceProfileId && x.TenantId == null, ct)
                ?? throw new ResourceNotFoundException("System Growth Profile was not found.");
            if (source.CropId != command.CropId || source.VarietyId != command.VarietyId) throw new RequestValidationException("sourceProfileId", "Source Profile does not match Crop and Variety.");
            profile = Clone(source, userId, isSystemDefined ? Guid.Empty : tenantId!.Value, name, command.Description, command.IsDefault);
            if (isSystemDefined) { profile.TenantId = null; profile.IsSystemDefined = true; }
        }
        else
        {
            ValidateStages(command.Stages!);
            profile = new GrowthProfile { CropId = command.CropId, VarietyId = command.VarietyId, TenantId = isSystemDefined ? null : tenantId, CreatedByUserId = userId, Name = name, NormalizedName = normalized, Description = Optional(command.Description, 4000), IsDefault = command.IsDefault, IsSystemDefined = isSystemDefined };
            AddStages(profile, command.Stages!);
        }
        await using var tx = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (profile.IsDefault) await UnsetDefaultsAsync(profile.TenantId, profile.CropId, profile.VarietyId, ct);
        dbContext.GrowthProfiles.Add(profile); await dbContext.SaveChangesAsync(ct); await tx.CommitAsync(ct); return profile.ToView();
    }

    public async Task<GrowthProfileView> UpdateProfileAsync(Guid userId, Guid? tenantId, Guid profileId, UpdateGrowthProfileCommand command, CancellationToken ct)
    {
        var user = await EnsureUserAsync(userId, tenantId, true, ct);
        // PlatformAdmin sửa profile hệ thống; profile của tenant chỉ sửa trong đúng tenant đó.
        var profile = await ProfileQuery().SingleOrDefaultAsync(x => x.Id == profileId
                && (x.TenantId == tenantId || (x.TenantId == null && user.Role == UserRole.PlatformAdmin)), ct)
            ?? throw new ResourceNotFoundException("Growth Profile was not found.");

        var name = Required(command.Name, nameof(command.Name), 200); var normalized = Normalize(name);
        if (await dbContext.GrowthProfiles.AnyAsync(x => x.Id != profileId && x.TenantId == profile.TenantId && x.CropId == profile.CropId
                && x.VarietyId == profile.VarietyId && x.NormalizedName == normalized, ct))
            throw new ResourceConflictException("A Growth Profile with this name already exists.");

        await using var tx = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        // Mỗi cây/giống chỉ có một profile mặc định: đặt mặc định thì bỏ cờ ở các profile khác cùng phạm vi.
        if (command.IsDefault && !profile.IsDefault) await UnsetDefaultsAsync(profile.TenantId, profile.CropId, profile.VarietyId, ct);
        profile.Name = name;
        profile.NormalizedName = normalized;
        profile.Description = Optional(command.Description, 4000);
        profile.IsDefault = command.IsDefault;
        profile.UpdatedAtUtc = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return profile.ToView();
    }

    public async Task<GrowthProfileView> GetProfileAsync(Guid userId, Guid? tenantId, Guid profileId, CancellationToken ct)
    {
        await EnsureUserAsync(userId, tenantId, false, ct);
        var profile = await ProfileQuery().AsNoTracking().SingleOrDefaultAsync(x => x.Id == profileId && (x.TenantId == null || x.TenantId == tenantId), ct)
            ?? throw new ResourceNotFoundException("Growth Profile was not found in the visible catalog.");
        return profile.ToView();
    }

    public async Task<StageDurationView> UpdateStageDurationAsync(Guid userId, Guid? tenantId, Guid stageId, int durationDays, CancellationToken ct)
    {
        var user = await EnsureUserAsync(userId, tenantId, true, ct);
        if (durationDays is < 1 or > 365) throw new RequestValidationException(nameof(durationDays), "Số ngày của giai đoạn phải từ 1 đến 365.");
        var stage = await dbContext.GrowthStages.Include(x => x.GrowthProfile).SingleOrDefaultAsync(x => x.Id == stageId
                && (x.GrowthProfile.TenantId == tenantId || (x.GrowthProfile.TenantId == null && user.Role == UserRole.PlatformAdmin)), ct)
            ?? throw new ResourceNotFoundException("Growth Stage was not found.");
        // Chỉ đổi kế hoạch của profile; vụ đang chạy giữ nguyên các giai đoạn của nó.
        stage.DurationDays = durationDays; stage.UpdatedAtUtc = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(ct);
        return new(stage.GrowthProfileId, stage.Id, stage.DurationDays);
    }

    public async Task<GrowthStageView> AddStageAsync(Guid userId, Guid? tenantId, Guid profileId, AddStageCommand command, CancellationToken ct)
    {
        var user = await EnsureUserAsync(userId, tenantId, true, ct);
        var name = Required(command.Name, nameof(command.Name), 150);
        if (command.DurationDays is < 1 or > 365) throw new RequestValidationException(nameof(command.DurationDays), "Số ngày của giai đoạn phải từ 1 đến 365.");
        var profile = await dbContext.GrowthProfiles.Include(x => x.Stages).ThenInclude(x => x.Requirements)
            .SingleOrDefaultAsync(x => x.Id == profileId && (x.TenantId == tenantId || (x.TenantId == null && user.Role == UserRole.PlatformAdmin)), ct)
            ?? throw new ResourceNotFoundException("Growth Profile was not found.");
        var normalized = Normalize(name);
        if (profile.Stages.Any(x => Normalize(x.Name) == normalized)) throw new ResourceConflictException("Hồ sơ đã có giai đoạn trùng tên.");
        var count = profile.Stages.Count;
        var order = command.InsertAtOrder ?? count + 1;
        if (order < 1 || order > count + 1) throw new RequestValidationException(nameof(command.InsertAtOrder), $"Vị trí giai đoạn phải từ 1 đến {count + 1}.");

        await using var tx = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var toShift = profile.Stages.Where(x => x.StageOrder >= order).OrderByDescending(x => x.StageOrder).ToList();
        if (toShift.Count > 0)
        {
            // Chỉ mục duy nhất (hồ sơ, thứ tự): đưa các giai đoạn sau ra vùng tạm trước, rồi mới đặt thứ tự cuối cùng.
            foreach (var s in toShift) s.StageOrder += 1000;
            await dbContext.SaveChangesAsync(ct);
            foreach (var s in toShift) { s.StageOrder = s.StageOrder - 1000 + 1; s.UpdatedAtUtc = DateTime.UtcNow; }
            await dbContext.SaveChangesAsync(ct);
        }
        var stage = new GrowthStage { GrowthProfileId = profile.Id, Name = name, StageOrder = order, DurationDays = command.DurationDays, Description = Optional(command.Description, 4000) };
        dbContext.GrowthStages.Add(stage);
        profile.UpdatedAtUtc = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return stage.ToView();
    }

    public async Task<RequirementUpdateView> UpdateRequirementsAsync(Guid userId, Guid? tenantId, Guid stageId, IReadOnlyList<RequirementInput> requirements, CancellationToken ct)
    {
        var user = await EnsureUserAsync(userId, tenantId, true, ct); ValidateRequirements(requirements, false);
        var stage = await dbContext.GrowthStages.Include(x => x.Requirements).Include(x => x.GrowthProfile).SingleOrDefaultAsync(x => x.Id == stageId, ct)
            ?? throw new ResourceNotFoundException("Growth Stage was not found.");
        var cloned = false;
        if (stage.GrowthProfile.IsSystemDefined)
        {
            if (user.Role == UserRole.PlatformAdmin)
            {
                // PlatformAdmin directly updates system profile requirements
            }
            else
            {
                var source = await ProfileWithScheduleQuery().AsNoTracking().SingleAsync(x => x.Id == stage.GrowthProfileId, ct);
                // Bản sao "Custom" của Tenant, KHÔNG phải bản sao riêng của một vụ (bản sao của vụ cũng có SourceProfileId = hồ sơ hệ thống):
                // sửa hồ sơ mẫu không được làm đổi ngưỡng của vụ đang chạy.
                var profile = await ProfileQuery()
                    .Where(x => x.TenantId == tenantId && x.SourceProfileId == source.Id && !dbContext.PlantingSeasons.Any(s => s.GrowthProfileId == x.Id))
                    .OrderBy(x => x.CreatedAtUtc).FirstOrDefaultAsync(ct);
                if (profile is null)
                {
                    var baseName = source.Name + " - Custom";
                    var candidateName = baseName;
                    var suffix = 2;
                    while (await dbContext.GrowthProfiles.AnyAsync(x => x.TenantId == tenantId && x.CropId == source.CropId && x.VarietyId == source.VarietyId && x.NormalizedName == Normalize(candidateName), ct))
                    {
                        candidateName = $"{baseName} {suffix++}";
                    }
                    profile = Clone(source, userId, tenantId!.Value, candidateName, source.Description, false);
                    dbContext.GrowthProfiles.Add(profile);
                    await dbContext.SaveChangesAsync(ct);
                    cloned = true;
                }
                stage = profile.Stages.Single(x => x.StageOrder == stage.StageOrder);
            }
        }
        else if (user.Role != UserRole.PlatformAdmin && stage.GrowthProfile.TenantId != tenantId) throw new ResourceNotFoundException("Growth Stage was not found in the current Tenant.");
        foreach (var input in requirements)
        {
            var item = stage.Requirements.SingleOrDefault(x => x.ParameterCode == input.ParameterCode);
            if (item is null) { item = new EnvironmentalRequirement { ParameterCode = input.ParameterCode }; stage.Requirements.Add(item); }
            item.MinValue = input.MinValue; item.MaxValue = input.MaxValue; item.TargetValue = input.TargetValue; item.Unit = Required(input.Unit, "unit", 30);
        }
        await SyncSeasonsOnStageAsync(stage, requirements.Select(x => x.ParameterCode).ToList(), ct);
        await dbContext.SaveChangesAsync(ct);
        return new(stage.GrowthProfileId, stage.Id, cloned, stage.Requirements.OrderBy(x => x.ParameterCode).Select(x => x.ToView()).ToList());
    }

    public async Task<IReadOnlyList<PlantingSeasonView>> ListSeasonsAsync(Guid userId, Guid tenantId, Guid zoneId, CancellationToken ct)
    {
        await EnsureZoneReadAsync(userId, tenantId, zoneId, ct);
        return await dbContext.PlantingSeasons.Where(x => x.ZoneId == zoneId).ReadViewsAsync(ct);
    }

    public async Task<PlantingSeasonView> CreateSeasonAsync(Guid userId, Guid tenantId, Guid zoneId, CreatePlantingSeasonCommand command, CancellationToken ct)
    {
        await EnsureUserAsync(userId, tenantId, true, ct); await EnsureZoneOwnerAsync(tenantId, zoneId, ct);
        var name = Required(command.Name, nameof(command.Name), 200);
        if (command.ExpectedEndDate < command.StartDate.AddDays(20)) throw new RequestValidationException(nameof(command.ExpectedEndDate), "Ngày kết thúc dự kiến phải sau ngày bắt đầu ít nhất 20 ngày.");
        // Vụ tạo ra là InProgress ngay nên ngày bắt đầu không được ở tương lai (cho lệch múi giờ tối đa 1 ngày so với UTC).
        if (command.StartDate > DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1)) throw new RequestValidationException(nameof(command.StartDate), "Ngày bắt đầu không được ở tương lai: vụ tạo ra ở trạng thái đang canh tác ngay (chưa hỗ trợ tạo vụ dự kiến). Hãy chọn ngày bắt đầu là hôm nay hoặc trước đó.");
        await VisibleCropAsync(command.CropId, tenantId, ct); if (command.VarietyId.HasValue) await VisibleVarietyAsync(command.VarietyId.Value, command.CropId, tenantId, ct);
        var profile = await ProfileWithScheduleQuery().SingleOrDefaultAsync(x => x.Id == command.GrowthProfileId && (x.TenantId == null || x.TenantId == tenantId), ct) ?? throw new ResourceNotFoundException("Growth Profile was not found.");
        if (profile.CropId != command.CropId || profile.VarietyId != command.VarietyId) throw new RequestValidationException(nameof(command.GrowthProfileId), "Hồ sơ canh tác không khớp cây/giống đã chọn: hồ sơ riêng của một giống chỉ dùng với đúng giống đó, hồ sơ chung (không nêu giống) chỉ dùng khi không chọn giống. Hãy chọn lại hồ sơ cho cây/giống này.");
        var first = profile.Stages.OrderBy(x => x.StageOrder).FirstOrDefault() ?? throw new ResourceConflictException("Growth Profile has no stages.");
        if (command.FarmingSeasonId.HasValue) await EnsureLinkableFarmingSeasonAsync(command.FarmingSeasonId.Value, tenantId, ct);
        await using var tx = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var running = await dbContext.PlantingSeasons.AsNoTracking().Where(x => x.ZoneId == zoneId && x.Status == PlantingSeasonStatus.InProgress).Select(x => new { x.Name, x.StartDate }).FirstOrDefaultAsync(ct);
        if (running is not null) throw new ResourceConflictException($"Zone đang có vụ “{running.Name}” đang canh tác (từ {running.StartDate:dd/MM/yyyy}). Hệ thống không tự đóng vụ đang chạy: hãy kết thúc vụ đó (Zone → Vụ trồng → Kết thúc) rồi tạo vụ mới.");
        // Cây của Zone là thuộc tính riêng: vụ InProgress phải cùng cây với Zone. Đổi (hoặc gán) cây Zone chỉ khi Owner xác nhận rõ ràng (SetZoneCrop), trong cùng giao dịch.
        // Mỗi Zone chỉ có một vụ trong một mùa vụ.
        if (command.FarmingSeasonId.HasValue && await dbContext.PlantingSeasons.AnyAsync(x => x.ZoneId == zoneId && x.FarmingSeasonId == command.FarmingSeasonId && x.Status != PlantingSeasonStatus.Cancelled, ct))
            throw new ResourceConflictException("Zone đã thuộc mùa vụ này.");
        var zone = await dbContext.Zones.SingleAsync(x => x.Id == zoneId, ct);
        if (zone.Status == ZoneStatus.Archived || zone.ArchivedAtUtc.HasValue)
            throw new ResourceConflictException("Zone đã lưu trữ nên không thể tạo hoặc bắt đầu vụ trồng.");
        var latestCompletedEnd = await dbContext.PlantingSeasons.AsNoTracking()
            .Where(x => x.ZoneId == zoneId && x.Status == PlantingSeasonStatus.Completed && x.ActualEndDate != null)
            .OrderByDescending(x => x.ActualEndDate)
            .Select(x => x.ActualEndDate)
            .FirstOrDefaultAsync(ct);
        if (latestCompletedEnd.HasValue && command.StartDate < latestCompletedEnd.Value)
            throw new RequestValidationException(nameof(command.StartDate), $"Ngày bắt đầu vụ mới ({command.StartDate:dd/MM/yyyy}) không được trước ngày kết thúc của vụ đã hoàn thành gần nhất ({latestCompletedEnd.Value:dd/MM/yyyy}).");
        // Chỉ coi là khác cây khi khác loài cây, hoặc cả hai cùng nêu giống mà giống khác nhau. Vụ dùng hồ sơ chung của cây (không nêu giống) không mâu thuẫn với giống của Zone.
        var conflicts = zone.CropId != command.CropId || (zone.CropVarietyId.HasValue && command.VarietyId.HasValue && zone.CropVarietyId != command.VarietyId);
        var fillsVariety = zone.CropId == command.CropId && !zone.CropVarietyId.HasValue && command.VarietyId.HasValue;
        if (zone.CropId.HasValue && conflicts && !command.SetZoneCrop)
            throw new ResourceConflictException("Cây/giống của vụ khác cây/giống hiện tại của Zone. Hãy xác nhận đổi cây của Zone (setZoneCrop) hoặc chọn đúng cây của Zone.");
        if (!zone.CropId.HasValue || fillsVariety || (conflicts && command.SetZoneCrop)) { zone.CropId = command.CropId; zone.CropVarietyId = command.VarietyId; }
        profile = Clone(profile, userId, tenantId, $"{profile.Name[..Math.Min(profile.Name.Length, 100)]} · {zone.Name[..Math.Min(zone.Name.Length, 40)]} · {Guid.NewGuid():N}", profile.Description, false);
        dbContext.GrowthProfiles.Add(profile);
        first = profile.Stages.OrderBy(x => x.StageOrder).First();
        zone.GrowthProfileId = profile.Id;
        var season = new PlantingSeason { ZoneId = zoneId, CropId = command.CropId, VarietyId = command.VarietyId, GrowthProfileId = profile.Id, CurrentGrowthStageId = first.Id, Name = name, StartDate = command.StartDate, ExpectedEndDate = command.ExpectedEndDate, FarmingSeasonId = command.FarmingSeasonId };
        ApplyRequirements(season, first); dbContext.PlantingSeasons.Add(season); await dbContext.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return (await SeasonQuery().AsNoTracking().SingleAsync(x => x.Id == season.Id, ct)).ToView();
    }

    public async Task<BulkCreateSeasonsResult> BulkCreateSeasonsAsync(Guid userId, Guid tenantId, BulkCreateSeasonsCommand command, CancellationToken ct)
    {
        await EnsureUserAsync(userId, tenantId, true, ct);
        if (command.Zones.Count is 0 or > 50) throw new RequestValidationException(nameof(command.Zones), "Chọn từ 1 đến 50 Zone.");
        var zoneIds = command.Zones.Select(x => x.ZoneId).Distinct().ToList();
        if (zoneIds.Count != command.Zones.Count) throw new RequestValidationException(nameof(command.Zones), "Một Zone chỉ được chọn một lần.");
        var prefix = Required(command.NamePrefix, nameof(command.NamePrefix), 150);
        await EnsureLinkableFarmingSeasonAsync(command.FarmingSeasonId, tenantId, ct);
        await VisibleCropAsync(command.CropId, tenantId, ct); if (command.VarietyId.HasValue) await VisibleVarietyAsync(command.VarietyId.Value, command.CropId, tenantId, ct);
        var profile = await ProfileWithScheduleQuery().SingleOrDefaultAsync(x => x.Id == command.GrowthProfileId && (x.TenantId == null || x.TenantId == tenantId), ct) ?? throw new ResourceNotFoundException("Growth Profile was not found.");
        if (profile.CropId != command.CropId || profile.VarietyId != command.VarietyId) throw new RequestValidationException(nameof(command.GrowthProfileId), "Hồ sơ canh tác không khớp cây/giống đã chọn: hồ sơ riêng của một giống chỉ dùng với đúng giống đó, hồ sơ chung (không nêu giống) chỉ dùng khi không chọn giống. Hãy chọn lại hồ sơ cho cây/giống này.");
        var first = profile.Stages.OrderBy(x => x.StageOrder).FirstOrDefault() ?? throw new ResourceConflictException("Growth Profile has no stages.");

        // Kiểm tra và tạo trong cùng một giao dịch để hai Owner không tạo trùng cùng lúc cho một Zone.
        await using var tx = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var zones = await dbContext.Zones.Include(x => x.Field).ThenInclude(x => x.Farm)
            .Where(x => zoneIds.Contains(x.Id) && x.Field.Farm.TenantId == tenantId).ToDictionaryAsync(x => x.Id, ct);
        var existing = (await dbContext.PlantingSeasons.AsNoTracking()
            .Where(x => zoneIds.Contains(x.ZoneId) && x.Status != PlantingSeasonStatus.Cancelled)
            .Select(x => new { x.ZoneId, x.Status, x.Name, x.FarmingSeasonId }).ToListAsync(ct)).ToLookup(x => x.ZoneId);
        var latestStart = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1);

        var plan = new List<(BulkSeasonZoneItem Item, Zone? Zone, List<string> Problems, DateOnly Start, DateOnly End)>();
        foreach (var item in command.Zones)
        {
            var problems = new List<string>();
            var start = item.StartDate ?? command.StartDate; var end = item.ExpectedEndDate ?? command.ExpectedEndDate;
            // Zone ngoài tenant và Zone không tồn tại cùng một thông báo để không lộ dữ liệu.
            if (!zones.TryGetValue(item.ZoneId, out var zone)) problems.Add("Zone không tồn tại trong trang trại của bạn.");
            else
            {
                if (zone.Status == ZoneStatus.Archived || zone.ArchivedAtUtc.HasValue) problems.Add("Zone đã lưu trữ.");
                foreach (var s in existing[zone.Id])
                {
                    // Mỗi Zone chỉ có một vụ trong một mùa vụ, và không có vụ đang canh tác hay vụ dự kiến của mùa vụ khác.
                    if (s.Status == PlantingSeasonStatus.InProgress) problems.Add($"Zone đang có vụ “{s.Name}” đang canh tác.");
                    else if (s.FarmingSeasonId == command.FarmingSeasonId) problems.Add("Zone đã thuộc mùa vụ này.");
                    else if (s.Status == PlantingSeasonStatus.Planned) problems.Add($"Zone đã có vụ dự kiến “{s.Name}” thuộc mùa vụ khác.");
                }
                var differs = zone.CropId != command.CropId || (zone.CropVarietyId.HasValue && command.VarietyId.HasValue && zone.CropVarietyId != command.VarietyId);
                // Zone chưa có cây thì vụ mới gán cây; Zone đang có cây khác thì Owner phải xác nhận đổi.
                if (differs && zone.CropId.HasValue && !item.SetZoneCrop) problems.Add("Zone đang gán cây khác; cần xác nhận đổi cây của Zone.");
            }
            if (start > latestStart) problems.Add("Ngày bắt đầu không được ở tương lai.");
            if (end < start.AddDays(20)) problems.Add("Ngày kết thúc dự kiến phải sau ngày bắt đầu ít nhất 20 ngày.");
            plan.Add((item, zone, problems.Distinct().ToList(), start, end));
        }

        var validCount = plan.Count(x => x.Problems.Count == 0);
        var results = plan.Select(x => new BulkSeasonZoneResult(x.Item.ZoneId, x.Zone?.Name, x.Problems.Count == 0, x.Problems, null)).ToList();
        var invalidCount = plan.Count - validCount;
        if (command.DryRun || validCount == 0 || (invalidCount > 0 && !command.SkipInvalid))
            return new(false, command.DryRun, validCount, invalidCount, results);

        var createdIds = new Dictionary<Guid, Guid>();
        foreach (var x in plan.Where(p => p.Problems.Count == 0))
        {
            var zone = x.Zone!;
            if (!zone.CropId.HasValue || (zone.CropId == command.CropId && !zone.CropVarietyId.HasValue && command.VarietyId.HasValue) || (x.Item.SetZoneCrop && (zone.CropId != command.CropId || (zone.CropVarietyId.HasValue && command.VarietyId.HasValue && zone.CropVarietyId != command.VarietyId)))) { zone.CropId = command.CropId; zone.CropVarietyId = command.VarietyId; }
            var zoneProfile = Clone(profile, userId, tenantId, $"{profile.Name[..Math.Min(profile.Name.Length, 100)]} · {zone.Name[..Math.Min(zone.Name.Length, 40)]} · {Guid.NewGuid():N}", profile.Description, false);
            dbContext.GrowthProfiles.Add(zoneProfile);
            var zoneFirst = zoneProfile.Stages.OrderBy(s => s.StageOrder).First();
            zone.GrowthProfileId = zoneProfile.Id;
            var name = $"{prefix} - {zone.Name}"; if (name.Length > 200) name = name[..200];
            var season = new PlantingSeason { ZoneId = zone.Id, CropId = command.CropId, VarietyId = command.VarietyId, GrowthProfileId = zoneProfile.Id, CurrentGrowthStageId = zoneFirst.Id, Name = name, StartDate = x.Start, ExpectedEndDate = x.End, FarmingSeasonId = command.FarmingSeasonId };
            ApplyRequirements(season, zoneFirst); dbContext.PlantingSeasons.Add(season);
            createdIds[zone.Id] = season.Id;
        }
        await dbContext.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        results = results.Select(r => createdIds.TryGetValue(r.ZoneId, out var id) ? r with { PlantingSeasonId = id } : r).ToList();
        return new(true, false, validCount, invalidCount, results);
    }

    public async Task<PlantingSeasonView> GetSeasonAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, CancellationToken ct)
    {
        await EnsureZoneReadAsync(userId, tenantId, zoneId, ct);
        var season = await SeasonQuery().AsNoTracking().SingleOrDefaultAsync(x => x.Id == seasonId && x.ZoneId == zoneId, ct) ?? throw new ResourceNotFoundException("Planting Season was not found under this Zone."); return season.ToView();
    }

    public async Task<PlantingSeasonView> TransitionStageAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, TransitionStageCommand command, CancellationToken ct)
    {
        await EnsureUserAsync(userId, tenantId, true, ct);
        var season = await SeasonQuery().SingleOrDefaultAsync(x => x.Id == seasonId && x.ZoneId == zoneId && x.Zone.Field.Farm.TenantId == tenantId, ct) ?? throw new ResourceNotFoundException("Planting Season was not found under this Zone in the current Tenant.");
        if (season.Status != PlantingSeasonStatus.InProgress) throw new ResourceConflictException("Only an InProgress season can change stage.");
        var stage = await dbContext.GrowthStages.Include(x => x.Requirements).SingleOrDefaultAsync(x => x.Id == command.GrowthStageId && x.GrowthProfileId == season.GrowthProfileId, ct) ?? throw new RequestValidationException(nameof(command.GrowthStageId), "Stage does not belong to the season Growth Profile.");
        if (stage.Id == season.CurrentGrowthStageId) throw new ResourceConflictException("Season is already in this stage.");
        await using var tx = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await ApplyStageTransitionAsync(season, stage, userId, Optional(command.Notes, 1000), ct);
        await tx.CommitAsync(ct); return season.ToView();
    }

    /// <summary>Ghi mốc chuyển giai đoạn và thay ngưỡng áp dụng của vụ bằng ngưỡng của giai đoạn mới (dùng chung cho chuyển tay và tự chuyển).</summary>
    private async Task ApplyStageTransitionAsync(PlantingSeason season, GrowthStage stage, Guid? userId, string? notes, CancellationToken ct,
        IReadOnlyList<SeasonAppliedRequirement>? keep = null)
    {
        var transition = new SeasonStageTransition { PlantingSeasonId = season.Id, PreviousGrowthStageId = season.CurrentGrowthStageId, CurrentGrowthStageId = stage.Id, ChangedByUserId = userId, Notes = notes };
        dbContext.SeasonStageTransitions.Add(transition);
        season.StageTransitions.Add(transition);
        season.CurrentGrowthStageId = stage.Id;
        season.CurrentGrowthStage = stage;
        dbContext.SeasonAppliedRequirements.RemoveRange(season.AppliedRequirements);
        await dbContext.SaveChangesAsync(ct);
        season.AppliedRequirements.Clear();
        ApplyRequirements(season, stage);
        foreach (var kept in keep ?? [])
        {
            var applied = season.AppliedRequirements.SingleOrDefault(x => x.ParameterCode == kept.ParameterCode);
            if (applied is null) { applied = new SeasonAppliedRequirement { ParameterCode = kept.ParameterCode }; season.AppliedRequirements.Add(applied); }
            applied.MinValue = kept.MinValue; applied.MaxValue = kept.MaxValue; applied.TargetValue = kept.TargetValue; applied.Unit = kept.Unit;
        }
        await dbContext.SaveChangesAsync(ct);
    }

    private static string ParameterLabel(EnvironmentalParameterCode code) => code switch
    {
        EnvironmentalParameterCode.Temperature => "nhiệt độ",
        EnvironmentalParameterCode.SoilMoisture => "độ ẩm đất",
        EnvironmentalParameterCode.AirHumidity => "độ ẩm không khí",
        EnvironmentalParameterCode.Ph => "pH",
        EnvironmentalParameterCode.LightIntensity => "ánh sáng",
        EnvironmentalParameterCode.Ec => "EC",
        _ => code.ToString()
    };

    /// <summary>
    /// Tự chuyển giai đoạn của vụ đang canh tác theo số ngày (giống lịch tưới theo ngày): chỉ tiến, không lùi. Nếu Owner đã tự
    /// chuyển giai đoạn kể từ ngày giai đoạn đích bắt đầu thì giữ lựa chọn của Owner cho tới mốc giai đoạn kế tiếp.
    /// </summary>
    public async Task<int> AdvanceSeasonStagesByDayAsync(DateTime nowUtc, CancellationToken ct)
    {
        var seasonIds = await dbContext.PlantingSeasons.AsNoTracking()
            .Where(x => x.Status == PlantingSeasonStatus.InProgress && x.Zone.ArchivedAtUtc == null).Select(x => x.Id).ToListAsync(ct);
        var advanced = 0;
        var failures = new List<Exception>();
        // Từng vụ xử lý riêng: một bản ghi lỗi dữ liệu không chặn các vụ khác; lỗi được gom lại để worker ghi log.
        foreach (var seasonId in seasonIds)
        {
            try { if (await AdvanceSeasonStageByDayAsync(seasonId, nowUtc, ct)) advanced++; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                dbContext.ChangeTracker.Clear();
                failures.Add(new InvalidOperationException($"Season {seasonId}: {ex.Message}", ex));
            }
        }
        if (failures.Count > 0) throw new AggregateException($"Tự chuyển giai đoạn lỗi ở {failures.Count} vụ (đã chuyển {advanced} vụ).", failures);
        return advanced;
    }

    private async Task<bool> AdvanceSeasonStageByDayAsync(Guid seasonId, DateTime nowUtc, CancellationToken ct)
    {
        {
            var season = await SeasonQuery()
                .Include(x => x.GrowthProfile).ThenInclude(x => x.Stages).ThenInclude(x => x.Requirements)
                .SingleAsync(x => x.Id == seasonId, ct);
            var timeZone = season.Zone.Field.Farm.TimeZone;
            var day = SeasonDayPlan.DayNumber(season, timeZone, nowUtc);
            var stages = season.GrowthProfile.Stages.OrderBy(x => x.StageOrder).ToList();
            var target = StageForDay(stages, day);
            var current = stages.FirstOrDefault(x => x.Id == season.CurrentGrowthStageId);
            if (target is null || current is null || target.StageOrder <= current.StageOrder) return false;

            var targetStartDay = stages.TakeWhile(x => x.Id != target.Id).Sum(x => x.DurationDays) + 1;
            var boundaryUtc = LocalMidnightUtc(season.StartDate.AddDays(targetStartDay - 1), timeZone);
            var lastChangeUtc = season.StageTransitions.Select(x => (DateTime?)x.CreatedAtUtc).Max();
            if (lastChangeUtc >= boundaryUtc) return false;

            await using var tx = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
            // Ngưỡng Owner đã tự chỉnh (khác ngưỡng mặc định của giai đoạn cũ), hoặc giai đoạn mới không có ngưỡng đó: giữ nguyên,
            // hệ thống không âm thầm ghi đè lựa chọn của Owner. Ngưỡng còn mặc định thì theo giai đoạn mới.
            var keep = season.AppliedRequirements.Where(a =>
            {
                var old = current.Requirements.FirstOrDefault(r => r.ParameterCode == a.ParameterCode);
                return !target.Requirements.Any(r => r.ParameterCode == a.ParameterCode)
                    || old is null || old.MinValue != a.MinValue || old.MaxValue != a.MaxValue || old.TargetValue != a.TargetValue;
            }).Select(a => new SeasonAppliedRequirement { ParameterCode = a.ParameterCode, MinValue = a.MinValue, MaxValue = a.MaxValue, TargetValue = a.TargetValue, Unit = a.Unit })
              .ToList();
            var notes = $"Tự chuyển theo kế hoạch: ngày {day} của vụ thuộc giai đoạn này (bắt đầu từ ngày {targetStartDay}).";
            if (keep.Count > 0) notes += $" Giữ ngưỡng đã tự chỉnh: {string.Join(", ", keep.Select(x => ParameterLabel(x.ParameterCode)))}.";
            await ApplyStageTransitionAsync(season, target, null, notes, ct, keep);
            if (tx is not null) await tx.CommitAsync(ct);
            return true;
        }
    }

    private static DateTime LocalMidnightUtc(DateOnly date, string timeZoneId)
    {
        TimeZoneInfo tz;
        try { tz = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { tz = TimeZoneInfo.Utc; }
        return TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), tz);
    }

    public async Task<PlantingSeasonView> CloseSeasonAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, CloseSeasonCommand command, CancellationToken ct)
    {
        using var operation = await SmartFarm.Infrastructure.Control.ControlExecutionGate.EnterAsync(ct);
        await EnsureUserAsync(userId, tenantId, true, ct);
        // Cùng khóa với thao tác ghi đợt thu hoạch: đợt ghi song song phải chờ, rồi thấy vụ đã kết thúc.
        await using var tx = await HarvestBatches.LockSeasonAsync(dbContext, seasonId, ct);
        var season = await SeasonQuery().SingleOrDefaultAsync(x => x.Id == seasonId && x.ZoneId == zoneId && x.Zone.Field.Farm.TenantId == tenantId, ct) ?? throw new ResourceNotFoundException("Planting Season was not found under this Zone in the current Tenant.");
        if (season.Status != PlantingSeasonStatus.InProgress) throw new ResourceConflictException("Only an InProgress season can be closed.");
        var farmToday = HarvestBatches.FarmToday(season.Zone.Field.Farm.TimeZone, DateTime.UtcNow);
        if (command.ActualEndDate < season.StartDate) throw new RequestValidationException(nameof(command.ActualEndDate), "Actual end date cannot precede start date.");
        if (command.ActualEndDate > farmToday) throw new RequestValidationException(nameof(command.ActualEndDate), "Ngày kết thúc thực tế không được ở tương lai.");
        if (command.ActualYieldKg < 0) throw new RequestValidationException(nameof(command.ActualYieldKg), "Yield cannot be negative.");
        await EnsureNoOpenSeasonTasksAsync(season.Id, ct);
        await EnsureEndDateCoversHarvestsAsync(season.Id, command.ActualEndDate, ct);
        season.ActualEndDate = command.ActualEndDate; season.CloseNotes = Optional(command.Notes, 1000); season.Status = PlantingSeasonStatus.Completed;
        season.IrrigationAutoSync = false; season.IrrigationAutoSyncActuatorId = null;
        if (command.ActualYieldKg.HasValue)
            await ApplyTotalYieldAsync(season, userId, command.ActualYieldKg.Value, command.ActualEndDate, command.Notes, ct);
        await ArchiveSeasonControlSchedulesAsync(season.Id, userId, ct);
        await ResolveSeasonAlertsAsync(season.Id, userId, ct);
        await SaveWithCloseMarkerAsync(season, ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return season.ToView();
    }

    public async Task<PlantingSeasonView> RecordSeasonYieldAsync(Guid userId, Guid tenantId, Guid zoneId, Guid seasonId, RecordSeasonYieldCommand command, CancellationToken ct)
    {
        using var operation = command.MarkCompleted ? await SmartFarm.Infrastructure.Control.ControlExecutionGate.EnterAsync(ct) : null;
        await EnsureZoneReadAsync(userId, tenantId, zoneId, ct);
        // Farmer được ghi sản lượng, nhưng kết thúc vụ chỉ dành cho FarmOwner (giống endpoint /close).
        if (command.MarkCompleted && await dbContext.AppUsers.AsNoTracking().Where(x => x.Id == userId).Select(x => x.Role).SingleAsync(ct) != UserRole.FarmOwner)
            throw new AuthorizationException("Only the Farm Owner can complete a planting season.");
        await using var tx = await HarvestBatches.LockSeasonAsync(dbContext, seasonId, ct);
        var season = await SeasonQuery().SingleOrDefaultAsync(x => x.Id == seasonId && x.ZoneId == zoneId && x.Zone.Field.Farm.TenantId == tenantId, ct) ?? throw new ResourceNotFoundException("Planting Season was not found under this Zone in the current Tenant.");
        if (command.ActualYieldKg < 0) throw new RequestValidationException(nameof(command.ActualYieldKg), "Yield cannot be negative.");
        // Chỉ vụ đang canh tác hoặc đã kết thúc mới có sản lượng; vụ đã kết thúc chỉ Owner được đính chính.
        if (season.Status is not (PlantingSeasonStatus.InProgress or PlantingSeasonStatus.Completed))
            throw new ResourceConflictException("Chỉ ghi sản lượng cho vụ đang canh tác hoặc đã kết thúc (vụ dự kiến/đã hủy không có thu hoạch).");
        if (season.Status == PlantingSeasonStatus.Completed
            && await dbContext.AppUsers.AsNoTracking().Where(x => x.Id == userId).Select(x => x.Role).SingleAsync(ct) is not (UserRole.FarmOwner or UserRole.PlatformAdmin))
            throw new AuthorizationException("Vụ đã kết thúc: chỉ chủ trang trại được sửa sản lượng.");
        var completing = command.MarkCompleted && season.Status == PlantingSeasonStatus.InProgress;
        var farmToday = HarvestBatches.FarmToday(season.Zone.Field.Farm.TimeZone, DateTime.UtcNow);
        var endDate = (completing || season.Status == PlantingSeasonStatus.Completed)
            ? (command.ActualEndDate ?? (completing ? (season.ActualEndDate ?? farmToday) : null))
            : null;
        if (endDate.HasValue && endDate.Value < season.StartDate)
            throw new RequestValidationException(nameof(command.ActualEndDate), "Actual end date cannot precede start date.");
        if (endDate.HasValue && endDate.Value > farmToday)
            throw new RequestValidationException(nameof(command.ActualEndDate), "Ngày kết thúc thực tế không được ở tương lai.");
        if (completing)
            await EnsureNoOpenSeasonTasksAsync(season.Id, ct);
        if (endDate.HasValue && (completing || season.Status == PlantingSeasonStatus.Completed))
            await EnsureEndDateCoversHarvestsAsync(season.Id, endDate.Value, ct);

        await ApplyTotalYieldAsync(season, userId, command.ActualYieldKg, endDate, command.Notes, ct);
        if (endDate.HasValue) season.ActualEndDate = endDate.Value;
        if (!string.IsNullOrWhiteSpace(command.Notes)) season.CloseNotes = Optional(command.Notes, 1000);
        if (completing)
        {
            season.Status = PlantingSeasonStatus.Completed;
            season.IrrigationAutoSync = false;
            season.IrrigationAutoSyncActuatorId = null;
            await ArchiveSeasonControlSchedulesAsync(season.Id, userId, ct);
            await ResolveSeasonAlertsAsync(season.Id, userId, ct);
            await SaveWithCloseMarkerAsync(season, ct);
        }
        else
            await dbContext.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return season.ToView();
    }

    /// <summary>
    /// Cách ghi cũ (một con số tổng, dùng khi đóng vụ). Vụ đã ghi theo đợt: tổng gửi lên phải đúng bằng tổng các đợt, nếu không
    /// từ chối để không ghi đè sản lượng theo đợt. Vụ chưa có đợt: con số > 0 trở thành một đợt thu hoạch.
    /// </summary>
    private async Task ApplyTotalYieldAsync(PlantingSeason season, Guid userId, decimal totalKg, DateOnly? date, string? notes, CancellationToken ct)
    {
        var active = await dbContext.SeasonHarvestBatches.Where(x => x.PlantingSeasonId == season.Id && x.ArchivedAtUtc == null).Select(x => x.QuantityKg).ToListAsync(ct);
        if (active.Count > 0)
        {
            if (active.Sum() != totalKg)
                throw new ResourceConflictException($"Vụ đã ghi sản lượng theo {active.Count} đợt (tổng {active.Sum():0.##} kg). Hãy thêm hoặc sửa đợt thu hoạch thay vì nhập lại tổng.");
            return;
        }
        season.ActualYieldKg = totalKg;
        if (totalKg <= 0) { RecordHarvest(season.Id, userId, totalKg, notes); return; }
        var timeZone = await dbContext.Zones.Where(x => x.Id == season.ZoneId).Select(x => x.Field.Farm.TimeZone).SingleAsync(ct);
        var batch = new SeasonHarvestBatch
        {
            PlantingSeasonId = season.Id, RecordedByUserId = userId, QuantityKg = totalKg,
            // Vụ đã kết thúc: đợt nằm ở ngày kết thúc vụ (không được sau ngày đó); vụ đang chạy: hôm nay theo giờ trang trại.
            HarvestDate = date ?? season.ActualEndDate ?? HarvestBatches.FarmToday(timeZone, DateTime.UtcNow), Notes = Optional(notes, 1000)
        };
        dbContext.SeasonHarvestBatches.Add(batch);
        RecordHarvest(season.Id, userId, totalKg, $"Thêm đợt {HarvestBatches.Describe(batch)}.");
    }

    /// <summary>Ngày kết thúc vụ không được trước đợt thu hoạch cuối cùng đã ghi.</summary>
    private async Task EnsureEndDateCoversHarvestsAsync(Guid seasonId, DateOnly endDate, CancellationToken ct)
    {
        var latest = await dbContext.SeasonHarvestBatches.Where(x => x.PlantingSeasonId == seasonId && x.ArchivedAtUtc == null)
            .OrderByDescending(x => x.HarvestDate).Select(x => (DateOnly?)x.HarvestDate).FirstOrDefaultAsync(ct);
        if (latest > endDate)
            throw new RequestValidationException("actualEndDate", $"Ngày kết thúc vụ không được trước đợt thu hoạch cuối ({latest:dd/MM/yyyy}).");
    }

    /// <summary>
    /// Bản ghi mới (cảnh báo tự đóng, lịch tự lưu trữ...) nhận giờ tạo lúc lưu, nên lưu chúng trước rồi mới ghi mốc
    /// "Kết thúc vụ", để mốc này luôn là sự kiện cuối của lịch sử mùa vụ. Hai lần lưu trong cùng một transaction.
    /// </summary>
    private async Task SaveWithCloseMarkerAsync(PlantingSeason season, CancellationToken ct)
    {
        // Người gọi thường đã giữ khóa vụ trong một transaction: dùng luôn transaction đó, không mở lồng.
        await using var transaction = dbContext.Database.IsRelational() && dbContext.Database.CurrentTransaction is null
            ? await dbContext.Database.BeginTransactionAsync(ct) : null;
        await dbContext.SaveChangesAsync(ct);
        season.ClosedAtUtc = DateTime.UtcNow;
        await dbContext.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    /// <summary>Vụ chỉ kết thúc khi mọi công việc của vụ đã xong (duyệt, hủy, từ chối hoặc ghi nhận thất bại). Hệ thống không tự hủy việc thay Owner.</summary>
    private async Task EnsureNoOpenSeasonTasksAsync(Guid seasonId, CancellationToken ct)
    {
        var seasonTaskIds = await dbContext.SeasonActivityIndexes.AsNoTracking()
            .Where(x => x.Kind == SeasonActivityKinds.TaskLink && x.ScopeId == seasonId)
            .Select(x => x.SourceId)
            .ToListAsync(ct);
        if (seasonTaskIds.Count == 0) return;
        var open = await dbContext.FarmTasks.AsNoTracking()
            .Where(x => seasonTaskIds.Contains(x.Id) && FarmTaskAggregate.OpenStatuses.Contains(x.Status))
            .OrderBy(x => x.DueAtUtc).Select(x => x.Title).Take(4).ToListAsync(ct);
        if (open.Count > 0)
            throw new ResourceConflictException($"Vụ còn {(open.Count > 3 ? "nhiều" : open.Count.ToString())} công việc chưa hoàn tất: {string.Join(", ", open.Take(3).Select(t => $"“{t}”"))}{(open.Count > 3 ? "…" : "")}. Hãy duyệt hoặc gỡ phân công trước khi kết thúc vụ.");
    }

    /// <summary>Vụ kết thúc thì cảnh báo còn mở của vụ không còn ý nghĩa (ngưỡng theo giai đoạn của vụ đã hết hiệu lực): đóng kèm lịch sử để truy vết.</summary>
    private async Task ResolveSeasonAlertsAsync(Guid seasonId, Guid userId, CancellationToken ct)
    {
        var alerts = await dbContext.Alerts.Where(x => x.PlantingSeasonId == seasonId && x.Status != AlertStatus.Resolved).ToListAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var alert in alerts)
        {
            alert.Status = AlertStatus.Resolved;
            alert.ResolvedAtUtc = now;
            dbContext.AlertHistoryEvents.Add(new AlertHistoryEvent { AlertId = alert.Id, ActorUserId = userId, EventType = AlertEventType.Resolved, ActionTaken = "Vụ trồng đã kết thúc.", Notes = "Tự đóng khi kết thúc vụ." });
        }
    }

    private async Task ArchiveSeasonControlSchedulesAsync(Guid seasonId, Guid userId, CancellationToken ct)
    {
        var seasonScheduleIds = await dbContext.SeasonActivityIndexes.AsNoTracking()
            .Where(x => x.Kind == SeasonActivityKinds.Schedule && x.ScopeId == seasonId)
            .Select(x => x.SourceId)
            .ToListAsync(ct);
        if (seasonScheduleIds.Count == 0) return;
        var schedules = await dbContext.ControlSchedules
            .Where(x => seasonScheduleIds.Contains(x.Id) && x.ArchivedAtUtc == null).ToListAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var schedule in schedules)
        {
            await SmartFarm.Infrastructure.Control.ControlScheduleHistory.RecordAsync(dbContext, schedule,
                ControlScheduleEventType.ScheduleArchived, userId, "Tự lưu trữ khi kết thúc vụ.", ct);
            schedule.IsActive = false;
            schedule.ArchivedAtUtc = now;
        }
    }

    private IQueryable<GrowthProfile> ProfileWithScheduleQuery() => ProfileQuery().Include(x => x.Stages).ThenInclude(x => x.IrrigationSessions);

    private IQueryable<GrowthProfile> ProfileQuery() => dbContext.GrowthProfiles.Include(x => x.Crop).Include(x => x.Variety).Include(x => x.Stages).ThenInclude(x => x.Requirements);
    private IQueryable<PlantingSeason> SeasonQuery() => dbContext.PlantingSeasons
        .AsSplitQuery()
        .Include(x => x.Zone).ThenInclude(x => x.Field).ThenInclude(x => x.Farm)
        .Include(x => x.Crop)
        .Include(x => x.Variety)
        .Include(x => x.GrowthProfile)
        .Include(x => x.CurrentGrowthStage)
        .Include(x => x.AppliedRequirements)
        .Include(x => x.StageTransitions)
        .Include(x => x.FarmingSeason);
    private async Task<AppUser> EnsureUserAsync(Guid id, Guid? tenantId, bool ownerRequired, CancellationToken ct)
    {
        var user = await dbContext.AppUsers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new AuthorizationException();
        if (user.Role == UserRole.PlatformAdmin) return user;
        if (ownerRequired && (user.Role != UserRole.FarmOwner || !user.TenantId.HasValue || !tenantId.HasValue || user.TenantId != tenantId)) throw new AuthorizationException("FarmOwner role in the current Tenant is required.");
        if (user.Role is UserRole.FarmOwner or UserRole.Farmer && user.TenantId != tenantId) throw new AuthorizationException("Token Tenant scope is stale.");
        return user;
    }
    /// <summary>Mùa vụ phải là mùa vụ toàn cục hoặc của chính Tenant, và chưa lưu trữ; không gắn vụ vào mùa vụ của Tenant khác.</summary>
    private async Task EnsureLinkableFarmingSeasonAsync(Guid farmingSeasonId, Guid tenantId, CancellationToken ct)
    {
        var farmingSeason = await dbContext.FarmingSeasons.AsNoTracking()
            .Where(x => x.Id == farmingSeasonId && (x.TenantId == null || x.TenantId == tenantId))
            .Select(x => new { x.IsActive }).SingleOrDefaultAsync(ct)
            ?? throw new ResourceNotFoundException("Mùa vụ không tồn tại.");
        if (!farmingSeason.IsActive) throw new ResourceConflictException("Mùa vụ đã lưu trữ nên không thể gắn thêm vụ trồng.");
    }

    /// <summary>Zone phải thuộc Tenant và chưa lưu trữ: không tạo/bắt đầu vụ trên Zone đã ngừng (khớp kiểm tra của tạo vụ hàng loạt).</summary>
    private async Task EnsureZoneOwnerAsync(Guid tenantId, Guid zoneId, CancellationToken ct)
    {
        var zone = await dbContext.Zones.AsNoTracking().Where(x => x.Id == zoneId && x.Field.Farm.TenantId == tenantId)
            .Select(x => new { x.Status, x.ArchivedAtUtc }).SingleOrDefaultAsync(ct)
            ?? throw new ResourceNotFoundException("Zone was not found in the current Tenant.");
        if (zone.Status == ZoneStatus.Archived || zone.ArchivedAtUtc.HasValue)
            throw new ResourceConflictException("Zone đã lưu trữ nên không thể tạo hoặc bắt đầu vụ trồng.");
    }
    private async Task<UserRole> EnsureZoneReadAsync(Guid userId, Guid tenantId, Guid zoneId, CancellationToken ct)
    {
        var user = await dbContext.AppUsers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == userId, ct) ?? throw new AuthorizationException();
        if (user.Role == UserRole.PlatformAdmin)
        {
            if (!await dbContext.Zones.AnyAsync(x => x.Id == zoneId, ct)) throw new ResourceNotFoundException("Zone was not found.");
            return user.Role;
        }
        if (user.TenantId != tenantId) throw new AuthorizationException("Token Tenant scope is stale.");
        if (!await dbContext.Zones.AnyAsync(x => x.Id == zoneId && x.Field.Farm.TenantId == tenantId, ct)) throw new ResourceNotFoundException("Zone was not found in the current Tenant.");
        if (user.Role == UserRole.Farmer && !await dbContext.UserZoneAccesses.AnyAsync(x => x.AppUserId == userId && x.ZoneId == zoneId, ct)) throw new ResourceNotFoundException("Zone was not found in the current Tenant.");
        if (user.Role is not (UserRole.FarmOwner or UserRole.Farmer)) throw new AuthorizationException();
        return user.Role;
    }
    private async Task<Crop> VisibleCropAsync(Guid id, Guid? tenant, CancellationToken ct) => await dbContext.Crops.SingleOrDefaultAsync(x => x.Id == id && (x.TenantId == null || x.TenantId == tenant), ct) ?? throw new ResourceNotFoundException("Crop was not found in the visible catalog.");
    private async Task<CropVariety> VisibleVarietyAsync(Guid id, Guid crop, Guid? tenant, CancellationToken ct) => await dbContext.CropVarieties.SingleOrDefaultAsync(x => x.Id == id && x.CropId == crop && (x.TenantId == null || x.TenantId == tenant), ct) ?? throw new ResourceNotFoundException("Variety was not found for this Crop.");
    internal static GrowthProfile Clone(GrowthProfile source, Guid user, Guid tenant, string name, string? description, bool isDefault)
    {
        var result = new GrowthProfile { CropId = source.CropId, VarietyId = source.VarietyId, TenantId = tenant, SourceProfileId = source.Id, CreatedByUserId = user, Name = name, NormalizedName = Normalize(name), Description = Optional(description, 4000), IsDefault = isDefault };
        foreach (var s in source.Stages.OrderBy(x => x.StageOrder)) { var target = new GrowthStage { Name = s.Name, StageOrder = s.StageOrder, DurationDays = s.DurationDays, Description = s.Description, FertilizerAction = s.FertilizerAction, IpmAction = s.IpmAction }; foreach (var r in s.Requirements) target.Requirements.Add(new EnvironmentalRequirement { ParameterCode = r.ParameterCode, MinValue = r.MinValue, MaxValue = r.MaxValue, TargetValue = r.TargetValue, Unit = r.Unit }); result.Stages.Add(target); }
        CloneIrrigation(source, result);
        return result;
    }
    private static void AddStages(GrowthProfile profile, IEnumerable<StageInput> stages) { foreach (var s in stages.OrderBy(x => x.StageOrder)) { var stage = new GrowthStage { Name = s.Name.Trim(), StageOrder = s.StageOrder, DurationDays = s.DurationDays, Description = Optional(s.Description, 4000), FertilizerAction = Optional(s.FertilizerAction, 2000), IpmAction = Optional(s.IpmAction, 2000) }; foreach (var r in s.Requirements) stage.Requirements.Add(new EnvironmentalRequirement { ParameterCode = r.ParameterCode, MinValue = r.MinValue, MaxValue = r.MaxValue, TargetValue = r.TargetValue, Unit = r.Unit.Trim() }); profile.Stages.Add(stage); } }
    private static void ValidateStages(IReadOnlyList<StageInput> stages) { if (stages.Count == 0 || stages.Select(x => x.StageOrder).Order().Where((x, i) => x != i + 1).Any()) throw new RequestValidationException("stages", "Stage orders must be contiguous and start at 1."); if (stages.Select(x => Normalize(x.Name)).Distinct().Count() != stages.Count) throw new RequestValidationException("stages", "Stage names must be unique."); foreach (var s in stages) { Required(s.Name, "stage.name", 150); if (s.DurationDays <= 0) throw new RequestValidationException("durationDays", "Duration must be positive."); ValidateRequirements(s.Requirements, true); } }
    private static void ValidateRequirements(IReadOnlyList<RequirementInput> requirements, bool requireCore) { if (requirements.Count == 0 || requirements.Select(x => x.ParameterCode).Distinct().Count() != requirements.Count) throw new RequestValidationException("requirements", "Requirements must be non-empty and parameter codes unique."); foreach (var r in requirements) { if (r.MinValue > r.TargetValue || r.TargetValue > r.MaxValue) throw new RequestValidationException("requirements", "Each range must satisfy min <= target <= max."); Required(r.Unit, "unit", 30); } if (requireCore && CoreParameters.Except(requirements.Select(x => x.ParameterCode)).Any()) throw new RequestValidationException("requirements", "Every stage requires Temperature, SoilMoisture, AirHumidity and Ph thresholds."); }
    /// <summary>
    /// Vụ dự kiến/đang canh tác đang ở đúng giai đoạn vừa sửa (cùng hồ sơ) nhận ngay ngưỡng mới: ngưỡng áp dụng của vụ và luật cảnh báo
    /// TỰ SINH của giai đoạn đó. Luật do Owner tự đặt giữ nguyên. Vụ đã kết thúc/hủy giữ ngưỡng lịch sử.
    /// </summary>
    private async Task SyncSeasonsOnStageAsync(GrowthStage stage, IReadOnlyCollection<EnvironmentalParameterCode> changed, CancellationToken ct)
    {
        var seasons = await dbContext.PlantingSeasons.Include(x => x.AppliedRequirements)
            .Where(x => x.GrowthProfileId == stage.GrowthProfileId && x.CurrentGrowthStageId == stage.Id
                && (x.Status == PlantingSeasonStatus.InProgress || x.Status == PlantingSeasonStatus.Planned))
            .ToListAsync(ct);
        if (seasons.Count == 0) return;
        foreach (var season in seasons)
        {
            foreach (var code in changed)
            {
                var source = stage.Requirements.Single(x => x.ParameterCode == code);
                var applied = season.AppliedRequirements.SingleOrDefault(x => x.ParameterCode == code);
                if (applied is null) { applied = new SeasonAppliedRequirement { PlantingSeasonId = season.Id, ParameterCode = code }; season.AppliedRequirements.Add(applied); }
                applied.MinValue = source.MinValue; applied.MaxValue = source.MaxValue; applied.TargetValue = source.TargetValue; applied.Unit = source.Unit;
            }
        }
        var zoneIds = seasons.Select(x => x.ZoneId).Distinct().ToList();
        var rules = await dbContext.AlertRules
            .Where(x => x.IsSystemGenerated && x.ArchivedAtUtc == null && x.GrowthStageId == stage.Id && zoneIds.Contains(x.ZoneId) && changed.Contains(x.ParameterCode))
            .ToListAsync(ct);
        foreach (var rule in rules)
        {
            var source = stage.Requirements.Single(x => x.ParameterCode == rule.ParameterCode);
            rule.MinThreshold = source.MinValue; rule.MaxThreshold = source.MaxValue;
        }
    }

    private static void ApplyRequirements(PlantingSeason season, GrowthStage stage) { foreach (var r in stage.Requirements) season.AppliedRequirements.Add(new SeasonAppliedRequirement { ParameterCode = r.ParameterCode, MinValue = r.MinValue, MaxValue = r.MaxValue, TargetValue = r.TargetValue, Unit = r.Unit }); }
    private async Task UnsetDefaultsAsync(Guid? tenant, Guid crop, Guid? variety, CancellationToken ct) { var rows = await dbContext.GrowthProfiles.Where(x => x.TenantId == tenant && x.CropId == crop && x.VarietyId == variety && x.IsDefault).ToListAsync(ct); foreach (var x in rows) x.IsDefault = false; }
    private static string Required(string? value, string field, int max) { var result = value?.Trim(); if (string.IsNullOrWhiteSpace(result) || result.Length > max) throw new RequestValidationException(field, $"Value is required and limited to {max} characters."); return result; }
    private static string? Optional(string? value, int max) { if (string.IsNullOrWhiteSpace(value)) return null; var result = value.Trim(); if (result.Length > max) throw new RequestValidationException("value", $"Value is limited to {max} characters."); return result; }
    private static string Normalize(string value) => value.Trim().ToUpperInvariant();
    [GeneratedRegex("^[A-Z][a-z]+(?: [a-z][a-z-]+)+$", RegexOptions.CultureInvariant)] private static partial Regex ScientificNameRegex();
}
