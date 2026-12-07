using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SmartFarm.Infrastructure.Persistence;

#nullable disable

namespace SmartFarm.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261207130000_AddAlertRuleActionSettings")]
public sealed class AddAlertRuleActionSettings : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "trigger_after_violations",
            table: "alert_rules",
            type: "integer",
            nullable: false,
            defaultValue: 2);

        migrationBuilder.AddColumn<int>(
            name: "max_action_attempts",
            table: "alert_rules",
            type: "integer",
            nullable: false,
            defaultValue: 3);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "trigger_after_violations", table: "alert_rules");
        migrationBuilder.DropColumn(name: "max_action_attempts", table: "alert_rules");
    }
}
