using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261215130000_TuneSeasonActivityIndex")]
public sealed class TuneSeasonActivityIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE INDEX ix_season_activity_irrigation_page
                ON season_activity_index (scope_id, kind, occurred_at_utc DESC, source_id)
                INCLUDE (tenant_id, zone_id, actuator_id, schedule_id)
                WHERE kind IN ('Run', 'Schedule', 'ScheduleEvent');

            CREATE INDEX ix_season_activity_material_scope
                ON season_activity_index (scope_id, kind, occurred_at_utc DESC, source_id)
                INCLUDE (tenant_id, zone_id, actor_user_id)
                WHERE kind IN ('Issued', 'IssuedToZone');

            DROP INDEX ix_season_activity_index_scope_time;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE INDEX ix_season_activity_index_scope_time
                ON season_activity_index (scope_id, occurred_at_utc DESC, kind, source_id);
            DROP INDEX ix_season_activity_material_scope;
            DROP INDEX ix_season_activity_irrigation_page;
            """);
}
