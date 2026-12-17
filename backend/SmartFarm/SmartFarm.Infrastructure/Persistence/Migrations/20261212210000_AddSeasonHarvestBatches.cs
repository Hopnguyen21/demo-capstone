using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

/// <summary>
/// Đợt thu hoạch của vụ. Vụ đã có tổng sản lượng (cách ghi cũ: một con số) được chuyển thành MỘT đợt bằng đúng con số đó;
/// phân loại chất lượng tách khỏi đầu ghi chú "&lt;phân loại&gt; - &lt;ghi chú&gt;" theo quy ước cũ của web/mobile.
/// </summary>
[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261212210000_AddSeasonHarvestBatches")]
public sealed class AddSeasonHarvestBatches : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "season_harvest_batches",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                planting_season_id = table.Column<Guid>(type: "uuid", nullable: false),
                harvest_date = table.Column<DateOnly>(type: "date", nullable: false),
                quantity_kg = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                quality_grade = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                farm_task_id = table.Column<Guid>(type: "uuid", nullable: true),
                recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                archived_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                archived_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_season_harvest_batches", x => x.id);
                table.ForeignKey("FK_season_harvest_batches_planting_seasons_planting_season_id",
                    x => x.planting_season_id, "planting_seasons", "id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_season_harvest_batches_farm_tasks_farm_task_id",
                    x => x.farm_task_id, "farm_tasks", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_season_harvest_batches_app_users_recorded_by_user_id",
                    x => x.recorded_by_user_id, "app_users", "id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_season_harvest_batches_app_users_archived_by_user_id",
                    x => x.archived_by_user_id, "app_users", "id", onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.CreateIndex("IX_season_harvest_batches_planting_season_id_harvest_date",
            "season_harvest_batches", new[] { "planting_season_id", "harvest_date" });
        migrationBuilder.CreateIndex("IX_season_harvest_batches_farm_task_id", "season_harvest_batches", "farm_task_id");
        migrationBuilder.CreateIndex("IX_season_harvest_batches_recorded_by_user_id", "season_harvest_batches", "recorded_by_user_id");
        migrationBuilder.CreateIndex("IX_season_harvest_batches_archived_by_user_id", "season_harvest_batches", "archived_by_user_id");

        migrationBuilder.Sql("""
            WITH grades(grade) AS (VALUES
                ('Loại 1 (Xuất khẩu / Siêu thị cao cấp)'), ('Loại 2 (Thương phẩm nội địa / Chợ đầu mối)'),
                ('Loại 3 (Nhà máy chế biến / Đóng hộp)'), ('Đạt chuẩn VietGAP / GlobalGAP'), ('Hữu cơ Organic')),
            src AS (
                SELECT s.id, s.actual_yield_kg, s.close_notes, s.start_date, s.actual_end_date, s.created_at_utc,
                    (SELECT r.recorded_by_user_id FROM season_harvest_records r WHERE r.planting_season_id = s.id ORDER BY r.created_at_utc DESC LIMIT 1) AS recorder,
                    (SELECT r.created_at_utc FROM season_harvest_records r WHERE r.planting_season_id = s.id ORDER BY r.created_at_utc DESC LIMIT 1) AS recorded_at,
                    (SELECT u.id FROM app_users u WHERE u.tenant_id = f.tenant_id AND u.role = 'FarmOwner' ORDER BY u.created_at_utc LIMIT 1) AS owner_id,
                    (SELECT g.grade FROM grades g WHERE s.close_notes = g.grade OR s.close_notes LIKE g.grade || ' - %' LIMIT 1) AS grade
                FROM planting_seasons s
                JOIN zones z ON z.id = s.zone_id JOIN fields fi ON fi.id = z.field_id JOIN farms f ON f.id = fi.farm_id
                WHERE s.actual_yield_kg IS NOT NULL)
            INSERT INTO season_harvest_batches (id, planting_season_id, harvest_date, quantity_kg, quality_grade, notes, recorded_by_user_id, created_at_utc)
            SELECT gen_random_uuid(), id,
                GREATEST(start_date, COALESCE(actual_end_date, (recorded_at AT TIME ZONE 'UTC')::date, start_date)),
                actual_yield_kg, grade,
                NULLIF(CASE WHEN grade IS NULL THEN close_notes WHEN close_notes = grade THEN NULL ELSE substr(close_notes, length(grade) + 4) END, ''),
                COALESCE(recorder, owner_id), COALESCE(recorded_at, created_at_utc)
            FROM src WHERE COALESCE(recorder, owner_id) IS NOT NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable("season_harvest_batches");
}
