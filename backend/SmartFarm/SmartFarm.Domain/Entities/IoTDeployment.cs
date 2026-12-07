using SmartFarm.Domain.Common;
using SmartFarm.Domain.Enums;

namespace SmartFarm.Domain.Entities;

public sealed class DeviceModelDefinition : AuditableEntity
{
    public string Name { get; set; } = string.Empty;
    public DeviceType DeviceType { get; set; }
    public decimal CoverageAreaM2 { get; set; }
    public bool IsActive { get; set; } = true;
    public ICollection<DeviceModelCapability> Capabilities { get; } = new List<DeviceModelCapability>();
}

public sealed class DeviceModelCapability
{
    public Guid DeviceModelDefinitionId { get; set; }
    public DeviceModelDefinition DeviceModelDefinition { get; set; } = null!;
    public EnvironmentalParameterCode ParameterCode { get; set; }
}

public sealed class DeploymentRequest : AuditableEntity
{
    public Guid TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;
    public Guid FarmId { get; set; }
    public Farm Farm { get; set; } = null!;
    public Guid ZoneId { get; set; }
    public Zone Zone { get; set; } = null!;
    public Guid PlantingSeasonId { get; set; }
    public PlantingSeason PlantingSeason { get; set; } = null!;
    public Guid OwnerUserId { get; set; }
    public AppUser OwnerUser { get; set; } = null!;
    public Guid? TechnicianUserId { get; set; }
    public AppUser? TechnicianUser { get; set; }
    public DeploymentRequestStatus Status { get; set; }
    public string RequiredParametersCsv { get; set; } = string.Empty;
    public string? OwnerNotes { get; set; }
    /// <summary>Immutable JSON snapshot of the owner-side IoT estimation inputs and result.</summary>
    public string? EstimateSnapshotJson { get; set; }
    public string? FailureCode { get; set; }
    public string? FailureDescription { get; set; }
    public DateTime? SubmittedAtUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public bool? ConnectivityCheckPassed { get; set; }
    public DateTime? ConnectivityCheckedAtUtc { get; set; }
    public string? ConnectivityEvidence { get; set; }
    public ICollection<DeploymentPlanItem> PlanItems { get; } = new List<DeploymentPlanItem>();
    public ICollection<DeploymentEstimateItem> EstimateItems { get; } = new List<DeploymentEstimateItem>();
    public ICollection<DeploymentSurvey> Surveys { get; } = new List<DeploymentSurvey>();
    public ICollection<DeploymentDecisionHistory> Decisions { get; } = new List<DeploymentDecisionHistory>();
}

public sealed class DeploymentPlanItem : AuditableEntity
{
    public Guid DeploymentRequestId { get; set; }
    public DeploymentRequest DeploymentRequest { get; set; } = null!;
    public Guid DeviceModelDefinitionId { get; set; }
    public DeviceModelDefinition DeviceModelDefinition { get; set; } = null!;
    public int Quantity { get; set; }
    public string? InstallationNotes { get; set; }
}

/// <summary>
/// Dòng dự toán thiết bị của Owner, lưu kèm yêu cầu triển khai (ảnh chụp tại thời điểm lưu). Đây là danh sách để kỹ thuật viên
/// chỉnh sửa khi lập báo giá/hợp đồng; KHÔNG phải kế hoạch thiết bị chính thức (DeploymentPlanItem trỏ tới mô hình thiết bị).
/// Mã/tên/đơn giá được chụp lại nên vẫn đọc được dù bản ghi kho sau này bị sửa hoặc xóa.
/// </summary>
public sealed class DeploymentEstimateItem : AuditableEntity
{
    public Guid DeploymentRequestId { get; set; }
    public DeploymentRequest DeploymentRequest { get; set; } = null!;
    /// <summary>Tham chiếu mềm tới PlatformHardwareItems (không có khóa ngoại). Null với dòng thi công.</summary>
    public Guid? HardwareItemId { get; set; }
    public int SortOrder { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Model { get; set; }
    /// <summary>Gateway | SensorNode | ActuatorNode | InstallKit | Installation.</summary>
    public string Role { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public string? Notes { get; set; }
}

public sealed class DeploymentSurvey : AuditableEntity
{
    public Guid DeploymentRequestId { get; set; }
    public DeploymentRequest DeploymentRequest { get; set; } = null!;
    public Guid TechnicianUserId { get; set; }
    public AppUser TechnicianUser { get; set; } = null!;
    public bool IsFeasible { get; set; }
    public string SiteConditions { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
}

public sealed class DeploymentDecisionHistory : AuditableEntity
{
    public Guid DeploymentRequestId { get; set; }
    public DeploymentRequest DeploymentRequest { get; set; } = null!;
    public Guid ActorUserId { get; set; }
    public AppUser ActorUser { get; set; } = null!;
    public string DecisionType { get; set; } = string.Empty;
    public string FromStatus { get; set; } = string.Empty;
    public string ToStatus { get; set; } = string.Empty;
    public string? Notes { get; set; }
}

public sealed class Gateway : AuditableEntity
{
    public Guid? FarmId { get; set; }
    public Farm? Farm { get; set; }
    public Guid? DeploymentRequestId { get; set; }
    public DeploymentRequest? DeploymentRequest { get; set; }
    public string MacAddress { get; set; } = string.Empty;
    public string GatewaySerial { get; set; } = string.Empty;
    public string FrequencyBand { get; set; } = string.Empty;
    public string FirmwareVersion { get; set; } = string.Empty;
    public string MqttClientId { get; set; } = string.Empty;
    public string ClientCertificateFingerprint { get; set; } = string.Empty;
    public GatewayStatus Status { get; set; } = GatewayStatus.Provisioned;
    public DateTime? LastSeenAtUtc { get; set; }
    public int TelemetryIntervalSec { get; set; } = 60;
    public int SamplesPerInterval { get; set; } = 1;
    public string AntennaDirection { get; set; } = "Omnidirectional";
    public string? InstallationLocation { get; set; }
    public string ConfiguredNodeIdsCsv { get; set; } = string.Empty;
    public DateTime? ConfiguredAtUtc { get; set; }
    public int ConfigVersion { get; set; } = 1;
    public int PollingIntervalSeconds { get; set; } = 60;
    public int HeartbeatIntervalSeconds { get; set; } = 15;
    public int ResponseTimeoutMs { get; set; } = 3000;
    public int RetryCount { get; set; } = 2;
    public string ConfigSyncStatus { get; set; } = "Applied";
    public long LastAckedSequenceNumber { get; set; } = 0;
    public ICollection<Device> Devices { get; } = new List<Device>();
}

public sealed class GatewayEnrollment : AuditableEntity
{
    public Guid? GatewayId { get; set; }
    public Gateway? Gateway { get; set; }
    public Guid HardwareItemId { get; set; }
    public PlatformHardwareItem HardwareItem { get; set; } = null!;
    public Guid TechnicianUserId { get; set; }
    public AppUser TechnicianUser { get; set; } = null!;
    public string MacAddress { get; set; } = string.Empty;
    public string ChipId { get; set; } = string.Empty;
    public string GatewaySerial { get; set; } = string.Empty;
    public string BootstrapTokenHash { get; set; } = string.Empty;
    public string BootstrapFirmwareVersion { get; set; } = string.Empty;
    public string Status { get; set; } = "Pending";
    public DateTime? EnrolledAtUtc { get; set; }
    public DateTime? HandshakeVerifiedAtUtc { get; set; }
    public string? Notes { get; set; }
}

public sealed class FirmwareJob : AuditableEntity
{
    public Guid GatewayId { get; set; }
    public Gateway Gateway { get; set; } = null!;
    public Guid FirmwareReleaseId { get; set; }
    public FirmwareRelease FirmwareRelease { get; set; } = null!;
    public string TargetVersion { get; set; } = string.Empty;
    public string FirmwareUrl { get; set; } = string.Empty;
    public string? ArtifactSha256 { get; set; }
    public DateTime ScheduledAtUtc { get; set; }
    public FirmwareJobStatus Status { get; set; } = FirmwareJobStatus.Scheduled;
    public string? CommandId { get; set; }
    public int AttemptCount { get; set; }
    public DateTime? CommandSentAtUtc { get; set; }
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class FirmwareRelease : AuditableEntity
{
    public string HardwareTarget { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string ProtocolVersion { get; set; } = string.Empty;
    public string? SourceRepository { get; set; }
    public string? GitTag { get; set; }
    public string? CommitSha { get; set; }
    public string ArtifactUrl { get; set; } = string.Empty;
    public string? ArtifactSha256 { get; set; }
    public string? ReleaseNotes { get; set; }
    public FirmwareReleaseStatus Status { get; set; } = FirmwareReleaseStatus.Imported;
    public DateTime? PublishedAtUtc { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public AppUser? ApprovedByUser { get; set; }
}

/// <summary>Phiên chuẩn bị phần cứng trước khi thiết bị được phép đưa lên GIS.</summary>
public sealed class HardwarePreparationSession : AuditableEntity
{
    public Guid HardwareItemId { get; set; }
    public PlatformHardwareItem HardwareItem { get; set; } = null!;
    public Guid TechnicianUserId { get; set; }
    public AppUser TechnicianUser { get; set; } = null!;
    public string DeviceType { get; set; } = string.Empty;
    public HardwarePreparationStatus Status { get; set; } = HardwarePreparationStatus.HardwarePreparation;
    public string? NodeId { get; set; }
    public int? LoRaAddress { get; set; }
    public string? BoardProfile { get; set; }
    public string? Notes { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public bool? ConnectivityCheckPassed { get; set; }
    public DateTime? ConnectivityCheckedAtUtc { get; set; }
    public string? ConnectivityEvidence { get; set; }
}

public sealed class FirmwareInstallation : AuditableEntity
{
    public Guid? FirmwareReleaseId { get; set; }
    public FirmwareRelease? FirmwareRelease { get; set; }
    public Guid PreparationSessionId { get; set; }
    public HardwarePreparationSession PreparationSession { get; set; } = null!;
    public Guid TechnicianUserId { get; set; }
    public AppUser TechnicianUser { get; set; } = null!;
    public string FirmwareVersion { get; set; } = string.Empty;
    public FirmwareUploadMethod UploadMethod { get; set; }
    public string? BoardProfile { get; set; }
    public string? BootloaderProfile { get; set; }
    public FirmwareInstallationResult Result { get; set; } = FirmwareInstallationResult.Started;
    public string? ErrorMessage { get; set; }
    public string? Notes { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
}

public sealed class Device : AuditableEntity
{
    public Guid? HardwareItemId { get; set; }
    public PlatformHardwareItem? HardwareItem { get; set; }
    public Guid FarmId { get; set; }
    public Farm Farm { get; set; } = null!;
    public Guid GatewayId { get; set; }
    public Gateway Gateway { get; set; } = null!;
    public int? LoRaAddress { get; set; }
    public Guid DeploymentRequestId { get; set; }
    public DeploymentRequest DeploymentRequest { get; set; } = null!;
    public Guid? ZoneId { get; set; }
    public Zone? Zone { get; set; }
    public Guid? DeviceModelDefinitionId { get; set; }
    public DeviceModelDefinition? DeviceModelDefinition { get; set; }
    public string HardwareAddress { get; set; } = string.Empty;
    public DeviceType DeviceType { get; set; }
    public DeviceStatus Status { get; set; } = DeviceStatus.Unassigned;
    public string? InstallationNotes { get; set; }
    public decimal? GpsLatitude { get; set; }
    public decimal? GpsLongitude { get; set; }
    public int? BatteryLevel { get; set; }
    public decimal? Rssi { get; set; }
    public DateTime? DecommissionedAtUtc { get; set; }
    public DateTime? LastSeenAtUtc { get; set; }
    public int? HeartbeatIntervalSeconds { get; set; }
    public ICollection<DeviceSensor> Sensors { get; } = new List<DeviceSensor>();
    public ICollection<DeviceActuator> Actuators { get; } = new List<DeviceActuator>();
    public ICollection<DeviceAssignmentHistory> AssignmentHistory { get; } = new List<DeviceAssignmentHistory>();
    public ICollection<DeviceConnectionTest> ConnectionTests { get; } = new List<DeviceConnectionTest>();
}

public sealed class DeviceSensor : AuditableEntity
{
    public Guid DeviceId { get; set; }
    public Device Device { get; set; } = null!;
    public string SensorType { get; set; } = string.Empty;
    public string? Pin { get; set; }
    public string? Model { get; set; }
    public string? Interface { get; set; }
    public string Unit { get; set; } = string.Empty;
    public decimal? MinValue { get; set; }
    public decimal? MaxValue { get; set; }
    public int SamplingIntervalSec { get; set; } = 60;
}

public sealed class DeviceActuator : AuditableEntity
{
    public Guid DeviceId { get; set; }
    public Device Device { get; set; } = null!;
    public string ActuatorType { get; set; } = string.Empty;
    public int RelayChannel { get; set; }
    public decimal? RatedPowerWatt { get; set; }
    public decimal? FlowRateLitersPerMinute { get; set; }
    public int MaxDurationMinutes { get; set; }
    public bool EmergencyLocked { get; set; }
    public DateTime? AutomationHoldUntilUtc { get; set; }
}

/// <summary>Consumable/support material declared on a node, such as LoRa, wire, resistor or connectors.</summary>
public sealed class DeviceComponent : AuditableEntity
{
    public Guid DeviceId { get; set; }
    public Device Device { get; set; } = null!;
    public Guid HardwareItemId { get; set; }
    public PlatformHardwareItem HardwareItem { get; set; } = null!;
    public string ComponentType { get; set; } = string.Empty;
    public int Quantity { get; set; } = 1;
    public string Unit { get; set; } = "Cái";
    public string? Notes { get; set; }
}

public sealed class DeviceAssignmentHistory : AuditableEntity
{
    public Guid DeviceId { get; set; }
    public Device Device { get; set; } = null!;
    public Guid? ZoneId { get; set; }
    public Zone? Zone { get; set; }
    public Guid TechnicianUserId { get; set; }
    public AppUser TechnicianUser { get; set; } = null!;
    public string Action { get; set; } = string.Empty;
    public string? Notes { get; set; }
}

public sealed class DeviceConnectionTest : AuditableEntity
{
    public Guid DeviceId { get; set; }
    public Device Device { get; set; } = null!;
    public Guid DeploymentRequestId { get; set; }
    public DeploymentRequest DeploymentRequest { get; set; } = null!;
    public Guid TechnicianUserId { get; set; }
    public AppUser TechnicianUser { get; set; } = null!;
    public bool Succeeded { get; set; }
    public decimal? Rssi { get; set; }
    public decimal? Snr { get; set; }
    public int? RoundTripLatencyMs { get; set; }
    public DateTime ObservedAtUtc { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class DeviceDiagnosticJob : AuditableEntity
{
    public Guid DeviceId { get; set; }
    public Device Device { get; set; } = null!;
    public Guid TechnicianUserId { get; set; }
    public AppUser TechnicianUser { get; set; } = null!;
    public string Action { get; set; } = string.Empty;
    public decimal? NewFrequencyChannel { get; set; }
    public int? IncreaseTxPowerDbm { get; set; }
    public DiagnosticJobStatus Status { get; set; } = DiagnosticJobStatus.Pending;
}

public sealed class ServiceRequest : AuditableEntity
{
    public Guid TenantId { get; set; }
    public Tenant Tenant { get; set; } = null!;
    public Guid FarmId { get; set; }
    public Farm Farm { get; set; } = null!;
    public Guid ZoneId { get; set; }
    public Zone Zone { get; set; } = null!;
    public Guid DeploymentRequestId { get; set; }
    public DeploymentRequest DeploymentRequest { get; set; } = null!;
    public Guid? DeviceId { get; set; }
    public Device? Device { get; set; }
    public string Source { get; set; } = string.Empty;
    public string FailureCode { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public ServiceRequestStatus Status { get; set; } = ServiceRequestStatus.Open;
    public Guid? CreatedByOwnerId { get; set; }
    public Guid? AssignedTechnicianId { get; set; }
    public AppUser? AssignedTechnician { get; set; }
    public string? InspectionNotes { get; set; }
    public string? Diagnosis { get; set; }
    public ServiceResolutionAction? ResolutionAction { get; set; }
    public string? WorkPerformed { get; set; }
    public Guid? CurrentDeviceId { get; set; }
    public Device? CurrentDevice { get; set; }
    public DateTime? AcceptedAtUtc { get; set; }
    public DateTime? ClosedAtUtc { get; set; }
    // Contract & payment milestone flags
    public bool IsContractSigned { get; set; } = false;
    public bool IsDepositPaid { get; set; } = false;
    public bool IsAcceptanceSigned { get; set; } = false;
    public bool IsFullyPaid { get; set; } = false;
    public ICollection<ServiceRequestHistory> History { get; } = new List<ServiceRequestHistory>();
    public ICollection<DeviceReplacement> Replacements { get; } = new List<DeviceReplacement>();
    public ICollection<ServiceRequestQuotation> Quotations { get; } = new List<ServiceRequestQuotation>();
    public ICollection<ServiceRequestPayment> Payments { get; } = new List<ServiceRequestPayment>();
}
