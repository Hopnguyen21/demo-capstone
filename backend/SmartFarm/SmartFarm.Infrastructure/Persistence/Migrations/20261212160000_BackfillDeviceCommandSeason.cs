using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

/// <summary>
/// Lệnh bật quạt/đèn/van giờ cũng thuộc lịch sử mùa vụ: gắn bù các lệnh bật cũ chưa có vụ theo Zone + khoảng thời gian
/// vụ chạy (cùng quy tắc với BackfillSeasonHistory). Lượt lịch bị bỏ lỡ giữ nguyên. Chỉ dữ liệu, không đảo ngược.
/// </summary>
[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261212160000_BackfillDeviceCommandSeason")]
public sealed class BackfillDeviceCommandSeason : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            UPDATE actuator_commands c
            SET planting_season_id = (
                SELECT s.id FROM planting_seasons s
                WHERE s.zone_id = c.zone_id AND s.status IN ('InProgress', 'Completed')
                  AND COALESCE(c.scheduled_at_utc, c.queued_at_utc) >= COALESCE(s.activated_at_utc, s.created_at_utc)
                  AND (s.closed_at_utc IS NULL OR COALESCE(c.scheduled_at_utc, c.queued_at_utc) <= s.closed_at_utc)
                ORDER BY COALESCE(s.activated_at_utc, s.created_at_utc) DESC
                LIMIT 1)
            WHERE c.planting_season_id IS NULL
              AND c.action = 'TurnOn'
              AND COALESCE(c.error_code, '') <> 'SCHEDULE_MISSED';
            """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
