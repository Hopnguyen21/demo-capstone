import { useEffect, useState } from 'react';
import { AlertCircle, CheckCircle2, Package, Sprout } from 'lucide-react';
import { extractApiError, supportService } from '../../services';
import type { FarmTaskDetail } from '../../types';
import { Button, Input, Modal } from '../ui/BaseUI';

interface StockItem {
  id: string;
  name: string;
  quantityOnHand: number;
  unit: string;
}

export function IssueTaskMaterialModal({ farmId, task, onClose, onIssued }: {
  farmId: string;
  task: FarmTaskDetail;
  onClose: () => void;
  onIssued?: () => void;
}) {
  const [items, setItems] = useState<StockItem[]>();
  const [itemId, setItemId] = useState('');
  const [quantity, setQuantity] = useState('');
  const [error, setError] = useState('');
  const [saving, setSaving] = useState(false);
  const [issued, setIssued] = useState(false);
  const [reloadTick, setReloadTick] = useState(0);
  const item = items?.find(stock => stock.id === itemId);

  useEffect(() => {
    let active = true;
    setError('');
    supportService.getInventory(farmId).then((stock: StockItem[]) => {
      if (active) setItems(stock.filter(entry => entry.quantityOnHand > 0));
    }).catch(err => { if (active) setError(extractApiError(err)); });
    return () => { active = false; };
  }, [farmId, reloadTick]);

  return (
    <Modal isOpen title={`Xuất vật tư · ${task.title}`} canClose={!saving} onClose={() => { if (!saving) onClose(); }}>
      <form className="space-y-3" onSubmit={async event => {
        event.preventDefault();
        if (!item || saving || issued) return;
        const qty = Number(quantity);
        if (!Number.isFinite(qty) || qty <= 0) {
          setError('Số lượng xuất phải lớn hơn 0.');
          return;
        }
        if (qty > item.quantityOnHand) {
          setError(`Số lượng xuất vượt tồn kho hiện tại (${item.quantityOnHand} ${item.unit}).`);
          return;
        }
        setSaving(true);
        setError('');
        try {
          await supportService.issueTaskMaterial(farmId, {
            inventoryItemId: item.id, zoneId: task.zoneId, taskId: task.id, quantity: qty,
          });
          setIssued(true);
          window.dispatchEvent(new Event('notification-refresh'));
          onIssued?.();
        } catch (err) {
          setError(extractApiError(err));
        } finally {
          setSaving(false);
        }
      }}>
        {error && (
          <div role="alert" className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-rose-200 bg-rose-50 px-3 py-2 text-xs text-rose-800">
            <div className="flex items-start gap-2">
              <AlertCircle size={15} className="shrink-0 mt-0.5 text-rose-600" aria-hidden="true" />
              <span>{error}</span>
            </div>
            {!items && (
              <Button type="button" variant="outline" size="sm" onClick={() => setReloadTick(t => t + 1)}>
                Thử lại
              </Button>
            )}
          </div>
        )}
        <div className="flex items-center gap-1.5 text-xs font-semibold text-emerald-800 bg-emerald-50 border border-emerald-200 rounded-xl px-3 py-2">
          <Sprout size={14} className="shrink-0 text-emerald-700" aria-hidden="true" />
          <span>Mùa vụ: {task.plantingSeasonName ?? 'Việc chung của Zone'}</span>
        </div>
        {issued ? (
          <div role="status" className="flex items-center gap-2 rounded-xl border border-emerald-200 bg-emerald-50 px-3 py-2.5 text-sm font-medium text-emerald-800">
            <CheckCircle2 size={16} className="shrink-0 text-emerald-600" aria-hidden="true" />
            <span>Đã xuất vật tư và ghi vào nhật ký vụ trồng.</span>
          </div>
        ) : (
          <>
            {!items && !error && <p role="status">Đang tải vật tư…</p>}
            {items?.length === 0 && <p className="text-sm text-slate-600">Kho hiện không còn vật tư để xuất.</p>}
            {!!items?.length && <>
              <label className="block text-sm">Vật tư
                <select required disabled={saving} value={itemId} onChange={event => { setItemId(event.target.value); setQuantity(''); setError(''); }} className="mt-1 block w-full rounded-lg border border-slate-200 p-2">
                  <option value="">Chọn vật tư</option>
                  {items.map(stock => <option key={stock.id} value={stock.id}>{stock.name} ({stock.quantityOnHand} {stock.unit})</option>)}
                </select>
              </label>
              <label className="block text-sm font-medium text-slate-700">
                <span className="flex items-center justify-between gap-2 mb-1">
                  <span>{item ? `Số lượng (${item.unit})` : 'Số lượng'}</span>
                  {item && (
                    <span className="inline-flex items-center gap-1 text-xs font-semibold text-slate-600 tabular-nums">
                      <Package size={12} aria-hidden="true" /> Tồn kho: {item.quantityOnHand.toLocaleString('vi-VN')} {item.unit}
                    </span>
                  )}
                </span>
                <Input required type="number" min="0.001" step="0.001" max={item?.quantityOnHand}
                  disabled={!item || saving} value={quantity} onChange={event => { setQuantity(event.target.value); setError(''); }} />
              </label>
            </>}
          </>
        )}
        <div className="flex justify-end gap-2">
          <Button type="button" variant="outline" disabled={saving} onClick={onClose}>{issued ? 'Đóng' : 'Hủy'}</Button>
          {!issued && <Button type="submit" disabled={!item || !quantity || saving}>{saving ? 'Đang xuất…' : 'Xác nhận xuất'}</Button>}
        </div>
      </form>
    </Modal>
  );
}
