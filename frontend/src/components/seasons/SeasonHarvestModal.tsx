import React, { useEffect, useState } from 'react';
import { Lock, Pencil, Plus, Save, Trash2, X } from 'lucide-react';
import { useAuth } from '../../app/providers/AuthContext';
import { Button, Input, Modal } from '../ui/BaseUI';
import { PaginationBar } from '../ui/PaginationBar';
import { extractApiError, seasonService, supportService } from '../../services';
import type { SeasonHarvestBatch, SeasonHarvestView } from '../../types';
import { YIELD_QUALITY_GRADES, formatHarvestDate, formatKg } from '../../utils/harvest';

interface Props {
  isOpen: boolean;
  onClose: () => void;
  zoneId: string;
  seasonId: string;
  seasonName?: string;
  startDate?: string;
  zoneName: string;
  areaM2?: number | null;
  /** Chủ trang trại: được kết thúc vụ (tổng sản lượng = tổng các đợt). */
  canCloseSeason: boolean;
  /** Gọi sau mỗi thay đổi (đợt hoặc kết thúc vụ) để màn cha cập nhật số liệu. */
  onChanged: (view: SeasonHarvestView, seasonClosed: boolean) => void;
}

const today = () => new Date().toLocaleDateString('en-CA');
const emptyForm = () => ({ harvestDate: today(), quantityKg: '', qualityGrade: '', notes: '' });

/** Sản lượng của vụ theo từng đợt thu hoạch: danh sách đợt, thêm/sửa/xóa, tổng theo phân loại và kết thúc vụ. */
export const SeasonHarvestModal: React.FC<Props> = ({ isOpen, onClose, zoneId, seasonId, seasonName, startDate, zoneName, areaM2, canCloseSeason, onChanged }) => {
  const { user, selectedFarmId } = useAuth();
  const [view, setView] = useState<SeasonHarvestView | null>(null);
  const [approvedTaskIds, setApprovedTaskIds] = useState<Set<string>>(new Set());
  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [editing, setEditing] = useState<SeasonHarvestBatch | null>(null);
  const [form, setForm] = useState(emptyForm());
  const [endDate, setEndDate] = useState(today());
  const [closeNotes, setCloseNotes] = useState('');
  const [confirmClose, setConfirmClose] = useState(false);
  const [confirmDeleteId, setConfirmDeleteId] = useState<string | null>(null);
  const [reloadTick, setReloadTick] = useState(0);
  const [batchPage, setBatchPage] = useState(1);

  useEffect(() => {
    if (!isOpen || !seasonId) return;
    let active = true;
    setLoading(true); setError(null); setEditing(null); setForm(emptyForm()); setEndDate(today()); setCloseNotes(''); setConfirmClose(false); setConfirmDeleteId(null); setBatchPage(1);
    const farmId = (user as any)?.farmId || selectedFarmId;
    const userId = (user as any)?.userId || (user as any)?.id;
    const tasksPromise = !canCloseSeason && farmId
      ? supportService.getTasks(farmId).catch(() => [])
      : Promise.resolve([]);
    Promise.all([seasonService.getHarvests(zoneId, seasonId), tasksPromise])
      .then(([data, tasks]) => {
        if (!active) return;
        setView(data);
        const approved = new Set<string>();
        if (Array.isArray(tasks)) {
          for (const t of tasks as any[]) {
            const tid = t?.id || t?.taskId;
            if (!tid) continue;
            const status = String(t?.status ?? '').toLowerCase();
            const myApproved = Array.isArray(t?.assignments) && t.assignments.some(
              (a: any) => (!userId || a?.farmerId === userId) && String(a?.status ?? '').toLowerCase() === 'approved',
            );
            if (status === 'approved' || myApproved) approved.add(tid);
          }
        }
        setApprovedTaskIds(approved);
      })
      .catch(err => { if (active) setError(`Không tải được các đợt thu hoạch: ${extractApiError(err)}`); })
      .finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, [isOpen, zoneId, seasonId, reloadTick, canCloseSeason, selectedFarmId, user]);

  const apply = (next: SeasonHarvestView, closed = false) => { setView(next); onChanged(next, closed); };

  const startEdit = (b: SeasonHarvestBatch) => {
    setError(null);
    setEditing(b);
    setForm({ harvestDate: b.harvestDate, quantityKg: String(b.quantityKg), qualityGrade: b.qualityGrade || '', notes: b.notes || '' });
  };

  const save = async () => {
    const kg = parseFloat(form.quantityKg);
    if (!form.harvestDate || !Number.isFinite(kg) || kg < 0.01 || kg > 999999999) {
      setError('Nhập ngày thu hoạch và số kg từ 0,01 đến 999.999.999 kg.');
      return;
    }
    if (form.harvestDate > today()) {
      setError('Ngày thu hoạch không được ở tương lai.');
      return;
    }
    if (startDate && form.harvestDate < startDate) {
      setError('Ngày thu hoạch không được trước ngày bắt đầu vụ.');
      return;
    }
    const body = { harvestDate: form.harvestDate, quantityKg: kg, qualityGrade: form.qualityGrade || undefined, notes: form.notes.trim() || undefined };
    setBusy(true); setError(null);
    try {
      apply(editing ? await seasonService.updateHarvest(zoneId, seasonId, editing.batchId, body) : await seasonService.addHarvest(zoneId, seasonId, body));
      setEditing(null); setForm(emptyForm());
    } catch (err) { setError(`Chưa lưu được đợt thu hoạch: ${extractApiError(err)}`); }
    finally { setBusy(false); }
  };

  const remove = async (b: SeasonHarvestBatch) => {
    setBusy(true); setError(null);
    try {
      apply(await seasonService.deleteHarvest(zoneId, seasonId, b.batchId));
      setConfirmDeleteId(null);
      if (editing?.batchId === b.batchId) { setEditing(null); setForm(emptyForm()); }
    } catch (err) { setError(`Chưa xóa được đợt: ${extractApiError(err)}`); }
    finally { setBusy(false); }
  };

  const closeSeason = async () => {
    if (!endDate) { setError('Hãy chọn ngày kết thúc thực tế.'); return; }
    if (endDate > today()) { setError('Ngày kết thúc thực tế không được ở tương lai.'); return; }
    if (startDate && endDate < startDate) { setError('Ngày kết thúc thực tế không được trước ngày bắt đầu vụ.'); return; }
    setBusy(true); setError(null);
    try {
      await seasonService.closeSeason(zoneId, seasonId, {
        actualEndDate: endDate,
        actualYieldKg: view?.totalKg ?? undefined,
        notes: closeNotes.trim() || undefined,
      });
      apply(await seasonService.getHarvests(zoneId, seasonId), true);
      setConfirmClose(false);
      setCloseNotes('');
    } catch (err) { setError(`Chưa kết thúc được vụ: ${extractApiError(err)}`); }
    finally { setBusy(false); }
  };

  const total = view?.totalKg ?? null;
  const running = view?.seasonStatus === 'InProgress';
  const field = 'w-full bg-white border border-slate-300 rounded-lg p-2.5 text-slate-900 focus:outline-none focus:border-[#119653] text-xs';

  return (
    <Modal isOpen={isOpen} onClose={() => { if (!busy) onClose(); }} canClose={!busy} title={`Sản lượng thu hoạch · ${seasonName || zoneName}`} size="lg">
      <div className="space-y-4 text-xs" aria-busy={loading || busy}>
        {seasonName && <div className="text-slate-600 font-medium">{zoneName}</div>}
        {error && (
          <div role="alert" className="flex flex-wrap items-center justify-between gap-2 p-2.5 rounded-lg bg-rose-50 border border-rose-200 text-rose-700">
            <span>{error}</span>
            {!view && (
              <Button type="button" variant="outline" size="sm" onClick={() => setReloadTick(t => t + 1)}>
                Thử lại
              </Button>
            )}
          </div>
        )}
        {loading && !view ? (
          <div role="status" className="flex items-center gap-2 text-slate-500 py-2">
            <span className="h-4 w-4 rounded-full border-2 border-emerald-600 border-t-transparent animate-spin" aria-hidden="true" />
            <span>Đang tải các đợt thu hoạch...</span>
          </div>
        ) : view && (
          <div className={`space-y-4 transition-opacity ${loading ? 'opacity-60 pointer-events-none' : ''}`}>
            <div className="grid grid-cols-1 sm:grid-cols-3 gap-2">
              <div className="p-3 rounded-xl bg-emerald-50 border border-emerald-200">
                <div className="text-slate-500">Tổng sản lượng</div>
                <div className="text-lg font-bold text-emerald-800 tabular-nums">{formatKg(total)}</div>
                {total != null && <div className="text-slate-500 tabular-nums">≈ {(total / 1000).toFixed(2)} tấn</div>}
              </div>
              <div className="p-3 rounded-xl bg-slate-50 border border-slate-200">
                <div className="text-slate-500">Số đợt</div>
                <div className="text-lg font-bold text-slate-800 tabular-nums">{view.batchCount}</div>
              </div>
              <div className="p-3 rounded-xl bg-slate-50 border border-slate-200">
                <div className="text-slate-500">Năng suất</div>
                <div className="text-lg font-bold text-slate-800 tabular-nums">{total != null && areaM2 ? `${(total / Number(areaM2)).toFixed(2)} kg/m²` : '—'}</div>
              </div>
            </div>

            {view.byQuality.length > 0 && (
              <div>
                <div className="font-bold text-slate-700 mb-1">Theo phân loại chất lượng</div>
                <div className="flex flex-wrap gap-1.5">
                  {view.byQuality.map(q => (
                    <span key={q.qualityGrade || '-'} className="px-2 py-1 rounded-full bg-slate-100 text-slate-700 tabular-nums">
                      {q.qualityGrade || 'Chưa phân loại'}: <strong>{formatKg(q.quantityKg)}</strong> ({q.batchCount} đợt)
                    </span>
                  ))}
                </div>
              </div>
            )}

            <div>
              <div className="font-bold text-slate-700 mb-1">Các đợt thu hoạch</div>
              {view.batches.length === 0 ? <div className="text-slate-500">Chưa có đợt thu hoạch nào.</div> : (() => {
                const batchPageSize = 8;
                const totalBatchPages = Math.max(1, Math.ceil(view.batches.length / batchPageSize));
                const safeBatchPage = Math.min(batchPage, totalBatchPages);
                const pagedBatches = view.batches.slice((safeBatchPage - 1) * batchPageSize, safeBatchPage * batchPageSize);
                return (
                  <div className="space-y-2">
                    <div className="border border-slate-200 rounded-xl divide-y divide-slate-100">
                      {pagedBatches.map(b => (
                    <div key={b.batchId} className={`p-2.5 space-y-2 ${editing?.batchId === b.batchId ? 'bg-amber-50' : ''}`}>
                      <div className="flex items-start gap-2">
                        <div className="flex-1 min-w-0">
                          <div className="font-semibold text-slate-800 tabular-nums">{formatHarvestDate(b.harvestDate)} · {formatKg(b.quantityKg)}</div>
                          <div className="text-slate-500">
                            {b.qualityGrade || 'Chưa phân loại'}{b.recordedByName ? ` · Ghi bởi ${b.recordedByName}` : ''}
                            {b.farmTaskTitle ? ` · Từ công việc “${b.farmTaskTitle}”` : ''}
                          </div>
                          {b.notes && <div className="text-slate-600 whitespace-pre-line">{b.notes}</div>}
                        </div>
                        {(() => {
                          const lockedByApproval = !canCloseSeason && Boolean(b.farmTaskId && approvedTaskIds.has(b.farmTaskId));
                          if (lockedByApproval) {
                            return (
                              <span
                                title="Đợt thu hoạch từ công việc đã được chủ trang trại duyệt"
                                className="inline-flex items-center gap-1 px-2 py-1 rounded-full bg-emerald-50 border border-emerald-200 text-[11px] font-semibold text-emerald-700 shrink-0"
                              >
                                <Lock size={11} aria-hidden="true" /> Đã duyệt
                              </span>
                            );
                          }
                          if (!b.canEdit) return null;
                          return (
                            <div className="flex gap-1 shrink-0">
                              <button type="button" title="Sửa đợt" aria-label={`Sửa đợt thu hoạch ${formatHarvestDate(b.harvestDate)}`} disabled={busy} onClick={() => { setConfirmDeleteId(null); startEdit(b); }} className="p-2 rounded-lg hover:bg-slate-100 text-slate-600 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-emerald-600"><Pencil size={14} aria-hidden="true" /></button>
                              <button type="button" title="Xóa đợt" aria-label={`Xóa đợt thu hoạch ${formatHarvestDate(b.harvestDate)}`} disabled={busy} onClick={() => setConfirmDeleteId(b.batchId)} className="p-2 rounded-lg hover:bg-rose-50 text-rose-600 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-rose-500"><Trash2 size={14} aria-hidden="true" /></button>
                            </div>
                          );
                        })()}
                      </div>
                      {confirmDeleteId === b.batchId && (
                        <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg bg-rose-50 border border-rose-200 px-2.5 py-2">
                          <span className="text-rose-800">Xóa đợt {formatHarvestDate(b.harvestDate)} ({formatKg(b.quantityKg)})? Tổng sản lượng sẽ được tính lại.</span>
                          <div className="flex gap-1.5">
                            <Button type="button" size="sm" variant="outline" disabled={busy} onClick={() => setConfirmDeleteId(null)}>Hủy</Button>
                            <Button type="button" size="sm" variant="danger" disabled={busy} onClick={() => remove(b)}>{busy ? 'Đang xóa...' : 'Xác nhận xóa'}</Button>
                          </div>
                        </div>
                      )}
                    </div>
                      ))}
                    </div>
                    <PaginationBar
                      page={safeBatchPage}
                      pageSize={batchPageSize}
                      totalItems={view.batches.length}
                      onPageChange={setBatchPage}
                      itemLabel="đợt thu hoạch"
                    />
                  </div>
                );
              })()}
            </div>

            {view.canAdd ? (
              <div className="p-3 rounded-xl border border-slate-200 space-y-2">
                <div className="font-bold text-slate-700">{editing ? `Sửa đợt ${formatHarvestDate(editing.harvestDate)}` : 'Thêm đợt thu hoạch'}</div>
                <div className="grid grid-cols-1 sm:grid-cols-2 gap-2">
                  <div>
                    <label htmlFor="harvest-date-input" className="block text-slate-600 mb-1">Ngày thu hoạch *</label>
                    <Input id="harvest-date-input" type="date" min={startDate} max={today()} value={form.harvestDate} onChange={e => { setError(null); setForm({ ...form, harvestDate: e.target.value }); }} />
                  </div>
                  <div>
                    <label htmlFor="harvest-kg-input" className="block text-slate-600 mb-1">Số kg *</label>
                    <Input id="harvest-kg-input" type="number" min="0.01" step="0.01" value={form.quantityKg} placeholder="VD: 120" onChange={e => { setError(null); setForm({ ...form, quantityKg: e.target.value }); }} />
                  </div>
                </div>
                <div>
                  <label htmlFor="harvest-grade-select" className="block text-slate-600 mb-1">Phân loại chất lượng</label>
                  <select id="harvest-grade-select" className={`${field} cursor-pointer`} value={form.qualityGrade} onChange={e => setForm({ ...form, qualityGrade: e.target.value })}>
                    <option value="">Chưa phân loại</option>
                    {YIELD_QUALITY_GRADES.map(g => <option key={g} value={g}>{g}</option>)}
                    {form.qualityGrade && !YIELD_QUALITY_GRADES.includes(form.qualityGrade) && <option value={form.qualityGrade}>{form.qualityGrade}</option>}
                  </select>
                </div>
                <div>
                  <label htmlFor="harvest-notes-input" className="block text-slate-600 mb-1">Ghi chú</label>
                  <textarea id="harvest-notes-input" rows={2} className={`${field} resize-none`} value={form.notes} placeholder="Luống, độ ngọt, đối tác thu mua..." onChange={e => setForm({ ...form, notes: e.target.value })} />
                </div>
                <div className="flex justify-end gap-2">
                  {editing && <Button variant="outline" disabled={busy} onClick={() => { setError(null); setEditing(null); setForm(emptyForm()); }}><X size={14} className="mr-1" aria-hidden="true" />Hủy sửa</Button>}
                  <Button disabled={busy} onClick={save} className="bg-emerald-600 hover:bg-emerald-700 text-white font-bold">
                    {editing ? <Save size={14} className="mr-1" aria-hidden="true" /> : <Plus size={14} className="mr-1" aria-hidden="true" />}
                    {busy ? 'Đang lưu...' : editing ? 'Lưu đợt' : 'Thêm đợt'}
                  </Button>
                </div>
              </div>
            ) : (
              <div className="p-2.5 rounded-lg bg-slate-50 border border-slate-200 text-slate-600">
                {view.seasonStatus === 'Completed' ? 'Vụ đã kết thúc: chỉ chủ trang trại được sửa sản lượng.' : 'Vụ này không ghi sản lượng (vụ dự kiến hoặc đã hủy).'}
              </div>
            )}

            {canCloseSeason && running && (
              <div className="p-3 rounded-xl bg-slate-50 border border-slate-200 space-y-2">
                {!confirmClose ? (
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <div>
                      <div className="font-bold text-slate-800">Kết thúc vụ</div>
                      <div className="text-slate-500">Chốt tổng sản lượng {formatKg(total ?? 0)}, lưu trữ lịch tưới của vụ và đóng vụ (không thể mở lại). Lưu ý hoàn tất các công việc đang mở của vụ trước khi đóng.</div>
                    </div>
                    <Button variant="outline" disabled={busy} onClick={() => setConfirmClose(true)}>Kết thúc vụ...</Button>
                  </div>
                ) : (
                  <div className="space-y-2">
                    <div className="p-2 rounded-lg bg-amber-50 border border-amber-200 text-amber-800">
                      Vụ đã kết thúc không thể mở lại; lịch tưới gắn vụ sẽ được lưu trữ và cảnh báo đang mở sẽ tự đóng. Nếu vụ còn công việc chưa hoàn thành, hệ thống sẽ yêu cầu xử lý trước.
                    </div>
                    <label htmlFor="harvest-close-date-input" className="block text-slate-600">Ngày kết thúc vụ</label>
                    <Input id="harvest-close-date-input" type="date" min={startDate} max={today()} value={endDate} onChange={e => setEndDate(e.target.value)} />
                    <label htmlFor="harvest-close-notes-input" className="block text-slate-600">Ghi chú kết thúc vụ (tùy chọn)</label>
                    <textarea id="harvest-close-notes-input" rows={2} className={`${field} resize-none`} value={closeNotes} placeholder="Tóm tắt chất lượng vụ, lý do đóng vụ..." onChange={e => setCloseNotes(e.target.value)} />
                    <div className="flex justify-end gap-2">
                      <Button variant="outline" disabled={busy} onClick={() => setConfirmClose(false)}>Quay lại</Button>
                      <Button disabled={busy} onClick={closeSeason} className="bg-rose-600 hover:bg-rose-700 text-white font-bold">{busy ? 'Đang kết thúc...' : 'Xác nhận kết thúc vụ'}</Button>
                    </div>
                  </div>
                )}
              </div>
            )}
          </div>
        )}
      </div>
    </Modal>
  );
};
