using Microsoft.EntityFrameworkCore;
using Pgvector.EntityFrameworkCore;
using SmartFarm.Domain.Common;
using SmartFarm.Domain.Entities;

namespace SmartFarm.Infrastructure.Persistence;

public sealed class SmartFarmDbContext(DbContextOptions<SmartFarmDbContext> options) : DbContext(options)
{
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<AppUser> AppUsers => Set<AppUser>();
    public DbSet<Farm> Farms => Set<Farm>();
    public DbSet<Field> Fields => Set<Field>();
    public DbSet<Zone> Zones => Set<Zone>();
    public DbSet<UserZoneAccess> UserZoneAccesses => Set<UserZoneAccess>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Crop> Crops => Set<Crop>();
    public DbSet<CropVariety> CropVarieties => Set<CropVariety>();
    public DbSet<GrowthProfile> GrowthProfiles => Set<GrowthProfile>();
    public DbSet<GrowthStage> GrowthStages => Set<GrowthStage>();
    public DbSet<GrowthStageIrrigationSession> GrowthStageIrrigationSessions => Set<GrowthStageIrrigationSession>();
    public DbSet<SeasonIrrigationPlan> SeasonIrrigationPlans => Set<SeasonIrrigationPlan>();
    public DbSet<SeasonIrrigationDay> SeasonIrrigationDays => Set<SeasonIrrigationDay>();
    public DbSet<SeasonIrrigationSession> SeasonIrrigationSessions => Set<SeasonIrrigationSession>();
    public DbSet<EnvironmentalRequirement> EnvironmentalRequirements => Set<EnvironmentalRequirement>();
    public DbSet<PlantingSeason> PlantingSeasons => Set<PlantingSeason>();
    public DbSet<SeasonHarvestBatch> SeasonHarvestBatches => Set<SeasonHarvestBatch>();
    public DbSet<SeasonActivityIndex> SeasonActivityIndexes => Set<SeasonActivityIndex>();
    public DbSet<FarmingSeason> FarmingSeasons => Set<FarmingSeason>();
    public DbSet<SeasonAppliedRequirement> SeasonAppliedRequirements => Set<SeasonAppliedRequirement>();
    public DbSet<SeasonStageTransition> SeasonStageTransitions => Set<SeasonStageTransition>();
    public DbSet<DeviceModelDefinition> DeviceModelDefinitions => Set<DeviceModelDefinition>();
    public DbSet<DeviceModelCapability> DeviceModelCapabilities => Set<DeviceModelCapability>();
    public DbSet<DeploymentRequest> DeploymentRequests => Set<DeploymentRequest>();
    public DbSet<DeploymentPlanItem> DeploymentPlanItems => Set<DeploymentPlanItem>();
    public DbSet<DeploymentEstimateItem> DeploymentEstimateItems => Set<DeploymentEstimateItem>();
    public DbSet<DeploymentSurvey> DeploymentSurveys => Set<DeploymentSurvey>();
    public DbSet<DeploymentDecisionHistory> DeploymentDecisionHistory => Set<DeploymentDecisionHistory>();
    public DbSet<Gateway> Gateways => Set<Gateway>();
    public DbSet<FirmwareJob> FirmwareJobs => Set<FirmwareJob>();
    public DbSet<FirmwareRelease> FirmwareReleases => Set<FirmwareRelease>();
    public DbSet<HardwarePreparationSession> HardwarePreparationSessions => Set<HardwarePreparationSession>();
    public DbSet<FirmwareInstallation> FirmwareInstallations => Set<FirmwareInstallation>();
    public DbSet<GatewayEnrollment> GatewayEnrollments => Set<GatewayEnrollment>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<DeviceSensor> DeviceSensors => Set<DeviceSensor>();
    public DbSet<DeviceActuator> DeviceActuators => Set<DeviceActuator>();
    public DbSet<DeviceComponent> DeviceComponents => Set<DeviceComponent>();
    public DbSet<DeviceAssignmentHistory> DeviceAssignmentHistory => Set<DeviceAssignmentHistory>();
    public DbSet<DeviceConnectionTest> DeviceConnectionTests => Set<DeviceConnectionTest>();
    public DbSet<DeviceDiagnosticJob> DeviceDiagnosticJobs => Set<DeviceDiagnosticJob>();
    public DbSet<ServiceRequest> ServiceRequests => Set<ServiceRequest>();
    public DbSet<TelemetryReading> TelemetryReadings => Set<TelemetryReading>();
    public DbSet<AlertRule> AlertRules => Set<AlertRule>();
    public DbSet<AlertRuleEvaluationState> AlertRuleEvaluationStates => Set<AlertRuleEvaluationState>();
    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<AlertHistoryEvent> AlertHistoryEvents => Set<AlertHistoryEvent>();
    public DbSet<ControlSchedule> ControlSchedules => Set<ControlSchedule>();
    public DbSet<AutoControlRule> AutoControlRules => Set<AutoControlRule>();
    public DbSet<ActuatorCommand> ActuatorCommands => Set<ActuatorCommand>();
    public DbSet<ActuatorCommandEvent> ActuatorCommandEvents => Set<ActuatorCommandEvent>();
    public DbSet<AiConsultationRequest> AiConsultationRequests => Set<AiConsultationRequest>();
    public DbSet<AiConversation> AiConversations => Set<AiConversation>();
    public DbSet<AiRecommendation> AiRecommendations => Set<AiRecommendation>();
    public DbSet<AiRecommendationDecision> AiRecommendationDecisions => Set<AiRecommendationDecision>();
    public DbSet<InventoryItem> InventoryItems => Set<InventoryItem>();
    public DbSet<MaterialRequirementLink> MaterialRequirementLinks => Set<MaterialRequirementLink>();
    public DbSet<InventoryTransaction> InventoryTransactions => Set<InventoryTransaction>();
    public DbSet<LowStockAlert> LowStockAlerts => Set<LowStockAlert>();
    public DbSet<FarmTask> FarmTasks => Set<FarmTask>();
    public DbSet<FarmTaskHistory> FarmTaskHistory => Set<FarmTaskHistory>();
    public DbSet<FarmTaskAssignment> FarmTaskAssignments => Set<FarmTaskAssignment>();
    public DbSet<FarmInvitation> FarmInvitations => Set<FarmInvitation>();
    public DbSet<FinanceTransaction> FinanceTransactions => Set<FinanceTransaction>();
    public DbSet<ServiceRequestHistory> ServiceRequestHistories => Set<ServiceRequestHistory>();
    public DbSet<DeviceReplacement> DeviceReplacements => Set<DeviceReplacement>();
    public DbSet<Notification> Notifications => Set<Notification>();
    // New platform-level entities
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<PlatformSetting> PlatformSettings => Set<PlatformSetting>();
    public DbSet<PlatformHardwareItem> PlatformHardwareItems => Set<PlatformHardwareItem>();
    public DbSet<ServiceRequestQuotation> ServiceRequestQuotations => Set<ServiceRequestQuotation>();
    public DbSet<ServiceRequestQuotationItem> ServiceRequestQuotationItems => Set<ServiceRequestQuotationItem>();
    public DbSet<ServiceRequestPayment> ServiceRequestPayments => Set<ServiceRequestPayment>();
    public DbSet<ZoneContract> ZoneContracts => Set<ZoneContract>();
    public DbSet<ZoneContractRenewal> ZoneContractRenewals => Set<ZoneContractRenewal>();
    public DbSet<DeviceDepreciation> DeviceDepreciations => Set<DeviceDepreciation>();

    // New Modules: StockOut, StockIn, Bill, ContractPackage
    public DbSet<StockOut> StockOuts => Set<StockOut>();
    public DbSet<StockOutDetail> StockOutDetails => Set<StockOutDetail>();
    public DbSet<StockIn> StockIns => Set<StockIn>();
    public DbSet<StockInDetail> StockInDetails => Set<StockInDetail>();
    public DbSet<Bill> Bills => Set<Bill>();
    public DbSet<ContractPackage> ContractPackages => Set<ContractPackage>();
    public DbSet<DiscountCode> DiscountCodes => Set<DiscountCode>();
    public DbSet<FieldSurveyReport> FieldSurveyReports => Set<FieldSurveyReport>();
    public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();

    // ─── RAG Knowledge Base ──────────────────────────────────────────────────
    public DbSet<AgricultureDocument> AgricultureDocuments => Set<AgricultureDocument>();
    public DbSet<AgricultureKnowledgeChunk> AgricultureKnowledgeChunks => Set<AgricultureKnowledgeChunk>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("postgis");
        // Bật pgvector extension để lưu và tìm kiếm embedding vector
        modelBuilder.HasPostgresExtension("vector");
        modelBuilder.Entity<PlatformSetting>().HasKey(x => x.Key);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(SmartFarmDbContext).Assembly);

        if (Database.ProviderName != "Npgsql.EntityFrameworkCore.PostgreSQL")
        {
            modelBuilder.Entity<AgricultureKnowledgeChunk>().Ignore(x => x.Embedding);
        }

        base.OnModelCreating(modelBuilder);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        foreach (var entry in ChangeTracker.Entries<AuditableEntity>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedAtUtc = now;
            }

            if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAtUtc = now;
            }
        }

        return base.SaveChangesAsync(cancellationToken);
    }

    // Keep original audit times when importing a database snapshot.
    internal Task<int> SaveRestoredChangesAsync(CancellationToken cancellationToken) =>
        base.SaveChangesAsync(cancellationToken);
}
