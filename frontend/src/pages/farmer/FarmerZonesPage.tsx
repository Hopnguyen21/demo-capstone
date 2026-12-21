import { PageHeader, pageTitleClassName } from "../../components/ui/PageHeader";
import { zoneCropLabel, zoneStageLabel } from '../../utils/zoneCrop';
import React, { useState, useEffect, useMemo } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useAuth } from '@/app/providers/AuthContext';
import { alertService, zoneService, supportService, telemetryService, seasonService } from '../../services';
import { Alert, PlantingSeason, Zone } from '../../types';
import {
  Sprout, ShieldAlert, CheckCircle2, Power, Activity, BookOpen, Layers,
  Thermometer, Droplets, Sun, Sparkles, Calendar, Info, MapPin, Radio, Cpu, Wifi, History, Wheat, ChevronRight, Zap
} from 'lucide-react';
import { ZoneCropDetailModal } from '../../components/crops/ZoneCropDetailModal';
import { CF3ControlSection } from '../../components/control/CF3ControlSection';
import { SeasonActivityModal } from '../../components/seasons/SeasonActivityModal';
import { SeasonHarvestModal } from '../../components/seasons/SeasonHarvestModal';
import { Button, Modal } from '../../components/ui/BaseUI';
import { GISLocationPicker, extractPolygonPoints, calculatePolygonAreaM2, getPolygonCenter } from '../../components/maps/GISLocationPicker';

export const FarmerZonesPage: React.FC = () => {
  const { user, zones, farms, selectedFarmId } = useAuth();
  const activeFarmId = user?.farmId || selectedFarmId || zones[0]?.farmId || farms[0]?.farmId || '';
  const [searchParams] = useSearchParams();
  const requestedZoneId = searchParams.get('zoneId');
  const [selectedZoneId, setSelectedZoneId] = useState<string>(requestedZoneId || zones[0]?.zoneId || '');
  const [selectedCropDetailZone, setSelectedCropDetailZone] = useState<Zone | null>(null);
  const [alerts, setAlerts] = useState<Alert[]>([]);
  const [activeControlTab, setActiveControlTab] = useState<'ALERTS' | 'ACTUATORS' | 'SCHEDULES' | 'ENV_PARAMS' | null>(null);

  // GIS & Pinned Node state for Farmer
  const [currentZoneGis, setCurrentZoneGis] = useState<any>(null);
  const [zonePolygon, setZonePolygon] = useState<[number, number][]>([]);
  const [zoneCenter, setZoneCenter] = useState<[number, number]>([11.9404, 108.4583]);
  const [zoneNodes, setZoneNodes] = useState<any[]>([]);
  const [isLoadingGis, setIsLoadingGis] = useState(false);
  const [zoneSearch, setZoneSearch] = useState('');
  const [zoneTelemetry, setZoneTelemetry] = useState<any>(null);
  const [zoneSeasons, setZoneSeasons] = useState<PlantingSeason[]>([]);
  const [isLoadingSeasons, setIsLoadingSeasons] = useState(false);
  const [selectedSeasonId, setSelectedSeasonId] = useState<string>('');
  const [activitySeason, setActivitySeason] = useState<PlantingSeason | null>(null);
  const [harvestSeason, setHarvestSeason] = useState<PlantingSeason | null>(null);

  useEffect(() => {
    if (!activeFarmId) {
      setAlerts([]);
      return;
    }
    let cancelled = false;
    alertService.getAlerts(activeFarmId).then(res => {
      if (!cancelled && Array.isArray(res)) setAlerts(res);
    }).catch(() => { });
    return () => { cancelled = true; };
  }, [activeFarmId]);

  useEffect(() => {
    if (requestedZoneId && zones.some(z => z.zoneId === requestedZoneId)) {
      setSelectedZoneId(requestedZoneId);
      return;
    }
    if (zones.length > 0 && !zones.some(z => z.zoneId === selectedZoneId)) {
      setSelectedZoneId(zones[0].zoneId);
    }
  }, [zones, requestedZoneId]);

  // Load Zone GIS boundary, mapped nodes, and telemetry whenever farmer switches assigned zone
  useEffect(() => {
    if (!selectedZoneId) return;

    let isMounted = true;
    setIsLoadingGis(true);
    setIsLoadingSeasons(true);
    setSelectedSeasonId('');

    Promise.all([
      zoneService.getZoneById(selectedZoneId).catch(() => null),
      supportService.getMappedNodes(selectedZoneId).catch(() => []),
      telemetryService.getRealtime(selectedZoneId).catch(() => null),
      seasonService.getSeasons(selectedZoneId).catch(() => []),
    ]).then(([zoneData, nodesData, telemData, seasonsData]) => {
      if (!isMounted) return;

      setZoneSeasons(Array.isArray(seasonsData) ? seasonsData : []);
      setIsLoadingSeasons(false);

      if (telemData) {
        setZoneTelemetry(telemData);
      } else {
        setZoneTelemetry(null);
      }

      if (zoneData) {
        setCurrentZoneGis(zoneData);
        const pts = extractPolygonPoints(zoneData.boundaryGeoJson || zoneData.polygonGeoJson || zoneData.boundary);
        if (pts.length >= 3) {
          setZonePolygon(pts);
          const cLat = zoneData.centerLatitude ?? getPolygonCenter(pts)[0];
          const cLng = zoneData.centerLongitude ?? getPolygonCenter(pts)[1];
          setZoneCenter([cLat, cLng]);
        } else {
          const baseLat = zoneData.centerLatitude || 11.9404;
          const baseLng = zoneData.centerLongitude || 108.4583;
          setZoneCenter([baseLat, baseLng]);
          setZonePolygon([
            [baseLat - 0.0006, baseLng - 0.0008],
            [baseLat - 0.0006, baseLng + 0.0008],
            [baseLat + 0.0006, baseLng + 0.0008],
            [baseLat + 0.0006, baseLng - 0.0008],
          ]);
        }
      }

      if (Array.isArray(nodesData)) {
        setZoneNodes(nodesData);
      }
    }).finally(() => {
      if (isMounted) setIsLoadingGis(false);
    });

    return () => {
      isMounted = false;
    };
  }, [selectedZoneId]);

  const farmerDeviceMarkers = useMemo(() => {
    return zoneNodes
      .filter((n: any) => typeof n.latitude === 'number' && typeof n.longitude === 'number' && n.latitude > 0 && n.longitude > 0)
      .map((n: any, idx: number) => ({
        id: n.deviceId || n.id || `farmer-node-${idx}`,
        name: n.deviceName || n.installationNotes || n.hardwareAddress || `Node ${idx + 1}`,
        code: n.hardwareAddress || `NODE-0${idx + 1}`,
        type: (n.deviceType?.includes('Actuator') || n.hardwareAddress?.includes('VALVE') || n.hardwareAddress?.includes('ACT')) ? 'ACTUATOR' : 'SENSOR',
        status: n.status || 'ONLINE',
        batteryLevel: n.batteryLevel,
        coords: [n.latitude, n.longitude] as [number, number],
      }));
  }, [zoneNodes]);

  const selectedZone = useMemo(
    () => zones.find(z => z.zoneId === selectedZoneId) ?? null,
    [zones, selectedZoneId],
  );

  const isSeasonActive = (status?: string) =>
    status === 'ACTIVE' || status === 'InProgress' || status === 'IN_PROGRESS';
  const isSeasonPlanned = (status?: string) =>
    status === 'Planned' || status === 'PLANNED';
  const isSeasonCompleted = (status?: string) =>
    status === 'Completed' || status === 'COMPLETED' || status === 'HARVESTED';

  const activeSeason = useMemo(() => {
    if (zoneSeasons.length === 0) return null;
    if (selectedSeasonId) {
      const picked = zoneSeasons.find(s => s.plantingSeasonId === selectedSeasonId);
      if (picked) return picked;
    }
    return (
      zoneSeasons.find(s => isSeasonActive(s.status)) ??
      zoneSeasons.find(s => isSeasonPlanned(s.status)) ??
      zoneSeasons[0]
    );
  }, [zoneSeasons, selectedSeasonId]);

  return (
    <div className="space-y-6 max-w-7xl mx-auto pb-10">
      <PageHeader>
        <div>
          <div className="flex items-center gap-2">
            <h1 className={pageTitleClassName}>
              <Sprout className="text-[#119653]" size={22} /> Khu vực được phân công ({zones.length})
            </h1>
          </div>
        </div>

        <div className="flex items-center gap-2 flex-wrap">
          <input
            type="text"
            value={zoneSearch}
            onChange={e => setZoneSearch(e.target.value)}
            placeholder="Lọc khu vực..."
            className="px-3 py-1.5 bg-slate-50 border border-slate-200 rounded-xl text-xs focus:bg-white focus:outline-hidden focus:ring-2 focus:ring-[#119653]"
          />
          <Button
            size="sm"
            onClick={() => setActiveControlTab('ALERTS')}
            className={`font-semibold ${activeControlTab === 'ALERTS' ? 'bg-rose-700 text-white' : 'bg-rose-50 text-rose-800 border border-rose-200'}`}
          >
            <ShieldAlert size={14} className="mr-1.5" /> Xem Cảnh báo Zone
          </Button>
        </div>
      </PageHeader>

      {(() => {
        const filteredZones = zones.filter(z =>
          !zoneSearch.trim() ||
          (z.name || '').toLowerCase().includes(zoneSearch.toLowerCase()) ||
          (z.currentCrop || '').toLowerCase().includes(zoneSearch.toLowerCase()),
        );
        if (filteredZones.length === 0) {
          return (
            <div className="bg-white border border-slate-200 border-dashed rounded-2xl p-8 text-center space-y-2">
              <p className="text-sm font-semibold text-slate-800">
                {zones.length === 0
                  ? 'Bạn chưa được phân công khu vực nào.'
                  : `Không tìm thấy khu vực phù hợp với "${zoneSearch.trim()}".`}
              </p>
              {zoneSearch.trim() && (
                <Button variant="outline" size="sm" onClick={() => setZoneSearch('')}>
                  Xóa từ khóa tìm kiếm
                </Button>
              )}
            </div>
          );
        }
        return (
          <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4">
            {filteredZones.map(z => {
              const isSelected = selectedZoneId === z.zoneId;
              const zoneAlertsCount = alerts.filter(a => a.zoneId === z.zoneId && a.status === 'OPEN').length;

              return (
                <div
                  key={z.zoneId}
                  role="button"
                  tabIndex={0}
                  onClick={() => setSelectedZoneId(z.zoneId)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter' || e.key === ' ') {
                      e.preventDefault();
                      setSelectedZoneId(z.zoneId);
                    }
                  }}
                  className={`p-5 rounded-2xl border transition-all cursor-pointer space-y-3 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-emerald-600 ${isSelected
                    ? 'bg-emerald-50/40 border-emerald-500 shadow-md ring-2 ring-emerald-500 ring-offset-1'
                    : 'bg-white border-slate-200 hover:border-slate-300 shadow-xs'
                    }`}
                >
                  <div className="flex items-start justify-between gap-2">
                    <div className="min-w-0">
                      <div className="flex items-center flex-wrap gap-1.5">
                        <span className="px-2 py-0.5 bg-amber-100 text-amber-900 text-[10px] font-bold rounded border border-amber-200">
                          Khu vực phụ trách
                        </span>
                        {zoneAlertsCount > 0 ? (
                          <span className="px-2 py-0.5 bg-rose-100 text-rose-800 text-[10px] font-bold rounded border border-rose-300 flex items-center gap-1 animate-pulse">
                            <Activity size={10} aria-hidden="true" /> {zoneAlertsCount} Cảnh báo mở
                          </span>
                        ) : (
                          <span className="px-2 py-0.5 bg-emerald-100 text-emerald-800 text-[10px] font-bold rounded border border-emerald-300 inline-flex items-center gap-1">
                            <CheckCircle2 size={10} aria-hidden="true" /> An toàn
                          </span>
                        )}
                      </div>

                      <h3 className="text-base font-bold text-slate-900 mt-1 truncate">{z.name}</h3>
                      {z.description && <p className="text-xs text-slate-500 line-clamp-2">{z.description}</p>}
                    </div>
                    {isSelected && <CheckCircle2 className="text-emerald-600 shrink-0" size={20} aria-hidden="true" />}
                  </div>

                  <div className="p-3 bg-slate-50 rounded-xl text-xs space-y-1.5 border border-slate-100 font-mono">
                    <div className="flex justify-between items-center gap-2">
                      <span className="text-slate-600 shrink-0">Cây trồng:</span>
                      <strong className="text-emerald-900 font-bold truncate">
                        {zoneCropLabel(z)}
                      </strong>
                    </div>
                    <div className="flex justify-between items-center gap-2">
                      <span className="text-slate-600 shrink-0">Giai đoạn:</span>
                      <strong className="text-emerald-700 font-semibold truncate">
                        {zoneStageLabel(z)}
                      </strong>
                    </div>
                  </div>

                  <div className="pt-2 border-t border-slate-100 flex items-center justify-between text-xs flex-wrap gap-2">
                    <button
                      type="button"
                      onClick={(e) => {
                        e.stopPropagation();
                        setSelectedCropDetailZone(z);
                      }}
                      className="text-emerald-700 font-bold hover:underline inline-flex items-center gap-1 bg-emerald-50 px-2.5 py-1.5 rounded-md border border-emerald-200"
                    >
                      <BookOpen size={12} aria-hidden="true" /> Chi tiết cây trồng <ChevronRight size={13} aria-hidden="true" />
                    </button>

                    <div className="flex items-center gap-2.5">
                      <button
                        type="button"
                        onClick={(e) => {
                          e.stopPropagation();
                          setSelectedZoneId(z.zoneId);
                          setActiveControlTab('ALERTS');
                        }}
                        className="text-rose-700 font-bold hover:underline inline-flex items-center gap-1 py-1"
                      >
                        <ShieldAlert size={13} aria-hidden="true" /> Cảnh báo <ChevronRight size={13} aria-hidden="true" />
                      </button>

                      <button
                        type="button"
                        onClick={(e) => {
                          e.stopPropagation();
                          setSelectedZoneId(z.zoneId);
                          setActiveControlTab('ACTUATORS');
                        }}
                        className="text-emerald-800 font-bold hover:underline inline-flex items-center gap-1 py-1"
                      >
                        <Power size={13} aria-hidden="true" /> Rơ-le <ChevronRight size={13} aria-hidden="true" />
                      </button>
                    </div>
                  </div>
                </div>
              );
            })}
          </div>
        );
      })()}

      {/* ─── Mùa vụ hiện tại & Nhật ký hoạt động / Thu hoạch ─── */}
      {selectedZone && (
        <section
          aria-label="Thông tin mùa vụ của khu vực đang chọn"
          aria-busy={isLoadingSeasons}
          className="bg-white border border-slate-200 rounded-2xl p-4 sm:p-5 shadow-xs space-y-3"
        >
          {isLoadingSeasons ? (
            <div className="animate-pulse flex flex-col sm:flex-row sm:items-center justify-between gap-3">
              <div className="space-y-2 flex-1">
                <div className="h-4 w-44 bg-slate-200 rounded-full" />
                <div className="h-5 w-64 bg-slate-200 rounded-lg" />
                <div className="h-3.5 w-72 bg-slate-100 rounded-lg" />
              </div>
              <div className="flex gap-2">
                <div className="h-9 w-36 bg-slate-200 rounded-xl" />
                <div className="h-9 w-40 bg-slate-200 rounded-xl" />
              </div>
            </div>
          ) : (
            <div className="flex flex-col lg:flex-row lg:items-center justify-between gap-4">
              <div className="flex items-start gap-3 min-w-0">
                <div className="w-10 h-10 rounded-xl bg-emerald-50 border border-emerald-200 text-emerald-700 flex items-center justify-center shrink-0 mt-0.5">
                  <Sprout size={20} aria-hidden="true" />
                </div>
                <div className="space-y-1.5 min-w-0 flex-1">
                  <div className="flex items-center gap-2 flex-wrap">
                    <span className="text-[11px] font-bold uppercase tracking-wide text-emerald-800">
                      Mùa vụ · {selectedZone.name}
                    </span>
                    {activeSeason && (
                      <span className={`inline-flex items-center gap-1 text-[11px] font-semibold px-2.5 py-0.5 rounded-full border ${isSeasonActive(activeSeason.status)
                        ? 'bg-emerald-50 text-emerald-800 border-emerald-200'
                        : isSeasonPlanned(activeSeason.status)
                          ? 'bg-sky-50 text-sky-800 border-sky-200'
                          : 'bg-slate-100 text-slate-700 border-slate-200'
                        }`}>
                        <span className={`w-1.5 h-1.5 rounded-full ${isSeasonActive(activeSeason.status)
                          ? 'bg-emerald-500'
                          : isSeasonPlanned(activeSeason.status)
                            ? 'bg-sky-500'
                            : 'bg-slate-400'
                          }`} />
                        {isSeasonActive(activeSeason.status)
                          ? 'Đang canh tác'
                          : isSeasonPlanned(activeSeason.status)
                            ? 'Kế hoạch'
                            : isSeasonCompleted(activeSeason.status)
                              ? 'Đã kết thúc'
                              : 'Đã hủy'}
                      </span>
                    )}
                    {zoneSeasons.length > 1 && activeSeason && (
                      <select
                        aria-label="Chọn mùa vụ để xem"
                        value={activeSeason.plantingSeasonId}
                        onChange={e => setSelectedSeasonId(e.target.value)}
                        className="text-xs font-medium bg-slate-50 border border-slate-200 rounded-lg px-2 py-1 text-slate-700 focus:outline-none focus:ring-2 focus:ring-emerald-600"
                      >
                        {zoneSeasons.map(s => (
                          <option key={s.plantingSeasonId} value={s.plantingSeasonId}>
                            {s.name} ({isSeasonActive(s.status) ? 'Đang canh tác' : isSeasonCompleted(s.status) ? 'Đã kết thúc' : isSeasonPlanned(s.status) ? 'Kế hoạch' : 'Đã hủy'})
                          </option>
                        ))}
                      </select>
                    )}
                  </div>

                  {activeSeason ? (
                    <>
                      <h3 className="text-base font-bold text-slate-900 leading-snug">
                        {activeSeason.name}
                        {activeSeason.currentGrowthStageName && (
                          <span className="font-medium text-emerald-700"> · {activeSeason.currentGrowthStageName}</span>
                        )}
                      </h3>
                      <div className="flex flex-wrap items-center gap-x-4 gap-y-1 text-xs text-slate-600 tabular-nums">
                        {activeSeason.startDate && (
                          <span className="inline-flex items-center gap-1">
                            <Calendar size={12} className="text-slate-400" aria-hidden="true" />
                            Bắt đầu: <strong className="text-slate-800">{activeSeason.startDate}</strong>
                          </span>
                        )}
                        {activeSeason.expectedEndDate && (
                          <span>
                            Dự kiến kết thúc: <strong className="text-slate-800">{activeSeason.expectedEndDate}</strong>
                          </span>
                        )}
                        {activeSeason.actualYieldKg != null && (
                          <span className="inline-flex items-center gap-1 text-emerald-800 font-semibold">
                            <Wheat size={12} aria-hidden="true" />
                            Sản lượng: {activeSeason.actualYieldKg.toLocaleString('vi-VN')} kg
                          </span>
                        )}
                      </div>
                    </>
                  ) : (
                    <p className="text-xs text-slate-500">
                      Khu vực này hiện chưa có mùa vụ nào được tạo. Liên hệ chủ trang trại để bắt đầu vụ mới.
                    </p>
                  )}
                </div>
              </div>

              {activeSeason && (
                <div className="flex flex-wrap items-center gap-2 shrink-0">
                  <Button
                    size="sm"
                    variant="outline"
                    onClick={() => setActivitySeason(activeSeason)}
                  >
                    <History size={14} className="mr-1.5" aria-hidden="true" /> Nhật ký hoạt động
                  </Button>
                  {(isSeasonActive(activeSeason.status) || isSeasonCompleted(activeSeason.status)) && (
                    <Button
                      size="sm"
                      onClick={() => setHarvestSeason(activeSeason)}
                    >
                      <Wheat size={14} className="mr-1.5" aria-hidden="true" /> Sản lượng / Thu hoạch
                    </Button>
                  )}
                </div>
              )}
            </div>
          )}
        </section>
      )}

      {/* ─── GIS Map & Pinned Nodes Visualizer for Farmer ─── */}
      <div className="bg-white border border-slate-200 rounded-2xl shadow-xs overflow-hidden space-y-0">
        <div className="p-4 bg-gradient-to-r from-[#119653] to-emerald-700 text-white flex flex-col sm:flex-row sm:items-center justify-between gap-2 shadow-xs">
          <div className="flex items-center gap-2.5">
            <div className="p-2 bg-white/20 border border-white/30 rounded-xl shrink-0">
              <MapPin size={20} className="text-white" />
            </div>
            <div>
              <div className="flex items-center gap-2">
                <span className="text-[10px] font-bold px-2 py-0.5 rounded bg-emerald-900/50 text-emerald-200 border border-emerald-400/30 uppercase tracking-wide">
                  BẢN ĐỒ GIS POSTGIS & VỊ TRÍ NODE THỰC ĐỊA
                </span>
                <span className="text-xs text-emerald-100 font-mono">
                  {farmerDeviceMarkers.length} Node định vị
                </span>
              </div>
              <h3 className="text-base font-bold text-white mt-0.5">
                Sơ đồ bố trí Node Cảm biến & Thiết bị điều khiển trong Phân khu [{zones.find(z => z.zoneId === selectedZoneId)?.name || 'Nhà màng'}]
              </h3>
            </div>
          </div>
          <div className="text-right text-xs text-emerald-100 font-mono">
            {calculatePolygonAreaM2(zonePolygon).toLocaleString()} m² • Tọa độ PostGIS SRID 4326
          </div>
        </div>

        <div className="p-4">
          <GISLocationPicker
            level="ZONE"
            center={zoneCenter}
            onCenterChange={setZoneCenter}
            polygon={zonePolygon}
            onPolygonChange={setZonePolygon}
            deviceMarkers={farmerDeviceMarkers}
            height="320px"
            readOnly={true}
          />
        </div>

        {/* Live Node List & Telemetry for Farmer */}
        <div className="p-4 pt-0">
          <div className="border-t border-slate-100 pt-3">
            <div className="flex items-center justify-between mb-3">
              <h4 className="text-xs font-bold uppercase tracking-wider text-slate-800 flex items-center gap-1.5">
                <Radio size={14} className="text-[#119653]" />
                Danh sách Node Cảm biến & Trạm điều khiển gắn tại Phân khu ({zoneNodes.length})
              </h4>
              <span className="text-[10px] font-mono text-slate-500">
                Dữ liệu đồng bộ trực tiếp từ trạm thực địa IoT
              </span>
            </div>

            {zoneNodes.length === 0 ? (
              <div className="p-4 bg-slate-50 border border-slate-200 border-dashed rounded-xl text-center text-xs text-slate-500">
                Chưa có thiết bị nào được kỹ thuật viên định vị trong phân khu này.
              </div>
            ) : (
              <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-4 gap-3">
                {zoneNodes.map((n: any, idx: number) => {
                  const isActuator = n.deviceType?.includes('Actuator') || n.hardwareAddress?.includes('VALVE') || n.hardwareAddress?.includes('ACT');
                  const isSoil = n.hardwareAddress?.includes('SOIL');
                  const statusLabel = n.status === 'OFFLINE' || n.status === 'Offline'
                    ? 'Ngoại tuyến'
                    : n.status === 'ONLINE' || n.status === 'Online' || !n.status
                      ? 'Trực tuyến'
                      : n.status;

                  return (
                    <div key={n.deviceId || idx} className="p-3 bg-slate-50 hover:bg-emerald-50/40 border border-slate-200 hover:border-emerald-300 rounded-xl transition-all space-y-2">
                      <div className="flex items-start justify-between">
                        <div className="space-y-0.5 min-w-0">
                          <span className={`inline-flex items-center gap-1 text-[10px] font-bold px-1.5 py-0.5 rounded ${isActuator ? 'bg-sky-100 text-sky-800' : 'bg-emerald-100 text-emerald-800'
                            }`}>
                            {isActuator
                              ? <><Zap size={10} aria-hidden="true" /> Điều khiển</>
                              : <><Radio size={10} aria-hidden="true" /> Cảm biến</>}
                          </span>
                          <h5 className="text-xs font-bold text-slate-900 mt-1 line-clamp-1">
                            {n.deviceName || n.installationNotes || n.hardwareAddress || `Node #${idx + 1}`}
                          </h5>
                          <div className="text-[10px] text-slate-500 font-mono truncate">
                            {n.hardwareAddress || 'NODE-LORA'}
                          </div>
                        </div>
                      </div>

                      <div className="p-2 bg-white rounded-lg border border-slate-200 text-[10px] font-mono space-y-1">
                        <div className="flex justify-between text-slate-500">
                          <span>Vị trí GPS:</span>
                          <strong className="text-slate-800">
                            {typeof n.latitude === 'number' ? `${n.latitude.toFixed(5)}, ${n.longitude.toFixed(5)}` : 'Đã định vị'}
                          </strong>
                        </div>
                        <div className="flex justify-between text-slate-500">
                          <span>Trạng thái:</span>
                          <strong className={statusLabel === 'Ngoại tuyến' ? 'text-rose-700 font-bold' : 'text-emerald-700 font-bold'}>{statusLabel}</strong>
                        </div>
                        <div className="flex justify-between text-slate-500">
                          <span>Chỉ số đo:</span>
                          <strong className="text-slate-900">
                            {(() => {
                              const metrics = zoneTelemetry?.metrics || [];
                              const soilM = metrics.find((m: any) => m.parameterCode === 'SoilMoisture');
                              const tempM = metrics.find((m: any) => m.parameterCode === 'Temperature');
                              const humM = metrics.find((m: any) => m.parameterCode === 'AirHumidity' || m.parameterCode === 'Humidity');
                              const phM = metrics.find((m: any) => m.parameterCode === 'Ph' || m.parameterCode === 'SoilEC');

                              if (isSoil) {
                                return soilM ? `Ẩm đất: ${soilM.value}%` + (phM ? ` • ${phM.value} ${phM.unit || ''}` : '') : 'Cảm biến Độ ẩm & EC Đất';
                              }
                              if (isActuator) {
                                return `Rơ-le ${n.status === 'ACTIVE' || n.status === 'ONLINE' ? 'SẴN SÀNG' : 'BẢO TRÌ'} • Kênh ${n.relayChannel || 1}`;
                              }
                              return tempM ? `Nhiệt: ${tempM.value}°C` + (humM ? ` • Ẩm: ${humM.value}%` : '') : 'Cảm biến Vi khí hậu Sensirion';
                            })()}
                          </strong>
                        </div>
                      </div>
                    </div>
                  );
                })}
              </div>
            )}
          </div>
        </div>
      </div>

      {/* Embedded CF3 Control Section for the selected assigned zone */}
      <CF3ControlSection
        key={`${selectedZoneId}-${activeControlTab}`}
        scopeLevel="ZONE"
        zoneId={selectedZoneId}
        defaultTab={activeControlTab}
        title={`Trung tâm Cảnh báo & Điều khiển cho Nhà màng [${zones.find(z => z.zoneId === selectedZoneId)?.name || 'Nhà màng'}]`}
        subtitle="Theo dõi cảnh báo vi phạm vi khí hậu thời gian thực, quản lý luật cảnh báo, kích hoạt rơ-le và theo dõi lịch tưới."
      />

      <ZoneCropDetailModal zone={selectedCropDetailZone} onClose={() => setSelectedCropDetailZone(null)} />

      {activitySeason && (
        <SeasonActivityModal
          season={activitySeason}
          onClose={() => setActivitySeason(null)}
        />
      )}

      {harvestSeason && (
        <SeasonHarvestModal
          isOpen
          onClose={() => setHarvestSeason(null)}
          zoneId={harvestSeason.zoneId}
          seasonId={harvestSeason.plantingSeasonId}
          seasonName={harvestSeason.name}
          startDate={harvestSeason.startDate}
          zoneName={selectedZone?.name || harvestSeason.zoneName || 'Khu vực'}
          areaM2={currentZoneGis?.areaM2 ?? selectedZone?.areaM2 ?? null}
          canCloseSeason={false}
          onChanged={(view) => {
            setZoneSeasons(prev => prev.map(s =>
              s.plantingSeasonId === harvestSeason.plantingSeasonId
                ? { ...s, actualYieldKg: view.totalKg ?? s.actualYieldKg }
                : s
            ));
          }}
        />
      )}
    </div>
  );
};
