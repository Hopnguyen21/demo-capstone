using SmartFarm.Domain.Enums;

namespace SmartFarm.Application.Features.Control;

public sealed record CreateScheduleCommand(string Name, Guid ActuatorId, string CronExpression, int DurationSeconds, bool EnableRainDelay, decimal RainThresholdPercent, Guid? PlantingSeasonId = null);
public sealed record UpdateScheduleCommand(string Name, string CronExpression, int DurationSeconds, bool EnableRainDelay, decimal RainThresholdPercent, bool IsActive);
public sealed record ScheduleView(Guid ScheduleId, Guid ZoneId, Guid ActuatorId, string Name, string CronExpression, int DurationSeconds, bool EnableRainDelay, decimal RainThresholdPercent, bool IsActive, DateTime NextRunAtUtc, Guid? PlantingSeasonId = null, string? TimeZone = null, string? PlantingSeasonName = null);

public sealed record CreateAutoRuleCommand(string Name, EnvironmentalParameterCode ParameterCode, AutoRuleOperator Operator, decimal Threshold, int ConditionDurationMinutes, Guid ActuatorId, ActuatorCommandAction Action, int DurationSeconds, int Priority, int CooldownMinutes, bool EnableRainDelay, decimal RainThresholdPercent);
public sealed record UpdateAutoRuleCommand(string Name, decimal Threshold, int ConditionDurationMinutes, ActuatorCommandAction Action, int DurationSeconds, int Priority, int CooldownMinutes, bool EnableRainDelay, decimal RainThresholdPercent, bool IsActive);
public sealed record AutoRuleView(Guid RuleId, Guid ZoneId, string Name, EnvironmentalParameterCode ParameterCode, AutoRuleOperator Operator, decimal Threshold, int ConditionDurationMinutes, Guid ActuatorId, ActuatorCommandAction Action, int DurationSeconds, int Priority, int CooldownMinutes, bool EnableRainDelay, decimal RainThresholdPercent, bool IsActive, DateTime? LastTriggeredAtUtc);

public sealed record ManualCommandRequest(ActuatorCommandAction Action, int DurationSeconds, bool OverrideActiveSchedules, string IdempotencyKey, string? Notes);
public sealed record CommandEventView(Guid EventId, CommandEventKind EventKind, ActuatorCommandStatus Status, DateTime OccurredAtUtc, string? Detail, string? ObservedState);
public sealed record ActuatorCommandView(Guid CommandId, Guid ZoneId, Guid ActuatorId, Guid DeviceId, CommandTriggerSource TriggerSource, Guid? TriggeredByUserId, ActuatorCommandAction Action, int DurationSeconds, ActuatorCommandStatus Status, DateTime QueuedAtUtc, DateTime? SentAtUtc, DateTime? AcknowledgedAtUtc, DateTime? ExecutionEndsAtUtc, DateTime? CancellationRequestedAtUtc, string? ObservedState, string? ErrorCode, string? ErrorMessage, IReadOnlyList<CommandEventView> Events, Guid? PlantingSeasonId = null, string? PlantingSeasonName = null);
public sealed record ActuatorStatusView(Guid ActuatorId, string ActuatorType, string CurrentState, Guid? CommandId, DateTime? FeedbackAtUtc, DateTime? ExecutionEndsAtUtc, int? RemainingSeconds);
public sealed record SeasonIrrigationRunView(
    Guid CommandId, Guid ActuatorId, string ActuatorType, int RelayChannel, CommandTriggerSource TriggerSource,
    DateTime? ScheduledAtUtc, DateTime QueuedAtUtc, DateTime? ConfirmedStartedAtUtc, DateTime? ConfirmedStoppedAtUtc,
    int DurationSeconds, ActuatorCommandStatus Status, string? ErrorCode, string? ErrorMessage);
public sealed record SeasonIrrigationHistoryView(Guid PlantingSeasonId, string TimeZone, IReadOnlyList<SeasonIrrigationRunView> Runs);
public sealed record CommandHistoryView(Guid ZoneId, IReadOnlyList<ActuatorCommandView> Commands);
public sealed record ZoneActuatorItemView(Guid ActuatorId, Guid DeviceId, Guid FarmId, Guid ZoneId, string Name, string ActuatorCode, string ActuatorType, int RelayChannel, string Status, decimal? RatedPowerWatt, int MaxDurationMinutes, decimal? FlowRateLitersPerMinute, string NodeCode, bool EmergencyLocked = false, DateTime? AutomationHoldUntilUtc = null, string? ActiveSource = null, string? EmergencyStopStatus = null, string? PendingAction = null, bool IsIrrigationActuator = false);

public sealed record CommandDispatchEnvelope(Guid CommandId, Guid GatewayId, Guid DeviceId, Guid ActuatorId, ActuatorCommandAction Action, int DurationSeconds, DateTime HardwareCutoffAtUtc);
public enum CommandDeliveryPath { Unspecified, Mqtt, DirectSimulation }

public sealed record CommandTransportResult(bool Published, string? ErrorCode = null, string? ErrorMessage = null, CommandDeliveryPath DeliveryPath = CommandDeliveryPath.Unspecified);

public static class CommandDeliveryAudit
{
    public const string MqttPrefix = "MQTT: ";
    public const string DirectSimulationPrefix = "DIRECT_SIMULATION: ";

    public static string Describe(CommandDeliveryPath path, string message) => path switch
    {
        CommandDeliveryPath.Mqtt => MqttPrefix + message,
        CommandDeliveryPath.DirectSimulation => DirectSimulationPrefix + message,
        _ => message
    };
}
public sealed record ActuatorFeedbackEnvelope(Guid GatewayId, Guid CommandId, Guid DeviceId, ActuatorCommandStatus Status, string? ObservedState, DateTime OccurredAtUtc, string? ErrorCode, string? ErrorMessage);
public sealed record MqttActuatorFeedbackMessage(string Topic, TelemetryAlerts.GatewayTransportIdentity Identity, ReadOnlyMemory<byte> Payload);
public sealed record RainForecastResult(bool Available, decimal? ProbabilityPercent);
