import { useEffect, useRef, useState } from 'react';
import { Clock, RotateCw } from 'lucide-react';
import { controlService, extractApiError } from '../../services';
import type { PlantingSeason, SeasonIrrigationHistory, SeasonIrrigationRun } from '../../types';
import { Button, Modal } from '../ui/BaseUI';
import { PaginationBar } from '../ui/PaginationBar';

export function formatIrrigationTime(value: string | null | undefined, timeZone?: string) {
  if (!value) return '—';
  return new Date(value).toLocaleString('vi-VN', {
    dateStyle: 'short',
    timeStyle: 'medium',
    timeZone: timeZone || 'UTC',
  });
}

const statusLabels: Record<SeasonIrrigationRun['status'], string> = {
  Pending: 'Đang chờ gửi',
  Sent: 'Đã gửi, chờ thiết bị',
  Acknowledged: 'Thiết bị đã phản hồi',
  Failed: 'Lỗi',
  TimedOut: 'Hết thời gian chờ',
  Cancelled: 'Đã hủy',
};

function runStatus(run: SeasonIrrigationRun) {
  if (run.errorCode === 'SCHEDULE_MISSED') return 'Bỏ lỡ';
  if (run.errorCode === 'SCHEDULE_SKIPPED') return 'Bỏ qua';
  if (run.confirmedStoppedAtUtc) return 'Đã xác nhận dừng';
  if (run.status === 'Acknowledged' && run.confirmedStartedAtUtc) return 'Đã xác nhận bật';
  return statusLabels[run.status];
}

function formatDurationSeconds(seconds: number | null | undefined) {
  if (seconds == null || !Number.isFinite(seconds) || seconds < 0) return '—';
  const total = Math.round(seconds);
  const hours = Math.floor(total / 3600);
  const minutes = Math.floor((total % 3600) / 60);
  const secs = total % 60;
  const parts = [hours && `${hours} giờ`, minutes && `${minutes} phút`, (secs || (!hours && !minutes)) && `${secs} giây`].filter(Boolean);
  return parts.join(' ');
}

function isConfirmedRun(run: SeasonIrrigationRun) {
  return run.status === 'Acknowledged' || Boolean(run.confirmedStartedAtUtc) || Boolean(run.confirmedStoppedAtUtc);
}

function isSkippedOrFailedRun(run: SeasonIrrigationRun) {
  return !isConfirmedRun(run) && (
    run.errorCode === 'SCHEDULE_SKIPPED' ||
    run.errorCode === 'SCHEDULE_MISSED' ||
    run.status === 'Failed' ||
    run.status === 'TimedOut' ||
    run.status === 'Cancelled'
  );
}

function statusPillClass(run: SeasonIrrigationRun) {
  if (run.errorCode === 'SCHEDULE_MISSED' || run.errorCode === 'SCHEDULE_SKIPPED') {
    return 'bg-amber-50 text-amber-800 border border-amber-200';
  }
  if (isConfirmedRun(run)) {
    return 'bg-emerald-50 text-emerald-800 border border-emerald-200';
  }
  if (run.status === 'Failed' || run.status === 'TimedOut') {
    return 'bg-rose-50 text-rose-800 border border-rose-200';
  }
  if (run.status === 'Sent' || run.status === 'Pending') {
    return 'bg-sky-50 text-sky-800 border border-sky-200';
  }
  return 'bg-slate-100 text-slate-700 border border-slate-200';
}

const deviceNames: Record<string, string> = {
  IrrigationPump: 'Bơm tưới',
  WaterPump: 'Bơm nước',
  MistSprayer: 'Phun sương',
  Valve: 'Van nước',
  Fan: 'Quạt',
  Light: 'Đèn chiếu sáng',
  GrowLight: 'Đèn trồng cây',
};

/**
 * Mốc cuối của khoảng xem: vụ đã kết thúc thì tính lùi từ ngày kết thúc (cộng thêm 1 ngày để phủ mọi múi giờ của trang trại),
 * không vượt quá hiện tại; vụ đang chạy thì tính lùi từ hiện tại. Nhờ vậy vụ kết thúc đã lâu vẫn xem được lịch sử tưới.
 */
function historyEndMs(actualEndDate?: string): number {
  const now = Date.now();
  const endDay = actualEndDate ? Date.parse(`${actualEndDate.slice(0, 10)}T00:00:00Z`) : NaN;
  return Number.isFinite(endDay) ? Math.min(now, endDay + 2 * 86_400_000) : now;
}

export function SeasonIrrigationHistoryModal({ season, onClose }: { season: PlantingSeason; onClose: () => void }) {
  const [history, setHistory] = useState<SeasonIrrigationHistory>();
  const [days, setDays] = useState(7);
  const [statusFilter, setStatusFilter] = useState<'ALL' | 'CONFIRMED' | 'SKIPPED'>('ALL');
  const [page, setPage] = useState(1);
  const [revision, setRevision] = useState(0);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string>();
  const silentRefreshRef = useRef(false);

  useEffect(() => {
    setPage(1);
  }, [days, statusFilter, season.plantingSeasonId]);

  // Tự động đồng bộ nền mỗi 15 giây cho vụ đang chạy khi đang ở trang 1 và tab đang hiển thị.
  useEffect(() => {
    if (season.actualEndDate || page !== 1) return;
    const timer = window.setInterval(() => {
      if (document.visibilityState === 'visible') {
        silentRefreshRef.current = true;
        setRevision(value => value + 1);
      }
    }, 15_000);
    return () => window.clearInterval(timer);
  }, [season.actualEndDate, page, season.zoneId, season.plantingSeasonId]);

  useEffect(() => {
    const controller = new AbortController();
    const isSilent = silentRefreshRef.current;
    silentRefreshRef.current = false;
    const end = historyEndMs(season.actualEndDate);
    if (!isSilent) {
      setLoading(true);
      setError(undefined);
    }
    controlService.getSeasonIrrigationHistory(
      season.zoneId, season.plantingSeasonId,
      new Date(end - days * 86_400_000).toISOString(), new Date(end).toISOString(), controller.signal,
    ).then(result => {
      if (!controller.signal.aborted) {
        setHistory(result);
        if (isSilent) setError(undefined);
      }
    }).catch(err => {
      if (!controller.signal.aborted && !isSilent) setError(extractApiError(err));
    }).finally(() => {
      if (!controller.signal.aborted && !isSilent) setLoading(false);
    });
    return () => controller.abort();
  }, [season.zoneId, season.plantingSeasonId, season.actualEndDate, days, revision]);
  const rangeLabel = season.actualEndDate ? 'ngày cuối vụ' : 'ngày qua';
  const runs = history?.runs ?? [];
  const confirmedCount = runs.filter(isConfirmedRun).length;
  const skippedCount = runs.filter(isSkippedOrFailedRun).length;
  const visibleRuns = statusFilter === 'CONFIRMED'
    ? runs.filter(isConfirmedRun)
    : statusFilter === 'SKIPPED'
      ? runs.filter(isSkippedOrFailedRun)
      : runs;
  const pageSize = 10;
  const pagedRuns = visibleRuns.slice((page - 1) * pageSize, page * pageSize);

  return (
    <Modal isOpen onClose={onClose} size="lg" title={`Lịch sử tưới · ${season.name}`}>
      <div className="space-y-4" aria-busy={loading}>
        <div className="flex flex-wrap items-center justify-between gap-3">
          <p className="text-sm text-slate-600">{season.zoneName}{history && ` · ${history.timeZone}`}</p>
          <div className="flex flex-wrap items-center gap-2">
            <label className="text-sm text-slate-700">
              <span className="sr-only">Khoảng thời gian</span>
              <select value={days} onChange={e => setDays(Number(e.target.value))} className="rounded-lg border border-slate-300 bg-white px-3 py-2">
                <option value={7}>7 {rangeLabel}</option>
                <option value={30}>30 {rangeLabel}</option>
                <option value={90}>90 {rangeLabel}</option>
              </select>
            </label>
            {!season.actualEndDate && page === 1 && (
              <span className="text-[11px] text-slate-400 hidden sm:inline">Tự làm mới 15s</span>
            )}
            <Button type="button" variant="outline" size="sm" disabled={loading} onClick={() => setRevision(value => value + 1)}>
              <RotateCw size={14} className={`mr-1.5 ${loading ? 'animate-spin' : ''}`} aria-hidden="true" /> Làm mới
            </Button>
          </div>
        </div>
        {loading && !history && (
          <div role="status" className="flex items-center gap-2 text-sm text-slate-600 py-2">
            <span className="h-4 w-4 rounded-full border-2 border-emerald-600 border-t-transparent animate-spin" aria-hidden="true" />
            <span>Đang tải lịch sử tưới…</span>
          </div>
        )}
        {loading && history && (
          <div role="status" className="flex items-center gap-2 rounded-lg border border-emerald-200 bg-emerald-50/80 px-3 py-1.5 text-xs font-medium text-emerald-800">
            <span className="h-3.5 w-3.5 rounded-full border-2 border-emerald-600 border-t-transparent animate-spin" aria-hidden="true" />
            <span>Đang cập nhật lịch sử tưới…</span>
          </div>
        )}
        {error && (
          <div role="alert" className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-rose-200 bg-rose-50 p-3 text-sm text-rose-800">
            <span>{error}</span>
            <Button type="button" variant="outline" size="sm" onClick={() => setRevision(value => value + 1)}>
              Thử lại
            </Button>
          </div>
        )}
        {!error && runs.length > 0 && (
          <div className={`grid grid-cols-3 gap-2 transition-opacity ${loading ? 'opacity-55 pointer-events-none' : ''}`} role="group" aria-label="Lọc theo trạng thái lượt tưới">
            <button
              type="button"
              aria-pressed={statusFilter === 'ALL'}
              onClick={() => setStatusFilter('ALL')}
              className={`rounded-xl border px-3 py-2 text-center transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-emerald-600 ${statusFilter === 'ALL' ? 'border-slate-800 bg-slate-100' : 'border-slate-200 bg-slate-50/70 hover:bg-slate-100'}`}
            >
              <div className="text-base font-extrabold text-slate-900 tabular-nums">{runs.length}</div>
              <div className="text-xs text-slate-600">Tổng lượt</div>
            </button>
            <button
              type="button"
              aria-pressed={statusFilter === 'CONFIRMED'}
              onClick={() => setStatusFilter('CONFIRMED')}
              className={`rounded-xl border px-3 py-2 text-center transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-emerald-600 ${statusFilter === 'CONFIRMED' ? 'border-emerald-700 bg-emerald-50' : 'border-slate-200 bg-slate-50/70 hover:bg-emerald-50/60'}`}
            >
              <div className="text-base font-extrabold text-emerald-700 tabular-nums">{confirmedCount}</div>
              <div className="text-xs text-emerald-800">Đã xác nhận</div>
            </button>
            <button
              type="button"
              aria-pressed={statusFilter === 'SKIPPED'}
              onClick={() => setStatusFilter('SKIPPED')}
              className={`rounded-xl border px-3 py-2 text-center transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-emerald-600 ${statusFilter === 'SKIPPED' ? 'border-amber-600 bg-amber-50' : 'border-slate-200 bg-slate-50/70 hover:bg-amber-50/60'}`}
            >
              <div className="text-base font-extrabold text-amber-700 tabular-nums">{skippedCount}</div>
              <div className="text-xs text-amber-800">Bỏ qua / Lỗi</div>
            </button>
          </div>
        )}
        {!loading && !error && runs.length === 0 && (
          <p className="rounded-lg border border-slate-200 p-4 text-sm text-slate-600">Chưa có lượt tưới trong khoảng thời gian này.</p>
        )}
        {!loading && !error && runs.length > 0 && visibleRuns.length === 0 && (
          <div className="rounded-lg border border-slate-200 p-4 text-center text-sm text-slate-600 space-y-2">
            <p>Không có lượt tưới nào thuộc mục đang lọc.</p>
            <Button type="button" size="sm" variant="outline" onClick={() => setStatusFilter('ALL')}>Xem tất cả lượt tưới</Button>
          </div>
        )}
        {!error && history && visibleRuns.length > 0 && (
          <div className={`space-y-4 transition-opacity ${loading ? 'opacity-55 pointer-events-none' : ''}`}>
            <ul className="space-y-3">
              {pagedRuns.map(run => {
              const started = run.confirmedStartedAtUtc;
              const stopped = run.confirmedStoppedAtUtc;
              const actualSeconds = started && stopped ? (Date.parse(stopped) - Date.parse(started)) / 1000 : null;
              const isSkipWarn = run.errorCode === 'SCHEDULE_SKIPPED' || run.errorCode === 'SCHEDULE_MISSED';
              return (
                <li key={run.commandId} className="rounded-xl border border-slate-200 p-3 text-sm">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <span className="flex items-center gap-2 font-semibold">
                      <Clock size={15} aria-hidden="true" />
                      {run.triggerSource === 'Schedule'
                        ? 'Theo lịch'
                        : run.triggerSource === 'AutoRule'
                          ? 'Tự động (quy tắc)'
                          : run.triggerSource === 'AI_APPROVED' || run.triggerSource === 'AiApproved'
                            ? 'Trợ lý AI'
                            : 'Thủ công'}
                      <span className="font-normal text-slate-600">{deviceNames[run.actuatorType] ?? run.actuatorType} #{run.relayChannel}</span>
                    </span>
                    <span className={`rounded-full px-2.5 py-0.5 text-xs font-semibold ${statusPillClass(run)}`}>{runStatus(run)}</span>
                  </div>
                  <dl className="mt-3 grid grid-cols-1 gap-2 text-slate-700 sm:grid-cols-2 tabular-nums">
                    <div><dt className="text-slate-500">{run.scheduledAtUtc ? 'Giờ dự kiến' : 'Giờ yêu cầu'}</dt><dd>{formatIrrigationTime(run.scheduledAtUtc ?? run.queuedAtUtc, history.timeZone)}</dd></div>
                    <div><dt className="text-slate-500">Thời lượng đặt</dt><dd>{formatDurationSeconds(run.durationSeconds)}</dd></div>
                    <div><dt className="text-slate-500">Giờ xác nhận bật</dt><dd>{formatIrrigationTime(started, history.timeZone)}</dd></div>
                    <div><dt className="text-slate-500">Giờ xác nhận dừng</dt><dd>{started && !stopped ? 'Chưa xác nhận dừng' : formatIrrigationTime(stopped, history.timeZone)}</dd></div>
                    {actualSeconds !== null && <div><dt className="text-slate-500">Thời lượng thực</dt><dd>{formatDurationSeconds(actualSeconds)}</dd></div>}
                  </dl>
                  {run.errorMessage && (
                    <p className={`mt-2 rounded-lg border px-2.5 py-1.5 text-xs ${isSkipWarn ? 'bg-amber-50 border-amber-200 text-amber-900' : 'bg-rose-50 border-rose-200 text-rose-800'}`}>
                      {run.errorMessage}
                    </p>
                  )}
                </li>
              );
            })}
            </ul>
            <PaginationBar
              page={page}
              pageSize={pageSize}
              totalItems={visibleRuns.length}
              onPageChange={setPage}
              itemLabel="lượt tưới"
            />
          </div>
        )}
      </div>
    </Modal>
  );
}
