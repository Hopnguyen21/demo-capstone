using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261215120000_AddSeasonActivityIndex")]
public sealed class AddSeasonActivityIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Derived keys only. ACKs and aggregate values remain in the source tables.
        migrationBuilder.Sql("""
            CREATE TABLE season_activity_index (
                kind text NOT NULL,
                source_id uuid NOT NULL,
                scope_id uuid NOT NULL,
                occurred_at_utc timestamptz NOT NULL,
                tenant_id uuid,
                zone_id uuid,
                actuator_id uuid,
                schedule_id uuid,
                actor_user_id uuid,
                PRIMARY KEY (kind, source_id, scope_id),
                CHECK (kind IN ('Schedule', 'ScheduleEvent', 'Run', 'Issued', 'IssuedToZone'))
            );

            CREATE INDEX ix_season_activity_index_scope_time
                ON season_activity_index (scope_id, occurred_at_utc DESC, kind, source_id);
            CREATE INDEX ix_season_activity_index_material_time
                ON season_activity_index (tenant_id, zone_id, occurred_at_utc DESC, kind, source_id)
                WHERE kind IN ('Issued', 'IssuedToZone');

            CREATE VIEW season_activity_index_source AS
                SELECT 'Schedule'::text AS kind, s.id AS source_id, season.id AS scope_id,
                       s.created_at_utc AS occurred_at_utc, s.tenant_id, s.zone_id, s.actuator_id,
                       NULL::uuid AS schedule_id, NULL::uuid AS actor_user_id
                FROM control_schedules s
                CROSS JOIN LATERAL (
                    SELECT DISTINCT id
                    FROM (VALUES (s.planting_season_id), (s.created_during_planting_season_id)) AS seasons(id)
                    WHERE id IS NOT NULL
                ) season
                UNION ALL
                SELECT 'ScheduleEvent', id, planting_season_id, created_at_utc, NULL, NULL, NULL, schedule_id, NULL
                FROM control_schedule_events
                WHERE planting_season_id IS NOT NULL
                UNION ALL
                SELECT 'Run', id, planting_season_id, COALESCE(scheduled_at_utc, queued_at_utc),
                       tenant_id, zone_id, actuator_id, NULL, NULL
                FROM actuator_commands
                WHERE planting_season_id IS NOT NULL AND action = 'TurnOn'
                UNION ALL
                SELECT CASE WHEN farm_task_id IS NULL THEN 'IssuedToZone' ELSE 'Issued' END,
                       "Id", COALESCE(farm_task_id, zone_id), created_at_utc, tenant_id, zone_id, NULL, NULL, actor_user_id
                FROM inventory_transactions
                WHERE movement_type = 'Issue' AND zone_id IS NOT NULL;

            CREATE FUNCTION sync_season_activity_index() RETURNS trigger
            LANGUAGE plpgsql AS $$
            DECLARE
                kinds text[] := string_to_array(TG_ARGV[0], ',');
                id_column text := COALESCE(TG_ARGV[1], 'id');
            BEGIN
                IF TG_OP <> 'INSERT' THEN
                    DELETE FROM season_activity_index
                    WHERE kind = ANY(kinds) AND source_id = (to_jsonb(OLD) ->> id_column)::uuid;
                END IF;
                IF TG_OP <> 'DELETE' THEN
                    INSERT INTO season_activity_index
                    SELECT * FROM season_activity_index_source
                    WHERE kind = ANY(kinds) AND source_id = (to_jsonb(NEW) ->> id_column)::uuid
                    ON CONFLICT DO NOTHING;
                END IF;
                RETURN NULL;
            END;
            $$;

            CREATE TRIGGER season_activity_index_sync
                AFTER INSERT OR DELETE OR UPDATE OF planting_season_id, created_during_planting_season_id,
                    tenant_id, zone_id, actuator_id, created_at_utc ON control_schedules
                FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('Schedule');
            CREATE TRIGGER season_activity_index_sync
                AFTER INSERT OR DELETE OR UPDATE OF planting_season_id, schedule_id, created_at_utc ON control_schedule_events
                FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('ScheduleEvent');
            CREATE TRIGGER season_activity_index_sync
                AFTER INSERT OR DELETE OR UPDATE OF planting_season_id, scheduled_at_utc, queued_at_utc,
                    tenant_id, zone_id, actuator_id, action ON actuator_commands
                FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('Run');
            CREATE TRIGGER season_activity_index_sync
                AFTER INSERT OR DELETE OR UPDATE OF movement_type, farm_task_id, zone_id, tenant_id,
                    actor_user_id, created_at_utc ON inventory_transactions
                FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('Issued,IssuedToZone', 'Id');

            INSERT INTO season_activity_index SELECT * FROM season_activity_index_source;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP TRIGGER season_activity_index_sync ON inventory_transactions;
            DROP TRIGGER season_activity_index_sync ON actuator_commands;
            DROP TRIGGER season_activity_index_sync ON control_schedule_events;
            DROP TRIGGER season_activity_index_sync ON control_schedules;
            DROP FUNCTION sync_season_activity_index();
            DROP VIEW season_activity_index_source;
            DROP TABLE season_activity_index;
            """);
}
