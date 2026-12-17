using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

/// <summary>
/// Cờ tự đồng bộ lịch tưới hằng ngày theo kế hoạch của vụ. Vụ đang canh tác đã có lịch [AutoSync] còn hiệu lực
/// được bật sẵn (thiết bị = thiết bị của lịch đồng bộ đó), để từ nay lịch tự theo đúng ngày của kế hoạch.
/// </summary>
[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261212190000_AddSeasonIrrigationAutoSync")]
public sealed class AddSeasonIrrigationAutoSync : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>("irrigation_auto_sync", "planting_seasons", type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<Guid>("irrigation_auto_sync_actuator_id", "planting_seasons", type: "uuid", nullable: true);
        migrationBuilder.CreateIndex("IX_planting_seasons_irrigation_auto_sync_actuator_id", "planting_seasons", "irrigation_auto_sync_actuator_id");
        migrationBuilder.AddForeignKey("FK_planting_seasons_device_actuators_irrigation_auto_sync_actuator_id", "planting_seasons",
            "irrigation_auto_sync_actuator_id", "device_actuators", principalColumn: "id", onDelete: ReferentialAction.SetNull);
        migrationBuilder.Sql("""
            UPDATE planting_seasons s
            SET irrigation_auto_sync = TRUE,
                irrigation_auto_sync_actuator_id = (
                    SELECT c.actuator_id FROM control_schedules c
                    WHERE c.zone_id = s.zone_id AND c.planting_season_id = s.id AND c.name LIKE '[AutoSync]%' AND c.archived_at_utc IS NULL
                    ORDER BY c.created_at_utc DESC LIMIT 1)
            WHERE s.status = 'InProgress' AND EXISTS (
                SELECT 1 FROM control_schedules c
                WHERE c.zone_id = s.zone_id AND c.planting_season_id = s.id AND c.name LIKE '[AutoSync]%' AND c.archived_at_utc IS NULL);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey("FK_planting_seasons_device_actuators_irrigation_auto_sync_actuator_id", "planting_seasons");
        migrationBuilder.DropIndex("IX_planting_seasons_irrigation_auto_sync_actuator_id", "planting_seasons");
        migrationBuilder.DropColumn("irrigation_auto_sync_actuator_id", "planting_seasons");
        migrationBuilder.DropColumn("irrigation_auto_sync", "planting_seasons");
    }
}
