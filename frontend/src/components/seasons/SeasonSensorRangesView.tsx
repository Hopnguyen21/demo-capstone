import { useEffect, useState } from 'react';
import {
  Area,
  AreaChart,
  CartesianGrid,
  ReferenceLine,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import {
  Cloud,
  Droplets,
  FlaskConical,
  Info,
  RefreshCw,
  Sun,
  Thermometer,
  Zap,
} from 'lucide-react';
import { extractApiError, telemetryService } from '../../services';
import type { PlantingSeason } from '../../types';
import { Button } from '../ui/BaseUI';

interface SensorParamMeta {
  code: string;
  label: string;
  unit: string;
  icon: typeof Thermometer;
  color: string;
  decimals: number;
}

const SENSOR_PARAMS: SensorParamMeta[] = [
  { code: 'Temperature', label: 'Nhiệt độ', unit: '°C', icon: Thermometer, color: '#ea580c', decimals: 1 },
  { code: 'SoilMoisture', label: 'Độ ẩm đất', unit: '%', icon: Droplets, color: '#0284c7', decimals: 1 },
  { code: 'AirHumidity', label: 'Độ ẩm không khí', unit: '%', icon: Cloud, color: '#0d9488', decimals: 1 },
  { code: 'LightIntensity', label: 'Ánh sáng', unit: 'lux', icon: Sun, color: '#d97706', decimals: 0 },
  { code: 'Ph', label: 'Độ pH', unit: 'pH', icon: FlaskConical, color: '#7c3aed', decimals: 1 },
  { code: 'Ec', label: 'Dinh dưỡng EC', unit: 'mS/cm', icon: Zap, color: '#4f46e5', decimals: 2 },
];

interface ChartPoint {
  timestampUtc: Date;
  label: string;
  fullLabel: string;
  min: number;
  avg: number;
  max: number;
  count: number;
}

interface ParamSeries {
  meta: SensorParamMeta;
  points: ChartPoint[];
  overallMin: number;
  overallMax: number;
  overallAvg: number;
}

function fmtValue(value: number, meta: SensorParamMeta): string {
  const s = meta.decimals === 0 ? `${Math.round(value)}` : value.toFixed(meta.decimals);
  return meta.unit === '%' || meta.unit === '°C' ? `${s}${meta.unit}` : `${s} ${meta.unit}`;
}

function fmtAxisX(date: Date, hourly: boolean): string {
  const dd = String(date.getDate()).padStart(2, '0');
  const mm = String(date.getMonth() + 1).padStart(2, '0');
  if (hourly) {
    const hh = String(date.getHours()).padStart(2, '0');
    const mi = String(date.getMinutes()).padStart(2, '0');
    return `${hh}:${mi}`;
  }
  return `${dd}/${mm}`;
}

function fmtFullDate(date: Date, hourly: boolean): string {
  const dd = String(date.getDate()).padStart(2, '0');
  const mm = String(date.getMonth() + 1).padStart(2, '0');
  const yyyy = date.getFullYear();
  if (hourly) {
    const hh = String(date.getHours()).padStart(2, '0');
    const mi = String(date.getMinutes()).padStart(2, '0');
    return `${hh}:${mi} ${dd}/${mm}/${yyyy}`;
  }
  return `${dd}/${mm}/${yyyy}`;
}

export function SeasonSensorRangesView({
  season,
  revision = 0,
}: {
  season: PlantingSeason;
  revision?: number;
}) {
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [notStartedYet, setNotStartedYet] = useState(false);
  const [series, setSeries] = useState<ParamSeries[]>([]);
  const [selectedCode, setSelectedCode] = useState<string | null>(null);
  const [windowRange, setWindowRange] = useState<{ from: Date; to: Date; clipped: boolean } | null>(null);
  const [reloadTick, setReloadTick] = useState(0);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    setError(null);
    setNotStartedYet(false);

    if (season.status === 'Planned') {
      setNotStartedYet(true);
      setSeries([]);
      setLoading(false);
      return;
    }

    const now = new Date();
    const parsedStart = season.startDate ? new Date(`${season.startDate}T00:00:00`) : null;
    const endSource = season.actualEndDate || (season.status === 'Completed' ? season.expectedEndDate : null);
    const parsedEnd = endSource ? new Date(`${endSource}T23:59:59`) : null;

    let fromUtc = parsedStart && Number.isFinite(parsedStart.getTime())
      ? parsedStart
      : new Date(now.getTime() - 30 * 86400_000);
    let toUtc = parsedEnd && Number.isFinite(parsedEnd.getTime())
      ? (parsedEnd > now ? now : parsedEnd)
      : now;

    if (toUtc <= fromUtc) {
      toUtc = new Date(fromUtc.getTime() + 86400_000);
    }
    const maxSpanMs = 89 * 86400_000;
    const clipped = toUtc.getTime() - fromUtc.getTime() > maxSpanMs;
    if (clipped) {
      fromUtc = new Date(toUtc.getTime() - maxSpanMs);
    }

    const spanDays = (toUtc.getTime() - fromUtc.getTime()) / 86400_000;
    const hourly = spanDays <= 2;
    const interval = hourly ? '1h' : '1d';

    let anySuccess = false;
    let firstErr: unknown = null;

    Promise.all(
      SENSOR_PARAMS.map(async (meta): Promise<ParamSeries | null> => {
        try {
          const res = await telemetryService.getHistory(
            season.zoneId,
            meta.code,
            fromUtc.toISOString(),
            toUtc.toISOString(),
            interval,
          );
          anySuccess = true;
          const rawList = Array.isArray(res?.data) ? res.data : [];
          const points: ChartPoint[] = [];
          for (const item of rawList) {
            const ts = new Date(item.bucketStartUtc || item.timestampUtc || item.timestamp || '');
            const avg = Number(item.average ?? item.avg ?? item.value);
            const min = Number(item.minimum ?? item.min ?? item.minValue ?? avg);
            const max = Number(item.maximum ?? item.max ?? item.maxValue ?? avg);
            const count = Number(item.count ?? 1);
            if (!Number.isFinite(ts.getTime()) || !Number.isFinite(min) || !Number.isFinite(max) || !Number.isFinite(avg)) {
              continue;
            }
            points.push({
              timestampUtc: ts,
              label: fmtAxisX(ts, hourly),
              fullLabel: fmtFullDate(ts, hourly),
              min,
              avg,
              max,
              count: count > 0 ? count : 1,
            });
          }
          if (points.length === 0) return null;
          points.sort((a, b) => a.timestampUtc.getTime() - b.timestampUtc.getTime());
          let overallMin = points[0].min;
          let overallMax = points[0].max;
          let weightedSum = 0;
          let totalCount = 0;
          for (const p of points) {
            if (p.min < overallMin) overallMin = p.min;
            if (p.max > overallMax) overallMax = p.max;
            weightedSum += p.avg * p.count;
            totalCount += p.count;
          }
          return {
            meta,
            points,
            overallMin,
            overallMax,
            overallAvg: totalCount > 0 ? weightedSum / totalCount : points[0].avg,
          };
        } catch (err) {
          if (firstErr == null) firstErr = err;
          return null;
        }
      }),
    )
      .then(results => {
        if (cancelled) return;
        if (!anySuccess && firstErr != null) {
          setError(extractApiError(firstErr));
          return;
        }
        const valid = results.filter((x): x is ParamSeries => x !== null);
        setWindowRange({ from: fromUtc, to: toUtc, clipped });
        setSeries(valid);
        setSelectedCode(prev => (prev && valid.some(s => s.meta.code === prev) ? prev : (valid[0]?.meta.code ?? null)));
      })
      .catch(err => {
        if (!cancelled) setError(extractApiError(err));
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [season.zoneId, season.plantingSeasonId, season.startDate, season.actualEndDate, season.expectedEndDate, season.status, revision, reloadTick]);

  if (loading) {
    return (
      <div className="space-y-3" role="status" aria-label="Đang tải biểu đồ cảm biến">
        <div className="flex gap-2">
          {[0, 1, 2].map(i => (
            <div key={i} className="h-9 w-28 rounded-full bg-slate-200/70 animate-pulse" />
          ))}
        </div>
        <div className="rounded-2xl border border-slate-200 bg-white p-5 space-y-4">
          <div className="grid grid-cols-3 gap-3">
            {[0, 1, 2].map(i => (
              <div key={i} className="h-14 rounded-xl bg-slate-100 animate-pulse" />
            ))}
          </div>
          <div className="h-56 rounded-xl bg-slate-50 animate-pulse" />
        </div>
      </div>
    );
  }

  if (error) {
    return (
      <div role="alert" className="p-4 rounded-xl bg-rose-50 border border-rose-200 flex items-center justify-between gap-3 text-sm text-rose-700">
        <span>{error}</span>
        <Button size="sm" variant="outline" onClick={() => setReloadTick(t => t + 1)}>
          <RefreshCw size={13} className="mr-1.5" />
          Thử lại
        </Button>
      </div>
    );
  }

  if (series.length === 0) {
    return (
      <div className="py-10 px-6 text-center rounded-2xl border border-dashed border-slate-200 bg-slate-50/70">
        <div className="w-11 h-11 mx-auto mb-3 rounded-xl bg-white border border-slate-200 flex items-center justify-center text-slate-400">
          <Thermometer size={20} aria-hidden="true" />
        </div>
        <p className="text-sm font-semibold text-slate-800">
          {notStartedYet ? 'Mùa vụ chưa bắt đầu' : 'Chưa có dữ liệu cảm biến trong mùa vụ này'}
        </p>
        <p className="text-xs text-slate-500 mt-1">
          {notStartedYet
            ? 'Biểu đồ diễn biến thông số cảm biến sẽ hiển thị sau khi mùa vụ được bắt đầu.'
            : 'Biểu đồ diễn biến sẽ tự hiển thị khi thiết bị gửi số đo trong khoảng thời gian canh tác.'}
        </p>
      </div>
    );
  }

  const active = series.find(s => s.meta.code === selectedCode) ?? series[0];
  const ActiveIcon = active.meta.icon;
  const gradientId = `season-sensor-grad-${active.meta.code}`;
  const rangeBadge = windowRange
    ? `${windowRange.from.toLocaleDateString('vi-VN', { day: '2-digit', month: '2-digit' })} – ${windowRange.to.toLocaleDateString('vi-VN', { day: '2-digit', month: '2-digit' })}`
    : 'Trong vụ';

  return (
    <div className="space-y-3">
      {/* Thanh chọn thông số cảm biến */}
      <div className="flex flex-wrap items-center gap-2" role="group" aria-label="Chọn thông số cảm biến">
        {series.map(s => {
          const Icon = s.meta.icon;
          const isSelected = s.meta.code === active.meta.code;
          return (
            <button
              key={s.meta.code}
              type="button"
              aria-pressed={isSelected}
              onClick={() => setSelectedCode(s.meta.code)}
              style={isSelected ? { backgroundColor: s.meta.color, borderColor: s.meta.color } : undefined}
              className={`inline-flex items-center gap-1.5 px-3 py-1.5 rounded-full text-xs font-semibold border cursor-pointer transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-emerald-600 ${
                isSelected
                  ? 'text-white shadow-xs'
                  : 'bg-white text-slate-700 border-slate-200 hover:bg-slate-50'
              }`}
            >
              <Icon size={13} style={!isSelected ? { color: s.meta.color } : undefined} aria-hidden="true" />
              <span>{s.meta.label}</span>
              <span className={`tabular-nums ${isSelected ? 'text-white/90' : 'text-slate-400'}`}>
                {fmtValue(s.overallAvg, s.meta)}
              </span>
            </button>
          );
        })}
      </div>

      {/* Card biểu đồ diễn biến theo thời gian */}
      <div className="rounded-2xl border border-slate-200 bg-white p-5 space-y-4 shadow-2xs">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div className="flex items-center gap-3">
            <div
              className="w-10 h-10 rounded-xl flex items-center justify-center shrink-0"
              style={{ backgroundColor: `${active.meta.color}1A`, color: active.meta.color }}
            >
              <ActiveIcon size={20} aria-hidden="true" />
            </div>
            <div>
              <div className="text-base font-bold text-slate-900">{active.meta.label}</div>
              <div className="text-xs text-slate-500">{active.points.length} mốc đo trong mùa vụ</div>
            </div>
          </div>
          <span className="px-2.5 py-1 rounded-lg bg-emerald-50 border border-emerald-200 text-emerald-700 text-xs font-bold tabular-nums">
            {rangeBadge}
          </span>
        </div>

        {/* 3 KPI tóm tắt gọn */}
        <div className="grid grid-cols-3 gap-2.5">
          <div className="rounded-xl bg-slate-50 border border-slate-200 px-3 py-2">
            <div className="text-[11px] font-semibold text-slate-500">Thấp nhất</div>
            <div className="text-sm font-extrabold text-slate-700 tabular-nums mt-0.5">
              {fmtValue(active.overallMin, active.meta)}
            </div>
          </div>
          <div
            className="rounded-xl border px-3 py-2"
            style={{ backgroundColor: `${active.meta.color}12`, borderColor: `${active.meta.color}40` }}
          >
            <div className="text-[11px] font-semibold text-slate-600">Trung bình vụ</div>
            <div className="text-sm font-extrabold tabular-nums mt-0.5" style={{ color: active.meta.color }}>
              {fmtValue(active.overallAvg, active.meta)}
            </div>
          </div>
          <div className="rounded-xl bg-slate-50 border border-slate-200 px-3 py-2">
            <div className="text-[11px] font-semibold text-slate-500">Cao nhất</div>
            <div className="text-sm font-extrabold text-slate-900 tabular-nums mt-0.5">
              {fmtValue(active.overallMax, active.meta)}
            </div>
          </div>
        </div>

        <div className="flex flex-wrap items-center justify-between gap-2">
          <span className="text-[11px] font-bold uppercase tracking-wider text-slate-500">
            Biểu đồ diễn biến theo thời gian
          </span>
          <span className="inline-flex items-center gap-1.5 text-[11px] font-medium text-slate-500">
            <span className="inline-block w-4 border-t-2 border-dashed" style={{ borderColor: active.meta.color }} aria-hidden="true" />
            <span>Mức trung bình vụ</span>
          </span>
        </div>

        <div className="h-64 w-full">
          <ResponsiveContainer width="100%" height="100%">
            <AreaChart data={active.points} margin={{ top: 8, right: 12, left: -12, bottom: 0 }}>
              <defs>
                <linearGradient id={gradientId} x1="0" y1="0" x2="0" y2="1">
                  <stop offset="5%" stopColor={active.meta.color} stopOpacity={0.24} />
                  <stop offset="95%" stopColor={active.meta.color} stopOpacity={0.02} />
                </linearGradient>
              </defs>
              <CartesianGrid stroke="#f1f5f9" strokeDasharray="3 3" vertical={false} />
              <ReferenceLine y={active.overallAvg} stroke={active.meta.color} strokeOpacity={0.45} strokeDasharray="5 4" />
              <XAxis
                dataKey="label"
                tick={{ fontSize: 11, fill: '#64748b' }}
                axisLine={false}
                tickLine={false}
                minTickGap={24}
              />
              <YAxis
                tick={{ fontSize: 11, fill: '#64748b' }}
                axisLine={false}
                tickLine={false}
                domain={['auto', 'auto']}
              />
              <Tooltip
                content={({ active: isActive, payload }) => {
                  if (!isActive || !payload || payload.length === 0) return null;
                  const pt = payload[0].payload as ChartPoint;
                  return (
                    <div className="rounded-xl bg-slate-900 text-white px-3 py-2 text-xs shadow-lg space-y-0.5">
                      <div className="font-semibold text-slate-300">{pt.fullLabel}</div>
                      <div className="font-bold">Trung bình: {fmtValue(pt.avg, active.meta)}</div>
                      <div className="text-slate-300">
                        Biên độ: {fmtValue(pt.min, active.meta)} – {fmtValue(pt.max, active.meta)} ({pt.count} mẫu)
                      </div>
                    </div>
                  );
                }}
              />
              <Area
                type="monotone"
                dataKey="avg"
                stroke={active.meta.color}
                strokeWidth={3}
                fill={`url(#${gradientId})`}
                dot={active.points.length <= 24 ? { r: 4, fill: active.meta.color, stroke: '#fff', strokeWidth: 1.5 } : false}
                activeDot={{ r: 5.5, fill: active.meta.color, stroke: '#fff', strokeWidth: 2 }}
              />
            </AreaChart>
          </ResponsiveContainer>
        </div>

        <div className="flex items-center gap-2.5 px-3.5 py-2.5 rounded-xl bg-slate-50 border border-slate-200 text-xs text-slate-600">
          <Info size={16} style={{ color: active.meta.color }} className="shrink-0" aria-hidden="true" />
          <span>
            Di chuột vào từng điểm trên biểu đồ để xem giá trị trung bình, thấp nhất và cao nhất trong ngày.
            {windowRange?.clipped ? ' (Mùa vụ dài hơn 89 ngày: biểu đồ đang hiển thị 89 ngày gần nhất của vụ.)' : ''}
          </span>
        </div>
      </div>
    </div>
  );
}
