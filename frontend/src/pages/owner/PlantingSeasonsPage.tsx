import { PageHeader, pageTitleClassName } from "../../components/ui/PageHeader";
import React, { useState, useEffect, useMemo } from 'react';
import {
  Calendar, Plus, Clock, CheckCircle2, Sliders, Droplets, Radio, Play,
  ShieldCheck, Sparkles, QrCode, FileText, Printer, Download, Package,
  DollarSign, AlertTriangle, Check, Layers, History, Filter, ArrowRight,
  Edit2, Trash2, Sprout, Tag, ChevronRight, FileSpreadsheet, BarChart3, Info, ClipboardList, Search, MapPin
} from 'lucide-react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { Button, StatusBadge, Modal, Input } from '../../components/ui/BaseUI';
import { formatIrrigationTime, SeasonIrrigationHistoryModal } from '../../components/seasons/SeasonIrrigationHistoryModal';
import { SeasonActivityModal } from '../../components/seasons/SeasonActivityModal';
import { SeasonHarvestModal } from '../../components/seasons/SeasonHarvestModal';
import {
  controlService, farmService, seasonService,
  zoneService, farmingSeasonService, cropService, reportService, extractApiError
} from '../../services';
import {
  PlantingSeason, ControlSchedule, Actuator, FarmingSeason,
  Crop, CropVariety, Zone, Farm
} from '../../types';

interface ManualZoneCropEntry {
  zoneName: string;
  crops: string;
  note: string;
}

const MANUAL_ZONE_CROP_MARKER = '[DANH_SACH_ZONE_CAY]';

const parseMasterSeasonDescription = (raw?: string | null): { summary: string; entries: ManualZoneCropEntry[] } => {
  const text = (raw || '').trim();
  if (!text) return { summary: '', entries: [] };
  const idx = text.indexOf(MANUAL_ZONE_CROP_MARKER);
  if (idx === -1) return { summary: text, entries: [] };
  const summary = text.slice(0, idx).trim();
  const block = text.slice(idx + MANUAL_ZONE_CROP_MARKER.length).trim();
  const entries: ManualZoneCropEntry[] = [];
  for (const line of block.split(/\r?\n/)) {
    const cleaned = line.replace(/^[-•*]\s*/, '').trim();
    if (!cleaned) continue;
    const parts = cleaned.split('|').map(p => p.trim());
    const zoneName = parts[0] || '';
    const crops = parts[1] || '';
    const note = parts.slice(2).join(' / ').trim();
    if (zoneName || crops) entries.push({ zoneName, crops, note });
  }
  return { summary, entries };
};

const serializeMasterSeasonDescription = (summary: string, entries: ManualZoneCropEntry[]): string => {
  const cleanSummary = summary.trim();
  const validEntries = entries
    .map(e => ({
      zoneName: e.zoneName.replace(/[\r\n|]+/g, ' ').trim(),
      crops: e.crops.replace(/[\r\n|]+/g, ' ').trim(),
      note: e.note.replace(/[\r\n|]+/g, ' ').trim(),
    }))
    .filter(e => e.zoneName || e.crops);
  if (validEntries.length === 0) return cleanSummary;
  const lines = validEntries.map(e =>
    e.note ? `- ${e.zoneName} | ${e.crops} | ${e.note}` : `- ${e.zoneName} | ${e.crops}`
  );
  return cleanSummary
    ? `${cleanSummary}\n\n${MANUAL_ZONE_CROP_MARKER}\n${lines.join('\n')}`
    : `${MANUAL_ZONE_CROP_MARKER}\n${lines.join('\n')}`;
};

const formatVnDate = (iso?: string | null): string => {
  if (!iso) return '—';
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(iso.trim());
  return m ? `${m[3]}/${m[2]}/${m[1]}` : iso;
};

const getDurationDays = (start?: string | null, end?: string | null): number | null => {
  if (!start || !end) return null;
  const diff = Math.round((Date.parse(end) - Date.parse(start)) / 86400000);
  return Number.isFinite(diff) && diff > 0 ? diff : null;
};

/** Tiến độ lịch canh tác, tính từ ngày bắt đầu đến ngày kết thúc dự kiến. */
const getGrowthProgressPercent = (batch: PlantingSeason): number => {
  // API trả "Completed" (PascalCase); giữ cả dạng viết hoa cũ cho an toàn.
  const status = String(batch.status || '').toUpperCase();
  if (status === 'HARVESTED' || status === 'COMPLETED') return 100;
  if (status === 'CANCELLED') return 0;
  const start = Date.parse(batch.startDate);
  const end = batch.expectedEndDate ? Date.parse(batch.expectedEndDate) : NaN;
  if (!Number.isFinite(start) || !Number.isFinite(end) || end <= start) return 0;
  const today = Date.now();
  return Math.max(0, Math.min(100, Math.round(((today - start) / (end - start)) * 100)));
};

export const PlantingSeasonsPage: React.FC = () => {
  // Navigation tabs: Item 8 (Seasons) & Item 9 (Planting Batches)
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const [activeTab, setActiveTab] = useState<'PLANTING_CROPS' | 'SEASONS'>('PLANTING_CROPS');

  // Master Data
  const [farms, setFarms] = useState<Farm[]>([]);
  const [zones, setZones] = useState<Zone[]>([]);
  const [crops, setCrops] = useState<Crop[]>([]);
  // Hồ sơ sinh trưởng theo cây: vụ mùa cần hồ sơ (giai đoạn, ngưỡng) nên chỉ cây đã có hồ sơ mới được chọn.
  const [cropProfiles, setCropProfiles] = useState<Record<string, any[]>>({});
  const [profilesLoaded, setProfilesLoaded] = useState(false);
  const [varieties, setVarieties] = useState<CropVariety[]>([]);
  const [farmingSeasons, setFarmingSeasons] = useState<FarmingSeason[]>([]);
  const [loadingBatches, setLoadingBatches] = useState(true);
  const [plantingBatches, setPlantingBatches] = useState<PlantingSeason[]>([]);
  const [schedules, setSchedules] = useState<ControlSchedule[]>([]);
  const [actuators, setActuators] = useState<Actuator[]>([]);

  // Selected entities for modals
  const [selectedSeason, setSelectedSeason] = useState<PlantingSeason | null>(null);
  const [selectedZoneForHistory, setSelectedZoneForHistory] = useState<{ zoneId: string; zoneName: string } | null>(null);

  // Modals state
  const [isNewBatchModalOpen, setIsNewBatchModalOpen] = useState(false);
  const [isMasterSeasonModalOpen, setIsMasterSeasonModalOpen] = useState(false);
  const [editingMasterSeason, setEditingMasterSeason] = useState<FarmingSeason | null>(null);
  const [isZoneHistoryModalOpen, setIsZoneHistoryModalOpen] = useState(false);
  const [isScheduleModalOpen, setIsScheduleModalOpen] = useState(false);
  const [historySeason, setHistorySeason] = useState<PlantingSeason | null>(null);
  const [activitySeason, setActivitySeason] = useState<PlantingSeason | null>(null);
  const [harvestSeason, setHarvestSeason] = useState<PlantingSeason | null>(null);
  const [actuatorStatus, setActuatorStatus] = useState<"loading" | "ready" | "error">("loading");
  const [savingSchedule, setSavingSchedule] = useState(false);
  const [scheduleError, setScheduleError] = useState('');
  const [isExportingSeasonExcel, setIsExportingSeasonExcel] = useState(false);

  // Notifications
  const [successToast, setSuccessToast] = useState<string | null>(null);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);

  // Filters for Planting Crops (Tab 1)
  const [filterFarmId, setFilterFarmId] = useState<string>('ALL');
  const [filterZoneId, setFilterZoneId] = useState<string>('ALL');
  const [filterStatus, setFilterStatus] = useState<string>('ALL');

  // Filters for Master Seasons (Tab 2)
  const [seasonYearFilter, setSeasonYearFilter] = useState<string>('ALL');
  const [seasonStatusFilter, setSeasonStatusFilter] = useState<string>('ALL');
  const [seasonSearchQuery, setSeasonSearchQuery] = useState<string>('');
  const [savingMasterSeason, setSavingMasterSeason] = useState(false);

  // Form: Master Season (Item 8)
  const [masterSeasonForm, setMasterSeasonForm] = useState({
    code: '', name: '', year: new Date().getFullYear(), startDate: '', endDate: '', description: '', status: 'Active',
    zoneCropEntries: [] as ManualZoneCropEntry[],
  });

  // Form: New Planting Batch in Zone (Item 9 & 10)
  const [newBatchForm, setNewBatchForm] = useState({
    farmId: '',
    zoneId: '',
    cropId: '',
    growthProfileId: '',
    varietyId: '',
    name: '',
    startDate: new Date().toISOString().slice(0, 10),
    expectedEndDate: '', notes: '',
  });

  // Schedule Form State
  const [scheduleForm, setScheduleForm] = useState({
    name: '',
    actuatorId: '',
    startTime: '',
    durationMinutes: 1,
  });
  const irrigationActuators = actuators.filter(a => a.zoneId === selectedSeason?.zoneId && a.isIrrigationActuator);
  const scheduleMaxMinutes = Math.min(30, irrigationActuators.find(a => a.actuatorId === scheduleForm.actuatorId)?.maxDurationMinutes ?? 30);

  const loadData = async (loadProfiles = false) => {
    const [fetchedFarms, fetchedZones, fetchedBatches, fetchedCrops, fetchedVarieties, fetchedSeasons] = await Promise.all([
      farmService.getFarms().catch(() => []) as Promise<Farm[]>,
      zoneService.getZones() as Promise<Zone[]>,
      seasonService.getAllPlantingBatches() as Promise<PlantingSeason[]>,
      cropService.getCrops().catch(() => []) as Promise<Crop[]>,
      cropService.getAllVarieties().catch(() => []) as Promise<CropVariety[]>,
      farmingSeasonService.getSeasons().catch(() => []) as Promise<FarmingSeason[]>,
    ]);

    const farmsById = new Map(fetchedFarms.map(farm => [farm.farmId, farm.name]));
    const zonesWithMeta = fetchedZones
      .filter(zone => farmsById.has(zone.farmId))
      .map(zone => ({ ...zone, farmName: farmsById.get(zone.farmId) }));
    const zonesById = new Map(zonesWithMeta.map(zone => [zone.zoneId, zone]));
    const batches = fetchedBatches.flatMap(batch => {
      const zone = zonesById.get(batch.zoneId);
      return zone ? [{ ...batch, farmId: zone.farmId, farmName: zone.farmName, zoneName: batch.zoneName || zone.name }] : [];
    });

    setFarms(fetchedFarms);
    setCrops(fetchedCrops);
    setVarieties(fetchedVarieties);
    setFarmingSeasons(fetchedSeasons);
    setZones(zonesWithMeta);

    if (loadProfiles) {
      // Hồ sơ chỉ phục vụ lập đợt trồng. Danh sách mùa vụ không phải chờ nhóm yêu cầu này.
      void Promise.all(fetchedCrops.map(async crop => {
        const profiles = await cropService.getGrowthProfiles(crop.cropId).catch(() => []);
        return [crop.cropId, Array.isArray(profiles) ? profiles : []] as const;
      })).then(entries => {
        setCropProfiles(Object.fromEntries(entries));
        setProfilesLoaded(true);
      });
    }

    const firstFarm = fetchedFarms[0];
    if (firstFarm) {
      const busyZoneIds = new Set(
        batches
          .filter(b => {
            const st = (b.status || '').toUpperCase();
            return st === 'ACTIVE' || st === 'INPROGRESS' || st === 'IN_PROGRESS';
          })
          .map(b => b.zoneId)
      );
      const firstCrop = fetchedCrops[0];
      const firstVariety = fetchedVarieties.find(variety => variety.cropId === firstCrop?.cropId);
      const defaultZone = zonesWithMeta.find(zone => zone.farmId === firstFarm.farmId && !busyZoneIds.has(zone.zoneId));
      setNewBatchForm(prev => prev.farmId ? prev : ({
        ...prev,
        farmId: firstFarm.farmId,
        zoneId: defaultZone?.zoneId || '',
        cropId: firstCrop?.cropId || '',
        varietyId: firstVariety?.varietyId || '',
        name: firstCrop ? `[${firstVariety?.name || firstCrop.name}] Đợt 1 - ${new Date().getFullYear()}` : 'Đợt trồng mới',
      }));
    }

    try {
      const scheduledZones = [...new Set(batches.map(batch => batch.zoneId))];
      const zoneSchedules = await Promise.all(scheduledZones.map(zoneId => controlService.getSchedules(zoneId).catch(() => [])));
      setSchedules(zoneSchedules.flat());
      setPlantingBatches(batches);
    } catch (err) {
      setErrorMessage(extractApiError(err));
    } finally {
      setLoadingBatches(false);
    }
  };

  useEffect(() => {
    void loadData(true);
  }, []);

  const scheduleZoneId = isScheduleModalOpen ? selectedSeason?.zoneId : undefined;
  useEffect(() => {
    if (!scheduleZoneId) return;
    const controller = new AbortController();
    controlService.getActuators(scheduleZoneId, controller.signal)
      .then((items: Actuator[]) => {
        if (controller.signal.aborted) return;
        const available = items.filter(a => a.zoneId === scheduleZoneId && a.isIrrigationActuator);
        setActuators(available);
        setScheduleForm(form => ({ ...form, actuatorId: available[0]?.actuatorId ?? '' }));
        setActuatorStatus('ready');
      })
      .catch(err => {
        if (controller.signal.aborted) return;
        setScheduleError(extractApiError(err));
        setActuatorStatus('error');
      });
    return () => controller.abort();
  }, [scheduleZoneId]);

  // Đến từ nút “Tạo vụ mùa” của Zone: mở sẵn form với Zone đó và cây của Zone (nếu có).
  useEffect(() => {
    const zid = searchParams.get('zoneId');
    if (!zid || !profilesLoaded || zones.length === 0) return;
    const z = zones.find(x => x.zoneId === zid);
    if (!z) return;
    setActiveTab('PLANTING_CROPS');
    setNewBatchForm(prev => ({ ...prev, zoneId: z.zoneId, farmId: z.farmId }));
    if (z.cropId) handleCropChange(z.cropId);
    setIsNewBatchModalOpen(true);
    setSearchParams({}, { replace: true });
  }, [zones, searchParams, profilesLoaded]);

  // Cascade dropdown: Available zones based on selected farm in form
  const availableZonesForForm = useMemo(() => {
    if (!newBatchForm.farmId) return zones;
    return zones.filter(z => z.farmId === newBatchForm.farmId);
  }, [zones, newBatchForm.farmId]);

  // Cascade dropdown: Available varieties strictly filtered by selected crop (Item 10)
  const availableVarietiesForForm = useMemo(() => {
    if (!newBatchForm.cropId) return [];
    return varieties.filter(v => v.cropId === newBatchForm.cropId);
  }, [varieties, newBatchForm.cropId]);

  // Handler: When user selects a farm in new batch modal
  const handleFarmChange = (newFarmId: string) => {
    const matchingZones = zones.filter(z => z.farmId === newFarmId);
    const firstAvailableZone = matchingZones.find(z => !activeZoneIds.has(z.zoneId));
    setNewBatchForm(prev => ({
      ...prev,
      farmId: newFarmId,
      zoneId: firstAvailableZone?.zoneId || '',
    }));
  };

  const profileIdOf = (p: any): string => p?.growthProfileId || p?.profileId || p?.id || '';
  // Hồ sơ gắn riêng cho một giống chỉ dùng với giống đó; hồ sơ chung (không có giống) dùng khi không chọn giống. Backend đòi khớp đúng.
  const pickProfile = (cropId: string, varietyId?: string) => {
    const profiles = cropProfiles[cropId] ?? [];
    return profiles.find(p => p.varietyId && p.varietyId === varietyId) ?? profiles.find(p => !p.varietyId) ?? profiles[0];
  };
  const selectableCrops = crops.filter(c => (cropProfiles[c.cropId]?.length ?? 0) > 0);
  const cropsWithoutProfile = profilesLoaded ? crops.filter(c => (cropProfiles[c.cropId]?.length ?? 0) === 0) : [];

  // Handler: When user selects a crop in new batch modal -> CASCADE to varieties
  const handleCropChange = (newCropId: string) => {
    const matchingVars = varieties.filter(v => v.cropId === newCropId);
    const chosenCrop = crops.find(c => c.cropId === newCropId);
    const varName = matchingVars[0]?.name || chosenCrop?.name || 'Giống mới';

    const cycleDays = Math.max(20, chosenCrop?.growthCycleDays || 45);
    const startMs = newBatchForm.startDate ? new Date(newBatchForm.startDate).getTime() : Date.now();
    const baseMs = Number.isFinite(startMs) ? startMs : Date.now();
    const matchedProfile = pickProfile(newCropId, matchingVars[0]?.varietyId);

    setNewBatchForm(prev => ({
      ...prev,
      cropId: newCropId,
      growthProfileId: profileIdOf(matchedProfile),
      varietyId: matchedProfile?.varietyId || '',
      name: `[${varName}] Đợt 1 - ${new Date().getFullYear()}`,
      // auto adjust expected end date based on crop growth cycle (min 20 days)
      expectedEndDate: new Date(baseMs + cycleDays * 86400000).toISOString().slice(0, 10),
    }));
  };

  // Handler: When user selects variety in new batch modal
  const handleVarietyChange = (newVarietyId: string) => {
    const chosenVar = varieties.find(v => v.varietyId === newVarietyId);
    const matchedProfile = pickProfile(newBatchForm.cropId, newVarietyId);
    setNewBatchForm(prev => ({
      ...prev,
      varietyId: newVarietyId,
      growthProfileId: profileIdOf(matchedProfile) || prev.growthProfileId,
      name: chosenVar ? `[${chosenVar.name}] Đợt 1 - ${new Date().getFullYear()}` : prev.name,
    }));
  };

  // Filtered planting crops (Tab 1)
  const filteredBatches = useMemo(() => {
    return plantingBatches.filter(b => {
      if (filterFarmId !== 'ALL' && b.farmId !== filterFarmId) return false;
      if (filterZoneId !== 'ALL' && b.zoneId !== filterZoneId) return false;
      if (filterStatus !== 'ALL') {
        const s = (b.status || '').toUpperCase();
        if (filterStatus === 'ACTIVE' && s !== 'ACTIVE' && s !== 'INPROGRESS' && s !== 'IN_PROGRESS') return false;
        if (filterStatus === 'HARVESTED' && s !== 'HARVESTED' && s !== 'COMPLETED') return false;
        if (filterStatus === 'PLANNED' && s !== 'PLANNED' && s !== 'UPCOMING') return false;
      }
      return true;
    });
  }, [plantingBatches, filterFarmId, filterZoneId, filterStatus]);

  // Filtered master seasons (Tab 2)
  const filteredMasterSeasons = useMemo(() => {
    const q = seasonSearchQuery.trim().toLowerCase();
    return farmingSeasons.filter(s => {
      if (seasonYearFilter !== 'ALL' && s.year !== Number(seasonYearFilter)) return false;
      if (seasonStatusFilter !== 'ALL' && s.status.toLowerCase() !== seasonStatusFilter.toLowerCase()) return false;
      if (q) {
        const parsed = parseMasterSeasonDescription(s.description);
        const entriesText = parsed.entries.map(e => `${e.zoneName} ${e.crops} ${e.note}`).join(' ');
        const hay = `${s.name} ${s.code} ${parsed.summary} ${entriesText}`.toLowerCase();
        if (!hay.includes(q)) return false;
      }
      return true;
    });
  }, [farmingSeasons, seasonYearFilter, seasonStatusFilter, seasonSearchQuery]);
  const availableSeasonYears = useMemo(() => [...new Set(farmingSeasons.map(s => s.year))].sort((a, b) => b - a), [farmingSeasons]);

  // Active zone IDs
  const activeZoneIds = useMemo(() => {
    const ids = new Set<string>();
    for (const b of plantingBatches) {
      const s = (b.status || '').toUpperCase();
      if (s === 'ACTIVE' || s === 'INPROGRESS' || s === 'IN_PROGRESS') ids.add(b.zoneId);
    }
    return ids;
  }, [plantingBatches]);

  // Submit Handler: Create or Update Master Season (Item 8)
  const handleSaveMasterSeason = async (e: React.FormEvent) => {
    e.preventDefault();
    setErrorMessage(null);

    const trimmedCode = masterSeasonForm.code.trim().toUpperCase();
    const trimmedName = masterSeasonForm.name.trim();
    if (!trimmedCode || !trimmedName) {
      setErrorMessage('Vui lòng nhập đầy đủ Mã vụ mùa và Tên vụ mùa.');
      return;
    }
    const duplicateCode = farmingSeasons.some(
      s => s.id !== editingMasterSeason?.id && s.code.trim().toUpperCase() === trimmedCode,
    );
    if (duplicateCode) {
      setErrorMessage(`Mã vụ mùa "${trimmedCode}" đã tồn tại. Vui lòng chọn mã khác.`);
      return;
    }
    // Validation: StartDate < EndDate
    if (!masterSeasonForm.startDate || !masterSeasonForm.endDate || new Date(masterSeasonForm.endDate) <= new Date(masterSeasonForm.startDate)) {
      setErrorMessage('Lỗi validation: Ngày kết thúc vụ mùa phải sau ngày bắt đầu!');
      return;
    }

    const serializedDescription = serializeMasterSeasonDescription(
      masterSeasonForm.description,
      masterSeasonForm.zoneCropEntries,
    );

    setSavingMasterSeason(true);
    try {
      if (editingMasterSeason) {
        const updated = await farmingSeasonService.updateSeason(editingMasterSeason.id, {
          code: trimmedCode,
          name: trimmedName,
          year: Number(masterSeasonForm.year),
          startDate: masterSeasonForm.startDate,
          endDate: masterSeasonForm.endDate,
          description: serializedDescription,
          status: masterSeasonForm.status,
        });
        setFarmingSeasons(prev => prev.map(s => s.id === updated.id ? updated : s));
        setSuccessToast(`Đã cập nhật thông tin vụ mùa [${updated.name}]!`);
      } else {
        const created = await farmingSeasonService.createSeason({
          code: trimmedCode,
          name: trimmedName,
          year: Number(masterSeasonForm.year),
          startDate: masterSeasonForm.startDate,
          endDate: masterSeasonForm.endDate,
          description: serializedDescription,
          status: masterSeasonForm.status,
        });
        setFarmingSeasons(prev => [created, ...prev]);
        setSuccessToast(`Đã tạo mới Vụ mùa [${created.name}] thành công!`);
      }
      setIsMasterSeasonModalOpen(false);
      setEditingMasterSeason(null);
      setTimeout(() => setSuccessToast(null), 4000);
    } catch (err: any) {
      setErrorMessage(`Lỗi: ${extractApiError(err)}`);
    } finally {
      setSavingMasterSeason(false);
    }
  };

  // Submit Handler: Create New Planting Crop in Zone (Item 9 & 10)
  const handleCreatePlantingBatch = async (e: React.FormEvent) => {
    e.preventDefault();
    setErrorMessage(null);

    if (!newBatchForm.zoneId) {
      setErrorMessage('Vui lòng chọn Khu vực (Zone) để lập đợt trồng!');
      return;
    }
    if (activeZoneIds.has(newBatchForm.zoneId)) {
      setErrorMessage('Khu vực này đang có mùa vụ hoạt động. Vui lòng kết thúc vụ hiện tại trước khi bắt đầu vụ mới.');
      return;
    }
    if (!newBatchForm.cropId) {
      setErrorMessage('Vui lòng chọn Loại cây trồng!');
      return;
    }
    if (!newBatchForm.name.trim()) {
      setErrorMessage('Vui lòng nhập Tên đợt trồng!');
      return;
    }
    if (!newBatchForm.startDate || !newBatchForm.expectedEndDate) {
      setErrorMessage('Vui lòng chọn đầy đủ ngày gieo trồng và ngày dự kiến thu hoạch!');
      return;
    }
    // Validation: ExpectedEndDate >= StartDate + 20 days
    const durationDays = Math.round((new Date(newBatchForm.expectedEndDate).getTime() - new Date(newBatchForm.startDate).getTime()) / 86400000);
    if (!Number.isFinite(durationDays) || durationDays < 20) {
      setErrorMessage('Lỗi validation: Ngày dự kiến thu hoạch phải sau ngày gieo trồng ít nhất 20 ngày!');
      return;
    }

    try {
      const chosenCrop = crops.find(c => c.cropId === newBatchForm.cropId);
      const chosenZone = zones.find(z => z.zoneId === newBatchForm.zoneId);

      // Vụ mùa bắt buộc dựa trên hồ sơ sinh trưởng của đúng cây đã chọn; không có thì không tạo.
      const selectedProfile = (cropProfiles[newBatchForm.cropId] ?? []).find(p => profileIdOf(p) === newBatchForm.growthProfileId) ?? pickProfile(newBatchForm.cropId, newBatchForm.varietyId);
      const targetProfileId = profileIdOf(selectedProfile);
      // Giống gửi lên theo đúng hồ sơ đã chọn (hồ sơ chung thì không có giống), để backend xác nhận khớp.
      const seasonVarietyId: string | undefined = selectedProfile?.varietyId || undefined;
      if (!targetProfileId) {
        setErrorMessage(`Loại cây "${chosenCrop?.name || ''}" chưa có hồ sơ sinh trưởng nên chưa thể lập đợt trồng. Hãy tạo hồ sơ sinh trưởng cho cây này trước.`);
        return;
      }

      // Cây của Zone là thuộc tính riêng; chỉ gán/đổi khi Owner xác nhận rõ ràng.
      let setZoneCrop = false;
      if (chosenZone?.cropId !== newBatchForm.cropId || (chosenZone?.varietyId && seasonVarietyId && chosenZone.varietyId !== seasonVarietyId)) {
        const message = chosenZone?.currentCrop
          ? `Zone đang gán cây "${chosenZone.currentCrop}". Bắt đầu vụ cây "${chosenCrop?.name}" sẽ đổi cây của Zone sang cây này. Xác nhận?`
          : `Zone chưa được gán cây. Gán cây "${chosenCrop?.name}" cho Zone khi bắt đầu vụ này?`;
        if (!window.confirm(message)) return;
        setZoneCrop = true;
      }

      await seasonService.createSeason(newBatchForm.zoneId, {
        name: newBatchForm.name.trim(),
        setZoneCrop,
        cropId: newBatchForm.cropId,
        varietyId: seasonVarietyId,
        growthProfileId: targetProfileId,
        startDate: newBatchForm.startDate,
        expectedEndDate: newBatchForm.expectedEndDate,
      });

      setIsNewBatchModalOpen(false);
      setSuccessToast(`Đã lập thành công đợt trồng mới tại ${chosenZone?.name || 'khu vực đã chọn'}!`);
      setTimeout(() => setSuccessToast(null), 4000);
      await loadData();
    } catch (err: any) {
      console.error(err);
      setErrorMessage(`Lỗi: ${extractApiError(err)}`);
    }
  };

  const handleStartPlantingSeason = async (batch: PlantingSeason) => {
    if (!batch.zoneId || !batch.plantingSeasonId) return;
    if (activeZoneIds.has(batch.zoneId)) {
      setErrorMessage(`Khu vực "${batch.zoneName}" đang có vụ hoạt động. Vui lòng kết thúc vụ đang chạy trước khi bắt đầu vụ dự kiến này.`);
      return;
    }
    if (!window.confirm(`Bắt đầu vụ "${batch.name}" trên ${batch.zoneName}? Hệ thống sẽ kích hoạt theo dõi sinh trưởng và ngưỡng cảm biến cho khu vực này.`)) {
      return;
    }
    setErrorMessage(null);
    try {
      await seasonService.startSeason(batch.zoneId, batch.plantingSeasonId);
      setSuccessToast(`Đã bắt đầu vụ mùa cho ${batch.zoneName}.`);
      window.setTimeout(() => setSuccessToast(null), 4000);
      await loadData();
    } catch (err: any) {
      setErrorMessage(`Không thể bắt đầu vụ mùa: ${extractApiError(err)}`);
    }
  };

  // Open Edit Master Season
  const handleOpenEditMasterSeason = (s: FarmingSeason) => {
    const parsed = parseMasterSeasonDescription(s.description);
    setEditingMasterSeason(s);
    setMasterSeasonForm({
      code: s.code,
      name: s.name,
      year: s.year,
      startDate: s.startDate,
      endDate: s.endDate,
      description: parsed.summary,
      status: s.status,
      zoneCropEntries: parsed.entries,
    });
    setErrorMessage(null);
    setIsMasterSeasonModalOpen(true);
  };

  // Delete Master Season
  const handleDeleteMasterSeason = async (s: FarmingSeason) => {
    if (!window.confirm(`Bạn có chắc chắn muốn lưu trữ vụ mùa [${s.name}]?`)) {
      return;
    }
    try {
      await farmingSeasonService.deleteSeason(s.id);
      setFarmingSeasons(prev => prev.filter(item => item.id !== s.id));
      setSuccessToast(`Đã lưu trữ vụ mùa [${s.name}]!`);
      setTimeout(() => setSuccessToast(null), 3500);
    } catch (err: any) {
      setErrorMessage(extractApiError(err));
    }
  };

  // Open Zone History Modal
  const handleOpenZoneHistory = (zoneId: string, zoneName: string) => {
    setSelectedZoneForHistory({ zoneId, zoneName });
    setIsZoneHistoryModalOpen(true);
  };

  // Setup Schedule Modal
  const handleOpenSetupSchedule = (season: PlantingSeason) => {
    setSelectedSeason(season);
    setActuatorStatus("loading");
    setActuators([]);
    setScheduleError('');
    setScheduleForm({
      name: `Lịch tưới ${season.name}`.slice(0, 200),
      actuatorId: '',
      startTime: '',
      durationMinutes: 1,
    });
    setIsScheduleModalOpen(true);
  };

  // Save Schedule
  const handleSaveSeasonSchedule = async (e: React.FormEvent<HTMLFormElement>) => {
    e.preventDefault();
    if (!selectedSeason || !scheduleForm.actuatorId || savingSchedule) return;
    setScheduleError('');
    const startTime = new FormData(e.currentTarget).get('startTime');
    if (typeof startTime !== 'string' || !/^([01]\d|2[0-3]):[0-5]\d$/.test(startTime)) {
      setScheduleError('Chọn giờ tưới hợp lệ.');
      return;
    }
    setScheduleForm(form => ({ ...form, startTime }));
    setSavingSchedule(true);
    try {
      const [hour, minute] = startTime.split(':').map(Number);
      const created = await controlService.createPlantingSeasonSchedule(selectedSeason.zoneId, {
        name: scheduleForm.name.trim(),
        actuatorId: scheduleForm.actuatorId,
        plantingSeasonId: selectedSeason.plantingSeasonId,
        cronExpression: `${minute} ${hour} * * *`,
        durationSeconds: scheduleForm.durationMinutes * 60,
      });
      setIsScheduleModalOpen(false);
      setSuccessToast(`Đã lưu lịch tưới. Lần chạy tiếp theo ${formatIrrigationTime(created.nextRunAtUtc, created.timeZone)}.`);
      setSchedules(existing => [...existing, created]);
      setTimeout(() => setSuccessToast(null), 3500);
    } catch (error) {
      setScheduleError(extractApiError(error));
    } finally {
      setSavingSchedule(false);
    }
  };

  // Open VietGAP Log Modal
  const handleExportSeasonExcel = async (zoneId: string) => {
    try {
      setIsExportingSeasonExcel(true);
      const { blob, fileName } = await reportService.exportSeasonSummaryExcel(zoneId);
      reportService.downloadBlob(blob, fileName);
      setSuccessToast(`Đã xuất file báo cáo vụ mùa: ${fileName}`);
      setTimeout(() => setSuccessToast(null), 4000);
    } catch (err) {
      setErrorMessage(`Lỗi xuất Excel vụ mùa: ${extractApiError(err)}`);
      setTimeout(() => setErrorMessage(null), 5000);
    } finally {
      setIsExportingSeasonExcel(false);
    }
  };

  return (
    <div className="space-y-6 max-w-7xl mx-auto pb-12">
      {/* Page Header */}
      <PageHeader>
        <div>
          <h1 className={pageTitleClassName}>
            <Calendar className="text-[#119653]" size={22} />
            Vụ mùa và đợt trồng
          </h1>
        </div>

        {/* Action Buttons based on active tab */}
        <div className="flex items-center gap-2">
          <Button
            variant="outline"
            className="border-emerald-600 text-emerald-800 hover:bg-emerald-50 font-bold text-xs"
            onClick={() => navigate('/owner/growth-profiles')}
          >
            <Sliders size={15} className="mr-1.5 text-emerald-600" /> Cấu hình Canh tác
          </Button>
          {activeTab === 'PLANTING_CROPS' ? (
            <Button
              className="bg-[#119653] hover:bg-[#0e8046] text-white font-bold text-xs shadow-xs"
              onClick={() => {
                setErrorMessage(null);
                setIsNewBatchModalOpen(true);
              }}
            >
              <Plus size={15} className="mr-1.5" /> Lập đợt trồng
            </Button>
          ) : (
            <Button
              className="bg-[#119653] hover:bg-[#0e8046] text-white font-bold text-xs shadow-xs"
              onClick={() => {
                setEditingMasterSeason(null);
                setMasterSeasonForm({
                  code: '', name: '',
                  year: new Date().getFullYear(),
                  startDate: '', endDate: '', description: '',
                  status: 'Active',
                  zoneCropEntries: [{ zoneName: '', crops: '', note: '' }],
                });
                setErrorMessage(null);
                setIsMasterSeasonModalOpen(true);
              }}
            >
              <Plus size={15} className="mr-1.5" /> Tạo vụ mùa
            </Button>
          )}
        </div>
      </PageHeader>

      {/* Toast Notifications */}
      {successToast && (
        <div className="p-3.5 bg-emerald-50 border border-emerald-200 rounded-xl text-xs font-semibold text-emerald-900 flex items-center gap-2 shadow-2xs">
          <CheckCircle2 size={16} className="text-emerald-600 shrink-0" />
          <span>{successToast}</span>
        </div>
      )}
      {errorMessage && (
        <div className="p-3.5 bg-rose-50 border border-rose-200 rounded-xl text-xs font-semibold text-rose-900 flex items-center gap-2 shadow-2xs">
          <AlertTriangle size={16} className="text-rose-600 shrink-0" />
          <span>{errorMessage}</span>
        </div>
      )}

      {/* Main Tabs Navigation */}
      <div className="flex border-b border-slate-200 bg-white rounded-t-xl px-4 pt-3 gap-2">
        <button
          type="button"
          onClick={() => setActiveTab('PLANTING_CROPS')}
          className={`pb-3 px-4 font-bold text-xs flex items-center gap-2 border-b-2 transition-all cursor-pointer ${activeTab === 'PLANTING_CROPS'
            ? 'border-[#119653] text-[#119653]'
            : 'border-transparent text-slate-500 hover:text-slate-800'
            }`}
        >
          <Sprout size={16} />
          <span>Đợt trồng</span>
          <span className="px-2 py-0.5 rounded-full text-[10px] bg-slate-100 font-mono text-slate-700">
            {plantingBatches.length}
          </span>
        </button>

        <button
          type="button"
          onClick={() => setActiveTab('SEASONS')}
          className={`pb-3 px-4 font-bold text-xs flex items-center gap-2 border-b-2 transition-all cursor-pointer ${activeTab === 'SEASONS'
            ? 'border-[#119653] text-[#119653]'
            : 'border-transparent text-slate-500 hover:text-slate-800'
            }`}
        >
          <Calendar size={16} />
          <span>Vụ mùa</span>
          <span className={`px-2 py-0.5 rounded-full text-[11px] font-mono ${activeTab === 'SEASONS' ? 'bg-emerald-50 text-emerald-700' : 'bg-slate-100 text-slate-700'}`}>
            {farmingSeasons.length}
          </span>
        </button>
      </div>

      {/* ══════════════════════════════════════════════════════════════════════════ */}
      {/* TAB 1: PLANTING CROPS (ITEM 9 & 10) */}
      {/* ══════════════════════════════════════════════════════════════════════════ */}
      {activeTab === 'PLANTING_CROPS' && (
        <div className="space-y-5">
          {/* Filters Bar */}
          <div className="p-3 bg-white border border-slate-200 rounded-xl shadow-xs">
            <div className="grid grid-cols-1 sm:grid-cols-3 gap-2 text-xs">
              <div>
                <select aria-label="Trang trại"
                  value={filterFarmId}
                  onChange={e => {
                    setFilterFarmId(e.target.value);
                    setFilterZoneId('ALL');
                  }}
                  className="w-full px-3 py-2 bg-slate-50 border border-slate-200 rounded-lg text-slate-800"
                >
                  <option value="ALL">Trang trại: Tất cả</option>
                  {farms.map(f => (
                    <option key={f.farmId} value={f.farmId}>{f.name}</option>
                  ))}
                </select>
              </div>

              <div>
                <select aria-label="Khu vực"
                  value={filterZoneId}
                  onChange={e => setFilterZoneId(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-50 border border-slate-200 rounded-lg text-slate-800"
                >
                  <option value="ALL">Khu vực: Tất cả</option>
                  {(filterFarmId === 'ALL' ? zones : zones.filter(z => z.farmId === filterFarmId)).map(z => (
                    <option key={z.zoneId} value={z.zoneId}>{z.name} ({z.farmName || 'Trang trại'})</option>
                  ))}
                </select>
              </div>

              <div>
                <select aria-label="Trạng thái đợt trồng"
                  value={filterStatus}
                  onChange={e => setFilterStatus(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-50 border border-slate-200 rounded-lg text-slate-800"
                >
                  <option value="ALL">Trạng thái: Tất cả</option>
                  <option value="ACTIVE">Đang sinh trưởng</option>
                  <option value="PLANNED">Lên kế hoạch</option>
                  <option value="HARVESTED">Đã thu hoạch</option>
                </select>
              </div>
            </div>
          </div>

          {/* List of Planting Batches */}
          {loadingBatches ? (
            <p role="status" className="rounded-xl border border-slate-200 bg-white p-4 text-sm text-slate-600">Đang tải đợt trồng…</p>
          ) : filteredBatches.length === 0 ? (
            <div className="p-12 bg-white border border-dashed border-slate-300 rounded-2xl text-center space-y-3">
              <Sprout size={36} className="text-slate-300 mx-auto" />
              <div className="font-bold text-slate-700 text-sm">Chưa tìm thấy đợt trồng nào phù hợp</div>
              <p className="text-xs text-slate-500 max-w-md mx-auto">
                Hãy nhấn nút <strong>"Lập Đợt Trồng Mới"</strong> phía trên để gieo trồng đợt đầu tiên cho phân khu của bạn.
              </p>
              <Button onClick={() => setIsNewBatchModalOpen(true)} className="bg-[#119653] text-white text-xs">
                <Plus size={14} className="mr-1" /> Lập Đợt Trồng Ngay
              </Button>
            </div>
          ) : (
            <div className="space-y-4">
              {filteredBatches.map(b => {
                const batchSchedules = schedules.filter(sch => sch.plantingSeasonId === b.plantingSeasonId);

                return (
                  <div key={b.plantingSeasonId} className="p-6 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-4 hover:border-emerald-300 transition-all">
                    {/* Header line */}
                    <div className="flex flex-col sm:flex-row sm:items-start justify-between gap-3">
                      <div className="space-y-1">
                        <div className="flex items-center gap-2 flex-wrap">
                          <span className="text-[10px] font-mono font-bold px-2 py-0.5 rounded bg-emerald-50 text-emerald-800 border border-emerald-200">
                            Loài: {b.cropName}
                          </span>
                          <span className="text-[10px] font-mono font-bold px-2 py-0.5 rounded bg-purple-50 text-purple-800 border border-purple-200 flex items-center gap-1">
                            <Tag size={10} /> Giống: {b.varietyName || 'Chưa có giống'}
                          </span>
                        </div>

                        <h3 className="text-base font-bold text-slate-900 mt-1">{b.name}</h3>
                        <p className="text-xs text-slate-500 flex items-center gap-1.5">
                          <span>Phân khu: <strong className="text-slate-800">{b.zoneName}</strong></span>
                          <span>•</span>
                          <span>Nông trại: <strong className="text-slate-700">{b.farmName || 'Trang trại'}</strong></span>
                        </p>
                      </div>

                      <div className="flex items-center gap-2 shrink-0">
                        <StatusBadge status={b.status} />
                        {String(b.status).toUpperCase() === 'PLANNED' && (
                          <Button size="sm" variant="primary" onClick={() => void handleStartPlantingSeason(b)}>
                            <Play size={12} className="mr-1" /> Bắt đầu vụ
                          </Button>
                        )}
                        <button
                          type="button"
                          onClick={() => handleOpenZoneHistory(b.zoneId, b.zoneName || 'Phân khu')}
                          className="px-2.5 py-1 text-[11px] bg-slate-100 hover:bg-slate-200 text-slate-700 rounded-lg font-medium transition-colors flex items-center gap-1 cursor-pointer"
                          title="Xem toàn bộ lịch sử các đợt trồng qua các năm của phân khu này"
                        >
                          <History size={12} /> Lịch sử khu vực
                        </button>
                      </div>
                    </div>

                    {/* Progress Bar */}
                    <div>
                      {(() => {
                        const progress = getGrowthProgressPercent(b);
                        return <>
                          <div className="flex justify-between text-xs text-slate-700 font-medium mb-1">
                            <span>Tiến độ sinh trưởng đợt trồng</span>
                            <span className="text-emerald-800 font-bold">{progress}%</span>
                          </div>
                          <div className="w-full h-2 bg-slate-100 border border-slate-200 rounded-full overflow-hidden">
                            <div className="h-full bg-[#119653] rounded-full transition-all duration-500" style={{ width: `${progress}%` }} />
                          </div>
                        </>;
                      })()}
                    </div>

                    {/* Key Dates & Stage Specs */}
                    <div className="grid grid-cols-2 sm:grid-cols-4 gap-3 p-3.5 bg-slate-50/80 border border-slate-100 rounded-xl text-xs">
                      <div>
                        <span className="text-slate-500 block text-[10px]">Ngày gieo trồng</span>
                        <strong className="text-slate-900">{b.startDate}</strong>
                      </div>
                      <div>
                        <span className="text-slate-500 block text-[10px]">Dự kiến thu hoạch</span>
                        <strong className="text-slate-900">{b.expectedEndDate}</strong>
                      </div>
                      <div>
                        <span className="text-slate-500 block text-[10px]">Giai đoạn hiện tại</span>
                        <strong className="text-slate-900">{b.currentGrowthStageName || 'Chưa xác định'}</strong>
                      </div>
                      <div className="text-right">
                        <span className="text-slate-500 block text-[10px]">Sản lượng thực tế</span>
                        <strong className="text-emerald-700 font-bold">{b.actualYieldKg != null ? `${b.actualYieldKg} kg` : 'Chưa chốt thu hoạch'}</strong>
                      </div>
                    </div>

                    {/* Irrigation & VietGAP Actions */}
                    <div className="p-3.5 bg-emerald-50/40 border border-emerald-200 rounded-xl space-y-3">
                      <div className="flex items-center justify-between flex-wrap gap-2">
                        <h4 className="text-xs font-bold text-slate-900 uppercase tracking-wider flex items-center gap-1.5">
                          <Droplets size={14} className="text-emerald-700" /> Canh tác và thu hoạch
                        </h4>
                        <div className="flex items-center gap-2 flex-wrap">
                          <Button size="sm" variant="outline" onClick={() => setActivitySeason(b)}>
                            <History size={13} className="mr-1.5" /> Nhật ký hoạt động
                          </Button>
                          <Button size="sm" variant="outline" onClick={() => setHistorySeason(b)}>
                            <History size={13} className="mr-1.5" /> Lịch sử tưới
                          </Button>
                          <Button size="sm" variant="outline" onClick={() => navigate(`/owner/tasks?farmId=${encodeURIComponent(b.farmId)}&plantingSeasonId=${encodeURIComponent(b.plantingSeasonId)}`)}>
                            <ClipboardList size={13} className="mr-1.5" /> Công việc
                          </Button>
                          {(b.status === 'ACTIVE' || b.status === 'Completed' || b.status === 'COMPLETED') && (
                            <Button size="sm" variant="outline" onClick={() => setHarvestSeason(b)}>
                              <Package size={13} className="mr-1.5" /> Sản lượng
                            </Button>
                          )}
                          {b.status === 'ACTIVE' && (
                            <Button size="sm" variant="primary" onClick={() => handleOpenSetupSchedule(b)}>
                              <Clock size={13} className="mr-1.5" /> Lịch tưới
                            </Button>
                          )}
                        </div>
                      </div>

                      {batchSchedules.length > 0 && (
                        <div className="grid grid-cols-1 md:grid-cols-2 gap-2 pt-1">
                          {batchSchedules.map(sch => (
                            <div key={sch.scheduleId} className="p-2.5 bg-white border border-slate-200 rounded-lg text-xs space-y-1">
                              <span className="font-semibold text-slate-800 flex items-center gap-1">
                                <Clock size={12} className="text-emerald-600" /> {sch.name}
                              </span>
                              <p className="text-slate-600">
                                {sch.startTime} hằng ngày · {sch.durationSeconds != null && sch.durationSeconds % 60 !== 0
                                  ? `${sch.durationSeconds} giây`
                                  : `${sch.durationMinutes} phút`}
                                {sch.isActive && sch.nextRunAtUtc && ` · Lượt tiếp theo ${formatIrrigationTime(sch.nextRunAtUtc, sch.timeZone)}`}
                                {!sch.isActive && ' · Đã tạm ngưng'}
                              </p>
                            </div>
                          ))}
                        </div>
                      )}
                    </div>
                  </div>
                );
              })}
            </div>
          )}
        </div>
      )}

      {/* ══════════════════════════════════════════════════════════════════════════ */}
      {/* TAB 2: MASTER SEASONS (ITEM 8) */}
      {/* ══════════════════════════════════════════════════════════════════════════ */}
      {activeTab === 'SEASONS' && (
        <div className="space-y-4">
          {/* Compact Search & Filter Bar */}
          <div className="p-3.5 bg-white border border-slate-200 rounded-2xl shadow-xs flex flex-col lg:flex-row lg:items-center justify-between gap-3">
            <div className="flex flex-1 flex-wrap items-center gap-2.5 text-xs">
              <div className="relative flex-1 min-w-[220px] max-w-md">
                <Search size={14} className="absolute left-3 top-1/2 -translate-y-1/2 text-slate-400 pointer-events-none" aria-hidden="true" />
                <input
                  type="search"
                  aria-label="Tìm tên vụ, Zone hoặc cây trồng"
                  value={seasonSearchQuery}
                  onChange={e => setSeasonSearchQuery(e.target.value)}
                  placeholder="Tìm tên vụ, Zone hoặc cây trồng..."
                  className="w-full pl-9 pr-3 py-2 bg-slate-50 border border-slate-200 rounded-xl text-xs text-slate-900 placeholder:text-slate-500 focus:bg-white focus:outline-none focus:ring-2 focus:ring-emerald-500/25 focus:border-emerald-500 transition-colors"
                />
              </div>

              <select
                aria-label="Lọc theo năm vụ"
                value={seasonYearFilter}
                onChange={e => setSeasonYearFilter(e.target.value)}
                className="px-3 py-2 bg-slate-50 border border-slate-200 rounded-xl text-xs text-slate-800 font-medium focus:bg-white focus:outline-none focus:ring-2 focus:ring-emerald-500/25 focus:border-emerald-500"
              >
                <option value="ALL">Tất cả các năm</option>
                {availableSeasonYears.map(year => <option key={year} value={year}>Năm {year}</option>)}
              </select>

              <select
                aria-label="Lọc theo trạng thái vụ mùa"
                value={seasonStatusFilter}
                onChange={e => setSeasonStatusFilter(e.target.value)}
                className="px-3 py-2 bg-slate-50 border border-slate-200 rounded-xl text-xs text-slate-800 font-medium focus:bg-white focus:outline-none focus:ring-2 focus:ring-emerald-500/25 focus:border-emerald-500"
              >
                <option value="ALL">Tất cả trạng thái</option>
                <option value="Active">Đang diễn ra</option>
                <option value="Upcoming">Sắp tới</option>
                <option value="Completed">Đã hoàn thành</option>
              </select>
            </div>

            <div className="flex items-center justify-between lg:justify-end gap-3 text-xs text-slate-600">
              <span className="hidden xl:inline text-slate-500">Sổ ghi chép thời vụ độc lập theo năm</span>
              <span className="px-2.5 py-1 rounded-full bg-slate-100 text-slate-700 font-semibold whitespace-nowrap">
                {filteredMasterSeasons.length} vụ mùa
              </span>
            </div>
          </div>

          {/* Grid of Master Seasons */}
          {filteredMasterSeasons.length === 0 ? (
            <div className="p-10 bg-white border border-dashed border-slate-300 rounded-2xl text-center space-y-2">
              <Calendar size={28} className="mx-auto text-slate-400" aria-hidden="true" />
              <p className="text-sm font-semibold text-slate-700">Không tìm thấy vụ mùa phù hợp</p>
              <p className="text-xs text-slate-500">Thử đổi bộ lọc hoặc bấm &quot;Tạo vụ mùa&quot; để ghi chép một vụ mới.</p>
            </div>
          ) : (
            <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
              {filteredMasterSeasons.map(s => {
                const statusKey = s.status.toLowerCase();
                const statusPill = statusKey === 'active'
                  ? { label: 'Đang diễn ra', cls: 'bg-emerald-50 text-emerald-800 border-emerald-200', dot: 'bg-emerald-500' }
                  : statusKey === 'upcoming'
                    ? { label: 'Sắp tới', cls: 'bg-sky-50 text-sky-800 border-sky-200', dot: 'bg-sky-500' }
                    : statusKey === 'completed'
                      ? { label: 'Đã hoàn thành', cls: 'bg-slate-100 text-slate-700 border-slate-200', dot: 'bg-slate-500' }
                      : { label: s.status, cls: 'bg-slate-100 text-slate-700 border-slate-200', dot: 'bg-slate-400' };
                const parsed = parseMasterSeasonDescription(s.description);
                const durationDays = getDurationDays(s.startDate, s.endDate);

                return (
                  <article
                    key={s.id}
                    className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs hover:border-emerald-300 hover:shadow-sm transition-all flex flex-col justify-between gap-4"
                  >
                    <div className="space-y-3.5">
                      {/* Header */}
                      <div className="flex items-start justify-between gap-3">
                        <div className="min-w-0 space-y-1.5">
                          <div className="flex items-center gap-2 flex-wrap">
                            <span className="text-xs font-medium px-2 py-0.5 rounded-md bg-emerald-50/80 text-emerald-800 border border-emerald-200/70 whitespace-nowrap">
                              Năm {s.year}
                            </span>
                          </div>
                          <h3 className="text-base font-bold text-slate-900 leading-snug">{s.name}</h3>
                        </div>

                        <span className={`inline-flex items-center gap-1.5 text-xs font-semibold px-2.5 py-1 rounded-full border shrink-0 whitespace-nowrap ${statusPill.cls}`}>
                          <span className={`w-1.5 h-1.5 rounded-full ${statusPill.dot}`} aria-hidden="true" />
                          {statusPill.label}
                        </span>
                      </div>

                      {/* Optional description */}
                      {parsed.summary && (
                        <p className="text-xs text-slate-600 leading-relaxed line-clamp-2">
                          {parsed.summary.replace(/nhà màng/gi, 'phân khu')}
                        </p>
                      )}

                      {/* Compact timeline bar */}
                      <div className="flex flex-wrap items-center justify-between gap-2 px-3 py-2 bg-slate-50 rounded-xl border border-slate-200/80 text-xs">
                        <div className="flex items-center gap-2 text-slate-700 font-medium">
                          <Calendar size={14} className="text-emerald-600 shrink-0" aria-hidden="true" />
                          <span>{formatVnDate(s.startDate)}</span>
                          <ArrowRight size={12} className="text-slate-400 shrink-0" aria-hidden="true" />
                          <span>{formatVnDate(s.endDate)}</span>
                        </div>
                        {durationDays && (
                          <span className="text-xs font-semibold text-slate-600 whitespace-nowrap">
                            {durationDays} ngày
                          </span>
                        )}
                      </div>

                      {/* Manual Zone & Crop list */}
                      <div className="space-y-2">
                        <div className="flex items-center justify-between gap-2">
                          <span className="text-xs font-bold text-slate-800 flex items-center gap-1.5">
                            <Sprout size={14} className="text-emerald-600" aria-hidden="true" />
                            Danh sách cây trồng theo Zone
                            <span className="px-1.5 py-0.5 rounded-full bg-emerald-50 text-emerald-800 text-[11px] font-mono">
                              {parsed.entries.length}
                            </span>
                          </span>
                        </div>

                        {parsed.entries.length === 0 ? (
                          <button
                            type="button"
                            onClick={() => handleOpenEditMasterSeason(s)}
                            className="w-full p-3 rounded-xl border border-dashed border-slate-300 bg-slate-50/70 hover:bg-emerald-50/50 hover:border-emerald-300 text-xs text-slate-600 hover:text-emerald-800 font-medium transition-colors flex items-center justify-center gap-1.5 cursor-pointer"
                          >
                            <Plus size={14} aria-hidden="true" /> Chưa có ghi chép — bấm để thêm Zone &amp; cây trồng
                          </button>
                        ) : (
                          <div className="space-y-2">
                            {parsed.entries.map((entry, idx) => {
                              const cropTags = entry.crops
                                .split(/[,;]+/)
                                .map(c => c.trim())
                                .filter(Boolean);
                              return (
                                <div
                                  key={idx}
                                  className="p-2.5 bg-slate-50/80 rounded-xl border border-slate-200/80 flex flex-col gap-1.5"
                                >
                                  <div className="flex items-center justify-between gap-2">
                                    <span className="text-xs font-bold text-slate-900 flex items-center gap-1.5 min-w-0">
                                      <MapPin size={13} className="text-emerald-600 shrink-0" aria-hidden="true" />
                                      <span className="truncate">{entry.zoneName || 'Zone chưa đặt tên'}</span>
                                    </span>
                                    {entry.note && (
                                      <span className="text-[11px] font-medium px-2 py-0.5 rounded-md bg-white text-slate-600 border border-slate-200 shrink-0 whitespace-nowrap">
                                        {entry.note}
                                      </span>
                                    )}
                                  </div>
                                  <div className="flex flex-wrap gap-1.5 pl-5">
                                    {cropTags.length > 0 ? cropTags.map((crop, cIdx) => (
                                      <span
                                        key={cIdx}
                                        className="text-xs font-medium px-2 py-0.5 rounded-full bg-emerald-50 text-emerald-800 border border-emerald-200/80 whitespace-nowrap"
                                      >
                                        {crop}
                                      </span>
                                    )) : (
                                      <span className="text-xs text-slate-500">—</span>
                                    )}
                                  </div>
                                </div>
                              );
                            })}
                          </div>
                        )}
                      </div>
                    </div>

                    {/* Footer Actions */}
                    <div className="pt-3 border-t border-slate-100 flex items-center justify-end gap-2">
                      <button
                        type="button"
                        onClick={() => handleOpenEditMasterSeason(s)}
                        className="min-h-[34px] px-3 py-1.5 text-xs text-slate-700 hover:text-emerald-800 hover:bg-emerald-50 border border-slate-200 hover:border-emerald-200 rounded-lg font-semibold inline-flex items-center gap-1.5 transition-colors cursor-pointer"
                      >
                        <Edit2 size={13} aria-hidden="true" /> Sửa ghi chép
                      </button>
                      <button
                        type="button"
                        onClick={() => handleDeleteMasterSeason(s)}
                        className="min-h-[34px] px-3 py-1.5 text-xs text-rose-700 hover:bg-rose-50 border border-transparent hover:border-rose-200 rounded-lg font-semibold inline-flex items-center gap-1.5 transition-colors cursor-pointer"
                      >
                        <Trash2 size={13} aria-hidden="true" /> Lưu trữ
                      </button>
                    </div>
                  </article>
                );
              })}
            </div>
          )}
        </div>
      )}

      {/* ══════════════════════════════════════════════════════════════════════════ */}
      {/* MODAL 1: LẬP ĐỢT TRỒNG MỚI (ITEM 9 & 10 CASCADE DROPDOWN) */}
      {/* ══════════════════════════════════════════════════════════════════════════ */}
      <Modal
        isOpen={isNewBatchModalOpen}
        onClose={() => setIsNewBatchModalOpen(false)}
        title="Lập Đợt Trồng Mới Cho Phân Khu (PlantingCrop Batch)"
      >
        <form onSubmit={handleCreatePlantingBatch} className="space-y-4 text-xs max-h-[80vh] overflow-y-auto pr-1">
          {errorMessage && (
            <div className="p-3 bg-rose-50 border border-rose-200 rounded-xl text-rose-800 font-semibold flex items-center gap-2">
              <AlertTriangle size={15} className="text-rose-600 shrink-0" />
              <span>{errorMessage}</span>
            </div>
          )}

          {/* Educational notice */}
          <div className="p-3 bg-emerald-50 border border-emerald-200 rounded-xl space-y-1 text-emerald-950">
            <strong className="block font-bold">Quy trình Thiết lập Đợt Canh tác:</strong>
            <p className="text-[11px] leading-tight text-emerald-800">
              Chọn Nông trại ➔ Phân khu, Loại cây ➔ Giống cây phù hợp để tự động kích hoạt ngưỡng vi khí hậu IoT.
            </p>
          </div>

          {/* Step 1: Farm & Zone Selection */}
          <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <div>
              <label className="block text-slate-700 font-bold mb-1">Chọn Trang trại *</label>
              <select
                required
                value={newBatchForm.farmId}
                onChange={e => handleFarmChange(e.target.value)}
                className="w-full bg-white border border-slate-300 rounded-lg p-2 text-slate-900 focus:ring-1 focus:ring-emerald-500"
              >
                <option value="">-- Chọn Nông trại --</option>
                {farms.map(f => (
                  <option key={f.farmId} value={f.farmId}>{f.name}</option>
                ))}
              </select>
            </div>

            <div>
              <label className="block text-slate-700 font-bold mb-1">Chọn Khu vực *</label>
              <select
                required
                value={newBatchForm.zoneId}
                onChange={e => {
                  const zid = e.target.value;
                  setNewBatchForm(prev => ({ ...prev, zoneId: zid }));
                  // Cây của vụ mặc định là cây đã gán cho Zone (Owner vẫn đổi được và sẽ được hỏi xác nhận).
                  const zoneCropId = zones.find(z => z.zoneId === zid)?.cropId;
                  if (zoneCropId) handleCropChange(zoneCropId);
                }}
                className="w-full bg-white border border-slate-300 rounded-lg p-2 text-slate-900 focus:ring-1 focus:ring-emerald-500"
              >
                <option value="">-- Chọn Phân khu canh tác --</option>
                {availableZonesForForm.map(z => {
                  const hasActive = activeZoneIds.has(z.zoneId);
                  return (
                    <option key={z.zoneId} value={z.zoneId} disabled={hasActive}>
                      {z.name} (Diện tích: {z.areaM2 ?? '—'}m²){hasActive ? ' — Đang có vụ hoạt động' : ''}
                    </option>
                  );
                })}
              </select>
            </div>
          </div>

          {/* Step 2: Crop Selection */}
          <div className="grid grid-cols-1 gap-3">
            <div>
              <label className="block text-slate-700 font-bold mb-1">Chọn Loại Cây (Crop) *</label>
              <select
                required
                value={newBatchForm.cropId}
                onChange={e => handleCropChange(e.target.value)}
                className="w-full bg-white border border-slate-300 rounded-lg p-2 text-slate-900 focus:ring-1 focus:ring-emerald-500"
              >
                <option value="">-- Chọn Loài cây --</option>
                {selectableCrops.map(c => (
                  <option key={c.cropId} value={c.cropId}>{c.name} ({c.category || 'Rau ăn quả'})</option>
                ))}
              </select>
              {profilesLoaded && cropsWithoutProfile.length > 0 && (
                <p className="mt-1 text-[11px] text-amber-700">
                  Chỉ hiện loại cây đã có hồ sơ sinh trưởng. Chưa có hồ sơ: {cropsWithoutProfile.map(c => c.name).join(', ')}.
                </p>
              )}
              {newBatchForm.cropId && (cropProfiles[newBatchForm.cropId]?.length ?? 0) > 1 && (
                <div className="mt-2">
                  <label className="block text-[11px] font-semibold text-slate-600 mb-1">Hồ sơ sinh trưởng áp dụng</label>
                  <select
                    value={newBatchForm.growthProfileId}
                    onChange={e => {
                      const chosen = (cropProfiles[newBatchForm.cropId] ?? []).find(p => profileIdOf(p) === e.target.value);
                      setNewBatchForm(prev => ({ ...prev, growthProfileId: e.target.value, varietyId: chosen?.varietyId || '' }));
                    }}
                    className="w-full bg-white border border-slate-300 rounded-lg p-2 text-slate-900"
                  >
                    {cropProfiles[newBatchForm.cropId].map(p => (
                      <option key={profileIdOf(p)} value={profileIdOf(p)}>{(p.name || profileIdOf(p)) + (p.isSystemDefined ? ' — hệ thống' : ' — của trang trại')}</option>
                    ))}
                  </select>
                </div>
              )}
            </div>
          </div>

          {/* Step 3: Giống Cây Trồng (Plant Variety) */}
          <div className="p-3 bg-purple-50/70 border border-purple-200 rounded-xl space-y-2">
            <label className="block text-purple-950 font-bold text-xs flex items-center justify-between">
              <span className="flex items-center gap-1.5">
                <Tag size={13} className="text-purple-600" /> Chọn Giống Cây Trồng (Plant Variety)
              </span>
              <span className="text-[10px] text-purple-700 font-normal">
                {availableVarietiesForForm.length} giống phù hợp với loài đã chọn
              </span>
            </label>

            {availableVarietiesForForm.length > 0 ? (
              <select
                value={newBatchForm.varietyId}
                onChange={e => handleVarietyChange(e.target.value)}
                className="w-full bg-white border border-purple-300 rounded-lg p-2 text-slate-900 focus:ring-1 focus:ring-purple-500"
              >
                <option value="">-- Áp dụng giống chung (Theo hồ sơ cây) --</option>
                {availableVarietiesForForm.map(v => (
                  <option key={v.varietyId} value={v.varietyId}>
                    {v.name} {v.description ? `— ${v.description}` : ''}
                  </option>
                ))}
              </select>
            ) : (
              <div className="p-2.5 bg-white rounded-lg border border-purple-200 text-slate-600 text-[11px] flex items-center justify-between">
                <span>Loài cây này chưa có giống con. Hệ thống sẽ áp dụng giống chuẩn F1.</span>
                <span className="text-purple-800 font-bold">Giống Chuẩn F1 VietGAP</span>
              </div>
            )}
          </div>

          {/* Batch Name */}
          <div>
            <label className="block text-slate-700 font-bold mb-1">Tên Đợt Trồng (Planting Batch Name) *</label>
            <Input
              required
              value={newBatchForm.name}
              onChange={e => setNewBatchForm({ ...newBatchForm, name: e.target.value })}
              placeholder="VD: [Cà chua bi lùn F1] Đợt 1 - Vụ Đông Xuân 2026"
            />
          </div>

          {/* Dates: StartDate & ExpectedEndDate with Validation */}
          <div className="grid grid-cols-2 gap-3">
            <div>
              <label className="block text-slate-700 font-bold mb-1">Ngày Gieo Trồng *</label>
              <Input
                type="date"
                required
                value={newBatchForm.startDate}
                onChange={e => setNewBatchForm({ ...newBatchForm, startDate: e.target.value })}
              />
            </div>
            <div>
              <label className="block text-slate-700 font-bold mb-1">Dự Kiến Thu Hoạch *</label>
              <Input
                type="date"
                required
                value={newBatchForm.expectedEndDate}
                onChange={e => setNewBatchForm({ ...newBatchForm, expectedEndDate: e.target.value })}
              />
            </div>
          </div>

          {/* Agronomy Notes */}
          <div>
            <label className="block text-slate-700 font-bold mb-1">Ghi Chú Kỹ Thuật Canh Tác VietGAP</label>
            <Input
              value={newBatchForm.notes}
              onChange={e => setNewBatchForm({ ...newBatchForm, notes: e.target.value })}
              placeholder="Mật độ trồng, chế độ phân bón lót, tưới nhỏ giọt..."
            />
          </div>

          <div className="flex justify-end gap-2 pt-3 border-t border-slate-100">
            <Button variant="ghost" type="button" onClick={() => setIsNewBatchModalOpen(false)}>Hủy</Button>
            <Button variant="primary" type="submit" className="bg-[#119653] hover:bg-[#0e8046] text-white">
              Xác Nhận Lập Đợt Trồng
            </Button>
          </div>
        </form>
      </Modal>

      {/* ══════════════════════════════════════════════════════════════════════════ */}
      {/* MODAL 2: TẠO / SỬA VỤ MÙA CHUNG */}
      {/* ══════════════════════════════════════════════════════════════════════════ */}
      <Modal
        isOpen={isMasterSeasonModalOpen}
        onClose={() => { if (!savingMasterSeason) setIsMasterSeasonModalOpen(false); }}
        title={editingMasterSeason ? `Chỉnh sửa vụ mùa: ${editingMasterSeason.name}` : 'Tạo vụ mùa chung mới'}
        size="lg"
      >
        <form onSubmit={handleSaveMasterSeason} className="space-y-4 text-xs max-h-[80vh] overflow-y-auto pr-1">
          {errorMessage && (
            <div role="alert" className="p-3 bg-rose-50 border border-rose-200 rounded-xl text-rose-800 font-semibold flex items-center gap-2">
              <AlertTriangle size={15} className="text-rose-600 shrink-0" aria-hidden="true" />
              <span>{errorMessage}</span>
            </div>
          )}

          <div className="grid grid-cols-1 sm:grid-cols-3 gap-3">
            <div>
              <label className="block text-slate-800 font-semibold mb-1">Mã vụ mùa *</label>
              <Input
                required
                value={masterSeasonForm.code}
                onChange={e => setMasterSeasonForm({ ...masterSeasonForm, code: e.target.value.toUpperCase() })}
                placeholder="VD: DX-2027"
              />
            </div>
            <div>
              <label className="block text-slate-800 font-semibold mb-1">Năm canh tác *</label>
              <Input
                type="number"
                min={2020}
                max={2035}
                required
                value={masterSeasonForm.year}
                onChange={e => setMasterSeasonForm({ ...masterSeasonForm, year: Number(e.target.value) })}
              />
            </div>
            <div>
              <label className="block text-slate-800 font-semibold mb-1">Trạng thái</label>
              <select
                value={masterSeasonForm.status}
                onChange={e => setMasterSeasonForm({ ...masterSeasonForm, status: e.target.value })}
                className="w-full bg-white border border-slate-300 rounded-lg px-3 py-2 text-slate-900 focus:outline-none focus:ring-2 focus:ring-emerald-500/25 focus:border-emerald-500"
              >
                <option value="Active">Đang diễn ra</option>
                <option value="Upcoming">Sắp tới</option>
                <option value="Completed">Đã hoàn thành</option>
              </select>
            </div>
          </div>

          <div>
            <label className="block text-slate-800 font-semibold mb-1">Tên vụ mùa *</label>
            <Input
              required
              value={masterSeasonForm.name}
              onChange={e => setMasterSeasonForm({ ...masterSeasonForm, name: e.target.value })}
              placeholder="VD: Vụ Đông - Xuân 2027"
            />
          </div>

          <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <div>
              <label className="block text-slate-800 font-semibold mb-1">Ngày bắt đầu (tham khảo) *</label>
              <Input
                type="date"
                required
                value={masterSeasonForm.startDate}
                onChange={e => setMasterSeasonForm({ ...masterSeasonForm, startDate: e.target.value })}
              />
            </div>
            <div>
              <label className="block text-slate-800 font-semibold mb-1">Ngày kết thúc (tham khảo) *</label>
              <Input
                type="date"
                required
                value={masterSeasonForm.endDate}
                onChange={e => setMasterSeasonForm({ ...masterSeasonForm, endDate: e.target.value })}
              />
            </div>
          </div>

          <div>
            <label className="block text-slate-800 font-semibold mb-1">Mô tả &amp; ghi chú chung</label>
            <Input
              value={masterSeasonForm.description}
              onChange={e => setMasterSeasonForm({ ...masterSeasonForm, description: e.target.value })}
              placeholder="Đặc điểm thời tiết, kế hoạch luân canh..."
            />
          </div>

          <div className="space-y-3 p-3.5 bg-slate-50 border border-slate-200 rounded-2xl">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div>
                <label className="block text-sm text-slate-900 font-bold">Danh sách Zone &amp; Cây trồng (tự ghi chép)</label>
                <p className="text-xs text-slate-600">Nhập các cây trồng ngăn cách bằng dấu phẩy để hiển thị thành từng thẻ gọn gàng.</p>
              </div>
              <button
                type="button"
                onClick={() => setMasterSeasonForm(prev => ({
                  ...prev,
                  zoneCropEntries: [...prev.zoneCropEntries, { zoneName: '', crops: '', note: '' }],
                }))}
                className="min-h-[34px] px-3 py-1.5 rounded-lg bg-emerald-600 text-white hover:bg-emerald-700 font-semibold text-xs inline-flex items-center gap-1.5 shrink-0 transition-colors cursor-pointer"
              >
                <Plus size={14} aria-hidden="true" /> Thêm dòng
              </button>
            </div>

            {masterSeasonForm.zoneCropEntries.length === 0 ? (
              <p className="text-xs text-slate-600 italic py-2 text-center bg-white rounded-xl border border-dashed border-slate-300">
                Chưa có dòng nào. Bấm &quot;Thêm dòng&quot; để tự ghi Zone và danh sách cây trồng.
              </p>
            ) : (
              <div className="space-y-2">
                <div className="hidden sm:grid sm:grid-cols-12 gap-2 px-2 text-[11px] font-semibold text-slate-600">
                  <span className="sm:col-span-4">Tên Zone / Khu vực</span>
                  <span className="sm:col-span-4">Danh sách cây trồng</span>
                  <span className="sm:col-span-3">Ghi chú</span>
                  <span className="sm:col-span-1 text-right">Xóa</span>
                </div>
                {masterSeasonForm.zoneCropEntries.map((entry, idx) => (
                  <div key={idx} className="grid grid-cols-1 sm:grid-cols-12 gap-2 items-center bg-white p-2 rounded-xl border border-slate-200">
                    <div className="sm:col-span-4">
                      <Input
                        aria-label={`Tên Zone dòng ${idx + 1}`}
                        value={entry.zoneName}
                        onChange={e => {
                          const val = e.target.value;
                          setMasterSeasonForm(prev => ({
                            ...prev,
                            zoneCropEntries: prev.zoneCropEntries.map((item, i) => i === idx ? { ...item, zoneName: val } : item),
                          }));
                        }}
                        placeholder="VD: Khu A - Lô 1"
                      />
                    </div>
                    <div className="sm:col-span-4">
                      <Input
                        aria-label={`Danh sách cây trồng dòng ${idx + 1}`}
                        value={entry.crops}
                        onChange={e => {
                          const val = e.target.value;
                          setMasterSeasonForm(prev => ({
                            ...prev,
                            zoneCropEntries: prev.zoneCropEntries.map((item, i) => i === idx ? { ...item, crops: val } : item),
                          }));
                        }}
                        placeholder="VD: Dưa lưới, Xà lách"
                      />
                    </div>
                    <div className="sm:col-span-3">
                      <Input
                        aria-label={`Ghi chú dòng ${idx + 1}`}
                        value={entry.note}
                        onChange={e => {
                          const val = e.target.value;
                          setMasterSeasonForm(prev => ({
                            ...prev,
                            zoneCropEntries: prev.zoneCropEntries.map((item, i) => i === idx ? { ...item, note: val } : item),
                          }));
                        }}
                        placeholder="VD: 2 lứa, nhà kính"
                      />
                    </div>
                    <div className="sm:col-span-1 flex justify-end">
                      <button
                        type="button"
                        aria-label={`Xóa dòng ${idx + 1}`}
                        onClick={() => setMasterSeasonForm(prev => ({
                          ...prev,
                          zoneCropEntries: prev.zoneCropEntries.filter((_, i) => i !== idx),
                        }))}
                        className="min-h-[34px] min-w-[34px] inline-flex items-center justify-center text-rose-600 hover:bg-rose-50 rounded-lg transition-colors cursor-pointer"
                        title="Xóa dòng này"
                      >
                        <Trash2 size={15} aria-hidden="true" />
                      </button>
                    </div>
                  </div>
                ))}
              </div>
            )}
          </div>

          <div className="flex justify-end gap-2 pt-3 border-t border-slate-100">
            <Button variant="ghost" type="button" disabled={savingMasterSeason} onClick={() => setIsMasterSeasonModalOpen(false)}>Hủy</Button>
            <Button variant="primary" type="submit" disabled={savingMasterSeason} className="bg-[#119653] hover:bg-[#0e8046] text-white">
              {savingMasterSeason ? 'Đang lưu…' : (editingMasterSeason ? 'Lưu thay đổi' : 'Tạo vụ mùa')}
            </Button>
          </div>
        </form>
      </Modal>

      {/* ══════════════════════════════════════════════════════════════════════════ */}
      {/* MODAL 3: LỊCH SỬ ĐỢT TRỒNG THEO PHÂN KHU (ZONE HISTORY - ITEM 9) */}
      {/* ══════════════════════════════════════════════════════════════════════════ */}
      <Modal
        isOpen={isZoneHistoryModalOpen}
        onClose={() => setIsZoneHistoryModalOpen(false)}
        title={`Lịch Sử Đợt Canh Tác Theo Thời Gian: ${selectedZoneForHistory?.zoneName || ''}`}
      >
        <div className="space-y-4 text-xs max-h-[80vh] overflow-y-auto pr-1">
          <div className="p-3 bg-slate-50 border border-slate-200 rounded-xl space-y-1">
            <span className="font-bold text-slate-900 flex items-center gap-1.5">
              <History size={14} className="text-[#119653]" /> Cho phép một Zone có nhiều đợt trồng theo thời gian (Farming History)
            </span>
            <p className="text-[11px] text-slate-600">
              Hệ thống lưu giữ đầy đủ các đợt trồng trong quá khứ để phân tích năng suất, lịch sử luân canh cây trồng và kiểm tra dư lượng đất.
            </p>
          </div>

          {/* Filter batches for selected zone */}
          {(() => {
            const zoneBatches = plantingBatches.filter(b => b.zoneId === selectedZoneForHistory?.zoneId);

            if (zoneBatches.length === 0) {
              return (
                <div className="p-8 text-center text-slate-400 italic">
                  Chưa có đợt trồng nào được ghi nhận tại phân khu này.
                </div>
              );
            }

            return (
              <div className="space-y-3">
                {zoneBatches.map((b, idx) => (
                  <div key={b.plantingSeasonId || idx} className="p-3.5 bg-white border border-slate-200 rounded-xl space-y-2 shadow-2xs">
                    <div className="flex items-center justify-between">
                      <span className="font-bold text-slate-900 text-sm">{b.name}</span>
                      <StatusBadge status={b.status} />
                    </div>

                    <div className="flex flex-wrap gap-2 text-[11px] text-slate-600">
                      <span>Loài: <strong className="text-emerald-800">{b.cropName}</strong></span>
                      <span>•</span>
                      <span>Giống: <strong className="text-purple-800">{b.varietyName || 'Chưa có giống'}</strong></span>
                    </div>

                    <div className="grid grid-cols-3 gap-2 p-2 bg-slate-50 rounded-lg text-[10px] text-slate-600">
                      <div>Gieo trồng: <strong>{b.startDate}</strong></div>
                      <div>Dự kiến thu: <strong>{b.expectedEndDate}</strong></div>
                      <div>Sản lượng: <strong className="text-emerald-700">{b.actualYieldKg ? `${b.actualYieldKg} kg` : 'N/A'}</strong></div>
                    </div>
                  </div>
                ))}
              </div>
            );
          })()}

          <div className="flex justify-end pt-3 border-t border-slate-100">
            <Button variant="ghost" onClick={() => setIsZoneHistoryModalOpen(false)}>Đóng</Button>
          </div>
        </div>
      </Modal>

      {/* ══════════════════════════════════════════════════════════════════════════ */}
      {/* MODAL 4: SETUP SEASON IRRIGATION SCHEDULE */}
      {/* ══════════════════════════════════════════════════════════════════════════ */}
      <Modal isOpen={isScheduleModalOpen} onClose={() => { if (!savingSchedule) setIsScheduleModalOpen(false); }} title={`Lịch tưới · ${selectedSeason?.name ?? ''}`}>
        {selectedSeason && (
          <form onSubmit={handleSaveSeasonSchedule} className="space-y-4 text-sm" aria-busy={savingSchedule || actuatorStatus === "loading"}>
            <p className="text-slate-600">{selectedSeason.zoneName} · Lặp hằng ngày theo giờ trang trại.</p>
            <fieldset disabled={savingSchedule || actuatorStatus !== "ready"} className="space-y-3">
              <label className="block">
                <span className="mb-1 block font-medium text-slate-700">Tên lịch tưới</span>
                <Input required maxLength={200} value={scheduleForm.name} onChange={e => setScheduleForm({ ...scheduleForm, name: e.target.value })} />
              </label>
              <label className="block">
                <span className="mb-1 block font-medium text-slate-700">Thiết bị tưới</span>
                <select required value={scheduleForm.actuatorId} onChange={e => setScheduleForm({ ...scheduleForm, actuatorId: e.target.value })}
                  className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-slate-900">
                  <option value="">Chọn thiết bị tưới</option>
                  {irrigationActuators.map(a => <option key={a.actuatorId} value={a.actuatorId}>{a.name}</option>)}
                </select>
              </label>
              {actuatorStatus === "loading" && <p role="status" className="text-slate-600">Đang tải thiết bị tưới…</p>}
              {actuatorStatus === "ready" && irrigationActuators.length === 0 && <p role="status" className="text-amber-800">Khu vực này chưa có thiết bị được cấu hình để tưới.</p>}
              <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                <label>
                  <span className="mb-1 block font-medium text-slate-700">Giờ tưới</span>
                  <Input name="startTime" type="time" required value={scheduleForm.startTime} onChange={e => setScheduleForm({ ...scheduleForm, startTime: e.target.value })} />
                </label>
                <label>
                  <span className="mb-1 block font-medium text-slate-700">Thời lượng tưới (phút)</span>
                  <Input type="number" min={1} max={scheduleMaxMinutes} required value={scheduleForm.durationMinutes}
                    onChange={e => setScheduleForm({ ...scheduleForm, durationMinutes: Number(e.target.value) })} />
                </label>
              </div>
            </fieldset>
            {scheduleError && <p role="alert" className="rounded-lg bg-rose-50 p-3 text-rose-800">{scheduleError}</p>}
            <div className="flex justify-end gap-2 border-t border-slate-100 pt-3">
              <Button variant="ghost" type="button" disabled={savingSchedule} onClick={() => setIsScheduleModalOpen(false)}>Hủy</Button>
              <Button variant="primary" type="submit" disabled={savingSchedule || actuatorStatus !== "ready" || !scheduleForm.actuatorId}>
                {savingSchedule ? 'Đang lưu…' : 'Lưu lịch tưới'}
              </Button>
            </div>
          </form>
        )}
      </Modal>
      {historySeason && <SeasonIrrigationHistoryModal season={historySeason} onClose={() => setHistorySeason(null)} />}
      {activitySeason && <SeasonActivityModal season={activitySeason} onClose={() => setActivitySeason(null)} />}
      {harvestSeason && (
        <SeasonHarvestModal
          isOpen
          onClose={() => setHarvestSeason(null)}
          zoneId={harvestSeason.zoneId}
          seasonId={harvestSeason.plantingSeasonId}
          seasonName={harvestSeason.name}
          startDate={harvestSeason.startDate}
          zoneName={harvestSeason.zoneName || harvestSeason.name}
          canCloseSeason
          onChanged={() => { void loadData(false); }}
        />
      )}

      {/* Nhật ký và vật tư đã loại bỏ: chưa có dữ liệu nghiệp vụ thật. */}
      {/*
        <div className="space-y-4 text-xs max-h-[80vh] overflow-y-auto pr-1">
          <div className="p-3.5 bg-emerald-50 border border-emerald-200 rounded-xl flex items-center justify-between flex-wrap gap-2">
            <div>
              <div className="font-bold text-emerald-950 text-sm">Hồ Sơ Canh Tác Chuẩn VietGAP (TCVN 11892-1:2017)</div>
              <p className="text-[11px] text-emerald-800 mt-0.5">
                Vụ: {selectedSeason?.name} • Khu vực: {selectedSeason?.zoneName} • Cây trồng: {selectedSeason?.cropName}
              </p>
            </div>
            <span className="px-2.5 py-1 rounded-full text-[11px] font-bold bg-emerald-100 text-emerald-800 border border-emerald-300">
              ✓ 100% Tuân Thủ
            </span>
          </div>

          <div className="overflow-x-auto border border-slate-200 rounded-xl shadow-xs">
            <table className="w-full text-left border-collapse">
              <thead>
                <tr className="bg-slate-50 border-b border-slate-200 text-slate-700 font-bold text-[11px]">
                  <th className="p-2.5">Ngày</th>
                  <th className="p-2.5">Hoạt Động / Công Việc</th>
                  <th className="p-2.5">Vật Tư &amp; Mã Lô (Lot #)</th>
                  <th className="p-2.5">Liều Lượng</th>
                  <th className="p-2.5">Cách Ly (PHI)</th>
                  <th className="p-2.5">Trạng Thái</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100 text-[11px] text-slate-700">
                <tr className="hover:bg-slate-50/50">
                  <td className="p-2.5 font-mono text-slate-500">2026-10-15</td>
                  <td className="p-2.5 font-medium text-slate-900">Bón lót chuẩn bị luống</td>
                  <td className="p-2.5">Phân trùn quế vi sinh <span className="font-mono text-emerald-700">(LOT-TQ-01)</span></td>
                  <td className="p-2.5">0.5 kg/m²</td>
                  <td className="p-2.5 font-bold text-emerald-700">0 ngày</td>
                  <td className="p-2.5"><span className="text-[10px] font-bold px-1.5 py-0.5 bg-emerald-50 text-emerald-700 rounded border border-emerald-200">Đạt chuẩn</span></td>
                </tr>
                <tr className="hover:bg-slate-50/50">
                  <td className="p-2.5 font-mono text-slate-500">2026-10-18</td>
                  <td className="p-2.5 font-medium text-slate-900">Phun phòng nấm sinh học</td>
                  <td className="p-2.5">Chế phẩm Trichoderma <span className="font-mono text-emerald-700">(LOT-BIO-02)</span></td>
                  <td className="p-2.5">10 ml/m²</td>
                  <td className="p-2.5 font-bold text-emerald-700">3 ngày</td>
                  <td className="p-2.5"><span className="text-[10px] font-bold px-1.5 py-0.5 bg-emerald-50 text-emerald-700 rounded border border-emerald-200">Đạt chuẩn</span></td>
                </tr>
                <tr className="hover:bg-slate-50/50">
                  <td className="p-2.5 font-mono text-slate-500">2026-10-20</td>
                  <td className="p-2.5 font-medium text-slate-900">Tưới phân hữu cơ hòa tan</td>
                  <td className="p-2.5">NPK Hữu Cơ Rong Biển <span className="font-mono text-emerald-700">(LOT-NPK-04)</span></td>
                  <td className="p-2.5">5 g/gốc</td>
                  <td className="p-2.5 font-bold text-emerald-700">7 ngày</td>
                  <td className="p-2.5"><span className="text-[10px] font-bold px-1.5 py-0.5 bg-emerald-50 text-emerald-700 rounded border border-emerald-200">Đạt chuẩn</span></td>
                </tr>
              </tbody>
            </table>
          </div>

          <div className="flex justify-end gap-2 pt-2 border-t border-slate-100">
            <Button variant="outline" onClick={() => setIsVietgapLogModalOpen(false)}>Đóng</Button>
            <Button onClick={() => window.print()} className="bg-[#119653] hover:bg-[#0e8046] text-white flex items-center gap-1.5 font-bold">
              <Printer size={15} /> Xuất Hồ Sơ Thẩm Định VietGAP (In / PDF)
            </Button>
          </div>
        </div>
      </Modal>*/}
    </div>
  );
};
