using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartFarm.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AlertRuleRelayActions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ActionAboveMaximum",
                table: "alert_rules",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "ActionActuatorId",
                table: "alert_rules",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ActionDurationSeconds",
                table: "alert_rules",
                type: "integer",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<int>(
                name: "ActionIntervalMinutes",
                table: "alert_rules",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "ActuatorAction",
                table: "alert_rules",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ActionAboveMaximum",
                table: "alert_rules");

            migrationBuilder.DropColumn(
                name: "ActionActuatorId",
                table: "alert_rules");

            migrationBuilder.DropColumn(
                name: "ActionDurationSeconds",
                table: "alert_rules");

            migrationBuilder.DropColumn(
                name: "ActionIntervalMinutes",
                table: "alert_rules");

            migrationBuilder.DropColumn(
                name: "ActuatorAction",
                table: "alert_rules");
        }
    }
}
