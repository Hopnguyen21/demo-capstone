import React, { useState, useEffect, useMemo } from 'react';
import { MetricCard, StatusBadge } from '../../components/ui/BaseUI';
import { tenantService, farmService, deviceService, adminService } from '../../services';
import { AuditLog } from '../../types';
import { Building2, Sprout, Radio, Cpu, ShieldAlert, Activity, ArrowUpRight, Database, Server, Zap } from 'lucide-react';
import { AreaChart, Area, XAxis, YAxis, Tooltip, ResponsiveContainer } from 'recharts';

interface SystemHealthData {
  apiLatencyMs: number;
  memoryUsageBytes: number;
  totalMemoryBytes: number;
  activeTenantsCount: number;
  activeGatewaysCount: number;
  connectedNodesCount: number;
  totalTelemetryRows: number;
  mqttBrokerStatus: string;
  databaseStatus: string;
  lastCheckedAtUtc: string;
}

export const AdminDashboard: React.FC = () => {
  const [growthRange, setGrowthRange] = useState<'7d' | '30d' | '90d' | '12m' | 'all'>('30d');
  const [tenants, setTenants] = useState<any[]>([]);
  const [farms, setFarms] = useState<any[]>([]);
  const [gatewaysCount, setGatewaysCount] = useState(0);
  const [systemHealth, setSystemHealth] = useState<SystemHealthData | null>(null);
  const [auditLogs, setAuditLogs] = useState<AuditLog[]>([]);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    const fetchData = async () => {
      setLoading(true);
      try {
        const [tData, fData, healthData, logData] = await Promise.all([
          tenantService.getTenants().catch(() => []),
          farmService.getFarms().catch(() => []),
          adminService.getSystemHealth().catch(() => null),
          adminService.getAuditLogs().catch(() => [])
        ]);

        if (Array.isArray(tData)) setTenants(tData);
        if (Array.isArray(fData)) setFarms(fData);
        if (healthData) setSystemHealth(healthData);
        if (Array.isArray(logData)) setAuditLogs(logData.slice(0, 6));

        // Attempt gateway count
        if (Array.isArray(fData) && fData.length > 0) {
          const gwPromises = fData.map((f: any) => deviceService.getGateways(f.farmId || f.id).catch(() => []));
          const gwResults = await Promise.all(gwPromises);
          const totalGw = gwResults.reduce((acc, curr) => acc + (Array.isArray(curr) ? curr.length : 0), 0);
          setGatewaysCount(totalGw);
        }
      } catch (err) {
        console.error('Failed to load dashboard data:', err);
      } finally {
        setLoading(false);
      }
    };

    fetchData();
  }, []);

  // Real calculations
  const totalAreaM2 = useMemo(() => {
    return farms.reduce((acc, f) => acc + (Number(f.totalAreaM2) || 0), 0);
  }, [farms]);

  const activeTenantsCount = useMemo(() => {
    return tenants.filter(t => t.status === 'Active' || !t.status).length;
  }, [tenants]);

  const operatingFarmsCount = useMemo(() => {
    return farms.filter(f => f.status === 'Operating' || f.status === 'Active').length;
  }, [farms]);

  // Real growth chart data aggregated from actual database records
  const dynamicGrowthData = useMemo(() => {
    const now = Date.now();
    const validDates = [...tenants, ...farms]
      .map(item => new Date(item.createdAt || item.createdAtUtc || '').getTime())
      .filter(Number.isFinite);
    const earliest = validDates.length ? Math.min(...validDates) : now;
    const rangeMs = growthRange === '7d' ? 7 * 86400000 : growthRange === '30d' ? 30 * 86400000 : growthRange === '90d' ? 90 * 86400000 : growthRange === '12m' ? 365 * 86400000 : Math.max(now - earliest, 86400000);
    const start = growthRange === 'all' ? earliest : now - rangeMs;
    const bucketMs = growthRange === '7d' || growthRange === '30d' ? 86400000 : growthRange === '90d' ? 7 * 86400000 : 30 * 86400000;
    const points = Math.max(1, Math.ceil((now - start) / bucketMs));
    return Array.from({ length: points + 1 }, (_, index) => {
      const boundary = start + index * bucketMs;
      return {
        month: new Date(boundary).toLocaleDateString('vi-VN', { day: '2-digit', month: '2-digit' }),
        tenants: tenants.filter(item => new Date(item.createdAt || item.createdAtUtc || '').getTime() <= boundary).length,
        farms: farms.filter(item => new Date(item.createdAt || item.createdAtUtc || '').getTime() <= boundary).length,
      };
    });
  }, [tenants, farms, growthRange]);

  const memoryPercent = useMemo(() => {
    if (!systemHealth || !systemHealth.totalMemoryBytes) return 0;
    return Math.max(5, Math.round((systemHealth.memoryUsageBytes / systemHealth.totalMemoryBytes) * 100));
  }, [systemHealth]);

  const memoryMb = useMemo(() => {
    if (!systemHealth || !systemHealth.memoryUsageBytes) return 0;
    return Math.round(systemHealth.memoryUsageBytes / (1024 * 1024));
  }, [systemHealth]);

  const totalMemoryGb = useMemo(() => {
    if (!systemHealth || !systemHealth.totalMemoryBytes) return 0;
    return (systemHealth.totalMemoryBytes / (1024 * 1024 * 1024)).toFixed(0);
  }, [systemHealth]);

  return (
    <div className="space-y-6">
      {/* Top Banner */}
      <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-4 px-4 py-4 sm:px-6 bg-gradient-to-r from-emerald-50 via-white to-slate-50 border border-emerald-200/80 rounded-2xl shadow-xs">
        <div>
          <h1 className="text-xl sm:text-2xl font-bold text-slate-900">Platform Admin Management Console</h1>
        </div>
        <div className="flex items-center gap-3 self-start sm:self-center shrink-0">
          <StatusBadge status="ACTIVE" label="SaaS Platform Operational" />
        </div>
      </div>

      {/* KPI Cards Grid - DỮ LIỆU THẬT TỪ DATABASE */}
      <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4">
        {/* Card 1: Tenants */}
        <MetricCard
          title="Tổng người thuê (Tenants)"
          value={tenants.length}
          unit="Tổ chức"
          subtext={`${activeTenantsCount}/${tenants.length} tổ chức đang hoạt động`}
          icon={<Building2 size={20} />}
          trend="up"
          trendValue={`${activeTenantsCount} Active`}
        />

        {/* Card 2: Farms */}
        <MetricCard
          title="Nông trang trên sàn"
          value={farms.length}
          unit="Trang trại"
          subtext={`Tổng diện tích: ${(totalAreaM2 / 10000).toFixed(1)} ha (${totalAreaM2.toLocaleString('vi-VN')} m²)`}
          icon={<Sprout size={20} />}
          trend="up"
          trendValue={`${operatingFarmsCount} Đang canh tác`}
        />

        {/* Card 3: Gateway / IoT Nodes */}
        <MetricCard
          title="Thiết bị & Trạm IoT"
          value={systemHealth?.connectedNodesCount ?? 0}
          unit="Trạm & Node"
          subtext={`${gatewaysCount} Gateway`}
          icon={<Radio size={20} />}
          trend="neutral"
          trendValue={systemHealth?.mqttBrokerStatus || 'Online'}
        />

        {/* Card 4: Telemetry Readings */}
        <MetricCard
          title="Dữ liệu Cảm biến Thu thập"
          value={systemHealth?.totalTelemetryRows.toLocaleString('vi-VN') ?? '0'}
          unit="Bản ghi"
          subtext="PostgreSQL/TimescaleDB"
          icon={<Activity size={20} />}
          trend="up"
          trendValue={systemHealth?.databaseStatus || 'Unavailable'}
        />
      </div>

      {/* Charts Section */}
      <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
        {/* Tăng trưởng thực tế */}
        <div className="lg:col-span-2 p-5 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-4">
          <div className="flex items-center justify-between">
            <div>
              <h3 className="text-sm font-bold text-slate-900">Tăng trưởng Người thuê & Trang trại</h3>
              <p className="text-xs text-slate-500">Số lượng SaaS Tenants và Trang trại kích hoạt theo thời gian thực tế</p>
            </div>
            <div className="flex gap-1 rounded-lg border border-slate-200 p-1">
              {([['7d', '7 ngày'], ['30d', '30 ngày'], ['90d', '90 ngày'], ['12m', '12 tháng'], ['all', 'Toàn thời gian']] as const).map(([value, label]) => (
                <button key={value} type="button" onClick={() => setGrowthRange(value)} className={`rounded-md px-2 py-1 text-[11px] ${growthRange === value ? 'bg-emerald-600 text-white' : 'text-slate-600 hover:bg-slate-100'}`}>{label}</button>
              ))}
            </div>
          </div>
          <div className="h-64">
            <ResponsiveContainer width="100%" height="100%">
              <AreaChart data={dynamicGrowthData}>
                <XAxis dataKey="month" stroke="#64748b" fontSize={11} />
                <YAxis stroke="#64748b" fontSize={11} domain={[0, 'auto']} />
                <Tooltip contentStyle={{ backgroundColor: '#ffffff', borderColor: '#e2e8f0', color: '#0f172a', borderRadius: '8px', boxShadow: '0 4px 12px rgba(0,0,0,0.1)' }} />
                <Area type="monotone" dataKey="farms" stroke="#119653" fill="#119653" fillOpacity={0.15} name="Trang trại" />
                <Area type="monotone" dataKey="tenants" stroke="#0284c7" fill="#0284c7" fillOpacity={0.15} name="Tenants (Tổ chức)" />
              </AreaChart>
            </ResponsiveContainer>
          </div>
        </div>

        {/* System Resource Health Widget - DỮ LIỆU THẬT TỪ HỆ THỐNG */}
        <div className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-4">
          <div className="flex items-center justify-between">
            <div>
              <h3 className="text-sm font-bold text-slate-900 flex items-center gap-1.5">
                <Server size={15} className="text-[#119653]" />
                <span>Sức khỏe Hạ tầng Máy chủ</span>
              </h3>
              <span className="text-[11px] text-slate-500">Giám sát theo thời gian thực (.NET & DB)</span>
            </div>
            <span className="w-2.5 h-2.5 rounded-full bg-emerald-500 animate-ping" />
          </div>
          
          <div className="space-y-3.5 pt-1">
            {/* EMQX MQTT */}
            <div>
              <div className="flex justify-between text-xs text-slate-700 mb-1 font-medium">
                <span className="flex items-center gap-1">
                  <Radio size={12} className="text-[#119653]" /> EMQX MQTT Broker
                </span>
                <span className="text-emerald-800 font-mono font-bold">
                  {systemHealth?.mqttBrokerStatus || 'Unavailable'} • {systemHealth?.connectedNodesCount ?? 0} Nodes
                </span>
              </div>
              <div className="w-full h-2 bg-slate-100 rounded-full overflow-hidden border border-slate-200">
                <div className="h-full bg-[#119653] transition-all duration-500" style={{ width: systemHealth?.mqttBrokerStatus === 'Online' ? '100%' : '0%' }} />
              </div>
            </div>

            {/* TimescaleDB Storage & Telemetry */}
            <div>
              <div className="flex justify-between text-xs text-slate-700 mb-1 font-medium">
                <span className="flex items-center gap-1">
                  <Database size={12} className="text-sky-600" /> PostgreSQL & TimescaleDB
                </span>
                <span className="text-sky-700 font-mono font-bold">
                  {systemHealth?.totalTelemetryRows.toLocaleString('vi-VN') ?? '0'} rows • {systemHealth?.databaseStatus || 'Unavailable'}
                </span>
              </div>
              <div className="w-full h-2 bg-slate-100 rounded-full overflow-hidden border border-slate-200">
                <div className="h-full bg-sky-500 transition-all duration-500" style={{ width: systemHealth?.databaseStatus === 'Healthy' ? '100%' : '0%' }} />
              </div>
            </div>

            {/* Server RAM */}
            <div>
              <div className="flex justify-between text-xs text-slate-700 mb-1 font-medium">
                <span className="flex items-center gap-1">
                  <Cpu size={12} className="text-purple-600" /> Bộ nhớ RAM Máy chủ (.NET)
                </span>
                <span className="text-purple-700 font-mono font-bold">
                  {memoryMb} MB / {totalMemoryGb} GB ({memoryPercent}%)
                </span>
              </div>
              <div className="w-full h-2 bg-slate-100 rounded-full overflow-hidden border border-slate-200">
                <div className="h-full bg-purple-500 transition-all duration-500" style={{ width: `${memoryPercent}%` }} />
              </div>
            </div>

            {/* API Latency */}
            <div>
              <div className="flex justify-between text-xs text-slate-700 mb-1 font-medium">
                <span className="flex items-center gap-1">
                  <Zap size={12} className="text-amber-600" /> Độ trễ phản hồi Web API
                </span>
                <span className="text-emerald-800 font-mono font-bold">
                  {systemHealth?.apiLatencyMs ?? 0} ms
                </span>
              </div>
              <div className="w-full h-2 bg-slate-100 rounded-full overflow-hidden border border-slate-200">
                <div className="h-full bg-emerald-500 transition-all duration-500" style={{ width: `${Math.min(100, (systemHealth?.apiLatencyMs ?? 0) / 2)}%` }} />
              </div>
            </div>
          </div>
        </div>
      </div>

      {/* Global Audit Logs Preview - DỮ LIỆU THẬT */}
      <div className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-4">
        <div className="flex items-center justify-between">
          <h3 className="text-sm font-bold text-slate-900 flex items-center gap-2">
            <ShieldAlert size={16} className="text-rose-600" /> Nhật ký Hoạt động Toàn sàn (Platform Audit Log)
          </h3>
          <a href="/admin/audit-logs" className="text-xs text-[#119653] font-semibold hover:underline flex items-center gap-1">
            Xem tất cả ({auditLogs.length} sự kiện gần nhất) <ArrowUpRight size={13} />
          </a>
        </div>

        <div className="divide-y divide-slate-100">
          {auditLogs.length === 0 ? (
            <div className="py-6 text-center text-xs text-slate-400 italic">
              Chưa có nhật ký hoạt động nào gần đây.
            </div>
          ) : (
            auditLogs.map((log, index) => {
              const logId = log.id || log.auditLogId || `audit-${index}`;
              const userName = log.actorName || log.userName || 'Hệ thống';
              const userRole = log.actorRole || log.userRole || 'System';
              const createdAt = log.createdAtUtc || log.createdAt;
              const formattedDate = createdAt ? new Date(createdAt).toLocaleString('vi-VN') : '-';
              const initial = (userName?.trim()?.charAt(0) || 'H').toUpperCase();

              return (
                <div key={logId} className="py-3 flex items-center justify-between text-xs">
                  <div className="flex items-center gap-3">
                    <div className="w-8 h-8 rounded-xl bg-emerald-50 flex items-center justify-center font-bold text-[#119653] border border-emerald-200 shrink-0">
                      {initial}
                    </div>
                    <div>
                      <div className="font-semibold text-slate-900">
                        {log.action} <span className="font-normal text-slate-500">bởi</span> {userName} <span className="text-[11px] text-emerald-700 font-mono">({userRole})</span>
                      </div>
                      <div className="text-[11px] text-slate-500 mt-0.5">{log.details || '-'}</div>
                    </div>
                  </div>
                  <div className="text-right shrink-0">
                    <span className="text-slate-400 block font-mono text-[11px]">{formattedDate}</span>
                  </div>
                </div>
              );
            })
          )}
        </div>
      </div>
    </div>
  );
};
