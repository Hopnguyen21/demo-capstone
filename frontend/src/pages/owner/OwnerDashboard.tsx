import { PageHeader, pageTitleClassName } from "../../components/ui/PageHeader";
import { zoneCropLabel, zoneStageLabel } from '../../utils/zoneCrop';
import React, { useState, useEffect } from 'react';
import { useNavigate } from 'react-router-dom';
import { useAuth } from '@/app/providers/AuthContext';
import {
  farmService, fieldService, zoneService, deviceService,
  alertService, supportService, telemetryService, aiService, zoneContractService
} from '../../services';
import { useBusinessParameters } from '../../services/businessParameters';
import { openMeteoService } from '../../services/openMeteoService';
import { Farm, Field, Zone, Alert, ExpiringContractAlert } from '../../types';
import {
  Activity, AlertTriangle, ArrowRight, ArrowUpRight, BellRing, Bot, Building2, Cpu,
  FileText, Flame, Gauge, MapPin, Plus, RefreshCw, Sprout,
} from 'lucide-react';
import { StatusBadge, Button } from '../../components/ui/BaseUI';

const metricLabels: Record<string, string> = {
  temperature: 'Nhiệt độ không khí',
  soilmoisture: 'Độ ẩm đất',
  airhumidity: 'Độ ẩm không khí',
  ph: 'Độ pH',
  lightintensity: 'Cường độ ánh sáng',
  ec: 'Độ dẫn điện',
};
const metricCodes = Object.keys(metricLabels);
const needsDepreciationReview = (item: { depreciationStatus?: string }) =>
  item.depreciationStatus === 'ExpiringSoon' || item.depreciationStatus === 'FullyDepreciated';
const formatVnd = (value?: number) => value == null ? '—' : `${value.toLocaleString('vi-VN')} đ`;

export const OwnerDashboard: React.FC = () => {
  const navigate = useNavigate();
  const { contractExpiryWarningDays } = useBusinessParameters();
  const { farms: authFarms, zones: authZones, selectedFarmId, selectedZoneId, setSelectedFarmId, setSelectedZoneId } = useAuth();

  const [farms, setFarms] = useState<Farm[]>([]);
  const [fields, setFields] = useState<Field[]>([]);
  const [zones, setZones] = useState<Zone[]>([]);
  const [nodes, setNodes] = useState<{ status?: string }[] | null>(null);
  const [alerts, setAlerts] = useState<Alert[]>([]);
  const [weatherData, setWeatherData] = useState<{ farmId: string; temperature?: number; humidity?: number; precipitationProbability?: number; lastUpdatedAtUtc?: string } | null>(null);
  const [alertsUnavailable, setAlertsUnavailable] = useState(false);
  const [latestTelemetry, setLatestTelemetry] = useState<Record<string, any>>({});
  const [activeRecommendation, setActiveRecommendation] = useState<any>(null);
  const [expiringContracts, setExpiringContracts] = useState<ExpiringContractAlert[]>([]);
  const [allContracts, setAllContracts] = useState<any[]>([]);
  const [depreciations, setDepreciations] = useState<any[]>([]);
  const [loadedFarmId, setLoadedFarmId] = useState<string>();
  const [isLoading, setIsLoading] = useState(true);

  // Selected Farm for Dashboard Scope
  const availableFarms = farms.length > 0 ? farms : authFarms;
  const activeFarm = availableFarms.find(farm => farm.farmId === selectedFarmId) ?? availableFarms[0];
  const farmId = activeFarm?.farmId;
  const [refreshKey, setRefreshKey] = useState(0);

  useEffect(() => {
    let active = true;
    setIsLoading(true);
    setFields([]);
    setNodes(null);
    setAlerts([]);
    setAlertsUnavailable(false);
    setExpiringContracts([]);
    setAllContracts([]);
    setDepreciations([]);
    setWeatherData(null);

    const load = async () => {
      try {
        const [farmsData, zonesData] = await Promise.all([
          farmService.getFarms().catch(() => authFarms),
          zoneService.getZones().catch(() => authZones),
        ]);
        if (!active) return;
        setFarms(Array.isArray(farmsData) ? farmsData : []);
        setZones(zonesData);
        if (!farmId) return;

        const [farmFields, farmAlerts, expiring, contracts, depreciation, weather, farmDevices] = await Promise.all([
          fieldService.getFields(farmId),
          alertService.getFarmAlerts(farmId).catch(() => null),
          zoneContractService.getExpiringContracts(farmId).catch(() => []),
          zoneContractService.getContractsByFarm(farmId).catch(() => []),
          zoneContractService.getDepreciationsByFarm(farmId).catch(() => []),
          supportService.getWeather(farmId).catch(() => null),
          deviceService.getFarmDevices(farmId).catch(() => null),
        ]);
        if (!active) return;

        setFields(farmFields);
        setAlerts(farmAlerts ?? []);
        setAlertsUnavailable(farmAlerts === null);
        setExpiringContracts(expiring);
        setAllContracts(contracts);
        setDepreciations(depreciation);
        setNodes(farmDevices);
        setLoadedFarmId(farmId);

        if (weather && [weather.temperature, weather.humidity, weather.precipitationProbability].some(Number.isFinite)) {
          setWeatherData({ ...weather, farmId });
          return;
        }

        const targetFarm = (Array.isArray(farmsData) ? farmsData : [])
          .find(farm => farm.farmId === farmId) ?? authFarms.find(farm => farm.farmId === farmId);
        if (!targetFarm) return;
        const { latitude, longitude } = targetFarm;
        if (typeof latitude !== 'number' || !Number.isFinite(latitude) || Math.abs(latitude) > 90 ||
            typeof longitude !== 'number' || !Number.isFinite(longitude) || Math.abs(longitude) > 180) return;

        const forecast = await openMeteoService.fetchLandWeather(latitude, longitude, targetFarm.name)
          .catch(() => null);
        if (active && forecast?.current) {
          setWeatherData({
            farmId,
            temperature: forecast.current.temperature,
            humidity: forecast.current.humidity,
            precipitationProbability: forecast.daily[0]?.rainProbabilityMaxPercent,
            lastUpdatedAtUtc: forecast.fetchedAt,
          });
        }
      } finally {
        if (active) setIsLoading(false);
      }
    };

    void load().catch(console.error);
    return () => { active = false; };
  }, [farmId, refreshKey, authFarms, authZones]);

  // Derived metrics for active farm
  const farmFields = activeFarm && loadedFarmId === farmId ? fields.filter(fd => fd.farmId === activeFarm.farmId) : [];
  const farmZones = activeFarm && loadedFarmId === farmId ? zones.filter(z => z.farmId === activeFarm.farmId || farmFields.some(fd => fd.fieldId === z.fieldId)) : [];
  const activeZones = farmZones;

  const aiZoneId = selectedZoneId && activeZones.some(zone => zone.zoneId === selectedZoneId)
    ? selectedZoneId
    : activeZones[0]?.zoneId || '';

  useEffect(() => {
    let active = true;
    setLatestTelemetry({});
    if (!aiZoneId) return () => { active = false; };
    const fetchLatest = () => telemetryService.getRealtime(aiZoneId)
      .then(data => {
        if (!active || !Array.isArray(data?.metrics)) return;
        const freshMetrics: Record<string, any> = {};
        data.metrics.filter((metric: any) => metric.isFresh === true).forEach((metric: any) => {
          const rawCode = String(metric.parameterCode);
          const key = metricCodes[Number(rawCode)] ?? rawCode.replace(/_/g, '').toLowerCase();
          freshMetrics[key] = metric;
        });
        setLatestTelemetry(freshMetrics);
      })
      .catch(() => { if (active) setLatestTelemetry({}); });
    void fetchLatest();
    const timer = window.setInterval(fetchLatest, 10000);
    return () => { active = false; window.clearInterval(timer); };
  }, [aiZoneId, refreshKey]);

  useEffect(() => {
    let active = true;
    setActiveRecommendation(null);
    if (!aiZoneId) return () => { active = false; };
    aiService.getMessages(aiZoneId)
      .then(history => {
        if (!active || !Array.isArray(history)) return;
        const now = new Date().toISOString();
        const latest = history
          .filter((item: any) => item.isActionable && item.proposedAction && item.status?.toLowerCase() === 'ready' && (!item.validUntilUtc || item.validUntilUtc > now))
          .sort((a: any, b: any) => new Date(b.createdAtUtc || 0).getTime() - new Date(a.createdAtUtc || 0).getTime())[0];
        setActiveRecommendation(latest || null);
      })
      .catch(() => { if (active) setActiveRecommendation(null); });
    return () => { active = false; };
  }, [aiZoneId, refreshKey]);

  const totalFarmArea = activeFarm?.totalAreaM2 ?? activeFarm?.areaM2;
  const onlineNodesCount = nodes?.filter(node => node.status?.toLowerCase() === 'online').length;
  const openAlerts = alerts.filter(alert => alert.status === 'OPEN');
  const recentAlerts = [...alerts].sort((a, b) => Date.parse(b.triggeredAt) - Date.parse(a.triggeredAt));

  const weather = weatherData?.farmId === farmId ? weatherData : null;

  const metricStatus = (status?: string) => {
    if (status === 'Normal') return 'Trong ngưỡng';
    if (status === 'Below') return 'Thấp hơn ngưỡng';
    if (status === 'Above') return 'Vượt ngưỡng';
    return 'Chưa có ngưỡng';
  };

  return (
    <div className="space-y-6">
      <PageHeader>
        <h1 className={pageTitleClassName}>Tổng quan trang trại</h1>
        <div className="flex flex-wrap items-center gap-2">
          <Button variant="outline" onClick={() => setRefreshKey(key => key + 1)} disabled={isLoading}>
            <RefreshCw size={15} className={isLoading ? 'mr-2 animate-spin' : 'mr-2'} /> Làm mới
          </Button>
        </div>
      </PageHeader>

      {activeFarm ? (
        <section className="rounded-2xl border border-emerald-200 bg-gradient-to-r from-emerald-100 via-emerald-50 to-white p-5 shadow-sm sm:p-6">
          <div className="flex flex-wrap items-start justify-between gap-5">
            <div className="flex items-start gap-3">
              <span className="rounded-xl bg-emerald-700 p-3 text-white"><Building2 size={22} /></span>
              <div>
                <p className="text-sm font-bold text-emerald-900">Trang trại đang xem</p>
                <h2 className="text-2xl font-extrabold tracking-tight text-slate-950 sm:text-3xl">{activeFarm.name}</h2>
                {(activeFarm.address || activeFarm.locationText) && (
                  <p className="mt-1 flex items-start gap-1 text-sm font-medium text-slate-700">
                    <MapPin size={15} className="mt-0.5 shrink-0" /> {activeFarm.address || activeFarm.locationText}
                  </p>
                )}
              </div>
            </div>
            <div className="flex w-full flex-wrap items-end gap-2 sm:w-auto">
              <label className="flex min-w-52 flex-1 flex-col gap-1 text-sm font-medium text-emerald-900">
                <span className="sr-only">Chọn trang trại</span>
                <select
                  aria-label="Chọn trang trại"
                  value={farmId}
                  onChange={event => {
                    setSelectedZoneId('');
                    setSelectedFarmId(event.target.value);
                  }}
                  className="w-full rounded-lg border border-emerald-400 bg-white px-3 py-2 font-bold text-slate-950 shadow-sm focus:outline-none focus:ring-2 focus:ring-emerald-600"
                >
                  {availableFarms.map(farm => <option key={farm.farmId} value={farm.farmId}>{farm.name}</option>)}
                </select>
              </label>
              <Button variant="outline" onClick={() => navigate('/owner/farms')}>Quản lý trang trại</Button>
            </div>
          </div>
          <div className="mt-4 border-t border-emerald-200 pt-3">
            <p className="text-xs font-semibold text-emerald-900">
              Thời tiết Open-Meteo{weather?.lastUpdatedAtUtc ? ` · cập nhật ${new Date(weather.lastUpdatedAtUtc).toLocaleString('vi-VN')}` : ''}
            </p>
            {weather ? (
              <dl className="mt-2 flex flex-wrap gap-4 text-sm text-slate-700">
                {weather.temperature != null && <div><dt>Nhiệt độ không khí</dt><dd className="font-semibold">{weather.temperature}°C</dd></div>}
                {weather.humidity != null && <div><dt>Độ ẩm không khí</dt><dd className="font-semibold">{weather.humidity}%</dd></div>}
                {weather.precipitationProbability != null && <div><dt>Khả năng mưa dự báo hôm nay</dt><dd className="font-semibold">{weather.precipitationProbability}%</dd></div>}
              </dl>
            ) : (
              <p className="mt-1 text-sm text-slate-600">Chưa có dữ liệu thời tiết cho trang trại này.</p>
            )}
          </div>
        </section>
      ) : !isLoading && (
        <Button onClick={() => navigate('/owner/farms/create')}><Plus size={16} className="mr-2" /> Tạo trang trại</Button>
      )}

      {farmId && loadedFarmId !== farmId && (
        <p role="status" className="text-sm text-slate-600">
          {isLoading ? 'Đang tải dữ liệu trang trại…' : 'Không tải được dữ liệu trang trại.'}
        </p>
      )}
      <div hidden={!farmId || loadedFarmId !== farmId} className="space-y-6">
      {/* ─── EXPIRING CONTRACTS REMINDER BANNER (FEEDBACK REQUIREMENT 4) ─── */}
      {expiringContracts.length > 0 && (
        <div className="p-4 sm:p-5 bg-gradient-to-r from-amber-500/15 via-orange-500/10 to-amber-500/5 border-2 border-amber-400 rounded-2xl shadow-sm space-y-3 animate-in fade-in duration-300">
          <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-3">
            <div className="flex items-center gap-3">
              <div className="w-10 h-10 rounded-xl bg-amber-500 text-white flex items-center justify-center shrink-0 shadow-xs animate-pulse">
                <BellRing size={20} />
              </div>
              <div>
                <h3 className="text-sm sm:text-base font-bold text-amber-950 flex items-center gap-2">
                  <span>NHẮC NHỞ: CÓ {expiringContracts.length} HỢP ĐỒNG SẮP HẾT HẠN (CẦN XỬ LÝ)</span>
                  <span className="rounded-full border border-amber-300 bg-amber-200 px-2 py-0.5 text-[10px] font-black text-amber-900">
                    Cảnh báo trước {contractExpiryWarningDays} ngày
                  </span>
                </h3>
                <p className="text-xs text-amber-900/80 mt-0.5">
                  Các hợp đồng phân khu Zone chuẩn bị hết hạn sử dụng thiết bị & dịch vụ. Vui lòng gia hạn hoặc tạo hợp đồng tái ký mới để đảm bảo tính liên tục vận hành.
                </p>
              </div>
            </div>
            <button
              onClick={() => navigate('/owner/farms')}
              className="px-3.5 py-2 bg-amber-600 hover:bg-amber-700 text-white text-xs font-bold rounded-xl shadow-xs flex items-center gap-1.5 transition-all self-start sm:self-center shrink-0 cursor-pointer"
            >
              <FileText size={14} /> Quản lý Hợp đồng khu vực <ArrowRight size={14} />
            </button>
          </div>

          <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-3 pt-1">
            {expiringContracts.map(item => (
              <div
                key={item.contractId}
                onClick={() => navigate('/owner/farms', { state: { zoneId: item.zoneId, farmId: item.farmId, openContract: true } })}
                className="p-3.5 bg-white border border-amber-200 hover:border-amber-500 rounded-xl space-y-2 shadow-2xs hover:shadow-xs transition-all cursor-pointer group"
              >
                <div className="flex items-center justify-between">
                  <span className="font-mono text-xs font-bold text-slate-900 flex items-center gap-1.5">
                    <FileText size={13} className="text-amber-600" />
                    {item.contractNumber}
                  </span>
                  <span className={`px-2 py-0.5 rounded text-[10px] font-bold ${item.daysRemaining < 0
                      ? 'bg-rose-100 text-rose-800 border border-rose-300'
                      : 'bg-amber-100 text-amber-800 border border-amber-300'
                    }`}>
                    {item.daysRemaining < 0 ? 'ĐÃ HẾT HẠN' : `Còn ${item.daysRemaining} ngày`}
                  </span>
                </div>
                <div className="text-xs space-y-1 text-slate-600">
                  <div className="flex justify-between">
                    <span className="text-slate-400">Phân khu:</span>
                    <strong className="text-slate-800">{item.zoneName}</strong>
                  </div>
                  <div className="flex justify-between">
                    <span className="text-slate-400">Cây trồng:</span>
                    <strong className="text-emerald-700">{item.cropType || '—'}</strong>
                  </div>
                  <div className="flex justify-between">
                    <span className="text-slate-400">Hạn hợp đồng:</span>
                    <span className="font-mono font-medium text-slate-700">{item.endDate}</span>
                  </div>
                </div>
                <div className="pt-2 border-t border-slate-100 flex items-center justify-between text-[11px]">
                  <span className="text-slate-400">Trang trại: {item.farmName}</span>
                  <span className="text-amber-700 font-bold group-hover:translate-x-0.5 transition-transform flex items-center gap-1">
                    Gia hạn ngay ➔
                  </span>
                </div>
              </div>
            ))}
          </div>
        </div>
      )}

      {/* ─── EXPIRING DEPRECIATION ASSET BANNER (FEEDBACK ITEM 11) ─── */}
      {(() => {
        const expiringDeps = depreciations.filter(needsDepreciationReview);

        if (expiringDeps.length === 0) return null;

        return (
          <div className="p-4 sm:p-5 bg-gradient-to-r from-rose-500/15 via-orange-500/10 to-rose-500/5 border-2 border-rose-400 rounded-2xl shadow-sm space-y-3 animate-in fade-in duration-300">
            <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-3">
              <div className="flex items-center gap-3">
                <div className="w-10 h-10 rounded-xl bg-rose-500 text-white flex items-center justify-center shrink-0 shadow-xs animate-pulse">
                  <Flame size={20} />
                </div>
                <div>
                  <h3 className="text-sm sm:text-base font-bold text-rose-950 flex items-center gap-2">
                    <span>CẢNH BÁO: CÓ {expiringDeps.length} THIẾT BỊ SẮP HẾT KHẤU HAO</span>
                    <span className="px-2 py-0.5 rounded-full text-[10px] font-black bg-rose-200 text-rose-900 border border-rose-300">
                      Cần Lập Kế Hoạch Thay Mới
                    </span>
                  </h3>
                  <p className="text-xs text-rose-900/80 mt-0.5">
                    Các thiết bị phần cứng IoT tại phân khu sắp hết thời gian trích khấu hao hữu ích. Cần rà soát kỹ thuật để bảo trì hoặc ký hợp đồng thiết bị thay thế mới.
                  </p>
                </div>
              </div>
              <button
                onClick={() => navigate('/owner/farms', { state: { openDepreciation: true, farmId: activeFarm?.farmId } })}
                className="px-3.5 py-2 bg-rose-600 hover:bg-rose-700 text-white text-xs font-bold rounded-xl shadow-xs flex items-center gap-1.5 transition-all self-start sm:self-center shrink-0 cursor-pointer"
              >
                <Cpu size={14} /> Quản lý Khấu hao Thiết bị <ArrowRight size={14} />
              </button>
            </div>

            <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-3 pt-1">
              {expiringDeps.map((item: any, idx: number) => (
                <div
                  key={item.id || idx}
                  onClick={() => navigate('/owner/farms', { state: { openDepreciation: true, zoneId: item.zoneId, farmId: activeFarm?.farmId } })}
                  className="p-3.5 bg-white border border-rose-200 hover:border-rose-500 rounded-xl space-y-2 shadow-2xs hover:shadow-xs transition-all cursor-pointer group"
                >
                  <div className="flex items-center justify-between">
                    <span className="font-mono text-xs font-bold text-slate-900 flex items-center gap-1.5">
                      <Cpu size={13} className="text-rose-600" />
                      {item.deviceName || item.deviceModel || 'Thiết bị IoT'}
                    </span>
                    <span className="px-2 py-0.5 rounded text-[10px] font-bold bg-rose-100 text-rose-800 border border-rose-300">
                      {item.remainingLifespanMonths !== undefined ? `Còn ${item.remainingLifespanMonths} tháng` : 'Sắp hết khấu hao'}
                    </span>
                  </div>
                  <div className="text-xs space-y-1 text-slate-600">
                    <div className="flex justify-between">
                      <span className="text-slate-400">Nguyên giá:</span>
                      <strong className="text-slate-800 font-mono">{formatVnd(item.originalCostVnd ?? item.originalValue)}</strong>
                    </div>
                    <div className="flex justify-between">
                      <span className="text-slate-400">Khấu hao / tháng:</span>
                      <strong className="text-rose-700 font-mono">{formatVnd(item.monthlyDepreciationVnd ?? item.monthlyDepreciation)}</strong>
                    </div>
                    <div className="flex justify-between">
                      <span className="text-slate-400">Giá trị còn lại:</span>
                      <span className="font-mono font-medium text-slate-700">{formatVnd(item.currentBookValueVnd ?? item.currentBookValue)}</span>
                    </div>
                  </div>
                  <div className="pt-2 border-t border-slate-100 flex items-center justify-between text-[11px]">
                    <span className="text-slate-400">Khu vực: {item.zoneName || 'Zone'}</span>
                    <span className="text-rose-700 font-bold group-hover:translate-x-0.5 transition-transform flex items-center gap-1">
                      Chi tiết ➔
                    </span>
                  </div>
                </div>
              ))}
            </div>
          </div>
        );
      })()}

      {/* ─── 2. TOP KPI SUMMARY METRICS (5 CARDS - ITEM 11) ─── */}
      <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-5 gap-4">
        {/* Card 1: Farms Total */}
        <div className="p-4 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-2 hover:border-[#119653] transition-all">
          <div className="flex items-center justify-between text-slate-500 text-xs">
            <span className="font-semibold">Trang trại</span>
            <div className="p-2 rounded-xl bg-emerald-50 text-[#119653]">
              <Building2 size={16} />
            </div>
          </div>
          <div className="text-2xl font-black text-slate-900 font-mono">
            {farms.length} <span className="text-xs font-normal text-slate-500">Trang trại</span>
          </div>
          {totalFarmArea != null && (
            <div className="text-[11px] text-slate-500">Diện tích đang xem: {totalFarmArea.toLocaleString('vi-VN')} m²</div>
          )}
        </div>

        {/* Card 2: Zones Structure */}
        <div className="p-4 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-2 hover:border-[#119653] transition-all">
          <div className="flex items-center justify-between text-slate-500 text-xs">
            <span className="font-semibold">Khu vực canh tác</span>
            <div className="p-2 rounded-xl bg-sky-50 text-sky-700">
              <Sprout size={16} />
            </div>
          </div>
          <div className="text-2xl font-black text-slate-900 font-mono">
            {activeZones.length} <span className="text-xs font-normal text-slate-500">khu vực</span>
          </div>
          <div className="text-[11px] text-slate-500 flex items-center gap-1">
            Phân bố trong <strong className="text-sky-700">{farmFields.length} lô đất</strong>
          </div>
        </div>

        {/* Card 3: Active & Expiring Contracts (Item 11) */}
        {(() => {
          const activeContractsCount = allContracts.filter((c: any) => ['active', 'expiringsoon'].includes(String(c.status).toLowerCase())).length;
          return (
            <div className="p-4 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-2 hover:border-amber-500 transition-all cursor-pointer" onClick={() => navigate('/owner/farms')}>
              <div className="flex items-center justify-between text-slate-500 text-xs">
                <span className="font-semibold">Hợp đồng khu vực</span>
                <div className="p-2 rounded-xl bg-amber-50 text-amber-700">
                  <FileText size={16} />
                </div>
              </div>
              <div className="text-2xl font-black text-slate-900 font-mono">
                {activeContractsCount} <span className="text-xs font-normal text-slate-500">Hiệu lực</span>
              </div>
              <div className="text-[11px] flex items-center gap-1">
                {expiringContracts.length > 0 ? (
                  <span className="text-amber-700 font-bold flex items-center gap-1">
                    <AlertTriangle size={12} /> {expiringContracts.length} sắp hết hạn ()
                  </span>
                ) : (
                  null
                )}
              </div>
            </div>
          );
        })()}

        {/* Card 4: Device Depreciation (Item 11) */}
        {(() => {
          const expiringDepsCount = depreciations.filter(needsDepreciationReview).length;

          return (
            <div className="p-4 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-2 hover:border-rose-500 transition-all cursor-pointer" onClick={() => navigate('/owner/farms', { state: { openDepreciation: true } })}>
              <div className="flex items-center justify-between text-slate-500 text-xs">
                <span className="font-semibold">Khấu hao Thiết bị</span>
                <div className="p-2 rounded-xl bg-rose-50 text-rose-700">
                  <Cpu size={16} />
                </div>
              </div>
              <div className="text-2xl font-black text-slate-900 font-mono">
                {depreciations.length} <span className="text-xs font-normal text-slate-500">Thiết bị</span>
              </div>
              <div className="text-[11px] flex items-center gap-1">
                {expiringDepsCount > 0 ? (
                  <span className="text-rose-700 font-bold flex items-center gap-1">
                    <Flame size={12} /> {expiringDepsCount} thiết bị sắp hết khấu hao
                  </span>
                ) : (
                  null
                )}
              </div>
            </div>
          );
        })()}

        {/* Card 5: Actuators & Alerts */}
        <div className="p-4 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-2 hover:border-[#119653] transition-all">
          <div className="flex items-center justify-between text-slate-500 text-xs">
            <span className="font-semibold">Thiết bị IoT</span>
            <div className="p-2 rounded-xl bg-emerald-50 text-emerald-700">
              <Cpu size={16} />
            </div>
          </div>
          <div className="text-2xl font-black text-slate-900 font-mono">
            {onlineNodesCount ?? '—'} <span className="text-xs font-normal text-slate-500">đang trực tuyến</span>
          </div>
          <div className="text-[11px] text-slate-500">
            {openAlerts.length > 0 && (
              <span className="text-rose-600 font-bold">{openAlerts.length} cảnh báo chưa xử lý</span>
            )}
          </div>
        </div>
      </div>

      {/* ─── 3. MAIN SECTION: TELEMETRY & ACTIVE ZONES ─── */}
      <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
        {/* Left Column (2 Cols): Live Environmental Gauges & Zones Overview */}
        <div className="lg:col-span-2 space-y-6">
          {/* Microclimate Range Panel */}
          <div className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-4">
            <div className="flex items-center justify-between">
              <div>
                <h3 className="text-base font-bold text-slate-900 flex items-center gap-2">
                  <Gauge size={18} className="text-[#119653]" /> Vi khí hậu
                </h3>
              </div>
              <Button size="sm" variant="outline" onClick={() => navigate('/owner/monitoring/realtime')} className="text-xs">
                Xem Biểu đồ ➔
              </Button>
            </div>

            {Object.keys(latestTelemetry).length === 0 ? (
              <p className="rounded-lg bg-slate-50 p-3 text-sm text-slate-600">Chưa có số đo mới.</p>
            ) : (
              <dl className="grid gap-3 sm:grid-cols-2">
                {Object.entries(latestTelemetry).map(([code, reading]) => (
                  <div key={code} className="rounded-xl border border-slate-200 bg-slate-50 p-3">
                    <dt className="text-sm text-slate-700">{metricLabels[code] ?? reading.parameterCode}</dt>
                    <dd className="mt-1 text-lg font-semibold">{Number(reading.value).toLocaleString('vi-VN')} {reading.unit}</dd>
                    <p className="text-xs text-slate-500">{metricStatus(reading.thresholdStatus)}</p>
                  </div>
                ))}
              </dl>
            )}
          </div>

          {/* Active Zones Cards Overview */}
          <div className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-4">
            <div className="flex items-center justify-between">
              <div>
                <h3 className="text-base font-bold text-slate-900 flex items-center gap-2">
                  <Sprout size={18} className="text-[#119653]" /> Khu vực canh tác ({activeZones.length})
                </h3>
              </div>
              <Button size="sm" variant="outline" onClick={() => navigate('/owner/farms')} className="text-xs">
                Xem Tất cả ➔
              </Button>
            </div>

            <div className="grid grid-cols-1 sm:grid-cols-2 gap-3.5">
              {activeZones.map(z => {
                const parentField = fields.find(f => f.fieldId === z.fieldId);
                return (
                  <div
                    key={z.zoneId}
                    onClick={() => navigate('/owner/farms')}
                    className="p-4 bg-slate-50 border border-slate-200 rounded-xl space-y-2.5 hover:border-[#119653] hover:bg-emerald-50/20 transition-all cursor-pointer group"
                  >
                    <div className="flex items-start justify-between">
                      <div>
                        <h4 className="font-bold text-slate-900 text-sm mt-1 group-hover:text-[#119653] transition-colors">
                          {z.name}
                        </h4>
                        <p className="text-[11px] text-slate-500">{parentField?.name || 'Lô đất Nông trang'} • {z.areaM2} m²</p>
                      </div>
                      {z.status && <StatusBadge status={z.status} />}
                    </div>

                    <div className="p-2.5 bg-white border border-slate-200 rounded-lg text-xs space-y-1">
                      <div className="flex justify-between">
                        <span className="text-slate-500">Cây trồng:</span>
                        <strong className="text-emerald-800 font-bold">{zoneCropLabel(z)}</strong>
                      </div>
                      <div className="flex justify-between">
                        <span className="text-slate-500">Giai đoạn:</span>
                        <strong className="text-sky-700">{zoneStageLabel(z)}</strong>
                      </div>
                    </div>

                    <div className="flex items-center justify-between text-xs text-[#119653] font-bold group-hover:translate-x-1 transition-transform pt-1 border-t border-slate-200">
                      <span>Xem khu vực</span>
                      <ArrowUpRight size={14} />
                    </div>
                  </div>
                );
              })}
            </div>
          </div>
        </div>

        {/* Right Column (1 Col): AI Advisory & Recent Alerts Feed */}
        <div className="space-y-6">
          {/* AI Agronomist Advisory Card in System Green Header Accent */}
          <div className="p-5 bg-gradient-to-br from-emerald-50 via-white to-teal-50/50 border border-emerald-300 rounded-2xl shadow-sm space-y-3.5">
            <div className="flex items-center justify-between">
              <div className="flex items-center gap-2">
                <div className="p-2 bg-[#119653] text-white rounded-xl shadow-xs">
                  <Bot size={18} />
                </div>
                <div>
                  <h4 className="font-bold text-slate-900 text-xs">Trợ lý AI</h4>
                </div>
              </div>
              {Number.isFinite(activeRecommendation?.confidence) && (
                <span className="text-xs text-emerald-700">Độ tin cậy {Math.round(activeRecommendation.confidence * 100)}%</span>
              )}
            </div>

            <div className="text-xs text-slate-800 leading-relaxed font-medium">
              {activeRecommendation?.details || activeRecommendation?.summary || 'Chưa có khuyến nghị còn hiệu lực.'}
            </div>

            {activeRecommendation?.limitations?.length > 0 && <div className="p-3 bg-white rounded-xl border border-emerald-200 text-xs text-slate-600">
              <strong className="text-slate-900">Giới hạn dữ liệu:</strong> {activeRecommendation.limitations.join('; ')}
            </div>}

            <div className="flex items-center justify-between pt-1">
              <Button
                size="sm"
                variant="outline"
                onClick={() => navigate('/owner/ai')}
                className="text-xs"
              >
                Hỏi thêm AI
              </Button>
              {activeRecommendation && <span className="text-[10px] text-slate-500">Zone: {zones.find(zone => zone.zoneId === aiZoneId)?.name || '—'}</span>}
            </div>
          </div>

          {/* Recent System Alerts & Events Feed */}
          <div className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-3.5">
            <div className="flex items-center justify-between">
              <h4 className="font-bold text-slate-900 text-xs flex items-center gap-1.5">
                <Activity size={16} className="text-[#119653]" /> Cảnh báo gần đây
              </h4>
              <Button size="sm" variant="ghost" onClick={() => navigate('/owner/alerts')} className="text-xs p-1">
                Tất cả ➔
              </Button>
            </div>

            {alertsUnavailable ? (
              <p className="text-xs text-slate-600">Không tải được cảnh báo.</p>
            ) : recentAlerts.length === 0 ? (
              <p className="text-xs text-slate-600">{isLoading ? 'Đang tải cảnh báo…' : 'Chưa có cảnh báo.'}</p>
            ) : (
              <ul className="space-y-2">
                {recentAlerts.map(alert => (
                  <li key={alert.alertId} className="rounded-lg border border-slate-200 p-3 text-xs">
                    <div className="flex flex-wrap justify-between gap-2">
                      <strong>{alert.title}</strong>
                      <time dateTime={alert.triggeredAt} className="text-slate-500">
                        {new Date(alert.triggeredAt).toLocaleString('vi-VN')}
                      </time>
                    </div>
                    <p className="mt-1 text-slate-600">{alert.message}</p>
                  </li>
                ))}
              </ul>
            )}
          </div>
        </div>
      </div>
      </div>
    </div>
  );
};
