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

/// <summary>Lịch tưới tùy chỉnh theo NGÀY của vụ trồng (Zone + mùa vụ), lưu ở backend; lịch profile theo giai đoạn giữ nguyên làm lịch mẫu.</summary>
public sealed class SeasonIrrigationCalendarTests
{
    private static readonly Guid Crop = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid Variety = Guid.Parse("10000000-0000-0000-0000-000000000002");
    private static readonly Guid SystemProfile = Guid.Parse("10000000-0000-0000-0000-000000000003");
    private static readonly Guid Stage1 = Guid.Parse("10000000-0000-0000-0000-000000000004");

    private const string CropPlan =
        """{"repeatType":"DAILY","sessions":[{"title":"Sáng","startTime":"06:00","durationMinutes":8,"enabled":true}]}""";

    private static object Session(string title, string time, int seconds, bool enabled = true, string? method = null, int? water = null) =>
        new { title, startTime = time, durationSeconds = seconds, enabled, method, waterPerPlantMl = water };

    private static string Url(Guid zone, Guid season) => $"/api/v1/zones/{zone}/planting-seasons/{season}/irrigation-calendar";

    // ── Đọc ──

    [Fact]
    public async Task Calendar_without_overrides_shows_profile_template_and_says_none_when_no_source_exists()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId);
        using var owner = factory.CreateClient(); await LoginAsync(owner, "owner-a@example.com");

        var json = await GetAsync(owner, seed.ZoneAId, season);

        Assert.Equal("NoOverrides", json.GetProperty("status").GetString());
        Assert.False(json.GetProperty("hasOverrides").GetBoolean());
        Assert.Equal(66, json.GetProperty("totalDays").GetInt32());
        Assert.Equal(66, json.GetProperty("days").GetArrayLength());
        Assert.Equal(6, json.GetProperty("todayDayNumber").GetInt32());
        Assert.True(json.GetProperty("isEditable").GetBoolean());
        var day1 = json.GetProperty("days")[0];
        Assert.Equal("None", day1.GetProperty("source").GetString());
        Assert.Equal(0, day1.GetProperty("sessions").GetArrayLength());
        Assert.Equal(1, day1.GetProperty("dayNumber").GetInt32());
    }

    [Fact]
    public async Task Calendar_falls_back_profile_then_crop_sample_and_labels_each_source()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId);
        await SetCropPlanAsync(factory, CropPlan);
        using var owner = factory.CreateClient(); await LoginAsync(owner, "owner-a@example.com");

        var crop = await GetAsync(owner, seed.ZoneAId, season);
        Assert.Equal("Crop", crop.GetProperty("days")[0].GetProperty("source").GetString());
        Assert.Equal("06:00", crop.GetProperty("days")[0].GetProperty("sessions")[0].GetProperty("startTime").GetString());

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            db.GrowthStageIrrigationSessions.Add(new GrowthStageIrrigationSession { GrowthStageId = Stage1, SortOrder = 0, Title = "Profile ca", StartTime = new TimeOnly(5, 30), DurationSeconds = 300 });
            await db.SaveChangesAsync();
        }
        var profile = await GetAsync(owner, seed.ZoneAId, season);
        Assert.Equal("Profile", profile.GetProperty("days")[0].GetProperty("source").GetString());
        Assert.Equal("05:30", profile.GetProperty("days")[0].GetProperty("sessions")[0].GetProperty("startTime").GetString());
        // Giai đoạn 2 chưa có ca riêng => vẫn là lịch mẫu của cây; ngày quá tổng số ngày của profile => vẫn theo giai đoạn cuối.
        Assert.Equal("Crop", profile.GetProperty("days")[20].GetProperty("source").GetString());
        Assert.Equal("Crop", profile.GetProperty("days")[60].GetProperty("source").GetString());
        Assert.Equal(profile.GetProperty("days")[20].GetProperty("stageId").GetString(), profile.GetProperty("days")[60].GetProperty("stageId").GetString());
    }

    // ── Ghi / khôi phục ──

    [Fact]
    public async Task Saving_one_day_persists_it_and_leaves_other_days_and_the_profile_unchanged()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId);
        await SetCropPlanAsync(factory, CropPlan);
        using var owner = factory.CreateClient(); await LoginAsync(owner, "owner-a@example.com");

        var put = await owner.PutAsJsonAsync(Url(seed.ZoneAId, season), new { days = new[] { new { dayNumber = 3, sessions = new[] { Session("Trưa", "12:15", 240, true, "Phun sương", 80), Session("Chiều", "16:45", 180) } } } });

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var saved = JsonDocument.Parse(await put.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Current", saved.GetProperty("status").GetString());
        Assert.Equal(1, saved.GetProperty("overrideDayCount").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, saved.GetProperty("updatedAtUtc").ValueKind);
        Assert.Equal(seed.OwnerAId, saved.GetProperty("updatedByUserId").GetGuid());

        var reload = await GetAsync(owner, seed.ZoneAId, season);
        var day3 = reload.GetProperty("days")[2];
        Assert.Equal("Override", day3.GetProperty("source").GetString());
        Assert.True(day3.GetProperty("isOverride").GetBoolean());
        Assert.Equal(2, day3.GetProperty("sessions").GetArrayLength());
        Assert.Equal("12:15", day3.GetProperty("sessions")[0].GetProperty("startTime").GetString());
        Assert.Equal("Phun sương", day3.GetProperty("sessions")[0].GetProperty("method").GetString());
        Assert.Equal(80, day3.GetProperty("sessions")[0].GetProperty("waterPerPlantMl").GetInt32());
        Assert.Equal("Crop", reload.GetProperty("days")[3].GetProperty("source").GetString()); // ngày 4 không đổi
        // Lịch mẫu của profile hệ thống không bị đụng tới.
        using var scope = factory.Services.CreateScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().GrowthStageIrrigationSessions.CountAsync());
    }

    [Fact]
    public async Task Saving_the_same_day_again_replaces_its_sessions_and_an_empty_list_means_no_irrigation_that_day()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId);
        using var owner = factory.CreateClient(); await LoginAsync(owner, "owner-a@example.com");
        await owner.PutAsJsonAsync(Url(seed.ZoneAId, season), new { days = new[] { new { dayNumber = 2, sessions = new[] { Session("A", "06:00", 60), Session("B", "07:00", 60) } } } });

        var second = await owner.PutAsJsonAsync(Url(seed.ZoneAId, season), new { days = new[] { new { dayNumber = 2, sessions = new[] { Session("Mới", "09:00", 90) } }, new { dayNumber = 4, sessions = Array.Empty<object>() } } });

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var json = await GetAsync(owner, seed.ZoneAId, season);
        Assert.Equal(1, json.GetProperty("days")[1].GetProperty("sessions").GetArrayLength());
        Assert.Equal("Mới", json.GetProperty("days")[1].GetProperty("sessions")[0].GetProperty("title").GetString());
        Assert.Equal("Override", json.GetProperty("days")[3].GetProperty("source").GetString());
        Assert.Equal(0, json.GetProperty("days")[3].GetProperty("sessions").GetArrayLength());
        Assert.Equal(2, json.GetProperty("overrideDayCount").GetInt32());
    }

    [Fact]
    public async Task Restoring_one_day_or_the_whole_season_goes_back_to_the_template_without_touching_the_rest()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId);
        using var owner = factory.CreateClient(); await LoginAsync(owner, "owner-a@example.com");
        await owner.PutAsJsonAsync(Url(seed.ZoneAId, season), new { days = new[] { new { dayNumber = 1, sessions = new[] { Session("A", "06:00", 60) } }, new { dayNumber = 2, sessions = new[] { Session("B", "07:00", 60) } } } });

        var one = await owner.DeleteAsync(Url(seed.ZoneAId, season) + "/days/1");
        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        var afterOne = JsonDocument.Parse(await one.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, afterOne.GetProperty("overrideDayCount").GetInt32());
        Assert.Equal("None", afterOne.GetProperty("days")[0].GetProperty("source").GetString());
        Assert.Equal("Override", afterOne.GetProperty("days")[1].GetProperty("source").GetString());

        var all = await owner.DeleteAsync(Url(seed.ZoneAId, season));
        var afterAll = JsonDocument.Parse(await all.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("NoOverrides", afterAll.GetProperty("status").GetString());
        Assert.False(afterAll.GetProperty("hasOverrides").GetBoolean());
        // Khôi phục khi không có override vẫn thành công (idempotent).
        Assert.Equal(HttpStatusCode.OK, (await owner.DeleteAsync(Url(seed.ZoneAId, season) + "/days/9")).StatusCode);
    }

    [Fact]
    public async Task Invalid_input_is_rejected_with_400_and_saves_nothing()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId);
        using var owner = factory.CreateClient(); await LoginAsync(owner, "owner-a@example.com");
        var url = Url(seed.ZoneAId, season);

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(url, new { days = new[] { new { dayNumber = 67, sessions = Array.Empty<object>() } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(url, new { days = new[] { new { dayNumber = 0, sessions = Array.Empty<object>() } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(url, new { days = new[] { new { dayNumber = 1, sessions = new[] { Session("A", "25:00", 60) } } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(url, new { days = new[] { new { dayNumber = 1, sessions = new[] { Session("A", "06:00", 1801) } } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(url, new { days = new[] { new { dayNumber = 1, sessions = new[] { Session("A", "06:00", 60), Session("B", "06:00", 60) } } } })).StatusCode);
        var nine = Enumerable.Range(0, 9).Select(i => Session($"Ca {i}", $"0{i}:00", 60)).ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(url, new { days = new[] { new { dayNumber = 1, sessions = nine } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(url, new { days = new[] { new { dayNumber = 1, sessions = Array.Empty<object>() }, new { dayNumber = 1, sessions = Array.Empty<object>() } } })).StatusCode);
        // Một ngày hợp lệ đi cùng một ngày sai => không lưu gì cả.
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(url, new { days = new[] { new { dayNumber = 1, sessions = new[] { Session("A", "06:00", 60) } }, new { dayNumber = 99, sessions = Array.Empty<object>() } } })).StatusCode);

        Assert.False((await GetAsync(owner, seed.ZoneAId, season)).GetProperty("hasOverrides").GetBoolean());
    }

    [Fact]
    public async Task Finished_season_is_read_only()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId, status: PlantingSeasonStatus.Completed);
        using var owner = factory.CreateClient(); await LoginAsync(owner, "owner-a@example.com");

        var json = await GetAsync(owner, seed.ZoneAId, season);
        Assert.False(json.GetProperty("isEditable").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync(Url(seed.ZoneAId, season), new { days = new[] { new { dayNumber = 1, sessions = Array.Empty<object>() } } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync(Url(seed.ZoneAId, season))).StatusCode);
    }

    // ── Quyền truy cập ──

    [Fact]
    public async Task Other_tenant_and_wrong_zone_cannot_read_or_change_the_calendar()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId);
        using var ownerB = factory.CreateClient(); await LoginAsync(ownerB, "owner-b@example.com");

        Assert.Equal(HttpStatusCode.NotFound, (await ownerB.GetAsync(Url(seed.ZoneAId, season))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ownerB.PutAsJsonAsync(Url(seed.ZoneAId, season), new { days = new[] { new { dayNumber = 1, sessions = Array.Empty<object>() } } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ownerB.DeleteAsync(Url(seed.ZoneAId, season))).StatusCode);
        // Vụ của Zone A truy cập qua Zone B của chính Tenant B cũng không thấy (kiểm tra cả chuỗi cha-con).
        Assert.Equal(HttpStatusCode.NotFound, (await ownerB.GetAsync(Url(seed.ZoneBId, season))).StatusCode);
        using var ownerA = factory.CreateClient(); await LoginAsync(ownerA, "owner-a@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await ownerA.GetAsync(Url(seed.ZoneBId, season))).StatusCode);
    }

    [Fact]
    public async Task Farmer_with_zone_access_can_read_but_not_change_and_a_farmer_without_access_sees_nothing()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var farm = await db.Farms.SingleAsync(x => x.Id == seed.FarmAId);
            var farmer = await db.AppUsers.SingleAsync(x => x.Id == seed.UnassignedFarmerId);
            farmer.TenantId = farm.TenantId; farmer.FarmId = farm.Id;
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient(); await LoginAsync(client, "farmer@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Url(seed.ZoneAId, season))).StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            db.UserZoneAccesses.Add(new UserZoneAccess { AppUserId = seed.UnassignedFarmerId, ZoneId = seed.ZoneAId, CanControl = true });
            await db.SaveChangesAsync();
        }
        var json = JsonDocument.Parse(await (await client.GetAsync(Url(seed.ZoneAId, season))).Content.ReadAsStringAsync()).RootElement;
        Assert.False(json.GetProperty("isEditable").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(Url(seed.ZoneAId, season), new { days = new[] { new { dayNumber = 1, sessions = Array.Empty<object>() } } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync(Url(seed.ZoneAId, season))).StatusCode);
    }

    // ── Vụ đổi: không âm thầm xóa dữ liệu ──

    [Fact]
    public async Task Changing_the_season_marks_the_calendar_stale_and_keeps_every_saved_day()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId);
        using var owner = factory.CreateClient(); await LoginAsync(owner, "owner-a@example.com");
        await owner.PutAsJsonAsync(Url(seed.ZoneAId, season), new { days = new[] { new { dayNumber = 3, sessions = new[] { Session("A", "06:00", 60) } }, new { dayNumber = 60, sessions = new[] { Session("Z", "08:00", 60) } } } });

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var s = await db.PlantingSeasons.SingleAsync(x => x.Id == season);
            s.StartDate = s.StartDate.AddDays(1);          // đổi ngày bắt đầu
            s.ExpectedEndDate = s.StartDate.AddDays(30);   // rút ngắn vụ còn 31 ngày
            await db.SaveChangesAsync();
        }

        var json = await GetAsync(owner, seed.ZoneAId, season);
        Assert.Equal("Stale", json.GetProperty("status").GetString());
        var reasons = json.GetProperty("staleReasons").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains("StartDateChanged", reasons);
        Assert.Contains("DurationChanged", reasons);
        Assert.Contains("DaysOutOfRange", reasons);
        Assert.Equal(2, json.GetProperty("overrideDayCount").GetInt32());
        var outOfRange = json.GetProperty("days").EnumerateArray().Single(d => d.GetProperty("outOfRange").GetBoolean());
        Assert.Equal(60, outOfRange.GetProperty("dayNumber").GetInt32());
        Assert.Equal("Z", outOfRange.GetProperty("sessions")[0].GetProperty("title").GetString());
        // Ngày 3 vẫn còn, ngày/giờ hiển thị theo ngày bắt đầu MỚI.
        Assert.Equal("Override", json.GetProperty("days")[2].GetProperty("source").GetString());
        // Người dùng khôi phục tường minh ngày ngoài vụ.
        var reset = await owner.DeleteAsync(Url(seed.ZoneAId, season) + "/days/60");
        Assert.Equal(1, JsonDocument.Parse(await reset.Content.ReadAsStringAsync()).RootElement.GetProperty("overrideDayCount").GetInt32());
    }

    // ── Đồng bộ thiết bị ──

    [Fact]
    public async Task Sync_uses_todays_override_when_present_and_reports_the_source_and_leaves_manual_schedules_alone()
    {
        using var factory = new TestApplicationFactory(); var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId);
        await SetCropPlanAsync(factory, CropPlan);
        var pump = await AddPumpAsync(factory, seed.ZoneAId);
        using var owner = factory.CreateClient(); await LoginAsync(owner, "owner-a@example.com");
        await owner.PutAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}", new { name = "Zone A", growthProfileId = SystemProfile });
        var manual = await AddScheduleAsync(factory, seed.ZoneAId, pump, "Lịch thủ công của tôi");

        // Chưa có override hôm nay (ngày 6) => lịch mẫu của cây, báo nguồn Crop.
        var before = JsonDocument.Parse(await (await owner.PostAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/schedules/sync-from-profile", new { actuatorId = pump })).Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Crop", before.GetProperty("source").GetString());

        // Override NGÀY KHÁC không ảnh hưởng; override HÔM NAY được dùng.
        await owner.PutAsJsonAsync(Url(seed.ZoneAId, season), new { days = new[] { new { dayNumber = 5, sessions = new[] { Session("Khác", "03:00", 60) } }, new { dayNumber = 6, sessions = new[] { Session("Hôm nay", "11:20", 200), Session("Tắt", "13:00", 100, false) } } } });
        var response = await owner.PostAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/schedules/sync-from-profile", new { actuatorId = pump });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("SeasonOverride", json.GetProperty("source").GetString());
        Assert.Equal(season, json.GetProperty("seasonId").GetGuid());
        Assert.Equal(6, json.GetProperty("dayNumber").GetInt32());
        var schedule = Assert.Single(json.GetProperty("schedules").EnumerateArray());
        Assert.Equal("20 11 * * *", schedule.GetProperty("cronExpression").GetString());
        Assert.Equal(200, schedule.GetProperty("durationSeconds").GetInt32());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        Assert.True(await db.ControlSchedules.AnyAsync(x => x.Id == manual && x.IsActive), "lịch thủ công không được xóa/ghi đè");
        // Lịch đồng bộ cũ được lưu trữ (không xóa) và ghi sự kiện; chỉ còn một lịch đồng bộ hiệu lực.
        Assert.Equal(1, await db.ControlSchedules.CountAsync(x => x.ZoneId == seed.ZoneAId && x.Name.StartsWith("[AutoSync]") && x.ArchivedAtUtc == null));
        var retired = await db.ControlSchedules.Where(x => x.ZoneId == seed.ZoneAId && x.Name.StartsWith("[AutoSync]") && x.ArchivedAtUtc != null).Select(x => x.Id).ToListAsync();
        Assert.NotEmpty(retired);
        Assert.All(retired, id => Assert.True(db.SeasonActivityIndexes.Any(e => e.Kind == SeasonActivityKinds.ScheduleEvent && e.ScheduleId == id && e.EventType == ControlScheduleEventType.ScheduleArchived.ToString())));

        // Khôi phục ngày hôm nay => đồng bộ lại quay về lịch theo giai đoạn/profile (ở đây là lịch mẫu của cây).
        await owner.DeleteAsync(Url(seed.ZoneAId, season) + "/days/6");
        var after = JsonDocument.Parse(await (await owner.PostAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/schedules/sync-from-profile", new { actuatorId = pump })).Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Crop", after.GetProperty("source").GetString());
        Assert.False(after.TryGetProperty("dayNumber", out var n) && n.ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task Daily_sync_follows_each_days_plan_until_the_owner_takes_over_the_synced_schedules()
    {
        using var factory = new TestApplicationFactory { RunAutomationWorker = false }; var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId);
        await SetCropPlanAsync(factory, CropPlan);
        var pump = await AddPumpAsync(factory, seed.ZoneAId);
        using var owner = factory.CreateClient(); await LoginAsync(owner, "owner-a@example.com");
        await owner.PutAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}", new { name = "Zone A", growthProfileId = SystemProfile });
        var manual = await AddScheduleAsync(factory, seed.ZoneAId, pump, "Lịch thủ công của tôi");
        // Ngày 7 (ngày mai) được tùy chỉnh khác hẳn ngày 6.
        (await owner.PutAsJsonAsync(Url(seed.ZoneAId, season), new { days = new[] { new { dayNumber = 7, sessions = new[] { Session("Ngày mai", "05:45", 240) } } } })).EnsureSuccessStatusCode();
        var synced = JsonDocument.Parse(await (await owner.PostAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/schedules/sync-from-profile", new { actuatorId = pump })).Content.ReadAsStringAsync()).RootElement;
        var today = synced.GetProperty("schedules").EnumerateArray().Select(x => $"{x.GetProperty("cronExpression").GetString()}|{x.GetProperty("durationSeconds").GetInt32()}").OrderBy(x => x).ToList();
        Assert.NotEmpty(today);
        Assert.True((await GetAsync(owner, seed.ZoneAId, season)).GetProperty("autoSyncEnabled").GetBoolean());

        async Task<List<string>> Active()
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            return (await db.ControlSchedules.Where(x => x.ZoneId == seed.ZoneAId && x.Name.StartsWith("[AutoSync]") && x.ArchivedAtUtc == null).ToListAsync())
                .Select(x => $"{x.CronExpression}|{x.DurationSeconds}").OrderBy(x => x).ToList();
        }
        async Task<int> DailySync(DateTime nowUtc)
        {
            using var scope = factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<SmartFarm.Application.Features.Platform.IScheduleSyncService>().SyncSeasonDailyPlansAsync(nowUtc, default);
        }

        // Cùng ngày: đã khớp kế hoạch, không thay gì.
        Assert.Equal(0, await DailySync(DateTime.UtcNow));
        // Sang ngày 7: lịch tự đổi theo ngày tùy chỉnh; chạy lại trong ngày không đổi nữa.
        Assert.Equal(1, await DailySync(DateTime.UtcNow.AddDays(1)));
        Assert.Equal(new[] { "45 5 * * *|240" }, await Active());
        Assert.Equal(0, await DailySync(DateTime.UtcNow.AddDays(1)));
        // Sang ngày 8: quay lại lịch theo kế hoạch chuẩn.
        Assert.Equal(1, await DailySync(DateTime.UtcNow.AddDays(2)));
        Assert.Equal(today, await Active());

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            Assert.True(await db.ControlSchedules.AnyAsync(x => x.Id == manual && x.IsActive && x.ArchivedAtUtc == null), "lịch thủ công không bị đụng tới");
            var reasons = await db.SeasonActivityIndexes.Where(x => x.Kind == SeasonActivityKinds.ScheduleEvent && x.ScopeId == season && x.ActorUserId == null).Select(x => x.Detail).ToListAsync();
            Assert.Contains("Thay bằng lịch ngày 7 theo kế hoạch của vụ.", reasons);
            Assert.Contains("Thay bằng lịch ngày 8 theo kế hoạch của vụ.", reasons);
        }

        // Owner tự lưu trữ một lịch đồng bộ: tắt tự đồng bộ, hệ thống không tạo lại.
        Guid synced8;
        using (var scope = factory.Services.CreateScope())
            synced8 = await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().ControlSchedules
                .Where(x => x.ZoneId == seed.ZoneAId && x.Name.StartsWith("[AutoSync]") && x.ArchivedAtUtc == null).Select(x => x.Id).FirstAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/zones/{seed.ZoneAId}/schedules/{synced8}")).StatusCode);
        Assert.False((await GetAsync(owner, seed.ZoneAId, season)).GetProperty("autoSyncEnabled").GetBoolean());
        var remaining = await Active();
        Assert.Equal(0, await DailySync(DateTime.UtcNow.AddDays(1)));
        Assert.Equal(remaining, await Active());

        // Đồng bộ theo giai đoạn cố định cũng giữ tự đồng bộ ở trạng thái tắt.
        (await owner.PostAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/schedules/sync-from-profile", new { actuatorId = pump })).EnsureSuccessStatusCode();
        Assert.True((await GetAsync(owner, seed.ZoneAId, season)).GetProperty("autoSyncEnabled").GetBoolean());
        (await owner.PostAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/schedules/sync-from-profile", new { actuatorId = pump, growthStageId = Stage1 })).EnsureSuccessStatusCode();
        Assert.False((await GetAsync(owner, seed.ZoneAId, season)).GetProperty("autoSyncEnabled").GetBoolean());

        // Thiết bị tưới không còn trong Zone: hệ thống tự tắt đồng bộ và ghi vào lịch sử mùa vụ (không có người thực hiện).
        (await owner.PostAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/schedules/sync-from-profile", new { actuatorId = pump })).EnsureSuccessStatusCode();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var s = await db.PlantingSeasons.SingleAsync(x => x.Id == season);
            s.IrrigationAutoSyncActuatorId = Guid.NewGuid();
            await db.SaveChangesAsync();
        }
        await DailySync(DateTime.UtcNow.AddDays(1));
        Assert.False((await GetAsync(owner, seed.ZoneAId, season)).GetProperty("autoSyncEnabled").GetBoolean());
        using (var scope = factory.Services.CreateScope())
        {
            var stops = await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().SeasonActivityIndexes
                .Where(x => x.Kind == SeasonActivityKinds.PlanEvent && x.ScopeId == season && x.EventType == SeasonIrrigationPlanEventType.AutoSyncStopped.ToString()).ToListAsync();
            Assert.Contains(stops, x => x.ActorUserId == null);
            Assert.Contains(stops, x => x.ActorUserId != null); // lần Owner lưu trữ lịch đồng bộ ở trên
        }
        var activity = JsonDocument.Parse(await owner.GetStringAsync($"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{season}/activity")).RootElement;
        Assert.Contains(activity.GetProperty("entries").EnumerateArray(), x => x.GetProperty("kind").GetString() == "AutoSyncStopped");
    }

    [Fact]
    public async Task Season_stage_advances_by_day_number_but_respects_a_later_manual_choice()
    {
        using var factory = new TestApplicationFactory { RunAutomationWorker = false }; var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId);
        var vegetative = Guid.Parse("10000000-0000-0000-0000-000000000005");
        using (var scope = factory.Services.CreateScope())
        {
            // Hôm nay là NGÀY 26 của vụ (giai đoạn đầu dài 20 ngày).
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var s = await db.PlantingSeasons.SingleAsync(x => x.Id == season);
            s.StartDate = s.StartDate.AddDays(-20); s.ExpectedEndDate = s.ExpectedEndDate.AddDays(-20);
            // Ngưỡng áp dụng = mặc định của giai đoạn đầu, riêng nhiệt độ được Owner tự chỉnh.
            foreach (var r in await db.EnvironmentalRequirements.Where(x => x.GrowthStageId == Stage1).ToListAsync())
                db.SeasonAppliedRequirements.Add(new SeasonAppliedRequirement { PlantingSeasonId = s.Id, ParameterCode = r.ParameterCode, MinValue = r.ParameterCode == EnvironmentalParameterCode.Temperature ? 18 : r.MinValue, MaxValue = r.MaxValue, TargetValue = r.TargetValue, Unit = r.Unit });
            await db.SaveChangesAsync();
        }
        using var owner = factory.CreateClient(); await LoginAsync(owner, "owner-a@example.com");
        async Task<int> Advance(DateTime nowUtc)
        {
            using var scope = factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<SmartFarm.Application.Common.Interfaces.ICropGrowthService>().AdvanceSeasonStagesByDayAsync(nowUtc, default);
        }
        async Task<(Guid Stage, decimal? SoilMin)> Current()
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var s = await db.PlantingSeasons.Include(x => x.AppliedRequirements).SingleAsync(x => x.Id == season);
            return (s.CurrentGrowthStageId, s.AppliedRequirements.Single(x => x.ParameterCode == EnvironmentalParameterCode.SoilMoisture).MinValue);
        }

        // Ngày 6: vẫn trong giai đoạn đầu (20 ngày) => không đổi.
        Assert.Equal(0, await Advance(DateTime.UtcNow.AddDays(-20)));
        // Ngày 26: thuộc giai đoạn 2 => tự chuyển, thay ngưỡng, ghi mốc không có người thực hiện; chạy lại không chuyển nữa.
        Assert.Equal(1, await Advance(DateTime.UtcNow));
        Assert.Equal((vegetative, 60m), await Current());
        using (var scope = factory.Services.CreateScope())
        {
            var temp = await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().SeasonAppliedRequirements
                .SingleAsync(x => x.PlantingSeasonId == season && x.ParameterCode == EnvironmentalParameterCode.Temperature);
            Assert.Equal(18m, temp.MinValue); // ngưỡng Owner tự chỉnh được giữ
        }
        Assert.Equal(0, await Advance(DateTime.UtcNow));
        using (var scope = factory.Services.CreateScope())
        {
            var transition = await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().SeasonStageTransitions.SingleAsync(x => x.PlantingSeasonId == season);
            Assert.Null(transition.ChangedByUserId);
            Assert.StartsWith("Tự chuyển theo kế hoạch: ngày 26", transition.Notes);
            Assert.EndsWith("Giữ ngưỡng đã tự chỉnh: nhiệt độ.", transition.Notes);
        }
        var activity = JsonDocument.Parse(await owner.GetStringAsync($"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{season}/activity?category=Growth")).RootElement;
        Assert.Contains(activity.GetProperty("entries").EnumerateArray(), x => x.GetProperty("kind").GetString() == "StageChanged" && x.GetProperty("title").GetString() == "Seedling → Vegetative");

        // Owner chuyển tay về giai đoạn 1 sau mốc: hệ thống không tự chuyển ngược lại lựa chọn đó.
        (await owner.PutAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/planting-seasons/{season}/stage", new { growthStageId = Stage1, notes = "Cây còn yếu" })).EnsureSuccessStatusCode();
        Assert.Equal(0, await Advance(DateTime.UtcNow.AddHours(1)));
        Assert.Equal(Stage1, (await Current()).Stage);
    }

    [Fact]
    public async Task Sync_on_a_no_irrigation_day_turns_on_auto_sync_without_inventing_a_schedule_for_today()
    {
        using var factory = new TestApplicationFactory { RunAutomationWorker = false }; var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId);
        await SetCropPlanAsync(factory, CropPlan);
        var pump = await AddPumpAsync(factory, seed.ZoneAId);
        using var owner = factory.CreateClient(); await LoginAsync(owner, "owner-a@example.com");
        await owner.PutAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}", new { name = "Zone A", growthProfileId = SystemProfile });
        await owner.PutAsJsonAsync(Url(seed.ZoneAId, season), new { days = new[] { new { dayNumber = 6, sessions = Array.Empty<object>() } } });

        var response = await owner.PostAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/schedules/sync-from-profile", new { actuatorId = pump });

        // Hôm nay (ngày 6) không tưới: không tạo lịch nào, nhưng tự đồng bộ vẫn bật để các ngày sau có lịch theo kế hoạch.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Empty(result.GetProperty("schedules").EnumerateArray());
        Assert.True((await GetAsync(owner, seed.ZoneAId, season)).GetProperty("autoSyncEnabled").GetBoolean());
        using (var scope = factory.Services.CreateScope())
        {
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<SmartFarm.Application.Features.Platform.IScheduleSyncService>().SyncSeasonDailyPlansAsync(DateTime.UtcNow.AddDays(1), default));
            Assert.True(await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().ControlSchedules
                .AnyAsync(x => x.ZoneId == seed.ZoneAId && x.Name.StartsWith("[AutoSync]") && x.ArchivedAtUtc == null && x.ActuatorId == pump));
        }
    }

    [Fact]
    public async Task Daily_sync_keeps_irrigating_with_the_last_stage_when_the_season_runs_past_its_expected_end()
    {
        using var factory = new TestApplicationFactory { RunAutomationWorker = false }; var seed = await factory.SeedAsync();
        var season = await AddSeasonAsync(factory, seed.ZoneAId);
        await SetCropPlanAsync(factory, CropPlan);
        var pump = await AddPumpAsync(factory, seed.ZoneAId);
        using var owner = factory.CreateClient(); await LoginAsync(owner, "owner-a@example.com");
        await owner.PutAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}", new { name = "Zone A", growthProfileId = SystemProfile });
        (await owner.PostAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}/schedules/sync-from-profile", new { actuatorId = pump })).EnsureSuccessStatusCode();

        async Task<List<string>> Active()
        {
            using var scope = factory.Services.CreateScope();
            return (await scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>().ControlSchedules
                .Where(x => x.ZoneId == seed.ZoneAId && x.Name.StartsWith("[AutoSync]") && x.ArchivedAtUtc == null).ToListAsync())
                .Select(x => $"{x.CronExpression}|{x.DurationSeconds}").OrderBy(x => x).ToList();
        }
        var lastStageDay = await Active();
        Assert.NotEmpty(lastStageDay);

        // Vụ 66 ngày; ngày 6 hôm nay. 70 ngày sau (ngày 76) vụ vẫn đang canh tác: lịch tưới không bị xóa hết mà vẫn theo giai đoạn cuối.
        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<SmartFarm.Application.Features.Platform.IScheduleSyncService>().SyncSeasonDailyPlansAsync(DateTime.UtcNow.AddDays(70), default);
        Assert.NotEmpty(await Active());
        Assert.True((await GetAsync(owner, seed.ZoneAId, season)).GetProperty("autoSyncEnabled").GetBoolean());
    }

    // ── Hỗ trợ ──

    private static async Task<JsonElement> GetAsync(HttpClient client, Guid zone, Guid season)
    {
        var response = await client.GetAsync(Url(zone, season));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    /// <summary>Vụ bắt đầu 5 ngày trước (hôm nay là NGÀY 6), kết thúc dự kiến sau 60 ngày => 66 ngày.</summary>
    private static async Task<Guid> AddSeasonAsync(TestApplicationFactory factory, Guid zoneId, PlantingSeasonStatus status = PlantingSeasonStatus.InProgress)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var zone = await db.Zones.SingleAsync(z => z.Id == zoneId);
        zone.CropId = Crop; zone.CropVarietyId = Variety;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh")));
        var season = new PlantingSeason
        {
            ZoneId = zoneId, CropId = Crop, VarietyId = Variety, GrowthProfileId = SystemProfile, CurrentGrowthStageId = Stage1, Name = "Vụ test",
            StartDate = today.AddDays(-5), ExpectedEndDate = today.AddDays(60), Status = status
        };
        db.PlantingSeasons.Add(season);
        await db.SaveChangesAsync();
        return season.Id;
    }

    private static async Task SetCropPlanAsync(TestApplicationFactory factory, string plan)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        (await db.Crops.SingleAsync(c => c.Id == Crop)).CalendarIrrigationPlan = plan;
        await db.SaveChangesAsync();
    }

    private static async Task<Guid> AddScheduleAsync(TestApplicationFactory factory, Guid zoneId, Guid actuatorId, string name)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var zone = await db.Zones.Include(z => z.Field).ThenInclude(f => f.Farm).SingleAsync(z => z.Id == zoneId);
        var schedule = new ControlSchedule { TenantId = zone.Field.Farm.TenantId, FarmId = zone.Field.FarmId, ZoneId = zoneId, ActuatorId = actuatorId, Name = name, CronExpression = "0 18 * * *", DurationSeconds = 120, IsActive = true, NextRunAtUtc = DateTime.UtcNow.AddHours(1) };
        db.ControlSchedules.Add(schedule);
        await db.SaveChangesAsync();
        return schedule.Id;
    }

    private static async Task<Guid> AddPumpAsync(TestApplicationFactory factory, Guid zoneId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var zone = await db.Zones.Include(z => z.Field).ThenInclude(f => f.Farm).SingleAsync(z => z.Id == zoneId);
        var owner = await db.AppUsers.FirstAsync(u => u.Role == UserRole.FarmOwner && u.TenantId == zone.Field.Farm.TenantId);
        var tech = await db.AppUsers.FirstAsync(u => u.Role == UserRole.PlatformTechnician);
        var farmId = zone.Field.FarmId;
        var season = new PlantingSeason
        {
            ZoneId = zoneId, CropId = Crop, VarietyId = Variety, GrowthProfileId = SystemProfile, CurrentGrowthStageId = Stage1, Name = "Vụ lắp đặt",
            StartDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)), ExpectedEndDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-5)), Status = PlantingSeasonStatus.Completed
        };
        var deployment = new DeploymentRequest { TenantId = zone.Field.Farm.TenantId, FarmId = farmId, ZoneId = zoneId, PlantingSeason = season, OwnerUserId = owner.Id, TechnicianUserId = tech.Id, Status = DeploymentRequestStatus.Completed, RequiredParametersCsv = "SoilMoisture" };
        var gateway = new Gateway { FarmId = farmId, DeploymentRequest = deployment, MacAddress = $"AA:BB:CC:DD:{Random.Shared.Next(10, 99)}:{Random.Shared.Next(10, 99)}", GatewaySerial = $"GP-{Guid.NewGuid():N}", FrequencyBand = "433MHz", FirmwareVersion = "v1", MqttClientId = $"gp-{Guid.NewGuid():N}", ClientCertificateFingerprint = new string('C', 64), Status = GatewayStatus.Online, LastSeenAtUtc = DateTime.UtcNow };
        var device = new Device { FarmId = farmId, Gateway = gateway, DeploymentRequest = deployment, ZoneId = zoneId, HardwareAddress = $"GP-{Guid.NewGuid():N}", DeviceType = DeviceType.ActuatorNode, Status = DeviceStatus.Online };
        var pump = new DeviceActuator { Device = device, ActuatorType = "WaterPump", RelayChannel = 1, MaxDurationMinutes = 30 };
        db.AddRange(season, deployment, gateway, device, pump);
        await db.SaveChangesAsync();
        return pump.Id;
    }

    private static async Task LoginAsync(HttpClient client, string email)
    {
        client.DefaultRequestHeaders.Authorization = null;
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "ValidPassword1!" });
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", json.RootElement.GetProperty("accessToken").GetString());
    }
}
