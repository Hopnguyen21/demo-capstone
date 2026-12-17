import React from 'react';
import { useBusinessParameters } from '../../services/businessParameters';
import { ShieldCheck, Zap, CloudRain, Clock, AlertTriangle, AlertOctagon, RotateCw } from 'lucide-react';
import { Button } from '../ui/BaseUI';

interface SafetyInterlockRulesCardProps {
  onEmergencyStopAll?: () => void;
  onResumeOperations?: () => void;
  isEmergencyStopActive?: boolean;
}

export const SafetyInterlockRulesCard: React.FC<SafetyInterlockRulesCardProps> = ({
  onEmergencyStopAll,
  onResumeOperations,
  isEmergencyStopActive = false
}) => {
  const rainPct = useBusinessParameters().rainGuardThresholdPercent;
  return (
    <div className="bg-white border border-slate-200 rounded-2xl shadow-xs p-6 space-y-6">
      <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-4 pb-4 border-b border-slate-100">
        <div>
          <div className="flex items-center gap-2">
            <ShieldCheck className="text-emerald-600" size={20} />
            <h3 className="text-base font-bold text-slate-900">
              Quy tắc An toàn &amp; Khóa liên động Phần cứng
            </h3>
          </div>
          <p className="text-xs text-slate-600 mt-1">
            {isEmergencyStopActive ? 'Đang khóa vận hành khẩn cấp. Kiểm tra tình trạng thiết bị rồi cho phép hoạt động lại.' : 'Các liên động được kiểm tra ở máy chủ; khi xác suất mưa đạt ngưỡng sẽ gửi thông báo cảnh báo (không chặn tưới).'}
          </p>
        </div>

        {/* Emergency Stop All Button (BR-CANCEL-01) */}
        <div>
          {isEmergencyStopActive ? (
            <Button variant="outline" size="md" className="font-bold shadow-md" onClick={onResumeOperations}>
              <RotateCw size={16} className="mr-1.5" /> CHO PHÉP VẬN HÀNH LẠI
            </Button>
          ) : (
            <Button variant="danger" size="md" className="font-bold shadow-md" onClick={onEmergencyStopAll}>
              <AlertOctagon size={16} className="mr-1.5" aria-hidden="true" /> DỪNG KHẨN CẤP TOÀN BỘ
            </Button>
          )}
        </div>
      </div>

      {/* Rules Grid */}
      <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-4 gap-4">
        {/* Khóa liên động Công suất */}
        <div className="p-4 bg-slate-50 border border-slate-200 rounded-xl space-y-2">
          <div className="flex items-center justify-between">
            <span className="text-[10px] font-mono font-bold px-2 py-0.5 bg-amber-100 text-amber-900 rounded border border-amber-200">
              BẢO VỆ CÔNG SUẤT
            </span>
            <span className="w-2 h-2 rounded-full bg-emerald-500" />
          </div>
          <h4 className="text-xs font-bold text-slate-900 flex items-center gap-1.5">
            <Zap size={14} className="text-amber-600" /> Khóa liên động Công suất
          </h4>
          <p className="text-[11px] text-slate-600 leading-relaxed">
            Cấm kích hoạt đồng thời &ge; 2 bơm công suất lớn (&ge; 500W) trong cùng farm để tránh quá tải lưới điện.
          </p>
        </div>

        {/* Tự ngắt Failsafe */}
        <div className="p-4 bg-slate-50 border border-slate-200 rounded-xl space-y-2">
          <div className="flex items-center justify-between">
            <span className="text-[10px] font-mono font-bold px-2 py-0.5 bg-emerald-100 text-emerald-900 rounded border border-emerald-200">
              TỰ NGẮT AN TOÀN
            </span>
            <span className="w-2 h-2 rounded-full bg-emerald-500" />
          </div>
          <h4 className="text-xs font-bold text-slate-900 flex items-center gap-1.5">
            <Clock size={14} className="text-emerald-600" aria-hidden="true" /> Hẹn giờ tự ngắt phần cứng
          </h4>
          <p className="text-[11px] text-slate-600 leading-relaxed">
            Timer phần cứng bắt buộc tối đa 30 phút/lần. Tự ngắt rơ-le an toàn ngay cả khi mất kết nối Internet.
          </p>
        </div>

        {/* Thích ứng thời tiết */}
        <div className="p-4 bg-slate-50 border border-slate-200 rounded-xl space-y-2">
          <div className="flex items-center justify-between">
            <span className="text-[10px] font-mono font-bold px-2 py-0.5 bg-sky-100 text-sky-900 rounded border border-sky-200">
              THÍCH ỨNG THỜI TIẾT
            </span>
            <span className="w-2 h-2 rounded-full bg-sky-500" />
          </div>
          <h4 className="text-xs font-bold text-slate-900 flex items-center gap-1.5">
            <CloudRain size={14} className="text-sky-600" /> Cảnh báo mưa khi tưới
          </h4>
          <p className="text-[11px] text-slate-600 leading-relaxed">
            Gửi thông báo cảnh báo cho chủ trang trại và nông dân nếu dự báo xác suất mưa &ge; {rainPct}% khi bật bơm tưới (không chặn lệnh tưới).
          </p>
        </div>

        {/* Ưu tiên điều khiển */}
        <div className="p-4 bg-slate-50 border border-slate-200 rounded-xl space-y-2">
          <div className="flex items-center justify-between">
            <span className="text-[10px] font-mono font-bold px-2 py-0.5 bg-purple-100 text-purple-900 rounded border border-purple-200">
              ƯU TIÊN ĐIỀU KHIỂN
            </span>
            <span className="w-2 h-2 rounded-full bg-purple-500" />
          </div>
          <h4 className="text-xs font-bold text-slate-900 flex items-center gap-1.5">
            <AlertTriangle size={14} className="text-purple-600" /> Ưu tiên Lệnh Thủ công
          </h4>
          <p className="text-[11px] text-slate-600 leading-relaxed">
            Tắt dừng thiết bị đã chọn và tạm giữ tự động 15 phút. Để tiếp quản lượt đang chạy, chọn Dừng lượt hiện tại và tưới thủ công. Mọi lệnh bật đều phải qua kiểm tra an toàn.
          </p>
        </div>
      </div>
    </div>
  );
};
