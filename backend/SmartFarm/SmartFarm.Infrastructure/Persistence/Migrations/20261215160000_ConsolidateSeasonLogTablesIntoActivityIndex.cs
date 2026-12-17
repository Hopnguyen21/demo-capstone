using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261215160000_ConsolidateSeasonLogTablesIntoActivityIndex")]
public sealed class ConsolidateSeasonLogTablesIntoActivityIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            -- 1. Thêm 3 cột nhẹ vào season_activity_index để gộp 3 bảng log lịch sử mùa vụ.
            ALTER TABLE season_activity_index ADD COLUMN IF NOT EXISTS event_type character varying(40) NULL;
            ALTER TABLE season_activity_index ADD COLUMN IF NOT EXISTS detail character varying(4000) NULL;
            ALTER TABLE season_activity_index ADD COLUMN IF NOT EXISTS quantity numeric(18,2) NULL;

            -- 2. Di chuyển toàn bộ dữ liệu hiện có từ 3 bảng log sang season_activity_index trước khi xóa bảng.
            INSERT INTO season_activity_index (kind, source_id, scope_id, occurred_at_utc, tenant_id, zone_id, actuator_id, schedule_id, actor_user_id, event_type, detail, quantity)
            SELECT 'ScheduleEvent', e.id, e.planting_season_id, e.created_at_utc, s.tenant_id, s.zone_id, s.actuator_id, e.schedule_id, e.actor_user_id, e.event_type, e.detail, NULL
            FROM control_schedule_events e
            JOIN control_schedules s ON s.id = e.schedule_id
            WHERE e.planting_season_id IS NOT NULL
            ON CONFLICT (kind, source_id, scope_id) DO UPDATE
                SET tenant_id = EXCLUDED.tenant_id,
                    zone_id = EXCLUDED.zone_id,
                    actuator_id = EXCLUDED.actuator_id,
                    schedule_id = EXCLUDED.schedule_id,
                    actor_user_id = EXCLUDED.actor_user_id,
                    event_type = EXCLUDED.event_type,
                    detail = EXCLUDED.detail;

            INSERT INTO season_activity_index (kind, source_id, scope_id, occurred_at_utc, tenant_id, zone_id, actuator_id, schedule_id, actor_user_id, event_type, detail, quantity)
            SELECT 'YieldRecorded', r.id, r.planting_season_id, r.created_at_utc, NULL, NULL, NULL, NULL, r.recorded_by_user_id, NULL, r.notes, r.total_yield_kg
            FROM season_harvest_records r
            ON CONFLICT (kind, source_id, scope_id) DO UPDATE
                SET actor_user_id = EXCLUDED.actor_user_id,
                    detail = EXCLUDED.detail,
                    quantity = EXCLUDED.quantity;

            INSERT INTO season_activity_index (kind, source_id, scope_id, occurred_at_utc, tenant_id, zone_id, actuator_id, schedule_id, actor_user_id, event_type, detail, quantity)
            SELECT 'PlanEvent', pe.id, pe.planting_season_id, pe.created_at_utc, NULL, NULL, NULL, NULL, pe.changed_by_user_id, pe.event_type, pe.day_numbers, NULL
            FROM season_irrigation_plan_events pe
            ON CONFLICT (kind, source_id, scope_id) DO UPDATE
                SET actor_user_id = EXCLUDED.actor_user_id,
                    event_type = EXCLUDED.event_type,
                    detail = EXCLUDED.detail;

            -- 3. Gỡ trigger trên 3 bảng sắp xóa và cập nhật view season_activity_index_source (chỉ giữ các bảng còn tồn tại).
            DROP TRIGGER IF EXISTS season_activity_index_sync ON control_schedule_events;
            DROP TRIGGER IF EXISTS season_activity_index_sync ON season_harvest_records;
            DROP TRIGGER IF EXISTS season_activity_index_sync ON season_irrigation_plan_events;

            DROP VIEW IF EXISTS season_activity_index_source;
            CREATE VIEW season_activity_index_source AS
                SELECT CASE WHEN farm_task_id IS NULL THEN 'IssuedToZone'::text ELSE 'Issued'::text END AS kind,
                       "Id" AS source_id, COALESCE(farm_task_id, zone_id) AS scope_id, created_at_utc AS occurred_at_utc,
                       tenant_id, zone_id, NULL::uuid AS actuator_id, NULL::uuid AS schedule_id, actor_user_id,
                       NULL::character varying(40) AS event_type, NULL::character varying(4000) AS detail, NULL::numeric(18,2) AS quantity
                FROM inventory_transactions
                WHERE movement_type = 'Issue' AND zone_id IS NOT NULL
                UNION ALL
                SELECT 'TaskEvent', h."Id", tl.scope_id, h.created_at_utc,
                       t.tenant_id, t.zone_id, NULL, NULL, h.subject_farmer_id,
                       NULL, NULL, NULL
                FROM farm_task_history h
                JOIN farm_tasks t ON t."Id" = h.farm_task_id
                JOIN season_activity_index tl ON tl.kind = 'TaskLink' AND tl.source_id = t."Id"
                UNION ALL
                SELECT 'AlertEvent', e.id, a.planting_season_id, e.created_at_utc,
                       a.tenant_id, a.zone_id, NULL, NULL, e.actor_user_id,
                       NULL, NULL, NULL
                FROM alert_history_events e
                JOIN alerts a ON a.id = e.alert_id
                WHERE a.planting_season_id IS NOT NULL
                UNION ALL
                SELECT 'SeasonStarted', ps.id, ps.id, COALESCE(ps.activated_at_utc, ps.created_at_utc),
                       NULL, ps.zone_id, NULL, NULL, NULL,
                       NULL, NULL, NULL
                FROM planting_seasons ps
                WHERE ps.status IN ('InProgress', 'Completed') OR ps.activated_at_utc IS NOT NULL
                UNION ALL
                SELECT 'SeasonClosed', ps.id, ps.id, ps.closed_at_utc,
                       NULL, ps.zone_id, NULL, NULL, NULL,
                       NULL, NULL, NULL
                FROM planting_seasons ps
                WHERE ps.closed_at_utc IS NOT NULL
                UNION ALL
                SELECT 'StageChanged', st.id, st.planting_season_id, st.created_at_utc,
                       NULL, NULL, NULL, NULL, st.changed_by_user_id,
                       NULL, NULL, NULL
                FROM season_stage_transitions st;

            -- 4. Xóa 3 bảng log thừa đã được gộp vào season_activity_index.
            DROP TABLE IF EXISTS control_schedule_events;
            DROP TABLE IF EXISTS season_harvest_records;
            DROP TABLE IF EXISTS season_irrigation_plan_events;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS control_schedule_events (
                id uuid NOT NULL PRIMARY KEY,
                schedule_id uuid NOT NULL REFERENCES control_schedules(id) ON DELETE CASCADE,
                planting_season_id uuid NULL REFERENCES planting_seasons(id) ON DELETE RESTRICT,
                event_type character varying(30) NOT NULL,
                detail character varying(1000) NULL,
                actor_user_id uuid NULL REFERENCES app_users(id) ON DELETE RESTRICT,
                created_at_utc timestamptz NOT NULL,
                updated_at_utc timestamptz NULL
            );

            CREATE TABLE IF NOT EXISTS season_harvest_records (
                id uuid NOT NULL PRIMARY KEY,
                planting_season_id uuid NOT NULL REFERENCES planting_seasons(id) ON DELETE RESTRICT,
                recorded_by_user_id uuid NOT NULL REFERENCES app_users(id) ON DELETE RESTRICT,
                total_yield_kg numeric(18,2) NOT NULL,
                notes character varying(1000) NULL,
                created_at_utc timestamptz NOT NULL,
                updated_at_utc timestamptz NULL
            );

            CREATE TABLE IF NOT EXISTS season_irrigation_plan_events (
                id uuid NOT NULL PRIMARY KEY,
                planting_season_id uuid NOT NULL REFERENCES planting_seasons(id) ON DELETE RESTRICT,
                event_type character varying(30) NOT NULL,
                day_numbers character varying(4000) NULL,
                changed_by_user_id uuid NULL REFERENCES app_users(id) ON DELETE RESTRICT,
                created_at_utc timestamptz NOT NULL,
                updated_at_utc timestamptz NULL
            );

            ALTER TABLE season_activity_index DROP COLUMN IF EXISTS quantity;
            ALTER TABLE season_activity_index DROP COLUMN IF EXISTS detail;
            ALTER TABLE season_activity_index DROP COLUMN IF EXISTS event_type;
            """);
    }
}
