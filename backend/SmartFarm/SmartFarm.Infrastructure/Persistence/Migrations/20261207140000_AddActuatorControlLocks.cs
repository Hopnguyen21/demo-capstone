using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261207140000_AddActuatorControlLocks")]
public sealed class AddActuatorControlLocks : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>("requires_matching_alert_rule", "auto_control_rules", nullable: false, defaultValue: true);
        migrationBuilder.AddColumn<bool>("emergency_locked", "device_actuators", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<DateTime>("automation_hold_until_utc", "device_actuators", type: "timestamp with time zone", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("requires_matching_alert_rule", "auto_control_rules");
        migrationBuilder.DropColumn("emergency_locked", "device_actuators");
        migrationBuilder.DropColumn("automation_hold_until_utc", "device_actuators");
    }
}
