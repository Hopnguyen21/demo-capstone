using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261212140000_AddScheduleCreatedDuringSeason")]
public sealed class AddScheduleCreatedDuringSeason : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "created_during_planting_season_id",
            table: "control_schedules",
            type: "uuid",
            nullable: true);
        migrationBuilder.CreateIndex("IX_control_schedules_created_during_planting_season_id",
            "control_schedules", "created_during_planting_season_id");
        migrationBuilder.AddForeignKey("FK_control_schedules_planting_seasons_created_during_planting_season_id",
            "control_schedules", "created_during_planting_season_id", "planting_seasons", principalColumn: "id",
            onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey("FK_control_schedules_planting_seasons_created_during_planting_season_id", "control_schedules");
        migrationBuilder.DropIndex("IX_control_schedules_created_during_planting_season_id", "control_schedules");
        migrationBuilder.DropColumn("created_during_planting_season_id", "control_schedules");
    }
}
