import { PageHeader, pageTitleClassName } from "../../components/ui/PageHeader";
import React, { useEffect, useState } from 'react';
import { Activity, CheckCircle2, ChevronDown, CircleAlert, Cpu, Radio, RefreshCw, ShieldCheck } from 'lucide-react';
import { Button, StatusBadge } from '../../components/ui/BaseUI';
import { deviceService } from '../../services';

/** Read-only Gateway operations after Hardware Preparation. */
export const GatewaysPage: React.FC = () => {
  const [gateways, setGateways] = useState<any[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');
  const [details, setDetails] = useState<Record<string, any>>({});
  const [inspecting, setInspecting] = useState<Record<string, boolean>>({});
  const [expanded, setExpanded] = useState<Record<string, boolean>>({});

  const load = async () => {
    setLoading(true); setError('');
    try {
      const requests = await deviceService.getTechnicianDeploymentRequests().catch(() => []);
      const farmIds = [...new Set((Array.isArray(requests) ? requests : []).map((x: any) => x.farmId).filter(Boolean))] as string[];
      const result = (await Promise.all(farmIds.map(id => deviceService.getGateways(id).catch(() => [])))).flat();
      setGateways(result.filter((x: any, i: number, a: any[]) => a.findIndex((y: any) => (y.gatewayId || y.id) === (x.gatewayId || x.id)) === i));
    } catch (e: any) { setError(e?.response?.data?.detail || e?.message || 'Không tải được danh sách Gateway.'); }
    finally { setLoading(false); }
  };
  useEffect(() => {
    void load();
    const timer = window.setInterval(() => { void load(); }, 15000);
    return () => window.clearInterval(timer);
  }, []);

  const inspect = async (gateway: any) => {
    const id = gateway.gatewayId || gateway.id;
    if (!id) return;
    setInspecting(prev => ({ ...prev, [id]: true }));
    const config = await deviceService.getGatewayFirmwareConfig(id).catch(() => null);
    setDetails(prev => ({ ...prev, [id]: { config } }));
    setExpanded(prev => ({ ...prev, [id]: true }));
    setInspecting(prev => ({ ...prev, [id]: false }));
  };

  const hasHeartbeat = (gateway: any) => {
    if (!gateway?.lastSeenAtUtc) return false;
    const lastSeen = Date.parse(gateway.lastSeenAtUtc);
    if (!Number.isFinite(lastSeen)) return false;
    const intervalMs = Math.max(15, Number(gateway.heartbeatIntervalSeconds || 15)) * 1000;
    return Date.now() - lastSeen <= intervalMs;
  };

  const onlineCount = gateways.filter(hasHeartbeat).length;
  const provisionedCount = gateways.filter(x => String(x.status).toLowerCase() === 'provisioned').length;
  const configuredCount = gateways.filter(x => x.configVersion > 0 || x.configuredAtUtc).length;
  const metrics = [
    { label: 'Đã đăng ký', value: gateways.length, icon: Radio, color: 'text-slate-700', iconStyle: 'bg-slate-100 text-slate-600' },
    { label: 'Trực tuyến', value: onlineCount, icon: Activity, color: 'text-emerald-700', iconStyle: 'bg-emerald-50 text-emerald-600' },
    { label: 'Đã provision', value: provisionedCount, icon: CheckCircle2, color: 'text-blue-700', iconStyle: 'bg-blue-50 text-blue-600' },
    { label: 'Có cấu hình', value: configuredCount, icon: Cpu, color: 'text-violet-700', iconStyle: 'bg-violet-50 text-violet-600' },
  ];

  return <div className="max-w-7xl mx-auto pb-10 space-y-6">
    <PageHeader>
      <div className="flex items-start gap-3">
        <div className="hidden sm:flex w-11 h-11 shrink-0 items-center justify-center rounded-xl bg-emerald-50 text-emerald-700"><Radio size={21} /></div>
        <div>
          <h1 className={pageTitleClassName}>Gateway ESP32</h1>
          <p className="text-sm text-slate-500 mt-1">Quản lý thiết bị Gateway, trạng thái hoạt động và cấu hình.</p>
        </div>
      </div>
      <Button variant="outline" onClick={() => void load()} disabled={loading} className="shrink-0"><RefreshCw size={14} className={`mr-1.5 ${loading ? 'animate-spin' : ''}`} />{loading ? 'Đang tải' : 'Làm mới'}</Button>
    </PageHeader>

    {error && <div className="flex items-start gap-2 p-3.5 rounded-xl bg-rose-50 border border-rose-200 text-rose-700 text-sm"><CircleAlert size={17} className="mt-0.5 shrink-0" />{error}</div>}

    <section aria-label="Tổng quan Gateway" className="grid grid-cols-2 xl:grid-cols-4 gap-3">
      {metrics.map(({ label, value, icon: Icon, color, iconStyle }) => <div key={label} className="bg-white border border-slate-200 rounded-2xl p-4 sm:p-5 shadow-sm">
        <div className="flex items-center justify-between gap-2"><span className="text-xs sm:text-sm text-slate-500">{label}</span><span className={`w-9 h-9 rounded-xl flex items-center justify-center ${iconStyle}`}><Icon size={17} /></span></div>
        <div className={`text-2xl sm:text-3xl font-bold tracking-tight mt-2 ${color}`}>{value}</div>
      </div>)}
    </section>

    <section className="bg-white border border-slate-200 rounded-2xl overflow-hidden shadow-sm">
      <div className="px-4 py-4 sm:px-5 border-b border-slate-200 flex flex-col sm:flex-row sm:items-center sm:justify-between gap-2">
        <div><h2 className="font-semibold text-slate-900">Danh sách Gateway</h2><p className="text-xs text-slate-500 mt-1">Trạng thái cập nhật tự động mỗi 15 giây</p></div>
        <span className="inline-flex items-center self-start sm:self-auto rounded-full bg-slate-100 px-2.5 py-1 text-xs font-medium text-slate-600">{gateways.length} thiết bị</span>
      </div>

      {gateways.length === 0 ? <div className="px-5 py-14 text-center">
        <span className="mx-auto w-12 h-12 rounded-2xl bg-slate-100 text-slate-400 flex items-center justify-center"><Radio size={22} /></span>
        <p className="mt-3 text-sm font-medium text-slate-700">{loading ? 'Đang tải Gateway…' : 'Chưa có Gateway đã đăng ký'}</p>
        <p className="mt-1 text-xs text-slate-500">Gateway sẽ xuất hiện tại đây sau khi enrollment hoàn tất.</p>
      </div> : <div className="overflow-x-auto">
        <table className="w-full min-w-[800px] text-left text-sm">
          <thead className="border-b border-slate-200 bg-slate-50 text-xs font-medium text-slate-500">
            <tr>
              <th scope="col" className="px-5 py-3 font-medium">Thiết bị</th>
              <th scope="col" className="px-4 py-3 font-medium">Trạng thái</th>
              <th scope="col" className="px-4 py-3 font-medium">Firmware</th>
              <th scope="col" className="px-4 py-3 font-medium">Cấu hình</th>
              <th scope="col" className="px-4 py-3 font-medium">Liên lạc gần nhất</th>
              <th scope="col" className="px-5 py-3 text-right font-medium">Thao tác</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {gateways.map((gateway: any) => {
              const id = gateway.gatewayId || gateway.id;
              const detail = details[id];
              const online = hasHeartbeat(gateway);
              const lastSeen = gateway.lastSeenAtUtc && Number.isFinite(Date.parse(gateway.lastSeenAtUtc)) ? new Date(gateway.lastSeenAtUtc) : null;
              const nodeCount = detail?.config?.nodes?.length;
              return <React.Fragment key={id}>
                <tr className={`transition-colors hover:bg-slate-50/70 ${expanded[id] ? 'bg-slate-50/50' : ''}`}>
                  <td className="px-5 py-5">
                    <div className="flex items-center gap-3">
                      <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-lg bg-slate-100 text-slate-500"><Radio size={19} /></span>
                      <div className="min-w-0">
                        <p className="font-semibold text-slate-900 break-all">{gateway.gatewaySerial || gateway.serialNumber || 'Gateway ESP32'}</p>
                        <p className="mt-1 font-mono text-[11px] text-slate-500">{gateway.macAddress || 'Chưa có địa chỉ MAC'}</p>
                      </div>
                    </div>
                  </td>
                  <td className="px-4 py-5 whitespace-nowrap"><StatusBadge status={online ? 'Online' : lastSeen ? 'Offline' : 'Unknown'} label={online ? 'Trực tuyến' : lastSeen ? 'Ngoại tuyến' : 'Chưa kết nối'} /></td>
                  <td className="px-4 py-5 text-slate-700">{gateway.firmwareVersion || '—'}</td>
                  <td className="px-4 py-5"><span className="inline-flex rounded-md bg-slate-100 px-2 py-1 text-xs font-medium text-slate-600">{gateway.configVersion > 0 ? `v${gateway.configVersion}` : 'Chưa cấu hình'}</span></td>
                  <td className="px-4 py-5 whitespace-nowrap text-xs">
                    {lastSeen ? <><p className="font-medium text-slate-700">{lastSeen.toLocaleTimeString('vi-VN')}</p><p className="mt-1 text-slate-500">{lastSeen.toLocaleDateString('vi-VN')}</p></> : <span className="text-slate-400">Chưa ghi nhận</span>}
                  </td>
                  <td className="px-5 py-5 text-right">
                    <Button size="sm" variant="ghost" disabled={Boolean(inspecting[id])} aria-expanded={Boolean(expanded[id])} aria-controls={`gateway-detail-${id}`} className="min-h-9 whitespace-nowrap text-emerald-700 hover:bg-emerald-50" onClick={() => {
                      if (expanded[id]) setExpanded(prev => ({ ...prev, [id]: false }));
                      else void inspect(gateway);
                    }}>
                      {inspecting[id] ? 'Đang tải…' : expanded[id] ? 'Thu gọn' : 'Chi tiết'}
                      <ChevronDown size={15} className={`ml-1.5 transition-transform ${expanded[id] ? 'rotate-180' : ''}`} />
                    </Button>
                  </td>
                </tr>
                {detail && expanded[id] && <tr id={`gateway-detail-${id}`}>
                  <td colSpan={6} className="bg-slate-50/70 px-5 py-4">
                    <div className="flex items-center gap-3 text-sm" aria-live="polite">
                      <ShieldCheck size={18} className="shrink-0 text-emerald-600" />
                      <span className="font-medium text-slate-700">Cấu hình thiết bị</span>
                      <span className="h-4 w-px bg-slate-200" />
                      <span className="text-slate-500">{nodeCount == null ? 'Không tải được cấu hình. Thu gọn và mở lại để thử lại.' : `${nodeCount} node đã khai báo`}</span>
                    </div>
                  </td>
                </tr>}
              </React.Fragment>;
            })}
          </tbody>
        </table>
      </div>}

    </section>
  </div>;
};
