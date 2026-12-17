using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartFarm.Infrastructure.Persistence.Migrations;

/// <summary>Gắn công việc (FarmTask) với vụ trồng để xem lịch sử tác vụ theo vụ. Cột cho phép null: việc chung của Zone và dữ liệu cũ không có vụ.</summary>
[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261211170000_AddFarmTaskPlantingSeason")]
public sealed class AddFarmTaskPlantingSeason : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>("planting_season_id", "farm_tasks", type: "uuid", nullable: true);
        migrationBuilder.CreateIndex("IX_farm_tasks_planting_season_id_due_at_utc", "farm_tasks", new[] { "planting_season_id", "due_at_utc" });
        migrationBuilder.AddForeignKey(
            "FK_farm_tasks_planting_seasons_planting_season_id", "farm_tasks",
            "planting_season_id", "planting_seasons", principalColumn: "id", onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey("FK_farm_tasks_planting_seasons_planting_season_id", "farm_tasks");
        migrationBuilder.DropIndex("IX_farm_tasks_planting_season_id_due_at_utc", "farm_tasks");
        migrationBuilder.DropColumn("planting_season_id", "farm_tasks");
    }
}
