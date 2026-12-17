using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SmartFarm.Infrastructure.Persistence.Migrations;

[DbContext(typeof(SmartFarmDbContext))]
[Migration("20261215150000_MoveSeasonLinksToSeasonActivityIndex")]
public sealed class MoveSeasonLinksToSeasonActivityIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // 1. Mở rộng CHECK constraint & đảm bảo các index khớp với SeasonActivityIndexConfiguration (Code-First).
        migrationBuilder.Sql("""
            ALTER TABLE season_activity_index
                DROP CONSTRAINT IF EXISTS season_activity_index_kind_check;

            ALTER TABLE season_activity_index
                ADD CONSTRAINT season_activity_index_kind_check CHECK (
                    kind IN (
                        'Schedule', 'ScheduleZoneLink', 'ScheduleEvent', 'Run', 'Stop',
                        'Issued', 'IssuedToZone',
                        'TaskLink', 'TaskEvent', 'AlertEvent', 'YieldRecorded',
                        'SeasonStarted', 'SeasonClosed', 'StageChanged', 'PlanEvent'
                    )
                );

            -- 2. Backfill toàn bộ liên kết mùa vụ từ 3 bảng gốc sang season_activity_index trước khi xóa cột.
            INSERT INTO season_activity_index (kind, source_id, scope_id, occurred_at_utc, tenant_id, zone_id, actuator_id, schedule_id, actor_user_id)
            SELECT 'TaskLink', "Id", planting_season_id, created_at_utc, tenant_id, zone_id, NULL, NULL, created_by_owner_id
            FROM farm_tasks
            WHERE planting_season_id IS NOT NULL
            ON CONFLICT DO NOTHING;

            INSERT INTO season_activity_index (kind, source_id, scope_id, occurred_at_utc, tenant_id, zone_id, actuator_id, schedule_id, actor_user_id)
            SELECT 'Schedule', id, planting_season_id, created_at_utc, tenant_id, zone_id, actuator_id, NULL, NULL
            FROM control_schedules
            WHERE planting_season_id IS NOT NULL
            ON CONFLICT DO NOTHING;

            INSERT INTO season_activity_index (kind, source_id, scope_id, occurred_at_utc, tenant_id, zone_id, actuator_id, schedule_id, actor_user_id)
            SELECT 'ScheduleZoneLink', id, created_during_planting_season_id, created_at_utc, tenant_id, zone_id, actuator_id, NULL, NULL
            FROM control_schedules
            WHERE planting_season_id IS NULL AND created_during_planting_season_id IS NOT NULL
            ON CONFLICT DO NOTHING;

            -- Xóa các dòng Schedule cũ vốn sinh từ created_during_planting_season_id cho lịch cấp Zone (nay tách sang ScheduleZoneLink).
            DELETE FROM season_activity_index s
            USING control_schedules cs
            WHERE s.kind = 'Schedule'
              AND s.source_id = cs.id
              AND cs.planting_season_id IS NULL;

            INSERT INTO season_activity_index (kind, source_id, scope_id, occurred_at_utc, tenant_id, zone_id, actuator_id, schedule_id, actor_user_id)
            SELECT 'Run', id, planting_season_id, COALESCE(scheduled_at_utc, queued_at_utc), tenant_id, zone_id, actuator_id, schedule_id, triggered_by_user_id
            FROM actuator_commands
            WHERE planting_season_id IS NOT NULL AND action = 'TurnOn'
            ON CONFLICT DO NOTHING;

            INSERT INTO season_activity_index (kind, source_id, scope_id, occurred_at_utc, tenant_id, zone_id, actuator_id, schedule_id, actor_user_id)
            SELECT 'Stop', id, planting_season_id, queued_at_utc, tenant_id, zone_id, actuator_id, schedule_id, triggered_by_user_id
            FROM actuator_commands
            WHERE planting_season_id IS NOT NULL AND action = 'TurnOff'
            ON CONFLICT DO NOTHING;

            -- 3. Gỡ trigger trên 3 bảng nay do Code-First (SeasonLinkIndex) quản lý trực tiếp.
            DROP TRIGGER IF EXISTS season_activity_index_sync ON control_schedules;
            DROP TRIGGER IF EXISTS season_activity_index_sync ON actuator_commands;
            DROP TRIGGER IF EXISTS season_activity_index_task_sync ON farm_tasks;
            DROP FUNCTION IF EXISTS sync_season_activity_index_from_farm_task();

            -- 4. Cập nhật view season_activity_index_source (không còn tham chiếu 4 cột sắp xóa).
            CREATE OR REPLACE VIEW season_activity_index_source AS
                SELECT 'ScheduleEvent'::text AS kind, id AS source_id, planting_season_id AS scope_id,
                       created_at_utc AS occurred_at_utc, NULL::uuid AS tenant_id, NULL::uuid AS zone_id,
                       NULL::uuid AS actuator_id, schedule_id, NULL::uuid AS actor_user_id
                FROM control_schedule_events
                WHERE planting_season_id IS NOT NULL
                UNION ALL
                SELECT CASE WHEN farm_task_id IS NULL THEN 'IssuedToZone' ELSE 'Issued' END,
                       "Id", COALESCE(farm_task_id, zone_id), created_at_utc, tenant_id, zone_id, NULL, NULL, actor_user_id
                FROM inventory_transactions
                WHERE movement_type = 'Issue' AND zone_id IS NOT NULL
                UNION ALL
                SELECT 'TaskEvent', h."Id", tl.scope_id, h.created_at_utc,
                       t.tenant_id, t.zone_id, NULL, NULL, h.subject_farmer_id
                FROM farm_task_history h
                JOIN farm_tasks t ON t."Id" = h.farm_task_id
                JOIN season_activity_index tl ON tl.kind = 'TaskLink' AND tl.source_id = t."Id"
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

            -- 5. Cập nhật index tối ưu khớp với SeasonActivityIndexConfiguration.
            DROP INDEX IF EXISTS ix_season_activity_irrigation_page;
            CREATE INDEX ix_season_activity_irrigation_page
                ON season_activity_index (scope_id, kind, occurred_at_utc DESC, source_id)
                INCLUDE (tenant_id, zone_id, actuator_id, schedule_id)
                WHERE kind IN ('Run', 'Schedule', 'ScheduleZoneLink', 'ScheduleEvent');

            DROP INDEX IF EXISTS ix_season_activity_season_events;
            CREATE INDEX ix_season_activity_season_events
                ON season_activity_index (scope_id, kind, occurred_at_utc DESC, source_id)
                INCLUDE (tenant_id, zone_id, actor_user_id)
                WHERE kind IN ('TaskLink', 'TaskEvent', 'AlertEvent', 'YieldRecorded', 'SeasonStarted', 'SeasonClosed', 'StageChanged', 'PlanEvent', 'Stop');

            CREATE INDEX IF NOT EXISTS ix_season_activity_source_lookup
                ON season_activity_index (kind, source_id);

            -- 6. Xóa 4 cột ID mùa vụ trên 3 bảng gốc (kèm index/FK phụ thuộc).
            DROP INDEX IF EXISTS "IX_actuator_commands_season_history";
            DROP INDEX IF EXISTS "IX_actuator_commands_planting_season_id";
            ALTER TABLE actuator_commands DROP CONSTRAINT IF EXISTS "FK_actuator_commands_planting_seasons_planting_season_id";
            ALTER TABLE actuator_commands DROP COLUMN IF EXISTS planting_season_id;

            DROP INDEX IF EXISTS "IX_control_schedules_planting_season_id";
            DROP INDEX IF EXISTS "IX_control_schedules_created_during_planting_season_id";
            ALTER TABLE control_schedules DROP CONSTRAINT IF EXISTS "FK_control_schedules_planting_seasons_planting_season_id";
            ALTER TABLE control_schedules DROP CONSTRAINT IF EXISTS "FK_control_schedules_planting_seasons_created_during_planting_s";
            ALTER TABLE control_schedules DROP CONSTRAINT IF EXISTS "FK_control_schedules_planting_seasons_created_during_planting_season_id";
            ALTER TABLE control_schedules DROP COLUMN IF EXISTS planting_season_id;
            ALTER TABLE control_schedules DROP COLUMN IF EXISTS created_during_planting_season_id;

            DROP INDEX IF EXISTS "IX_farm_tasks_planting_season_id_due_at_utc";
            ALTER TABLE farm_tasks DROP CONSTRAINT IF EXISTS "FK_farm_tasks_planting_seasons_planting_season_id";
            ALTER TABLE farm_tasks DROP COLUMN IF EXISTS planting_season_id;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE farm_tasks ADD COLUMN IF NOT EXISTS planting_season_id uuid NULL;
            ALTER TABLE farm_tasks ADD CONSTRAINT "FK_farm_tasks_planting_seasons_planting_season_id"
                FOREIGN KEY (planting_season_id) REFERENCES planting_seasons (id) ON DELETE RESTRICT;
            CREATE INDEX IF NOT EXISTS "IX_farm_tasks_planting_season_id_due_at_utc"
                ON farm_tasks (planting_season_id, due_at_utc);

            ALTER TABLE control_schedules ADD COLUMN IF NOT EXISTS planting_season_id uuid NULL;
            ALTER TABLE control_schedules ADD COLUMN IF NOT EXISTS created_during_planting_season_id uuid NULL;
            ALTER TABLE control_schedules ADD CONSTRAINT "FK_control_schedules_planting_seasons_planting_season_id"
                FOREIGN KEY (planting_season_id) REFERENCES planting_seasons (id) ON DELETE RESTRICT;
            ALTER TABLE control_schedules ADD CONSTRAINT "FK_control_schedules_planting_seasons_created_during_planting_season_id"
                FOREIGN KEY (created_during_planting_season_id) REFERENCES planting_seasons (id) ON DELETE RESTRICT;

            ALTER TABLE actuator_commands ADD COLUMN IF NOT EXISTS planting_season_id uuid NULL;
            ALTER TABLE actuator_commands ADD CONSTRAINT "FK_actuator_commands_planting_seasons_planting_season_id"
                FOREIGN KEY (planting_season_id) REFERENCES planting_seasons (id) ON DELETE RESTRICT;

            UPDATE farm_tasks t
            SET planting_season_id = s.scope_id
            FROM season_activity_index s
            WHERE s.kind = 'TaskLink' AND s.source_id = t."Id";

            UPDATE control_schedules cs
            SET planting_season_id = s.scope_id, created_during_planting_season_id = s.scope_id
            FROM season_activity_index s
            WHERE s.kind = 'Schedule' AND s.source_id = cs.id;

            UPDATE control_schedules cs
            SET created_during_planting_season_id = s.scope_id
            FROM season_activity_index s
            WHERE s.kind = 'ScheduleZoneLink' AND s.source_id = cs.id AND cs.planting_season_id IS NULL;

            UPDATE actuator_commands c
            SET planting_season_id = s.scope_id
            FROM season_activity_index s
            WHERE s.kind IN ('Run', 'Stop') AND s.source_id = c.id;

            DROP INDEX IF EXISTS ix_season_activity_source_lookup;
            """);
    }
}
