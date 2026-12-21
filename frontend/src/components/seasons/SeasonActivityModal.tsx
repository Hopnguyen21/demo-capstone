import { useEffect, useRef, useState } from 'react';
import {
  AlertTriangle,
  Calendar,
  ChevronLeft,
  ChevronRight,
  ClipboardList,
  Clock,
  Droplets,
  Filter,
  Inbox,
  LayoutGrid,
  Package,
  RefreshCw,
  Sprout,
  Thermometer,
  User,
  Wheat,
} from 'lucide-react';
import { extractApiError, seasonService } from '../../services';
import type { FarmTaskType, PlantingSeason, SeasonActivity, SeasonActivityCategory, SeasonActivityEntry } from '../../types';
import { farmTaskTypes } from '../../utils/taskTypes';
import { Button, Modal } from '../ui/BaseUI';
import { formatIrrigationTime } from './SeasonIrrigationHistoryModal';
import { SeasonSensorRangesView } from './SeasonSensorRangesView';

const categories: Record<SeasonActivityCategory, string> = {
  Irrigation: 'Tưới',
  Task: 'Công việc',
  Material: 'Vật tư',
  Alert: 'Cảnh báo',
  Harvest: 'Thu hoạch',
  Control: 'Điều khiển thiết bị',
  Growth: 'Sinh trưởng',
  IrrigationPlan: 'Kế hoạch tưới',
};

const visibleCategories: SeasonActivityCategory[] = [
  'Irrigation',
  'Task',
  'Alert',
  'Harvest',
  'Growth',
];

const categoryMeta: Record<SeasonActivityCategory, {
  icon: typeof Droplets;
  badge: string;
  iconBox: string;
}> = {
  Irrigation: { icon: Droplets, badge: 'bg-sky-50 text-sky-800 border-sky-200', iconBox: 'bg-sky-50 text-sky-700 border-sky-200' },
  IrrigationPlan: { icon: Calendar, badge: 'bg-cyan-50 text-cyan-800 border-cyan-200', iconBox: 'bg-cyan-50 text-cyan-700 border-cyan-200' },
  Task: { icon: ClipboardList, badge: 'bg-indigo-50 text-indigo-800 border-indigo-200', iconBox: 'bg-indigo-50 text-indigo-700 border-indigo-200' },
  Material: { icon: Package, badge: 'bg-emerald-50 text-emerald-800 border-emerald-200', iconBox: 'bg-emerald-50 text-emerald-700 border-emerald-200' },
  Alert: { icon: AlertTriangle, badge: 'bg-rose-50 text-rose-800 border-rose-200', iconBox: 'bg-rose-50 text-rose-700 border-rose-200' },
  Harvest: { icon: Wheat, badge: 'bg-green-50 text-green-800 border-green-200', iconBox: 'bg-green-50 text-green-700 border-green-200' },
  Growth: { icon: Sprout, badge: 'bg-emerald-50 text-emerald-800 border-emerald-200', iconBox: 'bg-emerald-50 text-emerald-700 border-emerald-200' },
  Control: { icon: LayoutGrid, badge: 'bg-slate-100 text-slate-700 border-slate-200', iconBox: 'bg-slate-100 text-slate-600 border-slate-200' },
};

const kinds: Record<string, string> = {
  Schedule: 'Lịch tưới', Run: 'Lượt tưới', Issued: 'Xuất vật tư', IssuedToZone: 'Xuất vật tư cho Zone', YieldRecorded: 'Cập nhật sản lượng',
  Created: 'Đã tạo', Accepted: 'Đã nhận', Started: 'Đã bắt đầu', Completed: 'Đã nộp kết quả',
  Approved: 'Đã duyệt', Failed: 'Thất bại', Overdue: 'Quá hạn', Reassigned: 'Đã giao lại',
  AssigneeAdded: 'Đã giao việc', AssigneeRemoved: 'Đã gỡ phân công', Declined: 'Đã từ chối',
  ProgressUpdated: 'Cập nhật tiến độ', Acknowledged: 'Đã tiếp nhận', Resolved: 'Đã xử lý',
  ActionQueued: 'Đã xếp lệnh xử lý',
  DeviceOn: 'Lệnh bật', DeviceSchedule: 'Lịch điều khiển thiết bị',
  ScheduleUpdated: 'Sửa lịch', SchedulePaused: 'Tạm dừng lịch', ScheduleResumed: 'Bật lại lịch', ScheduleArchived: 'Lưu trữ lịch',
  Stop: 'Lệnh tắt', EmergencyStop: 'Dừng khẩn cấp', StopRequested: 'Yêu cầu dừng lượt đang chạy',
  SeasonStarted: 'Bắt đầu vụ', SeasonClosed: 'Kết thúc vụ', StageChanged: 'Chuyển giai đoạn',
  DaysUpdated: 'Sửa lịch tưới theo ngày', DayReset: 'Khôi phục lịch tưới một ngày', PlanReset: 'Khôi phục toàn bộ lịch tưới',
  AutoSyncStopped: 'Tắt tự đồng bộ lịch tưới hằng ngày',
};

const actuatorTypes: Record<string, string> = {
  IrrigationPump: 'Bơm tưới', WaterPump: 'Bơm nước', Pump: 'Bơm nước', Fan: 'Quạt', Light: 'Đèn', Valve: 'Van',
};

const triggerSources: Record<string, string> = {
  Manual: 'Thủ công', Schedule: 'Theo lịch', AutoRule: 'Tự động theo cảm biến', AI_APPROVED: 'Khuyến nghị AI đã duyệt',
};

function formatActivityTitle(raw: string) {
  let text = raw.trim();
  if (!text) return text;
  if (/^\[AutoSync\]\s*/i.test(text)) {
    text = text.replace(/^\[AutoSync\]\s*/i, '');
    const dayMatch = text.match(/·\s*(Ngày\s+\d+.*)$/);
    if (dayMatch) return `Đồng bộ · ${dayMatch[1].trim()}`;
    text = text.replace(/\s*·\s*[0-9a-fA-F]{32}\b/g, '');
    return `Đồng bộ · ${text.trim()}`;
  }
  return text.replace(/\s*·\s*[0-9a-fA-F]{32}\b/g, '').trim();
}

function formatActivityDetail(raw: string | null | undefined) {
  const text = raw?.trim();
  if (!text) return null;
  if (/^deadline elapsed\.?$/i.test(text)) return null;
  if (/^no authenticated actuator feedback arrived before the deadline\.?$/i.test(text)) {
    return 'Thiết bị không phản hồi trước thời hạn.';
  }
  const violationMatch = text.match(/^created after (\d+) consecutive violating samples\.?$/i);
  if (violationMatch) {
    return `Phát sinh sau ${violationMatch[1]} mẫu đo vi phạm liên tiếp.`;
  }
  return text;
}

export function formatDuration(seconds: number | null | undefined) {
  if (seconds == null || !Number.isFinite(seconds) || seconds < 0) return null;
  const total = Math.round(seconds);
  const hours = Math.floor(total / 3600);
  const minutes = Math.floor((total % 3600) / 60);
  const secs = total % 60;
  const parts = [hours && `${hours} giờ`, minutes && `${minutes} phút`, secs && `${secs} giây`].filter(Boolean);
  return parts.length ? parts.join(' ') : '0 giây';
}

function actualSeconds(entry: SeasonActivityEntry) {
  if (!entry.confirmedStartedAtUtc || !entry.confirmedStoppedAtUtc) return null;
  const seconds = (new Date(entry.confirmedStoppedAtUtc).getTime() - new Date(entry.confirmedStartedAtUtc).getTime()) / 1000;
  return Number.isFinite(seconds) && seconds >= 0 ? seconds : null;
}

function runStatus(entry: SeasonActivityEntry) {
  if (entry.errorCode === 'SCHEDULE_MISSED') return 'Bỏ lỡ';
  if (entry.errorCode === 'SCHEDULE_SKIPPED') return 'Bỏ qua';
  return ({
    Active: 'Đang bật lịch', Inactive: 'Đã tạm dừng lịch', Archived: 'Đã lưu trữ lịch',
    Pending: 'Chờ gửi', Sent: 'Đã gửi, chờ thiết bị', Acknowledged: 'Thiết bị đã phản hồi',
    Failed: 'Thất bại', TimedOut: 'Hết thời gian chờ', Cancelled: 'Đã hủy',
  } as Record<string, string>)[entry.status ?? ''] ?? entry.status;
}

function statusPillClass(label: string | null) {
  if (!label) return 'bg-slate-100 text-slate-700';
  if (label === 'Thiết bị đã phản hồi' || label === 'Đang bật lịch') return 'bg-emerald-50 text-emerald-800 border border-emerald-200';
  if (label === 'Thất bại' || label === 'Hết thời gian chờ') return 'bg-rose-50 text-rose-700 border border-rose-200';
  if (label === 'Bỏ lỡ' || label === 'Bỏ qua' || label === 'Chờ gửi' || label === 'Đã gửi, chờ thiết bị') {
    return 'bg-amber-50 text-amber-800 border border-amber-200';
  }
  return 'bg-slate-100 text-slate-700 border border-slate-200';
}

export function SeasonActivityModal({ season, onClose }: { season: PlantingSeason; onClose: () => void }) {
  const [category, setCategory] = useState<SeasonActivityCategory | undefined>();
  const [taskType, setTaskType] = useState<FarmTaskType | undefined>();
  const [offset, setOffset] = useState(0);
  const [revision, setRevision] = useState(0);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<SeasonActivity | null>(null);
  const [showSensors, setShowSensors] = useState(false);
  const [sensorRevision, setSensorRevision] = useState(0);
  const topAnchorRef = useRef<HTMLDivElement>(null);
  const silentRefreshRef = useRef(false);

  useEffect(() => {
    topAnchorRef.current?.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
  }, [offset]);

  // Tự động đồng bộ nền mỗi 15 giây khi đang xem trang đầu và tab đang hiển thị.
  useEffect(() => {
    if (offset !== 0 || showSensors) return;
    const timer = window.setInterval(() => {
      if (document.visibilityState === 'visible') {
        silentRefreshRef.current = true;
        setRevision(value => value + 1);
      }
    }, 15_000);
    return () => window.clearInterval(timer);
  }, [offset, showSensors, season.zoneId, season.plantingSeasonId]);

  useEffect(() => {
    if (showSensors) return;
    const controller = new AbortController();
    const isSilent = silentRefreshRef.current;
    silentRefreshRef.current = false;
    if (!isSilent) {
      setLoading(true);
      setError(null);
    }
    seasonService.getActivity(
      season.zoneId,
      season.plantingSeasonId,
      category,
      offset,
      controller.signal,
      taskType,
      category ? undefined : ['Control', 'IrrigationPlan', 'Material'],
    )
      .then(data => {
        if (!controller.signal.aborted) {
          setResult(data);
          if (isSilent) setError(null);
        }
      })
      .catch(err => { if (!controller.signal.aborted && !isSilent) setError(extractApiError(err)); })
      .finally(() => { if (!controller.signal.aborted && !isSilent) setLoading(false); });
    return () => controller.abort();
  }, [season.zoneId, season.plantingSeasonId, category, taskType, offset, revision, showSensors]);

  const displayedEntries = (result?.entries ?? []).filter(
    entry =>
      entry.category !== 'Control' &&
      entry.category !== 'IrrigationPlan' &&
      entry.category !== 'Material',
  );
  const page = Math.floor(offset / 30) + 1;

  const selectCategory = (next?: SeasonActivityCategory) => {
    setShowSensors(false);
    setOffset(0);
    setCategory(next);
    if (next && next !== 'Task') setTaskType(undefined);
  };

  return (
    <Modal isOpen title={`Nhật ký hoạt động · ${season.name}`} onClose={onClose} size="xl">
      <div className="space-y-4" aria-busy={loading}>
        {/* Filter chips + Task type + Refresh */}
        <div className="space-y-3 pb-3 border-b border-slate-100">
          <div className="flex flex-wrap items-center gap-2" role="group" aria-label="Lọc theo loại hoạt động">
            <button
              type="button"
              aria-pressed={!showSensors && category === undefined}
              onClick={() => selectCategory(undefined)}
              className={`inline-flex items-center gap-1.5 px-3 py-1.5 rounded-full text-xs font-semibold border transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-emerald-600 ${
                !showSensors && category === undefined
                  ? 'bg-[#047857] text-white border-[#047857] shadow-xs'
                  : 'bg-white text-slate-700 border-slate-200 hover:bg-slate-50'
              }`}
            >
              <LayoutGrid size={13} aria-hidden="true" />
              Tất cả
            </button>
            {visibleCategories.map(cat => {
              const Icon = categoryMeta[cat].icon;
              const selected = !showSensors && category === cat;
              return (
                <button
                  key={cat}
                  type="button"
                  aria-pressed={selected}
                  onClick={() => selectCategory(cat)}
                  className={`inline-flex items-center gap-1.5 px-3 py-1.5 rounded-full text-xs font-semibold border transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-emerald-600 ${
                    selected
                      ? 'bg-[#047857] text-white border-[#047857] shadow-xs'
                      : 'bg-white text-slate-700 border-slate-200 hover:bg-slate-50'
                  }`}
                >
                  <Icon size={13} aria-hidden="true" />
                  {categories[cat]}
                </button>
              );
            })}
            <button
              type="button"
              aria-pressed={showSensors}
              onClick={() => setShowSensors(true)}
              className={`inline-flex items-center gap-1.5 px-3 py-1.5 rounded-full text-xs font-semibold border transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-emerald-600 ${
                showSensors
                  ? 'bg-[#047857] text-white border-[#047857] shadow-xs'
                  : 'bg-white text-slate-700 border-slate-200 hover:bg-slate-50'
              }`}
            >
              <Thermometer size={13} aria-hidden="true" />
              Cảm biến
            </button>
          </div>

          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex flex-wrap items-center gap-2">
              {!showSensors && (!category || category === 'Task') && (
                <label className="inline-flex items-center gap-2 text-xs font-medium text-slate-600 bg-slate-50 border border-slate-200 rounded-lg px-2.5 py-1.5">
                  <Filter size={13} className="text-slate-500" aria-hidden="true" />
                  <span>Loại việc:</span>
                  <select
                    value={taskType ?? ''}
                    onChange={event => {
                      setOffset(0);
                      setTaskType((event.target.value || undefined) as FarmTaskType | undefined);
                    }}
                    className="bg-transparent text-slate-900 font-semibold focus:outline-none cursor-pointer"
                  >
                    <option value="">Tất cả</option>
                    {Object.entries(farmTaskTypes).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
                  </select>
                </label>
              )}
              {result && (
                <span className="inline-flex items-center gap-1.5 text-xs text-slate-500">
                  <Clock size={13} aria-hidden="true" />
                  {season.zoneName} · {result.timeZone}
                  {displayedEntries.length > 0 && <strong className="text-slate-700 tabular-nums">({displayedEntries.length} mục)</strong>}
                </span>
              )}
            </div>
            <div className="flex items-center gap-2">
              {!showSensors && offset === 0 && (
                <span className="text-[11px] text-slate-400 hidden sm:inline">Tự làm mới 15s</span>
              )}
              <Button
                size="sm"
                variant="outline"
                disabled={!showSensors && loading}
                onClick={() => {
                  if (showSensors) {
                    setSensorRevision(v => v + 1);
                  } else {
                    setOffset(0);
                    setRevision(value => value + 1);
                  }
                }}
              >
                <RefreshCw size={13} className={`mr-1.5 ${!showSensors && loading ? 'animate-spin' : ''}`} aria-hidden="true" />
                Làm mới
              </Button>
            </div>
          </div>
        </div>

        {showSensors ? (
          <SeasonSensorRangesView season={season} revision={sensorRevision} />
        ) : (
        <>
        {loading && !result && (
          <div role="status" className="py-10 text-center text-sm text-slate-500 flex flex-col items-center gap-2">
            <RefreshCw size={20} className="animate-spin text-emerald-600" aria-hidden="true" />
            <span>Đang tải nhật ký hoạt động…</span>
          </div>
        )}

        {loading && result && (
          <div role="status" className="flex items-center gap-2 rounded-lg bg-emerald-50/80 border border-emerald-200 px-3 py-1.5 text-xs font-medium text-emerald-800">
            <RefreshCw size={13} className="animate-spin shrink-0" aria-hidden="true" />
            <span>Đang cập nhật nhật ký hoạt động…</span>
          </div>
        )}

        {error && (
          <div role="alert" className="rounded-xl border border-rose-200 bg-rose-50 p-3.5 text-sm text-rose-800 flex items-center justify-between gap-3">
            <span>{error}</span>
            <Button size="sm" variant="outline" onClick={() => setRevision(v => v + 1)}>Thử lại</Button>
          </div>
        )}

        {!error && result && (
          <div ref={topAnchorRef} className={`space-y-4 transition-opacity ${loading ? 'opacity-55 pointer-events-none' : ''}`}>
            {offset === 0 && result.legacyYieldKg != null && (
              <div className="rounded-xl border border-green-200 bg-green-50/60 p-3 text-sm text-green-900 flex items-center gap-2.5">
                <Wheat size={16} className="text-green-700 shrink-0" aria-hidden="true" />
                <span>Tổng sản lượng đã lưu <strong className="tabular-nums">{result.legacyYieldKg.toLocaleString('vi-VN')} kg</strong> · Chưa có mốc ghi nhận chi tiết</span>
              </div>
            )}

            {displayedEntries.length === 0 && result.legacyYieldKg == null ? (
              <div className="rounded-2xl border border-slate-200 bg-slate-50/70 py-10 px-6 text-center flex flex-col items-center gap-2">
                <div className="w-11 h-11 rounded-full bg-white border border-slate-200 flex items-center justify-center text-slate-400">
                  <Inbox size={20} aria-hidden="true" />
                </div>
                <p className="text-sm font-semibold text-slate-800">
                  {result.hasMore ? 'Trang này không có hoạt động hiển thị' : 'Chưa có hoạt động trong mục này'}
                </p>
                <p className="text-xs text-slate-500 max-w-sm">
                  {result.hasMore
                    ? 'Vẫn còn dữ liệu hoạt động ở trang tiếp theo.'
                    : 'Chưa ghi nhận sự kiện nào phù hợp với bộ lọc hiện tại.'}
                </p>
                {result.hasMore ? (
                  <Button
                    size="sm"
                    variant="outline"
                    className="mt-2"
                    onClick={() => setOffset(value => value + 30)}
                  >
                    Xem trang sau <ChevronRight size={14} className="ml-1" aria-hidden="true" />
                  </Button>
                ) : (category || taskType) && (
                  <Button
                    size="sm"
                    variant="outline"
                    className="mt-2"
                    onClick={() => { setCategory(undefined); setTaskType(undefined); setOffset(0); }}
                  >
                    Xem tất cả hoạt động
                  </Button>
                )}
              </div>
            ) : (
              <ul className="space-y-2.5">
                {displayedEntries.map(entry => {
                  const plannedDur = formatDuration(entry.durationSeconds);
                  const actualDur = formatDuration(actualSeconds(entry));
                  const meta = categoryMeta[entry.category] ?? categoryMeta.Control;
                  const Icon = meta.icon;
                  const statusLabel = (entry.category === 'Irrigation' || entry.category === 'Control') && entry.status ? runStatus(entry) : null;

                  return (
                    <li
                      key={`${entry.category}-${entry.kind}-${entry.id}`}
                      className="rounded-xl border border-slate-200 bg-white p-3.5 text-sm hover:border-slate-300 transition-colors"
                    >
                      <div className="flex items-start gap-3">
                        <div className={`w-9 h-9 rounded-lg border flex items-center justify-center shrink-0 mt-0.5 ${meta.iconBox}`}>
                          <Icon size={16} aria-hidden="true" />
                        </div>
                        <div className="min-w-0 flex-1 space-y-1">
                          <div className="flex flex-wrap items-center justify-between gap-2">
                            <div className="flex flex-wrap items-center gap-1.5">
                              <span className={`inline-flex items-center px-2 py-0.5 rounded-md border text-[11px] font-semibold ${meta.badge}`}>
                                {categories[entry.category]} · {kinds[entry.kind] ?? entry.kind}
                              </span>
                              {statusLabel && (
                                <span className={`inline-flex items-center px-2 py-0.5 rounded-md text-[11px] font-semibold ${statusPillClass(statusLabel)}`}>
                                  {statusLabel}
                                </span>
                              )}
                            </div>
                            <time className="text-xs text-slate-500 tabular-nums" dateTime={entry.occurredAtUtc}>
                              {formatIrrigationTime(entry.occurredAtUtc, result.timeZone)}
                            </time>
                          </div>

                          {entry.title && (
                            <p className="font-semibold text-slate-900 leading-snug">
                              {entry.category === 'Control'
                                ? actuatorTypes[entry.title] ?? entry.title
                                : formatActivityTitle(entry.title)}
                            </p>
                          )}

                          <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs">
                            {entry.taskType && entry.taskType !== 'Other' && (
                              <span className="font-medium text-slate-700">Loại việc: {farmTaskTypes[entry.taskType]}</span>
                            )}
                            {entry.assigneeName && (
                              <span className="inline-flex items-center gap-1 font-semibold text-indigo-800">
                                <User size={12} aria-hidden="true" /> Người nhận: {entry.assigneeName}
                              </span>
                            )}
                            {entry.actorName && (
                              <span className="inline-flex items-center gap-1 font-semibold text-emerald-800">
                                <User size={12} aria-hidden="true" />{' '}
                                {entry.category === 'Harvest'
                                  ? 'Người ghi nhận'
                                  : entry.category === 'Alert'
                                    ? 'Người xử lý'
                                    : 'Người thực hiện'}: {entry.actorName}
                              </span>
                            )}
                          </div>

                          {(entry.kind === 'Run' || entry.kind === 'DeviceOn') && entry.triggerSource && (
                            <p className="text-xs text-slate-600">Nguồn: {triggerSources[entry.triggerSource] ?? entry.triggerSource}</p>
                          )}

                          {['Run', 'Schedule', 'DeviceOn', 'DeviceSchedule'].includes(entry.kind) && plannedDur != null && (
                            <p className="text-xs font-semibold text-slate-800 tabular-nums">
                              Thời lượng đặt {plannedDur}
                              {(entry.kind === 'Run' || entry.kind === 'DeviceOn') && actualDur != null && ` · Chạy thực tế ${actualDur}`}
                            </p>
                          )}

                          {(entry.kind === 'Run' || entry.kind === 'DeviceOn') && (entry.confirmedStartedAtUtc || entry.confirmedStoppedAtUtc) && (
                            <p className="text-xs text-slate-700 bg-slate-50 border border-slate-200 rounded-lg px-2.5 py-1.5 tabular-nums">
                              {entry.kind === 'Run' ? 'Bơm' : 'Thiết bị'} bật lúc {formatIrrigationTime(entry.confirmedStartedAtUtc, result.timeZone)} · tắt lúc {formatIrrigationTime(entry.confirmedStoppedAtUtc, result.timeZone)}
                            </p>
                          )}

                          {entry.quantity != null && (
                            <p className="text-xs font-bold text-emerald-700 tabular-nums">
                              {entry.category === 'Harvest' ? 'Tổng sản lượng' : 'Số lượng'}: {entry.quantity.toLocaleString('vi-VN')} {entry.unit}
                            </p>
                          )}

                          {(() => {
                            const detail = formatActivityDetail(entry.detail);
                            return detail ? <p className="text-xs whitespace-pre-line text-slate-600">{detail}</p> : null;
                          })()}
                        </div>
                      </div>
                    </li>
                  );
                })}
              </ul>
            )}

            {(offset > 0 || result.hasMore) && (
              <div className="flex items-center justify-center gap-3 pt-2">
                <Button size="sm" variant="outline" disabled={offset === 0} onClick={() => setOffset(value => Math.max(0, value - 30))}>
                  <ChevronLeft size={14} className="mr-1" aria-hidden="true" /> Trang trước
                </Button>
                <span className="text-xs font-medium text-slate-500 tabular-nums">Trang {page}</span>
                <Button size="sm" variant="outline" disabled={!result.hasMore} onClick={() => setOffset(value => value + 30)}>
                  Trang sau <ChevronRight size={14} className="ml-1" aria-hidden="true" />
                </Button>
              </div>
            )}
          </div>
        )}
        </>
        )}
      </div>
    </Modal>
  );
}
