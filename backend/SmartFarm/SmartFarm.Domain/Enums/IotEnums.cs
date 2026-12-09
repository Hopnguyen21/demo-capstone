namespace SmartFarm.Domain.Enums;

public enum DeploymentRequestStatus { Draft, Submitted, Accepted, Surveyed, PlanConfirmed, Installing, Completed, MaintenanceRequired, Cancelled }
// Keep legacy combined-node values readable from existing deployments.
public enum DeviceType { SensorNode, ActuatorNode, SensorAndActuatorNode }
public enum DeviceStatus { Unassigned, Assigned, SensorsConfigured, ActuatorsConfigured, Online, Offline, MaintenanceRequired, Decommissioned }
public enum HardwarePreparationStatus { HardwarePreparation, FirmwarePrepared, IdentityVerified, ConnectivityVerified, ReadyForDeployment, Faulty, Maintenance }
public enum FirmwareUploadMethod { Ota, UsbManual }
public enum FirmwareInstallationResult { Started, Succeeded, Failed }
public enum GatewayStatus { Provisioned, Online, Offline }
public enum FirmwareJobStatus { Scheduled, CommandSent, InProgress, Succeeded, Failed, RolledBack, TimedOut }
public enum FirmwareReleaseStatus { Imported, PendingReview, Approved, Denied, Deprecated, Revoked }
public enum DiagnosticJobStatus { Pending, Sent, Acknowledged, Failed, TimedOut, Cancelled }
public enum ServiceRequestStatus { Open, Assigned, InProgress, Diagnosed, WorkCompleted, Verified, Resolved, Closed, Cancelled }
public enum AlertSeverity { Info, Warning, Critical }
public enum AlertStatus { Open, Acknowledged, Resolved }
public enum AlertEventType { Created, Acknowledged, Resolved, ActionQueued }
