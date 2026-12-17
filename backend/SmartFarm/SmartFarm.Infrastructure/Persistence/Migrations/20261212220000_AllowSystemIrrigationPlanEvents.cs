using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

/// <summary>Sự kiện kế hoạch tưới do hệ thống tự ghi (tắt tự đồng bộ vì thiết bị tưới đã gỡ khỏi Zone) không có người thực hiện.</summary>
[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261212220000_AllowSystemIrrigationPlanEvents")]
public sealed class AllowSystemIrrigationPlanEvents : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AlterColumn<Guid>("changed_by_user_id", "season_irrigation_plan_events", type: "uuid", nullable: true,
            oldClrType: typeof(Guid), oldType: "uuid");

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DELETE FROM season_irrigation_plan_events WHERE changed_by_user_id IS NULL;");
        migrationBuilder.AlterColumn<Guid>("changed_by_user_id", "season_irrigation_plan_events", type: "uuid", nullable: false,
            oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);
    }
}
