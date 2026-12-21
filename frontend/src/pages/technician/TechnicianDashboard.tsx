import { PageHeader, pageTitleClassName } from "../../components/ui/PageHeader";
import { ServiceRequestStatus, serviceStatusLabels } from '../../components/ui/ServiceRequestStatus';
import React, { useState, useEffect } from 'react';
import { MetricCard, StatusBadge, Button } from '../../components/ui/BaseUI';
import { supportService, deviceService } from '../../services';
import { ServiceRequest, Gateway, SensorNode } from '../../types';
import { Wrench, Radio, Cpu, Wifi, ShieldAlert, CpuIcon, ArrowUpRight, CheckCircle2, Layers, CheckSquare } from 'lucide-react';
import { useNavigate } from 'react-router-dom';

export const TechnicianDashboard: React.FC = () => {
  const navigate = useNavigate();
  const [requests, setRequests] = useState<ServiceRequest[]>([]);
  const [gateways, setGateways] = useState<Gateway[]>([]);
  const [nodes, setNodes] = useState<SensorNode[]>([]);

  useEffect(() => {
    let cancelled = false;
    supportService.getServiceRequests().then(async data => {
      if (cancelled || !Array.isArray(data)) return;
      setRequests(data);
      const uniqueFarmIds = Array.from(new Set(data.map(r => r.farmId).filter((id): id is string => Boolean(id))));
      const uniqueZoneIds = Array.from(new Set(data.map(r => r.zoneId).filter((id): id is string => Boolean(id))));
      const [gwLists, nodeLists] = await Promise.all([
        Promise.all(uniqueFarmIds.map(fid => deviceService.getGateways(fid).catch(() => []))),
        Promise.all(uniqueZoneIds.map(zid => deviceService.getNodes(zid).catch(() => []))),
      ]);
      if (cancelled) return;
      const dedupGateways = Array.from(new Map(gwLists.flat().map((g: any) => [g.gatewayId || g.id, g])).values());
      const dedupNodes = Array.from(new Map(nodeLists.flat().map((n: any) => [n.deviceId || n.nodeId || n.id, n])).values());
      setGateways(dedupGateways);
      setNodes(dedupNodes);
    }).catch(err => console.error(err));
    return () => { cancelled = true; };
  }, []);

  const weakSignalNodes = nodes.filter(n => typeof n.rssi === 'number' && n.rssi < -90);

  const installationRequests = requests.filter(r => r.requestType === 'INSTALLATION' || r.requestType === 'INITIAL_SETUP');
  const maintenanceRequests = requests.filter(r => r.requestType === 'MAINTENANCE' || r.requestType === 'REPAIR' || r.requestType === 'REPLACEMENT');
  const assignedRequests = requests.filter(r => r.status === 'ASSIGNED');

  const acceptedByOwnerCount = requests.filter(r => r.isAcceptedByOwner).length;

  return (
    <div className="space-y-6">
      {/* Top Technician Banner */}
      <PageHeader>
        <div>
          <h1 className={pageTitleClassName}>Tổng quan kỹ thuật</h1>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <Button onClick={() => navigate('/technician/provisioning')} className="w-full sm:w-auto bg-white hover:bg-emerald-50 text-[#119653] font-bold shadow-sm">
            <Layers size={16} className="mr-1.5" /> Yêu cầu Lắp đặt Mới ({installationRequests.length})
          </Button>
          <Button onClick={() => navigate('/technician/maintenance')} className="w-full sm:w-auto bg-amber-400 hover:bg-amber-300 text-amber-950 font-bold shadow-sm">
            <Wrench size={16} className="mr-1.5" /> Yêu cầu Bảo trì ({maintenanceRequests.length})
          </Button>
        </div>
      </PageHeader>

      {/* Newly Assigned Service Requests Alert Banner */}
      {assignedRequests.length > 0 && (
        <div className="p-4 sm:p-5 rounded-2xl bg-sky-500/10 border-2 border-sky-500/30 text-sky-950 flex flex-col md:flex-row items-start md:items-center justify-between gap-4 shadow-sm animate-in fade-in">
          <div className="flex items-start gap-3.5">
            <div className="p-3 rounded-2xl bg-sky-600 text-white shadow-sm shrink-0 mt-0.5">
              <Wrench size={22} className="animate-bounce" />
            </div>
            <div>
              <div className="flex items-center gap-2">
                <span className="px-2.5 py-0.5 rounded-full bg-sky-200 text-sky-900 text-[10px] font-bold uppercase tracking-wider">
                  Thông báo phân công việc mới
                </span>
                <span className="text-xs text-sky-800 font-medium">Chờ KTV tiếp nhận</span>
              </div>
              <h3 className="font-bold text-base text-sky-950 mt-1">
                Bạn có {assignedRequests.length} yêu cầu kỹ thuật mới được Admin phân công!
              </h3>
              <p className="text-xs text-sky-900/90 mt-0.5 leading-relaxed">
                Yêu cầu: <strong className="font-bold">"{assignedRequests[0]?.title}"</strong> tại {assignedRequests[0]?.farmName || 'Trang trại'} ({assignedRequests[0]?.zoneName || 'Zone'})
                {assignedRequests.length > 1 ? ` và ${assignedRequests.length - 1} yêu cầu khác` : ''}.
              </p>
            </div>
          </div>
          <div className="flex items-center gap-2.5 w-full md:w-auto shrink-0">
            <Button
              size="sm"
              onClick={() => {
                const req = assignedRequests[0];
                const isInst = req.requestType === 'INSTALLATION' || req.requestType === 'INITIAL_SETUP';
                navigate(isInst ? '/technician/provisioning' : '/technician/maintenance');
              }}
              className="w-full sm:w-auto bg-sky-600 hover:bg-sky-500 text-white font-bold text-xs shadow-xs"
            >
              <CheckCircle2 size={14} className="mr-1.5" /> Tiếp nhận & Xử lý
            </Button>
          </div>
        </div>
      )}

      {/* KPI Cards */}
      <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4">
        <MetricCard
          title="Owner Đã Nghiệm Thu"
          value={`${acceptedByOwnerCount} Request`}
          unit="Đã ký nghiệm thu"
          subtext="Theo dữ liệu nghiệm thu hợp đồng"
          icon={<CheckSquare size={20} />}
          status="normal"
        />
        <MetricCard
          title="Yêu cầu Lắp đặt Mới"
          value={`${installationRequests.length} Request`}
          unit="Cần Chấm Node"
          subtext="Cấp phát Whitelist & Đặt Node"
          icon={<CpuIcon size={20} />}
          status="warning"
        />
        <MetricCard
          title="Yêu cầu Bảo trì / Repair"
          value={`${maintenanceRequests.length} Request`}
          unit="Cần xử lý"
          subtext="Sửa chữa & Hot-Swap phần cứng"
          icon={<Wrench size={20} />}
          status="warning"
        />
        <MetricCard
          title="Gateway LoRa Trực tuyến"
          value={`${gateways.filter((g: any) => g.status === 'ONLINE').length} / ${gateways.length}`}
          unit="Gateways"
          subtext="Sóng trung bình -78 dBm"
          icon={<Radio size={20} />}
          status="normal"
        />
      </div>

      {/* Requests Overview Table */}
      <div className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-4">
        <div className="flex items-center justify-between">
          <h3 className="text-sm font-bold text-slate-900 flex items-center gap-2">
            <Layers size={18} className="text-[#119653]" /> Tất cả Yêu cầu Thực địa (Lắp đặt & Bảo trì)
          </h3>
          <span className="text-xs text-slate-500 font-mono">Kỹ thuật viên chọn mục tương ứng để vào Chấm Node</span>
        </div>

        <div className="space-y-3">
          {requests.map(sr => {
            const isInst = sr.requestType === 'INSTALLATION' || sr.requestType === 'INITIAL_SETUP';

            return (
              <div key={sr.serviceRequestId} className="p-4 bg-slate-50 border border-slate-200 rounded-xl flex flex-col md:flex-row md:items-center justify-between gap-4 hover:border-slate-300 transition-all">
                <div className="space-y-1">
                  <div className="flex items-center gap-2">
                    <span className={`px-2 py-0.5 rounded text-[10px] font-bold ${
                      isInst ? 'bg-emerald-100 text-emerald-900 border border-emerald-300' : 'bg-amber-100 text-amber-900 border border-amber-300'
                    }`}>
                      {isInst ? '⚡ LẮP ĐẶT MỚI' : '🛠️ BẢO TRÌ'}
                    </span>
                    <ServiceRequestStatus request={sr} />
                    {sr.isAcceptedByOwner ? (
                      <span className="px-2 py-0.5 rounded bg-emerald-500 text-white font-bold text-[10px] flex items-center gap-1">
                        <CheckSquare size={11} /> OWNER ĐÃ NGHIỆM THU
                      </span>
                    ) : (
                      <span className="px-2 py-0.5 rounded bg-slate-200 text-slate-700 text-[10px] font-medium">
                        Chờ Owner Nghiệm Thu
                      </span>
                    )}
                  </div>
                  <h4 className="text-sm font-bold text-slate-900">{sr.title}</h4>
                  <p className="text-xs text-slate-600">{sr.description}</p>
                  <div className="text-[11px] text-slate-500 pt-1">
                    Nông trang: <strong className="text-slate-800">{sr.farmName} ({sr.zoneName})</strong> | Tiến độ: <strong className="text-emerald-700 font-bold">{sr.mappedNodesCount ?? 'Chưa tải'} Nodes đã chấm</strong>
                  </div>
                </div>

                <div className="flex items-center gap-2 shrink-0">
                  <Button
                    size="sm"
                    onClick={() => navigate(isInst ? '/technician/provisioning' : '/technician/maintenance')}
                    className={isInst ? 'bg-sky-600 hover:bg-sky-500 text-white font-bold' : 'bg-amber-600 hover:bg-amber-500 text-white font-bold'}
                  >
                    Xử lý & Chấm Node <ArrowUpRight size={14} className="ml-1" />
                  </Button>
                </div>
              </div>
            );
          })}
        </div>
      </div>
    </div>
  );
};
