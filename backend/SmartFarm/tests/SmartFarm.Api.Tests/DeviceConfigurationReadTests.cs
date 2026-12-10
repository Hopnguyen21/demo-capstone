using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SmartFarm.Domain.Entities;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;
using Xunit;

namespace SmartFarm.Api.Tests;

public sealed class DeviceConfigurationReadTests
{
    [Fact]
    public async Task Details_are_scoped_to_requested_device_and_owner_tenant()
    {
        using var factory = new TestApplicationFactory();
        var seed = await factory.SeedAsync();
        var node = new Device { FarmId = seed.FarmAId, ZoneId = seed.ZoneAId, HardwareAddress = "CONFIG-A", DeviceType = DeviceType.SensorNode };
        var other = new Device { FarmId = seed.FarmAId, ZoneId = seed.ZoneAId, HardwareAddress = "CONFIG-B", DeviceType = DeviceType.SensorNode };
        node.Sensors.Add(new DeviceSensor { SensorType = "SENSOR-DHT11", Pin = "GPIO4", SamplingIntervalSec = 120 });
        node.Actuators.Add(new DeviceActuator { ActuatorType = "RELAY", RelayChannel = 6, RatedPowerWatt = 750, MaxDurationMinutes = 12 });
        other.Sensors.Add(new DeviceSensor { SensorType = "SENSOR-SOIL", Pin = "A0" });
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
            db.Devices.AddRange(node, other);
            await db.SaveChangesAsync();
        }
        using var client = factory.CreateClient();
        await Login(client, "owner-a@example.com");
        var response = await client.GetAsync($"/api/v1/devices/{node.Id}");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var sensors = json.RootElement.GetProperty("sensorConfigurations");
        Assert.Equal(1, sensors.GetArrayLength());
        Assert.Equal(node.Sensors.Single().Id, sensors[0].GetProperty("id").GetGuid());
        Assert.Equal("SENSOR-DHT11", sensors[0].GetProperty("sensorType").GetString());
        Assert.Equal(120, sensors[0].GetProperty("samplingIntervalSec").GetInt32());
        var actuator = json.RootElement.GetProperty("actuatorConfigurations")[0];
        Assert.Equal(6, actuator.GetProperty("relayChannel").GetInt32());
        Assert.Equal(750, actuator.GetProperty("ratedPowerWatt").GetDecimal());
        Assert.Equal(JsonValueKind.Null, actuator.GetProperty("flowRateLitersPerMinute").ValueKind);

        var otherResponse = await client.GetAsync($"/api/v1/devices/{other.Id}");
        otherResponse.EnsureSuccessStatusCode();
        using var otherJson = JsonDocument.Parse(await otherResponse.Content.ReadAsStringAsync());
        Assert.Equal("SENSOR-SOIL", otherJson.RootElement.GetProperty("sensorConfigurations")[0].GetProperty("sensorType").GetString());
        Assert.Empty(otherJson.RootElement.GetProperty("actuatorConfigurations").EnumerateArray());
        await Login(client, "owner-b@example.com");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/devices/{node.Id}")).StatusCode);
    }

    private static async Task Login(HttpClient client, string email)
    {
        client.DefaultRequestHeaders.Authorization = null;
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "ValidPassword1!" });
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", json.RootElement.GetProperty("accessToken").GetString());
    }
}
