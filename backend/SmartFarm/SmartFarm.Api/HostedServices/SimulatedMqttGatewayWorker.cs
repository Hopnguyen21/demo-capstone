using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using SmartFarm.Application.Features.Control;
using SmartFarm.Domain.Enums;
using SmartFarm.Infrastructure.Persistence;

namespace SmartFarm.Api.HostedServices;

public sealed class SimulatedMqttGatewayWorker(
    IHostEnvironment environment,
    IConfiguration configuration,
    IServiceScopeFactory scopes,
    SimulationMonitorState monitor,
    ILogger<SimulatedMqttGatewayWorker> logger) : BackgroundService
{
    private static readonly string Topic = $"smartfarm/gateways/{SimulationMonitorState.DemoGatewayId}";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!environment.IsDevelopment() || !configuration.GetValue<bool>("SimulatedIot:Enabled") ||
            !configuration.GetValue("Mqtt:Enabled", true))
            return;

        var listenAddress = configuration.GetValue<string>("Mqtt:ListenAddress") ?? "0.0.0.0";
        var host = listenAddress switch { "0.0.0.0" => "127.0.0.1", "::" => "::1", _ => listenAddress };
        var options = new MqttClientOptionsBuilder()
            .WithClientId(SimulationMonitorState.DemoMqttClientId)
            .WithTcpServer(host, configuration.GetValue("Mqtt:Port", 1883))
            .WithCleanSession()
            .Build();
        var factory = new MqttFactory();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var client = factory.CreateMqttClient();
                client.DisconnectedAsync += _ =>
                {
                    monitor.SetMqttGatewayReady(false);
                    return Task.CompletedTask;
                };
                var commands = Channel.CreateUnbounded<Downlink>();
                client.ApplicationMessageReceivedAsync += args =>
                {
                    if (args.ApplicationMessage.Topic != Topic + "/commands") return Task.CompletedTask;
                    try
                    {
                        var command = JsonSerializer.Deserialize<Downlink>(args.ApplicationMessage.PayloadSegment.AsSpan(), Json);
                        if (command is not null && command.DeviceId == SimulationMonitorState.DemoDeviceId &&
                            command.Action is "TurnOn" or "TurnOff")
                            commands.Writer.TryWrite(command);
                    }
                    catch (JsonException ex)
                    {
                        logger.LogWarning(ex, "Invalid MQTT downlink for the simulated gateway.");
                    }
                    return Task.CompletedTask;
                };

                await client.ConnectAsync(options, stoppingToken);
                await client.SubscribeAsync(factory.CreateSubscribeOptionsBuilder()
                    .WithTopicFilter(f => f.WithTopic(Topic + "/commands")
                        .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
                    .Build(), stoppingToken);
                monitor.SetMqttGatewayReady(true);
                logger.LogInformation("Simulated Lô C3 gateway subscribed to MQTT commands.");
                await RunSessionAsync(client, commands.Reader, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Simulated MQTT gateway disconnected; retrying.");
            }
            finally
            {
                monitor.SetMqttGatewayReady(false);
            }

            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task RunSessionAsync(IMqttClient client, ChannelReader<Downlink> commands, CancellationToken ct)
    {
        while (client.IsConnected && !ct.IsCancellationRequested)
        {
            await PublishAsync(client, "/heartbeat", "{}", ct);
            await PublishCompletedCommandsAsync(client, ct);
            using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(ct);
            heartbeat.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                while (await commands.WaitToReadAsync(heartbeat.Token))
                {
                    if (commands.TryRead(out var command))
                        await AcknowledgeAsync(client, command, ct);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }
    }

    private async Task PublishCompletedCommandsAsync(IMqttClient client, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        var now = DateTime.UtcNow;
        var completed = await db.ActuatorCommands.AsNoTracking()
            .Where(command => command.GatewayId == SimulationMonitorState.DemoGatewayId &&
                command.DeviceId == SimulationMonitorState.DemoDeviceId &&
                command.Status == ActuatorCommandStatus.Acknowledged &&
                command.Action == ActuatorCommandAction.TurnOn && command.ObservedState == "Running" &&
                command.CancellationRequestedAtUtc == null && command.ExecutionEndsAtUtc <= now &&
                command.Events.Any(e => e.EventKind == CommandEventKind.Published &&
                    e.Detail != null && e.Detail.StartsWith(CommandDeliveryAudit.MqttPrefix)))
            .Select(command => new { command.Id, command.DeviceId })
            .ToListAsync(ct);

        foreach (var command in completed)
        {
            if (monitor.IsNodeDisconnected(command.DeviceId)) continue;
            await PublishAsync(client, "/actuator-feedback", JsonSerializer.Serialize(new
            {
                commandId = command.Id, command.DeviceId, status = "Acknowledged",
                observedState = "Off", occurredAtUtc = now
            }, Json), ct);
        }
    }

    private async Task AcknowledgeAsync(IMqttClient client, Downlink command, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartFarmDbContext>();
        // MQTT delivery can beat the database commit of Sent or CancellationRequested.
        for (var attempt = 0; attempt < 12; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
            if (monitor.IsNodeDisconnected(command.DeviceId)) return;
            var stored = await db.ActuatorCommands.AsNoTracking()
                .Where(c => c.Id == command.CommandId && c.GatewayId == SimulationMonitorState.DemoGatewayId &&
                            c.DeviceId == command.DeviceId && c.ActuatorId == command.ActuatorId)
                .Select(c => new { c.Action, c.CancellationRequestedAtUtc, c.Status })
                .SingleOrDefaultAsync(ct);
            if (stored is null) continue;
            if (stored.Status is ActuatorCommandStatus.Failed or ActuatorCommandStatus.TimedOut or ActuatorCommandStatus.Cancelled)
                return;

            var cancelling = command.Action == "TurnOff" && stored.Action == ActuatorCommandAction.TurnOn;
            if (!cancelling && !string.Equals(command.Action, stored.Action.ToString(), StringComparison.Ordinal))
                return;
            if (!cancelling && (stored.Status == ActuatorCommandStatus.Acknowledged || stored.CancellationRequestedAtUtc is not null))
                return;
            if (cancelling ? stored.CancellationRequestedAtUtc is null : stored.Status != ActuatorCommandStatus.Sent)
                continue;

            await PublishAsync(client, "/actuator-feedback", JsonSerializer.Serialize(new
            {
                command.CommandId, command.DeviceId,
                status = cancelling ? "Cancelled" : "Acknowledged",
                observedState = command.Action == "TurnOn" ? "Running" : "Off",
                occurredAtUtc = DateTime.UtcNow
            }, Json), ct);
            logger.LogInformation("Simulated gateway published MQTT feedback for command {CommandId}.", command.CommandId);
            return;
        }
    }

    private static Task PublishAsync(IMqttClient client, string suffix, string payload, CancellationToken ct) =>
        client.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic(Topic + suffix)
            .WithPayload(payload)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build(), ct);

    private sealed record Downlink(Guid CommandId, Guid DeviceId, Guid ActuatorId, string Action);
}
