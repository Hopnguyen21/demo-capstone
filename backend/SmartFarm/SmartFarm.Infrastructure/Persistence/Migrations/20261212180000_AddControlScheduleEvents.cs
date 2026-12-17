using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

/// <summary>Nhật ký sửa / tạm dừng / bật lại / lưu trữ lịch điều khiển, để hiện trong lịch sử mùa vụ.</summary>
[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261212180000_AddControlScheduleEvents")]
public sealed class AddControlScheduleEvents : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "control_schedule_events",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                schedule_id = table.Column<Guid>(type: "uuid", nullable: false),
                planting_season_id = table.Column<Guid>(type: "uuid", nullable: true),
                event_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                detail = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_control_schedule_events", x => x.id);
                table.ForeignKey("FK_control_schedule_events_control_schedules_schedule_id",
                    x => x.schedule_id, "control_schedules", "id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_control_schedule_events_planting_seasons_planting_season_id",
                    x => x.planting_season_id, "planting_seasons", "id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_control_schedule_events_app_users_actor_user_id",
                    x => x.actor_user_id, "app_users", "id", onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.CreateIndex("IX_control_schedule_events_planting_season_id_created_at_utc",
            "control_schedule_events", new[] { "planting_season_id", "created_at_utc" });
        migrationBuilder.CreateIndex("IX_control_schedule_events_schedule_id", "control_schedule_events", "schedule_id");
        migrationBuilder.CreateIndex("IX_control_schedule_events_actor_user_id", "control_schedule_events", "actor_user_id");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable("control_schedule_events");
}
