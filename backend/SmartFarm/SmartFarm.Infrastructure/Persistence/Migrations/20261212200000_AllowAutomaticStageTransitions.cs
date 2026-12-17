using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

/// <summary>Chuyển giai đoạn do hệ thống tự làm theo số ngày của vụ không có người thực hiện.</summary>
[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261212200000_AllowAutomaticStageTransitions")]
public sealed class AllowAutomaticStageTransitions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AlterColumn<Guid>("changed_by_user_id", "season_stage_transitions", type: "uuid", nullable: true,
            oldClrType: typeof(Guid), oldType: "uuid");

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DELETE FROM season_stage_transitions WHERE changed_by_user_id IS NULL;");
        migrationBuilder.AlterColumn<Guid>("changed_by_user_id", "season_stage_transitions", type: "uuid", nullable: false,
            oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);
    }
}
