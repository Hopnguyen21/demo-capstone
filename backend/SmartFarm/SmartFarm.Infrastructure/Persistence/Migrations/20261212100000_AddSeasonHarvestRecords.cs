using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261212100000_AddSeasonHarvestRecords")]
public sealed class AddSeasonHarvestRecords : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "season_harvest_records",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                planting_season_id = table.Column<Guid>(type: "uuid", nullable: false),
                recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                total_yield_kg = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_season_harvest_records", x => x.id);
                table.ForeignKey("FK_season_harvest_records_planting_seasons_planting_season_id",
                    x => x.planting_season_id, "planting_seasons", "id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_season_harvest_records_app_users_recorded_by_user_id",
                    x => x.recorded_by_user_id, "app_users", "id", onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.CreateIndex("IX_season_harvest_records_planting_season_id_created_at_utc",
            "season_harvest_records", new[] { "planting_season_id", "created_at_utc" });
        migrationBuilder.CreateIndex("IX_season_harvest_records_recorded_by_user_id", "season_harvest_records", "recorded_by_user_id");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable("season_harvest_records");
}
