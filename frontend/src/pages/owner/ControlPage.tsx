import { PageHeader, pageTitleClassName } from "../../components/ui/PageHeader";
import React, { useState, useEffect, useRef } from 'react';
import { 
  Sliders, Power, ShieldAlert, CheckCircle2, RefreshCw, 
  Activity, Radio, FileText, Cpu, AlertOctagon, Sparkles 
} from 'lucide-react';
import { Button, StatusBadge } from '../../components/ui/BaseUI';
import { controlService, extractApiError, zoneService } from '../../services';
import { EnvironmentalParametersPanel } from '../../components/control/EnvironmentalParametersPanel';
import { ActuatorControlGrid } from '../../components/control/ActuatorControlGrid';
import { SafetyInterlockRulesCard } from '../../components/control/SafetyInterlockRulesCard';
import { ControlHistoryLogsTable } from '../../components/control/ControlHistoryLogsTable';
import { ZoneAlertCenter } from '../../components/alerts/ZoneAlertCenter';
import { Actuator, ControlExecutionLog, EnvironmentalTargetConfig } from '../../types';

export const ControlPage: React.FC = () => {
  const [activeTab, setActiveTab] = useState<'ALERTS' | 'ACTUATORS' | 'SAFETY' | 'LOGS'>('ALERTS');
  const [actuators, setActuators] = useState<Actuator[]>([]);
  const [configs, setConfigs] = useState<EnvironmentalTargetConfig[]>([]);
  const [logs, setLogs] = useState<ControlExecutionLog[]>([]);
  const [isLoading, setIsLoading] = useState<boolean>(true);
  const [notification, setNotification] = useState<{ type: 'success' | 'error' | 'info'; message: string } | null>(null);

  const loadData = async () => {
    setIsLoading(true);
    try {
      const zones = await zoneService.getZones();
      const zoneIds = (Array.isArray(zones) ? zones : []).map((z: any) => z.zoneId || z.id).filter(Boolean);
      const [actData, cfgData, logData] = await Promise.all([
        Promise.all(zoneIds.map((zoneId: string) => controlService.getActuators(zoneId))).then((items) => items.flat()),
        controlService.getEnvironmentalConfigs(),
        Promise.all(zoneIds.map((zoneId: string) => controlService.getControlLogs(zoneId))).then(items => items.flat())
      ]);
      setActuators(actData);
      setConfigs(cfgData);
      setLogs(logData.map(log => ({ ...log,
        zoneName: zones.find((zone: any) => zone.zoneId === log.zoneId)?.name,
        actuatorName: actData.find((actuator: Actuator) => actuator.actuatorId === log.actuatorId)?.name,
      })));
    } catch (err) {
      console.error('Failed to load control data:', err);
    } finally {
      setIsLoading(false);
    }
  };

  const commandRevision = useRef(0);

  useEffect(() => {
    loadData();
  }, []);

  useEffect(() => {
    const zoneIds = Array.from(new Set(actuators.flatMap(actuator => actuator.zoneId ? [actuator.zoneId] : [])));
    if (!zoneIds.length) return;
    let cancelled = false;
    let refreshing = false;
    const timer = window.setInterval(async () => {
      if (refreshing) return;
      refreshing = true;
      const revision = commandRevision.current;
      try {
        const results = await Promise.all(zoneIds.map(zoneId => controlService.getActuators(zoneId)));
        if (!cancelled && revision === commandRevision.current) setActuators(results.flat());
      } catch {
        // Keep the last known state until the next refresh.
      } finally {
        refreshing = false;
      }
    }, 750);
    return () => { cancelled = true; window.clearInterval(timer); };
  }, [actuators.map(actuator => actuator.zoneId).join(',')]);

  const handleToggleActuator = async (actuatorId: string, targetState: 'ON' | 'OFF', durationMinutes?: number, overrideActiveSchedules = false) => {
    try {
      const actuator = actuators.find((item) => item.actuatorId === actuatorId);
      if (!actuator?.zoneId) throw new Error('Actuator is not assigned to a Zone');
      const updated = await controlService.toggleActuator(actuator.zoneId, actuatorId, targetState, durationMinutes, overrideActiveSchedules);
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
      setNotification({
        type: 'error',
        message: err?.response?.data?.detail || err?.message || 'Lỗi phát lệnh điều khiển.'
      });
    }
  };

  const handleEmergencyStop = async () => {
    try {
      const result = await controlService.emergencyStopAll();
      setNotification({ type: result.success ? 'success' : 'error', message: result.message });
      await loadData();
    } catch (error: any) {
      setNotification({
        type: 'error',
        message: error?.response?.data?.detail || 'Không gửi được yêu cầu Dừng khẩn cấp.',
      });
    }
  };

  const handleResumeOperations = async () => {
    try {
      const result = await controlService.resumeOperations();
      setNotification({ type: 'success', message: result.message });
      await loadData();
    } catch (error: any) {
      setNotification({
        type: 'error',
        message: error?.response?.data?.detail || 'Chưa thể cho phép vận hành lại.',
      });
    }
  };

  return (
    <div className="space-y-6 max-w-7xl mx-auto pb-10">
      <PageHeader>
        <h1 className={pageTitleClassName}><Sliders size={24} /> Điều khiển thiết bị</h1>
        {/* Action Controls */}
        <div className="flex items-center gap-3">
          <Button
            variant="outline"
            size="sm"
            onClick={loadData}
          >
            <RefreshCw size={14} className={`mr-1.5 ${isLoading ? 'animate-spin' : ''}`} />
            Làm mới
          </Button>

          <Button
            variant="danger"
            size="sm"
            onClick={handleEmergencyStop}
            className="font-bold shadow-lg animate-pulse"
          >
            <AlertOctagon size={16} className="mr-1.5" />
            DỪNG KHẨN CẤP TOÀN BỘ
          </Button>
              {actuators.some(actuator => actuator.emergencyLocked) && (
                <button type="button" className="rounded-lg border px-3 py-2 text-xs font-semibold" onClick={handleResumeOperations}>Cho phép vận hành lại</button>
              )}
        </div>
      </PageHeader>

      {/* Notification Banner */}
      {notification && (
        <div className={`p-4 rounded-xl border flex items-center justify-between text-xs font-semibold animate-in fade-in slide-in-from-top-2 duration-200 ${
          notification.type === 'success' ? 'bg-emerald-50 border-emerald-200 text-emerald-900' :
          notification.type === 'error' ? 'bg-rose-50 border-rose-200 text-rose-900' :
          'bg-sky-50 border-sky-200 text-sky-900'
        }`}>
          <div className="flex items-center gap-2">
            {notification.type === 'success' ? <CheckCircle2 size={18} className="text-emerald-600" /> : <ShieldAlert size={18} className="text-rose-600" />}
            <span>{notification.message}</span>
          </div>
          <button onClick={() => setNotification(null)} className="text-slate-400 hover:text-slate-600 font-bold">✕</button>
        </div>
      )}

      {/* Navigation Tabs */}
      <div className="flex flex-wrap items-center gap-2 border-b border-slate-200 pb-1 font-medium text-xs">
        <button
          onClick={() => setActiveTab('ALERTS')}
          className={`flex items-center gap-2 px-4 py-2.5 rounded-xl transition-all ${
            activeTab === 'ALERTS'
              ? 'bg-rose-700 text-white shadow-sm font-bold'
              : 'bg-rose-50 text-rose-700 border border-rose-200 hover:bg-rose-100'
          }`}
        >
          <ShieldAlert size={16} className={activeTab === 'ALERTS' ? 'text-white' : 'text-rose-600'} />
          Trung tâm Cảnh báo Nông nghiệp Zone
        </button>

        <button
          onClick={() => setActiveTab('ACTUATORS')}
          className={`flex items-center gap-2 px-4 py-2.5 rounded-xl transition-all ${
            activeTab === 'ACTUATORS'
              ? 'bg-[#119653] text-white shadow-sm font-bold'
              : 'text-slate-600 hover:bg-slate-100 hover:text-slate-900'
          }`}
        >
          <Power size={16} className={activeTab === 'ACTUATORS' ? 'text-white' : 'text-slate-500'} />
          Điều khiển Rơ-le & Cấu hình Ngưỡng
        </button>

        <button
          onClick={() => setActiveTab('SAFETY')}
          className={`flex items-center gap-2 px-4 py-2.5 rounded-xl transition-all ${
            activeTab === 'SAFETY'
              ? 'bg-[#119653] text-white shadow-sm font-bold'
              : 'text-slate-600 hover:bg-slate-100 hover:text-slate-900'
          }`}
        >
          <ShieldAlert size={16} className={activeTab === 'SAFETY' ? 'text-white' : 'text-slate-500'} />
          Quy tắc An toàn & Khóa liên động
        </button>

        <button
          onClick={() => setActiveTab('LOGS')}
          className={`flex items-center gap-2 px-4 py-2.5 rounded-xl transition-all ${
            activeTab === 'LOGS'
              ? 'bg-[#119653] text-white shadow-sm font-bold'
              : 'text-slate-600 hover:bg-slate-100 hover:text-slate-900'
          }`}
        >
          <FileText size={16} className={activeTab === 'LOGS' ? 'text-white' : 'text-slate-500'} />
          Nhật ký Lịch sử Điều khiển
        </button>
      </div>

      {/* Tab Contents */}
      {activeTab === 'ALERTS' && (
        <ZoneAlertCenter
          scopeLevel="GLOBAL"
          onNavigateToControl={() => setActiveTab('ACTUATORS')}
        />
      )}

      {activeTab === 'ACTUATORS' && (
        <div className="space-y-6">
          <EnvironmentalParametersPanel
            configs={configs}
            onUpdateConfig={async (cfg) => {
              try {
                await controlService.updateEnvironmentalConfig(cfg);
                setNotification({ type: 'success', message: `Đã lưu cấu hình dải vi khí hậu cho ${cfg.zoneName} thành công!` });
              } catch (err) {
                setNotification({ type: 'error', message: `Không thể lưu cấu hình dải vi khí hậu cho ${cfg.zoneName}: ${extractApiError(err)}` });
              }
            }}
          />

          <ActuatorControlGrid
            actuators={actuators}
            onToggleActuator={handleToggleActuator}
          />
        </div>
      )}

      {activeTab === 'SAFETY' && (
        <SafetyInterlockRulesCard
          onEmergencyStopAll={handleEmergencyStop}
          onResumeOperations={handleResumeOperations}
          isEmergencyStopActive={actuators.some(actuator => actuator.emergencyLocked)}
        />
      )}

      {activeTab === 'LOGS' && (
        <ControlHistoryLogsTable
          logs={logs}
        />
      )}
    </div>
  );
};
