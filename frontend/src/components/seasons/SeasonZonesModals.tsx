import React, { useEffect, useState } from 'react';
import { ArrowRight, Layers, Scale } from 'lucide-react';
import { Modal } from '../ui/BaseUI';
import { farmingSeasonService } from '../../services';
import type { FarmingSeason, Zone } from '../../types';

const formatBatchStatus = (raw?: string): { label: string; className: string } => {
  const s = (raw || '').toLowerCase();
  if (s === 'inprogress' || s === 'in_progress' || s === 'active') {
    return { label: 'Đang canh tác', className: 'bg-emerald-50 text-emerald-700 border-emerald-200' };
  }
  if (s === 'completed' || s === 'harvested') {
    return { label: 'Đã thu hoạch', className: 'bg-purple-50 text-purple-700 border-purple-200' };
  }
  if (s === 'planned' || s === 'upcoming') {
    return { label: 'Dự kiến', className: 'bg-sky-50 text-sky-700 border-sky-200' };
  }
  if (s === 'cancelled') {
    return { label: 'Đã hủy', className: 'bg-slate-100 text-slate-600 border-slate-200' };
  }
  return { label: raw || '—', className: 'bg-slate-100 text-slate-700 border-slate-200' };
};

const formatKg = (kg: number) =>
  Number.isInteger(kg) ? `${kg} kg` : `${kg.toLocaleString('vi-VN', { maximumFractionDigits: 2 })} kg`;

/** Các Zone đang áp dụng một mùa vụ (mỗi Zone có một vụ trồng riêng) và nút đi tới Zone. */
export const SeasonZonesModal: React.FC<{
  season: FarmingSeason | null;
  zones?: Zone[];
  onClose: () => void;
  onOpenZone: (zoneId: string) => void;
}> = ({ season, zones, onClose, onOpenZone }) => {
  const [items, setItems] = useState<any[] | null>(null);
  useEffect(() => {
    setItems(null);
    if (!season) return;
    farmingSeasonService.getSeasonPlantingCrops(season.id).then(r => setItems(Array.isArray(r) ? r : [])).catch(() => setItems([]));
  }, [season?.id]);

  const totalYieldKg = (items ?? []).reduce((sum, b) => sum + (Number(b.actualYieldKg) || 0), 0);

  return (
    <Modal isOpen={!!season} onClose={onClose} title={`Zone áp dụng mùa vụ: ${season?.name ?? ''}`} size="lg">
      {items === null ? (
        <p className="text-sm text-slate-500">Đang tải…</p>
      ) : items.length === 0 ? (
        <p className="text-sm text-slate-600">Chưa có Zone nào áp dụng mùa vụ này.</p>
      ) : (
        <div className="space-y-3">
          <div className="flex flex-wrap items-center justify-between gap-2 px-3.5 py-2.5 rounded-xl bg-slate-50 border border-slate-200 text-xs">
            <span className="flex items-center gap-1.5 text-slate-700 font-medium">
              <Layers size={14} className="text-sky-600" />
              Tổng số Zone áp dụng: <strong className="text-slate-900">{items.length}</strong>
            </span>
            <span className="flex items-center gap-1.5 text-slate-700 font-medium">
              <Scale size={14} className="text-emerald-600" />
              Tổng sản lượng ghi nhận: <strong className="text-emerald-700">{totalYieldKg > 0 ? formatKg(totalYieldKg) : 'Chưa ghi nhận'}</strong>
            </span>
          </div>

          <div className="space-y-2">
            {items.map((b: any) => {
              const st = formatBatchStatus(b.status);
              const yieldKg = Number(b.actualYieldKg) || 0;
              return (
                <div key={b.seasonId ?? b.plantingSeasonId ?? b.id} className="flex items-center justify-between gap-3 p-3 rounded-xl border border-slate-200 text-sm">
                  <div className="space-y-1 min-w-0">
                    <div className="flex items-center gap-2 flex-wrap">
                      <strong className="text-slate-900">{b.zoneName ?? zones?.find(z => z.zoneId === b.zoneId)?.name ?? 'Zone'}</strong>
                      <span className={`text-[11px] font-semibold px-2 py-0.5 rounded-full border ${st.className}`}>
                        {st.label}
                      </span>
                      {yieldKg > 0 && (
                        <span className="text-[11px] font-semibold px-2 py-0.5 rounded-full bg-emerald-50 text-emerald-700 border border-emerald-200">
                          {formatKg(yieldKg)}
                        </span>
                      )}
                    </div>
                    <div className="text-xs text-slate-600">
                      {b.cropName}{b.varietyName ? ` (${b.varietyName})` : ''} • {b.startDate} → {b.actualEndDate || b.expectedEndDate}
                    </div>
                  </div>
                  <button type="button" onClick={() => onOpenZone(b.zoneId)} className="text-[#119653] font-bold text-xs flex items-center gap-1 hover:underline shrink-0 cursor-pointer">
                    Đến Zone <ArrowRight size={12} />
                  </button>
                </div>
              );
            })}
          </div>
        </div>
      )}
    </Modal>
  );
};
