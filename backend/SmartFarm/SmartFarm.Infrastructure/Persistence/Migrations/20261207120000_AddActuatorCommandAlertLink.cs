using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SmartFarm.Infrastructure.Persistence;

#nullable disable

namespace SmartFarm.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261207120000_AddActuatorCommandAlertLink")]
public sealed class AddActuatorCommandAlertLink : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "alert_id",
            table: "actuator_commands",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_actuator_commands_alert_id",
            table: "actuator_commands",
            column: "alert_id");

        migrationBuilder.AddForeignKey(
            name: "FK_actuator_commands_alerts_alert_id",
            table: "actuator_commands",
            column: "alert_id",
            principalTable: "alerts",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_actuator_commands_alerts_alert_id",
            table: "actuator_commands");

        migrationBuilder.DropIndex(
            name: "IX_actuator_commands_alert_id",
            table: "actuator_commands");

        migrationBuilder.DropColumn(
            name: "alert_id",
            table: "actuator_commands");
    }
}
