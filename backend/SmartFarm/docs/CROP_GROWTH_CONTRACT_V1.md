# SmartFarm Crop Growth and Planting Season Contract v1

This contract resolves gaps in Flow 1 and endpoints #33-#45 of `reference/API .docx`.

## Season activity (SEASON-ACTIVITY-01)

`GET /api/v1/zones/{zoneId}/planting-seasons/{seasonId}/activity` extends #43.
FarmOwner and Farmer must have access to the Zone in the authenticated Tenant.
Farmers see task entries for their own assignments and material issues linked to those tasks.
The optional `category` filter accepts `Irrigation`, `Task`, `Material`, `Alert`, `Harvest`, `Control`, `Growth`, or `IrrigationPlan`.
Optional `taskType` (a FarmTask type such as `Fertilizing`) keeps only Task entries and material issues of tasks of that
type; it is valid with no category, `Task` or `Material` (400 otherwise). Task and task-material entries carry `taskType`.
Pass `offset` (default 0) and `limit` (default 30, max 100) to page through newest entries first.
The response includes the Farm time zone and `hasMore`. A mismatched Zone or Tenant returns 404.

Schedule rows describe plans as created. Later changes are logged in `control_schedule_events` and listed under the
schedule's category (pump → `Irrigation`, other actuators → `Control`) with kind `ScheduleUpdated` (detail lists each
changed field, e.g. duration or daily time, old → new), `SchedulePaused`, `ScheduleResumed` or `ScheduleArchived` (manual,
or automatic when the season closes, the Zone is archived, a profile/crop sync replaces it, or its season is no longer
running). A season schedule's events belong to its season; a Zone schedule's events belong to the Zone's InProgress
season at the time of the change. Synced `[AutoSync]` schedules are now archived on re-sync instead of deleted. A Zone schedule (no `plantingSeasonId`) is listed under the season that was InProgress when
it was created (`created_during_planting_season_id`); it stays a Zone schedule and is not archived when that season closes.
A FarmTask created without `plantingSeasonId` belongs to the Zone's InProgress season, if any, so it appears in that
season's history and must be finished before the season can be closed. Run rows describe executions and carry observed MQTT start/stop times when available.
A missed Zone schedule without a season ID is retained in Zone command history with no season attribution.
Materials are included through the issue's FarmTask link (kind `Issued`). An issue to the Zone with no task (kind
`IssuedToZone`) belongs to the InProgress or Completed season whose run window [start, close] contains the issue time (a Planned season has no run window), and the season summary report counts it in `materialIssued`; Farmers see only the
zone issues they made themselves, and the `taskType` filter excludes them. On the first page (`offset=0`) with no category
or `Material`, `materialUsage` totals the issued quantity and issue count per inventory item (with its `materialType`,
e.g. `Fertilizer`), under the same filters; it is null on later pages. Harvest entries record cumulative yield as submitted.
Historical yield with no record timestamp is returned as `legacyYieldKg`.

Every actuator command (TurnOn and TurnOff, any actuator) is attributed to the Zone's InProgress season. Pump commands and
schedules are `Irrigation` (`Run`, `Schedule`); fan, light and valve TurnOn commands are `Control` / `DeviceOn` and their
schedules `Control` / `DeviceSchedule`, with the actuator type as title. Season irrigation history lists pump runs only.
`Control` entries also include TurnOff commands of any actuator in the Zone (`Stop`, or `EmergencyStop` for the zone/tenant
emergency stop) plus `StopRequested` when a running command is asked to stop (cancel, emergency stop, manual preemption).
TurnOff and emergency-stop commands are attributed to the Zone's InProgress season when they are created; commands
created before this change, or with no InProgress season, have no season attribution. Pump TurnOn rows stay in `Irrigation`.
Run and Schedule entries carry `durationSeconds` (configured duration); Run entries also carry `triggerSource`
(`Manual`, `Schedule`, `AutoRule`, `AI_APPROVED`). Actual run time is `confirmedStoppedAtUtc - confirmedStartedAtUtc` when the
device reported both.
The season window starts at activation (`activated_at_utc`, or creation for immediately active seasons) and ends at
`closed_at_utc`. Migration `BackfillSeasonHistory` attributes older pump TurnOn / all TurnOff commands, FarmTasks and Zone
schedules to the season whose window contains them (missed schedule occurrences stay unattributed); `closed_at_utc` of
seasons closed before the column existed is approximated from their last update.
`Growth` entries are `SeasonStarted` (activation time, detail = declared start date), `SeasonClosed` (detail = actual end
date and close notes) and `StageChanged` (title `previous → current`, detail = notes).
`IrrigationPlan` entries are `DaysUpdated`, `DayReset` and `PlanReset` from the season irrigation calendar; detail lists the
affected cultivation day numbers. Plan edits made before this change have no history.

## Catalog ownership and visibility

System Crops, Varieties and Growth Profiles have `tenantId = null` and are readable by every authenticated role. Tenant-owned records carry the FarmOwner's Tenant from the JWT and are visible only to that Tenant. Client requests never supply a Tenant ID.

FarmOwner creates Tenant-owned Crop and Variety records. Names are compared case-insensitively within the visible catalog: a Tenant cannot create a name that duplicates a visible system record or another record in that Tenant. Records in unrelated Tenants are not exposed.

## Profile creation and customization

Endpoint #38 accepts either:

- `sourceProfileId` referencing a visible system profile, which clones its stages and environmental requirements into a new Tenant-owned profile; or
- an inline `stages` collection for a new Tenant-owned profile.

This extension is required because the source has no endpoint that creates Growth Stages. Stage order and names must be unique within a profile and order starts at 1 without gaps. Every stage must define at least `TEMPERATURE`, `SOIL_MOISTURE`, `AIR_HUMIDITY` and `PH`; `LIGHT_INTENSITY` and `EC` are also supported. Each range satisfies `minValue <= targetValue <= maxValue`.

Endpoint #40 never mutates a system profile. When a system stage is targeted, the service clones the complete profile for the current Tenant, applies the requirements to the corresponding cloned stage and returns both the effective profile and stage IDs. A Tenant stage can be updated only by its own Tenant.

Only one default profile is allowed for each Tenant/Crop/Variety scope. System defaults remain unchanged when a Tenant chooses its own default.

## Planting season lifecycle

Creating a season through #42 starts it immediately as `InProgress`, chooses the stage with `stageOrder = 1`, and copies that stage's requirements into `season_applied_requirements`. Crop, Variety and Profile must form one consistent visible chain.

A filtered unique PostgreSQL index enforces at most one `InProgress` season per Zone. Stage transition #44 accepts only a stage from the season's profile, replaces the applied requirements in the same transaction and appends a `season_stage_transitions` audit row. The alert-rule synchronization count remains zero until the Alert Rule slice exists; the effective thresholds are nevertheless updated in `season_applied_requirements`.

Closing #45 changes an `InProgress` season to `Completed`, records the actual end date and optional yield, and preserves all stage-transition and applied-threshold history. Cancel is deferred because the source does not define its command contract.

All Zone and Season endpoints resolve Zone → Field → Farm → Tenant. FarmOwner may write. Farmer may read only a Zone explicitly assigned through `user_zone_accesses`.

Season read responses also include `cropName`, nullable `varietyName`, `growthProfileName` and `currentGrowthStageName`, resolved from the persisted Crop, Variety, Profile and current Stage relations. Clients must display these returned values and must not substitute guessed crop or stage labels when the database value is missing.

## Zone profile and profile irrigation schedule (2026-11-10)

- `ZoneView` adds `growthProfileId`, `growthProfileName`, `growthProfileIsSystemDefined` (null when no profile is attached). Create/Update Zone accept `growthProfileId`; Update also accepts `clearGrowthProfile`.
- `GET /api/v1/growth-profiles/{profileId}/irrigation-schedule` → `{ profileId, profileName, isSystemDefined, isEditable, repeatType: "DAILY", timeZone, stages: [{ stageId, stageName, stageOrder, durationDays, source, sessions: [{ sessionId, title, startTime "HH:mm", durationSeconds, enabled, method?, waterPerPlantMl? }] }] }`.
- `PUT` the same path with `{ stages: [{ stageId, sessions: [...] }] }` (max 8 sessions per stage, distinct start times, 1..1800 seconds, optional `method` ≤100 chars, `waterPerPlantMl` 0..100000 ml per plant). Unlisted stages are unchanged; an empty list clears the stage.
- `POST /api/v1/zones/{zoneId}/schedules/sync-from-profile` with `{ actuatorId, growthStageId? }` → `{ profileId, profileName, stageId, stageName, source, actuatorId, schedules[] }`; 409 when the Zone has no profile, the actuator is not in the Zone, the Zone has no pump/valve, or there is no schedule source.

## Daily irrigation plan sync

The season irrigation calendar (`irrigation-calendar`) is a per-day plan; actuators only follow `ControlSchedule`s.
`POST /zones/{zoneId}/schedules/sync-from-profile` without `growthStageId`, while the Zone has an InProgress season, now
uses exactly today's calendar day (custom day → profile stage by day number → crop template) and turns on the season's
`irrigation_auto_sync` with the chosen actuator. Every minute the control worker re-resolves today's day for those seasons
and, if the active `[AutoSync]` schedules of that actuator differ (time or duration), archives them (event
`ScheduleArchived`, reason names the day) and creates the day's sessions; a day with no sessions (or before the season starts)
leaves no `[AutoSync]` schedule. A season still InProgress after its expected end, or past the profile's total stage days,
keeps following the last stage (custom days apply only inside the season). Syncing on a day whose plan has no sessions
returns 200 with no schedules and still turns auto sync on. Only irrigation pumps (type contains `pump`/`water`, the
control rule `IsPump`) accept synced schedules; another actuator, or one outside the Zone, gets 409. Manually created schedules are never touched. Auto sync turns off when the Owner syncs a
fixed `growthStageId` or uses `sync-from-crop`, edits or archives an `[AutoSync]` schedule of the season, or the actuator
leaves the Zone. Turning off on an Owner edit/archive or because the actuator left the Zone records a
`season_irrigation_plan_events` row `AutoSyncStopped` (`changed_by_user_id` = Owner, or NULL when the system turned it off;
migration `20261212220000_AllowSystemIrrigationPlanEvents`), shown in season activity under the irrigation plan.
`irrigation-calendar` returns `autoSyncEnabled`. Seasons that already had active `[AutoSync]` schedules
were switched on by migration `20261212190000_AddSeasonIrrigationAutoSync`. Each season syncs on its own: a failing season
is logged and does not stop the others.

## Automatic growth stage advance

Every minute (before the daily irrigation sync) the control worker compares each InProgress season's current stage with the
stage of today's day number (same `StageForDay` rule as the irrigation calendar, farm time zone). It only moves forward:
when today's stage has a higher `stageOrder`, it records a `SeasonStageTransition` with `changed_by_user_id = NULL` and
notes `Tự chuyển theo kế hoạch: ngày N ...`, and replaces the season's applied requirements (alert thresholds) with the new
stage's. It never moves a season backwards and never overrides an Owner: if the latest transition (manual `PUT .../stage`)
happened on or after the day today's stage began, the Owner's choice stands until the next stage boundary. Migration
`20261212200000_AllowAutomaticStageTransitions` makes `changed_by_user_id` nullable. The change appears in the season
activity as `StageChanged` with the notes as detail.

## Harvest batches

A season's yield is recorded as harvest batches (`season_harvest_batches`: harvest date, kg, quality grade, notes,
optional Harvesting task). `PlantingSeason.ActualYieldKg` always equals the sum of non-archived batches (null when none).

- SEASON-HARVEST-01 `GET /zones/{zoneId}/planting-seasons/{seasonId}/harvests` → `SeasonHarvestView` (total, `byQuality`,
  batches newest first, `canAdd`, per batch `canEdit`).
- SEASON-HARVEST-02 `POST .../harvests`, SEASON-HARVEST-03 `PUT .../harvests/{batchId}`, SEASON-HARVEST-04
  `DELETE .../harvests/{batchId}` (delete archives) → the updated view.
- Scope: a Zone outside the caller's Tenant, a Zone the Farmer is not assigned to (hidden as if absent), or a season that is
  not under the given Zone, is 404.
- Writes lock the season row (`FOR UPDATE`) before reading its status; `PUT .../close` and `PUT .../yield` take the same lock,
  so a batch saved concurrently with closing the season either lands before the close or is refused as for a Completed season.
  Body: `harvestDate`, `quantityKg` (> 0), `qualityGrade?`, `notes?`, `farmTaskId?` (a Harvesting task of this season).
- Rules: Owner or a Farmer assigned to the Zone; InProgress season: anyone allowed may add, a Farmer edits/deletes only
  their own batches; Completed season: Owner only (corrections, date not after the actual end date); Planned/Cancelled: 409.
  Date between season start and today (farm time zone).
- Each change appends a `season_harvest_records` row (new total + description such as `Xóa đợt 05/10/2026: 90 kg (Loại 2).`),
  shown in season activity as `YieldRecorded`.
- Legacy `PUT .../yield` and `PUT .../close` with `actualYieldKg`: same status/role rules; when batches exist the total
  must equal their sum (else 409, so batch data is never overwritten); without batches a positive total becomes one batch.
- Farmers submitting a Harvesting task (`PUT /farms/{farmId}/tasks/{taskId}` action `Complete`, or
  `PUT /farmer/tasks/{taskId}/complete`) may send `harvestedKg` and `harvestQualityGrade`: this records (or, on resubmission,
  updates) one batch for that Farmer and task. Other task types or actions reject `harvestedKg` with 400.
- When the Owner removes a Farmer from a Harvesting task before approval, that Farmer's batch from the task is archived
  (the result was discarded), recorded as `Xóa đợt … (gỡ người làm khỏi công việc …)`.
- Closing a season (`/close`, or `/yield` with `markCompleted`, or correcting the end date of a Completed season) rejects an
  end date earlier than the latest batch (400). A legacy total recorded on a Completed season without batches becomes a
  batch dated on the season's actual end date. Concurrent batch writes lock the season row so the total stays exact.
- Backups include `SeasonHarvestBatches` as an optional table: older backups without it still verify and restore
  (the season keeps its total, without batches).
- Migration `20261212210000_AddSeasonHarvestBatches` turns every existing season total into one batch (quality grade split
  from the old `"<grade> - <notes>"` convention in `close_notes`).

