using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartFarm.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261211120000_AddSeasonIrrigationHistory")]
public sealed class AddSeasonIrrigationHistory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Local databases from the earlier schedule preview can already have this column and index.
        migrationBuilder.Sql("ALTER TABLE control_schedules ADD COLUMN IF NOT EXISTS planting_season_id uuid;");
        migrationBuilder.AddColumn<Guid>("planting_season_id", "actuator_commands", type: "uuid", nullable: true);
        migrationBuilder.AddColumn<DateTime>("scheduled_at_utc", "actuator_commands", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<DateTime>("confirmed_started_at_utc", "actuator_commands", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<DateTime>("confirmed_stopped_at_utc", "actuator_commands", type: "timestamp with time zone", nullable: true);

        migrationBuilder.Sql("""CREATE INDEX IF NOT EXISTS "IX_control_schedules_planting_season_id" ON control_schedules (planting_season_id);""");
        migrationBuilder.CreateIndex("IX_actuator_commands_planting_season_id", "actuator_commands", "planting_season_id");
        migrationBuilder.CreateIndex(
            "ix_actuator_commands_season_history",
            "actuator_commands",
            new[] { "tenant_id", "zone_id", "planting_season_id", "scheduled_at_utc" });

        migrationBuilder.AddForeignKey(
            "FK_control_schedules_planting_seasons_planting_season_id", "control_schedules",
            "planting_season_id", "planting_seasons", principalColumn: "id", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey(
            "FK_actuator_commands_planting_seasons_planting_season_id", "actuator_commands",
            "planting_season_id", "planting_seasons", principalColumn: "id", onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey("FK_control_schedules_planting_seasons_planting_season_id", "control_schedules");
        migrationBuilder.DropForeignKey("FK_actuator_commands_planting_seasons_planting_season_id", "actuator_commands");
        migrationBuilder.DropIndex("IX_control_schedules_planting_season_id", "control_schedules");
        migrationBuilder.DropIndex("IX_actuator_commands_planting_season_id", "actuator_commands");
        migrationBuilder.DropIndex("ix_actuator_commands_season_history", "actuator_commands");
        migrationBuilder.DropColumn("planting_season_id", "control_schedules");
        migrationBuilder.DropColumn("planting_season_id", "actuator_commands");
        migrationBuilder.DropColumn("scheduled_at_utc", "actuator_commands");
        migrationBuilder.DropColumn("confirmed_started_at_utc", "actuator_commands");
        migrationBuilder.DropColumn("confirmed_stopped_at_utc", "actuator_commands");
    }
}
