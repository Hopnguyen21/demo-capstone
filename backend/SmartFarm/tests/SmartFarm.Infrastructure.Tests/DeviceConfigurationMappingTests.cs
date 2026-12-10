using SmartFarm.Application.Features.IoTDeployment;
using SmartFarm.Domain.Entities;
using Xunit;

namespace SmartFarm.Infrastructure.Tests;

public sealed class DeviceConfigurationMappingTests
{
    [Fact]
    public void Device_view_preserves_sensor_identity_and_actual_actuator_channels_and_ratings()
    {
        var device = new Device();
        var first = new DeviceSensor { SensorType = "DHT11", Pin = "GPIO4", Model = "DHT11", Unit = "C", MinValue = -10, SamplingIntervalSec = 120 };
        var second = new DeviceSensor { SensorType = "DHT11", Pin = "GPIO5", SamplingIntervalSec = 90 };
        device.Sensors.Add(first);
        device.Sensors.Add(second);
        device.Actuators.Add(new DeviceActuator { ActuatorType = "RELAY", RelayChannel = 7, MaxDurationMinutes = 8 });
        device.Actuators.Add(new DeviceActuator { ActuatorType = "RELAY", RelayChannel = 3, RatedPowerWatt = 750, FlowRateLitersPerMinute = 25, MaxDurationMinutes = 12 });

        var view = device.ToView();
        Assert.Equal(2, view.SensorConfigurations!.Count);
        Assert.Equal(2, view.SensorConfigurations.Select(s => s.Id).Distinct().Count());
        var sensor = Assert.Single(view.SensorConfigurations.Where(s => s.Id == first.Id));
        Assert.Equal("GPIO4", sensor.Pin);
        Assert.Equal(120, sensor.SamplingIntervalSec);
        Assert.Equal(-10, sensor.MinValue);
        Assert.Equal(new[] { 3, 7 }, view.ActuatorConfigurations!.Select(a => a.RelayChannel));
        Assert.Equal(750, view.ActuatorConfigurations![0].RatedPowerWatt);
        Assert.Equal(25, view.ActuatorConfigurations![0].FlowRateLitersPerMinute);
        Assert.Null(view.ActuatorConfigurations![1].RatedPowerWatt);
        Assert.Null(view.ActuatorConfigurations![1].FlowRateLitersPerMinute);
        Assert.Equal(8, view.ActuatorConfigurations![1].MaxDurationMinutes);
        Assert.Equal(new[] { "DHT11", "DHT11" }, view.Sensors);
    }
}
