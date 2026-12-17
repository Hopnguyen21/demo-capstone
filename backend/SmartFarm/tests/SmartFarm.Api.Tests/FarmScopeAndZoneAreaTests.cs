using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmartFarm.Domain.Entities;
using SmartFarm.Infrastructure.Persistence;
using Xunit;

namespace SmartFarm.Api.Tests;

public sealed class FarmScopeAndZoneAreaTests
{
    [Fact]
    public async Task Farmer_only_sees_their_own_farm_and_assigned_zones()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        Guid otherFarmId, otherZoneId, unassignedZoneId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var farmA = await db.Farms.SingleAsync(x => x.Id == seed.FarmAId);
            var otherFarm = new Farm { TenantId = farmA.TenantId, Name = "Farm A2", TotalAreaM2 = 1000 };
            var otherField = new Field { Farm = otherFarm, Name = "Field A2", AreaM2 = 500, AvailableAreaM2 = 400 };
            var otherZone = new Zone { Field = otherField, Name = "Zone A2", AreaM2 = 100, ZoneType = "Greenhouse" };
            var unassignedZone = new Zone { FieldId = seed.FieldAId, Name = "Zone A unassigned", AreaM2 = 50, ZoneType = "Greenhouse" };
            db.AddRange(otherFarm, otherField, otherZone, unassignedZone);
            await db.SaveChangesAsync();
            (otherFarmId, otherZoneId, unassignedZoneId) = (otherFarm.Id, otherZone.Id, unassignedZone.Id);
        }
        await WorkforceTestSupport.AddMemberFarmerAsync(factory, seed, "member@example.com", "Member Farmer");

        using var owner = factory.CreateClient();
        await WorkforceTestSupport.Login(owner, "owner-a@example.com");
        Assert.Equal(2, (await ReadJsonAsync(await owner.GetAsync("/api/v1/farms"))).GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/v1/zones/{unassignedZoneId}")).StatusCode);

        using var farmer = factory.CreateClient();
        await WorkforceTestSupport.Login(farmer, "member@example.com");

        var farms = await ReadJsonAsync(await farmer.GetAsync("/api/v1/farms"));
        Assert.Equal(seed.FarmAId, Assert.Single(farms.EnumerateArray()).GetProperty("farmId").GetGuid());
        Assert.Equal(1, farms[0].GetProperty("zonesCount").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await farmer.GetAsync($"/api/v1/farms/{otherFarmId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await farmer.GetAsync($"/api/v1/farms/{otherFarmId}/structure")).StatusCode);
        Assert.Empty((await ReadJsonAsync(await farmer.GetAsync($"/api/v1/fields?farmId={otherFarmId}"))).EnumerateArray());

        var structure = await ReadJsonAsync(await farmer.GetAsync($"/api/v1/farms/{seed.FarmAId}/structure"));
        var structureZones = structure.GetProperty("fields")[0].GetProperty("zones");
        Assert.Equal(seed.ZoneAId, Assert.Single(structureZones.EnumerateArray()).GetProperty("zoneId").GetGuid());

        var field = await ReadJsonAsync(await farmer.GetAsync($"/api/v1/fields/{seed.FieldAId}"));
        Assert.Equal(seed.ZoneAId, Assert.Single(field.GetProperty("zones").EnumerateArray()).GetProperty("zoneId").GetGuid());

        Assert.Equal(HttpStatusCode.OK, (await farmer.GetAsync($"/api/v1/zones/{seed.ZoneAId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await farmer.GetAsync($"/api/v1/zones/{unassignedZoneId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await farmer.GetAsync($"/api/v1/zones/{otherZoneId}")).StatusCode);
    }

    [Fact]
    public async Task Farmer_without_a_farm_sees_no_farm()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        using var farmer = factory.CreateClient();
        await WorkforceTestSupport.Login(farmer, "farmer@example.com");

        var farms = await farmer.GetAsync("/api/v1/farms");
        if (farms.StatusCode == HttpStatusCode.OK)
        {
            Assert.Empty((await ReadJsonAsync(farms)).EnumerateArray());
        }
        Assert.NotEqual(HttpStatusCode.OK, (await farmer.GetAsync($"/api/v1/farms/{seed.FarmAId}")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await farmer.GetAsync($"/api/v1/zones/{seed.ZoneAId}")).StatusCode);
    }

    [Fact]
    public async Task Zone_area_cannot_exceed_the_remaining_field_area_even_when_the_stored_value_drifted()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        using (var scope = factory.Services.CreateScope())
        {
            // Số liệu lưu sẵn bị lệch (như Zone tạo ngoài API): kiểm tra phải dựa trên diện tích Zone thực tế.
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            var field = await db.Fields.SingleAsync(x => x.Id == seed.FieldAId);
            field.AvailableAreaM2 = 5000;
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient();
        await WorkforceTestSupport.Login(client, "owner-a@example.com");

        // Field A: 500 m², Zone A đang chiếm 100 m² → còn 400 m².
        var tooBig = await client.PostAsJsonAsync($"/api/v1/fields/{seed.FieldAId}/zones", new
        {
            name = "Too Big", areaM2 = 401m, zoneType = "Greenhouse", polygonGeoJson = Polygon(108.44m, 11.95m)
        });
        Assert.Equal(HttpStatusCode.BadRequest, tooBig.StatusCode);

        var fits = await client.PostAsJsonAsync($"/api/v1/fields/{seed.FieldAId}/zones", new
        {
            name = "Fits", areaM2 = 400m, zoneType = "Greenhouse", polygonGeoJson = Polygon(108.44m, 11.95m)
        });
        Assert.Equal(HttpStatusCode.Created, fits.StatusCode);
        var fitsId = (await ReadJsonAsync(fits)).GetProperty("zoneId").GetGuid();
        Assert.Equal(0m, await AvailableAreaAsync(client, seed.FieldAId));

        var grow = await client.PutAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}", new { name = "Zone A", areaM2 = 101m });
        Assert.Equal(HttpStatusCode.BadRequest, grow.StatusCode);

        var rename = await client.PutAsJsonAsync($"/api/v1/zones/{seed.ZoneAId}", new { name = "Zone A renamed" });
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);

        var shrink = await client.PutAsJsonAsync($"/api/v1/zones/{fitsId}", new { name = "Fits", areaM2 = 300m });
        Assert.Equal(HttpStatusCode.OK, shrink.StatusCode);
        Assert.Equal(100m, await AvailableAreaAsync(client, seed.FieldAId));

        Assert.Equal(HttpStatusCode.OK, (await client.DeleteAsync($"/api/v1/zones/{fitsId}")).StatusCode);
        Assert.Equal(400m, await AvailableAreaAsync(client, seed.FieldAId));
    }

    [Fact]
    public async Task Archiving_a_zone_removes_farmer_access_to_it()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        var farmerId = await WorkforceTestSupport.AddMemberFarmerAsync(factory, seed, "member@example.com", "Member Farmer");
        using var client = factory.CreateClient();
        await WorkforceTestSupport.Login(client, "owner-a@example.com");

        var archive = await client.DeleteAsync($"/api/v1/zones/{seed.ZoneAId}");
        Assert.True(archive.IsSuccessStatusCode, await archive.Content.ReadAsStringAsync());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        Assert.False(await db.UserZoneAccesses.AnyAsync(x => x.AppUserId == farmerId));
    }

    private static async Task<decimal> AvailableAreaAsync(HttpClient client, Guid fieldId) =>
        (await ReadJsonAsync(await client.GetAsync($"/api/v1/fields/{fieldId}"))).GetProperty("availableAreaM2").GetDecimal();

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static object Polygon(decimal longitude, decimal latitude) => new
    {
        type = "Polygon",
        coordinates = new[]
        {
            new[]
            {
                new[] { longitude, latitude },
                new[] { longitude + 0.001m, latitude },
                new[] { longitude + 0.001m, latitude + 0.001m },
                new[] { longitude, latitude }
            }
        }
    };
}
