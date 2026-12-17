using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

/// <summary>
/// Sửa ba chỗ lệch giữa model và CSDL PostgreSQL thật (test dùng InMemory nên không bắt được):
/// 1. <c>gateways.deployment_request_id</c>: model cho phép null (Gateway kích hoạt xong chưa gán Zone)
///    nhưng chưa migration nào bỏ NOT NULL, nên kích hoạt Gateway bị CSDL từ chối.
/// 2. Bảng <c>device_components</c> có trong model nhưng chưa migration nào tạo, nên API linh kiện thiết bị lỗi 500.
///    Tạo theo kiểu IF NOT EXISTS để không lỗi trên máy đã tạo tay.
/// 3. Dữ liệu seed cũ ghi trạng thái <c>Completed</c> (không có trong enum) cho firmware_jobs / device_diagnostic_jobs,
///    làm EF không đọc được hai bảng này (tạo bản sao lưu bị lỗi). Đổi sang trạng thái thành công tương ứng.
/// </summary>
[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261213090000_RepairGatewayComponentAndJobStatusDrift")]
public sealed class RepairGatewayComponentAndJobStatusDrift : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<Guid>("deployment_request_id", "gateways", type: "uuid", nullable: true,
            oldClrType: typeof(Guid), oldType: "uuid");

        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS device_components (
                id uuid NOT NULL,
                device_id uuid NOT NULL,
                hardware_item_id uuid NOT NULL,
                component_type character varying(50) NOT NULL,
                quantity integer NOT NULL,
                unit character varying(30) NOT NULL,
                notes character varying(500),
                created_at_utc timestamp with time zone NOT NULL,
                updated_at_utc timestamp with time zone,
                CONSTRAINT "PK_device_components" PRIMARY KEY (id),
                CONSTRAINT ck_device_component_not_actuator CHECK (upper(component_type) NOT IN ('RELAY','VALVE','PUMP','ACTUATOR')),
                CONSTRAINT ck_device_component_quantity CHECK (quantity > 0),
                CONSTRAINT "FK_device_components_devices_device_id" FOREIGN KEY (device_id) REFERENCES devices (id) ON DELETE CASCADE,
                CONSTRAINT "FK_device_components_PlatformHardwareItems_hardware_item_id" FOREIGN KEY (hardware_item_id) REFERENCES "PlatformHardwareItems" ("Id") ON DELETE RESTRICT
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_device_components_device_id_hardware_item_id" ON device_components (device_id, hardware_item_id);
            CREATE INDEX IF NOT EXISTS "IX_device_components_hardware_item_id" ON device_components (hardware_item_id);
            """);

        migrationBuilder.Sql("UPDATE firmware_jobs SET status = 'Succeeded' WHERE status = 'Completed';");
        migrationBuilder.Sql("UPDATE device_diagnostic_jobs SET status = 'Acknowledged' WHERE status = 'Completed';");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // This repair also adopts existing tables. Preserve their rows, normalized job states,
        // and activated gateways without an assignment when rolling back the migration marker.
    }
}
