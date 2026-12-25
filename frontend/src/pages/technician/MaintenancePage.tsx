import { PageHeader, pageTitleClassName } from "../../components/ui/PageHeader";
import React, { useState, useEffect } from 'react';
import { ServiceRequest } from '../../types';
import { supportService } from '../../services';
import { extractApiError } from '../../services/api';
import { ZoneNodeMapperModal } from '../../components/control/ZoneNodeMapperModal';
import { FieldSurveyReportModal } from '../../components/reports/FieldSurveyReportModal';
import { StatusBadge, Button, Modal } from '../../components/ui/BaseUI';
import {
  Wrench, CheckCircle2, AlertTriangle, MapPin, Building2, FileText,
  Play, Stethoscope, ClipboardCheck, Lock, RefreshCw, Check, ClipboardList
} from 'lucide-react';

const MAINTENANCE_STEPS = [
  { key: 'ASSIGNED', label: 'Tiếp nhận' },
  { key: 'IN_PROGRESS', label: 'Chẩn đoán' },
  { key: 'DIAGNOSED', label: 'Sửa chữa' },
  { key: 'WORK_COMPLETED', label: 'Đóng phiếu' },
] as const;

const FAILURE_CODE_LABELS: Record<string, string> = {
  SENSOR_OFFLINE: 'Cảm biến mất kết nối',
  SENSOR_INACCURATE: 'Cảm biến đo sai',
  ACTUATOR_FAULT: 'Thiết bị chấp hành lỗi',
  GATEWAY_OFFLINE: 'Bộ trung tâm mất kết nối',
  POWER_ISSUE: 'Sự cố nguồn điện',
  REPLACEMENT: 'Bảo trì thiết bị',
  MAINTENANCE: 'Bảo trì định kỳ',
  MAINTENANCE_PREVENTIVE: 'Bảo trì định kỳ',
  OTHER: 'Sự cố khác',
};

const RESOLUTION_LABELS: Record<string, string> = {
  Maintenance: 'Bảo trì',
  Repair: 'Sửa chữa',
  Replacement: 'Sửa chữa',
};

const STATUS_LABELS: Record<string, string> = {
  OPEN: 'Mới tạo',
  ASSIGNED: 'Chờ nhận việc',
  IN_PROGRESS: 'Đang xử lý',
  DIAGNOSED: 'Đã chẩn đoán',
  WORK_COMPLETED: 'Đã sửa xong',
  VERIFIED: 'Đã kiểm tra kết nối',
  RESOLVED: 'Đã giải quyết',
  CLOSED: 'Đã đóng',
  CANCELLED: 'Đã hủy',
};

function getStepIndex(status: string): number {
  switch (status) {
    case 'ASSIGNED': return 0;
    case 'IN_PROGRESS': return 1;
    case 'DIAGNOSED': return 2;
    case 'WORK_COMPLETED':
    case 'VERIFIED':
      return 3;
    case 'CLOSED':
    case 'RESOLVED':
      return 4;
    default:
      return -1;
  }
}

export const MaintenancePage: React.FC = () => {
  const [requests, setRequests] = useState<ServiceRequest[]>([]);
  const [loading, setLoading] = useState(true);
  const [busyId, setBusyId] = useState<string | null>(null);
  const [selectedRequestForMapper, setSelectedRequestForMapper] = useState<ServiceRequest | null>(null);
  const [selectedRequestForSurvey, setSelectedRequestForSurvey] = useState<ServiceRequest | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [errorMsg, setErrorMsg] = useState<string | null>(null);

  // Modals for maintenance workflow steps
  const [diagnoseReq, setDiagnoseReq] = useState<ServiceRequest | null>(null);
  const [diagForm, setDiagForm] = useState<{
    inspectionNotes: string;
    diagnosis: string;
    resolutionAction: 'Maintenance' | 'Repair';
  }>({ inspectionNotes: '', diagnosis: '', resolutionAction: 'Repair' });

  const [workReq, setWorkReq] = useState<ServiceRequest | null>(null);
  const [workPerformed, setWorkPerformed] = useState('');
  const [closeReq, setCloseReq] = useState<ServiceRequest | null>(null);

  const showSuccess = (msg: string) => {
    setSuccessMsg(msg);
    setTimeout(() => setSuccessMsg(null), 4500);
  };

  const loadRequests = async () => {
    setLoading(true);
    try {
      const data = await supportService.getServiceRequests();
      const list = Array.isArray(data) ? data : [];
      setRequests(list);
    } catch (err) {
      console.error('Failed to load requests:', err);
      setErrorMsg(`Không tải được danh sách yêu cầu bảo trì: ${extractApiError(err)}`);
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    loadRequests();
  }, []);

  const [statusFilter, setStatusFilter] = useState<string>('ALL');

  const maintenanceRequests = requests.filter(r =>
    r.requestType === 'MAINTENANCE' || r.requestType === 'REPAIR' || r.requestType === 'REPLACEMENT'
  );

  const displayedRequests = maintenanceRequests.filter(r => {
    if (statusFilter === 'ALL') return true;
    if (statusFilter === 'ASSIGNED') return r.status === 'ASSIGNED' || r.status === 'OPEN';
    if (statusFilter === 'IN_PROGRESS') return ['IN_PROGRESS', 'DIAGNOSED'].includes(r.status);
    if (statusFilter === 'VERIFIED') return r.status === 'WORK_COMPLETED' || r.status === 'VERIFIED';
    if (statusFilter === 'COMPLETED') return r.status === 'RESOLVED' || r.status === 'CLOSED';
    return r.status === statusFilter;
  });

  const handleAccept = async (req: ServiceRequest) => {
    setErrorMsg(null);
    setBusyId(req.serviceRequestId);
    try {
      await supportService.acceptServiceRequest(req.serviceRequestId);
      await loadRequests();
      showSuccess(`Đã nhận việc bảo trì [${req.title}]. Bạn có thể tiến hành chẩn đoán.`);
    } catch (err) {
      setErrorMsg(`Không thể nhận việc: ${extractApiError(err)}`);
    } finally {
      setBusyId(null);
    }
  };

  const handleSubmitDiagnosis = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!diagnoseReq) return;
    if (!diagForm.inspectionNotes.trim() || !diagForm.diagnosis.trim()) {
      setErrorMsg('Vui lòng nhập đầy đủ Ghi chú kiểm tra và Kết luận chẩn đoán.');
      return;
    }
    setErrorMsg(null);
    setBusyId(diagnoseReq.serviceRequestId);
    try {
      await supportService.diagnoseServiceRequest(diagnoseReq.serviceRequestId, {
        inspectionNotes: diagForm.inspectionNotes.trim(),
        diagnosis: diagForm.diagnosis.trim(),
        resolutionAction: diagForm.resolutionAction,
      });
      setDiagnoseReq(null);
      setDiagForm({ inspectionNotes: '', diagnosis: '', resolutionAction: 'Repair' });
      await loadRequests();
      showSuccess('Đã ghi nhận chẩn đoán. Bước tiếp theo: Ghi kết quả sửa chữa.');
    } catch (err) {
      setErrorMsg(`Không thể lưu chẩn đoán: ${extractApiError(err)}`);
    } finally {
      setBusyId(null);
    }
  };

  const handleSubmitWork = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!workReq) return;
    if (!workPerformed.trim()) {
      setErrorMsg('Vui lòng mô tả công việc sửa chữa / bảo trì đã thực hiện.');
      return;
    }
    setErrorMsg(null);
    setBusyId(workReq.serviceRequestId);
    try {
      await supportService.recordServiceWork(workReq.serviceRequestId, workPerformed.trim());
      setWorkReq(null);
      setWorkPerformed('');
      await loadRequests();
      showSuccess('Đã ghi nhận kết quả sửa chữa. Phiếu đã sẵn sàng để Đóng yêu cầu.');
    } catch (err) {
      setErrorMsg(`Không thể ghi nhận công việc: ${extractApiError(err)}`);
    } finally {
      setBusyId(null);
    }
  };

  const handleCloseRequest = async (req: ServiceRequest) => {
    if (req.status !== 'WORK_COMPLETED' && req.status !== 'VERIFIED') {
      setErrorMsg('Cần ghi nhận kết quả sửa chữa trước khi đóng phiếu bảo trì.');
      return;
    }
    setErrorMsg(null);
    setBusyId(req.serviceRequestId);
    try {
      if (req.status === 'WORK_COMPLETED') {
        await supportService.recordConnectionTest(req.serviceRequestId, {
          succeeded: true,
          observedAtUtc: new Date().toISOString(),
        });
      }
      await supportService.completeByTechnician(req.serviceRequestId);
      setCloseReq(null);
      await loadRequests();
      showSuccess(`Đã đóng phiếu bảo trì [${req.title}], khôi phục thiết bị Online và gửi thông báo cho Chủ trang trại!`);
    } catch (err) {
      setErrorMsg(`Không thể đóng yêu cầu: ${extractApiError(err)}`);
    } finally {
      setBusyId(null);
    }
  };

  const handleSaveMapping = async (requestId: string, mappedNodes: any[], mappedCount: number) => {
    setErrorMsg(null);
    try {
      const req = requests.find(r => r.serviceRequestId === requestId);
      const zoneId = req?.zoneId;
      if (!zoneId) throw new Error('Yêu cầu bảo trì chưa gắn Zone thật.');
      await supportService.updateMappedNodes(zoneId, mappedNodes, requestId);
      await loadRequests();
      showSuccess(`Đã cập nhật sơ đồ GIS và lưu vị trí ${mappedCount} Nodes cho Phân khu Bảo trì!`);
    } catch (err) {
      console.error('Failed to update mapped nodes in maintenance:', err);
      setErrorMsg(`Lỗi lưu sơ đồ GIS: ${extractApiError(err)}`);
    }
  };

  const countAssigned = maintenanceRequests.filter(r => r.status === 'ASSIGNED' || r.status === 'OPEN').length;
  const countInProgress = maintenanceRequests.filter(r => ['IN_PROGRESS', 'DIAGNOSED'].includes(r.status)).length;
  const countVerified = maintenanceRequests.filter(r => r.status === 'WORK_COMPLETED' || r.status === 'VERIFIED').length;
  const countCompleted = maintenanceRequests.filter(r => r.status === 'RESOLVED' || r.status === 'CLOSED').length;

  return (
    <div className="space-y-6 max-w-7xl mx-auto pb-10">
      {/* Header Banner */}
      <PageHeader>
        <div>
          <h1 className={pageTitleClassName}>
            Yêu cầu bảo trì
          </h1>
          <p className="text-xs text-slate-600 mt-1">
            Quy trình bảo trì &amp; sửa chữa: Nhận việc ➔ Ghi chẩn đoán ➔ Ghi kết quả sửa chữa ➔ Đóng yêu cầu.
          </p>
        </div>
        <Button
          onClick={loadRequests}
          disabled={loading}
          className="bg-white hover:bg-slate-50 text-slate-700 border border-slate-200 font-semibold text-xs flex items-center gap-1.5"
        >
          <RefreshCw size={14} className={loading ? 'animate-spin' : ''} />
          <span>Làm mới</span>
        </Button>
      </PageHeader>

      {successMsg && (
        <div className="p-3.5 bg-emerald-600 text-white rounded-xl text-xs font-bold flex items-center gap-2">
          <CheckCircle2 size={18} className="shrink-0" />
          <span>{successMsg}</span>
        </div>
      )}

      {errorMsg && (
        <div role="alert" className="p-3.5 bg-rose-50 border border-rose-200 text-rose-800 rounded-xl text-xs font-semibold flex items-center justify-between gap-2">
          <div className="flex items-center gap-2">
            <AlertTriangle size={16} className="text-rose-600 shrink-0" />
            <span>{errorMsg}</span>
          </div>
          <button type="button" onClick={() => setErrorMsg(null)} className="text-rose-600 hover:underline text-[11px] cursor-pointer">Đóng</button>
        </div>
      )}

      {/* Filter Bar */}
      <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-3 bg-white p-3 border border-slate-200 rounded-2xl shadow-xs">
        <div className="flex items-center gap-1.5 p-1 bg-slate-100 rounded-xl flex-wrap">
          <button
            type="button"
            onClick={() => setStatusFilter('ALL')}
            className={`px-3 py-1.5 rounded-lg text-xs font-bold transition-all cursor-pointer ${
              statusFilter === 'ALL' ? 'bg-white text-slate-900 shadow-xs' : 'text-slate-600 hover:text-slate-900'
            }`}
          >
            Tất cả ({maintenanceRequests.length})
          </button>
          <button
            type="button"
            onClick={() => setStatusFilter('ASSIGNED')}
            className={`px-3 py-1.5 rounded-lg text-xs font-bold transition-all flex items-center gap-1.5 cursor-pointer ${
              statusFilter === 'ASSIGNED' ? 'bg-amber-600 text-white shadow-xs' : 'text-slate-600 hover:text-slate-900'
            }`}
          >
            <span>Chờ nhận việc</span>
            <span className={`px-1.5 py-0.2 rounded-full text-[10px] ${
              statusFilter === 'ASSIGNED' ? 'bg-amber-700 text-white' : 'bg-slate-200 text-slate-700'
            }`}>{countAssigned}</span>
          </button>
          <button
            type="button"
            onClick={() => setStatusFilter('IN_PROGRESS')}
            className={`px-3 py-1.5 rounded-lg text-xs font-bold transition-all flex items-center gap-1.5 cursor-pointer ${
              statusFilter === 'IN_PROGRESS' ? 'bg-sky-600 text-white shadow-xs' : 'text-slate-600 hover:text-slate-900'
            }`}
          >
            <span>Đang xử lý</span>
            <span className={`px-1.5 py-0.2 rounded-full text-[10px] ${
              statusFilter === 'IN_PROGRESS' ? 'bg-sky-700 text-white' : 'bg-slate-200 text-slate-700'
            }`}>{countInProgress}</span>
          </button>
          <button
            type="button"
            onClick={() => setStatusFilter('VERIFIED')}
            className={`px-3 py-1.5 rounded-lg text-xs font-bold transition-all flex items-center gap-1.5 cursor-pointer ${
              statusFilter === 'VERIFIED' ? 'bg-emerald-600 text-white shadow-xs' : 'text-slate-600 hover:text-slate-900'
            }`}
          >
            <span>Sẵn sàng đóng</span>
            <span className={`px-1.5 py-0.2 rounded-full text-[10px] ${
              statusFilter === 'VERIFIED' ? 'bg-emerald-700 text-white' : 'bg-slate-200 text-slate-700'
            }`}>{countVerified}</span>
          </button>
          <button
            type="button"
            onClick={() => setStatusFilter('COMPLETED')}
            className={`px-3 py-1.5 rounded-lg text-xs font-bold transition-all flex items-center gap-1.5 cursor-pointer ${
              statusFilter === 'COMPLETED' ? 'bg-slate-800 text-white shadow-xs' : 'text-slate-600 hover:text-slate-900'
            }`}
          >
            <span>Đã hoàn thành</span>
            <span className={`px-1.5 py-0.2 rounded-full text-[10px] ${
              statusFilter === 'COMPLETED' ? 'bg-slate-700 text-white' : 'bg-slate-200 text-slate-700'
            }`}>{countCompleted}</span>
          </button>
        </div>

        <span className="text-xs text-slate-500 font-mono hidden md:inline">
          Đồng bộ 4 bước bảo trì giữa Web &amp; Mobile
        </span>
      </div>

      {/* Maintenance Requests List */}
      <div className="space-y-4">
        {displayedRequests.length === 0 ? (
          <div className="p-8 text-center bg-white border border-slate-200 rounded-2xl text-slate-500 text-xs">
            Không tìm thấy yêu cầu bảo trì nào phù hợp với bộ lọc hiện tại.
          </div>
        ) : (
          displayedRequests.map(req => {
            const isBusy = busyId === req.serviceRequestId;
            const isCompleted = req.status === 'RESOLVED' || req.status === 'CLOSED';
            const isCancelled = req.status === 'CANCELLED';
            const stepIdx = getStepIndex(req.status);

            return (
              <div key={req.serviceRequestId} className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-4 hover:border-slate-300 transition-all">
                <div className="flex flex-col sm:flex-row sm:items-start justify-between gap-3">
                  <div className="space-y-1">
                    <div className="flex items-center gap-2 flex-wrap">
                      <span className="px-2 py-0.5 rounded bg-amber-100 text-amber-900 border border-amber-300 font-bold text-[10px] flex items-center gap-1">
                        <Wrench size={11} /> YÊU CẦU BẢO TRÌ / SỬA CHỮA
                      </span>
                      <StatusBadge status={req.status} label={STATUS_LABELS[req.status] ?? req.status} />
                      {req.failureCode && (
                        <span className="px-2 py-0.5 rounded-md bg-slate-100 text-slate-700 border border-slate-200 text-[11px] font-semibold">
                          {FAILURE_CODE_LABELS[req.failureCode] ?? req.failureCode}
                        </span>
                      )}
                      {req.resolutionAction && (
                        <span className="px-2 py-0.5 rounded-md bg-sky-50 text-sky-800 border border-sky-200 font-semibold text-[11px]">
                          Hướng xử lý: {RESOLUTION_LABELS[req.resolutionAction] ?? req.resolutionAction}
                        </span>
                      )}
                      <span className="text-[11px] text-slate-400 font-mono">#{req.serviceRequestId.substring(0, 8)}</span>
                    </div>

                    <h3 className="text-base font-bold text-slate-900 mt-1">{req.title}</h3>
                    <p className="text-xs text-slate-500 flex items-center gap-2 flex-wrap">
                      <span className="font-semibold text-emerald-800 flex items-center gap-1">
                        <Building2 size={13} aria-hidden="true" /> {req.farmName} ({req.zoneName})
                      </span>
                      {req.assignedOwnerName && (
                        <>
                          <span>•</span>
                          <span>Chủ trang trại: {req.assignedOwnerName}</span>
                        </>
                      )}
                    </p>
                  </div>

                  <div className="text-right text-xs shrink-0">
                    <span className="text-slate-400 block text-[11px]">Sơ đồ thiết bị</span>
                    <strong className="text-amber-700 font-bold">{req.mappedNodesCount || 0} vị trí đã gắn</strong>
                  </div>
                </div>

                {/* 4-step Connected Maintenance Progress */}
                {!isCancelled && stepIdx >= 0 && (
                  <div className="pt-1 space-y-2" aria-label="Tiến độ bảo trì 4 bước">
                    <div className="h-1.5 w-full bg-slate-100 rounded-full overflow-hidden">
                      <div
                        className="h-full bg-emerald-500 rounded-full transition-all duration-300"
                        style={{ width: `${Math.min(100, (stepIdx / MAINTENANCE_STEPS.length) * 100)}%` }}
                      />
                    </div>
                    <div className="grid grid-cols-2 sm:grid-cols-4 gap-2">
                      {MAINTENANCE_STEPS.map((step, i) => {
                        const done = stepIdx > i;
                        const active = stepIdx === i;
                        return (
                          <div
                            key={step.key}
                            aria-current={active ? 'step' : undefined}
                            className={`px-2.5 py-2 rounded-xl border text-xs font-semibold flex items-center gap-2 transition-colors ${
                              done
                                ? 'bg-emerald-50/90 border-emerald-200 text-emerald-900'
                                : active
                                ? 'bg-amber-50 border-amber-300 text-amber-950 ring-1 ring-amber-200'
                                : 'bg-slate-50/70 border-slate-200 text-slate-400'
                            }`}
                          >
                            <span className={`w-5 h-5 rounded-full flex items-center justify-center text-[11px] font-bold shrink-0 ${
                              done
                                ? 'bg-emerald-600 text-white'
                                : active
                                ? 'bg-amber-500 text-white'
                                : 'bg-slate-200 text-slate-500'
                            }`}>
                              {done ? <Check size={12} aria-hidden="true" /> : i + 1}
                            </span>
                            <span className="truncate">{step.label}</span>
                          </div>
                        );
                      })}
                    </div>
                  </div>
                )}

                {req.description && req.description.trim() !== req.title.trim() && (
                  <p className="text-xs text-slate-700 p-3 bg-slate-50 border border-slate-100 rounded-xl leading-relaxed">
                    {req.description}
                  </p>
                )}

                {/* Recorded Maintenance Details */}
                {(req.inspectionNotes || req.diagnosis || req.workPerformed) && (() => {
                  const hasInspection = Boolean(req.inspectionNotes?.trim());
                  const hasDiagnosis = Boolean(req.diagnosis?.trim());
                  const sameNotes = hasInspection && hasDiagnosis && req.inspectionNotes?.trim() === req.diagnosis?.trim();
                  const hasWork = Boolean(req.workPerformed?.trim());
                  const noteCount = (hasInspection && !sameNotes ? 1 : 0) + (hasDiagnosis ? 1 : 0) + (hasWork ? 1 : 0);
                  const gridCols = noteCount === 1 ? 'grid-cols-1' : noteCount === 2 ? 'grid-cols-1 md:grid-cols-2' : 'grid-cols-1 md:grid-cols-3';
                  return (
                    <div className={`grid ${gridCols} gap-2.5 text-xs`}>
                      {hasInspection && !sameNotes && (
                        <div className="p-3 bg-slate-50 border border-slate-200 rounded-xl space-y-1">
                          <span className="text-[11px] font-bold text-slate-600 flex items-center gap-1.5">
                            <ClipboardList size={13} className="text-slate-500 shrink-0" aria-hidden="true" />
                            <span>Ghi chú kiểm tra</span>
                          </span>
                          <p className="text-slate-800 leading-relaxed">{req.inspectionNotes}</p>
                        </div>
                      )}
                      {hasDiagnosis && (
                        <div className="p-3 bg-sky-50/70 border border-sky-200 rounded-xl space-y-1">
                          <span className="text-[11px] font-bold text-sky-800 flex items-center gap-1.5">
                            <Stethoscope size={13} className="text-sky-600 shrink-0" aria-hidden="true" />
                            <span>{sameNotes ? 'Kiểm tra & Chẩn đoán' : 'Kết luận chẩn đoán'}</span>
                          </span>
                          <p className="text-slate-800 leading-relaxed">{req.diagnosis}</p>
                        </div>
                      )}
                      {hasWork && (
                        <div className="p-3 bg-emerald-50/70 border border-emerald-200 rounded-xl space-y-1">
                          <span className="text-[11px] font-bold text-emerald-800 flex items-center gap-1.5">
                            <CheckCircle2 size={13} className="text-emerald-600 shrink-0" aria-hidden="true" />
                            <span>Công việc đã thực hiện</span>
                          </span>
                          <p className="text-slate-800 leading-relaxed">{req.workPerformed}</p>
                        </div>
                      )}
                    </div>
                  );
                })()}

                {/* Interactive Actions for Technician */}
                <div className="p-3.5 bg-emerald-900 border border-emerald-700/80 text-white rounded-xl shadow-xs flex flex-col md:flex-row md:items-center justify-between gap-3 text-xs">
                  <div className="flex items-center gap-2.5">
                    <div className="p-2 rounded-lg bg-emerald-800/90 border border-emerald-700/60 shrink-0">
                      <Wrench size={15} className="text-amber-300" aria-hidden="true" />
                    </div>
                    <div>
                      <span className="text-emerald-200 block text-[10px] uppercase font-bold tracking-wide">Thao tác thực địa bảo trì</span>
                      <span className="text-emerald-50 font-semibold">
                        Thực hiện tuần tự từng bước bảo trì và đóng phiếu
                      </span>
                    </div>
                  </div>

                  <div className="flex items-center gap-2 flex-wrap">
                    {/* Secondary field tools */}
                    <Button
                      onClick={() => setSelectedRequestForSurvey(req)}
                      className="bg-emerald-800 hover:bg-emerald-700 text-white font-semibold flex items-center gap-1.5 border border-emerald-600/50"
                      title="Lập hoặc xem Phiếu khảo sát thực địa hiện trạng thiết bị"
                    >
                      <FileText size={14} className="text-emerald-300" aria-hidden="true" />
                      <span>Khảo sát thực địa</span>
                    </Button>

                    <Button
                      onClick={() => setSelectedRequestForMapper(req)}
                      className="bg-emerald-800 hover:bg-emerald-700 text-white font-semibold flex items-center gap-1.5 border border-emerald-600/50"
                    >
                      <MapPin size={14} className="text-amber-300" aria-hidden="true" />
                      <span>Xem sơ đồ thiết bị</span>
                    </Button>

                    {/* Primary Maintenance Workflow Action Button */}
                    {req.status === 'ASSIGNED' && (
                      <Button
                        disabled={isBusy}
                        onClick={() => handleAccept(req)}
                        className="bg-amber-500 hover:bg-amber-400 text-slate-950 font-bold flex items-center gap-1.5 shadow-md"
                      >
                        <Play size={14} />
                        <span>{isBusy ? 'Đang xử lý...' : 'Nhận việc'}</span>
                      </Button>
                    )}

                    {req.status === 'IN_PROGRESS' && (
                      <Button
                        disabled={isBusy}
                        onClick={() => {
                          setDiagForm({ inspectionNotes: '', diagnosis: '', resolutionAction: 'Repair' });
                          setDiagnoseReq(req);
                        }}
                        className="bg-sky-400 hover:bg-sky-300 text-slate-950 font-bold flex items-center gap-1.5 shadow-md"
                      >
                        <Stethoscope size={14} />
                        <span>Ghi chẩn đoán</span>
                      </Button>
                    )}

                    {req.status === 'DIAGNOSED' && (
                      <Button
                        disabled={isBusy}
                        onClick={() => {
                          setWorkPerformed('');
                          setWorkReq(req);
                        }}
                        className="bg-amber-400 hover:bg-amber-300 text-slate-950 font-bold flex items-center gap-1.5 shadow-md"
                      >
                        <ClipboardCheck size={14} />
                        <span>Ghi kết quả sửa chữa</span>
                      </Button>
                    )}

                    {(req.status === 'WORK_COMPLETED' || req.status === 'VERIFIED') && (
                      <Button
                        disabled={isBusy}
                        onClick={() => setCloseReq(req)}
                        className="bg-emerald-400 hover:bg-emerald-300 text-slate-950 font-bold flex items-center gap-1.5 shadow-md"
                      >
                        <CheckCircle2 size={15} />
                        <span>{isBusy ? 'Đang đóng...' : 'Đóng yêu cầu'}</span>
                      </Button>
                    )}

                    {isCompleted && (
                      <span className="px-3 py-1.5 rounded-lg bg-emerald-500/20 text-emerald-300 font-bold border border-emerald-500/30 flex items-center gap-1">
                        <CheckCircle2 size={14} /> Đã hoàn thành
                      </span>
                    )}

                    {isCancelled && (
                      <span className="px-3 py-1.5 rounded-lg bg-slate-700/60 text-slate-300 font-bold border border-slate-600 flex items-center gap-1">
                        <Lock size={14} /> Đã hủy
                      </span>
                    )}
                  </div>
                </div>
              </div>
            );
          })
        )}
      </div>

      {/* Modal 1: Ghi chẩn đoán */}
      <Modal
        isOpen={Boolean(diagnoseReq)}
        onClose={() => setDiagnoseReq(null)}
        title="Ghi Chẩn Đoán Sự Cố"
      >
        <form onSubmit={handleSubmitDiagnosis} className="space-y-4 text-xs">
          <div>
            <label className="block text-slate-700 font-bold mb-1">Ghi chú kiểm tra hiện trường *</label>
            <textarea
              required
              rows={3}
              value={diagForm.inspectionNotes}
              onChange={e => setDiagForm(prev => ({ ...prev, inspectionNotes: e.target.value }))}
              placeholder="VD: Kiểm tra nguồn cấp, dây cảm biến và tín hiệu Wi-Fi tại Node..."
              className="w-full p-2.5 bg-white border border-slate-300 rounded-xl text-slate-900 focus:outline-none focus:border-emerald-600"
            />
          </div>
          <div>
            <label className="block text-slate-700 font-bold mb-1">Kết luận chẩn đoán *</label>
            <textarea
              required
              rows={3}
              value={diagForm.diagnosis}
              onChange={e => setDiagForm(prev => ({ ...prev, diagnosis: e.target.value }))}
              placeholder="VD: Lỏng đầu nối cảm biến độ ẩm đất, cần vệ sinh và cố định lại tiếp điểm..."
              className="w-full p-2.5 bg-white border border-slate-300 rounded-xl text-slate-900 focus:outline-none focus:border-emerald-600"
            />
          </div>
          <div>
            <label className="block text-slate-700 font-bold mb-1">Hướng xử lý *</label>
            <select
              value={diagForm.resolutionAction}
              onChange={e => setDiagForm(prev => ({ ...prev, resolutionAction: e.target.value as 'Maintenance' | 'Repair' }))}
              className="w-full p-2.5 bg-white border border-slate-300 rounded-xl text-slate-900 focus:outline-none focus:border-emerald-600"
            >
              <option value="Repair">Sửa chữa</option>
              <option value="Maintenance">Bảo trì</option>
            </select>
          </div>
          <div className="flex justify-end gap-2 pt-2 border-t border-slate-100">
            <Button type="button" onClick={() => setDiagnoseReq(null)} className="bg-slate-100 hover:bg-slate-200 text-slate-700">
              Hủy
            </Button>
            <Button type="submit" disabled={Boolean(busyId)} className="bg-emerald-600 hover:bg-emerald-700 text-white font-bold">
              {busyId ? 'Đang lưu...' : 'Xác nhận chẩn đoán'}
            </Button>
          </div>
        </form>
      </Modal>

      {/* Modal 2: Ghi kết quả sửa chữa */}
      <Modal
        isOpen={Boolean(workReq)}
        onClose={() => setWorkReq(null)}
        title="Ghi Nhận Kết Quả Sửa Chữa / Bảo Trì"
      >
        <form onSubmit={handleSubmitWork} className="space-y-4 text-xs">
          <div>
            <label className="block text-slate-700 font-bold mb-1">Công việc đã thực hiện *</label>
            <textarea
              required
              rows={4}
              value={workPerformed}
              onChange={e => setWorkPerformed(e.target.value)}
              placeholder="VD: Đã vệ sinh đầu dò, đấu nối lại cáp nguồn và hiệu chuẩn ngưỡng đọc..."
              className="w-full p-2.5 bg-white border border-slate-300 rounded-xl text-slate-900 focus:outline-none focus:border-emerald-600"
            />
          </div>
          <div className="flex justify-end gap-2 pt-2 border-t border-slate-100">
            <Button type="button" onClick={() => setWorkReq(null)} className="bg-slate-100 hover:bg-slate-200 text-slate-700">
              Hủy
            </Button>
            <Button type="submit" disabled={Boolean(busyId)} className="bg-emerald-600 hover:bg-emerald-700 text-white font-bold">
              {busyId ? 'Đang lưu...' : 'Lưu kết quả sửa chữa'}
            </Button>
          </div>
        </form>
      </Modal>

      {/* Modal 3: Xác nhận đóng yêu cầu bảo trì */}
      <Modal
        isOpen={Boolean(closeReq)}
        onClose={() => setCloseReq(null)}
        title="Xác Nhận Hoàn Thành & Đóng Yêu Cầu Bảo Trì"
      >
        {closeReq && (
          <div className="space-y-4 text-xs">
            <div className="p-3.5 bg-emerald-50 border border-emerald-200 rounded-xl text-emerald-950 space-y-1.5">
              <div className="font-bold flex items-center gap-1.5 text-emerald-900">
                <CheckCircle2 size={16} className="text-emerald-600 shrink-0" />
                <span>Xác nhận hoàn tất phiếu #{closeReq.serviceRequestId.substring(0, 8)}</span>
              </div>
              <p className="text-emerald-900/90 leading-relaxed">
                Sau khi xác nhận đóng phiếu, thiết bị sẽ tự động khôi phục về trạng thái <strong>Online</strong> và hệ thống sẽ gửi thông báo hoàn thành tới Chủ trang trại.
              </p>
            </div>

            <div className="bg-slate-50 border border-slate-200 rounded-xl p-3 space-y-1.5">
              <div><span className="text-slate-500">Yêu cầu:</span> <strong className="text-slate-900">{closeReq.title}</strong></div>
              <div><span className="text-slate-500">Khu vực:</span> <strong className="text-slate-800">{closeReq.farmName} ({closeReq.zoneName})</strong></div>
              {closeReq.diagnosis && <div><span className="text-slate-500">Chẩn đoán:</span> <span className="text-slate-800">{closeReq.diagnosis}</span></div>}
              {closeReq.workPerformed && <div><span className="text-slate-500">Công việc đã làm:</span> <span className="text-slate-800">{closeReq.workPerformed}</span></div>}
            </div>

            <div className="flex justify-end gap-2 pt-2 border-t border-slate-100">
              <Button type="button" onClick={() => setCloseReq(null)} disabled={Boolean(busyId)} className="bg-slate-100 hover:bg-slate-200 text-slate-700">
                Hủy
              </Button>
              <Button
                type="button"
                disabled={Boolean(busyId)}
                onClick={() => handleCloseRequest(closeReq)}
                className="bg-emerald-600 hover:bg-emerald-700 text-white font-bold flex items-center gap-1.5"
              >
                <CheckCircle2 size={14} />
                <span>{busyId ? 'Đang đóng...' : 'Xác nhận đóng yêu cầu'}</span>
              </Button>
            </div>
          </div>
        )}
      </Modal>

      {/* Modal Interactive Zone Node Mapper */}
      {selectedRequestForMapper && (
        <ZoneNodeMapperModal
          isOpen={Boolean(selectedRequestForMapper)}
          onClose={() => setSelectedRequestForMapper(null)}
          request={selectedRequestForMapper}
          onSaveMapping={(nodes, count) => handleSaveMapping(selectedRequestForMapper.serviceRequestId, nodes, count)}
        />
      )}

      {/* Field Survey Report Modal */}
      {selectedRequestForSurvey && (
        <FieldSurveyReportModal
          isOpen={Boolean(selectedRequestForSurvey)}
          onClose={() => setSelectedRequestForSurvey(null)}
          serviceRequest={{
            id: selectedRequestForSurvey.serviceRequestId,
            requestCode: selectedRequestForSurvey.serviceRequestId.substring(0, 8),
            farmId: selectedRequestForSurvey.farmId,
            farmName: selectedRequestForSurvey.farmName,
            zoneId: selectedRequestForSurvey.zoneId,
            zoneName: selectedRequestForSurvey.zoneName,
            title: selectedRequestForSurvey.title,
            status: selectedRequestForSurvey.status,
          }}
          onSaved={() => {
            showSuccess('Đã lưu phiếu khảo sát thực địa thành công!');
          }}
        />
      )}
    </div>
  );
};
