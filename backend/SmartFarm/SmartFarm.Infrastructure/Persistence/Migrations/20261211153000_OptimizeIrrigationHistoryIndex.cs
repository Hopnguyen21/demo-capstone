using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartFarm.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261211153000_OptimizeIrrigationHistoryIndex")]
public sealed class OptimizeIrrigationHistoryIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("ix_actuator_commands_season_history", "actuator_commands");
        migrationBuilder.Sql("""
            CREATE INDEX ix_actuator_commands_season_history
            ON actuator_commands (tenant_id, zone_id, planting_season_id, (COALESCE(scheduled_at_utc, queued_at_utc)) DESC, id DESC)
            WHERE action = 'TurnOn' AND planting_season_id IS NOT NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex("ix_actuator_commands_season_history", "actuator_commands");
        migrationBuilder.CreateIndex(
            "ix_actuator_commands_season_history",
            "actuator_commands",
            new[] { "tenant_id", "zone_id", "planting_season_id", "scheduled_at_utc" });
    }
}
