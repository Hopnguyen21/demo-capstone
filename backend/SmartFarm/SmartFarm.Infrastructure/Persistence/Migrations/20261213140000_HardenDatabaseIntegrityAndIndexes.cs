using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

/// <summary>
/// Tăng cường toàn vẹn dữ liệu và hiệu năng truy vấn:
/// 1. Đổi 10 khóa ngoại từ CASCADE sang RESTRICT trên các bảng hợp đồng, khấu hao, báo giá và thanh toán.
/// 2. Bổ sung 7 khóa ngoại còn thiếu (TenantId/FarmId/ActionActuatorId).
/// 3. Bật NULLS NOT DISTINCT cho 2 unique index có cột nullable (material_requirement_links, growth_profiles).
/// 4. Chuẩn hóa precision numeric(18,2) cho các cột tiền tệ và bổ sung các index truy vấn nóng.
/// </summary>
[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261213140000_HardenDatabaseIntegrityAndIndexes")]
public sealed class HardenDatabaseIntegrityAndIndexes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // 1. Đổi CASCADE -> RESTRICT trên bảng tài chính, hợp đồng, khấu hao
        UpdateFinanceDeleteActions(migrationBuilder, ReferentialAction.Restrict);

        // 2. Bổ sung 7 khóa ngoại còn thiếu
        migrationBuilder.AddForeignKey("FK_agriculture_documents_tenants_tenant_id", "agriculture_documents", "tenant_id", "tenants", principalColumn: "id", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey("FK_alert_rules_device_actuators_ActionActuatorId", "alert_rules", "ActionActuatorId", "device_actuators", principalColumn: "id", onDelete: ReferentialAction.SetNull);
        migrationBuilder.AddForeignKey("FK_Bills_tenants_TenantId", "Bills", "TenantId", "tenants", principalColumn: "id", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey("FK_farm_tasks_farms_farm_id", "farm_tasks", "farm_id", "farms", principalColumn: "id", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey("FK_farm_tasks_tenants_tenant_id", "farm_tasks", "tenant_id", "tenants", principalColumn: "id", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey("FK_StockIns_tenants_TenantId", "StockIns", "TenantId", "tenants", principalColumn: "id", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey("FK_StockOuts_tenants_TenantId", "StockOuts", "TenantId", "tenants", principalColumn: "id", onDelete: ReferentialAction.Restrict);

        // 3. Bật NULLS NOT DISTINCT cho 2 unique index có cột nullable
        migrationBuilder.Sql("""
            DROP INDEX IF EXISTS "IX_material_requirement_links_inventory_item_id_crop_id_variet~";
            CREATE UNIQUE INDEX "IX_material_requirement_links_inventory_item_id_crop_id_variet~"
                ON material_requirement_links (inventory_item_id, crop_id, variety_id, growth_stage_id) NULLS NOT DISTINCT;

            DROP INDEX IF EXISTS "IX_growth_profiles_crop_id_variety_id_tenant_id_normalized_name";
            CREATE UNIQUE INDEX "IX_growth_profiles_crop_id_variety_id_tenant_id_normalized_name"
                ON growth_profiles (crop_id, variety_id, tenant_id, normalized_name) NULLS NOT DISTINCT;
            """);

        // 4. Chuẩn hóa precision(18,2) cho cột tiền tệ
        UpdateMoneyColumns(migrationBuilder, applyPrecision: true);

        // 5. Bổ sung index cho các truy vấn nóng & FK chưa có index
        migrationBuilder.Sql("""
            DROP INDEX IF EXISTS "IX_alerts_tenant_id";
            CREATE INDEX IF NOT EXISTS "IX_ZoneContracts_Status_EndDate" ON "ZoneContracts" ("Status", "EndDate");
            CREATE INDEX IF NOT EXISTS "IX_PlatformHardwareItems_DeviceModelDefinitionId" ON "PlatformHardwareItems" ("DeviceModelDefinitionId");
            CREATE INDEX IF NOT EXISTS "IX_farm_tasks_tenant_id" ON farm_tasks (tenant_id);
            CREATE INDEX IF NOT EXISTS "IX_Bills_TenantId_Status_DueDate" ON "Bills" ("TenantId", "Status", "DueDate");
            CREATE INDEX IF NOT EXISTS "IX_AuditLogs_CreatedAtUtc" ON "AuditLogs" ("CreatedAtUtc");
            CREATE INDEX IF NOT EXISTS "IX_AuditLogs_EntityName_EntityId" ON "AuditLogs" ("EntityName", "EntityId");
            CREATE INDEX IF NOT EXISTS "IX_alerts_tenant_id_status_created_at_utc" ON alerts (tenant_id, status, created_at_utc);
            CREATE INDEX IF NOT EXISTS "IX_alert_rules_ActionActuatorId" ON alert_rules ("ActionActuatorId");
            CREATE INDEX IF NOT EXISTS "IX_actuator_commands_zone_id_queued_at_utc" ON actuator_commands (zone_id, queued_at_utc);
            CREATE INDEX IF NOT EXISTS "IX_DiscountCodes_CreatedByUserId" ON "DiscountCodes" ("CreatedByUserId");
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP INDEX IF EXISTS "IX_ZoneContracts_Status_EndDate";
            DROP INDEX IF EXISTS "IX_PlatformHardwareItems_DeviceModelDefinitionId";
            DROP INDEX IF EXISTS "IX_farm_tasks_tenant_id";
            DROP INDEX IF EXISTS "IX_Bills_TenantId_Status_DueDate";
            DROP INDEX IF EXISTS "IX_AuditLogs_CreatedAtUtc";
            DROP INDEX IF EXISTS "IX_AuditLogs_EntityName_EntityId";
            DROP INDEX IF EXISTS "IX_alerts_tenant_id_status_created_at_utc";
            DROP INDEX IF EXISTS "IX_alert_rules_ActionActuatorId";
            DROP INDEX IF EXISTS "IX_actuator_commands_zone_id_queued_at_utc";
            DROP INDEX IF EXISTS "IX_DiscountCodes_CreatedByUserId";
            CREATE INDEX IF NOT EXISTS "IX_alerts_tenant_id" ON alerts (tenant_id);
            """);

        migrationBuilder.DropForeignKey("FK_agriculture_documents_tenants_tenant_id", "agriculture_documents");
        migrationBuilder.DropForeignKey("FK_alert_rules_device_actuators_ActionActuatorId", "alert_rules");
        migrationBuilder.DropForeignKey("FK_Bills_tenants_TenantId", "Bills");
        migrationBuilder.DropForeignKey("FK_farm_tasks_farms_farm_id", "farm_tasks");
        migrationBuilder.DropForeignKey("FK_farm_tasks_tenants_tenant_id", "farm_tasks");
        migrationBuilder.DropForeignKey("FK_StockIns_tenants_TenantId", "StockIns");
        migrationBuilder.DropForeignKey("FK_StockOuts_tenants_TenantId", "StockOuts");

        migrationBuilder.Sql("""
            DROP INDEX IF EXISTS "IX_material_requirement_links_inventory_item_id_crop_id_variet~";
            CREATE UNIQUE INDEX "IX_material_requirement_links_inventory_item_id_crop_id_variet~"
                ON material_requirement_links (inventory_item_id, crop_id, variety_id, growth_stage_id);

            DROP INDEX IF EXISTS "IX_growth_profiles_crop_id_variety_id_tenant_id_normalized_name";
            CREATE UNIQUE INDEX "IX_growth_profiles_crop_id_variety_id_tenant_id_normalized_name"
                ON growth_profiles (crop_id, variety_id, tenant_id, normalized_name);
            """);
        UpdateMoneyColumns(migrationBuilder, applyPrecision: false);
        UpdateFinanceDeleteActions(migrationBuilder, ReferentialAction.Cascade);
    }

    private static void UpdateFinanceDeleteActions(MigrationBuilder migrationBuilder, ReferentialAction onDelete)
    {
        migrationBuilder.DropForeignKey("FK_DeviceDepreciations_app_users_CreatedByOwnerId", "DeviceDepreciations");
        migrationBuilder.DropForeignKey("FK_DeviceDepreciations_devices_DeviceId", "DeviceDepreciations");
        migrationBuilder.DropForeignKey("FK_DeviceDepreciations_tenants_TenantId", "DeviceDepreciations");
        migrationBuilder.DropForeignKey("FK_DeviceDepreciations_zones_ZoneId", "DeviceDepreciations");
        migrationBuilder.DropForeignKey("FK_ServiceRequestPayments_service_requests_ServiceRequestId", "ServiceRequestPayments");
        migrationBuilder.DropForeignKey("FK_ServiceRequestQuotations_app_users_TechnicianUserId", "ServiceRequestQuotations");
        migrationBuilder.DropForeignKey("FK_ServiceRequestQuotations_service_requests_ServiceRequestId", "ServiceRequestQuotations");
        migrationBuilder.DropForeignKey("FK_ZoneContractRenewals_app_users_CreatedByOwnerId", "ZoneContractRenewals");
        migrationBuilder.DropForeignKey("FK_ZoneContracts_app_users_CreatedByOwnerId", "ZoneContracts");
        migrationBuilder.DropForeignKey("FK_ZoneContracts_tenants_TenantId", "ZoneContracts");

        migrationBuilder.AddForeignKey("FK_DeviceDepreciations_app_users_CreatedByOwnerId", "DeviceDepreciations", "CreatedByOwnerId", "app_users", principalColumn: "id", onDelete: onDelete);
        migrationBuilder.AddForeignKey("FK_DeviceDepreciations_devices_DeviceId", "DeviceDepreciations", "DeviceId", "devices", principalColumn: "id", onDelete: onDelete);
        migrationBuilder.AddForeignKey("FK_DeviceDepreciations_tenants_TenantId", "DeviceDepreciations", "TenantId", "tenants", principalColumn: "id", onDelete: onDelete);
        migrationBuilder.AddForeignKey("FK_DeviceDepreciations_zones_ZoneId", "DeviceDepreciations", "ZoneId", "zones", principalColumn: "id", onDelete: onDelete);
        migrationBuilder.AddForeignKey("FK_ServiceRequestPayments_service_requests_ServiceRequestId", "ServiceRequestPayments", "ServiceRequestId", "service_requests", principalColumn: "id", onDelete: onDelete);
        migrationBuilder.AddForeignKey("FK_ServiceRequestQuotations_app_users_TechnicianUserId", "ServiceRequestQuotations", "TechnicianUserId", "app_users", principalColumn: "id", onDelete: onDelete);
        migrationBuilder.AddForeignKey("FK_ServiceRequestQuotations_service_requests_ServiceRequestId", "ServiceRequestQuotations", "ServiceRequestId", "service_requests", principalColumn: "id", onDelete: onDelete);
        migrationBuilder.AddForeignKey("FK_ZoneContractRenewals_app_users_CreatedByOwnerId", "ZoneContractRenewals", "CreatedByOwnerId", "app_users", principalColumn: "id", onDelete: onDelete);
        migrationBuilder.AddForeignKey("FK_ZoneContracts_app_users_CreatedByOwnerId", "ZoneContracts", "CreatedByOwnerId", "app_users", principalColumn: "id", onDelete: onDelete);
        migrationBuilder.AddForeignKey("FK_ZoneContracts_tenants_TenantId", "ZoneContracts", "TenantId", "tenants", principalColumn: "id", onDelete: onDelete);
    }

    private static void UpdateMoneyColumns(MigrationBuilder migrationBuilder, bool applyPrecision)
    {
        (string Column, string Table, bool Nullable)[] columns =
        [
            ("RenewalValueVnd", "ZoneContractRenewals", false),
            ("NewMonthlyRentVnd", "ZoneContractRenewals", true),
            ("VatPercent", "ServiceRequestQuotations", false),
            ("VatAmount", "ServiceRequestQuotations", false),
            ("TotalAmount", "ServiceRequestQuotations", false),
            ("Subtotal", "ServiceRequestQuotations", false),
            ("Remaining70Percent", "ServiceRequestQuotations", false),
            ("Deposit30Percent", "ServiceRequestQuotations", false),
            ("VatPercent", "ServiceRequestQuotationItems", false),
            ("UnitPrice", "ServiceRequestQuotationItems", false),
            ("TotalAmount", "ServiceRequestQuotationItems", false),
            ("Amount", "ServiceRequestPayments", false),
            ("UnitPrice", "PlatformHardwareItems", false),
            ("OriginalCostVnd", "DeviceDepreciations", false),
            ("MonthlyDepreciationVnd", "DeviceDepreciations", false),
            ("CurrentBookValueVnd", "DeviceDepreciations", false),
            ("AccumulatedDepreciationVnd", "DeviceDepreciations", false),
        ];
        foreach (var column in columns)
        {
            migrationBuilder.AlterColumn<decimal>(
                column.Column, column.Table,
                type: applyPrecision ? "numeric(18,2)" : "numeric",
                nullable: column.Nullable, precision: applyPrecision ? 18 : null, scale: applyPrecision ? 2 : null,
                oldClrType: typeof(decimal), oldType: applyPrecision ? "numeric" : "numeric(18,2)",
                oldNullable: column.Nullable, oldPrecision: applyPrecision ? null : 18, oldScale: applyPrecision ? null : 2);
        }
    }
}
