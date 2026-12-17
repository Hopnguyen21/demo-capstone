using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;
using Xunit;

namespace SmartFarm.Api.Tests;

public sealed class CropGrowthSeasonTests
{
    private static readonly Guid SystemCrop = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid SystemVariety = Guid.Parse("10000000-0000-0000-0000-000000000002");
    private static readonly Guid SystemProfile = Guid.Parse("10000000-0000-0000-0000-000000000003");
    private static readonly Guid VegetativeStage = Guid.Parse("10000000-0000-0000-0000-000000000005");

    [Fact]
    public async Task System_default_profile_is_seeded_with_stages_and_four_core_thresholds()
    {
        using var factory = new TestApplicationFactory(); await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "owner-a@example.com");
        var response = await client.GetAsync($"/api/v1/growth-profiles/{SystemProfile}/stages");
        response.EnsureSuccessStatusCode(); using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(2, json.RootElement.GetArrayLength());
        Assert.Equal(4, json.RootElement[0].GetProperty("requirements").GetArrayLength());
    }

    [Fact]
    public async Task Owner_can_create_tenant_crop_and_duplicate_name_is_rejected()
    {
        using var factory = new TestApplicationFactory(); await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "owner-a@example.com");
        var body = new { name = "Dragon Fruit", scientificName = "Selenicereus undatus", description = "Tenant crop" };
        var created = await client.PostAsJsonAsync("/api/v1/crops", body); Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var duplicate = await client.PostAsJsonAsync("/api/v1/crops", body); Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    [Fact]
    public async Task Platform_admin_sees_tenant_crops_in_the_catalog_but_other_tenants_do_not()
    {
        using var factory = new TestApplicationFactory(); await factory.SeedAsync();
        using (var owner = factory.CreateClient())
        {
            await AuthenticateAsync(owner, "owner-a@example.com");
            var created = await owner.PostAsJsonAsync("/api/v1/crops", new { name = "Dragon Fruit", scientificName = "Selenicereus undatus", description = "Tenant crop" });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        async Task<string> NamesAsync(string email)
        {
            using var client = factory.CreateClient(); await AuthenticateAsync(client, email);
            return await client.GetStringAsync("/api/v1/crops");
        }

        Assert.Contains("Dragon Fruit", await NamesAsync("admin@example.com"));
        Assert.Contains("Dragon Fruit", await NamesAsync("owner-a@example.com"));
        Assert.DoesNotContain("Dragon Fruit", await NamesAsync("owner-b@example.com"));
    }

    [Fact]
    public async Task Admin_adds_stages_at_the_end_and_in_the_middle_and_orders_stay_contiguous()
    {
        using var factory = new TestApplicationFactory(); await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "admin@example.com");

        var end = await client.PostAsJsonAsync($"/api/v1/growth-profiles/{SystemProfile}/stages", new { name = "Thu hoạch", durationDays = 20 });
        Assert.Equal(HttpStatusCode.Created, end.StatusCode);
        var middle = await client.PostAsJsonAsync($"/api/v1/growth-profiles/{SystemProfile}/stages", new { name = "Ra hoa", durationDays = 15, insertAtOrder = 2 });
        Assert.Equal(HttpStatusCode.Created, middle.StatusCode);

        var list = await client.GetAsync($"/api/v1/growth-profiles/{SystemProfile}/stages"); list.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var stages = json.RootElement.EnumerateArray().OrderBy(x => x.GetProperty("stageOrder").GetInt32()).ToList();
        Assert.Equal(4, stages.Count);
        Assert.Equal([1, 2, 3, 4], stages.Select(x => x.GetProperty("stageOrder").GetInt32()).ToArray());
        Assert.Equal("Ra hoa", stages[1].GetProperty("name").GetString());
        Assert.Equal("Thu hoạch", stages[3].GetProperty("name").GetString());
        Assert.Equal(0, stages[1].GetProperty("requirements").GetArrayLength());
    }

    [Fact]
    public async Task Add_stage_rejects_duplicate_names_bad_positions_and_owners_of_system_profiles()
    {
        using var factory = new TestApplicationFactory(); await factory.SeedAsync();
        using (var admin = factory.CreateClient())
        {
            await AuthenticateAsync(admin, "admin@example.com");
            Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync($"/api/v1/growth-profiles/{SystemProfile}/stages", new { name = "Ra hoa", durationDays = 10 })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/v1/growth-profiles/{SystemProfile}/stages", new { name = "ra hoa", durationDays = 10 })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/v1/growth-profiles/{SystemProfile}/stages", new { name = "Quả", durationDays = 10, insertAtOrder = 9 })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/v1/growth-profiles/{SystemProfile}/stages", new { name = "Quả", durationDays = 0 })).StatusCode);
        }
        using var owner = factory.CreateClient(); await AuthenticateAsync(owner, "owner-a@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsJsonAsync($"/api/v1/growth-profiles/{SystemProfile}/stages", new { name = "Quả", durationDays = 10 })).StatusCode);
    }

    [Fact]
    public async Task Owner_edit_of_a_system_stage_changes_only_the_tenant_copy_and_not_running_seasons()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "owner-a@example.com");
        Assert.Equal(HttpStatusCode.Created, (await PostSeasonAsync(client, seed.ZoneAId, "Vụ đang chạy")).StatusCode);

        var response = await client.PutAsJsonAsync($"/api/v1/growth-stages/{VegetativeStage}/requirements", new { requirements = new[] { Requirement("Temperature", 22m, 31m, 26m, "C") } });

        response.EnsureSuccessStatusCode();
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        Assert.Equal(21m, (await db.EnvironmentalRequirements.SingleAsync(x => x.GrowthStageId == VegetativeStage && x.ParameterCode == EnvironmentalParameterCode.Temperature)).MinValue); // profile hệ thống không đổi
        Assert.True(await db.GrowthProfiles.AnyAsync(x => x.SourceProfileId == SystemProfile && x.TenantId != null)); // bản sao của trang trại
        var applied = await db.SeasonAppliedRequirements.Where(x => x.ParameterCode == EnvironmentalParameterCode.Temperature).Select(x => x.MinValue).ToListAsync();
        Assert.DoesNotContain(22m, applied); // vụ đang chạy giữ ngưỡng đã chụp
    }

    [Fact]
    public async Task Admin_updates_system_stage_requirements_in_place()
    {
        using var factory = new TestApplicationFactory(); await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "admin@example.com");
        var response = await client.PutAsJsonAsync($"/api/v1/growth-stages/{VegetativeStage}/requirements", new { requirements = new[] { Requirement("Temperature", 22m, 31m, 26m, "C") } });
        response.EnsureSuccessStatusCode(); using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(json.RootElement.GetProperty("clonedFromSystem").GetBoolean());
        Assert.Equal(SystemProfile, json.RootElement.GetProperty("effectiveProfileId").GetGuid());
    }

    [Fact]
    public async Task Wrong_profile_stage_is_rejected_and_stage_change_replaces_applied_thresholds()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "owner-a@example.com");
        var seasonId = await CreateSeasonAsync(client, seed.ZoneAId, "Season A");
        var wrong = await client.PutAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{seasonId}/stage", new { growthStageId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        // Tạo vụ nhân bản hồ sơ hệ thống thành bản của trang trại (mã giai đoạn mới), nên giai đoạn hệ thống không còn thuộc hồ sơ của vụ.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{seasonId}/stage", new { growthStageId = VegetativeStage })).StatusCode);
        var vegetative = await SeasonStageAsync(client, seed.ZoneAId, seasonId, 2);
        var valid = await client.PutAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{seasonId}/stage", new { growthStageId = vegetative });
        valid.EnsureSuccessStatusCode(); using var json = JsonDocument.Parse(await valid.Content.ReadAsStringAsync());
        Assert.Equal(vegetative, json.RootElement.GetProperty("currentGrowthStageId").GetGuid());
        Assert.Equal(21m, json.RootElement.GetProperty("appliedRequirements").EnumerateArray().Single(x => x.GetProperty("parameterCode").GetString() == "Temperature").GetProperty("minValue").GetDecimal());
    }

    [Fact]
    public async Task Zone_cannot_have_two_in_progress_seasons()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "owner-a@example.com");
        await CreateSeasonAsync(client, seed.ZoneAId, "First");
        var second = await PostSeasonAsync(client, seed.ZoneAId, "Second"); Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Owner_cannot_read_or_create_season_in_another_tenant_zone()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "owner-a@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/zones/{seed.ZoneBId}/planting-seasons")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostSeasonAsync(client, seed.ZoneBId, "Intrusion")).StatusCode);
    }

    [Fact]
    public async Task Profile_validation_rejects_missing_core_requirement_and_non_contiguous_stage_order()
    {
        using var factory = new TestApplicationFactory(); await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "admin@example.com");
        var response = await client.PostAsJsonAsync("/api/v1/growth-profiles", new { cropId = SystemCrop, varietyId = SystemVariety, name = "Invalid", stages = new[] { new { name = "Bad", stageOrder = 2, durationDays = 10, requirements = new[] { Requirement("Temperature", 1m, 2m, 1.5m, "C") } } } });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Owner_can_only_create_a_profile_by_copying_a_system_profile()
    {
        using var factory = new TestApplicationFactory(); await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "owner-a@example.com");
        var stage = new { name = "Seedling", stageOrder = 1, durationDays = 15, requirements = new[] { Requirement("Temperature", 20m, 26m, 23m, "C"), Requirement("SoilMoisture", 60m, 80m, 70m, "%"), Requirement("AirHumidity", 60m, 80m, 70m, "%"), Requirement("LightIntensity", 100m, 500m, 300m, "lux") } };

        var scratch = await client.PostAsJsonAsync("/api/v1/growth-profiles", new { cropId = SystemCrop, varietyId = SystemVariety, name = "Owner Profile", stages = new[] { stage } });
        Assert.Equal(HttpStatusCode.BadRequest, scratch.StatusCode);

        var copy = await client.PostAsJsonAsync("/api/v1/growth-profiles", new { cropId = SystemCrop, varietyId = SystemVariety, name = "Bản của trang trại", sourceProfileId = SystemProfile, isDefault = false });
        Assert.Equal(HttpStatusCode.Created, copy.StatusCode);
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var created = await db.GrowthProfiles.SingleAsync(x => x.Name == "Bản của trang trại");
        Assert.Equal(SystemProfile, created.SourceProfileId);
        Assert.NotNull(created.TenantId);
        Assert.False(created.IsSystemDefined);
    }

    [Fact]
    public async Task Owner_can_change_stage_days_on_their_copy_only()
    {
        using var factory = new TestApplicationFactory(); await factory.SeedAsync();
        using var owner = factory.CreateClient(); await AuthenticateAsync(owner, "owner-a@example.com");
        var copy = await owner.PostAsJsonAsync("/api/v1/growth-profiles", new { cropId = SystemCrop, varietyId = SystemVariety, name = "Bản ngày", sourceProfileId = SystemProfile, isDefault = false });
        var stages = JsonDocument.Parse(await copy.Content.ReadAsStringAsync()).RootElement.GetProperty("stages");
        var copyStage = stages[0].GetProperty("stageId").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/v1/growth-stages/{copyStage}", new { durationDays = 20 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync($"/api/v1/growth-stages/{copyStage}", new { durationDays = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync($"/api/v1/growth-stages/{VegetativeStage}", new { durationDays = 20 })).StatusCode); // profile hệ thống
        using var scope = factory.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        Assert.Equal(20, (await db.GrowthStages.SingleAsync(x => x.Id == copyStage)).DurationDays);
    }

    [Fact]
    public async Task Owner_can_edit_their_own_copy_but_not_a_system_profile_or_another_tenants_copy()
    {
        using var factory = new TestApplicationFactory(); await factory.SeedAsync();
        using var owner = factory.CreateClient(); await AuthenticateAsync(owner, "owner-a@example.com");
        var copy = await owner.PostAsJsonAsync("/api/v1/growth-profiles", new { cropId = SystemCrop, varietyId = SystemVariety, name = "Bản A", sourceProfileId = SystemProfile, isDefault = false });
        var copyId = JsonDocument.Parse(await copy.Content.ReadAsStringAsync()).RootElement.GetProperty("profileId").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/v1/growth-profiles/{copyId}", new { name = "Bản A đổi tên", isDefault = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync($"/api/v1/growth-profiles/{SystemProfile}", new { name = "Owner rename", isDefault = false })).StatusCode);

        using var other = factory.CreateClient(); await AuthenticateAsync(other, "owner-b@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"/api/v1/growth-profiles/{copyId}", new { name = "Trộm", isDefault = false })).StatusCode);
    }

    [Fact]
    public async Task Admin_can_update_profile_name_description_and_default()
    {
        using var factory = new TestApplicationFactory(); await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "admin@example.com");
        var stage = new { name = "Seedling", stageOrder = 1, durationDays = 20, requirements = new[] { Requirement("Temperature", 18m, 26m, 22m, "C"), Requirement("SoilMoisture", 60m, 80m, 70m, "%"), Requirement("AirHumidity", 60m, 80m, 70m, "%"), Requirement("Ph", 6m, 7m, 6.5m, "pH") } };
        var created = await client.PostAsJsonAsync("/api/v1/growth-profiles", new { cropId = SystemCrop, varietyId = SystemVariety, name = "Second Profile", stages = new[] { stage } });
        created.EnsureSuccessStatusCode();
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var secondId = createdJson.RootElement.GetProperty("profileId").GetGuid();

        var response = await client.PutAsJsonAsync($"/api/v1/growth-profiles/{secondId}", new { name = "Renamed Profile", description = "Updated description", isDefault = true });

        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Renamed Profile", json.RootElement.GetProperty("name").GetString());
        Assert.Equal("Updated description", json.RootElement.GetProperty("description").GetString());
        Assert.True(json.RootElement.GetProperty("isDefault").GetBoolean());
        // Chỉ một hồ sơ mặc định cho mỗi cây/giống: hồ sơ hệ thống cũ không còn mặc định.
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        Assert.False((await db.GrowthProfiles.SingleAsync(x => x.Id == SystemProfile)).IsDefault);
    }

    [Fact]
    public async Task Profile_rename_rejects_a_duplicate_name_and_non_admins()
    {
        using var factory = new TestApplicationFactory(); await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "admin@example.com");
        var stage = new { name = "Seedling", stageOrder = 1, durationDays = 20, requirements = new[] { Requirement("Temperature", 18m, 26m, 22m, "C"), Requirement("SoilMoisture", 60m, 80m, 70m, "%"), Requirement("AirHumidity", 60m, 80m, 70m, "%"), Requirement("Ph", 6m, 7m, 6.5m, "pH") } };
        var created = await client.PostAsJsonAsync("/api/v1/growth-profiles", new { cropId = SystemCrop, varietyId = SystemVariety, name = "Second Profile", stages = new[] { stage } });
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var secondId = createdJson.RootElement.GetProperty("profileId").GetGuid();
        using var systemJson = JsonDocument.Parse(await (await client.GetAsync($"/api/v1/crops/{SystemCrop}/growth-profiles")).Content.ReadAsStringAsync());
        var systemName = systemJson.RootElement.EnumerateArray().Single(p => p.GetProperty("profileId").GetGuid() == SystemProfile).GetProperty("name").GetString();

        var duplicate = await client.PutAsJsonAsync($"/api/v1/growth-profiles/{secondId}", new { name = systemName, isDefault = false });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        using var ownerClient = factory.CreateClient(); await AuthenticateAsync(ownerClient, "owner-a@example.com");
        var forbidden = await ownerClient.PutAsJsonAsync($"/api/v1/growth-profiles/{SystemProfile}", new { name = "Owner rename", isDefault = false });
        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode); // Owner không sửa được profile hệ thống
    }

    [Fact]
    public async Task Season_cannot_be_created_on_an_archived_zone()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var zone = await db.Zones.SingleAsync(x => x.Id == seed.ZoneAId);
            zone.Status = ZoneStatus.Archived; zone.ArchivedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "owner-a@example.com");
        Assert.Equal(HttpStatusCode.Conflict, (await PostSeasonAsync(client, seed.ZoneAId, "Vụ trên Zone đã lưu trữ")).StatusCode);
        using var verify = factory.Services.CreateScope();
        Assert.False(await verify.ServiceProvider.GetRequiredService<SmartFarmDbContext>().PlantingSeasons.AnyAsync(x => x.ZoneId == seed.ZoneAId));
    }

    [Fact]
    public async Task Farmer_can_record_yield_but_cannot_complete_the_season()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        using var owner = factory.CreateClient(); await AuthenticateAsync(owner, "owner-a@example.com");
        var seasonId = await CreateSeasonAsync(owner, seed.ZoneAId, "Vụ có Farmer");
        await WorkforceTestSupport.AddMemberFarmerAsync(factory, seed, "farmer-yield@example.com", "Yield Farmer");
        using var farmer = factory.CreateClient(); await AuthenticateAsync(farmer, "farmer-yield@example.com");
        var url = $"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{seasonId}/yield";

        Assert.Equal(HttpStatusCode.Forbidden, (await farmer.PutAsJsonAsync(url, new { actualYieldKg = 10, markCompleted = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await farmer.PutAsJsonAsync(url, new { actualYieldKg = 10, markCompleted = false })).StatusCode);

        using var scope = factory.Services.CreateScope();
        var season = await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().PlantingSeasons.SingleAsync(x => x.Id == seasonId);
        Assert.Equal(PlantingSeasonStatus.InProgress, season.Status);
        Assert.Equal(10m, season.ActualYieldKg);
    }

    [Fact]
    public async Task Harvest_batches_add_up_to_the_season_yield_with_role_and_status_rules()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        using var owner = factory.CreateClient(); await AuthenticateAsync(owner, "owner-a@example.com");
        var seasonId = await CreateSeasonAsync(owner, seed.ZoneAId, "Vụ thu nhiều đợt");
        await WorkforceTestSupport.AddMemberFarmerAsync(factory, seed, "farmer-harvest@example.com", "Harvest Farmer");
        using var farmer = factory.CreateClient(); await AuthenticateAsync(farmer, "farmer-harvest@example.com");
        var url = $"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{seasonId}/harvests";
        static async Task<JsonElement> Json(HttpResponseMessage r) { Assert.Equal(HttpStatusCode.OK, r.StatusCode); return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement; }
        decimal? Total(JsonElement v) => v.GetProperty("totalKg").ValueKind == JsonValueKind.Null ? null : v.GetProperty("totalKg").GetDecimal();

        var first = await Json(await owner.PostAsJsonAsync(url, new { harvestDate = "2026-10-01", quantityKg = 120, qualityGrade = "Loại 1" }));
        Assert.Equal(120m, Total(first));
        var view = await Json(await farmer.PostAsJsonAsync(url, new { harvestDate = "2026-10-05", quantityKg = 80, qualityGrade = "Loại 2", notes = "Luống 3" }));
        Assert.Equal(200m, Total(view));
        Assert.Equal(2, view.GetProperty("byQuality").GetArrayLength());
        var ownerBatch = view.GetProperty("batches").EnumerateArray().Single(x => x.GetProperty("qualityGrade").GetString() == "Loại 1");
        var farmerBatch = view.GetProperty("batches").EnumerateArray().Single(x => x.GetProperty("qualityGrade").GetString() == "Loại 2");
        Assert.False(ownerBatch.GetProperty("canEdit").GetBoolean()); // nhìn từ Farmer
        Assert.Equal("Harvest Farmer", farmerBatch.GetProperty("recordedByName").GetString());

        // Farmer chỉ sửa đợt của mình; ngày ngoài vụ/tương lai và số kg không hợp lệ bị từ chối.
        Assert.Equal(HttpStatusCode.Forbidden, (await farmer.PutAsJsonAsync($"{url}/{ownerBatch.GetProperty("batchId").GetGuid()}", new { harvestDate = "2026-10-01", quantityKg = 1 })).StatusCode);
        Assert.Equal(210m, Total(await Json(await farmer.PutAsJsonAsync($"{url}/{farmerBatch.GetProperty("batchId").GetGuid()}", new { harvestDate = "2026-10-05", quantityKg = 90, qualityGrade = "Loại 2" }))));
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(url, new { harvestDate = "2026-09-01", quantityKg = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(url, new { harvestDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)), quantityKg = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(url, new { harvestDate = "2026-10-02", quantityKg = 0 })).StatusCode);

        // Cách ghi tổng cũ không được ghi đè sản lượng theo đợt.
        var yieldUrl = $"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{seasonId}/yield";
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(yieldUrl, new { actualYieldKg = 999 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(yieldUrl, new { actualYieldKg = 210 })).StatusCode);

        // Owner xóa đợt của Farmer: lưu trữ, tổng giảm, lịch sử ghi lại.
        Assert.Equal(120m, Total(await Json(await owner.DeleteAsync($"{url}/{farmerBatch.GetProperty("batchId").GetGuid()}"))));
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            Assert.Equal(120m, (await db.PlantingSeasons.SingleAsync(x => x.Id == seasonId)).ActualYieldKg);
            Assert.True(await db.SeasonHarvestBatches.AnyAsync(x => x.PlantingSeasonId == seasonId && x.ArchivedAtUtc != null));
            var notes = await db.SeasonActivityIndexes.Where(x => x.Kind == SeasonActivityKinds.YieldRecorded && x.ScopeId == seasonId).Select(x => x.Detail).ToListAsync();
            Assert.Contains("Xóa đợt 05/10/2026: 90 kg (Loại 2).", notes);
        }
        var activity = JsonDocument.Parse(await owner.GetStringAsync($"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{seasonId}/activity?category=Harvest")).RootElement;
        Assert.Equal(4, activity.GetProperty("entries").GetArrayLength());

        // Đóng vụ với đúng tổng. Vụ đã kết thúc: Farmer không sửa được, Owner vẫn đính chính được (không sau ngày kết thúc).
        // Ngày kết thúc vụ không được trước đợt thu hoạch cuối (01/10).
        var early = await owner.PutAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{seasonId}/close", new { actualEndDate = "2026-09-30", actualYieldKg = 120 });
        Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);
        Assert.Contains("đợt thu hoạch cuối", await early.Content.ReadAsStringAsync());
        (await owner.PutAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{seasonId}/close", new { actualEndDate = "2026-12-01", actualYieldKg = 120 })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await farmer.PostAsJsonAsync(url, new { harvestDate = "2026-11-20", quantityKg = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await farmer.PutAsJsonAsync(yieldUrl, new { actualYieldKg = 120 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync(url, new { harvestDate = "2026-12-05", quantityKg = 5 })).StatusCode);
        Assert.Equal(125m, Total(await Json(await owner.PostAsJsonAsync(url, new { harvestDate = "2026-11-20", quantityKg = 5 }))));
        Assert.False((await Json(await farmer.GetAsync(url))).GetProperty("canAdd").GetBoolean());

        // Vụ đã hủy (hoặc dự kiến) không có thu hoạch.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            (await db.PlantingSeasons.SingleAsync(x => x.Id == seasonId)).Status = PlantingSeasonStatus.Cancelled;
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync(url, new { harvestDate = "2026-11-21", quantityKg = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(yieldUrl, new { actualYieldKg = 125 })).StatusCode);
    }

    [Fact]
    public async Task Submitting_a_harvest_task_with_kg_records_one_batch_per_farmer_and_task()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        using var owner = factory.CreateClient(); await AuthenticateAsync(owner, "owner-a@example.com");
        var seasonId = await CreateSeasonAsync(owner, seed.ZoneAId, "Vụ có việc thu hoạch");
        var farmerId = await WorkforceTestSupport.AddMemberFarmerAsync(factory, seed, "farmer-picker@example.com", "Picker");
        using var farmer = factory.CreateClient(); await AuthenticateAsync(farmer, "farmer-picker@example.com");
        async Task<Guid> NewTask(string type)
        {
            var r = await owner.PostAsJsonAsync($"/api/v1/farms/{seed.FarmAId}/tasks", new { zoneId = seed.ZoneAId, title = $"Việc {type}", taskType = type, dueAtUtc = DateTime.UtcNow.AddDays(1), farmerIds = new[] { farmerId } });
            r.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();
        }
        async Task<HttpResponseMessage> Act(Guid task, object body) => await farmer.PutAsJsonAsync($"/api/v1/farms/{seed.FarmAId}/tasks/{task}", body);

        var harvest = await NewTask("Harvesting");
        (await Act(harvest, new { action = "Accept" })).EnsureSuccessStatusCode();
        (await Act(harvest, new { action = "Start" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await Act(harvest, new { action = "UpdateProgress", progressPercent = 50, harvestedKg = 10 })).StatusCode);
        (await Act(harvest, new { action = "Complete", result = "Đã hái xong luống 1-4", harvestedKg = 64.5, harvestQualityGrade = "Loại 1" })).EnsureSuccessStatusCode();

        var other = await NewTask("Weeding");
        (await Act(other, new { action = "Accept" })).EnsureSuccessStatusCode();
        (await Act(other, new { action = "Start" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await Act(other, new { action = "Complete", result = "Xong", harvestedKg = 5 })).StatusCode);

        // Đường nộp kết quả riêng của Farmer cũng ghi được đợt.
        var second = await NewTask("Harvesting");
        Assert.Equal(HttpStatusCode.NoContent, (await farmer.PutAsJsonAsync($"/api/v1/farmer/tasks/{second}/complete", new { resultNotes = "Đợt 2", harvestedKg = 30 })).StatusCode);

        var harvestsUrl = $"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{seasonId}/harvests";
        Assert.Equal(94.5m, JsonDocument.Parse(await owner.GetStringAsync(harvestsUrl)).RootElement.GetProperty("totalKg").GetDecimal());
        // Owner gỡ Farmer khi kết quả chưa duyệt: số kg từ kết quả đó không còn tính vào sản lượng.
        (await owner.DeleteAsync($"/api/v1/farms/{seed.FarmAId}/tasks/{second}/assignees/{farmerId}")).EnsureSuccessStatusCode();
        var view = JsonDocument.Parse(await owner.GetStringAsync(harvestsUrl)).RootElement;
        Assert.Equal(64.5m, view.GetProperty("totalKg").GetDecimal());
        var fromTask = view.GetProperty("batches").EnumerateArray().Single(x => x.GetProperty("farmTaskId").GetGuid() == harvest);
        Assert.Equal("Việc Harvesting", fromTask.GetProperty("farmTaskTitle").GetString());
        Assert.Equal("Loại 1", fromTask.GetProperty("qualityGrade").GetString());
        using var scope = factory.Services.CreateScope();
        var task = await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().FarmTasks.Include(x => x.Assignments).SingleAsync(x => x.Id == other);
        Assert.Equal(FarmTaskStatus.InProgress, task.Assignments.Single().Status); // nộp lỗi thì không đổi trạng thái
    }

    [Fact]
    public async Task Recording_yield_cannot_complete_a_season_with_an_end_date_before_start()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, "owner-a@example.com");
        var seasonId = await CreateSeasonAsync(client, seed.ZoneAId, "Vụ kiểm tra ngày kết thúc");
        var url = $"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{seasonId}/yield";

        var response = await client.PutAsJsonAsync(url, new { actualYieldKg = 12, actualEndDate = "2000-01-01", markCompleted = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var season = await db.PlantingSeasons.SingleAsync(x => x.Id == seasonId);
        Assert.Equal(PlantingSeasonStatus.InProgress, season.Status);
        Assert.Null(season.ActualYieldKg);
        Assert.False(await db.SeasonActivityIndexes.AnyAsync(x => x.Kind == SeasonActivityKinds.YieldRecorded && x.ScopeId == seasonId));
    }

    [Fact]
    public async Task Closing_without_yield_preserves_the_previously_recorded_total()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        using var client = factory.CreateClient();
        await AuthenticateAsync(client, "owner-a@example.com");
        var seasonId = await CreateSeasonAsync(client, seed.ZoneAId, "Vụ đã ghi sản lượng");
        var path = $"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{seasonId}";

        (await client.PutAsJsonAsync($"{path}/yield", new { actualYieldKg = 12 })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync($"{path}/close", new { actualEndDate = DateOnly.FromDateTime(DateTime.UtcNow) })).EnsureSuccessStatusCode();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var season = await db.PlantingSeasons.SingleAsync(x => x.Id == seasonId);
        Assert.Equal(PlantingSeasonStatus.Completed, season.Status);
        Assert.Equal(12m, season.ActualYieldKg);
        var harvest = Assert.Single(await db.SeasonActivityIndexes.Where(x => x.Kind == SeasonActivityKinds.YieldRecorded && x.ScopeId == seasonId).ToListAsync());
        Assert.Equal(12m, harvest.Quantity);
    }

    [Fact]
    public async Task Closing_a_season_resolves_its_open_alerts_only()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "owner-a@example.com");
        var seasonId = await CreateSeasonAsync(client, seed.ZoneAId, "Vụ có cảnh báo");
        Guid seasonAlert, otherAlert;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var tenantId = (await db.Farms.SingleAsync(x => x.Id == seed.FarmAId)).TenantId;
            Alert NewAlert(Guid season, AlertStatus status) => new()
            {
                TenantId = tenantId, FarmId = seed.FarmAId, ZoneId = seed.ZoneAId, DeviceId = Guid.NewGuid(), AlertRuleId = Guid.NewGuid(),
                PlantingSeasonId = season, GrowthStageId = Guid.NewGuid(), ParameterCode = EnvironmentalParameterCode.Temperature,
                ObservedValue = 40, MinThreshold = 20, MaxThreshold = 30, Unit = "C", Severity = AlertSeverity.Warning, Status = status, Title = "Nóng"
            };
            var a = NewAlert(seasonId, AlertStatus.Acknowledged); var b = NewAlert(Guid.NewGuid(), AlertStatus.Open);
            db.Alerts.AddRange(a, b); await db.SaveChangesAsync();
            seasonAlert = a.Id; otherAlert = b.Id;
        }

        var close = await client.PutAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{seasonId}/close", new { actualEndDate = "2026-12-01", actualYieldKg = 5 });
        close.EnsureSuccessStatusCode();

        using var verify = factory.Services.CreateScope();
        var vdb = verify.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var resolved = await vdb.Alerts.SingleAsync(x => x.Id == seasonAlert);
        Assert.Equal(AlertStatus.Resolved, resolved.Status);
        Assert.NotNull(resolved.ResolvedAtUtc);
        Assert.True(await vdb.AlertHistoryEvents.AnyAsync(x => x.AlertId == seasonAlert && x.EventType == AlertEventType.Resolved));
        Assert.Equal(AlertStatus.Open, (await vdb.Alerts.SingleAsync(x => x.Id == otherAlert)).Status);
    }

    [Fact]
    public async Task Editing_the_season_profile_stage_updates_applied_thresholds_and_system_rules_only()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "owner-a@example.com");
        var seasonId = await CreateSeasonAsync(client, seed.ZoneAId, "Vụ sửa ngưỡng");
        var stageId = await SeasonStageAsync(client, seed.ZoneAId, seasonId, 1);
        Guid systemRule, customRule;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var sys = new AlertRule { ZoneId = seed.ZoneAId, GrowthStageId = stageId, ParameterCode = EnvironmentalParameterCode.SoilMoisture, MinThreshold = 10, MaxThreshold = 20, Severity = AlertSeverity.Warning, IsSystemGenerated = true };
            var custom = new AlertRule { ZoneId = seed.ZoneAId, GrowthStageId = stageId, ParameterCode = EnvironmentalParameterCode.SoilMoisture, MinThreshold = 30, MaxThreshold = 90, Severity = AlertSeverity.Critical, IsSystemGenerated = false };
            db.AlertRules.AddRange(sys, custom); await db.SaveChangesAsync();
            systemRule = sys.Id; customRule = custom.Id;
        }

        var response = await client.PutAsJsonAsync($"/api/v1/growth-stages/{stageId}/requirements", new { requirements = new[] { Requirement("SoilMoisture", 62m, 78m, 70m, "%") } });
        response.EnsureSuccessStatusCode();

        using var verify = factory.Services.CreateScope();
        var vdb = verify.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var applied = await vdb.SeasonAppliedRequirements.SingleAsync(x => x.PlantingSeasonId == seasonId && x.ParameterCode == EnvironmentalParameterCode.SoilMoisture);
        Assert.Equal((62m, 78m, 70m), (applied.MinValue, applied.MaxValue, applied.TargetValue));
        var sysRule = await vdb.AlertRules.SingleAsync(x => x.Id == systemRule);
        Assert.Equal((62m, 78m), (sysRule.MinThreshold, sysRule.MaxThreshold));
        var ownerRule = await vdb.AlertRules.SingleAsync(x => x.Id == customRule);
        Assert.Equal((30m, 90m), (ownerRule.MinThreshold, ownerRule.MaxThreshold)); // luật Owner tự đặt không bị ghi đè
    }

    [Fact]
    public async Task Owner_edit_of_a_system_stage_never_lands_on_a_running_season_profile()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        using var client = factory.CreateClient(); await AuthenticateAsync(client, "owner-a@example.com");
        var seasonId = await CreateSeasonAsync(client, seed.ZoneAId, "Vụ đang chạy");
        decimal before;
        using (var scope = factory.Services.CreateScope())
            before = (await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().SeasonAppliedRequirements.SingleAsync(x => x.PlantingSeasonId == seasonId && x.ParameterCode == EnvironmentalParameterCode.Temperature)).MaxValue;

        // Giai đoạn 1 của hồ sơ HỆ THỐNG (vụ đang ở giai đoạn 1 của bản sao riêng).
        var response = await client.PutAsJsonAsync("/api/v1/growth-stages/10000000-0000-0000-0000-000000000004/requirements", new { requirements = new[] { Requirement("Temperature", 10m, 45m, 30m, "C") } });
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("clonedFromSystem").GetBoolean());

        using var verify = factory.Services.CreateScope();
        var vdb = verify.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        Assert.Equal(before, (await vdb.SeasonAppliedRequirements.SingleAsync(x => x.PlantingSeasonId == seasonId && x.ParameterCode == EnvironmentalParameterCode.Temperature)).MaxValue);
        var seasonProfile = (await vdb.PlantingSeasons.SingleAsync(x => x.Id == seasonId)).GrowthProfileId;
        Assert.NotEqual(seasonProfile, json.RootElement.GetProperty("effectiveProfileId").GetGuid());
    }

    private static object Requirement(string code, decimal min, decimal max, decimal target, string unit) => new { parameterCode = code, minValue = min, maxValue = max, targetValue = target, unit };
    private static Task<HttpResponseMessage> PostSeasonAsync(HttpClient client, Guid zoneId, string name) => client.PostAsJsonAsync($"/api/v1/zones/{zoneId}/planting-seasons", new { cropId = SystemCrop, varietyId = SystemVariety, growthProfileId = SystemProfile, name, startDate = "2026-09-24", expectedEndDate = "2026-12-01" });
    /// <summary>Mã giai đoạn thứ [order] của hồ sơ MÀ VỤ đang dùng (bản sao của trang trại, không phải hồ sơ hệ thống).</summary>
    [Fact]
    public async Task Harvest_endpoints_refuse_other_tenants_unassigned_farmers_and_wrong_zones()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        using var owner = factory.CreateClient(); await AuthenticateAsync(owner, "owner-a@example.com");
        var seasonId = await CreateSeasonAsync(owner, seed.ZoneAId, "Vụ phạm vi thu hoạch");
        var url = $"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{seasonId}/harvests";
        var added = await owner.PostAsJsonAsync(url, new { harvestDate = "2026-10-01", quantityKg = 50 });
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        var batchId = JsonDocument.Parse(await added.Content.ReadAsStringAsync()).RootElement.GetProperty("batches")[0].GetProperty("batchId").GetGuid();

        Guid sameFarmZone;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var zone2 = new Zone { FieldId = seed.FieldAId, Name = "Zone A2", AreaM2 = 50, ZoneType = "Greenhouse" };
            db.Zones.Add(zone2); await db.SaveChangesAsync(); sameFarmZone = zone2.Id;
        }
        await WorkforceTestSupport.AddMemberFarmerAsync(factory, seed, "farmer-nozone@example.com", "No Zone Farmer", withZoneAccess: false);

        static async Task<HttpStatusCode[]> AllAsync(HttpClient client, string harvestsUrl, Guid batchId)
        {
            var body = new { harvestDate = "2026-10-02", quantityKg = 1 };
            return
            [
                (await client.GetAsync(harvestsUrl)).StatusCode,
                (await client.PostAsJsonAsync(harvestsUrl, body)).StatusCode,
                (await client.PutAsJsonAsync($"{harvestsUrl}/{batchId}", body)).StatusCode,
                (await client.DeleteAsync($"{harvestsUrl}/{batchId}")).StatusCode
            ];
        }

        // Chủ trang trại của Tenant khác: Zone không thuộc Tenant của họ → 404 cho cả đọc và ghi.
        using (var other = factory.CreateClient())
        {
            await AuthenticateAsync(other, "owner-b@example.com");
            Assert.All(await AllAsync(other, url, batchId), s => Assert.Equal(HttpStatusCode.NotFound, s));
        }
        // Farmer cùng trang trại nhưng không được giao Zone: Zone bị ẩn như không tồn tại → 404.
        using (var farmer = factory.CreateClient())
        {
            await AuthenticateAsync(farmer, "farmer-nozone@example.com");
            Assert.All(await AllAsync(farmer, url, batchId), s => Assert.Equal(HttpStatusCode.NotFound, s));
        }
        // Đúng Tenant nhưng sai Zone (Zone khác cùng trang trại, hoặc Zone của Tenant khác) → 404.
        foreach (var wrongZone in new[] { sameFarmZone, seed.ZoneBId })
        {
            var wrongUrl = $"/api/v1/zones/{wrongZone}/planting-seasons/{seasonId}/harvests";
            Assert.All(await AllAsync(owner, wrongUrl, batchId), s => Assert.Equal(HttpStatusCode.NotFound, s));
        }

        // Không yêu cầu nào ở trên làm đổi sản lượng.
        var view = JsonDocument.Parse(await owner.GetStringAsync(url)).RootElement;
        Assert.Equal(50m, view.GetProperty("totalKg").GetDecimal());
        Assert.Equal(1, view.GetProperty("batchCount").GetInt32());
    }

    private static async Task<Guid> SeasonStageAsync(HttpClient client, Guid zoneId, Guid seasonId, int order)
    {
        var season = await client.GetAsync($"/api/v1/zones/{zoneId}/planting-seasons/{seasonId}"); season.EnsureSuccessStatusCode();
        using var seasonJson = JsonDocument.Parse(await season.Content.ReadAsStringAsync());
        var profileId = seasonJson.RootElement.GetProperty("growthProfileId").GetGuid();
        var stages = await client.GetAsync($"/api/v1/growth-profiles/{profileId}/stages"); stages.EnsureSuccessStatusCode();
        using var stagesJson = JsonDocument.Parse(await stages.Content.ReadAsStringAsync());
        return stagesJson.RootElement.EnumerateArray().Single(x => x.GetProperty("stageOrder").GetInt32() == order).GetProperty("stageId").GetGuid();
    }

    private static async Task<Guid> CreateSeasonAsync(HttpClient client, Guid zoneId, string name) { var response = await PostSeasonAsync(client, zoneId, name); response.EnsureSuccessStatusCode(); using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()); return json.RootElement.GetProperty("seasonId").GetGuid(); }
    private static async Task AuthenticateAsync(HttpClient client, string email) { var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "ValidPassword1!" }); response.EnsureSuccessStatusCode(); using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()); client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", json.RootElement.GetProperty("accessToken").GetString()); }
}
