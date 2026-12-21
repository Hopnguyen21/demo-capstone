import { PageHeader, pageTitleClassName } from "../../components/ui/PageHeader";
import React, { useState, useEffect } from 'react';
import { ServiceRequest } from '../../types';
import { supportService, deviceService } from '../../services';
import { extractApiError } from '../../services/api';
import { ZoneNodeMapperModal } from '../../components/control/ZoneNodeMapperModal';
import { FieldSurveyReportModal } from '../../components/reports/FieldSurveyReportModal';
import { StatusBadge, Button, Modal, Input } from '../../components/ui/BaseUI';
import { Wrench, RefreshCw, CheckCircle2, AlertTriangle, ArrowRight, MapPin, CheckSquare, Layers, Lock, Building2, FileText } from 'lucide-react';

export const MaintenancePage: React.FC = () => {
  const [requests, setRequests] = useState<ServiceRequest[]>([]);
  const [nodes, setNodes] = useState<any[]>([]);
  const [farmDevices, setFarmDevices] = useState<any[]>([]);
  const [selectedRequestForMapper, setSelectedRequestForMapper] = useState<ServiceRequest | null>(null);
  const [selectedRequestForSurvey, setSelectedRequestForSurvey] = useState<ServiceRequest | null>(null);
  const [isHotSwapOpen, setIsHotSwapOpen] = useState(false);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [hotSwapError, setHotSwapError] = useState<string | null>(null);

  const [hotSwapOldNode, setHotSwapOldNode] = useState<string>('');
  const [hotSwapNewDeviceId, setHotSwapNewDeviceId] = useState<string>('');
  const [hotSwapNewSerial, setHotSwapNewSerial] = useState<string>('');
  const [hotSwapTargetReq, setHotSwapTargetReq] = useState<string>('');
  const [isSubmittingHotSwap, setIsSubmittingHotSwap] = useState<boolean>(false);

  const loadRequests = async () => {
    try {
      const data = await supportService.getServiceRequests();
      const list = Array.isArray(data) ? data : [];
      setRequests(list);
      const maint = list.filter(r => {
        const t = String(r.requestType || '').toUpperCase();
        return t === 'MAINTENANCE' || t === 'REPAIR' || t === 'REPLACEMENT';
      });
      const uniqueZoneIds = Array.from(new Set(maint.map(r => r.zoneId).filter((id): id is string => Boolean(id))));
      const uniqueFarmIds = Array.from(new Set(maint.map(r => r.farmId).filter((id): id is string => Boolean(id))));
      const [zoneNodeLists, farmDevLists] = await Promise.all([
        Promise.all(uniqueZoneIds.map(zid => deviceService.getNodes(zid).catch(() => []))),
        Promise.all(uniqueFarmIds.map(fid => deviceService.getFarmDevices(fid).catch(() => []))),
      ]);
      const dedupNodes = Array.from(new Map(zoneNodeLists.flat().map((n: any) => [n.deviceId || n.nodeId || n.id, n])).values());
      const dedupFarmDevs = Array.from(new Map(farmDevLists.flat().map((d: any) => [d.deviceId || d.id, d])).values());
      setNodes(dedupNodes);
      setFarmDevices(dedupFarmDevs);
    } catch (err) {
      console.error('Failed to load requests:', err);
      setErrorMsg(`Không tải được danh sách yêu cầu bảo trì: ${extractApiError(err)}`);
    }
  };

  useEffect(() => {
    loadRequests();
  }, []);

  const [statusFilter, setStatusFilter] = useState<string>('ALL');

  // Filter ONLY maintenance, repair, and replacement requests
  const maintenanceRequests = requests.filter(r =>
    r.requestType === 'MAINTENANCE' || r.requestType === 'REPAIR' || r.requestType === 'REPLACEMENT'
  );

  const displayedRequests = maintenanceRequests.filter(r => {
    if (statusFilter === 'ALL') return true;
    if (statusFilter === 'ACCEPTED') return Boolean(r.isAcceptedByOwner) && r.status !== 'RESOLVED' && r.status !== 'CLOSED';
    if (statusFilter === 'WAITING_ACCEPTANCE') return !r.isAcceptedByOwner && r.status !== 'RESOLVED' && r.status !== 'CLOSED';
    if (statusFilter === 'COMPLETED') return r.status === 'RESOLVED' || r.status === 'CLOSED';
    return r.status === statusFilter;
  });

  const activeHotSwapReq = requests.find(r => r.serviceRequestId === (hotSwapTargetReq || maintenanceRequests[0]?.serviceRequestId));
  const candidateOldNodes = activeHotSwapReq?.zoneId
    ? nodes.filter((n: any) => !n.zoneId || n.zoneId === activeHotSwapReq.zoneId)
    : nodes;
  const candidateReplacementDevices = farmDevices.filter((d: any) => {
    const id = d.deviceId || d.id;
    const oldId = hotSwapOldNode || candidateOldNodes[0]?.deviceId || candidateOldNodes[0]?.nodeId || candidateOldNodes[0]?.id;
    if (!id || id === oldId) return false;
    return !activeHotSwapReq?.farmId || !d.farmId || d.farmId === activeHotSwapReq.farmId;
  });

  const handleExecuteHotSwap = async () => {
    setHotSwapError(null);
    const targetReqId = hotSwapTargetReq || maintenanceRequests[0]?.serviceRequestId;
    if (!targetReqId) {
      setHotSwapError('Chưa có yêu cầu bảo trì hợp lệ để thực hiện Hot-Swap.');
      return;
    }
    const req = requests.find(r => r.serviceRequestId === targetReqId);
    const zoneId = req?.zoneId;
    const oldDev = hotSwapOldNode || candidateOldNodes[0]?.deviceId || candidateOldNodes[0]?.nodeId || candidateOldNodes[0]?.id;
    const newDev = hotSwapNewDeviceId.trim();
    if (!zoneId || !oldDev) {
      setHotSwapError('Chưa có Zone hoặc Node cần thay thế hợp lệ.');
      return;
    }
    if (!newDev) {
      setHotSwapError('Vui lòng chọn hoặc nhập mã thiết bị thay thế mới (Replacement Device ID).');
      return;
    }
    if (newDev === oldDev) {
      setHotSwapError('Thiết bị thay thế mới không được trùng với thiết bị cũ cần thay.');
      return;
    }

    const noteText = hotSwapNewSerial.trim()
      ? `Hot-swap 1-đổi-1 (Serial mới: ${hotSwapNewSerial.trim()})`
      : 'Hot-swap 1-đổi-1 thực hiện bởi Kỹ thuật viên';

    setIsSubmittingHotSwap(true);
    try {
      await supportService.hotSwapDevice(zoneId, oldDev, newDev, targetReqId, noteText);
      await loadRequests();
      setIsHotSwapOpen(false);
      setHotSwapNewDeviceId('');
      setHotSwapNewSerial('');
      setHotSwapError(null);
      setSuccessMsg(`Đã thực hiện quy trình Hot-Swap 1-đổi-1 thành công!`);
      setTimeout(() => setSuccessMsg(null), 4000);
    } catch (err: any) {
      console.error('Hot-swap failed:', err);
      setHotSwapError(`Thực hiện Hot-Swap thất bại: ${extractApiError(err)}`);
    } finally {
      setIsSubmittingHotSwap(false);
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
      setSuccessMsg(`Đã cập nhật biểu đồ GIS và lưu vị trí ${mappedCount} Nodes cho Phân khu Bảo trì!`);
      setTimeout(() => setSuccessMsg(null), 4000);
    } catch (err: any) {
      console.error('Failed to update mapped nodes in maintenance:', err);
      setErrorMsg(`Lỗi lưu biểu đồ GIS: ${extractApiError(err)}`);
    }
  };

  const handleCompleteRequest = async (req: ServiceRequest) => {
    if (!req.isAcceptedByOwner) {
      setErrorMsg('Bạn chỉ có thể Xác nhận Hoàn thành sau khi Chủ trang trại (Owner) đã bấm "Đã nghiệm thu"!');
      return;
    }
    setErrorMsg(null);
    try {
      await supportService.completeByTechnician(req.serviceRequestId);
      await loadRequests();
      setSuccessMsg(`Đã xác nhận hoàn thành công trình Bảo trì [${req.title}]!`);
      setTimeout(() => setSuccessMsg(null), 4000);
    } catch (err: any) {
      console.error('Failed to complete maintenance request:', err);
      setErrorMsg(`Không thể xác nhận hoàn thành: ${extractApiError(err)}`);
    }
  };

  return (
    <div className="space-y-6 max-w-7xl mx-auto pb-10">
      {/* Header Banner */}
      <PageHeader>
        <div>
          <h1 className={pageTitleClassName}>
            Yêu cầu bảo trì
          </h1>
          <p className="text-xs text-slate-600 mt-1">
            Kỹ thuật viên xử lý yêu cầu bảo trì ➔ Vào Zone để chấm/định vị lại các Node thay thế ➔ Chờ Owner bấm **"Đã nghiệm thu"** ➔ Bấm **"Xác nhận hoàn thành"**.
          </p>
        </div>

        <Button onClick={() => setIsHotSwapOpen(true)} className="bg-amber-400 hover:bg-amber-300 text-amber-950 font-bold shrink-0 shadow-sm">
          <RefreshCw size={16} className="mr-1.5" /> Hot-Swap Thay 1-Đổi-1
        </Button>
      </PageHeader>

      {successMsg && (
        <div className="p-3.5 bg-emerald-500 text-white rounded-xl text-xs font-bold flex items-center gap-2 animate-in fade-in">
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
          <button type="button" onClick={() => setErrorMsg(null)} className="text-rose-600 hover:underline text-[11px]">Đóng</button>
        </div>
      )}

      {/* Filter and Overview */}
      <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-3 bg-white p-3 border border-slate-200 rounded-2xl shadow-xs">
        <div className="flex items-center gap-1.5 p-1 bg-slate-100 rounded-xl">
          <button
            type="button"
            onClick={() => setStatusFilter('ALL')}
            className={`px-3 py-1.5 rounded-lg text-xs font-bold transition-all ${
              statusFilter === 'ALL' ? 'bg-white text-slate-900 shadow-xs' : 'text-slate-600 hover:text-slate-900'
            }`}
          >
            Tất cả ({maintenanceRequests.length})
          </button>
          <button
            type="button"
            onClick={() => setStatusFilter('WAITING_ACCEPTANCE')}
            className={`px-3 py-1.5 rounded-lg text-xs font-bold transition-all flex items-center gap-1.5 ${
              statusFilter === 'WAITING_ACCEPTANCE' ? 'bg-amber-600 text-white shadow-xs' : 'text-slate-600 hover:text-slate-900'
            }`}
          >
            <span>⏳ Chờ Owner Nghiệm thu</span>
            <span className={`px-1.5 py-0.2 rounded-full text-[10px] ${
              statusFilter === 'WAITING_ACCEPTANCE' ? 'bg-amber-700 text-white' : 'bg-slate-200 text-slate-700'
            }`}>
              {maintenanceRequests.filter(r => !r.isAcceptedByOwner && r.status !== 'RESOLVED' && r.status !== 'CLOSED').length}
            </span>
          </button>
          <button
            type="button"
            onClick={() => setStatusFilter('ACCEPTED')}
            className={`px-3 py-1.5 rounded-lg text-xs font-bold transition-all flex items-center gap-1.5 ${
              statusFilter === 'ACCEPTED' ? 'bg-emerald-600 text-white shadow-xs' : 'text-slate-600 hover:text-slate-900'
            }`}
          >
            <span>✅ Sẵn sàng hoàn tất</span>
            <span className={`px-1.5 py-0.2 rounded-full text-[10px] ${
              statusFilter === 'ACCEPTED' ? 'bg-emerald-700 text-white' : 'bg-slate-200 text-slate-700'
            }`}>
              {maintenanceRequests.filter(r => Boolean(r.isAcceptedByOwner) && r.status !== 'RESOLVED' && r.status !== 'CLOSED').length}
            </span>
          </button>
          <button
            type="button"
            onClick={() => setStatusFilter('COMPLETED')}
            className={`px-3 py-1.5 rounded-lg text-xs font-bold transition-all flex items-center gap-1.5 ${
              statusFilter === 'COMPLETED' ? 'bg-slate-800 text-white shadow-xs' : 'text-slate-600 hover:text-slate-900'
            }`}
          >
            <span>Đã hoàn thành</span>
            <span className={`px-1.5 py-0.2 rounded-full text-[10px] ${
              statusFilter === 'COMPLETED' ? 'bg-slate-700 text-white' : 'bg-slate-200 text-slate-700'
            }`}>
              {maintenanceRequests.filter(r => r.status === 'RESOLVED' || r.status === 'CLOSED').length}
            </span>
          </button>
        </div>

        <span className="text-xs text-slate-500 font-mono hidden md:inline">
          Chức năng Chấm Node hoạt động ở cả 2 phần Lắp đặt & Bảo trì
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
            const isAccepted = Boolean(req.isAcceptedByOwner);
            const isCompleted = req.status === 'RESOLVED' || req.status === 'CLOSED';

            return (
              <div key={req.serviceRequestId} className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-4 hover:border-slate-300 transition-all">
                <div className="flex flex-col sm:flex-row sm:items-start justify-between gap-3">
                  <div className="space-y-1">
                    <div className="flex items-center gap-2 flex-wrap">
                      <span className="px-2 py-0.5 rounded bg-amber-100 text-amber-900 border border-amber-300 font-bold text-[10px]">
                        🛠️ YÊU CẦU BẢO TRÌ / HOT-SWAP NODE
                      </span>
                      <StatusBadge status={req.status} />
                      {isAccepted ? (
                        <span className="px-2.5 py-0.5 rounded-full bg-emerald-500 text-white font-bold text-[10px] flex items-center gap-1">
                          <CheckSquare size={12} /> OWNER ĐÃ NGHIỆM THU
                        </span>
                      ) : (
                        <span className="px-2.5 py-0.5 rounded-full bg-amber-50 text-amber-800 text-[10px] font-bold border border-amber-200">
                          Chờ Owner Nghiệm thu
                        </span>
                      )}
                      <span className="text-[10px] text-slate-400 font-mono">#{req.serviceRequestId}</span>
                    </div>

                    <h3 className="text-base font-bold text-slate-900 mt-1">{req.title}</h3>
                    <p className="text-xs text-slate-500 flex items-center gap-2">
                      <span className="font-semibold text-emerald-800 flex items-center gap-1">
                        <Building2 size={13} /> {req.farmName} ({req.zoneName})
                      </span>
                      <span>•</span>
                      <span>Yêu cầu bởi: {req.requestedBy}</span>
                    </p>
                  </div>

                  <div className="text-right text-xs shrink-0 font-mono">
                    <span className="text-slate-400 block text-[10px]">Tiến độ Node</span>
                    <strong className="text-amber-700 font-bold">{req.mappedNodesCount || 0} Nodes đã chấm</strong>
                  </div>
                </div>

                <p className="text-xs text-slate-700 p-3 bg-slate-50 border border-slate-100 rounded-xl leading-relaxed">
                  {req.description}
                </p>

                {/* Interactive Actions for Technician */}
                <div className="p-3.5 bg-emerald-900 border border-emerald-700/80 text-white rounded-xl shadow-xs flex flex-col md:flex-row md:items-center justify-between gap-3 text-xs">
                  <div className="flex items-center gap-2">
                    <MapPin size={16} className="text-amber-300 shrink-0" />
                    <div>
                      <span className="text-emerald-200 block text-[10px] uppercase font-bold tracking-wide">Thao tác Thực địa Bảo trì</span>
                      <span className="text-emerald-50 font-semibold">Chấm lại Node trên sơ đồ GIS hoặc thực hiện Hot-Swap 1-đổi-1</span>
                    </div>
                  </div>

                  <div className="flex items-center gap-2 flex-wrap">
                    {/* Survey report button */}
                    <Button
                      onClick={() => setSelectedRequestForSurvey(req)}
                      className="bg-emerald-800 hover:bg-emerald-700 text-white font-bold flex items-center gap-1.5 shadow-sm border border-emerald-600/50"
                      title="Lập hoặc xem Phiếu khảo sát thực địa hiện trạng thiết bị"
                    >
                      <FileText size={14} className="text-emerald-300" />
                      <span>📋 Khảo sát Thực địa</span>
                    </Button>

                    {/* Hot Swap Quick Trigger for this specific request */}
                    <Button
                      onClick={() => {
                        setHotSwapTargetReq(req.serviceRequestId);
                        setIsHotSwapOpen(true);
                      }}
                      className="bg-emerald-950/80 hover:bg-emerald-950 text-amber-300 border border-emerald-600/60 font-bold"
                    >
                      <RefreshCw size={14} className="mr-1.5" /> Hot-Swap Node
                    </Button>

                    {/* Button 1: Vào Zone Chấm Node */}
                    <Button
                      onClick={() => setSelectedRequestForMapper(req)}
                      className="bg-amber-600 hover:bg-amber-500 text-white font-bold"
                    >
                      <MapPin size={15} className="mr-1.5" /> Vào Zone Chấm Node
                    </Button>

                    {/* Button 2: Xác nhận hoàn thành (Enabled only if Owner accepted) */}
                    {isCompleted ? (
                      <span className="px-3 py-1.5 rounded-lg bg-emerald-500/20 text-emerald-300 font-bold border border-emerald-500/30 flex items-center gap-1">
                        <CheckCircle2 size={14} /> Đã hoàn thành
                      </span>
                    ) : isAccepted ? (
                      <Button
                        onClick={() => handleCompleteRequest(req)}
                        className="bg-emerald-500 hover:bg-emerald-600 text-slate-950 font-bold animate-pulse shadow-md"
                      >
                        <CheckCircle2 size={15} className="mr-1.5" /> Xác nhận Hoàn thành (Owner đã nghiệm thu)
                      </Button>
                    ) : (
                      <div className="relative group">
                        <Button
                          disabled
                          className="bg-emerald-950/60 text-emerald-300/50 border border-emerald-800/80 cursor-not-allowed"
                        >
                          <Lock size={14} className="mr-1.5 text-emerald-400/40" /> Xác nhận Hoàn thành
                        </Button>
                        <div className="absolute right-0 bottom-full mb-1 hidden group-hover:block w-56 p-2 bg-emerald-950 text-amber-200 text-[10px] rounded shadow-lg border border-emerald-700">
                          Chờ Chủ trang trại (Owner) bấm "Đã nghiệm thu" mới kích hoạt nút này!
                        </div>
                      </div>
                    )}
                  </div>
                </div>
              </div>
            );
          })
        )}
      </div>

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
            setSuccessMsg('Đã lưu phiếu khảo sát thực địa thành công!');
            setTimeout(() => setSuccessMsg(null), 4000);
          }}
        />
      )}

      {/* Hot Swap Wizard Modal */}
      <Modal isOpen={isHotSwapOpen} onClose={() => { if (!isSubmittingHotSwap) { setIsHotSwapOpen(false); setHotSwapError(null); } }} title="Quy trình Hot-Swap 1-đổi-1 phần cứng">
        <div className="space-y-4 text-xs">
          <p className="text-slate-700">Chọn Node bị hỏng và chọn thiết bị thay thế mới để duy trì lịch sử telemetry của Zone:</p>

          {hotSwapError && (
            <div role="alert" className="p-2.5 bg-rose-50 border border-rose-200 rounded-lg text-rose-700 font-semibold flex items-center gap-2">
              <AlertTriangle size={15} className="shrink-0" />
              <span>{hotSwapError}</span>
            </div>
          )}

          <div>
            <label className="block text-slate-700 font-medium mb-1">Yêu cầu bảo trì liên quan</label>
            <select
              value={hotSwapTargetReq}
              onChange={(e) => { setHotSwapTargetReq(e.target.value); setHotSwapOldNode(''); setHotSwapNewDeviceId(''); setHotSwapError(null); }}
              className="w-full bg-white border border-slate-300 rounded-lg p-2 text-slate-900 focus:outline-none focus:border-[#119653]"
            >
              {maintenanceRequests.map(r => (
                <option key={r.serviceRequestId} value={r.serviceRequestId}>{r.title} ({r.farmName})</option>
              ))}
            </select>
          </div>

          <div>
            <label className="block text-slate-700 font-medium mb-1">Node cần thay thế (Old Node)</label>
            <select
              value={hotSwapOldNode}
              onChange={(e) => { setHotSwapOldNode(e.target.value); setHotSwapError(null); }}
              className="w-full bg-white border border-slate-300 rounded-lg p-2 text-slate-900 focus:outline-none focus:border-[#119653]"
            >
              {candidateOldNodes.length > 0 ? candidateOldNodes.map((n: any) => {
                const nid = n.deviceId || n.nodeId || n.id;
                return (
                  <option key={nid} value={nid}>{n.name || n.nodeCode || n.hardwareAddress || 'Node'}</option>
                );
              }) : (
                <option value="" disabled>Chưa có Node thật trong phân khu này</option>
              )}
            </select>
          </div>

          <div>
            <label className="block text-slate-700 font-medium mb-1">Thiết bị thay thế mới (Replacement Device) *</label>
            {candidateReplacementDevices.length > 0 ? (
              <select
                value={hotSwapNewDeviceId}
                onChange={(e) => { setHotSwapNewDeviceId(e.target.value); setHotSwapError(null); }}
                className="w-full bg-white border border-slate-300 rounded-lg p-2 text-slate-900 focus:outline-none focus:border-[#119653]"
              >
                <option value="">-- Chọn thiết bị thay thế --</option>
                {candidateReplacementDevices.map((d: any) => {
                  const did = d.deviceId || d.id;
                  return (
                    <option key={did} value={did}>{d.name || d.hardwareAddress || did} ({d.deviceType || 'Thiết bị'})</option>
                  );
                })}
              </select>
            ) : (
              <input
                value={hotSwapNewDeviceId}
                onChange={(e) => { setHotSwapNewDeviceId(e.target.value); setHotSwapError(null); }}
                className="w-full bg-white border border-slate-300 rounded-lg p-2 text-slate-900 font-mono focus:outline-none focus:border-[#119653]"
                placeholder="Nhập Device ID (UUID) của thiết bị thay thế mới"
              />
            )}
          </div>

          <div>
            <label className="block text-slate-700 font-medium mb-1">Mã Serial Number / Ghi chú bàn giao (tùy chọn)</label>
            <input
              value={hotSwapNewSerial}
              onChange={(e) => setHotSwapNewSerial(e.target.value)}
              className="w-full bg-white border border-slate-300 rounded-lg p-2 text-slate-900 font-mono focus:outline-none focus:border-[#119653]"
              placeholder="SN-NODE-2026-NEW-99"
            />
          </div>

          <div className="flex justify-end gap-2 pt-2">
            <Button variant="ghost" disabled={isSubmittingHotSwap} onClick={() => { setIsHotSwapOpen(false); setHotSwapError(null); }}>Hủy</Button>
            <Button 
              disabled={isSubmittingHotSwap}
              onClick={handleExecuteHotSwap} 
              className="bg-amber-600 hover:bg-amber-500 text-white font-bold"
            >
              <CheckCircle2 size={15} className="mr-1" />
              {isSubmittingHotSwap ? 'Đang thực hiện...' : 'Xác nhận Hot-Swap 1-đổi-1'}
            </Button>
          </div>
        </div>
      </Modal>
    </div>
  );
};
