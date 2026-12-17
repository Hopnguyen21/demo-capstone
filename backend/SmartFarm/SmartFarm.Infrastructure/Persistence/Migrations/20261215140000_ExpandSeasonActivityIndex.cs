using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261215140000_ExpandSeasonActivityIndex")]
public sealed class ExpandSeasonActivityIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE season_activity_index
                DROP CONSTRAINT IF EXISTS season_activity_index_kind_check;

            ALTER TABLE season_activity_index
                ADD CONSTRAINT season_activity_index_kind_check CHECK (
                    kind IN (
                        'Schedule', 'ScheduleEvent', 'Run',
                        'Issued', 'IssuedToZone',
                        'TaskEvent', 'AlertEvent', 'YieldRecorded',
                        'SeasonStarted', 'SeasonClosed', 'StageChanged', 'PlanEvent'
                    )
                );

            CREATE OR REPLACE VIEW season_activity_index_source AS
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
                WHERE movement_type = 'Issue' AND zone_id IS NOT NULL
                UNION ALL
                SELECT 'TaskEvent', h."Id", t.planting_season_id, h.created_at_utc,
                       t.tenant_id, t.zone_id, NULL, NULL, h.subject_farmer_id
                FROM farm_task_history h
                JOIN farm_tasks t ON t."Id" = h.farm_task_id
                WHERE t.planting_season_id IS NOT NULL
                UNION ALL
                SELECT 'AlertEvent', e.id, a.planting_season_id, e.created_at_utc,
                       a.tenant_id, a.zone_id, NULL, NULL, e.actor_user_id
                FROM alert_history_events e
                JOIN alerts a ON a.id = e.alert_id
                WHERE a.planting_season_id IS NOT NULL
                UNION ALL
                SELECT 'YieldRecorded', r.id, r.planting_season_id, r.created_at_utc,
                       NULL, NULL, NULL, NULL, r.recorded_by_user_id
                FROM season_harvest_records r
                UNION ALL
                SELECT 'SeasonStarted', ps.id, ps.id, COALESCE(ps.activated_at_utc, ps.created_at_utc),
                       NULL, ps.zone_id, NULL, NULL, NULL
                FROM planting_seasons ps
                WHERE ps.status IN ('InProgress', 'Completed') OR ps.activated_at_utc IS NOT NULL
                UNION ALL
                SELECT 'SeasonClosed', ps.id, ps.id, ps.closed_at_utc,
                       NULL, ps.zone_id, NULL, NULL, NULL
                FROM planting_seasons ps
                WHERE ps.closed_at_utc IS NOT NULL
                UNION ALL
                SELECT 'StageChanged', st.id, st.planting_season_id, st.created_at_utc,
                       NULL, NULL, NULL, NULL, st.changed_by_user_id
                FROM season_stage_transitions st
                UNION ALL
                SELECT 'PlanEvent', pe.id, pe.planting_season_id, pe.created_at_utc,
                       NULL, NULL, NULL, NULL, pe.changed_by_user_id
                FROM season_irrigation_plan_events pe;

            CREATE FUNCTION sync_season_activity_index_from_farm_task() RETURNS trigger
            LANGUAGE plpgsql AS $$
            BEGIN
                DELETE FROM season_activity_index
                WHERE kind = 'TaskEvent'
                  AND source_id IN (SELECT "Id" FROM farm_task_history WHERE farm_task_id = OLD."Id");

                IF NEW.planting_season_id IS NOT NULL THEN
                    INSERT INTO season_activity_index
                    SELECT s.*
                    FROM season_activity_index_source s
                    JOIN farm_task_history h ON h."Id" = s.source_id
                    WHERE s.kind = 'TaskEvent' AND h.farm_task_id = NEW."Id"
                    ON CONFLICT DO NOTHING;
                END IF;
                RETURN NULL;
            END;
            $$;

            CREATE TRIGGER season_activity_index_sync
                AFTER INSERT OR DELETE OR UPDATE OF farm_task_id, created_at_utc, subject_farmer_id
                ON farm_task_history
                FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('TaskEvent', 'Id');

            CREATE TRIGGER season_activity_index_task_sync
                AFTER UPDATE OF planting_season_id, tenant_id, zone_id
                ON farm_tasks
                FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index_from_farm_task();

            CREATE TRIGGER season_activity_index_sync
                AFTER INSERT OR DELETE OR UPDATE OF alert_id, created_at_utc, actor_user_id
                ON alert_history_events
                FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('AlertEvent');

            CREATE TRIGGER season_activity_index_sync
                AFTER INSERT OR DELETE OR UPDATE OF planting_season_id, created_at_utc, recorded_by_user_id
                ON season_harvest_records
                FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('YieldRecorded');

            CREATE TRIGGER season_activity_index_sync
                AFTER INSERT OR DELETE OR UPDATE OF status, activated_at_utc, closed_at_utc, created_at_utc, zone_id
                ON planting_seasons
                FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('SeasonStarted,SeasonClosed');

            CREATE TRIGGER season_activity_index_sync
                AFTER INSERT OR DELETE OR UPDATE OF planting_season_id, created_at_utc, changed_by_user_id
                ON season_stage_transitions
                FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('StageChanged');

            CREATE TRIGGER season_activity_index_sync
                AFTER INSERT OR DELETE OR UPDATE OF planting_season_id, created_at_utc, changed_by_user_id
                ON season_irrigation_plan_events
                FOR EACH ROW EXECUTE FUNCTION sync_season_activity_index('PlanEvent');

            CREATE INDEX ix_season_activity_season_events
                ON season_activity_index (scope_id, kind, occurred_at_utc DESC, source_id)
                INCLUDE (tenant_id, zone_id, actor_user_id)
                WHERE kind IN ('TaskEvent', 'AlertEvent', 'YieldRecorded', 'SeasonStarted', 'SeasonClosed', 'StageChanged', 'PlanEvent');

            INSERT INTO season_activity_index
            SELECT * FROM season_activity_index_source
            WHERE kind IN ('TaskEvent', 'AlertEvent', 'YieldRecorded', 'SeasonStarted', 'SeasonClosed', 'StageChanged', 'PlanEvent')
            ON CONFLICT DO NOTHING;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP INDEX IF EXISTS ix_season_activity_season_events;

            DROP TRIGGER IF EXISTS season_activity_index_sync ON season_irrigation_plan_events;
            DROP TRIGGER IF EXISTS season_activity_index_sync ON season_stage_transitions;
            DROP TRIGGER IF EXISTS season_activity_index_sync ON planting_seasons;
            DROP TRIGGER IF EXISTS season_activity_index_sync ON season_harvest_records;
            DROP TRIGGER IF EXISTS season_activity_index_sync ON alert_history_events;
            DROP TRIGGER IF EXISTS season_activity_index_task_sync ON farm_tasks;
            DROP TRIGGER IF EXISTS season_activity_index_sync ON farm_task_history;
            DROP FUNCTION IF EXISTS sync_season_activity_index_from_farm_task();

            DELETE FROM season_activity_index
            WHERE kind IN ('TaskEvent', 'AlertEvent', 'YieldRecorded', 'SeasonStarted', 'SeasonClosed', 'StageChanged', 'PlanEvent');

            CREATE OR REPLACE VIEW season_activity_index_source AS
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

            ALTER TABLE season_activity_index
                DROP CONSTRAINT IF EXISTS season_activity_index_kind_check;

            ALTER TABLE season_activity_index
                ADD CONSTRAINT season_activity_index_kind_check CHECK (
                    kind IN ('Schedule', 'ScheduleEvent', 'Run', 'Issued', 'IssuedToZone')
                );
            """);
}
