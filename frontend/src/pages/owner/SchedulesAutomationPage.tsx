import { PageHeader, pageTitleClassName } from "../../components/ui/PageHeader";
import React, { useState, useEffect } from 'react';
import { controlService, extractApiError } from '../../services';
import { ControlSchedule, AutomationRule, Actuator } from '../../types';
import { Calendar, Sliders, Plus, Clock, Cpu, CheckCircle2, Trash2, Power, AlertCircle } from 'lucide-react';
import { Button, StatusBadge, Modal, Input } from '../../components/ui/BaseUI';
import { useAuth } from '@/app/providers/AuthContext';

export const SchedulesAutomationPage: React.FC = () => {
  const { zones } = useAuth();
  const [schedules, setSchedules] = useState<ControlSchedule[]>([]);
  const [rules, setRules] = useState<AutomationRule[]>([]);
  const [actuators, setActuators] = useState<Actuator[]>([]);
  const [loading, setLoading] = useState(false);
  const [notification, setNotification] = useState<string | null>(null);
  const [errorMsg, setErrorMsg] = useState<string | null>(null);

  // Modals
  const [isScheduleModalOpen, setIsScheduleModalOpen] = useState(false);
  const [isRuleModalOpen, setIsRuleModalOpen] = useState(false);

  // Schedule Form
  const [scheduleForm, setScheduleForm] = useState({
    name: '',
    zoneId: '',
    actuatorId: '',
    startTime: '06:30',
    durationMinutes: 15,
    cronExpression: '30 6 * * *',
    daysOfWeek: ['T2', 'T3', 'T4', 'T5', 'T6', 'T7'],
  });

  // Rule Form
  const [ruleForm, setRuleForm] = useState({
    name: '',
    zoneId: '',
    parameterCode: 'SOIL_MOISTURE',
    operator: '<',
    thresholdValue: 60,
    actuatorId: '',
    actionType: 'TURN_ON',
    actionDurationMinutes: 15,
    priority: 1,
  });

  const loadData = async () => {
    setLoading(true);
    try {
      const data = await Promise.all(zones.map(async ({ zoneId }) => {
        const [schedules, rules, actuators] = await Promise.all([
          controlService.getSchedules(zoneId),
          controlService.getAutoRules(zoneId),
          controlService.getActuators(zoneId),
        ]);
        return { schedules, rules, actuators };
      }));
      setSchedules(data.flatMap(item => item.schedules));
      setRules(data.flatMap(item => item.rules));
      setActuators(data.flatMap(item => item.actuators));
    } catch (err) {
      setErrorMsg(`Không tải được dữ liệu tự động hóa: ${extractApiError(err)}`);
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void loadData();
  }, [zones]);

  const defaultZone = zones[0]?.zoneId ?? '';
  const scheduleZone = scheduleForm.zoneId || defaultZone;
  const ruleZone = ruleForm.zoneId || defaultZone;
  const scheduleActuators = actuators.filter(actuator => actuator.zoneId === scheduleZone);
  const ruleActuators = actuators.filter(actuator => actuator.zoneId === ruleZone);
  const scheduleActuator = scheduleActuators.find(actuator => actuator.actuatorId === scheduleForm.actuatorId) ?? scheduleActuators[0];
  const ruleActuator = ruleActuators.find(actuator => actuator.actuatorId === ruleForm.actuatorId) ?? ruleActuators[0];

  const handleCreateSchedule = async (e: React.FormEvent) => {
    e.preventDefault();
    try {
      if (!scheduleActuator) return;
      const zoneId = scheduleZone;
      const [hour, min] = scheduleForm.startTime.split(':');
      const cron = `${min || '0'} ${hour || '6'} * * *`;

      await controlService.createSeasonSchedule(zoneId, {
        name: scheduleForm.name,
        actuatorId: scheduleActuator.actuatorId,
        cronExpression: cron,
        durationSeconds: scheduleForm.durationMinutes * 60,
        actionType: 'TURN_ON',
        isActive: true,
      });

      setNotification(`Đã tạo lịch tưới "${scheduleForm.name}" thành công!`);
      setIsScheduleModalOpen(false);
      setScheduleForm({
        name: '',
        zoneId: zones[0]?.zoneId || '',
        actuatorId: actuators[0]?.actuatorId || '',
        startTime: '06:30',
        durationMinutes: 15,
        cronExpression: '30 6 * * *',
        daysOfWeek: ['T2', 'T3', 'T4', 'T5', 'T6', 'T7'],
      });
      await loadData();
      setTimeout(() => setNotification(null), 3500);
    } catch (err) {
      setErrorMsg(`Không tạo được lịch tưới: ${extractApiError(err)}`);
    }
  };

  const handleCreateRule = async (e: React.FormEvent) => {
    e.preventDefault();
    try {
      if (!ruleActuator) return;
      const zoneId = ruleZone;
      await controlService.createAutoRule(zoneId, {
        name: ruleForm.name,
        parameterCode: { SOIL_MOISTURE: "SoilMoisture", TEMPERATURE: "Temperature", AIR_HUMIDITY: "AirHumidity", LIGHT_INTENSITY: "LightIntensity" }[ruleForm.parameterCode],
        operator: { "<": "LessThan", "<=": "LessThanOrEqual", ">": "GreaterThan", ">=": "GreaterThanOrEqual" }[ruleForm.operator],
        threshold: Number(ruleForm.thresholdValue),
        actuatorId: ruleActuator.actuatorId,
        action: ruleForm.actionType === "TURN_OFF" ? "TurnOff" : "TurnOn",
        durationSeconds: ruleForm.actionType === "TURN_OFF" ? 1 : Number(ruleForm.actionDurationMinutes) * 60,
        priority: ruleForm.priority,
        isActive: true,
      });

      setNotification(`Đã thiết lập bộ luật vi khí hậu "${ruleForm.name}" thành công!`);
      setIsRuleModalOpen(false);
      setRuleForm({
        name: '',
        zoneId: zones[0]?.zoneId || '',
        parameterCode: 'SOIL_MOISTURE',
        operator: '<',
        thresholdValue: 60,
        actuatorId: actuators[0]?.actuatorId || '',
        actionType: 'TURN_ON',
        actionDurationMinutes: 15,
        priority: 1,
      });
      await loadData();
      setTimeout(() => setNotification(null), 3500);
    } catch (err) {
      setErrorMsg(`Không tạo được luật tự động: ${extractApiError(err)}`);
    }
  };

  const handleArchiveSchedule = async (scheduleId: string, zoneId?: string) => {
    const targetZone = zoneId || zones[0]?.zoneId;
    if (!targetZone) {
      setErrorMsg('Không xác định được Zone của lịch cần gỡ bỏ.');
      return;
    }
    try {
      await controlService.archiveSchedule(targetZone, scheduleId);
      setErrorMsg(null);
      setNotification('Đã gỡ bỏ lịch tưới định kỳ!');
      await loadData();
      setTimeout(() => setNotification(null), 3000);
    } catch (err) {
      setErrorMsg(`Không gỡ bỏ được lịch tưới: ${extractApiError(err)}`);
    }
  };

  return (
    <div className="space-y-6">
      <PageHeader>
        <div>
          <h1 className={pageTitleClassName}>
            <Calendar className="text-[#119653]" size={22} /> Lịch tưới và tự động hóa
          </h1>
        </div>
        <div className="flex items-center gap-2">
          <Button onClick={() => setIsScheduleModalOpen(true)}>
            <Plus size={16} className="mr-1.5" /> Tạo Lịch Cron Mới
          </Button>
          <Button variant="outline" onClick={() => setIsRuleModalOpen(true)}>
            <Sliders size={16} className="mr-1.5" /> Thiết lập Luật Tự động
          </Button>
        </div>
      </PageHeader>

      {notification && (
        <div className="p-3 bg-emerald-50 border border-emerald-200 text-emerald-800 rounded-xl text-xs flex items-center gap-2">
          <CheckCircle2 size={16} className="text-emerald-600" />
          <span>{notification}</span>
        </div>
      )}

      {errorMsg && (
        <div role="alert" className="p-3 bg-rose-50 border border-rose-200 text-rose-800 rounded-xl text-xs flex items-center justify-between gap-2">
          <div className="flex items-center gap-2">
            <AlertCircle size={16} className="text-rose-600 shrink-0" />
            <span>{errorMsg}</span>
          </div>
          <button type="button" onClick={() => setErrorMsg(null)} className="text-rose-600 hover:text-rose-800 font-semibold">Đóng</button>
        </div>
      )}

      {/* Schedules Section */}
      <div className="p-5 bg-white border border-slate-200 rounded-xl shadow-xs space-y-4">
        <div className="flex items-center justify-between">
          <h3 className="text-sm font-bold text-slate-900 flex items-center gap-2">
            <Clock size={16} className="text-[#119653]" /> Lịch Tưới Định kỳ (Cron Schedules)
          </h3>
          <span className="text-xs text-slate-500 font-mono">Tổng cộng: {schedules.length} lịch</span>
        </div>

        <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
          {schedules.map(sch => (
            <div key={sch.scheduleId} className="p-4 bg-slate-50 border border-slate-200 rounded-xl space-y-2 hover:border-[#119653]/40 transition-all">
              <div className="flex items-center justify-between">
                <span className="text-xs font-bold text-emerald-900">{sch.name}</span>
                <div className="flex items-center gap-2">
                  <StatusBadge status={sch.isActive ? 'ACTIVE' : 'INACTIVE'} />
                  <button
                    onClick={() => handleArchiveSchedule(sch.scheduleId, sch.zoneId)}
                    className="text-slate-400 hover:text-rose-600 transition-colors p-1"
                    title="Xóa lịch"
                  >
                    <Trash2 size={14} />
                  </button>
                </div>
              </div>
              <div className="text-xs text-slate-600 flex flex-wrap items-center gap-2">
                <span>{sch.zoneName || 'Nhà màng'} - {sch.actuatorName || 'Van tưới tự động'}</span>
                <span className={sch.plantingSeasonName || sch.seasonName ? 'inline-flex items-center px-2 py-0.5 rounded-full text-[11px] font-medium bg-emerald-50 text-emerald-800 border border-emerald-200' : 'inline-flex items-center px-2 py-0.5 rounded-full text-[11px] font-medium bg-slate-100 text-slate-600 border border-slate-200'}>
                  {sch.plantingSeasonName || sch.seasonName ? `Vụ: ${sch.plantingSeasonName || sch.seasonName}` : 'Lịch chung của Zone'}
                </span>
              </div>
              <div className="text-xs text-slate-500 flex items-center justify-between pt-2 border-t border-slate-200 font-mono">
                <span>Khởi chạy: <strong className="text-slate-900">{sch.startTime} ({sch.durationMinutes} phút)</strong></span>
                <span>Lặp lại: <strong className="text-emerald-700">{Array.isArray(sch.daysOfWeek) && sch.daysOfWeek.length > 0 ? sch.daysOfWeek.join(', ') : 'Hằng ngày'}</strong></span>
              </div>
            </div>
          ))}
          {schedules.length === 0 && (
            <div className="col-span-2 text-center py-8 text-xs text-slate-400 border border-dashed border-slate-200 rounded-xl">
              Chưa có lịch tưới định kỳ nào. Bấm "Tạo Lịch Cron Mới" để thêm.
            </div>
          )}
        </div>
      </div>

      {/* Visual WHEN-IF-THEN Automation Rules Section */}
      <div className="p-5 bg-white border border-slate-200 rounded-xl shadow-xs space-y-4">
        <div className="flex items-center justify-between">
          <h3 className="text-sm font-bold text-slate-900 flex items-center gap-2">
            <Sliders size={16} className="text-sky-700" /> Bộ luật Tự động hóa Vi khí hậu (Rule Engine)
          </h3>
          <span className="text-xs text-slate-500 font-mono">Tổng cộng: {rules.length} bộ luật</span>
        </div>

        <div className="space-y-3">
          {rules.map(rule => (
            <div key={rule.ruleId} className="p-4 bg-slate-50 border border-slate-200 rounded-xl flex flex-col md:flex-row md:items-center justify-between gap-4 hover:border-sky-300 transition-all">
              <div>
                <div className="flex items-center gap-2">
                  <h4 className="text-sm font-bold text-slate-900">{rule.name}</h4>
                  <StatusBadge status={rule.isActive ? 'ACTIVE' : 'INACTIVE'} />
                </div>
                <div className="text-xs text-slate-600 mt-1 font-mono">
                  KHI <span className="text-emerald-800 font-bold">{rule.parameterCode}</span> {rule.operator} <span className="text-amber-700 font-bold">{rule.thresholdValue}</span> THÌ KÍCH HOẠT <span className="text-sky-700 font-bold">{rule.actuatorName || 'Thiết bị'} ({rule.actionType})</span> {rule.actionType === "TURN_ON" ? `TRONG ${rule.actionDurationMinutes} PHÚT` : ""}
                </div>
              </div>

              <div className="flex items-center gap-2">
                <span className="text-[11px] px-2.5 py-1 bg-emerald-100 text-emerald-800 font-semibold rounded-lg border border-emerald-200">
                  Auto-Protection Active
                </span>
              </div>
            </div>
          ))}
          {rules.length === 0 && (
            <div className="text-center py-8 text-xs text-slate-400 border border-dashed border-slate-200 rounded-xl">
              Chưa có bộ luật tự động hóa nào. Bấm "Thiết lập Luật Tự động" để thêm.
            </div>
          )}
        </div>
      </div>

      {/* Modal Create Schedule */}
      <Modal isOpen={isScheduleModalOpen} onClose={() => setIsScheduleModalOpen(false)} title="Tạo Lịch Tưới Định Kỳ Mới (Cron Schedule)">
        <form onSubmit={handleCreateSchedule} className="space-y-4 text-xs">
          <div>
            <label className="block text-slate-700 font-semibold mb-1">Tên lịch tưới</label>
            <Input
              required
              placeholder="VD: Tưới ẩm đầu buổi sáng cà chua"
              value={scheduleForm.name}
              onChange={e => setScheduleForm({ ...scheduleForm, name: e.target.value })}
            />
          </div>

          <div className="grid grid-cols-2 gap-3">
            <div>
              <label className="block text-slate-700 font-semibold mb-1">Khu vực (Zone)</label>
              <select
                className="w-full h-9 px-3 rounded-lg border border-slate-300 text-xs bg-white text-slate-800"
                value={scheduleZone}
                onChange={e => setScheduleForm({ ...scheduleForm, zoneId: e.target.value })}
              >
                {zones.map(z => (
                  <option key={z.zoneId} value={z.zoneId}>{z.name}</option>
                ))}
              </select>
            </div>
            <div>
              <label className="block text-slate-700 font-semibold mb-1">Thiết bị Rơ-le (Actuator)</label>
              <select
                className="w-full h-9 px-3 rounded-lg border border-slate-300 text-xs bg-white text-slate-800"
                value={scheduleActuator?.actuatorId ?? ""}
                onChange={e => setScheduleForm({ ...scheduleForm, actuatorId: e.target.value })}
              >
                {scheduleActuators.map(a => (
                  <option key={a.actuatorId} value={a.actuatorId}>{a.name} ({a.actuatorType || (a as any).type})</option>
                ))}
              </select>
            </div>
          </div>

          <div className="grid grid-cols-2 gap-3">
            <div>
              <label className="block text-slate-700 font-semibold mb-1">Giờ bắt đầu</label>
              <Input
                type="time"
                required
                value={scheduleForm.startTime}
                onChange={e => setScheduleForm({ ...scheduleForm, startTime: e.target.value })}
              />
            </div>
            <div>
              <label className="block text-slate-700 font-semibold mb-1">Thời lượng tưới (phút)</label>
              <Input
                type="number"
                min={1}
                max={scheduleActuator?.maxDurationMinutes ?? 30}
                required
                value={scheduleForm.durationMinutes}
                onChange={e => setScheduleForm({ ...scheduleForm, durationMinutes: Number(e.target.value) })}
              />
            </div>
          </div>

          <div className="flex justify-end gap-2 pt-3 border-t border-slate-100">
            <Button variant="outline" type="button" onClick={() => setIsScheduleModalOpen(false)}>Hủy</Button>
            <Button type="submit" disabled={!scheduleActuator}>Lưu Lịch Định Kỳ</Button>
          </div>
        </form>
      </Modal>

      {/* Modal Create Rule */}
      <Modal isOpen={isRuleModalOpen} onClose={() => setIsRuleModalOpen(false)} title="Thiết Lập Bộ Luật Tự Động Vi Khí Hậu (IF-THEN)">
        <form onSubmit={handleCreateRule} className="space-y-4 text-xs">
          <div>
            <label className="block text-slate-700 font-semibold mb-1">Tên bộ luật</label>
            <Input
              required
              placeholder="VD: Cứu hạn độ ẩm đất khi dưới 50%"
              value={ruleForm.name}
              onChange={e => setRuleForm({ ...ruleForm, name: e.target.value })}
            />
          </div>

          <div className="grid grid-cols-3 gap-3">
            <div>
              <label className="block text-slate-700 font-semibold mb-1">Chỉ số cảm biến</label>
              <select
                className="w-full h-9 px-3 rounded-lg border border-slate-300 text-xs bg-white text-slate-800"
                value={ruleForm.parameterCode}
                onChange={e => setRuleForm({ ...ruleForm, parameterCode: e.target.value })}
              >
                <option value="SOIL_MOISTURE">Độ ẩm đất (Soil Moisture)</option>
                <option value="TEMPERATURE">Nhiệt độ không khí (°C)</option>
                <option value="AIR_HUMIDITY">Độ ẩm không khí (%)</option>
                <option value="LIGHT_INTENSITY">Cường độ ánh sáng (Lux)</option>
              </select>
            </div>
            <div>
              <label className="block text-slate-700 font-semibold mb-1">Toán tử so sánh</label>
              <select
                className="w-full h-9 px-3 rounded-lg border border-slate-300 text-xs bg-white text-slate-800"
                value={ruleForm.operator}
                onChange={e => setRuleForm({ ...ruleForm, operator: e.target.value })}
              >
                <option value="<">Nhỏ hơn (&lt;)</option>
                <option value="<=">Nhỏ hơn hoặc bằng (&le;)</option>
                <option value=">">Lớn hơn (&gt;)</option>
                <option value=">=">Lớn hơn hoặc bằng (&ge;)</option>
              </select>
            </div>
            <div>
              <label className="block text-slate-700 font-semibold mb-1">Ngưỡng kích hoạt</label>
              <Input
                type="number"
                required
                value={ruleForm.thresholdValue}
                onChange={e => setRuleForm({ ...ruleForm, thresholdValue: Number(e.target.value) })}
              />
            </div>
          </div>

          <div className="grid grid-cols-2 gap-3">
            <div>
              <label className="block text-slate-700 font-semibold mb-1">Thiết bị Rơ-le kích hoạt</label>
              <select
                className="w-full h-9 px-3 rounded-lg border border-slate-300 text-xs bg-white text-slate-800"
                value={ruleActuator?.actuatorId ?? ""}
                onChange={e => setRuleForm({ ...ruleForm, actuatorId: e.target.value })}
              >
                {ruleActuators.map(a => (
                  <option key={a.actuatorId} value={a.actuatorId}>{a.name} ({a.actuatorType || (a as any).type})</option>
                ))}
              </select>
            </div>
            <div>
              <label className="block text-slate-700 font-semibold mb-1">Hành động</label>
              <select
                className="w-full h-9 px-3 rounded-lg border border-slate-300 text-xs bg-white text-slate-800"
                value={ruleForm.actionType}
                onChange={e => setRuleForm({ ...ruleForm, actionType: e.target.value })}
              >
                <option value="TURN_ON">Bật (TURN_ON)</option>
                <option value="TURN_OFF">Tắt (TURN_OFF)</option>
              </select>
            </div>
          </div>

          <div>
            <label className="block text-slate-700 font-semibold mb-1">Thời gian duy trì tác vụ (phút)</label>
            <Input
              type="number"
              min={1}
              max={ruleActuator?.maxDurationMinutes ?? 30}
              required
              value={ruleForm.actionDurationMinutes}
              onChange={e => setRuleForm({ ...ruleForm, actionDurationMinutes: Number(e.target.value) })}
            />
          </div>

          <label className="block font-semibold text-slate-700">
            Mức độ ưu tiên của quy tắc (1 cao nhất)
            <Input type="number" min={1} max={100} required value={ruleForm.priority}
              onChange={e => setRuleForm({ ...ruleForm, priority: Number(e.target.value) })} />
          </label>
          <div className="flex justify-end gap-2 pt-3 border-t border-slate-100">
            <Button variant="outline" type="button" onClick={() => setIsRuleModalOpen(false)}>Hủy</Button>
            <Button type="submit" disabled={!ruleActuator}>Lưu Bộ Luật Tự Động</Button>
          </div>
        </form>
      </Modal>
    </div>
  );
};
