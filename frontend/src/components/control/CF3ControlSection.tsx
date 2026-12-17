import React, { useState, useEffect, useRef } from 'react';
import { 
  Sliders, Power, ShieldAlert, CheckCircle2, RefreshCw, 
  Activity, Radio, FileText, Cpu, AlertOctagon, Sparkles, Calendar, Clock, Sprout, Sunrise, Sun, Sunset,
  X, ChevronRight, Info, ExternalLink
} from 'lucide-react';
import { Button, Modal, StatusBadge } from '../ui/BaseUI';
import { controlService, cropService, extractApiError } from '../../services';
import { EnvironmentalParametersPanel } from './EnvironmentalParametersPanel';
import { ActuatorControlGrid } from './ActuatorControlGrid';
import { CropCalendarView } from '../crops/CropCalendarView';
import { ZoneAlertCenter } from '../alerts/ZoneAlertCenter';
import { OpenMeteoWeatherWidget } from '../weather/OpenMeteoWeatherWidget';
import { 
  Actuator, ControlExecutionLog, EnvironmentalTargetConfig, 
  ControlSchedule, AutomationRule, Zone, Field, Farm, Crop 
} from '../../types';
import { useAuth } from '@/app/providers/AuthContext';

export interface CF3ControlSectionProps {
  scopeLevel: 'FARM' | 'FIELD' | 'ZONE' | 'GLOBAL' | 'FARMER';
  farmId?: string;
  fieldId?: string;
  zoneId?: string;
  title?: string;
  subtitle?: string;
  defaultTab?: 'ALERTS' | 'ACTUATORS' | 'SCHEDULES' | 'ENV_PARAMS' | null;
  nodes?: any[];
  gatewayOnline?: boolean;
}

export const CF3ControlSection: React.FC<CF3ControlSectionProps> = ({
  scopeLevel,
  farmId,
  fieldId,
  zoneId,
  title,
  subtitle,
  defaultTab = null,
  nodes,
  gatewayOnline = false,
}) => {
  const { zones: authZones, role } = useAuth();
  const [activeSubTab, setActiveSubTab] = useState<'ALERTS' | 'ACTUATORS' | 'SCHEDULES' | 'ENV_PARAMS'>(defaultTab || 'ACTUATORS');
  const [showWeatherModal, setShowWeatherModal] = useState<boolean>(false);

  const commandRevision = useRef(0);

  useEffect(() => {
    if (defaultTab) {
      setActiveSubTab(defaultTab);
    }
  }, [defaultTab]);

  const [actuators, setActuators] = useState<Actuator[]>([]);
  const [configs, setConfigs] = useState<EnvironmentalTargetConfig[]>([]);
  const [logs, setLogs] = useState<ControlExecutionLog[]>([]);
  const [schedules, setSchedules] = useState<ControlSchedule[]>([]);
  const [autoRules, setAutoRules] = useState<AutomationRule[]>([]);
  const [cropsList, setCropsList] = useState<Crop[]>([]);
  const [isLoading, setIsLoading] = useState<boolean>(true);
  const [notification, setNotification] = useState<{ type: 'success' | 'error' | 'info'; message: string } | null>(null);

  // Never present a decorative "online" state.  The control surface may only
  // claim a live gateway when the API has supplied an explicit MQTT heartbeat.
  const hasLiveGateway = gatewayOnline || (nodes || []).some((node: any) =>
    node?.mqttConnected === true ||
    node?.gatewayConnected === true ||
    String(node?.gatewayStatus || '').toUpperCase() === 'ONLINE'
  );

  // Crop schedule sync modal state & calendar view toggle
  const [isSyncModalOpen, setIsSyncModalOpen] = useState<boolean>(false);
  const [selectedCropIdForSync, setSelectedCropIdForSync] = useState<string>('crop-tomato');
  const [scheduleViewMode, setScheduleViewMode] = useState<'LIST' | 'CALENDAR'>('LIST');

  // Helper to determine allowed zoneIds for the given scope
  const getScopedZoneIds = (): string[] => {
    if (scopeLevel === 'FARMER') {
      const farmerZones = authZones.map(z => z.zoneId);
      if (zoneId) return farmerZones.filter(z => z === zoneId);
      return farmerZones;
    }
    if (zoneId) return [zoneId];
    if (fieldId) {
      return authZones.filter(z => z.fieldId === fieldId).map(z => z.zoneId);
    }
    if (farmId) {
      return authZones.filter(z => z.farmId === farmId).map(z => z.zoneId);
    }
    return authZones.map(z => z.zoneId);
  };

  const loadScopedData = async () => {
    setIsLoading(true);
    try {
      const scopedZoneIds = getScopedZoneIds();

      
      const [allAct, allCfg, allLogs, allSch, allRules, allCrops] = await Promise.all([
        Promise.all(scopedZoneIds.map(id => controlService.getActuators(id))).then(items => items.flat()),
        controlService.getEnvironmentalConfigs(),
        Promise.all(scopedZoneIds.map(id => controlService.getControlLogs(id))).then(items => items.flat()),
        Promise.all(scopedZoneIds.map(id => controlService.getSchedules(id))).then(items => items.flat()),
        Promise.all(scopedZoneIds.map(id => controlService.getAutoRules(id))).then(items => items.flat()),
        cropService.getCrops(),
      ]);

      // Filter actuators by scope
      const filteredActuators = (allAct || []).filter((a: any) => {
        if (zoneId) return a.zoneId === zoneId;
        if (fieldId) return scopedZoneIds.includes(a.zoneId || '');
        if (farmId) return a.farmId === farmId;
        return true;
      });

      // Filter configs by scope
      const filteredConfigs = (allCfg || []).filter((c: any) => scopedZoneIds.includes(c.zoneId));

      // Filter logs by scope
      const filteredLogs = (allLogs || []).filter((l: any) => {
        if (zoneId) return l.zoneId === zoneId;
        if (fieldId) return scopedZoneIds.includes(l.zoneId);
        if (farmId) return l.zoneId === farmId || scopedZoneIds.includes(l.zoneId);
        return true;
      });

      // Filter schedules by scope
      const filteredSchedules = (allSch || []).filter((s: any) => scopedZoneIds.includes(s.zoneId));
      
      // Filter auto rules by scope
      const filteredRules = (allRules || []).filter((r: any) => scopedZoneIds.includes(r.zoneId));

      setActuators(filteredActuators);
      setConfigs(filteredConfigs.length > 0 ? filteredConfigs : allCfg);
      setLogs(filteredLogs);
      setSchedules(filteredSchedules);
      setAutoRules(filteredRules);
      setCropsList(allCrops);
      if (allCrops.length > 0 && selectedCropIdForSync === 'crop-tomato') {
        setSelectedCropIdForSync(allCrops[0].cropId);
      }
    } catch (err) {
      console.error('Failed to load CF3 scoped data:', err);
    } finally {
      setIsLoading(false);
    }
  };

  useEffect(() => {
    loadScopedData();
  }, [farmId, fieldId, zoneId, scopeLevel, authZones]);

  // Reconcile hardware-driven transitions (failsafe timeout, local relay
  // change, or gateway feedback) without requiring a page refresh.
  useEffect(() => {
    const scopedZoneIds = getScopedZoneIds();
    if (!scopedZoneIds.length) return;
    let cancelled = false;
    let refreshing = false;
    const syncActuatorStatuses = async () => {
      if (refreshing) return;
      refreshing = true;
      const revision = commandRevision.current;
      try {
        const results = await Promise.all(scopedZoneIds.map(id => controlService.getActuators(id)));
        if (!cancelled && revision === commandRevision.current) setActuators(results.flat());
      } catch {
        // Keep the last known state until the next refresh.
      } finally {
        refreshing = false;
      }
    };
    const timer = window.setInterval(() => { void syncActuatorStatuses(); }, 750);
    return () => { cancelled = true; window.clearInterval(timer); };
  }, [farmId, fieldId, zoneId, scopeLevel, authZones]);

  const handleToggleActuator = async (actuatorId: string, targetState: 'ON' | 'OFF', durationMinutes?: number, overrideActiveSchedules = false) => {
    try {
      const targetZoneId = actuators.find(actuator => actuator.actuatorId === actuatorId)?.zoneId;
      if (!targetZoneId) throw new Error('Chưa xác định được khu vực của thiết bị.');
      const updated = await controlService.toggleActuator(targetZoneId, actuatorId, targetState, durationMinutes, overrideActiveSchedules);
      if (updated?.status === 'Failed') throw new Error(updated.errorMessage || 'Không thể phát lệnh.');
      commandRevision.current++;
      setActuators(current => current.map(actuator => actuator.actuatorId === actuatorId
        ? { ...actuator, pendingAction: targetState === 'ON' ? 'TurnOn' : 'TurnOff' }
        : actuator));
      setNotification({
        type: 'success',
        message: updated?.status === 'Pending' ? 'Đang chờ thiết bị xác nhận dừng lượt cũ.' : 'Đã gửi lệnh. Đang chờ thiết bị xác nhận.'
      });
    } catch (err: any) {
      console.error('Actuator command failed:', err);
      setNotification({
        type: 'error',
        message: err?.response?.data?.detail || err?.response?.data?.message || err?.message || 'Lỗi phát lệnh điều khiển rơ-le qua LoRa!'
      });
    }
  };

  const handleEmergencyStop = async () => {
    const scopedZoneIds = getScopedZoneIds();
    if (!scopedZoneIds.length) return;
    const results = await Promise.allSettled(scopedZoneIds.map(id => controlService.emergencyStopAll(id)));
    setNotification({
      type: 'error',
      message: results.map(result => result.status === 'fulfilled' ? result.value.message : 'Không gửi được yêu cầu dừng cho một khu vực.').join(' '),
    });
    await loadScopedData();
  };

  const handleSyncCropToZone = async () => {
    const targetZoneId = zoneId || getScopedZoneIds()[0];
    if (!targetZoneId) {
      setNotification({ type: 'error', message: 'Chưa có Zone thật để đồng bộ lịch cây trồng.' });
      return;
    }
    try {
      const res = await cropService.syncCropScheduleToZone(selectedCropIdForSync, targetZoneId);
      if (res?.success) {
        setNotification({
          type: 'success',
          message: `⚡ Đã đồng bộ thành công ${res.createdSchedulesCount} ca tưới Sáng-Trưa-Chiều & Vi khí hậu từ Thư viện Cây sang Zone "${res.zoneName}"!`
        });
        setIsSyncModalOpen(false);
        loadScopedData();
      }
    } catch (err: any) {
      console.error('Failed to sync crop schedule to zone:', err);
      const errMsg = err?.response?.status === 403 
        ? 'Quyền truy cập: Chỉ tài khoản có thẩm quyền (Farm Owner / Kỹ thuật viên) mới được đồng bộ lịch sang Zone.'
        : 'Không thể đồng bộ lịch tưới sang Zone lúc này. Vui lòng kiểm tra lại thiết bị của Zone.';
      setNotification({
        type: 'error',
        message: errMsg
      });
    }
  };

  const scopeLabel = 
    scopeLevel === 'ZONE' ? 'Cấp Zone' :
    scopeLevel === 'FIELD' ? 'Cấp Phân khu Lô đất (Field)' :
    scopeLevel === 'FARM' ? 'Cấp Trang trại (Farm)' :
    scopeLevel === 'FARMER' ? 'Quyền Nông dân Thực địa' : 'Toàn Hệ thống';

  // Construct active calendar plan for display
  const currentCropObj = cropsList.find(c => c.cropId === selectedCropIdForSync) || cropsList[0];
  const activePlan = currentCropObj?.calendarIrrigationPlan || {
    repeatType: 'DAILY',
    lunarSyncEnabled: true,
    sessions: [
      { session: 'MORNING', title: 'Tưới Sáng Khởi Động', startTime: '07:30', durationMinutes: 20, volumeMl: 500, enabled: true, daysOfWeek: ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'] },
      { session: 'NOON', title: 'Tưới Trưa Giảm Nhiệt', startTime: '12:00', durationMinutes: 10, volumeMl: 300, enabled: true, daysOfWeek: ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'] },
      { session: 'AFTERNOON', title: 'Tưới Chiều Bổ Sung', startTime: '16:30', durationMinutes: 15, volumeMl: 400, enabled: true, daysOfWeek: ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'] }
    ]
  };

  const activeRelaysCount = actuators.filter(a => a.status === 'ON').length;

  return (
    <div className="space-y-6">
      {/* Toast Notification */}
      {notification && (
        <div className={`p-4 rounded-2xl border flex items-center justify-between text-xs font-medium shadow-xs ${
          notification.type === 'success' ? 'bg-emerald-50 border-emerald-300 text-emerald-900' :
          notification.type === 'error' ? 'bg-rose-50 border-rose-300 text-rose-900' : 'bg-sky-50 border-sky-300 text-sky-900'
        }`}>
          <span className="flex items-center gap-2">
            <CheckCircle2 size={16} className={notification.type === 'success' ? 'text-emerald-600' : 'text-rose-600'} />
            {notification.message}
          </span>
          <button onClick={() => setNotification(null)} className="text-slate-400 hover:text-slate-600 text-sm">✕</button>
        </div>
      )}

      {/* Modern High-End Executive Control Section Header */}
      <div className="relative bg-gradient-to-r from-[#119653] via-[#0f874a] to-[#0b6f3c] p-5 md:p-6 rounded-3xl border border-emerald-400/30 text-white shadow-lg overflow-hidden">
        {/* Subtle decorative glow */}
        <div className="absolute -top-24 -right-24 w-64 h-64 bg-white/10 rounded-full blur-3xl pointer-events-none" />
        <div className="absolute -bottom-24 -left-24 w-64 h-64 bg-emerald-300/10 rounded-full blur-3xl pointer-events-none" />

        <div className="relative z-10 space-y-4">
          {/* Top metadata pill bar */}
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="flex items-center gap-2">
              <span className="bg-white/20 text-white font-mono text-[10px] font-bold px-2.5 py-1 rounded-full border border-white/30 flex items-center gap-1.5 tracking-wider uppercase">
                <Sparkles size={11} className="text-white" /> HỆ THỐNG ĐIỀU KHIỂN TỰ ĐỘNG ({scopeLabel})
              </span>
              <span className="text-[11px] text-emerald-100 font-mono hidden sm:inline-block">
                • IOT SMART CONTROL HUB
              </span>
            </div>

            {/* Live indicators */}
            <div className="flex items-center gap-2">
              <span className="px-2.5 py-0.5 rounded-full text-[10px] font-mono font-semibold bg-black/20 text-white border border-white/25 flex items-center gap-1.5">
                <span className={`w-2 h-2 rounded-full ${hasLiveGateway ? 'bg-emerald-300 animate-pulse' : 'bg-slate-300'}`} />
                {hasLiveGateway ? 'LoRa Gateway Online' : 'Gateway chưa xác nhận online'}
              </span>
              <span className="px-2.5 py-0.5 rounded-full text-[10px] font-mono font-semibold bg-black/20 text-white border border-white/25">
                Failsafe 30m Active
              </span>
            </div>
          </div>

          {/* Main Title & Action Buttons Row */}
          <div className="flex flex-col md:flex-row md:items-center justify-between gap-4 pt-1">
            <div className="space-y-1">
              <h2 className="text-lg md:text-2xl font-black text-white tracking-tight flex items-center gap-2">
                {title || `Điều khiển & Lịch tưới Vi khí hậu cho ${scopeLabel}`}
              </h2>
              <p className="text-xs md:text-sm text-emerald-100 max-w-2xl leading-relaxed">
                {subtitle || 'Thiết lập ngưỡng vi khí hậu riêng cho vụ trồng, bật/tắt thiết bị rơ-le và xem lịch tưới trực tiếp tại Zone này.'}
              </p>
            </div>

            <div className="flex items-center gap-2.5 shrink-0">
              <button
                type="button"
                onClick={() => setShowWeatherModal(true)}
                className="px-3.5 py-2 rounded-xl text-xs font-bold text-white bg-white/10 hover:bg-white/20 border border-white/20 transition-all flex items-center gap-1.5 shadow-xs cursor-pointer"
                title="Xem thời tiết vệ tinh Open-Meteo thời gian thực cho khu đất"
              >
                <Sun size={14} className="text-amber-300" />
                Thời Tiết Open-Meteo
              </button>

              <button
                type="button"
                onClick={loadScopedData}
                disabled={isLoading}
                className="px-3.5 py-2 rounded-xl text-xs font-bold text-white bg-white/10 hover:bg-white/20 border border-white/20 transition-all flex items-center gap-1.5 shadow-xs cursor-pointer disabled:opacity-50"
              >
                <RefreshCw size={14} className={isLoading ? 'animate-spin' : ''} />
                Làm mới
              </button>

              <button
                type="button"
                onClick={handleEmergencyStop}
                disabled={getScopedZoneIds().length === 0}
                className="px-4 py-2 rounded-xl text-xs font-bold text-white bg-gradient-to-r from-rose-600 to-red-600 hover:from-rose-700 hover:to-red-700 border border-rose-500/50 shadow-md shadow-rose-950/50 transition-all flex items-center gap-1.5 cursor-pointer"
                title="Ngắt toàn bộ rơ-le ngay lập tức"
              >
                <AlertOctagon size={15} className="animate-pulse" />
                DỪNG KHẨN CẤP KHU VỰC
              </button>
              {role === "FARM_OWNER" && actuators.some(actuator => actuator.emergencyLocked) && (
                <button type="button" className="rounded-lg border px-3 py-2 text-xs font-semibold" onClick={async () => {
                  try {
                    const lockedZoneIds = Array.from(new Set(actuators.filter(actuator => actuator.emergencyLocked).flatMap(actuator => actuator.zoneId ? [actuator.zoneId] : [])));
                    await Promise.all(lockedZoneIds.map(id => controlService.resumeOperations(id)));
                    setNotification({ type: 'success', message: 'Đã cho phép vận hành lại các khu vực đã chọn.' });
                    await loadScopedData();
                  } catch {
                    setNotification({ type: 'error', message: 'Chưa thể cho phép vận hành lại.' });
                  }
                }}>Cho phép vận hành lại</button>
              )}
            </div>
          </div>
        </div>
      </div>

      {/* GIAO DIỆN TAB TRÌNH DUYỆT (BROWSER TABS HUB) */}
      <div className="bg-slate-200/90 border-x border-t border-slate-300/80 rounded-t-2xl pt-2 px-2 flex items-center justify-between gap-2 overflow-x-auto select-none shadow-2xs">
        {/* Browser Tabs Row */}
        <div className="flex items-end gap-1 overflow-x-auto min-w-0 flex-1">
          {/* Tab 1: Cảnh báo */}
          <button
            type="button"
            onClick={() => setActiveSubTab('ALERTS')}
            className={`group px-3.5 sm:px-4 py-2.5 rounded-t-xl text-xs font-bold transition-all flex items-center gap-2 cursor-pointer whitespace-nowrap border-t-2 border-x ${
              activeSubTab === 'ALERTS'
                ? 'bg-white text-rose-950 border-t-rose-500 border-slate-300/80 shadow-xs z-10 -mb-[1px]'
                : 'text-slate-600 hover:text-slate-900 hover:bg-slate-300/60 border-t-transparent border-transparent'
            }`}
          >
            <ShieldAlert size={15} className={activeSubTab === 'ALERTS' ? 'text-rose-600' : 'text-slate-500'} />
            <span>Cảnh báo Zone & An toàn</span>
            <span className={`text-[10px] uppercase font-bold tracking-wider px-1.5 py-0.5 rounded-md ${
              activeSubTab === 'ALERTS' ? 'bg-rose-100 text-rose-700' : 'bg-slate-300/70 text-slate-600'
            }`}>
              24/7
            </span>
          </button>

          {/* Tab 2: Rơ-le */}
          <button
            type="button"
            onClick={() => setActiveSubTab('ACTUATORS')}
            className={`group px-3.5 sm:px-4 py-2.5 rounded-t-xl text-xs font-bold transition-all flex items-center gap-2 cursor-pointer whitespace-nowrap border-t-2 border-x ${
              activeSubTab === 'ACTUATORS'
                ? 'bg-white text-emerald-950 border-t-[#119653] border-slate-300/80 shadow-xs z-10 -mb-[1px]'
                : 'text-slate-600 hover:text-slate-900 hover:bg-slate-300/60 border-t-transparent border-transparent'
            }`}
          >
            <Power size={15} className={activeSubTab === 'ACTUATORS' ? 'text-[#119653]' : 'text-slate-500'} />
            <span>Điều khiển Rơ-le Chấp hành</span>
            <span className={`text-[10px] font-mono font-bold px-1.5 py-0.5 rounded-md ${
              activeSubTab === 'ACTUATORS' ? 'bg-emerald-100 text-emerald-800' : 'bg-slate-300/70 text-slate-600'
            }`}>
              {actuators.length} Thiết bị
            </span>
          </button>

          {/* Tab 3: Vi khí hậu */}
          <button
            type="button"
            onClick={() => setActiveSubTab('ENV_PARAMS')}
            className={`group px-3.5 sm:px-4 py-2.5 rounded-t-xl text-xs font-bold transition-all flex items-center gap-2 cursor-pointer whitespace-nowrap border-t-2 border-x ${
              activeSubTab === 'ENV_PARAMS'
                ? 'bg-white text-sky-950 border-t-sky-500 border-slate-300/80 shadow-xs z-10 -mb-[1px]'
                : 'text-slate-600 hover:text-slate-900 hover:bg-slate-300/60 border-t-transparent border-transparent'
            }`}
          >
            <Sliders size={15} className={activeSubTab === 'ENV_PARAMS' ? 'text-sky-600' : 'text-slate-500'} />
            <span>Dải Vi khí hậu Mục tiêu</span>
            <span className={`text-[10px] uppercase font-bold tracking-wider px-1.5 py-0.5 rounded-md ${
              activeSubTab === 'ENV_PARAMS' ? 'bg-sky-100 text-sky-800' : 'bg-slate-300/70 text-slate-600'
            }`}>
              Ngưỡng canh tác
            </span>
          </button>

          {/* Tab 4: Lịch tưới */}
          <button
            type="button"
            onClick={() => setActiveSubTab('SCHEDULES')}
            className={`group px-3.5 sm:px-4 py-2.5 rounded-t-xl text-xs font-bold transition-all flex items-center gap-2 cursor-pointer whitespace-nowrap border-t-2 border-x ${
              activeSubTab === 'SCHEDULES'
                ? 'bg-white text-amber-950 border-t-amber-500 border-slate-300/80 shadow-xs z-10 -mb-[1px]'
                : 'text-slate-600 hover:text-slate-900 hover:bg-slate-300/60 border-t-transparent border-transparent'
            }`}
          >
            <Calendar size={15} className={activeSubTab === 'SCHEDULES' ? 'text-amber-600' : 'text-slate-500'} />
            <span>Lịch tưới 3 Ca & Quy tắc Tự động</span>
            <span className={`text-[10px] font-mono font-bold px-1.5 py-0.5 rounded-md ${
              activeSubTab === 'SCHEDULES' ? 'bg-amber-100 text-amber-800' : 'bg-slate-300/70 text-slate-600'
            }`}>
              {schedules.length + autoRules.length} Lịch & Luật
            </span>
          </button>
        </div>

        {/* Browser Hub Status Pill */}
        <div className="hidden lg:flex items-center gap-1.5 text-[11px] font-mono text-slate-500 bg-white/80 px-2.5 py-1 rounded-lg border border-slate-300/70 shrink-0 mb-1">
          <span className="w-2 h-2 rounded-full bg-emerald-500 animate-pulse"></span>
          <span>{scopeLabel}</span>
        </div>
      </div>

      {/* Browser Tab Viewport Content Container */}
      <div className="bg-white border-x border-b border-slate-300/80 rounded-b-2xl p-4 sm:p-6 shadow-sm min-h-[440px] space-y-4">
              {activeSubTab === 'ALERTS' && (
                <ZoneAlertCenter
                  scopeLevel={scopeLevel}
                  farmId={farmId}
                  fieldId={fieldId}
                  zoneId={zoneId}
                  nodes={nodes}
                  canManageRules={role === 'FARM_OWNER'}
                  onNavigateToControl={() => setActiveSubTab('ACTUATORS')}
                />
              )}

              {activeSubTab === 'ACTUATORS' && (
                <ActuatorControlGrid
                  actuators={actuators}
                  onToggleActuator={handleToggleActuator}
                  isProcessing={isLoading}
                />
              )}

              {activeSubTab === 'ENV_PARAMS' && (
                <EnvironmentalParametersPanel
                  configs={configs}
                  onUpdateConfig={async (cfg) => {
                    try {
                      await controlService.updateEnvironmentalConfig(cfg);
                      setNotification({ type: 'success', message: `Đã lưu tham số vi khí hậu & cập nhật ngưỡng cảnh báo cho ${cfg.zoneName} thành công!` });
                    } catch (err) {
                      setNotification({ type: 'error', message: `Không thể lưu tham số vi khí hậu cho ${cfg.zoneName}: ${extractApiError(err)}` });
                    }
                  }}
                />
              )}

              {activeSubTab === 'SCHEDULES' && (
                <div className="space-y-6 text-xs">
                  {/* Cron Schedules & Sync Banner Header */}
                  <div className="p-4 bg-slate-50 border border-slate-200 rounded-xl space-y-4">
                    <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-3 border-b border-slate-200 pb-3">
                      <div>
                        <h4 className="font-bold text-slate-900 flex items-center gap-2 text-sm">
                          <Clock size={16} className="text-[#119653]" /> Lịch Tưới Định kỳ (Cron Schedules) cho {scopeLabel}
                        </h4>
                        <p className="text-[11px] text-slate-500 mt-0.5">
                          Lịch tưới tự động 3 ca (Sáng - Trưa - Chiều) được đồng bộ từ Thư viện Cây trồng Chuẩn.
                        </p>
                      </div>

                      <div className="flex items-center gap-2">
                        <div className="flex bg-white border border-slate-200 rounded-lg p-0.5">
                          <button
                            type="button"
                            onClick={() => setScheduleViewMode('LIST')}
                            className={`px-2.5 py-1 rounded-md text-[11px] font-medium transition-all ${
                              scheduleViewMode === 'LIST' ? 'bg-slate-800 text-white' : 'text-slate-600 hover:bg-slate-100'
                            }`}
                          >
                            📋 Danh sách Cron
                          </button>
                          <button
                            type="button"
                            onClick={() => setScheduleViewMode('CALENDAR')}
                            className={`px-2.5 py-1 rounded-md text-[11px] font-medium transition-all ${
                              scheduleViewMode === 'CALENDAR' ? 'bg-[#119653] text-white' : 'text-slate-600 hover:bg-slate-100'
                            }`}
                          >
                            🗓️ Cuốn Lịch Tưới Zone
                          </button>
                        </div>

                        {role === 'FARM_OWNER' && (
                          <Button size="sm" onClick={() => setIsSyncModalOpen(true)}>
                            <RefreshCw size={13} className="mr-1" /> Đồng bộ từ Thư viện Cây
                          </Button>
                        )}
                      </div>
                    </div>

                    {/* View Mode: List vs Calendar */}
                    {scheduleViewMode === 'CALENDAR' ? (
                      <CropCalendarView
                        plan={activePlan}
                        zoneId={zoneId || (getScopedZoneIds().length > 0 ? getScopedZoneIds()[0] : undefined)}
                        zoneName={authZones.find(z => z.zoneId === (zoneId || getScopedZoneIds()[0]))?.name || 'Zone Canh Tác'}
                        cropName={currentCropObj?.name || 'Cây Trồng VietGAP'}
                        seasonStartDate="2026-10-15"
                        seasonDurationDays={45}
                        readOnly={role !== 'FARM_OWNER'}
                        onSaveZoneSchedule={async (saved) => {
                          const targetZoneId = saved.zoneId || zoneId;
                          const defaultActuator = actuators.find(actuator => (actuator.relayChannel ?? 1) === 1) || actuators[0];
                          if (!targetZoneId || !defaultActuator) {
                            setNotification({ type: 'error', message: 'Zone chưa có actuator kênh 1 để gắn lịch.' });
                            return;
                          }

                          const overriddenSessions = Object.values(saved.dayOverrides || {}).flat();
                          const sourceSessions = overriddenSessions.length > 0
                            ? overriddenSessions
                            : (saved.sessions?.length ? saved.sessions : (activePlan?.sessions || []));
                          const sessions = Array.from(new Map(sourceSessions
                            .filter(session => session.enabled && /^\d{1,2}:\d{2}$/.test(session.startTime))
                            .map(session => [`${session.title}|${session.startTime}`, session]))
                            .values());
                          // Chỉ thay thế các lịch cấp Zone, giữ nguyên lịch đã gắn riêng cho mùa vụ.
                          const existingZoneSchedules = schedules.filter(schedule => schedule.zoneId === targetZoneId && !schedule.plantingSeasonId);
                          try {
                            await Promise.all(existingZoneSchedules.map(schedule =>
                              controlService.archiveSchedule(targetZoneId, schedule.scheduleId)
                            ));
                            await Promise.all(sessions.map(session => {
                              const [hour, minute] = session.startTime.split(':').map(Number);
                              return controlService.createSeasonSchedule(targetZoneId, {
                                name: session.title,
                                actuatorId: defaultActuator.actuatorId,
                                cronExpression: `${minute} ${hour} * * *`,
                                durationSeconds: Math.max(1, Math.round(session.durationMinutes * 60)),
                                enableRainDelay: false,
                                rainThresholdPercent: 70,
                                isActive: true,
                              });
                            }));
                            await loadScopedData();
                            setNotification({ type: 'success', message: `Đã lưu ${sessions.length} ca tưới vào backend, mặc định actuator kênh 1.` });
                          } catch (err) {
                            await loadScopedData();
                            setNotification({ type: 'error', message: `Chưa lưu được lịch tưới: ${extractApiError(err)}` });
                          }
                        }}
                        onResetToTemplate={() => {
                          setNotification({
                            type: 'info',
                            message: 'Đã khôi phục về Lịch mẫu chuẩn VietGAP của Thư viện Cây trồng.'
                          });
                        }}
                      />
                    ) : (
                      <div>
                        {schedules.length === 0 ? (
                          <div className="p-6 text-center space-y-3 bg-white rounded-xl border border-dashed border-slate-300">
                            <Sprout size={32} className="mx-auto text-emerald-600/50" />
                            <p className="text-slate-500 italic">Chưa có lịch tưới định kỳ nào được thiết lập cho phạm vi này.</p>
                            {/* Chỉ chủ trang trại quản lý lịch tưới; nông dân chỉ xem. */}
                            {role === 'FARM_OWNER' && (
                              <Button size="sm" onClick={() => setIsSyncModalOpen(true)}>
                                <RefreshCw size={13} className="mr-1.5" /> Đồng bộ Lịch Sáng-Trưa-Chiều từ Thư viện Cây
                              </Button>
                            )}
                          </div>
                        ) : (
                          <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
                            {schedules.map(sch => {
                              const schName = String(sch?.name || '').toLowerCase();
                              const isMorning = schName.includes('sáng') || (sch.startTime && sch.startTime < '11:00');
                              const isNoon = schName.includes('trưa') || (sch.startTime && sch.startTime >= '11:00' && sch.startTime <= '14:00');
                              const isAfternoon = schName.includes('chiều') || (sch.startTime && sch.startTime > '14:00');

                              return (
                                <div key={sch.scheduleId} className="p-3.5 bg-white border border-slate-200 rounded-xl space-y-2 shadow-2xs">
                                  <div className="flex items-center justify-between font-bold text-slate-900">
                                    <span className="flex items-center gap-1.5">
                                      {isMorning && <Sunrise size={15} className="text-amber-600" />}
                                      {isNoon && <Sun size={15} className="text-rose-600" />}
                                      {isAfternoon && <Sunset size={15} className="text-indigo-600" />}
                                      {sch.name}
                                    </span>
                                    <StatusBadge status={sch.isActive ? 'ACTIVE' : 'INACTIVE'} />
                                  </div>
                                  <div className="text-slate-600 flex flex-wrap items-center justify-between gap-2 text-[11px]">
                                    <span>{sch.zoneName} • {sch.actuatorName}</span>
                                    <span className={sch.plantingSeasonName || sch.seasonName ? 'text-emerald-800 bg-emerald-50 px-2 py-0.5 rounded-full border border-emerald-200 font-medium text-[10px]' : 'text-slate-600 bg-slate-100 px-2 py-0.5 rounded-full border border-slate-200 font-medium text-[10px]'}>
                                      {sch.plantingSeasonName || sch.seasonName ? `Vụ: ${sch.plantingSeasonName || sch.seasonName}` : (sch.growthStageName || 'Lịch chung của Zone')}
                                    </span>
                                  </div>
                                  <div className="flex items-center justify-between pt-2 border-t border-slate-100 font-mono text-[11px] text-slate-500">
                                    <span>Bắt đầu: <strong className="text-slate-900">{sch.startTime} ({sch.durationMinutes} phút)</strong></span>
                                    <span>Lặp lại: <strong className="text-sky-700">{Array.isArray(sch.daysOfWeek) && sch.daysOfWeek.length > 0 ? sch.daysOfWeek.join(', ') : 'Hằng ngày'}</strong></span>
                                  </div>
                                </div>
                              );
                            })}
                          </div>
                        )}
                      </div>
                    )}
                  </div>

                  {/* Automation Rules */}
                  <div className="p-4 bg-slate-50 border border-slate-200 rounded-xl space-y-3">
                    <h4 className="font-bold text-slate-900 flex items-center gap-2 text-sm">
                      <Sliders size={16} className="text-sky-700" /> Bộ luật Tự động hóa Vi khí hậu (Rule Engine IF-THEN)
                    </h4>

                    {autoRules.length === 0 ? (
                      <p className="text-slate-500 italic">Chưa có luật tự động hóa vi khí hậu nào.</p>
                    ) : (
                      <div className="space-y-2">
                        {autoRules.map(rule => (
                          <div key={rule.ruleId} className="p-3.5 bg-white border border-slate-200 rounded-xl flex items-center justify-between">
                            <div>
                              <div className="flex items-center gap-2 font-bold text-slate-900">
                                <span>{rule.name}</span>
                                <StatusBadge status={rule.isActive ? 'ACTIVE' : 'INACTIVE'} />
                              </div>
                              <div className="text-[11px] font-mono text-slate-600 mt-1">
                                KHI <strong className="text-[#119653]">{rule.parameterCode}</strong> {rule.operator} <strong className="text-amber-700">{rule.thresholdValue}</strong> THÌ KÍCH HOẠT <strong className="text-sky-700">{rule.actuatorName}</strong> TRONG {rule.actionDurationMinutes} PHÚT
                              </div>
                            </div>
                          </div>
                        ))}
                      </div>
                    )}
                  </div>
                </div>
              )}
      </div>


      {/* MODAL: Sync Schedule from Crop Library */}
      <Modal
        isOpen={isSyncModalOpen}
        onClose={() => setIsSyncModalOpen(false)}
        title="Đồng bộ Lịch tưới Sáng-Trưa-Chiều từ Thư viện Cây trồng"
      >
        <div className="space-y-4 text-xs">
          <div className="p-3 bg-emerald-50 border border-emerald-200 rounded-xl space-y-1 text-emerald-950">
            <p className="font-bold flex items-center gap-1.5">
              <Sprout size={15} /> Thư viện Cây trồng VietGAP Chuẩn
            </p>
            <p className="text-[11px] text-emerald-800">
              Chọn loài cây nông nghiệp mẫu từ thư viện để tải Lịch tưới 3 Ca (Sáng, Trưa, Chiều) và Dải vi khí hậu tối ưu vào Zone hiện tại.
            </p>
          </div>

          <div>
            <label className="block font-bold text-slate-800 mb-1">Chọn loại cây trồng:</label>
            <select
              value={selectedCropIdForSync}
              onChange={(e) => setSelectedCropIdForSync(e.target.value)}
              className="w-full p-2.5 border border-slate-300 rounded-xl bg-white font-semibold text-xs text-slate-900"
            >
              {cropsList.map(c => (
                <option key={c.cropId} value={c.cropId}>
                  {c.name} ({c.scientificName}) - {c.category || 'VietGAP'}
                </option>
              ))}
            </select>
          </div>

          {/* Selected Crop Preview */}
          {currentCropObj && (
            <div className="p-3 bg-slate-50 border border-slate-200 rounded-xl space-y-2 text-[11px]">
              <div className="flex items-center justify-between font-bold text-slate-900">
                <span>{currentCropObj.name}</span>
                <span className="text-emerald-700 bg-emerald-100/70 px-2 py-0.5 rounded">
                  {currentCropObj.growthCycleDays ? `${currentCropObj.growthCycleDays} ngày vụ` : 'Chưa có chu kỳ'}
                </span>
              </div>

              <div className="grid grid-cols-3 gap-2 pt-1 font-mono text-[10px] text-slate-600">
                <div className="p-2 bg-white rounded border border-slate-200">
                  <span className="block text-amber-700 font-bold">🌅 Ca Sáng</span>
                  <span>{(() => { const x = currentCropObj.calendarIrrigationPlan?.sessions?.find(s => s.session === 'MORNING'); return x ? `${x.startTime} (${x.durationMinutes}m)` : 'Chưa có'; })()}</span>
                </div>
                <div className="p-2 bg-white rounded border border-slate-200">
                  <span className="block text-rose-700 font-bold">☀️ Ca Trưa</span>
                  <span>{(() => { const x = currentCropObj.calendarIrrigationPlan?.sessions?.find(s => s.session === 'NOON'); return x ? `${x.startTime} (${x.durationMinutes}m)` : 'Chưa có'; })()}</span>
                </div>
                <div className="p-2 bg-white rounded border border-slate-200">
                  <span className="block text-indigo-700 font-bold">🌇 Ca Chiều</span>
                  <span>{(() => { const x = currentCropObj.calendarIrrigationPlan?.sessions?.find(s => s.session === 'AFTERNOON'); return x ? `${x.startTime} (${x.durationMinutes}m)` : 'Chưa có'; })()}</span>
                </div>
              </div>
            </div>
          )}

          <div className="flex justify-end gap-2 pt-2 border-t border-slate-100">
            <Button variant="ghost" onClick={() => setIsSyncModalOpen(false)}>Hủy</Button>
            <Button onClick={handleSyncCropToZone}>
              <RefreshCw size={14} className="mr-1.5" /> Áp dụng & Đồng bộ sang Zone
            </Button>
          </div>
        </div>
      </Modal>

      {/* MODAL: Open-Meteo Live Land Weather */}
      <Modal
        isOpen={showWeatherModal}
        onClose={() => setShowWeatherModal(false)}
        title={`Dự Báo & Thời Tiết Thực Địa Open-Meteo — ${scopeLabel}`}
      >
        <div className="space-y-4">
          <OpenMeteoWeatherWidget
            landName={title || `Khu đất ${scopeLabel}`}
          />
        </div>
      </Modal>
    </div>
  );
};
