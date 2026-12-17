using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

/// <summary>
/// Thêm giờ kết thúc vụ và gắn bù dữ liệu cũ vào lịch sử mùa vụ theo Zone + khoảng thời gian vụ chạy
/// (từ lúc bắt đầu vụ tới lúc kết thúc vụ). Bản ghi nằm ngoài mọi vụ giữ nguyên, không gắn.
/// Phần gắn bù không đảo ngược được: Down chỉ xóa cột.
/// </summary>
[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261212150000_BackfillSeasonHistory")]
public sealed class BackfillSeasonHistory : Migration
{
    // Vụ chứa thời điểm {0} trong Zone {1}: bắt đầu = lúc kích hoạt (hoặc lúc tạo), kết thúc = closed_at_utc (null = đang chạy).
    private const string SeasonAt = """
        (SELECT s.id FROM planting_seasons s
         WHERE s.zone_id = {1} AND s.status IN ('InProgress', 'Completed')
           AND {0} >= COALESCE(s.activated_at_utc, s.created_at_utc)
           AND (s.closed_at_utc IS NULL OR {0} <= s.closed_at_utc)
         ORDER BY COALESCE(s.activated_at_utc, s.created_at_utc) DESC
         LIMIT 1)
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "closed_at_utc", table: "planting_seasons",
            type: "timestamp with time zone", nullable: true);

        // Vụ đã kết thúc trước khi có cột: lấy gần đúng từ lần cập nhật cuối, nếu không có thì cuối ngày kết thúc thực tế.
        migrationBuilder.Sql("""
            UPDATE planting_seasons s
            SET closed_at_utc = GREATEST(
                COALESCE(s.updated_at_utc, ((s.actual_end_date + 1)::timestamp AT TIME ZONE 'UTC'), now()),
                COALESCE(s.activated_at_utc, s.created_at_utc))
            WHERE s.status = 'Completed' AND s.closed_at_utc IS NULL;
            """);

        // Lệnh bật bơm và mọi lệnh tắt; lượt lịch bị bỏ lỡ cố ý không gắn vụ.
        migrationBuilder.Sql($"""
            UPDATE actuator_commands c
            SET planting_season_id = {string.Format(SeasonAt, "COALESCE(c.scheduled_at_utc, c.queued_at_utc)", "c.zone_id")}
            WHERE c.planting_season_id IS NULL
              AND COALESCE(c.error_code, '') <> 'SCHEDULE_MISSED'
              AND (c.action = 'TurnOff' OR EXISTS (
                    SELECT 1 FROM device_actuators a
                    WHERE a.id = c.actuator_id AND (a.actuator_type ILIKE '%pump%' OR a.actuator_type ILIKE '%water%')));
            """);

        migrationBuilder.Sql($"""
            UPDATE farm_tasks t
            SET planting_season_id = {string.Format(SeasonAt, "t.created_at_utc", "t.zone_id")}
            WHERE t.planting_season_id IS NULL;
            """);

        migrationBuilder.Sql($"""
            UPDATE control_schedules x
            SET created_during_planting_season_id = {string.Format(SeasonAt, "x.created_at_utc", "x.zone_id")}
            WHERE x.planting_season_id IS NULL AND x.created_during_planting_season_id IS NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "closed_at_utc", table: "planting_seasons");
}
