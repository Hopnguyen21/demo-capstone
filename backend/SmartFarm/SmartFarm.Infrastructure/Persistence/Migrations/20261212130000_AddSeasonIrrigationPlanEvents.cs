using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261212130000_AddSeasonIrrigationPlanEvents")]
public sealed class AddSeasonIrrigationPlanEvents : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "season_irrigation_plan_events",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                planting_season_id = table.Column<Guid>(type: "uuid", nullable: false),
                event_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                day_numbers = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                changed_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_season_irrigation_plan_events", x => x.id);
                table.ForeignKey("FK_season_irrigation_plan_events_planting_seasons_planting_season_id",
                    x => x.planting_season_id, "planting_seasons", "id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_season_irrigation_plan_events_app_users_changed_by_user_id",
                    x => x.changed_by_user_id, "app_users", "id", onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.CreateIndex("IX_season_irrigation_plan_events_planting_season_id_created_at_utc",
            "season_irrigation_plan_events", new[] { "planting_season_id", "created_at_utc" });
        migrationBuilder.CreateIndex("IX_season_irrigation_plan_events_changed_by_user_id",
            "season_irrigation_plan_events", "changed_by_user_id");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable("season_irrigation_plan_events");
}
