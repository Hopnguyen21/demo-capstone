import { PageHeader, pageTitleClassName } from "../../components/ui/PageHeader";
import { NO_CROP_LABEL, zoneCropLabel, zoneStageLabel } from '../../utils/zoneCrop';
import React, { useState, useEffect, useRef } from 'react';
import { Farm, Field, Zone, ZoneContract, DeviceDepreciation, Crop, ServiceRequest } from '../../types';
import {
  farmService, fieldService, zoneService, deviceService, supportService, telemetryService,
  userService, seasonService, zoneContractService, cropService, extractApiError
} from '../../services';
import { StatusBadge, Button, Modal, Input } from '../../components/ui/BaseUI';
import {
  Building2, MapPin, Layers, Plus, PlusCircle, ArrowUpRight, ChevronRight, Sprout,
  CornerDownRight, Home, ArrowLeft, Cpu, Activity, Gauge, Sliders, Calendar,
  Radio, Settings2, CheckCircle2, UserCheck, UserX, User, Database, Save, Edit3, Wrench, Trash2,
  Scale, TrendingUp, PackageCheck, Sparkles, AlertCircle, FileText, ShieldCheck,
  Clock, Percent, DollarSign, Tag, History, RefreshCw, AlertTriangle, Link, Award
} from 'lucide-react';
import { useNavigate, useLocation } from 'react-router-dom';
import { GrowthProfilesManager } from '../../components/crops/GrowthProfilesManager';
import { GISLocationPicker, extractPolygonPoints, toGeoJsonPolygon, calculatePolygonAreaM2, getPolygonCenter } from '../../components/maps/GISLocationPicker';
import { CF3ControlSection } from '../../components/control/CF3ControlSection';
import { GatewayConfigModal } from '../../components/control/GatewayConfigModal';
import { OpenMeteoWeatherWidget } from '../../components/weather/OpenMeteoWeatherWidget';
import { ZoneContractDetailsModal } from '../../components/contracts/ZoneContractDetailsModal';
import { SeasonHarvestModal } from '../../components/seasons/SeasonHarvestModal';
import { YIELD_QUALITY_GRADES } from '../../utils/harvest';
import type { SeasonHarvestView } from '../../types';
import { ZoneContractRenewModal } from '../../components/contracts/ZoneContractRenewModal';
import { DeviceDepreciationModal } from '../../components/contracts/DeviceDepreciationModal';
import { HoneycombEstimator } from '../../components/estimation/HoneycombEstimator';
import { useBusinessParameters, formatPercent, contractDepositPercent } from '../../services/businessParameters';

const sensorCodeToParameters = (sensor: any): string[] => {
  const text = `${sensor?.sensorType || ''} ${sensor?.code || ''} ${sensor?.name || ''}`.toUpperCase();
  if (text.includes('DHT') || text.includes('SHT') || text.includes('BME') || text.includes('AIR') || text.includes('KHÍ') || text.includes('NHIỆT') || text.includes('ẨM KK')) return ['Temperature', 'AirHumidity'];
  if (text.includes('ĐẤT') || text.includes('SOIL') || text.includes('FDR') || text.includes('RS485')) return ['SoilMoisture'];
  if (text.includes('PH')) return ['Ph'];
  if (text.includes('EC')) return ['Ec'];
  if (text.includes('LIGHT') || text.includes('LUX') || text.includes('ÁNH')) return ['LightIntensity'];
  return [];
};
const normalizeDeviceStatus = (value: any) => {
  if (value === 4 || String(value).toUpperCase() === 'ONLINE') return 'ONLINE';
  return 'OFFLINE';
};


/** Phân loại chất lượng: không có trường riêng ở backend, được lưu trong ghi chú dạng "<phân loại> - <ghi chú>" (web và mobile cùng quy ước). */
// Zone → danh sách id Farmer được giao, dựng từ assignedZones của từng Farmer.
const buildZoneAssignmentMap = (farmers: any[]): Record<string, string[]> => {
  const map: Record<string, string[]> = {};
  (farmers ?? []).forEach((farmer: any) => {
    const empId = farmer.employeeId || farmer.userId;
    (Array.isArray(farmer.assignedZones) ? farmer.assignedZones : []).forEach((zid: string) => {
      if (!zid) return;
      (map[zid] ??= []).includes(empId) || map[zid].push(empId);
    });
  });
  return map;
};

const splitHarvestNotes = (saved?: string | null): { qualityGrade: string; notes: string } => {
  const text = (saved || '').trim();
  for (const grade of YIELD_QUALITY_GRADES) {
    if (text === grade) return { qualityGrade: grade, notes: '' };
    if (text.startsWith(`${grade} - `)) return { qualityGrade: grade, notes: text.slice(grade.length + 3) };
  }
  return { qualityGrade: '', notes: text };
};
const isActiveSeasonStatus = (status?: string | null) => status === 'ACTIVE' || status === 'InProgress' || status === 'IN_PROGRESS';
/** Vụ hiển thị cho Zone: đang canh tác → dự kiến → vụ đã kết thúc gần nhất. Vụ đã hủy không hiển thị. */
const pickDisplaySeason = (seasons: any[]): any | undefined => {
  const live = seasons.filter(s => s && s.status !== 'Cancelled');
  const byRecent = (a: any, b: any) => String(b.actualEndDate || b.startDate || '').localeCompare(String(a.actualEndDate || a.startDate || ''));
  return live.find(s => isActiveSeasonStatus(s.status))
    || live.filter(s => s.status === 'Planned').sort(byRecent)[0]
    || live.filter(s => s.status === 'Completed').sort(byRecent)[0];
};
/** Chỉ dùng dữ liệu thật của vụ; trường chưa có thì để trống (không điền số/ghi chú mẫu). */
const toYieldInfo = (season: any, fallbackCrop?: string) => {
  const { qualityGrade, notes } = splitHarvestNotes(season.closeNotes);
  return {
    seasonId: season.plantingSeasonId || season.seasonId,
    seasonName: season.name || season.seasonName || undefined,
    startDate: season.startDate || undefined,
    actualYieldKg: season.actualYieldKg ?? undefined,
    harvestDate: season.actualEndDate || undefined,
    cropName: season.cropName || fallbackCrop || '',
    notes,
    qualityGrade,
    status: isActiveSeasonStatus(season.status) ? 'ACTIVE' : (season.status || ''),
  };
};

const isHarvestStage = (stageName?: string | null, yieldStatus?: string | null): boolean => {
  if (yieldStatus === 'Completed') return true;
  if (!stageName) return false;
  const lower = stageName.toLowerCase();
  return lower.includes('thu hoạch') || lower.includes('thu hoach') || lower.includes('harvest') || lower.includes('nuôi trái') || lower.includes('giai đoạn 4') || lower.includes('stage_4') || lower.includes('stage 4');
};

export const FarmsPage: React.FC = () => {
  const businessParams = useBusinessParameters();
  const navigate = useNavigate();
  const location = useLocation();

  const [farms, setFarms] = useState<Farm[]>([]);
  const [fields, setFields] = useState<Field[]>([]);
  const [zones, setZones] = useState<Zone[]>([]);
  const [cropCatalog, setCropCatalog] = useState<Crop[]>([]);
  const [nodes, setNodes] = useState<any[]>([]);
  // Số đo mới nhất theo Zone (GET /zones/{id}/telemetry/latest); null = chưa tải hoặc lỗi.
  const [zoneLatest, setZoneLatest] = useState<any | null>(null);
  const [employees, setEmployees] = useState<any[]>([]);

  // Zone Contracts & Asset Depreciation state (Feedback Requirements A.1, A.2, B.3-B.7)
  const [allContracts, setAllContracts] = useState<ZoneContract[]>([]);
  const [serviceRequests, setServiceRequests] = useState<ServiceRequest[]>([]);
  const [zoneDepreciations, setZoneDepreciations] = useState<DeviceDepreciation[]>([]);
  const [selectedContractForDetail, setSelectedContractForDetail] = useState<ZoneContract | null>(null);
  const [selectedContractForRenew, setSelectedContractForRenew] = useState<ZoneContract | null>(null);
  const [showContractDetailModal, setShowContractDetailModal] = useState<boolean>(false);
  const [showRenewContractModal, setShowRenewContractModal] = useState<boolean>(false);
  const [showCreateDepreciationModal, setShowCreateDepreciationModal] = useState<boolean>(false);
  const [zoneActiveTab, setZoneActiveTab] = useState<'OVERVIEW' | 'CONTRACTS' | 'DEPRECIATION' | 'CF3' | 'ESTIMATION'>('OVERVIEW');

  // Assigned Employee mapping per Zone: { [zoneId: string]: employeeId }
  // Zone → danh sách Farmer được giao (một Zone có thể có nhiều Farmer).
  const [assignedEmployeeIdMap, setAssignedEmployeeIdMap] = useState<Record<string, string[]>>({});
  const [isAssigningEmployee, setIsAssigningEmployee] = useState(false);
  const [assignNotification, setAssignNotification] = useState<{ type: 'success' | 'error'; message: string } | null>(null);

  // Yield state for Zones: { [zoneId: string]: YieldData }
  const [zoneYieldMap, setZoneYieldMap] = useState<Record<string, {
    seasonId?: string;
    seasonName?: string;
    startDate?: string;
    actualYieldKg?: number;
    harvestDate?: string;
    cropName?: string;
    notes?: string;
    qualityGrade?: string;
    status?: string;
  }>>({});
  const [showYieldModal, setShowYieldModal] = useState(false);
  const [createdZoneSuccessData, setCreatedZoneSuccessData] = useState<{
    zoneName: string;
    areaM2: number;
    crop: string;
    fieldName: string;
    farmName: string;
    pointCount: number;
    zoneId?: string;
    /** Zone đã tạo nhưng vụ trồng tạo kèm thì chưa: lý do để báo cho chủ trang trại. */
    seasonProblem?: string;
  } | null>(null);

  const loadData = async () => {
    try {
      const [fData, fdData, zData, farmerList, contractsData, batchesData, cropData, srsData] = await Promise.all([
        farmService.getFarms().catch(err => { console.warn('farmService.getFarms error:', err); return []; }),
        fieldService.getFields().catch(err => { console.warn('fieldService.getFields error:', err); return []; }),
        zoneService.getZones().catch(err => { console.warn('zoneService.getZones error:', err); return []; }),
        userService.getFarmers().catch(err => { console.warn('userService.getFarmers error:', err); return []; }),
        zoneContractService.getAllContracts().catch(err => { console.warn('zoneContractService.getAllContracts error:', err); return []; }),
        seasonService.getAllPlantingBatches().catch(err => { console.warn('seasonService.getAllPlantingBatches error:', err); return []; }),
        cropService.getCrops().catch(err => { console.warn('cropService.getCrops error:', err); return []; }),
        supportService.getServiceRequests().catch(err => { console.warn('supportService.getServiceRequests error:', err); return []; }),
      ]);
      const farmDevLists = Array.isArray(fData) && fData.length > 0
        ? await Promise.all(fData.map((f: any) => deviceService.getFarmDevices(f.farmId).catch(() => [])))
        : [];
      const nData = farmDevLists.flat();
      if (Array.isArray(fData)) setFarms(fData);
      if (Array.isArray(fdData)) setFields(fdData);
      if (Array.isArray(zData)) {
        const enrichedZones = zData.map(z => {
          const zid = z.zoneId || (z as any).id;
          const activeBatch = Array.isArray(batchesData)
            ? batchesData.find((b: any) => b.zoneId === zid && (b.status === 'ACTIVE' || b.status === 'InProgress')) || batchesData.find((b: any) => b.zoneId === zid)
            : null;
          // Cây và giai đoạn do API cung cấp (cây thuộc Zone; giai đoạn chỉ khi vụ cùng cây). Không bù từ vụ mùa, ghi chú hay giá trị mặc định.
          return { ...z };
        });
        setZones(enrichedZones);
      }
      if (Array.isArray(nData)) setNodes(nData);
      if (Array.isArray(contractsData)) setAllContracts(contractsData);
      if (Array.isArray(srsData)) setServiceRequests(srsData);
      if (Array.isArray(cropData)) setCropCatalog(cropData);
      if (Array.isArray(batchesData) && batchesData.length > 0) {
        const byZone: Record<string, any[]> = {};
        batchesData.forEach((b: any) => { if (b.zoneId) (byZone[b.zoneId] ||= []).push(b); });
        const yMap: Record<string, any> = {};
        Object.entries(byZone).forEach(([zid, list]) => {
          const season = pickDisplaySeason(list);
          if (season) yMap[zid] = toYieldInfo(season);
        });
        setZoneYieldMap(prev => ({ ...prev, ...yMap }));
      }
      if (Array.isArray(farmerList)) {
        setEmployees(farmerList);
        setAssignedEmployeeIdMap(buildZoneAssignmentMap(farmerList));
      }
    } catch (err) {
      console.error('Failed to load farms data:', err);
    }
  };

  useEffect(() => {
    loadData();
  }, []);

  // Drill-down State Hierarchy: Farm ➔ Field ➔ Zone
  const [selectedFarm, setSelectedFarm] = useState<Farm | null>(null);
  const [selectedZoneGateway, setSelectedZoneGateway] = useState<any | null>(null);
  const [showZoneGatewayConfig, setShowZoneGatewayConfig] = useState(false);
  const [selectedField, setSelectedField] = useState<Field | null>(null);
  const [selectedZone, setSelectedZone] = useState<Zone | null>(null);
  const selectionRestored = useRef(false);

  // Auto drill-down to Zone when navigated from Service Request / Contract / GIS Map
  useEffect(() => {
    const state = location.state as any;
    if (!state || (!state.zoneId && !state.farmId)) return;

    if (zones.length > 0 && fields.length > 0 && farms.length > 0) {
      if (state.zoneId) {
        const targetZone = zones.find(z => z.zoneId === state.zoneId || (z as any).id === state.zoneId);
        if (targetZone) {
          const targetField = fields.find(f => f.fieldId === targetZone.fieldId || (f as any).id === targetZone.fieldId);
          const targetFarm = farms.find(farm => farm.farmId === targetField?.farmId || (farm as any).id === targetField?.farmId);
          if (targetFarm) setSelectedFarm(targetFarm);
          if (targetField) setSelectedField(targetField);
          setSelectedZone(targetZone);

          if (state.openContract) {
            setZoneActiveTab('CONTRACTS');
          } else if (state.openDepreciation) {
            setZoneActiveTab('DEPRECIATION');
          } else {
            setZoneActiveTab('OVERVIEW');
          }
          return;
        }
      }

      if (state.farmId) {
        const targetFarm = farms.find(f => f.farmId === state.farmId || (f as any).id === state.farmId);
        if (targetFarm) setSelectedFarm(targetFarm);
      }
    }
  }, [location.state, zones, fields, farms]);

  // Giữ ngữ cảnh Farm/Lô/Zone khi người dùng reload trang.
  useEffect(() => {
    if (!farms.length || !fields.length || !zones.length) return;
    const navigationState = location.state as any;
    if (navigationState?.farmId || navigationState?.zoneId) {
      selectionRestored.current = true;
      return;
    }

    try {
      const saved = JSON.parse(localStorage.getItem('smartfarm_owner_farms_context') || 'null');
      const zone = saved?.zoneId ? zones.find(z => z.zoneId === saved.zoneId || (z as any).id === saved.zoneId) : null;
      const field = saved?.fieldId
        ? fields.find(f => f.fieldId === saved.fieldId || (f as any).id === saved.fieldId)
        : zone ? fields.find(f => f.fieldId === zone.fieldId || (f as any).id === zone.fieldId) : null;
      const farm = saved?.farmId
        ? farms.find(f => f.farmId === saved.farmId || (f as any).id === saved.farmId)
        : field ? farms.find(f => f.farmId === field.farmId || (f as any).id === field.farmId) : null;
      if (farm) setSelectedFarm(farm);
      if (field) setSelectedField(field);
      if (zone) setSelectedZone(zone);
      if (['OVERVIEW', 'CONTRACTS', 'DEPRECIATION', 'CF3', 'ESTIMATION'].includes(saved?.zoneActiveTab)) {
        setZoneActiveTab(saved.zoneActiveTab);
      }
      selectionRestored.current = true;
    } catch {
      localStorage.removeItem('smartfarm_owner_farms_context');
    }
  }, [farms, fields, zones, location.state]);

  useEffect(() => {
    if (!selectionRestored.current) return;
    if (!selectedFarm && !selectedField && !selectedZone) {
      localStorage.removeItem('smartfarm_owner_farms_context');
      return;
    }
    localStorage.setItem('smartfarm_owner_farms_context', JSON.stringify({
      farmId: selectedFarm?.farmId,
      fieldId: selectedField?.fieldId,
      zoneId: selectedZone?.zoneId,
      zoneActiveTab,
    }));
  }, [selectedFarm, selectedField, selectedZone, zoneActiveTab]);

  // Helper to check if a contract is signed successfully
  const isContractSignedSuccessfully = (c: ZoneContract | null | undefined): boolean => {
    if (!c) return false;
    // Bắt buộc hợp đồng phải có thông tin đã ký (signedAtUtc) hoặc trạng thái hợp lệ đã ký (Active, ExpiringSoon, Expired, Renewed)
    // Và tuyệt đối không phải trạng thái chờ ký hoặc nháp (Draft, Pending)
    const statusStr = String(c.status || '').toLowerCase();
    if (statusStr === 'pending' || statusStr === 'draft' || statusStr === 'chờ ký' || statusStr === 'chờ đặt cọc') {
      return false;
    }
    const hasSignedDate = Boolean(c.signedAtUtc && String(c.signedAtUtc).trim() !== '');
    const isSignedStatus = statusStr === 'active' || statusStr === 'expiringsoon' || statusStr === 'expired' || statusStr === 'renewed' || (typeof c.status === 'number' && (c.status === 0 || c.status === 1));
    return hasSignedDate || isSignedStatus;
  };

  // Helper to find the active contract for a Zone (chỉ lấy hợp đồng đã ký thành công)
  const getZoneActiveContract = (zoneId: string): ZoneContract | undefined => {
    const list = allContracts.filter(c => c.zoneId === zoneId && isContractSignedSuccessfully(c));
    return list.find(c => c.status === 'Active' || c.status === 'ExpiringSoon' || (typeof c.status === 'number' && (c.status === 0 || c.status === 1)))
      || list[0];
  };

  // Sync season / yield info when selectedZone changes
  useEffect(() => {
    if (selectedZone) {
      const zid = selectedZone.zoneId || (selectedZone as any).id;
      seasonService.getSeasons(zid).then(seasons => {
        const season = Array.isArray(seasons) ? pickDisplaySeason(seasons) : undefined;
        setZoneYieldMap(prev => {
          const next = { ...prev };
          if (season) next[zid] = toYieldInfo(season, selectedZone.currentCrop || '');
          else delete next[zid]; // Zone chưa có vụ: không hiển thị số liệu sản lượng nào
          return next;
        });
      }).catch(err => {
        console.warn('Could not load seasons for zone:', err);
      });

      // Also fetch Zone Contracts and Device Depreciations
      zoneContractService.getContractsByZone(zid).then(zContracts => {
        if (Array.isArray(zContracts)) {
          setAllContracts(prev => {
            const others = prev.filter(c => c.zoneId !== zid);
            return [...others, ...zContracts];
          });
        }
      }).catch(() => { });

      zoneContractService.getDepreciationsByZone(zid).then(deps => {
        if (Array.isArray(deps)) setZoneDepreciations(deps);
      }).catch(() => { });

      telemetryService.getRealtime(zid).then(setZoneLatest).catch(() => setZoneLatest(null));

      // Gateway phục vụ Zone: chỉ dùng để hiển thị trạng thái và cấu hình vận hành;
      // không cho đổi quan hệ Gateway–Node tại màn hình này.
      const gwFarmId = selectedZone.farmId || selectedFarm?.farmId;
      if (!gwFarmId) {
        setSelectedZoneGateway(null);
      } else deviceService.getGateways(gwFarmId).then(async (items: any[]) => {
        const gateways = Array.isArray(items) ? items : [];
        const zoneNodes = await deviceService.getNodes(zid).catch(() => []);
        const gateway = gateways.find((g: any) =>
          Array.isArray(g.configuredNodeIds) && zoneNodes.some((n: any) =>
            g.configuredNodeIds.some((id: string) => String(id) === String(n.deviceId || n.id)))
        ) || gateways[0] || null;
        if (!gateway) { setSelectedZoneGateway(null); return; }
        const mqtt = await deviceService.getGatewayMqttStatus(gateway.gatewayId || gateway.id).catch(() => null);
        setSelectedZoneGateway({ ...gateway, mqttConnected: mqtt?.mqttConnected === true });
      }).catch(() => setSelectedZoneGateway(null));

      // Fetch mapped nodes for this zone so Owner can view them on the GIS map and Live Telemetry card
      supportService.getMappedNodes(zid).then(async mapped => {
        if (Array.isArray(mapped) && mapped.length > 0) {
          const deviceList = await deviceService.getNodes(zid).catch(() => []);
          const liveResponse = await telemetryService.getLatestByDevice(zid).catch(() => null);
          const liveDevices = Array.isArray(liveResponse?.devices) ? liveResponse.devices : [];
          const formatted = mapped.map((m: any, idx: number) => ({
            ...m,
            nodeId: m.deviceId || m.id || `node-${idx}`,
            id: m.deviceId || m.id || `node-${idx}`,
            name: m.deviceName || m.installationNotes || m.hardwareAddress || `Node ${idx + 1}`,
            nodeCode: m.hardwareAddress || `NODE-0${idx + 1}`,
            hardwareAddress: m.hardwareAddress,
            zoneId: zid,
            latitude: typeof m.latitude === 'number' ? m.latitude : (typeof m.gpsLatitude === 'number' ? m.gpsLatitude : 11.9404),
            longitude: typeof m.longitude === 'number' ? m.longitude : (typeof m.gpsLongitude === 'number' ? m.gpsLongitude : 108.4583),
            gpsKnown: typeof m.latitude === 'number' || typeof m.gpsLatitude === 'number',
            batteryLevel: m.batteryLevel ?? undefined,
            status: normalizeDeviceStatus(liveDevices.find((d: any) => String(d.deviceId) === String(m.deviceId || m.id) || String(d.hardwareAddress || '').toUpperCase() === String(m.hardwareAddress || '').toUpperCase())?.status),
            liveMetrics: liveDevices.find((d: any) => String(d.deviceId) === String(m.deviceId || m.id) || String(d.hardwareAddress || '').toUpperCase() === String(m.hardwareAddress || '').toUpperCase())?.metrics || [],
            rssi: m.rssi ?? undefined,
            deviceType: m.deviceType || (m.hardwareAddress?.includes('VALVE') || m.hardwareAddress?.includes('ACT') ? 'ActuatorNode' : 'SensorNode'),
            actuatorsCount: (m.deviceType === 'ActuatorNode' || m.hardwareAddress?.includes('VALVE') || m.hardwareAddress?.includes('ACT')) ? 1 : 0,
            sensors: m.sensors || m.sensorParameters || deviceList.find((d: any) => String(d.deviceId || d.id) === String(m.deviceId || m.id) || String(d.hardwareAddress || '').toUpperCase() === String(m.hardwareAddress || '').toUpperCase())?.sensors || [],
            sensorsCount: (m.sensors || m.sensorParameters || deviceList.find((d: any) => String(d.deviceId || d.id) === String(m.deviceId || m.id) || String(d.hardwareAddress || '').toUpperCase() === String(m.hardwareAddress || '').toUpperCase())?.sensors || []).length,
            // Số đo KHÔNG gắn cứng vào từng node: API chỉ có số đo mới nhất theo Zone, hiển thị riêng ở khối "Số đo mới nhất của Zone".
          }));

          setNodes(prev => {
            const others = prev.filter(n => n.zoneId !== zid);
            return [...others, ...formatted];
          });
        }
      }).catch(err => {
        console.warn('Could not load mapped nodes for zone:', err);
      });
    }
  }, [selectedZone]);

  // Keep the Owner view in sync with the same live telemetry source used by
  // the Technician view. A node is green only while the backend considers its
  // latest telemetry fresh; otherwise it becomes red after the freshness window.
  useEffect(() => {
    const zoneId = selectedZone?.zoneId || (selectedZone as any)?.id;
    if (!zoneId) return;

    let disposed = false;
    const refreshLiveTelemetry = async () => {
      const [latest, byDevice] = await Promise.all([
        telemetryService.getRealtime(zoneId).catch(() => null),
        telemetryService.getLatestByDevice(zoneId).catch(() => null),
      ]);
      if (disposed) return;
      if (latest) setZoneLatest(latest);
      const liveDevices = Array.isArray(byDevice?.devices) ? byDevice.devices : [];
      setNodes(previous => previous.map(node => {
        if (node.zoneId !== zoneId) return node;
        const live = liveDevices.find((item: any) =>
          String(item.deviceId || item.nodeId) === String(node.nodeId || node.id)
          || String(item.hardwareAddress || '').toUpperCase() === String(node.hardwareAddress || node.serialNumber || '').toUpperCase());
        return {
          ...node,
          status: normalizeDeviceStatus(live?.status),
          liveMetrics: live?.metrics || [],
          batteryLevel: live?.batteryLevel ?? node.batteryLevel,
          rssi: live?.rssi ?? node.rssi,
        };
      }));
    };

    refreshLiveTelemetry();
    const timer = window.setInterval(refreshLiveTelemetry, 10000);
    return () => {
      disposed = true;
      window.clearInterval(timer);
    };
  }, [selectedZone?.zoneId, (selectedZone as any)?.id]);

  const assignedParameterCodes = new Set(
    nodes
      .filter(n => n.zoneId === selectedZone?.zoneId || n.zoneId === (selectedZone as any)?.id)
      .flatMap(n => (Array.isArray(n.sensors) ? n.sensors : []).flatMap(sensorCodeToParameters))
  );
  const visibleZoneMetrics = Array.isArray(zoneLatest?.metrics)
    ? zoneLatest.metrics.filter((metric: any) => assignedParameterCodes.has(String(metric.parameterCode)))
    : [];
  const selectedZoneNodes = nodes.filter(n =>
    n.zoneId === selectedZone?.zoneId || n.zoneId === (selectedZone as any)?.id
  );
  // Keep the last persisted reading for continuity, but distinguish it from
  // live data whenever all mapped nodes are offline.
  // Trạng thái live phải dựa trên dữ liệu thực tế của từng Node hoặc metric
  // mới nhất, không được khóa cứng theo cờ tổng hợp của Zone (cờ này có thể
  // chậm hơn heartbeat Node).
  const telemetryIsLive = selectedZoneNodes.some(n => n.status === 'ONLINE')
    || (Array.isArray(zoneLatest?.metrics) && zoneLatest.metrics.some((metric: any) => metric.isFresh === true));
  const displayedZoneMetrics = visibleZoneMetrics.length > 0
    ? visibleZoneMetrics
    : (zoneLatest?.metrics || []);

  // Deep-linking from OwnerDashboard, SupportPage or other pages
  const handledDeepLinkRef = React.useRef<string | null>(null);

  useEffect(() => {
    if (location.state && (farms.length > 0 || fields.length > 0 || zones.length > 0)) {
      const { farmId, farmName, zoneId, zoneName, openContract } = location.state as any;
      const stateKey = `${farmId || ''}_${farmName || ''}_${zoneId || ''}_${zoneName || ''}_${openContract || ''}`;

      if (handledDeepLinkRef.current === stateKey) return;

      // 1. Find Target Zone (match by zoneId or name)
      let targetZone: Zone | undefined = undefined;
      if (zones.length > 0) {
        targetZone = zones.find(z =>
          (zoneId && (z.zoneId === zoneId || (z as any).id === zoneId)) ||
          (zoneName && (
            z.name?.toLowerCase().trim() === zoneName.toLowerCase().trim() ||
            z.name?.toLowerCase().includes(zoneName.toLowerCase().trim()) ||
            zoneName.toLowerCase().includes(z.name?.toLowerCase().trim())
          ))
        );
      }

      // 2. Find Target Field (from targetZone.fieldId)
      let targetField: Field | undefined = undefined;
      if (targetZone && fields.length > 0) {
        targetField = fields.find(fd => fd.fieldId === targetZone?.fieldId || (fd as any).id === targetZone?.fieldId);
      }

      // 3. Find Target Farm (from farmId, farmName, targetField.farmId, or targetZone.farmId)
      let targetFarm: Farm | undefined = undefined;
      if (farms.length > 0) {
        targetFarm = farms.find(f =>
          (farmId && (f.farmId === farmId || (f as any).id === farmId)) ||
          (farmName && (
            f.name?.toLowerCase().trim() === farmName.toLowerCase().trim() ||
            f.name?.toLowerCase().includes(farmName.toLowerCase().trim()) ||
            farmName.toLowerCase().includes(f.name?.toLowerCase().trim())
          )) ||
          (targetField && (f.farmId === targetField.farmId || (f as any).id === targetField.farmId)) ||
          (targetZone?.farmId && (f.farmId === targetZone.farmId || (f as any).id === targetZone.farmId))
        );
      }

      // If we found targetZone:
      if (targetZone) {
        if (targetFarm) setSelectedFarm(targetFarm);
        if (targetField) setSelectedField(targetField);
        setSelectedZone(targetZone);
        if (openContract) {
          setZoneActiveTab('CONTRACTS');
        }
        handledDeepLinkRef.current = stateKey;
        setTimeout(() => {
          window.scrollTo({ top: 0, behavior: 'smooth' });
        }, 150);
      } else if (targetFarm && zones.length > 0) {
        // If specific zone not found but farm is found
        setSelectedFarm(targetFarm);
        if (targetField) setSelectedField(targetField);
        handledDeepLinkRef.current = stateKey;
      }
    }
  }, [location.state, farms, fields, zones]);

  const handleRenewSuccess = (updatedContract: ZoneContract) => {
    setAllContracts(prev => prev.map(c => c.id === updatedContract.id ? updatedContract : c));
    setShowRenewContractModal(false);
    setSelectedContractForRenew(null);
    alert(`🎉 Đã gia hạn hợp đồng #${updatedContract.contractNumber} thành công! Thời hạn mới: ${updatedContract.endDate}`);
  };

  const handleCreateDepreciationSuccess = (newDep: DeviceDepreciation) => {
    setZoneDepreciations(prev => [newDep, ...prev.filter(d => d.id !== newDep.id)]);
    setShowCreateDepreciationModal(false);
    alert(`✅ Đã thêm hồ sơ khấu hao thiết bị [${newDep.deviceName}] thành công!`);
  };

  // Giao hoặc bỏ giao một Farmer cho Zone; chỉ thay danh sách quyền của đúng Farmer đó, các Farmer khác của Zone giữ nguyên.
  const handleSetZoneFarmer = async (zoneId: string, farmerId: string, assign: boolean) => {
    if (!farmerId) return;
    const farmer = employees.find(e => (e.employeeId || e.userId) === farmerId);
    if (!farmer) return;
    setIsAssigningEmployee(true);
    // Quyền Zone chỉ hợp lệ trong Farm của Zone này: bỏ các quyền cũ ngoài Farm (dữ liệu lệch) để API không từ chối cả danh sách.
    const zoneFarmId = zones.find(z => z.zoneId === zoneId)?.farmId ?? selectedZone?.farmId;
    const farmZoneIds = new Set(zones.filter(z => z.farmId === zoneFarmId).map(z => z.zoneId));
    const existing = (farmer.zoneAccess ?? []).filter((a: any) => farmZoneIds.has(a.zoneId));
    // Thêm quyền vào Zone nhưng KHÔNG tự cấp quyền điều khiển thiết bị (quyền riêng, cấp ở trang Quản lý nhân công).
    const access = assign
      ? (existing.some((a: any) => a.zoneId === zoneId) ? existing : [...existing, { zoneId, canControl: false }])
      : existing.filter((a: any) => a.zoneId !== zoneId);
    try {
      await userService.updateFarmerZones(farmerId, access);
      const freshFarmers = await userService.getFarmers();
      setEmployees(freshFarmers);
      setAssignedEmployeeIdMap(buildZoneAssignmentMap(freshFarmers));
      setAssignNotification({
        type: 'success',
        message: assign
          ? `Đã phân công [${farmer.fullName || 'Nông dân'}] phụ trách Zone này.`
          : `Đã bỏ phân công [${farmer.fullName || 'Nông dân'}] khỏi Zone này.`
      });
      setTimeout(() => setAssignNotification(null), 4000);
    } catch (err: any) {
      console.error('Failed to update farmer zone access:', err);
      setAssignNotification({
        type: 'error',
        message: 'Lỗi cập nhật phân công nhân viên: ' + (extractApiError(err) || err.response?.data?.detail || err.message || 'Vui lòng thử lại!')
      });
      setTimeout(() => setAssignNotification(null), 4000);
    } finally {
      setIsAssigningEmployee(false);
    }
  };

  // Phân loại chất lượng nằm ở các đợt thu hoạch: tải khi chọn Zone (vụ ghi theo cách cũ vẫn dùng ghi chú kết thúc vụ).
  const selectedYieldSeasonId = selectedZone ? zoneYieldMap[selectedZone.zoneId]?.seasonId : undefined;
  useEffect(() => {
    if (!selectedZone || !selectedYieldSeasonId) return;
    const zid = selectedZone.zoneId;
    let cancelled = false;
    seasonService.getHarvests(zid, selectedYieldSeasonId)
      .then(view => {
        const grade = view.byQuality.find(q => q.qualityGrade)?.qualityGrade;
        if (!cancelled && grade) setZoneYieldMap(prev => ({ ...prev, [zid]: { ...prev[zid], qualityGrade: grade } }));
      })
      .catch(() => { /* Không tải được: giữ phân loại đang hiển thị. */ });
    return () => { cancelled = true; };
  }, [selectedZone?.zoneId, selectedYieldSeasonId]);

  const handleOpenYieldModal = () => {
    if (!selectedZone) return;
    if (!zoneYieldMap[selectedZone.zoneId]?.seasonId) {
      alert('Zone chưa có vụ trồng nên chưa thể ghi sản lượng. Hãy tạo vụ trồng cho Zone trước.');
      return;
    }
    setShowYieldModal(true);
  };

  /** Sau mỗi thay đổi đợt thu hoạch: thẻ sản lượng của Zone hiển thị theo số liệu máy chủ trả về. */
  const handleHarvestChanged = (zid: string, view: SeasonHarvestView, closed: boolean) => {
    setZoneYieldMap(prev => ({
      ...prev,
      [zid]: {
        ...prev[zid],
        actualYieldKg: view.totalKg ?? undefined,
        harvestDate: view.batches[0]?.harvestDate,
        qualityGrade: view.byQuality.find(q => q.qualityGrade)?.qualityGrade || '',
        status: closed ? 'Completed' : prev[zid]?.status,
      },
    }));
  };

  // Modals for adding Field or Zone directly within current level
  const [showAddFieldModal, setShowAddFieldModal] = useState(false);
  const [showAddZoneModal, setShowAddZoneModal] = useState(false);
  // Sửa / lưu trữ Trang trại và Lô đất (PUT/DELETE /api/v1/farms/{id}, /api/v1/fields/{id}).
  const [editFarmForm, setEditFarmForm] = useState<{
    farmId: string; name: string; locationText: string; totalAreaM2: string;
    latitude?: number | null; longitude?: number | null; timeZone: string;
  } | null>(null);
  const [editFieldForm, setEditFieldForm] = useState<{
    fieldId: string; name: string; soilType: string; latitude?: number | null; longitude?: number | null;
  } | null>(null);
  const [isSavingStructure, setIsSavingStructure] = useState(false);
  const [isSubmittingField, setIsSubmittingField] = useState(false);
  const [isSubmittingZone, setIsSubmittingZone] = useState(false);

  // Form states for quick creation
  const [newFieldName, setNewFieldName] = useState('');
  const [newFieldArea, setNewFieldArea] = useState('5000');
  const [fieldCenter, setFieldCenter] = useState<[number, number]>([11.9405, 108.4580]);
  const [fieldPolygon, setFieldPolygon] = useState<[number, number][]>([
    [11.9415, 108.4565],
    [11.9415, 108.4595],
    [11.9395, 108.4595],
    [11.9395, 108.4565],
  ]);

  const [newZoneName, setNewZoneName] = useState('');
  const [newZoneArea, setNewZoneArea] = useState('1000');
  const [newZoneCropSelection, setNewZoneCropSelection] = useState('');
  const [newZoneCustomCrop, setNewZoneCustomCrop] = useState('');
  const [zoneCenter, setZoneCenter] = useState<[number, number]>([11.9408, 108.4582]);
  const [zonePolygon, setZonePolygon] = useState<[number, number][]>([
    [11.9412, 108.4572],
    [11.9412, 108.4588],
    [11.9402, 108.4588],
    [11.9402, 108.4572],
  ]);

  // GIS Validation Errors (e.g. overlap or outside parent)
  const [fieldGisError, setFieldGisError] = useState<string | null>(null);
  const [zoneGisError, setZoneGisError] = useState<string | null>(null);

  // Compute remaining unallocated capacity for selected Farm & Field
  const currentFarmAllocated = React.useMemo(() => {
    if (!selectedFarm) return 0;
    return fields
      .filter(f => f.farmId === selectedFarm.farmId)
      .reduce((sum, f) => sum + (Number(f.areaM2) || 0), 0);
  }, [fields, selectedFarm]);

  const farmAvailableArea = React.useMemo(() => {
    if (!selectedFarm) return 0;
    return Math.max(0, (Number(selectedFarm.totalAreaM2) || 0) - currentFarmAllocated);
  }, [selectedFarm, currentFarmAllocated]);

  const fieldAvailableArea = React.useMemo(() => {
    if (!selectedField) return 0;
    if (selectedField.availableAreaM2 !== undefined && selectedField.availableAreaM2 !== null) {
      return Number(selectedField.availableAreaM2);
    }
    const currentZoneAllocated = zones
      .filter(z => z.fieldId === selectedField.fieldId)
      .reduce((sum, z) => sum + (Number(z.areaM2) || 0), 0);
    return Math.max(0, (Number(selectedField.areaM2) || 0) - currentZoneAllocated);
  }, [selectedField, zones]);

  // Zone GIS editing state
  const [isEditingZoneGIS, setIsEditingZoneGIS] = useState(false);
  const [isSavingZoneGIS, setIsSavingZoneGIS] = useState(false);
  const [zoneEditPolygon, setZoneEditPolygon] = useState<[number, number][]>([]);
  const [zoneEditCenter, setZoneEditCenter] = useState<[number, number]>([11.9408, 108.4582]);

  // Dynamic polygon extraction from PostgreSQL data
  const currentFarmPolygon = React.useMemo(() => {
    return extractPolygonPoints((selectedFarm as any)?.boundaryGeoJson || selectedFarm?.boundary);
  }, [selectedFarm]);

  const existingOtherFields = React.useMemo(() => {
    if (!selectedFarm) return [];
    return fields
      .filter(f => f.farmId === selectedFarm.farmId)
      .map(f => ({
        name: f.name,
        polygon: extractPolygonPoints((f as any)?.boundaryGeoJson || f?.boundary),
        areaM2: Number(f.areaM2) || 0,
      }))
      .filter(item => item.polygon.length >= 3);
  }, [fields, selectedFarm]);

  const currentFieldPolygon = React.useMemo(() => {
    return extractPolygonPoints((selectedField as any)?.boundaryGeoJson || selectedField?.boundary);
  }, [selectedField]);

  const existingOtherZones = React.useMemo(() => {
    if (!selectedField) return [];
    return zones
      .filter(z => z.fieldId === selectedField.fieldId)
      .map(z => ({
        name: z.name,
        polygon: extractPolygonPoints((z as any)?.boundaryGeoJson || z?.boundary),
        areaM2: Number(z.areaM2) || 0,
      }))
      .filter(item => item.polygon.length >= 3);
  }, [zones, selectedField]);

  const currentZonePoints = React.useMemo(() => {
    return extractPolygonPoints((selectedZone as any)?.boundaryGeoJson || selectedZone?.boundary);
  }, [selectedZone]);

  const currentZoneCenter = React.useMemo(() => {
    if (currentZonePoints.length > 0) return getPolygonCenter(currentZonePoints);
    if (currentFieldPolygon.length > 0) return getPolygonCenter(currentFieldPolygon);
    if (selectedFarm?.latitude && selectedFarm?.longitude) {
      return [Number(selectedFarm.latitude), Number(selectedFarm.longitude)] as [number, number];
    }
    return [11.9408, 108.4582] as [number, number];
  }, [currentZonePoints, currentFieldPolygon, selectedFarm]);

  const zoneDeviceMarkers = React.useMemo(() => {
    if (!selectedZone) return [];
    const zid = selectedZone.zoneId || (selectedZone as any).id;
    const zoneNodes = nodes.filter(n => n.zoneId === zid || !n.zoneId);
    return zoneNodes
      .filter(n => typeof n.latitude === 'number' && typeof n.longitude === 'number' && n.latitude > 0 && n.longitude > 0)
      .map((n, idx) => ({
        id: n.nodeId || n.deviceId || n.id || `node-${idx}`,
        name: n.name || n.nodeCode || n.hardwareAddress || `Node ${idx + 1}`,
        code: n.nodeCode || n.hardwareAddress || `N-0${idx + 1}`,
        type: (n.actuatorsCount && n.actuatorsCount > 0) || (n.deviceType?.includes('Actuator')) || (n.hardwareAddress?.includes('VALVE')) ? 'ACTUATOR' : 'SENSOR',
        status: n.status || 'OFFLINE',
        batteryLevel: n.batteryLevel,
        coords: [n.latitude, n.longitude] as [number, number],
      }));
  }, [selectedZone, nodes]);

  // Memoized zone contract and depreciation helpers (Chỉ hiển thị hợp đồng ĐÃ KÝ THÀNH CÔNG)
  const currentZoneContracts = React.useMemo(() => {
    if (!selectedZone) return [];
    const zid = selectedZone.zoneId || (selectedZone as any).id;
    return allContracts.filter(c => c.zoneId === zid && isContractSignedSuccessfully(c));
  }, [selectedZone, allContracts]);

  const activeZoneContract = React.useMemo(() => {
    if (currentZoneContracts.length === 0) return null;
    return currentZoneContracts.find(c => c.status === 'Active' || c.status === 'ExpiringSoon' || (typeof c.status === 'number' && (c.status === 0 || c.status === 1)))
      || (currentZoneContracts.length > 0 ? currentZoneContracts[0] : null);
  }, [currentZoneContracts]);

  // Tỷ lệ cọc của hợp đồng Zone đang xem (suy từ số tiền đã chốt), không theo cấu hình Platform hiện hành.
  const depLabel = `${formatPercent(contractDepositPercent({ deposit30Percent: Number(activeZoneContract?.depositVnd ?? 0), totalAmount: Number(activeZoneContract?.totalContractValueVnd ?? 0) }, businessParams.depositPercent))}%`;

  const historicalZoneContracts = React.useMemo(() => {
    if (!activeZoneContract) return currentZoneContracts;
    return currentZoneContracts.filter(c => c.id !== activeZoneContract.id);
  }, [currentZoneContracts, activeZoneContract]);

  const currentZoneDepreciations = React.useMemo(() => {
    if (!selectedZone) return [];
    const zid = (selectedZone.zoneId || (selectedZone as any).id || '').toString().toLowerCase();
    return zoneDepreciations.filter(d => (d.zoneId || '').toString().toLowerCase() === zid);
  }, [selectedZone, zoneDepreciations]);

  const criticalDepreciationAlerts = React.useMemo(() => {
    return currentZoneDepreciations.filter(d => d.isNearContractRenewal || ((d.status === 'ExpiringSoon' || d.status === 'FullyDepreciated') && activeZoneContract && activeZoneContract.daysRemaining <= 45));
  }, [currentZoneDepreciations, activeZoneContract]);

  // Check if 30% deposit has been paid for this zone (hide Honeycomb Estimator)
  const isDepositPaidForZone = React.useMemo(() => {
    if (!selectedZone) return false;
    const zid = (selectedZone.zoneId || (selectedZone as any).id || '').toString();

    // 1. Check activeZoneContract / currentZoneContracts
    if (activeZoneContract || currentZoneContracts.length > 0) {
      return true;
    }

    // 2. Check all contracts that belong to this zone
    const zoneContract = allContracts.find(c => c.zoneId === zid && isContractSignedSuccessfully(c));
    if (zoneContract) {
      return true;
    }

    // 3. Check service requests for this zone
    const matchingReqs = serviceRequests.filter(r => r.zoneId === zid);
    for (const req of matchingReqs) {
      const contract = req.contractDetails;
      const isSignedOrPaid = Boolean(
        (contract?.isSignedByOwner && contract?.is30PercentPaid) ||
        req.isContractSigned ||
        req.isDepositPaid ||
        req.isFullyPaid ||
        req.deploymentStatus === 'Installing' ||
        req.deploymentStatus === 'Completed' ||
        req.quotationStatus === 'SignedByOwner' ||
        req.quotationStatus === 'DepositPaid' ||
        req.quotationStatus === 'Completed' ||
        req.isAcceptedByOwner
      );
      if (isSignedOrPaid) return true;
    }

    return false;
  }, [selectedZone, activeZoneContract, currentZoneContracts, allContracts, serviceRequests]);

  // If 30% deposit is paid, hide ESTIMATION tab and redirect to OVERVIEW
  useEffect(() => {
    if (isDepositPaidForZone && zoneActiveTab === 'ESTIMATION') {
      setZoneActiveTab('OVERVIEW');
    }
  }, [isDepositPaidForZone, zoneActiveTab]);

  // Tự động tải mới danh sách khấu hao thiết bị từ DB khi mở tab DEPRECIATION
  useEffect(() => {
    if (selectedZone && zoneActiveTab === 'DEPRECIATION') {
      const zid = selectedZone.zoneId || (selectedZone as any).id;
      if (zid) {
        zoneContractService.getDepreciationsByZone(zid).then(deps => {
          if (Array.isArray(deps)) {
            setZoneDepreciations(prev => {
              const others = prev.filter(d => (d.zoneId || '').toString().toLowerCase() !== zid.toString().toLowerCase());
              return [...others, ...deps];
            });
          }
        }).catch(() => { });
      }
    }
  }, [selectedZone, zoneActiveTab]);

  // Sync edit polygon when selectedZone changes
  useEffect(() => {
    if (selectedZone) {
      const zPoly = extractPolygonPoints((selectedZone as any).boundaryGeoJson || selectedZone.boundary);
      setZoneEditPolygon(zPoly);
      const cent = getPolygonCenter(zPoly, [11.9408, 108.4582]);
      setZoneEditCenter(cent);
      setIsEditingZoneGIS(false);
    }
  }, [selectedZone]);

  // Reset drill-down
  const openEditFarm = async () => {
    if (!selectedFarm) return;
    try {
      // Lấy chi tiết để giữ nguyên múi giờ và tọa độ khi lưu (danh sách không trả các trường này đầy đủ).
      const detail = await farmService.getFarmById(selectedFarm.farmId);
      setEditFarmForm({
        farmId: selectedFarm.farmId,
        name: detail?.name ?? selectedFarm.name,
        locationText: detail?.locationText ?? selectedFarm.locationText ?? '',
        totalAreaM2: String(detail?.totalAreaM2 ?? selectedFarm.totalAreaM2 ?? ''),
        latitude: detail?.latitude ?? selectedFarm.latitude ?? null,
        longitude: detail?.longitude ?? selectedFarm.longitude ?? null,
        timeZone: detail?.timeZone || 'Asia/Ho_Chi_Minh',
      });
    } catch (err: any) {
      alert('Không tải được thông tin Trang trại: ' + (extractApiError(err) || err.message));
    }
  };

  const handleSaveFarm = async () => {
    if (!editFarmForm) return;
    const name = editFarmForm.name.trim();
    const totalAreaM2 = Number(editFarmForm.totalAreaM2);
    if (name.length < 2) { alert('Tên Trang trại phải có ít nhất 2 ký tự.'); return; }
    if (!Number.isFinite(totalAreaM2) || totalAreaM2 <= 0) { alert('Diện tích Trang trại phải lớn hơn 0.'); return; }
    if (totalAreaM2 < currentFarmAllocated) {
      alert(`Diện tích Trang trại không được nhỏ hơn tổng diện tích các Lô đất (${currentFarmAllocated.toLocaleString()} m²).`);
      return;
    }
    setIsSavingStructure(true);
    try {
      const updated = await farmService.updateFarm(editFarmForm.farmId, {
        name,
        locationText: editFarmForm.locationText.trim() || null,
        latitude: editFarmForm.latitude ?? null,
        longitude: editFarmForm.longitude ?? null,
        totalAreaM2,
        timeZone: editFarmForm.timeZone,
      });
      await loadData();
      setSelectedFarm(prev => prev ? {
        ...prev,
        name: updated?.name ?? name,
        locationText: updated?.locationText ?? (editFarmForm.locationText.trim() || undefined),
        totalAreaM2: updated?.totalAreaM2 ?? totalAreaM2,
      } : prev);
      setEditFarmForm(null);
    } catch (err: any) {
      alert('Chưa lưu được Trang trại: ' + (extractApiError(err) || err.message));
    } finally {
      setIsSavingStructure(false);
    }
  };

  const handleArchiveFarm = async () => {
    if (!selectedFarm) return;
    if (!confirm(`Lưu trữ Trang trại "${selectedFarm.name}"? Toàn bộ Lô đất và Zone bên trong cũng sẽ được lưu trữ, lịch tưới và luật tự động sẽ ngừng. Dữ liệu lịch sử vẫn được giữ lại.`)) return;
    try {
      await farmService.archiveFarm(selectedFarm.farmId);
      handleResetToFarms();
      await loadData();
    } catch (err: any) {
      alert('Không thể lưu trữ Trang trại: ' + (extractApiError(err) || err.message));
    }
  };

  const openEditField = () => {
    if (!selectedField) return;
    setEditFieldForm({
      fieldId: selectedField.fieldId,
      name: selectedField.name,
      soilType: selectedField.soilType ?? '',
      latitude: selectedField.latitude ?? null,
      longitude: selectedField.longitude ?? null,
    });
  };

  const handleSaveField = async () => {
    if (!editFieldForm) return;
    const name = editFieldForm.name.trim();
    if (name.length < 2) { alert('Tên Lô đất phải có ít nhất 2 ký tự.'); return; }
    setIsSavingStructure(true);
    try {
      // Không gửi ranh giới: API giữ nguyên ranh giới hiện có.
      const updated = await fieldService.updateField(editFieldForm.fieldId, {
        name,
        soilType: editFieldForm.soilType.trim() || null,
        latitude: editFieldForm.latitude ?? null,
        longitude: editFieldForm.longitude ?? null,
      });
      await loadData();
      setSelectedField(prev => prev ? { ...prev, name: updated?.name ?? name, soilType: updated?.soilType ?? (editFieldForm.soilType.trim() || undefined) } : prev);
      setEditFieldForm(null);
    } catch (err: any) {
      alert('Chưa lưu được Lô đất: ' + (extractApiError(err) || err.message));
    } finally {
      setIsSavingStructure(false);
    }
  };

  const handleArchiveField = async () => {
    if (!selectedField) return;
    if (!confirm(`Lưu trữ Lô đất "${selectedField.name}"? Các Zone bên trong cũng sẽ được lưu trữ, lịch tưới và luật tự động sẽ ngừng. Dữ liệu lịch sử vẫn được giữ lại.`)) return;
    try {
      await fieldService.archiveField(selectedField.fieldId);
      setSelectedZone(null);
      setSelectedField(null);
      await loadData();
    } catch (err: any) {
      alert('Không thể lưu trữ Lô đất: ' + (extractApiError(err) || err.message));
    }
  };

  const handleResetToFarms = () => {
    setSelectedFarm(null);
    setSelectedField(null);
    setSelectedZone(null);
  };

  const handleSelectFarm = (farm: Farm) => {
    setSelectedFarm(farm);
    setSelectedField(null);
    setSelectedZone(null);
    const cent: [number, number] = [
      Number(farm.latitude) || 11.9404,
      Number(farm.longitude) || 108.4583,
    ];
    setFieldCenter(cent);
    const d = 0.0015;
    const initialFieldPoly: [number, number][] = [
      [cent[0] + d, cent[1] - d],
      [cent[0] + d, cent[1] + d],
      [cent[0] - d, cent[1] + d],
      [cent[0] - d, cent[1] - d],
    ];
    setFieldPolygon(initialFieldPoly);
    const initialArea = Math.round(calculatePolygonAreaM2(initialFieldPoly));
    if (initialArea > 0) {
      setNewFieldArea(initialArea.toString());
    }
  };

  const handleSelectField = (field: Field) => {
    setSelectedField(field);
    setSelectedZone(null);
    const fPoly = extractPolygonPoints((field as any)?.boundaryGeoJson || field?.boundary);
    const cent: [number, number] = fPoly.length > 0
      ? getPolygonCenter(fPoly)
      : [Number((field as any).latitude) || 11.9404, Number((field as any).longitude) || 108.4583];
    setZoneCenter(cent);
    const d = 0.0006;
    const initialZonePoly: [number, number][] = [
      [cent[0] + d, cent[1] - d],
      [cent[0] + d, cent[1] + d],
      [cent[0] - d, cent[1] + d],
      [cent[0] - d, cent[1] - d],
    ];
    setZonePolygon(initialZonePoly);
    const initialArea = Math.round(calculatePolygonAreaM2(initialZonePoly));
    if (initialArea > 0) {
      setNewZoneArea(initialArea.toString());
    }
  };

  const handleSelectZone = (zone: Zone) => {
    setSelectedZone(zone);
  };

  const handleAddFieldSubmit = async () => {
    if (!newFieldName.trim()) {
      alert('Vui lòng nhập tên Lô đất!');
      return;
    }
    if (newFieldName.trim().length < 2) {
      alert('Tên Phân khu Lô đất phải có ít nhất 2 ký tự (theo quy chuẩn hệ thống)!');
      return;
    }
    if (!selectedFarm) return;

    if (fieldGisError) {
      alert(`Không thể lưu Lô đất: ${fieldGisError}. Vui lòng chỉnh sửa lại ranh giới trên bản đồ để không bị trùng lấn!`);
      return;
    }

    const computedArea = Number(newFieldArea);
    if (!Number.isFinite(computedArea) || computedArea <= 0) {
      alert('Vui lòng nhập diện tích Lô đất (m²) lớn hơn 0, hoặc vẽ ranh giới trên bản đồ để tự tính.');
      return;
    }
    if (farmAvailableArea <= 0) {
      alert(`Trang trại "${selectedFarm.name}" đã hết diện tích trống (còn 0 m²). Không thể tạo thêm Lô đất mới!`);
      return;
    }
    if (computedArea > farmAvailableArea) {
      alert(`Diện tích Lô đất (${computedArea.toLocaleString()} m²) vượt quá diện tích còn lại của Trang trại (${farmAvailableArea.toLocaleString()} m²)! Vui lòng điều chỉnh lại.`);
      return;
    }

    setIsSubmittingField(true);
    try {
      let geoJson = toGeoJsonPolygon(fieldPolygon);
      if (!geoJson) {
        const d = 0.0015;
        geoJson = toGeoJsonPolygon([
          [fieldCenter[0] + d, fieldCenter[1] - d],
          [fieldCenter[0] + d, fieldCenter[1] + d],
          [fieldCenter[0] - d, fieldCenter[1] + d],
          [fieldCenter[0] - d, fieldCenter[1] - d],
        ]);
      }

      await fieldService.createField(selectedFarm.farmId, {
        name: newFieldName.trim(),
        areaM2: computedArea,
        soilType: 'Loam',
        latitude: fieldCenter[0],
        longitude: fieldCenter[1],
        boundaryGeoJson: geoJson,
      });
      await loadData();
      setShowAddFieldModal(false);
      setNewFieldName('');
      alert('Đã lưu Lô đất mới cùng tọa độ GIS vào PostgreSQL thành công!');
    } catch (err: any) {
      console.error('Lỗi thêm Lô đất:', err);
      const errorMsg = extractApiError(err) || err.response?.data?.detail || err.message;
      alert('Lỗi thêm Lô đất: ' + errorMsg);
    } finally {
      setIsSubmittingField(false);
    }
  };

  const handleArchiveZone = async (zone: Zone) => {
    if (!confirm(`Bạn có chắc chắn muốn xóa/lưu trữ Zone "${zone.name}"? Diện tích (${Number(zone.areaM2).toLocaleString()} m²) sẽ được hoàn lại cho Lô đất.`)) {
      return;
    }
    try {
      await zoneService.archiveZone(zone.zoneId || (zone as any).id);
      await loadData();
      if (selectedZone?.zoneId === zone.zoneId || (selectedZone as any)?.id === zone.zoneId) {
        setSelectedZone(null);
      }
      alert(`Đã xóa Zone "${zone.name}" thành công! Diện tích (${Number(zone.areaM2).toLocaleString()} m²) đã được hoàn lại cho Lô đất.`);
    } catch (err: any) {
      console.error('Lỗi xóa Zone:', err);
      const msg = extractApiError(err) || err.response?.data?.detail || err.message;
      alert('Không thể xóa Zone: ' + msg);
    }
  };

  const handleAddZoneSubmit = async () => {
    if (!newZoneName.trim()) {
      alert('Vui lòng nhập tên Zone!');
      return;
    }
    if (newZoneName.trim().length < 2) {
      alert('Tên Zone phải có ít nhất 2 ký tự (theo quy chuẩn hệ thống)!');
      return;
    }
    const selectedCatalogCrop = cropCatalog.find(item => item.cropId === newZoneCropSelection) || null;
    const chosenCropName = newZoneCropSelection === 'OTHER'
      ? newZoneCustomCrop.trim().replace(/\s+/g, ' ')
      : selectedCatalogCrop?.name || '';
    if (newZoneCropSelection !== 'OTHER' && !selectedCatalogCrop) {
      alert('Vui lòng chọn cây trồng trong danh sách hoặc chọn “Khác”.');
      return;
    }
    if (chosenCropName.length < 2 || chosenCropName.length > 150 || /[\u0000-\u001F]/.test(chosenCropName)) {
      alert('Tên cây trồng phải từ 2 đến 150 ký tự và không chứa ký tự điều khiển.');
      return;
    }
    const normalizeCropName = (value: string) => value.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().replace(/\s+/g, ' ').trim();
    if (newZoneCropSelection === 'OTHER' && cropCatalog.some(item => normalizeCropName(item.name) === normalizeCropName(chosenCropName))) {
      alert('Cây trồng này đã có trong danh sách. Hãy chọn cây đó thay vì nhập lại ở mục “Khác”.');
      return;
    }
    if (!selectedField) return;

    if (zoneGisError) {
      alert(`Không thể lưu Zone: ${zoneGisError}. Vui lòng chỉnh sửa lại ranh giới trên bản đồ!`);
      return;
    }

    const computedArea = Number(newZoneArea);
    if (!Number.isFinite(computedArea) || computedArea <= 0) {
      alert('Vui lòng nhập diện tích Zone (m²) lớn hơn 0, hoặc vẽ ranh giới trên bản đồ để tự tính.');
      return;
    }
    if (computedArea > fieldAvailableArea) {
      alert(`Diện tích Zone (${computedArea.toLocaleString()} m²) vượt quá diện tích còn trống của Lô đất (${fieldAvailableArea.toLocaleString()} m²). Vui lòng điều chỉnh lại.`);
      return;
    }
    setIsSubmittingZone(true);
    try {
      let geoJson = toGeoJsonPolygon(zonePolygon);
      if (!geoJson) {
        const d = 0.0006;
        geoJson = toGeoJsonPolygon([
          [zoneCenter[0] + d, zoneCenter[1] - d],
          [zoneCenter[0] + d, zoneCenter[1] + d],
          [zoneCenter[0] - d, zoneCenter[1] + d],
          [zoneCenter[0] - d, zoneCenter[1] - d],
        ]);
      }

      const createdRes = await zoneService.createZone(selectedField.fieldId, {
        name: newZoneName.trim(),
        areaM2: computedArea,
        zoneType: 'Greenhouse',
        notes: newZoneCropSelection === 'OTHER' ? chosenCropName : undefined,
        cropId: selectedCatalogCrop?.cropId,
        polygonGeoJson: geoJson,
      });

      // Chỉ tự tạo vụ mùa khi cây được chọn trực tiếp từ danh mục DB. Tạo vụ lỗi không hủy Zone, nhưng phải báo rõ.
      let seasonProblem: string | undefined;
      if (createdRes?.zoneId && selectedCatalogCrop) {
        try {
          const matchedCrop = selectedCatalogCrop;
          if (matchedCrop) {
            const profiles = await cropService.getGrowthProfiles(matchedCrop.cropId);
            const list = Array.isArray(profiles) ? profiles : [];
            const profile = list.find((p: any) => !p?.varietyId) ?? list[0];
            const profileId = profile?.profileId || profile?.growthProfileId || profile?.id;
            if (!profile || !profileId) {
              seasonProblem = `Cây ${matchedCrop.name} chưa có hồ sơ canh tác nên chưa tạo được vụ trồng.`;
            } else {
              const today = new Date().toISOString().split('T')[0];
              const endD = new Date(Date.now() + 90 * 24 * 3600 * 1000).toISOString().split('T')[0];
              await seasonService.createSeason(createdRes.zoneId, {
                cropId: matchedCrop.cropId,
                varietyId: profile.varietyId || undefined,
                growthProfileId: profileId,
                name: `Vụ ${matchedCrop.name} ${new Date().getFullYear()}`,
                startDate: today,
                expectedEndDate: endD,
              }).catch(e => {
                console.warn('Auto create planting season notice:', e);
                seasonProblem = `Chưa tạo được vụ trồng: ${extractApiError(e) || e?.message || 'lỗi không xác định'}`;
              });
            }
          }
        } catch (seasonErr: any) {
          console.warn('Could not auto create season for new zone:', seasonErr);
          seasonProblem = `Chưa tạo được vụ trồng: ${extractApiError(seasonErr) || seasonErr?.message || 'lỗi không xác định'}`;
        }
      }

      await loadData();
      setShowAddZoneModal(false);
      setCreatedZoneSuccessData({
        zoneName: newZoneName.trim(),
        areaM2: computedArea,
        crop: chosenCropName,
        fieldName: selectedField.name,
        farmName: selectedFarm?.name || 'Trang trại',
        pointCount: zonePolygon.length >= 3 ? zonePolygon.length : 4,
        zoneId: createdRes?.zoneId,
        seasonProblem,
      });
      setNewZoneName('');
      setNewZoneCropSelection('');
      setNewZoneCustomCrop('');
    } catch (err: any) {
      console.error('Lỗi thêm Zone:', err);
      const errorMsg = extractApiError(err) || err.response?.data?.detail || err.message;
      alert('Lỗi thêm Zone: ' + errorMsg);
    } finally {
      setIsSubmittingZone(false);
    }
  };

  const handleSaveZoneGIS = async () => {
    if (!selectedZone) return;
    if (zoneEditPolygon.length < 3) {
      alert('Vui lòng xác định ít nhất 3 điểm trên bản đồ để lưu ranh giới GIS Zone!');
      return;
    }
    setIsSavingZoneGIS(true);
    try {
      const geoJson = toGeoJsonPolygon(zoneEditPolygon);
      const computedArea = Math.max(1, Math.round(calculatePolygonAreaM2(zoneEditPolygon) || Number(selectedZone.areaM2) || 100));
      await zoneService.updateZone(selectedZone.zoneId, {
        name: selectedZone.name,
        areaM2: computedArea,
        polygonGeoJson: geoJson,
      });
      await loadData();
      setSelectedZone(prev => prev ? ({ ...prev, areaM2: computedArea, boundary: geoJson as any, boundaryGeoJson: geoJson as any }) : null);
      setIsEditingZoneGIS(false);
      alert('Đã cập nhật và lưu tọa độ GIS Zone vào PostgreSQL thành công!');
    } catch (err: any) {
      console.error('Lỗi lưu GIS Zone:', err);
      const errorMsg = extractApiError(err) || err.response?.data?.detail || err.response?.data?.message || err.message;
      alert('Lỗi lưu GIS Zone: ' + errorMsg);
    } finally {
      setIsSavingZoneGIS(false);
    }
  };

  // ═══════════════════════════════════════════════════════════════════════════════
  // DEVICE INSTALLATION REQUEST HANDLERS
  // ═══════════════════════════════════════════════════════════════════════════════
  const [showInstallModal, setShowInstallModal] = useState(false);
  const [installTargetField, setInstallTargetField] = useState<Field | null>(null);
  const [installTargetZone, setInstallTargetZone] = useState<Zone | null>(null);
  const [installCategory, setInstallCategory] = useState('SENSOR_LORA');
  const [installPriority, setInstallPriority] = useState<'NORMAL' | 'HIGH' | 'CRITICAL'>('HIGH');
  const [installTitle, setInstallTitle] = useState('');
  const [installDescription, setInstallDescription] = useState('');
  const [isSubmittingInstall, setIsSubmittingInstall] = useState(false);

  const openInstallModalForField = (field: Field) => {
    setInstallTargetField(field);
    const childZones = zones.filter(z => z.fieldId === field.fieldId);
    setInstallTargetZone(childZones.length > 0 ? childZones[0] : null);
    setInstallCategory('SENSOR_LORA');
    setInstallTitle(`Yêu cầu lắp đặt thiết bị IoT cho Lô đất "${field.name}"`);
    setInstallDescription(`Kính gửi phòng Kỹ thuật: Trang trại cần khảo sát và lắp đặt cụm trạm quan trắc vi khí hậu & rơ-le tưới tự động tại Lô đất "${field.name}".`);
    setShowInstallModal(true);
  };

  const openInstallModalForZone = (zone: Zone) => {
    const zid = zone.zoneId || (zone as any).id;
    const existingContract = getZoneActiveContract(zid);
    if (existingContract) {
      setSelectedContractForRenew(existingContract);
      setShowRenewContractModal(true);
      return;
    }
    const parentField = fields.find(f => f.fieldId === zone.fieldId) || selectedField;
    if (parentField) setInstallTargetField(parentField);
    setInstallTargetZone(zone);
    setInstallCategory('SENSOR_LORA');
    setInstallTitle(`Yêu cầu lắp đặt thiết bị IoT cho Zone "${zone.name}"`);
    setInstallDescription(`Kính gửi phòng Kỹ thuật: Cần khảo sát, bổ sung trạm cảm biến LoRa (Nhiệt/Ẩm/EC/pH) và tủ rơ-le điều khiển tự động cho Zone "${zone.name}".`);
    setShowInstallModal(true);
  };

  const handleInstallSubmit = async (e?: React.FormEvent) => {
    if (e) e.preventDefault();
    if (!installTitle.trim()) {
      alert('Vui lòng nhập tiêu đề yêu cầu lắp đặt!');
      return;
    }
    const farmId = selectedFarm?.farmId || (selectedFarm as any)?.id || (installTargetZone as any)?.farmId || installTargetField?.farmId;
    const zoneId = installTargetZone?.zoneId || (installTargetZone as any)?.id || selectedZone?.zoneId || (selectedZone as any)?.id;
    if (!farmId || !zoneId) {
      alert('Vui lòng chọn đúng Trang trại và Zone trước khi gửi yêu cầu lắp đặt.');
      return;
    }


    if (installTargetZone) {
      const existingContract = getZoneActiveContract(installTargetZone.zoneId || (installTargetZone as any).id);
      if (existingContract) {
        alert(`Zone "${installTargetZone.name}" đã có hợp đồng #${existingContract.contractNumber}. Hệ thống chuyển hướng sang Tái kí hợp đồng.`);
        setShowInstallModal(false);
        setSelectedContractForRenew(existingContract);
        setShowRenewContractModal(true);
        return;
      }
    }

    setIsSubmittingInstall(true);
    try {
      await supportService.createServiceRequest({
        farmId,
        zoneId,
        requestType: 'INSTALLATION',
        title: installTitle.trim(),
        description: `[Hạng mục: ${installCategory}] ${installDescription.trim()}`,
        priority: installPriority,
        failureCode: 'NEW_INSTALL',
        skipDeviceLookup: true,
      });
      setShowInstallModal(false);
      alert('🎉 Đã gửi Yêu cầu Lắp đặt Thiết bị thành công lên hệ thống API! Kỹ thuật viên sẽ liên hệ khảo sát thực địa. Bạn có thể theo dõi tiến độ, ký hợp đồng và nghiệm thu tại mục "Yêu cầu Hỗ trợ Kỹ thuật".');
    } catch (err: any) {
      console.error('Lỗi gửi yêu cầu lắp đặt:', err);
      const msg = extractApiError(err) || err.response?.data?.detail || err.message;
      alert('Lỗi gửi yêu cầu lắp đặt: ' + msg);
    } finally {
      setIsSubmittingInstall(false);
    }
  };

  return (
    <div className="space-y-6">
      <PageHeader>
        <h1 className={pageTitleClassName}><Building2 size={24} /> Trang trại</h1>
      </PageHeader>

      {/* Dynamic Interactive Breadcrumb Navigation */}
      <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-3 p-4 bg-white border border-slate-200 rounded-2xl shadow-xs">
        <div className="flex items-center gap-2 flex-wrap text-xs font-semibold text-slate-700">
          {/* Level 0: Home All Farms */}
          <button
            onClick={handleResetToFarms}
            className={`flex items-center gap-1.5 px-3 py-1.5 rounded-lg transition-all ${!selectedFarm
              ? 'bg-[#119653] text-white shadow-xs font-bold'
              : 'bg-slate-100 text-slate-700 hover:bg-slate-200'
              }`}
          >
            <Home size={14} /> Tất cả Trang trại
          </button>

          {/* Level 1: Selected Farm */}
          {selectedFarm && (
            <>
              <ChevronRight size={14} className="text-slate-400" />
              <button
                onClick={() => { setSelectedField(null); setSelectedZone(null); }}
                className={`flex items-center gap-1.5 px-3 py-1.5 rounded-lg transition-all ${selectedFarm && !selectedField
                  ? 'bg-[#119653] text-white shadow-xs font-bold'
                  : 'bg-emerald-50 text-[#119653] border border-emerald-200 hover:bg-emerald-100'
                  }`}
              >
                <Building2 size={14} /> {selectedFarm.name}
              </button>
            </>
          )}

          {/* Level 2: Selected Field */}
          {selectedField && (
            <>
              <ChevronRight size={14} className="text-slate-400" />
              <button
                onClick={() => setSelectedZone(null)}
                className={`flex items-center gap-1.5 px-3 py-1.5 rounded-lg transition-all ${selectedField && !selectedZone
                  ? 'bg-sky-700 text-white shadow-xs'
                  : 'bg-sky-50 text-sky-900 border border-sky-200 hover:bg-sky-100'
                  }`}
              >
                <MapPin size={14} /> {selectedField.name}
              </button>
            </>
          )}

          {/* Level 3: Selected Zone */}
          {selectedZone && (
            <>
              <ChevronRight size={14} className="text-slate-400" />
              <span className="flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-amber-600 text-white font-bold shadow-xs">
                <Sprout size={14} /> {selectedZone.name}
              </span>
            </>
          )}
        </div>

        {/* Global Action Button */}
        <div className="flex items-center gap-2">
          <Button size="sm" onClick={() => navigate('/owner/farms/create')} className="bg-emerald-700 hover:bg-emerald-800">
            <Plus size={15} className="mr-1" /> Tạo Trang trại Mới
          </Button>
        </div>
      </div>

      {/* VIEW LEVEL 1: ALL FARMS LIST */}
      {!selectedFarm && (
        <div className="space-y-6">
          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            {farms.map(farm => {
              const farmFields = fields.filter(fd => fd.farmId === farm.farmId);
              const farmZones = zones.filter(z => z.farmId === farm.farmId);

              return (
                <div
                  key={farm.farmId}
                  onClick={() => handleSelectFarm(farm)}
                  className="p-5 bg-white border border-slate-200 rounded-2xl space-y-4 shadow-xs hover:border-emerald-500 hover:shadow-md transition-all cursor-pointer group"
                >
                  <div className="flex items-start justify-between">
                    <div className="flex items-start gap-3">
                      <div className="p-3 bg-emerald-50 text-[#119653] rounded-xl border border-emerald-100 group-hover:bg-[#119653] group-hover:text-white transition-colors">
                        <Building2 size={24} />
                      </div>
                      <div>
                        <span className="px-2 py-0.5 bg-emerald-100 text-emerald-900 text-[10px] font-bold rounded border border-emerald-300">
                          FARM
                        </span>
                        <h3 className="text-base font-bold text-slate-900 mt-1 group-hover:text-[#119653] transition-colors">
                          {farm.name}
                        </h3>
                        <p className="text-xs text-slate-500 flex items-center gap-1 mt-0.5">
                          <MapPin size={13} className="text-[#119653]" /> {farm.address || farm.locationText || 'Lâm Đồng, Việt Nam'}
                        </p>
                      </div>
                    </div>
                    <StatusBadge status={farm.status} />
                  </div>

                  <p className="text-xs text-slate-600 line-clamp-2">{farm.description}</p>

                  <div className="grid grid-cols-3 gap-2 p-3 bg-slate-50 border border-slate-100 rounded-xl text-center text-xs">
                    <div>
                      <span className="text-slate-500 block text-[10px]">Diện tích</span>
                      <strong className="text-slate-900">{(((farm.totalAreaM2 || farm.areaM2 || 0)) / 10000).toFixed(1)} ha</strong>
                    </div>
                    <div>
                      <span className="text-slate-500 block text-[10px]">Lô đất (Fields)</span>
                      <strong className="text-[#119653] font-bold">{farmFields.length} Lô</strong>
                    </div>
                    <div>
                      <span className="text-slate-500 block text-[10px]">Phân khu (Zones)</span>
                      <strong className="text-amber-700 font-bold">{farmZones.length} Zones</strong>
                    </div>
                  </div>

                  <div className="pt-2 border-t border-slate-100 flex items-center justify-between text-xs text-[#119653] font-bold group-hover:translate-x-1 transition-transform">
                    <span>Xem các Lô đất (Fields) thuộc Trang trại ➔</span>
                    <ArrowUpRight size={16} />
                  </div>
                </div>
              );
            })}
          </div>
        </div>
      )}

      {/* VIEW LEVEL 2: FIELDS IN SELECTED FARM */}
      {selectedFarm && !selectedField && (
        <div className="space-y-6 animate-in fade-in duration-200">
          {/* Header Banner for Selected Farm */}
          <div className="p-4 bg-gradient-to-r from-[#119653] via-emerald-600 to-emerald-500 text-white rounded-2xl shadow-md space-y-2 border border-emerald-400/40">
            <div className="flex flex-col md:flex-row md:items-center justify-between gap-2">
              <div>
                <div className="flex items-center gap-2 text-emerald-200 text-xs font-semibold">
                  <Building2 size={16} /> Trang trại Đang chọn
                </div>
                <h2 className="text-xl font-bold text-white mt-1">{selectedFarm.name}</h2>
                <p className="text-xs text-emerald-100 flex items-center gap-1 mt-1">
                  <MapPin size={13} className="text-emerald-200" /> {selectedFarm.address || selectedFarm.locationText || 'Lâm Đồng, Việt Nam'} • {(((selectedFarm.totalAreaM2 || selectedFarm.areaM2 || 0)) / 10000).toFixed(1)} ha
                </p>
              </div>

              <div className="flex items-center gap-2 flex-wrap">
                <Button size="sm" variant="outline" className="text-white border-white/30 bg-white/10 hover:bg-white/20 backdrop-blur-xs font-medium" onClick={handleResetToFarms}>
                  <ArrowLeft size={14} className="mr-1" /> Về danh sách Trang trại
                </Button>
                <Button size="sm" variant="outline" className="text-white border-white/30 bg-white/10 hover:bg-white/20 backdrop-blur-xs font-medium" onClick={openEditFarm}>
                  <Edit3 size={14} className="mr-1" /> Sửa Trang trại
                </Button>
                <Button size="sm" variant="outline" className="text-white border-white/30 bg-white/10 hover:bg-red-500/40 backdrop-blur-xs font-medium" onClick={handleArchiveFarm}>
                  <Trash2 size={14} className="mr-1" /> Lưu trữ
                </Button>
                <Button size="sm" onClick={() => setShowAddFieldModal(true)} className="bg-white text-[#119653] hover:bg-emerald-50 font-bold shadow-sm">
                  <Plus size={14} className="mr-1" /> Thêm Lô đất (Field) Mới
                </Button>
              </div>
            </div>
          </div>

          {/* Live Open-Meteo Weather for the Land */}
          <OpenMeteoWeatherWidget
            latitude={selectedFarm.latitude || 11.9404}
            longitude={selectedFarm.longitude || 108.4583}
            landName={selectedFarm.name}
          />

          <div className="flex items-center justify-between">
            <h3 className="text-base font-bold text-slate-900 flex items-center gap-2">
              <CornerDownRight size={18} className="text-sky-600" /> Danh sách Các Phân khu Lô đất thuộc Trang trại
            </h3>
            <span className="text-xs text-slate-500 font-semibold">
              {fields.filter(f => f.farmId === selectedFarm.farmId).length} Lô đất tìm thấy
            </span>
          </div>

          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            {fields.filter(f => f.farmId === selectedFarm.farmId).map(field => {
              const childZones = zones.filter(z => z.fieldId === field.fieldId);
              return (
                <div
                  key={field.fieldId}
                  onClick={() => handleSelectField(field)}
                  className="p-5 bg-white border border-slate-200 rounded-2xl space-y-4 shadow-xs hover:border-sky-500 hover:shadow-md transition-all cursor-pointer group"
                >
                  <div className="flex items-start justify-between">
                    <div className="flex items-start gap-3">
                      <div className="p-3 bg-sky-50 text-sky-700 rounded-xl border border-sky-100 group-hover:bg-sky-600 group-hover:text-white transition-colors">
                        <Layers size={22} />
                      </div>
                      <div>
                        <span className="px-2 py-0.5 bg-sky-100 text-sky-900 text-[10px] font-bold rounded border border-sky-300">
                          FIELD
                        </span>
                        <h4 className="text-base font-bold text-slate-900 mt-1 group-hover:text-sky-700 transition-colors">
                          {field.name}
                        </h4>
                        <p className="text-xs text-slate-500 mt-0.5">{field.description}</p>
                      </div>
                    </div>
                    <StatusBadge status={field.status || 'Active'} />
                  </div>

                  <div className="grid grid-cols-2 gap-2 p-3 bg-slate-50 border border-slate-100 rounded-xl text-xs">
                    <div>
                      <span className="text-slate-500 block text-[10px]">Diện tích Phân khu</span>
                      <strong className="text-slate-900">{(field.areaM2 / 10000).toFixed(1)} ha</strong>
                    </div>
                    <div>
                      <span className="text-slate-500 block text-[10px]">Số Zone lồng bên trong</span>
                      <strong className="text-amber-700 font-bold">{childZones.length} Zones</strong>
                    </div>
                  </div>

                  <div className="pt-2 border-t border-slate-100 flex items-center justify-end gap-2">
                    <span className="text-xs text-sky-700 font-bold flex items-center gap-1 group-hover:translate-x-1 transition-transform">
                      Mở Zone ➔ <ArrowUpRight size={14} />
                    </span>
                  </div>
                </div>
              );
            })}
          </div>
        </div>
      )}

      {/* VIEW LEVEL 3: ZONES IN SELECTED FIELD */}
      {selectedField && !selectedZone && (
        <div className="space-y-6 animate-in fade-in duration-200">
          {/* Header Banner for Selected Field */}
          <div className="p-6 bg-gradient-to-r from-[#119653] via-emerald-600 to-emerald-500 text-white rounded-2xl shadow-md space-y-3 border border-emerald-400/40">
            <div className="flex flex-col md:flex-row md:items-center justify-between gap-4">
              <div>
                <div className="flex items-center gap-2 text-emerald-200 text-xs font-semibold">
                  <Building2 size={14} /> {selectedFarm?.name} ➔ <MapPin size={14} /> Lô đất Đang chọn
                </div>
                <h2 className="text-lg font-bold text-white mt-0.5">{selectedField.name}</h2>
                <p className="text-[11px] text-emerald-100 flex items-center gap-1 mt-0.5">
                  {selectedField.description} • {(selectedField.areaM2 / 10000).toFixed(1)} ha
                </p>
              </div>

              <div className="flex items-center gap-2 flex-wrap">
                <Button size="sm" variant="outline" className="text-white border-white/30 bg-white/10 hover:bg-white/20 backdrop-blur-xs font-medium" onClick={() => setSelectedField(null)}>
                  <ArrowLeft size={14} className="mr-1" /> Trở lại Lô đất
                </Button>
                <Button size="sm" variant="outline" className="text-white border-white/30 bg-white/10 hover:bg-white/20 backdrop-blur-xs font-medium" onClick={openEditField}>
                  <Edit3 size={14} className="mr-1" /> Sửa Lô đất
                </Button>
                <Button size="sm" variant="outline" className="text-white border-white/30 bg-white/10 hover:bg-red-500/40 backdrop-blur-xs font-medium" onClick={handleArchiveField}>
                  <Trash2 size={14} className="mr-1" /> Lưu trữ
                </Button>
                <Button size="sm" onClick={() => setShowAddZoneModal(true)} className="bg-white text-[#119653] hover:bg-emerald-50 font-bold shadow-sm">
                  <Plus size={14} className="mr-1" /> Thêm Zone Mới
                </Button>
              </div>
            </div>
          </div>

          {/* Live Open-Meteo Weather for Field Land */}
          <OpenMeteoWeatherWidget
            latitude={selectedField.latitude || selectedFarm?.latitude || 11.9404}
            longitude={selectedField.longitude || selectedFarm?.longitude || 108.4583}
            landName={`${selectedFarm?.name || 'Trang trại'} ➔ Lô ${selectedField.name}`}
          />

          <div className="flex items-center justify-between">
            <h3 className="text-base font-bold text-slate-900 flex items-center gap-2">
              <CornerDownRight size={18} className="text-amber-600" /> Các Phân khu Zone lồng trong Lô đất
            </h3>
            <span className="text-xs text-slate-500 font-semibold">
              {zones.filter(z => z.fieldId === selectedField.fieldId).length} Zone tìm thấy
            </span>
          </div>

          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            {zones.filter(z => z.fieldId === selectedField.fieldId).map(zone => (
              <div
                key={zone.zoneId}
                onClick={() => handleSelectZone(zone)}
                className="p-5 bg-white border border-slate-200 rounded-2xl space-y-4 shadow-xs hover:border-amber-500 hover:shadow-md transition-all cursor-pointer group"
              >
                <div className="flex items-start justify-between">
                  <div className="flex items-start gap-3">
                    <div className="p-3 bg-amber-50 text-amber-700 rounded-xl border border-amber-100 group-hover:bg-amber-600 group-hover:text-white transition-colors">
                      <Sprout size={22} />
                    </div>
                    <div>
                      <span className="px-2 py-0.5 bg-amber-100 text-amber-900 text-[10px] font-bold rounded border border-amber-300">
                        ZONE
                      </span>
                      <h4 className="text-base font-bold text-slate-900 mt-1 group-hover:text-amber-700 transition-colors">
                        {zone.name}
                      </h4>
                      <p className="text-xs text-slate-500 mt-0.5">{zone.description}</p>
                    </div>
                  </div>
                  <StatusBadge status={zone.status || 'Operating'} />
                </div>

                <div className="p-3 bg-slate-50 border border-slate-100 rounded-xl text-xs space-y-1.5 text-slate-700">
                  <div className="flex justify-between">
                    <span className="text-slate-500">Cây trồng hiện tại:</span>
                    <strong className="text-[#119653] font-bold">{zoneCropLabel(zone)}</strong>
                  </div>
                  <div className="flex justify-between">
                    <span className="text-slate-500">Giai đoạn sinh trưởng:</span>
                    <strong className="text-sky-700 font-bold">{zoneStageLabel(zone)}</strong>
                  </div>
                  {(!zone.seasonStatus || zone.seasonStatus === 'None' || zone.seasonStatus === 'PlannedOnly') && (
                    <button
                      type="button"
                      onClick={() => navigate(`/owner/planting-seasons?zoneId=${zone.zoneId}`)}
                      className="w-full mt-1 py-1.5 rounded-lg border border-emerald-300 bg-emerald-50 text-emerald-800 font-bold hover:bg-emerald-100"
                    >
                      + Tạo vụ mùa cho Zone này
                    </button>
                  )}
                  <div className="flex justify-between">
                    <span className="text-slate-500">Diện tích Zone:</span>
                    <strong className="text-slate-900">{zone.areaM2} m²</strong>
                  </div>
                </div>

                {/* DIRECT CONTRACT & LIFECYCLE SUMMARY IN FARM SCREEN (FEEDBACK REQUIREMENT A.1) */}
                {(() => {
                  const contract = getZoneActiveContract(zone.zoneId || (zone as any).id);
                  const isPendingAcc = Boolean(contract?.isPendingAcceptance);
                  const isExp = contract && !isPendingAcc && contract.daysRemaining < 0;
                  const isExpSoon = contract && !isPendingAcc && !isExp && contract.daysRemaining <= 30;

                  return (
                    <div className={`p-3 rounded-xl border text-xs space-y-1.5 ${!contract
                      ? 'bg-slate-50 border-slate-200 text-slate-600'
                      : isPendingAcc
                        ? 'bg-sky-50/80 border-sky-200 text-sky-950'
                        : isExp
                        ? 'bg-rose-50/70 border-rose-200 text-rose-950'
                        : isExpSoon
                          ? 'bg-amber-50/80 border-amber-300 text-amber-950'
                          : 'bg-emerald-50/60 border-emerald-200 text-emerald-950'
                      }`}>
                      <div className="flex items-center justify-between">
                        <span className="font-bold flex items-center gap-1.5">
                          <FileText size={13} className={isPendingAcc ? 'text-sky-600' : isExp ? 'text-rose-600' : isExpSoon ? 'text-amber-600' : 'text-emerald-700'} />
                          Hợp đồng đang áp dụng:
                        </span>
                        {contract ? (
                          <span className={`px-2 py-0.5 rounded text-[10px] font-bold ${isPendingAcc
                            ? 'bg-sky-200 text-sky-900'
                            : isExp
                            ? 'bg-rose-200 text-rose-900'
                            : isExpSoon
                              ? 'bg-amber-200 text-amber-900 animate-pulse'
                              : 'bg-emerald-200 text-emerald-900'
                            }`}>
                            {isPendingAcc ? 'CHỜ NGHIỆM THU' : isExp ? 'ĐÃ HẾT HẠN' : isExpSoon ? `SẮP HẾT HẠN (${contract.daysRemaining} ngày)` : 'CÒN HIỆU LỰC'}
                          </span>
                        ) : (
                          <span className="px-2 py-0.5 rounded text-[10px] bg-slate-200 text-slate-600 font-medium">Chưa có HĐ</span>
                        )}
                      </div>

                      {contract ? (
                        <div className="space-y-1 pt-0.5">
                          <div className="flex justify-between items-center">
                            <span className="text-slate-500">Mã hợp đồng:</span>
                            <button
                              type="button"
                              onClick={(e) => {
                                e.stopPropagation();
                                setSelectedContractForDetail(contract);
                                setShowContractDetailModal(true);
                              }}
                              className="font-mono font-bold text-indigo-700 hover:underline flex items-center gap-0.5"
                              title="Bấm để xem chi tiết hợp đồng"
                            >
                              {contract.contractNumber} <ArrowUpRight size={11} />
                            </button>
                          </div>
                          <div className="flex justify-between">
                            <span className="text-slate-500">Thời gian hiệu lực:</span>
                            <span className="font-mono font-medium text-slate-800">
                              {isPendingAcc ? 'Tính từ ngày nghiệm thu' : `${contract.startDate} ➔ ${contract.endDate}`}
                            </span>
                          </div>
                          <div className="flex justify-between">
                            <span className="text-slate-500">Bên thuê / Khách hàng:</span>
                            <span className="truncate max-w-[170px] text-slate-800 font-medium">{contract.lesseeName}</span>
                          </div>
                        </div>
                      ) : (
                        <div className="pt-1 flex items-center justify-between text-[11px]">
                          <span className="text-slate-400 italic">Chưa ký hợp đồng phân khu</span>
                          <button
                            type="button"
                            onClick={(e) => {
                              e.stopPropagation();
                              navigate('/owner/support', {
                                state: {
                                  farmId: selectedFarm?.farmId,
                                  farmName: selectedFarm?.name,
                                  zoneId: zone.zoneId || (zone as any).id,
                                  zoneName: zone.name,
                                  createRequest: true,
                                },
                              });
                            }}
                            className="text-emerald-700 font-bold hover:underline flex items-center gap-0.5"
                            title="Chuyển đến Cổng Dịch vụ để tạo yêu cầu khảo sát và ký hợp đồng thiết bị IoT"
                          >
                            + Yêu cầu ký HĐ
                          </button>
                        </div>
                      )}
                    </div>
                  );
                })()}

                <div className="pt-2 border-t border-slate-100 flex items-center justify-between gap-2">
                  <div className="flex items-center gap-1.5">
                    {(() => {
                      const zoneContract = getZoneActiveContract(zone.zoneId || (zone as any).id);
                      if (zoneContract) {
                        return (
                          <button
                            type="button"
                            onClick={(e) => {
                              e.stopPropagation();
                              setSelectedContractForRenew(zoneContract);
                              setShowRenewContractModal(true);
                            }}
                            className="inline-flex items-center gap-1.5 px-2.5 py-1.5 text-xs font-semibold rounded-lg bg-indigo-50 text-indigo-800 border border-indigo-200 hover:bg-indigo-100 hover:border-indigo-300 transition-all shadow-2xs cursor-pointer"
                            title={`Zone đã có Hợp đồng #${zoneContract.contractNumber} - Nhấn để Tái kí hợp đồng`}
                          >
                            <RefreshCw size={13} className="text-indigo-700" />
                            <span>Tái kí hợp đồng</span>
                          </button>
                        );
                      }
                      return (
                        <button
                          type="button"
                          onClick={(e) => {
                            e.stopPropagation();
                            openInstallModalForZone(zone);
                          }}
                          className="inline-flex items-center gap-1.5 px-2.5 py-1.5 text-xs font-semibold rounded-lg bg-emerald-50 text-emerald-800 border border-emerald-200 hover:bg-emerald-100 hover:border-emerald-300 transition-all shadow-2xs cursor-pointer"
                          title="Gửi yêu cầu lắp đặt thiết bị cho Zone này"
                        >
                          <Wrench size={13} className="text-emerald-700" />
                          <span>Yêu cầu lắp đặt</span>
                        </button>
                      );
                    })()}
                    <button
                      type="button"
                      onClick={(e) => {
                        e.stopPropagation();
                        handleArchiveZone(zone);
                      }}
                      className="p-1.5 text-xs rounded-lg text-red-600 hover:bg-red-50 border border-transparent hover:border-red-200 transition-all"
                      title="Xóa / Lưu trữ Zone này (hoàn lại diện tích cho Lô đất)"
                    >
                      <Trash2 size={13} />
                    </button>
                  </div>
                  <span className="text-xs text-amber-700 font-bold flex items-center gap-1 group-hover:translate-x-1 transition-transform">
                    Vi khí hậu & LoRa ➔ <ArrowUpRight size={14} />
                  </span>
                </div>
              </div>
            ))}
          </div>
        </div>
      )}

      {/* VIEW LEVEL 4: ZONE DETAILS */}
      {selectedZone && (
        <div className="space-y-6 animate-in fade-in duration-200">
          <div className="p-6 bg-gradient-to-r from-[#119653] via-emerald-600 to-emerald-500 text-white rounded-2xl shadow-md space-y-3 border border-emerald-400/40">
            <div className="flex flex-col md:flex-row md:items-center justify-between gap-4">
              <div>
                <h2 className="text-xl font-bold text-white">{selectedZone.name}</h2>
                <p className="text-xs text-emerald-100">{selectedZone.description} • {selectedZone.areaM2} m²</p>
              </div>

              <div className="flex items-center gap-2 flex-wrap">
                {activeZoneContract ? (
                  <Button
                    size="sm"
                    onClick={() => {
                      setSelectedContractForRenew(activeZoneContract);
                      setShowRenewContractModal(true);
                    }}
                    className="bg-white text-indigo-700 hover:bg-indigo-50 font-bold shadow-sm border border-indigo-200 cursor-pointer"
                    title={`Zone đã có Hợp đồng #${activeZoneContract.contractNumber} - Nhấn để Tái kí hợp đồng`}
                  >
                    <RefreshCw size={14} className="mr-1.5 text-indigo-600" /> Tái kí hợp đồng
                  </Button>
                ) : (
                  <Button
                    size="sm"
                    onClick={() => openInstallModalForZone(selectedZone)}
                    className="bg-white text-[#119653] hover:bg-emerald-50 font-bold shadow-sm border border-emerald-200"
                  >
                    <Wrench size={14} className="mr-1.5" /> Gửi yêu cầu lắp đặt thiết bị
                  </Button>
                )}
                <Button
                  size="sm"
                  variant="outline"
                  onClick={() => handleArchiveZone(selectedZone)}
                  className="text-rose-100 border-rose-400/40 bg-rose-700/80 hover:bg-rose-800 hover:text-white font-medium"
                  title="Xóa / Lưu trữ Zone này (hoàn lại diện tích cho Lô đất)"
                >
                  <Trash2 size={14} className="mr-1.5 text-rose-200" /> Xóa Zone
                </Button>
                <Button size="sm" variant="outline" className="text-white border-white/30 bg-white/10 hover:bg-white/20 backdrop-blur-xs font-medium" onClick={() => setSelectedZone(null)}>
                  <ArrowLeft size={14} className="mr-1" /> Trở lại danh sách Zone
                </Button>
                <Button size="sm" onClick={() => navigate('/owner/monitoring/realtime')} className="bg-[#119653] hover:bg-emerald-700 text-white font-semibold border border-emerald-400/30 shadow-xs">
                  <Gauge size={14} className="mr-1" /> Xem Giám sát Realtime
                </Button>
              </div>
            </div>
          </div>

          {/* ZONE LEVEL 4 TABS NAVIGATION (FEEDBACK REQUIREMENTS A.2, B.3 - B.7) */}
          <div className="flex items-center gap-2 border-b border-slate-200 overflow-x-auto pb-1">
            <button
              type="button"
              onClick={() => setZoneActiveTab('OVERVIEW')}
              className={`px-4 py-2.5 rounded-xl font-bold text-xs flex items-center gap-2 transition-all cursor-pointer whitespace-nowrap ${zoneActiveTab === 'OVERVIEW'
                ? 'bg-emerald-600 text-white shadow-sm'
                : 'bg-white text-slate-600 hover:bg-slate-100 hover:text-slate-900 border border-slate-200'
                }`}
            >
              <Sprout size={15} />
              <span> Vi Khí Hậu & GIS (Tổng quan)</span>
            </button>

            <button
              type="button"
              onClick={() => setZoneActiveTab('CONTRACTS')}
              className={`px-4 py-2.5 rounded-xl font-bold text-xs flex items-center gap-2 transition-all cursor-pointer whitespace-nowrap ${zoneActiveTab === 'CONTRACTS'
                ? 'bg-indigo-600 text-white shadow-sm'
                : 'bg-white text-slate-600 hover:bg-slate-100 hover:text-slate-900 border border-slate-200'
                }`}
            >
              <FileText size={15} />
              <span> Lịch Sử Hợp Đồng Phân Khu</span>
              {currentZoneContracts.length > 0 && (
                <span className={`px-2 py-0.5 rounded-full text-[10px] font-bold ${zoneActiveTab === 'CONTRACTS' ? 'bg-indigo-800 text-white' : 'bg-indigo-100 text-indigo-700'
                  }`}>
                  {currentZoneContracts.length}
                </span>
              )}
            </button>

            <button
              type="button"
              onClick={() => setZoneActiveTab('DEPRECIATION')}
              className={`px-4 py-2.5 rounded-xl font-bold text-xs flex items-center gap-2 transition-all cursor-pointer whitespace-nowrap ${zoneActiveTab === 'DEPRECIATION'
                ? 'bg-amber-600 text-white shadow-sm'
                : 'bg-white text-slate-600 hover:bg-slate-100 hover:text-slate-900 border border-slate-200'
                }`}
            >
              <Cpu size={15} />
              <span> Khấu Hao & Tuổi Thọ Thiết Bị</span>
              {criticalDepreciationAlerts.length > 0 && (
                <span className="px-2 py-0.5 rounded-full text-[10px] font-bold bg-rose-500 text-white animate-pulse">
                  {criticalDepreciationAlerts.length} Cảnh báo!
                </span>
              )}
            </button>

            <button
              type="button"
              onClick={() => setZoneActiveTab('CF3')}
              className={`px-4 py-2.5 rounded-xl font-bold text-xs flex items-center gap-2 transition-all cursor-pointer whitespace-nowrap ${zoneActiveTab === 'CF3'
                ? 'bg-emerald-700 text-white shadow-sm'
                : 'bg-white text-slate-600 hover:bg-slate-100 hover:text-slate-900 border border-slate-200'
                }`}
            >
              <Gauge size={15} />
              <span> Điều Khiển & Lập Lịch Tưới</span>
            </button>

            {!isDepositPaidForZone && (
              <button
                type="button"
                onClick={() => setZoneActiveTab('ESTIMATION')}
                className={`px-4 py-2.5 rounded-xl font-bold text-xs flex items-center gap-2 transition-all cursor-pointer whitespace-nowrap ${zoneActiveTab === 'ESTIMATION'
                  ? 'bg-emerald-600 text-white shadow-sm'
                  : 'bg-white text-slate-600 hover:bg-slate-100 hover:text-slate-900 border border-slate-200'
                  }`}
              >
                <Layers size={15} />
                <span> Ước Tính Mạng Tổ Ong</span>
              </button>
            )}
          </div>

          {/* TAB 1: OVERVIEW & TELEMETRY & YIELD & FARMER */}
          {zoneActiveTab === 'OVERVIEW' && (
            <div className="space-y-6">
              {/* Quick Contract & Crop Bar */}
              {activeZoneContract ? (
                <div className={`p-4 rounded-2xl border text-xs flex flex-col sm:flex-row sm:items-center justify-between gap-3 ${activeZoneContract.isPendingAcceptance
                  ? 'bg-sky-50/80 border-sky-200 text-sky-950'
                  : activeZoneContract.daysRemaining < 0
                  ? 'bg-rose-50/80 border-rose-200 text-rose-950'
                  : activeZoneContract.daysRemaining <= 30
                    ? 'bg-amber-50/90 border-amber-300 text-amber-950'
                    : 'bg-emerald-50/80 border-emerald-200 text-emerald-950'
                  }`}>
                  <div className="flex items-center gap-3">
                    <div className={`w-10 h-10 rounded-xl flex items-center justify-center shrink-0 shadow-2xs ${activeZoneContract.isPendingAcceptance ? 'bg-sky-600 text-white' : activeZoneContract.daysRemaining < 0 ? 'bg-rose-600 text-white' : activeZoneContract.daysRemaining <= 30 ? 'bg-amber-500 text-white animate-pulse' : 'bg-emerald-600 text-white'
                      }`}>
                      <FileText size={20} />
                    </div>
                    <div>
                      <div className="flex items-center gap-2 flex-wrap">
                        <span className="font-bold text-slate-900">Hợp đồng phân khu đang áp dụng:</span>
                        <span className="font-mono font-bold text-indigo-700">#{activeZoneContract.contractNumber}</span>
                        <span className={`px-2 py-0.5 rounded text-[10px] font-bold ${activeZoneContract.isPendingAcceptance
                          ? 'bg-sky-200 text-sky-900'
                          : activeZoneContract.daysRemaining < 0
                          ? 'bg-rose-200 text-rose-900'
                          : activeZoneContract.daysRemaining <= 30
                            ? 'bg-amber-200 text-amber-900 animate-pulse'
                            : 'bg-emerald-200 text-emerald-900'
                          }`}>
                          {activeZoneContract.isPendingAcceptance ? 'CHỜ NGHIỆM THU (ĐÃ CỌC)' : activeZoneContract.daysRemaining < 0 ? 'ĐÃ HẾT HẠN' : activeZoneContract.daysRemaining <= 30 ? `SẮP HẾT HẠN (${activeZoneContract.daysRemaining} ngày)` : 'CÒN HIỆU LỰC'}
                        </span>
                      </div>
                      <div className="text-[11px] text-slate-600 mt-0.5">
                        Bên thuê: <strong>{activeZoneContract.lesseeName}</strong> • Cây trồng: <strong className="text-emerald-700">{activeZoneContract.cropType || selectedZone.currentCrop}</strong> • Thời hạn: <span className="font-mono">{activeZoneContract.isPendingAcceptance ? `Tính từ ngày nghiệm thu (${activeZoneContract.warrantyMonths ?? 12} tháng)` : `${activeZoneContract.startDate} ➔ ${activeZoneContract.endDate}`}</span>
                      </div>
                    </div>
                  </div>
                  <div className="flex items-center gap-2 shrink-0">
                    <button
                      type="button"
                      onClick={() => setZoneActiveTab('CONTRACTS')}
                      className="px-3 py-1.5 rounded-lg bg-white border border-slate-300 text-slate-700 hover:bg-slate-50 font-bold text-xs flex items-center gap-1 shadow-2xs cursor-pointer"
                    >
                      <span>Xem Lịch sử HĐ</span>
                      <ArrowUpRight size={13} />
                    </button>
                    {!activeZoneContract.isPendingAcceptance && (
                      <button
                        type="button"
                        onClick={() => {
                          setSelectedContractForRenew(activeZoneContract);
                          setShowRenewContractModal(true);
                        }}
                        className="px-3.5 py-1.5 rounded-lg bg-indigo-600 hover:bg-indigo-700 text-white font-bold text-xs flex items-center gap-1 shadow-2xs cursor-pointer"
                      >
                        <RefreshCw size={13} />
                        <span>Gia hạn ngay</span>
                      </button>
                    )}
                  </div>
                </div>
              ) : (
                <div className="p-3.5 bg-slate-50 border border-slate-200 rounded-2xl flex items-center justify-between text-xs text-slate-600">
                  <div className="flex items-center gap-2">
                    <AlertCircle size={15} className="text-slate-400" />
                    <span>Zone này hiện chưa gắn hợp đồng thuê hoặc hợp đồng IoT.</span>
                  </div>
                  <button
                    type="button"
                    onClick={() => {
                      navigate('/owner/support', {
                        state: {
                          farmId: selectedFarm?.farmId,
                          farmName: selectedFarm?.name,
                          zoneId: selectedZone?.zoneId || (selectedZone as any)?.id,
                          zoneName: selectedZone?.name,
                          createRequest: true,
                        },
                      });
                    }}
                    className="text-emerald-700 font-bold hover:underline flex items-center gap-1"
                    title="Chuyển đến Cổng Dịch vụ để tạo yêu cầu khảo sát và ký hợp đồng"
                  >
                    <Plus size={13} /> Tạo yêu cầu ký HĐ
                  </button>
                </div>
              )}

              {/* GIS Map Location of Zone & Telemetry */}
              <div className="grid grid-cols-1 lg:grid-cols-2 gap-6 text-xs">
                {/* Left Column: GIS Map Location of Zone & Node Telemetry Return Directly Below */}
                <div className="space-y-5">
                  {/* Card 1: GIS Map Location of Zone */}
                  <div className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-3">
                    <div className="flex items-center justify-between">
                      <div>
                        <h4 className="font-bold text-slate-900 flex items-center gap-1.5 text-sm">
                          <MapPin size={16} className="text-[#119653]" /> Vị trí GIS Map của Zone này
                        </h4>
                        <div className="flex items-center gap-1.5 text-[11px] text-slate-500 mt-0.5">
                          <span className="inline-flex items-center gap-1 font-semibold text-emerald-700 bg-emerald-50 px-2 py-0.5 rounded border border-emerald-200">
                          </span>
                          <span>• {currentZonePoints.length > 0 ? `${currentZonePoints.length} tọa độ đỉnh` : 'Chưa có GIS'}</span>
                        </div>
                      </div>
                      <div>
                        {!isEditingZoneGIS ? (
                          <Button
                            size="sm"
                            variant="outline"
                            className="text-xs text-slate-700 border-slate-300 hover:bg-slate-50"
                            onClick={() => {
                              setIsEditingZoneGIS(true);
                              setZoneEditPolygon(currentZonePoints);
                              setZoneEditCenter(currentZoneCenter);
                            }}
                          >
                            <Edit3 size={13} className="mr-1 text-slate-600" /> Sửa GIS
                          </Button>
                        ) : (
                          <div className="flex items-center gap-1.5">
                            <Button
                              size="sm"
                              variant="outline"
                              className="text-xs"
                              onClick={() => setIsEditingZoneGIS(false)}
                              disabled={isSavingZoneGIS}
                            >
                              Hủy
                            </Button>
                            <Button
                              size="sm"
                              className="bg-emerald-600 hover:bg-emerald-700 text-white text-xs"
                              onClick={handleSaveZoneGIS}
                              disabled={isSavingZoneGIS}
                            >
                              <Save size={13} className="mr-1" />
                              {isSavingZoneGIS ? 'Đang lưu...' : 'Lưu GIS vào DB'}
                            </Button>
                          </div>
                        )}
                      </div>
                    </div>

                    <GISLocationPicker
                      level="ZONE"
                      center={isEditingZoneGIS ? zoneEditCenter : currentZoneCenter}
                      onCenterChange={setZoneEditCenter}
                      polygon={isEditingZoneGIS ? zoneEditPolygon : currentZonePoints}
                      onPolygonChange={setZoneEditPolygon}
                      parentFieldPolygon={currentFieldPolygon.length > 0 ? currentFieldPolygon : undefined}
                      deviceMarkers={zoneDeviceMarkers}
                      height="280px"
                      readOnly={!isEditingZoneGIS}
                    />
                  </div>

                  {/* Gateway phục vụ Zone: cấu hình vận hành, không thay đổi gán Node */}
                  <div className={`hidden p-4 rounded-2xl shadow-xs border-2 ${selectedZoneGateway?.mqttConnected ? 'bg-emerald-50/40 border-emerald-200' : 'bg-rose-50/40 border-rose-200'}`}>
                    <div className="flex flex-col lg:flex-row lg:items-center justify-between gap-4">
                      <div className="flex items-center gap-3">
                        <div className={`w-11 h-11 rounded-xl flex items-center justify-center ${selectedZoneGateway?.mqttConnected ? 'bg-emerald-600 text-white' : 'bg-rose-600 text-white'}`}>
                          <Radio size={20} />
                        </div>
                        <div>
                          <div className="flex items-center gap-2 flex-wrap">
                            <h4 className="font-bold text-slate-900 text-sm">Gateway phục vụ Zone</h4>
                            {selectedZoneGateway && <span className={`px-2 py-0.5 rounded-full text-[10px] font-bold ${selectedZoneGateway.mqttConnected ? 'bg-emerald-600 text-white' : 'bg-rose-600 text-white'}`}>
                              {selectedZoneGateway.mqttConnected ? 'ĐANG ONLINE' : 'ĐANG OFFLINE'}
                            </span>}
                          </div>
                          {selectedZoneGateway ? (
                            <div className="text-[11px] text-slate-600 font-mono mt-0.5">
                              Serial: {selectedZoneGateway.gatewaySerial || selectedZoneGateway.serialNumber || '—'} · MAC: {selectedZoneGateway.macAddress || '—'}
                            </div>
                          ) : (
                            <div className="text-[11px] text-slate-500">Chưa có Gateway được gán cho Zone này.</div>
                          )}
                        </div>
                      </div>
                      {selectedZoneGateway && (
                        <div className="flex items-center gap-2">
                          <Button size="sm" variant="outline" className="text-xs" onClick={() => setShowZoneGatewayConfig(true)}>
                            <Settings2 size={13} className="mr-1" /> Cấu hình cơ bản
                          </Button>
                        </div>
                      )}
                    </div>
                    {selectedZoneGateway && (
                      <div className="grid grid-cols-2 sm:grid-cols-3 lg:grid-cols-6 gap-2 mt-4 text-[11px]">
                        <div className="p-2.5 rounded-lg bg-white border border-slate-200"><span className="text-slate-500 block">MQTT</span><strong className={selectedZoneGateway.mqttConnected ? 'text-emerald-700' : 'text-rose-700'}>{selectedZoneGateway.mqttConnected ? 'Online' : 'Offline'}</strong></div>
                        <div className="p-2.5 rounded-lg bg-white border border-slate-200"><span className="text-slate-500 block">Config</span><strong>v{selectedZoneGateway.configVersion || 1}</strong></div>
                        <div className="p-2.5 rounded-lg bg-white border border-slate-200"><span className="text-slate-500 block">Firmware</span><strong>{selectedZoneGateway.firmwareVersion || '—'}</strong></div>
                        <div className="p-2.5 rounded-lg bg-white border border-slate-200"><span className="text-slate-500 block">Node đã gán</span><strong>{selectedZoneGateway.configuredNodeIds?.length ?? selectedZoneGateway.connectedNodes ?? 0}</strong></div>
                        <div className="p-2.5 rounded-lg bg-white border border-slate-200"><span className="text-slate-500 block">Gửi dữ liệu</span><strong>{selectedZoneGateway.telemetryIntervalSec || 60}s</strong></div>
                        <div className="p-2.5 rounded-lg bg-white border border-slate-200"><span className="text-slate-500 block">Last seen</span><strong>{selectedZoneGateway.lastSeenAtUtc ? new Date(selectedZoneGateway.lastSeenAtUtc).toLocaleTimeString('vi-VN') : '—'}</strong></div>
                      </div>
                    )}
                  </div>

                  {/* Card 2: Thông tin Node & Cảm biến Trả về của Zone này (Đặt ngay dưới Vị trí GIS Map của Zone này) */}
                  <div className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-4">
                    <div className="flex items-center justify-between">
                      <h4 className="font-bold text-slate-900 flex items-center gap-1.5 text-sm">
                        <Cpu size={16} className="text-[#119653]" /> Thông tin Node Cảm biến & Vi khí hậu Trả về (Live Telemetry)
                      </h4>
                      <span className="text-[10px] px-2 py-0.5 rounded font-mono font-bold bg-sky-50 text-sky-700 border border-sky-200">
                        {nodes.filter(n => (n.zoneId === selectedZone.zoneId || n.zoneId === (selectedZone as any).id) && n.status === 'ONLINE').length}/{nodes.filter(n => (n.zoneId === selectedZone.zoneId || n.zoneId === (selectedZone as any).id)).length} Node đang chạy
                      </span>
                    </div>

                    <div className="p-3 bg-emerald-50/60 border border-emerald-200 rounded-xl space-y-2">
                      <div className="text-[11px] font-bold text-emerald-900 flex items-center justify-between gap-2">
                        <span>{telemetryIsLive ? 'Telemetry Live của Zone' : 'Số đo cuối cùng của Zone (không phải dữ liệu Live)'}</span>
                        {!telemetryIsLive && displayedZoneMetrics.length > 0 && <span className="text-[10px] text-amber-700">Node Offline</span>}
                      </div>
                      {displayedZoneMetrics.length > 0 ? (
                        <div className="grid grid-cols-2 sm:grid-cols-3 gap-2 text-[11px]">
                          {displayedZoneMetrics.map((m: any) => (
                            <div key={m.parameterCode} className="p-2 bg-white border border-slate-200 rounded-lg flex items-center justify-between">
                              <span className="text-slate-600 text-[10px]">{m.parameterCode}</span>
                              <strong className={`font-mono text-[11px] ${m.isFresh ? 'text-slate-800' : 'text-slate-400'}`}>
                                {Number(m.value).toLocaleString('vi-VN', { maximumFractionDigits: 2 })} {m.unit}
                              </strong>
                            </div>
                          ))}
                        </div>
                      ) : (
                        <div className="text-[11px] text-slate-500">
                          {selectedZoneNodes.length > 0 && !telemetryIsLive
                            ? 'Node đang offline và chưa có số đo cuối cùng để hiển thị.'
                            : 'Chưa có số đo của Zone này (hoặc chưa tải được).'}
                        </div>
                      )}
                    </div>

                    <div className="space-y-3">
                      {nodes.filter(n => (n.zoneId === selectedZone.zoneId || n.zoneId === (selectedZone as any).id)).length === 0 ? (
                        <div className="p-4 bg-slate-50 border border-slate-200 border-dashed rounded-xl text-slate-500 text-center text-xs space-y-2">
                          <Radio size={24} className="mx-auto text-slate-400" />
                          <div className="font-medium text-slate-700">Chưa có cảm biến LoRa gắn trực tiếp vào Zone này.</div>
                          <p className="text-[11px] text-slate-500">
                            Bấm nút <strong>"Gửi yêu cầu lắp đặt thiết bị"</strong> ở trên để phòng Kỹ thuật khảo sát & gắn trạm Node cảm biến vi khí hậu vào Zone.
                          </p>
                        </div>
                      ) : (
                        nodes.filter(n => (n.zoneId === selectedZone.zoneId || n.zoneId === (selectedZone as any).id)).map(node => (
                          <div key={node.nodeId || node.deviceId || node.id} className="p-3.5 bg-slate-50 border border-slate-200 rounded-xl space-y-2.5">
                            <div className="flex items-center justify-between">
                              <div>
                                <div className="font-bold text-slate-900 flex items-center gap-1.5 text-xs">
                                  <Radio size={14} className="text-emerald-600" /> {node.name || node.hardwareAddress || 'Trạm Cảm Biến IoT'}
                                </div>
                                <div className="text-[10px] text-slate-500 font-mono">
                                  Mã: {node.nodeCode || node.hardwareAddress || 'NODE'} • Model: {node.model || node.deviceType || 'LoRa Sensor Node'}
                                </div>
                              </div>
                              <div className="flex items-center gap-1.5">
                                <StatusBadge status={node.status || 'ONLINE'} />
                              </div>
                            </div>

                            {/* Thông tin của chính node (không có số đo riêng từng node trong API) */}
                            <div className="grid grid-cols-2 sm:grid-cols-3 gap-2 pt-1 text-[11px]">
                              <div className="p-2 bg-white border border-slate-200 rounded-lg">
                                <div className="text-slate-500 text-[10px]">Vị trí GPS</div>
                                <strong className="text-slate-800 font-mono text-[11px]">
                                  {node.gpsKnown ? `${Number(node.latitude).toFixed(5)}, ${Number(node.longitude).toFixed(5)}` : 'Chưa có'}
                                </strong>
                              </div>
                              <div className="p-2 bg-white border border-slate-200 rounded-lg">
                                <div className="text-slate-500 text-[10px]">Tín hiệu (RSSI)</div>
                                <strong className="text-slate-800 font-mono text-[11px]">
                                  {typeof node.rssi === 'number' ? `${node.rssi} dBm` : 'Không báo'}
                                </strong>
                              </div>
                              <div className="p-2 bg-white border border-slate-200 rounded-lg">
                                <div className="text-slate-500 text-[10px]">Loại</div>
                                <strong className="text-slate-800 text-[11px]">{(node.deviceType === 'ActuatorNode') ? 'Chấp hành' : 'Cảm biến'}</strong>
                              </div>
                            </div>
                            {Array.isArray(node.liveMetrics) && node.liveMetrics.length > 0 && (
                              <div className="grid grid-cols-2 sm:grid-cols-3 gap-2 pt-1 text-[11px]">
                                {node.liveMetrics.map((metric: any) => (
                                  <div key={metric.parameterCode} className="p-2 bg-white border border-emerald-100 rounded-lg">
                                    <div className="text-slate-500 text-[10px]">{metric.parameterCode}</div>
                                    <strong className="text-slate-800 font-mono text-[11px]">{Number(metric.value).toLocaleString('vi-VN', { maximumFractionDigits: 2 })} {metric.unit}</strong>
                                  </div>
                                ))}
                              </div>
                            )}
                            <div className="flex flex-wrap gap-2 pt-1 text-[11px] text-slate-600">
                              {Array.isArray(node.sensors) && node.sensors.length > 0 && (
                                <span className="px-2 py-1 bg-white border border-slate-200 rounded-lg">
                                  Cảm biến: {node.sensors.map((s: any) => (typeof s === 'string' ? s : (s.sensorType || s.name || s.label))).filter(Boolean).join(', ')}
                                </span>
                              )}
                              {Array.isArray(node.actuators) && node.actuators.length > 0 && (
                                <span className="px-2 py-1 bg-white border border-slate-200 rounded-lg">
                                  Chấp hành: {node.actuators.map((a: any) => (typeof a === 'string' ? a : (a.actuatorType || a.name))).filter(Boolean).join(', ')}
                                </span>
                              )}
                            </div>
                          </div>
                        ))
                      )}
                    </div>
                  </div>
                </div>

                {/* Right Column: Crop Stage, Yield Tracking, and Employee Assignment */}
                <div className="space-y-5">
                  {/* Gateway is kept beside Zone information so Live Telemetry remains visible in the left column. */}
                  <div className={`p-4 rounded-2xl shadow-xs border-2 ${selectedZoneGateway?.mqttConnected ? 'bg-emerald-50/40 border-emerald-200' : 'bg-rose-50/40 border-rose-200'}`}>
                    <div className="flex items-center justify-between gap-3">
                      <div className="flex items-center gap-2.5 min-w-0">
                        <div className={`w-10 h-10 rounded-xl flex items-center justify-center text-white shrink-0 ${selectedZoneGateway?.mqttConnected ? 'bg-emerald-600' : 'bg-rose-600'}`}><Radio size={18} /></div>
                        <div className="min-w-0">
                          <div className="flex items-center gap-2 flex-wrap"><h4 className="font-bold text-slate-900 text-sm">Gateway phục vụ Zone</h4>{selectedZoneGateway && <span className={`px-2 py-0.5 rounded-full text-[10px] font-bold text-white ${selectedZoneGateway.mqttConnected ? 'bg-emerald-600' : 'bg-rose-600'}`}>{selectedZoneGateway.mqttConnected ? 'ONLINE' : 'OFFLINE'}</span>}</div>
                          <div className="text-[10px] text-slate-600 font-mono truncate">{selectedZoneGateway ? `${selectedZoneGateway.gatewaySerial || 'Gateway'} · ${selectedZoneGateway.macAddress || '—'}` : 'Chưa có Gateway gán cho Zone'}</div>
                        </div>
                      </div>
                      {selectedZoneGateway && <Button size="sm" variant="outline" className="text-[11px] shrink-0" onClick={() => setShowZoneGatewayConfig(true)}><Settings2 size={12} className="mr-1" />Cấu hình</Button>}
                    </div>
                    {selectedZoneGateway && <div className="grid grid-cols-2 gap-2 mt-3 text-[10px]">
                      <div className="p-2 bg-white rounded-lg border border-slate-200"><span className="text-slate-500 block">Config</span><strong>v{selectedZoneGateway.configVersion || 1}</strong></div>
                      <div className="p-2 bg-white rounded-lg border border-slate-200"><span className="text-slate-500 block">Firmware</span><strong>{selectedZoneGateway.firmwareVersion || '—'}</strong></div>
                      <div className="p-2 bg-white rounded-lg border border-slate-200"><span className="text-slate-500 block">Node đã gán</span><strong>{selectedZoneGateway.configuredNodeIds?.length ?? selectedZoneGateway.connectedNodes ?? 0}</strong></div>
                      <div className="p-2 bg-white rounded-lg border border-slate-200"><span className="text-slate-500 block">Last seen</span><strong>{selectedZoneGateway.lastSeenAtUtc ? new Date(selectedZoneGateway.lastSeenAtUtc).toLocaleTimeString('vi-VN') : '—'}</strong></div>
                    </div>}
                  </div>

                  {/* Crop Info Card */}
                  <div className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-3">
                    <div className="flex items-center justify-between">
                      <h4 className="font-bold text-slate-900 flex items-center gap-1.5 text-sm">
                        <Sprout size={16} className="text-[#119653]" /> Cây trồng & Giai đoạn Sinh trưởng
                      </h4>
                      <div className="flex items-center gap-2">
                        <span className="text-[10px] px-2.5 py-0.5 rounded-full font-mono font-bold bg-emerald-100 text-emerald-800 border border-emerald-300">
                          {zoneStageLabel(selectedZone)}
                        </span>
                        {(!selectedZone.seasonStatus || selectedZone.seasonStatus === 'None' || selectedZone.seasonStatus === 'PlannedOnly') && (
                          <button type="button" onClick={() => navigate(`/owner/planting-seasons?zoneId=${selectedZone.zoneId}`)} className="text-xs font-semibold text-emerald-700 hover:text-emerald-900">
                            + Tạo vụ mùa
                          </button>
                        )}
                      </div>
                    </div>

                    <div className="p-3.5 bg-emerald-50/70 border border-emerald-200 rounded-xl space-y-2">
                      <div className="flex justify-between items-center text-slate-700 text-xs">
                        <span className="font-medium text-slate-600">Giống cây:</span>
                        <strong className="text-emerald-900 font-bold text-sm">
                          {zoneCropLabel(selectedZone)}
                        </strong>
                      </div>
                      <div className="flex justify-between items-center text-slate-700 text-xs">
                        <span className="font-medium text-slate-600">Giai đoạn:</span>
                        <strong className="text-sky-800 font-bold text-xs bg-sky-50 px-2 py-0.5 rounded border border-sky-200">
                          {zoneStageLabel(selectedZone)}
                        </strong>
                      </div>
                    </div>
                  </div>

                  {/* Hồ sơ sinh trưởng của cây trong Zone: chọn profile hệ thống hoặc sao chép để chỉnh */}
                  <div className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-3">
                    <h4 className="font-bold text-slate-900 text-sm">Hồ sơ sinh trưởng của Zone</h4>
                    {selectedZone.cropId
                      ? <GrowthProfilesManager cropId={selectedZone.cropId} compact zoneName={selectedZone.name} seasonName={selectedZone.seasonName} cropName={selectedZone.cropName} />
                      : <p className="text-xs text-slate-600">Zone chưa gán cây. Tạo vụ mùa để gán cây, rồi chọn hoặc chỉnh hồ sơ sinh trưởng tại đây.</p>}
                  </div>

                  {/* Thẻ Sản lượng Canh tác & Thu hoạch (Crop Yield Tracking) - Chỉ hiện khi đến giai đoạn thu hoạch hoặc đã thu hoạch */}
                  {isHarvestStage(selectedZone.currentStage, zoneYieldMap[selectedZone.zoneId]?.status) && (
                    <div className="p-5 bg-gradient-to-br from-[#119653] via-[#0f874a] to-[#0b6f3c] border border-emerald-400/30 rounded-2xl shadow-md text-white space-y-4">
                      <div className="flex items-center justify-between">
                        <div className="flex items-center gap-2">
                          <div className="p-2 rounded-xl bg-white/20 text-white border border-white/30">
                            <Scale size={18} />
                          </div>
                          <div>
                            <h4 className="font-bold text-white text-sm">Sản lượng Canh tác & Thu hoạch</h4>
                            <p className="text-[11px] text-emerald-100">Theo dõi và ghi nhận sản lượng nông sản cho Zone này</p>
                          </div>
                        </div>
                        <span className="text-[10px] px-2.5 py-1 rounded-full bg-white/20 text-white font-bold border border-white/30 uppercase tracking-wider font-mono">
                          {zoneYieldMap[selectedZone.zoneId]?.status === 'Completed' ? 'Đã thu hoạch' : zoneYieldMap[selectedZone.zoneId]?.status === 'Planned' ? 'Vụ dự kiến' : 'Vụ đang canh tác'}
                        </span>
                      </div>

                      {/* Metrics Grid */}
                      <div className="grid grid-cols-2 gap-3 pt-1">
                        <div className="p-3 bg-white/15 border border-white/25 rounded-xl space-y-0.5">
                          <div className="text-[11px] text-emerald-100 font-medium">Sản lượng thực tế:</div>
                          {zoneYieldMap[selectedZone.zoneId]?.actualYieldKg != null ? (
                            <>
                              <div className="text-xl font-black text-white font-mono">
                                {zoneYieldMap[selectedZone.zoneId]!.actualYieldKg!.toLocaleString()} <span className="text-xs font-normal text-emerald-100">kg</span>
                              </div>
                              <div className="text-[10px] text-emerald-100">
                                ≈ {(zoneYieldMap[selectedZone.zoneId]!.actualYieldKg! / 1000).toFixed(2)} tấn
                              </div>
                            </>
                          ) : (
                            <div className="text-sm font-bold text-white">Chưa ghi nhận</div>
                          )}
                        </div>

                        <div className="p-3 bg-white/15 border border-white/25 rounded-xl space-y-0.5">
                          <div className="text-[11px] text-emerald-100 font-medium">Năng suất bình quân:</div>
                          <div className="text-xl font-black text-white font-mono">
                            {selectedZone.areaM2 && zoneYieldMap[selectedZone.zoneId]?.actualYieldKg != null ? ((zoneYieldMap[selectedZone.zoneId]!.actualYieldKg! / Number(selectedZone.areaM2)).toFixed(2)) : '—'} <span className="text-xs font-normal text-emerald-100">kg/m²</span>
                          </div>
                          <div className="text-[10px] text-emerald-100">
                            Trên diện tích {Number(selectedZone.areaM2).toLocaleString()} m²
                          </div>
                        </div>
                      </div>

                      {/* Quality & harvest date */}
                      <div className="p-2.5 bg-black/15 rounded-xl border border-white/20 text-[11px] space-y-1 text-emerald-50">
                        <div className="flex justify-between">
                          <span className="text-emerald-100">Phân loại chất lượng:</span>
                          <span className="font-semibold text-white">{zoneYieldMap[selectedZone.zoneId]?.qualityGrade || 'Chưa phân loại'}</span>
                        </div>
                        <div className="flex justify-between">
                          <span className="text-emerald-100">Ngày ghi nhận:</span>
                          <span className="font-mono text-emerald-50">{zoneYieldMap[selectedZone.zoneId]?.harvestDate || '—'}</span>
                        </div>
                        {zoneYieldMap[selectedZone.zoneId]?.notes && (
                          <div className="text-[10px] text-emerald-100 pt-1 border-t border-white/10">
                            Ghi chú: {zoneYieldMap[selectedZone.zoneId]?.notes}
                          </div>
                        )}
                      </div>

                      <button
                        type="button"
                        onClick={handleOpenYieldModal}
                        className="w-full py-2.5 px-4 rounded-xl bg-white text-[#119653] hover:bg-emerald-50 font-bold text-xs flex items-center justify-center gap-2 shadow-sm border border-white/40 transition-all cursor-pointer"
                      >
                        <Plus size={15} />
                        Nhập / Cập nhật Sản lượng Thu hoạch (kg)
                      </button>
                    </div>
                  )}

                  {/* Thẻ Nhân viên Phân công phụ trách Zone */}
                  <div className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-3">
                    <div className="flex items-center justify-between">
                      <div className="font-semibold text-slate-800 flex items-center gap-1.5">
                        <UserCheck size={16} className="text-[#119653]" /> Nhân viên phân công phụ trách Zone:
                      </div>
                      <span className="text-[10px] px-2 py-0.5 rounded bg-emerald-100 text-emerald-900 font-bold border border-emerald-200">
                        Phân công trực tiếp
                      </span>
                    </div>

                    {assignNotification && (
                      <div className={`p-2.5 rounded-xl text-xs font-semibold flex items-center gap-2 ${assignNotification.type === 'success' ? 'bg-emerald-50 border border-emerald-300 text-emerald-900' : 'bg-rose-50 border border-rose-300 text-rose-900'
                        }`}>
                        <CheckCircle2 size={14} className={assignNotification.type === 'success' ? 'text-emerald-600' : 'text-rose-600'} />
                        <span>{assignNotification.message}</span>
                      </div>
                    )}

                    <div className="space-y-2">
                      {(() => {
                        const assignedIds = assignedEmployeeIdMap[selectedZone.zoneId] ?? [];
                        // Chỉ liệt kê nhân công thuộc đúng Farm của Zone này (API từ chối Zone ngoài Farm của Farmer).
                        const farmFarmers = employees.filter(emp => (emp.assignedFarms ?? []).includes(selectedZone.farmId));
                        const assignable = farmFarmers.filter(emp => !assignedIds.includes(emp.employeeId || emp.userId));
                        const assignedFarmers = employees.filter(emp => assignedIds.includes(emp.employeeId || emp.userId));
                        return (
                          <>
                            <select
                              className="w-full bg-white border border-slate-300 rounded-xl p-2.5 text-xs text-slate-900 font-medium focus:outline-none focus:border-[#119653] shadow-xs cursor-pointer disabled:opacity-50"
                              value=""
                              onChange={e => handleSetZoneFarmer(selectedZone.zoneId, e.target.value, true)}
                              disabled={isAssigningEmployee || assignable.length === 0}
                            >
                              <option value="">
                                {assignable.length === 0 && farmFarmers.length > 0 ? '-- Mọi nhân công của Farm đã được giao Zone này --' : '-- Thêm nhân viên phụ trách --'}
                              </option>
                              {assignable.map(emp => (
                                <option key={emp.employeeId || emp.userId} value={emp.employeeId || emp.userId}>
                                  👤 {emp.fullName} ({emp.position || emp.role}){emp.phone ? ` - ${emp.phone}` : ''}
                                </option>
                              ))}
                            </select>
                            {farmFarmers.length === 0 && (
                              <p className="text-[11px] text-amber-700">Farm này chưa có nhân công. Hãy mời Farmer vào Farm (Farmer chấp nhận lời mời) rồi quay lại phân công.</p>
                            )}

                            {assignedFarmers.length > 0 ? assignedFarmers.map(assignedEmp => {
                              const empId = assignedEmp.employeeId || assignedEmp.userId;
                              const canControl = (assignedEmp.zoneAccess ?? []).some((a: any) => a.zoneId === selectedZone.zoneId && a.canControl);
                              return (
                                <div key={empId} className="p-3.5 bg-emerald-50/70 border border-emerald-200 rounded-xl flex items-start justify-between gap-3 animate-in fade-in">
                                  <div className="flex items-center gap-3">
                                    <div className="w-10 h-10 rounded-full bg-[#119653] text-white flex items-center justify-center font-bold text-xs shadow-xs shrink-0 border border-emerald-400">
                                      {(assignedEmp.fullName || '?').split(' ').map((n: string) => n[0]).join('').slice(0, 2)}
                                    </div>
                                    <div>
                                      <div className="font-bold text-slate-900 text-xs flex items-center gap-1.5 flex-wrap">
                                        {assignedEmp.fullName}
                                        <span className="px-1.5 py-0.5 text-[10px] bg-emerald-200 text-emerald-900 rounded font-bold">Đang phụ trách</span>
                                        <span className={`px-1.5 py-0.5 text-[10px] rounded font-bold ${canControl ? 'bg-sky-100 text-sky-900' : 'bg-slate-200 text-slate-700'}`}>
                                          {canControl ? 'Được điều khiển thiết bị' : 'Chỉ xem'}
                                        </span>
                                      </div>
                                      <div className="text-[11px] text-slate-600 mt-0.5">
                                        Chức vụ: <strong>{assignedEmp.position || 'Nông dân'}</strong>{assignedEmp.phone ? <> • SĐT: <strong>{assignedEmp.phone}</strong></> : null}
                                      </div>
                                      <div className="text-[10px] text-slate-500 mt-0.5">Email: {assignedEmp.email}</div>
                                    </div>
                                  </div>
                                  <button
                                    type="button"
                                    onClick={() => handleSetZoneFarmer(selectedZone.zoneId, empId, false)}
                                    disabled={isAssigningEmployee}
                                    className="text-[10px] text-rose-600 hover:text-rose-800 font-bold hover:underline shrink-0 flex items-center gap-1 bg-white px-2 py-1 rounded border border-rose-200 shadow-2xs cursor-pointer"
                                    title="Bỏ phân công nhân viên này khỏi Zone"
                                  >
                                    <UserX size={12} /> Bỏ phân công
                                  </button>
                                </div>
                              );
                            }) : (
                              <div className="p-3.5 bg-slate-50 border border-slate-200 border-dashed rounded-xl flex items-center gap-3 text-slate-600 animate-in fade-in">
                                <div className="w-9 h-9 rounded-full bg-slate-200 text-slate-500 flex items-center justify-center shrink-0 border border-slate-300">
                                  <UserX size={18} />
                                </div>
                                <div>
                                  <div className="font-bold text-slate-700 text-xs flex items-center gap-1.5">
                                    Trạng thái: <span className="px-2 py-0.5 bg-amber-100 text-amber-900 rounded text-[10px] font-bold border border-amber-200">Trống</span>
                                  </div>
                                  <div className="text-[11px] text-slate-500 mt-0.5">
                                    Chưa phân công nhân viên cho Zone này. Chọn nhân viên ở trên để giao; quyền điều khiển thiết bị cấp ở trang Quản lý nhân công.
                                  </div>
                                </div>
                              </div>
                            )}
                          </>
                        );
                      })()}
                    </div>
                  </div>
                </div>
              </div>
            </div>
          )}

          {/* TAB 2: CONTRACT HISTORY & RENEWALS (FEEDBACK REQUIREMENTS A.2, B.3, B.5, B.6) */}
          {zoneActiveTab === 'CONTRACTS' && (
            <div className="space-y-6 text-xs animate-in fade-in duration-200">
              {/* Header Bar */}
              <div className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs flex flex-col md:flex-row md:items-center justify-between gap-4">
                <div className="flex items-center gap-3">
                  <div className="w-12 h-12 rounded-xl bg-indigo-50 border border-indigo-200 text-indigo-700 flex items-center justify-center shrink-0">
                    <FileText size={24} />
                  </div>
                  <div>
                    <h3 className="text-base font-bold text-slate-900 flex items-center gap-2">
                      Quản Lý & Lịch Sử Hợp Đồng Phân Khu "{selectedZone.name}"
                    </h3>
                    <p className="text-xs text-slate-500 mt-0.5">
                      Theo dõi hợp đồng đang áp dụng, tính toán tài chính tự động (VAT, Chiết khấu, Tạm ứng) và bảo toàn lịch sử tất cả hợp đồng cũ.
                    </p>
                  </div>
                </div>

                <div className="flex items-center gap-2 flex-wrap">
                  <Button
                    size="sm"
                    onClick={() => {
                      navigate('/owner/support', {
                        state: {
                          farmId: selectedFarm?.farmId,
                          farmName: selectedFarm?.name,
                          zoneId: selectedZone?.zoneId || (selectedZone as any)?.id,
                          zoneName: selectedZone?.name,
                          createRequest: true,
                        },
                      });
                    }}
                    className="bg-indigo-600 hover:bg-indigo-700 text-white font-bold shadow-xs cursor-pointer"
                    title="Hợp đồng được tạo tập trung qua Cổng Dịch vụ & Hợp đồng (Owner Portal)"
                  >
                    <Plus size={14} className="mr-1" /> Tạo Yêu Cầu Ký HĐ Mới
                  </Button>
                </div>
              </div>

              {/* 1. ACTIVE CONTRACT CARD */}
              <div className="space-y-3">
                <div className="flex items-center justify-between">
                  <h4 className="font-bold text-slate-900 text-sm flex items-center gap-2">
                    <CheckCircle2 size={16} className="text-emerald-600" />
                    Hợp Đồng Đang Áp Dụng Cho Zone
                  </h4>
                  {activeZoneContract && (
                    <span className="text-[11px] text-slate-500">
                      Mã tham chiếu: <strong className="font-mono text-indigo-700">{activeZoneContract.contractNumber}</strong>
                    </span>
                  )}
                </div>

                {activeZoneContract ? (
                  <div className="p-6 bg-white border-2 border-indigo-200/80 rounded-2xl shadow-sm space-y-5">
                    {/* Top Status Bar */}
                    <div className="flex flex-col sm:flex-row sm:items-center justify-between gap-3 pb-4 border-b border-slate-100">
                      <div>
                        <div className="flex items-center gap-2">
                          <span className="font-mono font-bold text-base text-indigo-950">
                            #{activeZoneContract.contractNumber}
                          </span>
                          {activeZoneContract.signedAtUtc && (
                            <span className="px-2 py-0.5 rounded-full text-[10px] font-bold bg-emerald-50 text-emerald-800 border border-emerald-300 flex items-center gap-1">
                              <CheckCircle2 size={12} className="text-emerald-600" />
                              ĐÃ KÝ: {new Date(activeZoneContract.signedAtUtc).toLocaleDateString('vi-VN')}
                            </span>
                          )}
                          <span className={`px-2.5 py-0.5 rounded-full text-[11px] font-bold ${activeZoneContract.isPendingAcceptance
                            ? 'bg-sky-100 text-sky-800 border border-sky-300'
                            : activeZoneContract.daysRemaining < 0
                            ? 'bg-rose-100 text-rose-800 border border-rose-300'
                            : activeZoneContract.daysRemaining <= 30
                              ? 'bg-amber-100 text-amber-900 border border-amber-300 animate-pulse'
                              : 'bg-emerald-100 text-emerald-800 border border-emerald-300'
                            }`}>
                            {activeZoneContract.isPendingAcceptance
                              ? 'CHỜ NGHIỆM THU (ĐÃ CỌC)'
                              : activeZoneContract.daysRemaining < 0
                              ? 'HẾT HẠN'
                              : activeZoneContract.daysRemaining <= 30
                                ? `SẮP HẾT HẠN (${activeZoneContract.daysRemaining} ngày)`
                                : 'ĐANG HOẠT ĐỘNG'}
                          </span>
                        </div>
                        <h4 className="text-sm font-bold text-slate-800 mt-1">
                          {activeZoneContract.title || 'Hợp đồng Giải pháp IoT & Phân khu Nông nghiệp'}
                        </h4>
                      </div>

                      {/* Action Buttons */}
                      <div className="flex items-center gap-2 flex-wrap">
                        {!activeZoneContract.isPendingAcceptance && (
                          <button
                            type="button"
                            onClick={() => {
                              setSelectedContractForRenew(activeZoneContract);
                              setShowRenewContractModal(true);
                            }}
                            className="px-3.5 py-2 rounded-xl bg-indigo-600 hover:bg-indigo-700 text-white font-bold text-xs flex items-center gap-1.5 shadow-sm transition-all cursor-pointer"
                          >
                            <RefreshCw size={14} />
                            <span>Gia Hạn Hợp Đồng</span>
                          </button>
                        )}

                        <button
                          type="button"
                          onClick={() => {
                            navigate('/owner/support', {
                              state: {
                                farmId: selectedFarm?.farmId,
                                farmName: selectedFarm?.name,
                                zoneId: selectedZone?.zoneId || (selectedZone as any)?.id,
                                zoneName: selectedZone?.name,
                                createRequest: true,
                              },
                            });
                          }}
                          className="px-3.5 py-2 rounded-xl bg-purple-50 hover:bg-purple-100 text-purple-800 border border-purple-200 font-bold text-xs flex items-center gap-1.5 shadow-2xs transition-all cursor-pointer"
                          title="Chuyển đến Cổng Dịch vụ để tạo yêu cầu khảo sát, báo giá và ký hợp đồng mở rộng thiết bị"
                        >
                          <PlusCircle size={14} className="text-purple-600" />
                          <span>Yêu Cầu Mở Rộng HĐ Mới</span>
                        </button>

                        <button
                          type="button"
                          onClick={() => {
                            setSelectedContractForDetail(activeZoneContract);
                            setShowContractDetailModal(true);
                          }}
                          className="px-3 py-2 rounded-xl bg-slate-100 hover:bg-slate-200 text-slate-700 font-bold text-xs flex items-center gap-1 shadow-2xs transition-all cursor-pointer"
                        >
                          <FileText size={14} />
                          <span>Chi Tiết Đầy Đủ</span>
                        </button>
                      </div>
                    </div>

                    {/* Metadata Grid */}
                    <div className="grid grid-cols-1 md:grid-cols-3 gap-4">
                      <div className="p-3.5 bg-slate-50 border border-slate-200 rounded-xl space-y-1.5">
                        <div className="text-slate-500 font-medium flex items-center gap-1.5">
                          <User size={13} className="text-slate-400" /> Bên Thuê / Khách Hàng:
                        </div>
                        <div className="font-bold text-slate-900 text-sm">{activeZoneContract.lesseeName}</div>
                        <div className="text-[11px] text-slate-600">SĐT: <span className="font-mono font-medium">{activeZoneContract.lesseePhone}</span></div>
                        <div className="text-[10px] text-slate-500 truncate">Đ/c: {activeZoneContract.lesseeAddress || 'Lâm Đồng'}</div>
                      </div>

                      <div className="p-3.5 bg-slate-50 border border-slate-200 rounded-xl space-y-1.5">
                        <div className="text-slate-500 font-medium flex items-center gap-1.5">
                          <Calendar size={13} className="text-slate-400" /> Thời Gian & Bảo Hành:
                        </div>
                        <div className="font-mono font-bold text-slate-900">
                          {activeZoneContract.isPendingAcceptance
                            ? 'Chờ nghiệm thu bàn giao'
                            : `${activeZoneContract.startDate} ➔ ${activeZoneContract.endDate}`}
                        </div>
                        <div className="text-[11px] text-slate-600">
                          Thời hạn & bảo hành: <strong>{activeZoneContract.warrantyMonths ?? activeZoneContract.durationMonths ?? 12} tháng</strong>
                        </div>
                        <div className={`text-[11px] font-bold ${activeZoneContract.isPendingAcceptance
                          ? 'text-sky-700'
                          : activeZoneContract.daysRemaining < 0
                          ? 'text-rose-600'
                          : activeZoneContract.daysRemaining <= 30
                            ? 'text-amber-600'
                            : 'text-emerald-700'
                          }`}>
                          {activeZoneContract.isPendingAcceptance
                            ? 'Mốc hiệu lực & bảo hành bắt đầu từ ngày nghiệm thu'
                            : activeZoneContract.daysRemaining < 0
                            ? `Đã hết hạn ${Math.abs(activeZoneContract.daysRemaining)} ngày trước`
                            : `Còn ${activeZoneContract.daysRemaining} ngày hiệu lực`}
                        </div>
                      </div>

                      <div className="p-3.5 bg-slate-50 border border-slate-200 rounded-xl space-y-1.5">
                        <div className="text-slate-500 font-medium flex items-center gap-1.5">
                          <Sprout size={13} className="text-slate-400" /> Cây Trồng & Phân Khu:
                        </div>
                        <div className="font-bold text-emerald-800 text-sm">
                          {activeZoneContract.cropType || selectedZone.currentCrop || 'Rau màu'}
                        </div>
                        <div className="text-[11px] text-slate-600">
                          Diện tích Zone: <strong>{selectedZone.areaM2} m²</strong>
                        </div>
                        <div className="text-[11px] text-slate-500">
                          Trang trại: <strong>{selectedFarm?.name}</strong>
                        </div>
                      </div>
                    </div>

                    {/* Financial Formula Breakdown (Strict Calculation - Requirement B.6) */}
                    <div className="p-4 bg-gradient-to-br from-slate-50 to-indigo-50/40 border border-indigo-100 rounded-2xl space-y-3">
                      <div className="flex items-center justify-between">
                        <span className="font-bold text-slate-900 flex items-center gap-1.5 text-xs">
                          <DollarSign size={15} className="text-indigo-600" />
                          Bảng Tính Giá Trị Hợp Đồng & Thanh Toán (Công Thức Tự Động)
                        </span>
                        <span className="text-[10px] text-indigo-700 bg-indigo-100/80 px-2 py-0.5 rounded font-mono font-semibold">
                          {(activeZoneContract.vatPercent ?? activeZoneContract.vatRatePercent ?? 0) > 0
                            ? `VAT ${activeZoneContract.vatPercent ?? activeZoneContract.vatRatePercent}% & Tạm ứng ${depLabel}`
                            : `Tạm ứng ${depLabel}`}
                        </span>
                      </div>

                      <div className="grid grid-cols-2 sm:grid-cols-3 lg:grid-cols-6 gap-2 text-center">
                        <div className="p-2.5 bg-white border border-slate-200 rounded-xl">
                          <div className="text-[10px] text-slate-500">Giá gốc trước CK</div>
                          <div className="font-bold text-slate-800 text-xs mt-0.5 font-mono">
                            {(activeZoneContract.subtotalVnd || 0).toLocaleString()} đ
                          </div>
                        </div>

                        <div className="p-2.5 bg-white border border-slate-200 rounded-xl">
                          <div className="text-[10px] text-purple-700">Chiết khấu ({activeZoneContract.discountPercent || 0}%)</div>
                          <div className="font-bold text-purple-700 text-xs mt-0.5 font-mono">
                            -{(activeZoneContract.discountVnd || 0).toLocaleString()} đ
                          </div>
                        </div>

                        <div className="p-2.5 bg-white border border-slate-200 rounded-xl">
                          <div className="text-[10px] text-slate-500">Sau chiết khấu</div>
                          <div className="font-bold text-slate-800 text-xs mt-0.5 font-mono">
                            {Math.max(0, (activeZoneContract.subtotalVnd || 0) - (activeZoneContract.discountVnd || 0)).toLocaleString()} đ
                          </div>
                        </div>

                        <div className="p-2.5 bg-white border border-slate-200 rounded-xl">
                          <div className="text-[10px] text-slate-500">Thuế VAT ({activeZoneContract.vatPercent ?? activeZoneContract.vatRatePercent ?? 0}%)</div>
                          <div className="font-bold text-slate-800 text-xs mt-0.5 font-mono">
                            +{(activeZoneContract.vatAmountVnd || 0).toLocaleString()} đ
                          </div>
                        </div>

                        <div className="p-2.5 bg-indigo-50 border border-indigo-200 rounded-xl">
                          <div className="text-[10px] text-indigo-900 font-bold">Tổng thanh toán</div>
                          <div className="font-black text-indigo-900 text-xs mt-0.5 font-mono">
                            {(activeZoneContract.totalContractValueVnd || 0).toLocaleString()} đ
                          </div>
                        </div>

                        <div className="p-2.5 bg-emerald-50 border border-emerald-200 rounded-xl">
                          <div className="text-[10px] text-emerald-900 font-bold">Tạm ứng ({depLabel})</div>
                          <div className="font-bold text-emerald-900 text-xs mt-0.5 font-mono">
                            {(activeZoneContract.depositVnd || 0).toLocaleString()} đ
                          </div>
                        </div>
                      </div>
                    </div>

                    {/* Covered Equipment List (Requirement B.5) */}
                    <div className="p-3.5 bg-slate-50 border border-slate-200 rounded-xl space-y-1.5">
                      <div className="font-bold text-slate-800 flex items-center justify-between">
                        <span className="flex items-center gap-1.5">
                          <Cpu size={14} className="text-indigo-600" />
                          Gói Thiết Bị & Cấu Hình Phần Cứng Đi Kèm Hợp Đồng:
                        </span>
                        <span className="text-[10px] text-slate-500 font-normal">
                          (Gia hạn: giữ nguyên thiết bị | Tái ký: cho phép thay đổi cấu hình)
                        </span>
                      </div>
                      <div className="text-[11px] text-slate-700 font-medium">
                        {activeZoneContract.equipment && activeZoneContract.equipment.length > 0
                          ? activeZoneContract.equipment.map(e => `${e.quantity}x ${e.name}`).join(', ')
                          : (activeZoneContract.hardwareIncluded || 'Hợp đồng này chưa ghi nhận danh mục thiết bị.')}
                      </div>
                    </div>

                    {/* Renewal History Timeline inside active contract */}
                    {activeZoneContract.renewals && activeZoneContract.renewals.length > 0 && (
                      <div className="p-4 bg-indigo-50/50 border border-indigo-200 rounded-2xl space-y-2">
                        <div className="font-bold text-indigo-950 flex items-center gap-1.5 text-xs">
                          <History size={14} className="text-indigo-700" />
                          Lịch Sử Các Lần Đã Gia Hạn ({activeZoneContract.renewals.length} lần gia hạn trước đó):
                        </div>
                        <div className="space-y-1.5">
                          {activeZoneContract.renewals.map(rn => (
                            <div key={rn.id} className="p-2.5 bg-white border border-indigo-100 rounded-xl flex items-center justify-between text-xs">
                              <div>
                                <span className="font-bold text-slate-900">Gia hạn thêm {rn.extendedMonths} tháng</span>
                                <span className="text-slate-500 ml-2">(Ngày gia hạn: {rn.renewalDate?.split('T')[0]})</span>
                                <div className="text-[11px] text-slate-600">Thời hạn mới đến: <strong className="font-mono text-indigo-800">{rn.newEndDate}</strong> • Chiết khấu áp dụng: {rn.discountPercent}%</div>
                              </div>
                              <div className="text-right">
                                <span className="font-bold text-indigo-900 font-mono">{(rn.newContractValueVnd || 0).toLocaleString()} đ</span>
                                <div className="text-[10px] text-slate-500">{rn.notes || 'Gia hạn hệ thống định kỳ'}</div>
                              </div>
                            </div>
                          ))}
                        </div>
                      </div>
                    )}
                  </div>
                ) : (
                  <div className="p-8 bg-white border border-dashed border-slate-300 rounded-2xl text-center space-y-3">
                    <FileText size={36} className="mx-auto text-slate-300" />
                    <div>
                      <h4 className="font-bold text-slate-800 text-sm">Chưa có hợp đồng nào được ký thành công cho Zone này</h4>
                      <p className="text-xs text-slate-500 mt-1 max-w-md mx-auto">
                        Hợp đồng phân khu chỉ hiển thị sau khi đã ký kết thành công và hoàn tất cọc {depLabel} tại Cổng Dịch vụ & Hợp đồng (Owner Portal). Hãy vào Cổng Dịch vụ để kiểm tra báo giá và ký hợp đồng.
                      </p>
                    </div>
                    <Button
                      size="sm"
                      onClick={() => {
                        navigate('/owner/support', {
                          state: {
                            farmId: selectedFarm?.farmId,
                            farmName: selectedFarm?.name,
                            zoneId: selectedZone?.zoneId || (selectedZone as any)?.id,
                            zoneName: selectedZone?.name,
                            createRequest: true,
                          },
                        });
                      }}
                      className="bg-emerald-600 hover:bg-emerald-700 text-white font-bold shadow-xs cursor-pointer"
                    >
                      <Plus size={14} className="mr-1.5" /> Chuyển Đến Cổng Dịch Vụ Để Tạo Yêu Cầu Ký HĐ
                    </Button>
                  </div>
                )}
              </div>

              {/* 2. HISTORICAL / EXPIRED CONTRACTS (FEEDBACK REQUIREMENT A.2 & 1.6) */}
              <div className="space-y-3 pt-2">
                <div className="flex items-center justify-between">
                  <div>
                    <h4 className="font-bold text-slate-900 text-sm flex items-center gap-2">
                      <History size={16} className="text-indigo-600" />
                      Lịch Sử Các Hợp Đồng Cũ & Đã Hết Hạn Của Zone
                    </h4>
                    <p className="text-[11px] text-slate-500 mt-0.5">
                      Hệ thống tự động lưu trữ, không xóa hợp đồng cũ nhằm phục vụ kế toán, đối soát tài chính và kiểm toán tài sản.
                    </p>
                  </div>
                  <span className="px-2.5 py-1 bg-slate-100 text-slate-700 font-bold rounded-lg text-xs border border-slate-200 font-mono">
                    {historicalZoneContracts.length} hợp đồng cũ
                  </span>
                </div>

                {historicalZoneContracts.length === 0 ? (
                  <div className="p-6 bg-slate-50 border border-slate-200 rounded-2xl text-center text-slate-500 text-xs">
                    Chưa có hợp đồng cũ nào trong lịch sử Zone này. Tất cả hợp đồng sau khi hết hạn hoặc thay thế sẽ được tự động bảo toàn tại đây.
                  </div>
                ) : (
                  <div className="bg-white border border-slate-200 rounded-2xl overflow-hidden shadow-xs">
                    <table className="w-full text-left border-collapse text-xs">
                      <thead>
                        <tr className="bg-slate-50 text-slate-600 border-b border-slate-200 font-bold">
                          <th className="p-3">Mã Hợp Đồng</th>
                          <th className="p-3">Bên Thuê / Khách Hàng</th>
                          <th className="p-3">Cây Trồng</th>
                          <th className="p-3">Thời Gian Hiệu Lực</th>
                          <th className="p-3 text-right">Tổng Thanh Toán</th>
                          <th className="p-3 text-center">Trạng Thái</th>
                          <th className="p-3 text-right">Thao Tác</th>
                        </tr>
                      </thead>
                      <tbody className="divide-y divide-slate-100">
                        {historicalZoneContracts.map(hc => (
                          <tr key={hc.id} className="hover:bg-slate-50/80 transition-colors">
                            <td className="p-3 font-mono font-bold text-indigo-700">
                              #{hc.contractNumber}
                            </td>
                            <td className="p-3">
                              <div className="font-semibold text-slate-800">{hc.lesseeName}</div>
                              <div className="text-[10px] text-slate-500 font-mono">{hc.lesseePhone}</div>
                            </td>
                            <td className="p-3 font-medium text-emerald-800">
                              {hc.cropType || selectedZone.currentCrop}
                            </td>
                            <td className="p-3 font-mono text-slate-700">
                              {hc.startDate} ➔ {hc.endDate}
                              <div className="text-[10px] text-slate-400">({hc.durationMonths} tháng)</div>
                            </td>
                            <td className="p-3 text-right font-mono font-bold text-slate-900">
                              {(hc.totalContractValueVnd || 0).toLocaleString()} đ
                            </td>
                            <td className="p-3 text-center">
                              <span className="px-2 py-0.5 rounded text-[10px] font-bold bg-slate-200 text-slate-700">
                                ĐÃ HẾT HẠN
                              </span>
                            </td>
                            <td className="p-3 text-right">
                              <button
                                type="button"
                                onClick={() => {
                                  setSelectedContractForDetail(hc);
                                  setShowContractDetailModal(true);
                                }}
                                className="px-2.5 py-1 rounded bg-slate-100 hover:bg-slate-200 text-indigo-700 font-bold text-[11px] inline-flex items-center gap-1 cursor-pointer"
                              >
                                <FileText size={12} />
                                <span>Xem HĐ cũ</span>
                              </button>
                            </td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </div>
            </div>
          )}

          {/* TAB 3: ASSET & HARDWARE DEPRECIATION (FEEDBACK REQUIREMENT B.7) */}
          {zoneActiveTab === 'DEPRECIATION' && (
            <div className="space-y-6 text-xs animate-in fade-in duration-200">
              {/* Critical Alert Banner (Requirement B.7: Cảnh báo thiết bị sắp hết khấu hao nhưng HĐ đang chuẩn bị gia hạn) */}
              {criticalDepreciationAlerts.length > 0 && (
                <div className="p-4 bg-rose-50 border-2 border-rose-300 rounded-2xl text-rose-950 space-y-2 animate-in fade-in">
                  <div className="flex items-center gap-2 font-bold text-sm text-rose-800">
                    <AlertTriangle size={18} className="text-rose-600 animate-bounce" />
                    <span>CẢNH BÁO QUẢN TRỊ THIẾT BỊ & GIA HẠN HỢP ĐỒNG (B.7 FEEDBACK)</span>
                  </div>
                  <p className="text-xs text-rose-900 leading-relaxed">
                    Hệ thống phát hiện <strong>{criticalDepreciationAlerts.length} thiết bị</strong> tại Zone này đang trong tình trạng <strong>sắp hết khấu hao hoặc đã hết khấu hao</strong> (
                    {criticalDepreciationAlerts.map(d => `${d.deviceName} - còn ${d.remainingLifespanMonths ?? d.remainingMonths ?? 0} tháng`).join(', ')}
                    ), trong khi Hợp đồng phân khu <strong>#{activeZoneContract?.contractNumber}</strong> đang chuẩn bị đến hạn gia hạn (
                    <strong>{activeZoneContract?.daysRemaining} ngày còn lại</strong>).
                  </p>
                  <div className="p-3 bg-white/80 rounded-xl border border-rose-200 text-[11px] text-rose-900">
                    💡 <strong>Khuyến nghị nghiệp vụ:</strong> Bộ phận kỹ thuật nông trại cần kiểm định chất lượng cảm biến/bộ điều khiển, bảo trì hoặc đề xuất phương án thay thế thiết bị mới trước khi ký phụ lục gia hạn hợp đồng với khách hàng.
                  </div>
                  <div className="pt-1">
                    <button
                      type="button"
                      onClick={() => {
                        const devNames = criticalDepreciationAlerts.map(d => d.deviceName || d.hardwareAddress).join(', ');
                        navigate('/owner/support', {
                          state: {
                            createRequest: true,
                            farmId: selectedFarm?.farmId || (selectedFarm as any)?.id,
                            farmName: selectedFarm?.name,
                            zoneId: selectedZone.zoneId || (selectedZone as any)?.id,
                            zoneName: selectedZone.name,
                            requestType: 'MAINTENANCE',
                            title: `[Khẩn cấp] Yêu cầu thay mới / bảo trì thiết bị cận hạn tại ${selectedZone.name}`,
                            description: `Phân khu ${selectedZone.name} có ${criticalDepreciationAlerts.length} thiết bị sắp hết hoặc đã hết vòng đời khấu hao: ${devNames}. Đề nghị bộ phận kỹ thuật khẩn trương kiểm tra và thay thế thiết bị mới.`,
                            priority: 'CRITICAL'
                          }
                        });
                      }}
                      className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-xl text-xs font-bold bg-rose-600 text-white hover:bg-rose-700 transition-colors shadow-xs cursor-pointer"
                    >
                      <Wrench size={14} />
                      Yêu cầu thay thiết bị cận hạn (Chuyển sang Quản lý Bảo trì)
                    </button>
                  </div>
                </div>
              )}

              {/* Header Bar */}
              <div className="p-5 bg-white border border-slate-200 rounded-2xl shadow-xs flex flex-col md:flex-row md:items-center justify-between gap-4">
                <div className="flex items-center gap-3">
                  <div className="w-12 h-12 rounded-xl bg-amber-50 border border-amber-200 text-amber-700 flex items-center justify-center shrink-0">
                    <Cpu size={24} />
                  </div>
                  <div>
                    <h3 className="text-base font-bold text-slate-900">
                      Theo Dõi Tuổi Thọ & Khấu Hao Thiết Bị Của Zone "{selectedZone.name}"
                    </h3>
                    <p className="text-xs text-slate-500 mt-0.5">
                      Tự động tính thời gian sử dụng, số tháng khấu hao còn lại, giá trị sổ sách và cảnh báo thiết bị cận hạn khi gia hạn hợp đồng.
                    </p>
                  </div>
                </div>

                <div className="flex items-center gap-2">
                  <Button
                    size="sm"
                    variant="outline"
                    onClick={() => {
                      navigate('/owner/support', {
                        state: {
                          createRequest: true,
                          farmId: selectedFarm?.farmId || (selectedFarm as any)?.id,
                          farmName: selectedFarm?.name,
                          zoneId: selectedZone.zoneId || (selectedZone as any)?.id,
                          zoneName: selectedZone.name,
                          requestType: 'MAINTENANCE',
                          title: `Yêu cầu bảo trì / thay thế thiết bị tại phân khu ${selectedZone.name}`,
                          description: `Kính gửi phòng Kỹ thuật: Đề nghị kiểm tra và thực hiện bảo trì, thay thế thiết bị đo lường/điều khiển tại phân khu ${selectedZone.name}.`,
                          priority: 'HIGH'
                        }
                      });
                    }}
                    className="bg-white border-amber-300 text-amber-800 hover:bg-amber-50 font-bold shadow-xs cursor-pointer"
                  >
                    <Wrench size={14} className="mr-1 text-amber-600" /> Yêu Cầu Thay / Bảo Trì Thiết Bị
                  </Button>
                  <Button
                    size="sm"
                    variant="outline"
                    onClick={() => setZoneActiveTab('ESTIMATION')}
                    className="bg-white border-emerald-300 text-emerald-800 hover:bg-emerald-50 font-bold shadow-xs cursor-pointer"
                  >
                    <Layers size={14} className="mr-1 text-emerald-600" /> Dự Toán Mạng Tổ Ong
                  </Button>
                  <Button
                    size="sm"
                    onClick={() => setShowCreateDepreciationModal(true)}
                    className="bg-amber-600 hover:bg-amber-700 text-white font-bold shadow-xs cursor-pointer"
                  >
                    <Plus size={14} className="mr-1" /> Thêm Hồ Sơ Khấu Hao
                  </Button>
                </div>
              </div>

              {/* KPI Cards */}
              <div className="grid grid-cols-2 md:grid-cols-4 gap-4">
                <div className="p-4 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-1">
                  <div className="text-slate-500 font-medium text-[11px]">Tổng Nguyên Giá Phần Cứng</div>
                  <div className="text-lg font-black text-slate-900 font-mono">
                    {currentZoneDepreciations.reduce((sum, d) => sum + (d.originalCostVnd || 0), 0).toLocaleString()} <span className="text-xs font-normal text-slate-500">VND</span>
                  </div>
                  <div className="text-[10px] text-slate-400">Trên {currentZoneDepreciations.length} danh mục thiết bị</div>
                </div>

                <div className="p-4 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-1">
                  <div className="text-purple-700 font-medium text-[11px]">Khấu Hao Lũy Kế</div>
                  <div className="text-lg font-black text-purple-700 font-mono">
                    {currentZoneDepreciations.reduce((sum, d) => sum + (d.accumulatedDepreciationVnd || 0), 0).toLocaleString()} <span className="text-xs font-normal text-slate-500">VND</span>
                  </div>
                  <div className="text-[10px] text-slate-400">Đã trích theo thời gian canh tác</div>
                </div>

                <div className="p-4 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-1">
                  <div className="text-emerald-700 font-medium text-[11px]">Giá Trị Sổ Sách Còn Lại</div>
                  <div className="text-lg font-black text-emerald-700 font-mono">
                    {currentZoneDepreciations.reduce((sum, d) => sum + (d.currentBookValueVnd || 0), 0).toLocaleString()} <span className="text-xs font-normal text-slate-500">VND</span>
                  </div>
                  <div className="text-[10px] text-emerald-600 font-semibold">Tài sản đang sinh lợi</div>
                </div>

                <div className="p-4 bg-white border border-slate-200 rounded-2xl shadow-xs space-y-1">
                  <div className="text-amber-700 font-medium text-[11px]">Tình Trạng Tuổi Thọ</div>
                  <div className="text-lg font-black text-amber-700 font-mono">
                    {currentZoneDepreciations.filter(d => (d.status === 'Active' || d.depreciationStatus === 'Active' || (d.remainingLifespanMonths ?? d.remainingMonths ?? 0) > 0)).length} / {currentZoneDepreciations.length}
                  </div>
                  <div className="text-[10px] text-slate-500">Thiết bị còn trong thời hạn sử dụng</div>
                </div>
              </div>

              {/* Depreciation Records Table */}
              <div className="space-y-3">
                <div className="flex items-center justify-between">
                  <h4 className="font-bold text-slate-900 text-sm flex items-center gap-2">
                    <Sliders size={16} className="text-amber-600" />
                    Danh Sách Thiết Bị & Bảng Tính Khấu Hao Tự Động
                  </h4>
                  <span className="text-[11px] text-slate-500">Phương pháp: Khấu hao đường thẳng (Straight-Line)</span>
                </div>

                {currentZoneDepreciations.length === 0 ? (
                  <div className="p-8 bg-white border border-dashed border-slate-300 rounded-2xl text-center space-y-3">
                    <Cpu size={36} className="mx-auto text-slate-300" />
                    <div className="font-bold text-slate-800">Chưa có hồ sơ khấu hao thiết bị cho Zone này</div>
                    <p className="text-xs text-slate-500 max-w-md mx-auto">
                      Khai báo ngày lắp đặt, thời gian bảo hành và vòng đời để hệ thống tự động theo dõi tuổi thọ phần cứng.
                    </p>
                    <div className="flex items-center justify-center gap-2">
                      <Button
                        size="sm"
                        variant="outline"
                        onClick={() => {
                          navigate('/owner/support', {
                            state: {
                              createRequest: true,
                              farmId: selectedFarm?.farmId || (selectedFarm as any)?.id,
                              farmName: selectedFarm?.name,
                              zoneId: selectedZone.zoneId || (selectedZone as any)?.id,
                              zoneName: selectedZone.name,
                              requestType: 'MAINTENANCE',
                              title: `Yêu cầu khảo sát / bảo trì thiết bị tại ${selectedZone.name}`,
                              description: `Trang trại đề nghị bộ phận Kỹ thuật kiểm tra, bảo trì hoặc bổ sung thiết bị đo và điều khiển cho phân khu ${selectedZone.name}.`,
                              priority: 'HIGH'
                            }
                          });
                        }}
                        className="bg-white border-amber-300 text-amber-800 hover:bg-amber-50 font-bold"
                      >
                        <Wrench size={14} className="mr-1.5 text-amber-600" /> Yêu Cầu Thay / Bảo Trì Thiết Bị
                      </Button>
                      <Button
                        size="sm"
                        onClick={() => setShowCreateDepreciationModal(true)}
                        className="bg-amber-600 hover:bg-amber-700 text-white font-bold"
                      >
                        <Plus size={14} className="mr-1.5" /> Thêm Hồ Sơ Khấu Hao Thiết Bị
                      </Button>
                    </div>
                  </div>
                ) : (
                  <div className="bg-white border border-slate-200 rounded-2xl overflow-hidden shadow-xs">
                    <table className="w-full text-left border-collapse text-xs">
                      <thead>
                        <tr className="bg-slate-50 text-slate-600 border-b border-slate-200 font-bold">
                          <th className="p-3">Tên Thiết Bị & Mã Phần Cứng</th>
                          <th className="p-3">Loại</th>
                          <th className="p-3">Ngày Lắp Đặt</th>
                          <th className="p-3 text-center">Bảo Hành</th>
                          <th className="p-3 text-center">Vòng Đời (Tháng)</th>
                          <th className="p-3 text-center">Còn Lại (Tháng)</th>
                          <th className="p-3 text-right">Nguyên Giá</th>
                          <th className="p-3 text-right">Đã Khấu Hao</th>
                          <th className="p-3 text-right">Giá Trị Còn Lại</th>
                          <th className="p-3 text-center">Trạng Thái</th>
                          <th className="p-3 text-center">Thao Tác</th>
                        </tr>
                      </thead>
                      <tbody className="divide-y divide-slate-100">
                        {currentZoneDepreciations.map(d => {
                          const remMonths = d.remainingLifespanMonths ?? d.remainingMonths ?? 0;
                          const depStatus = d.status || d.depreciationStatus || (remMonths <= 0 ? 'FullyDepreciated' : remMonths <= 3 ? 'ExpiringSoon' : 'Active');
                          return (
                            <tr key={d.id} className="hover:bg-slate-50/80 transition-colors">
                              <td className="p-3">
                                <div className="font-bold text-slate-900">{d.deviceName}</div>
                                <div className="text-[10px] text-slate-500 font-mono">{d.deviceCode || d.serialNumber || 'SN-AUTO'}</div>
                              </td>
                              <td className="p-3 font-semibold text-slate-700">
                                {d.deviceType || 'Thiết bị IoT'}
                              </td>
                              <td className="p-3 font-mono text-slate-700">
                                {d.installationDate || d.startDate}
                              </td>
                              <td className="p-3 text-center font-semibold text-slate-800">
                                {d.warrantyMonths || 24} tháng
                              </td>
                              <td className="p-3 text-center font-semibold text-slate-800">
                                {d.depreciationLifetimeMonths} tháng
                              </td>
                              <td className="p-3 text-center">
                                <span className={`px-2 py-0.5 rounded font-mono font-bold text-[11px] ${remMonths <= 0
                                  ? 'bg-rose-100 text-rose-800'
                                  : remMonths <= 3
                                    ? 'bg-amber-100 text-amber-900 font-black animate-pulse'
                                    : 'bg-emerald-100 text-emerald-800'
                                  }`}>
                                  {remMonths} tháng
                                </span>
                              </td>
                              <td className="p-3 text-right font-mono font-bold text-slate-900">
                                {(d.originalCostVnd || 0).toLocaleString()} đ
                              </td>
                              <td className="p-3 text-right font-mono text-purple-700">
                                {(d.accumulatedDepreciationVnd || 0).toLocaleString()} đ
                              </td>
                              <td className="p-3 text-right font-mono font-bold text-emerald-800">
                                {(d.currentBookValueVnd || 0).toLocaleString()} đ
                              </td>
                              <td className="p-3 text-center">
                                <span className={`px-2 py-0.5 rounded text-[10px] font-bold ${depStatus === 'FullyDepreciated' || remMonths <= 0
                                  ? 'bg-rose-100 text-rose-800 border border-rose-300'
                                  : depStatus === 'ExpiringSoon' || remMonths <= 3
                                    ? 'bg-amber-100 text-amber-900 border border-amber-300'
                                    : 'bg-emerald-100 text-emerald-800 border border-emerald-300'
                                  }`}>
                                  {depStatus === 'FullyDepreciated' || remMonths <= 0
                                    ? 'ĐÃ HẾT KHẤU HAO'
                                    : depStatus === 'ExpiringSoon' || remMonths <= 3
                                      ? 'SẮP HẾT KHẤU HAO'
                                      : 'ĐANG HOẠT ĐỘNG'}
                                </span>
                              </td>
                              <td className="p-3 text-center">
                                <button
                                  type="button"
                                  onClick={() => {
                                    navigate('/owner/support', {
                                      state: {
                                        createRequest: true,
                                        farmId: selectedFarm?.farmId || (selectedFarm as any)?.id,
                                        farmName: selectedFarm?.name,
                                        zoneId: selectedZone.zoneId || (selectedZone as any)?.id,
                                        zoneName: selectedZone.name,
                                        requestType: 'MAINTENANCE',
                                        deviceId: d.deviceId,
                                        deviceName: d.deviceName || d.hardwareAddress,
                                        title: `Yêu cầu thay thế / bảo trì thiết bị: ${d.deviceName || d.hardwareAddress}`,
                                        description: `Đề nghị bộ phận Kỹ thuật kiểm tra và thay thế/bảo trì thiết bị ${d.deviceName || d.hardwareAddress} (${d.deviceType || 'IoT Node'}) tại phân khu ${selectedZone.name}. Thiết bị đã vận hành ${d.monthsElapsed || 0}/${d.depreciationLifetimeMonths} tháng, giá trị sổ sách còn lại: ${(d.currentBookValueVnd || 0).toLocaleString()} đ.`,
                                        priority: remMonths <= 3 ? 'CRITICAL' : 'HIGH'
                                      }
                                    });
                                  }}
                                  className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg text-xs font-bold text-amber-900 bg-amber-50 hover:bg-amber-100 border border-amber-300 transition-colors shadow-2xs whitespace-nowrap cursor-pointer"
                                  title="Gửi yêu cầu thay mới hoặc bảo trì thiết bị này sang Quản lý Yêu cầu Bảo trì"
                                >
                                  <Wrench size={13} className="text-amber-700" />
                                  Yêu cầu thay thiết bị
                                </button>
                              </td>
                            </tr>
                          );
                        })}
                      </tbody>
                    </table>
                  </div>
                )}
              </div>
            </div>
          )}

          {/* TAB 4: CF3 AUTOMATION & IRRIGATION SCHEDULE */}
          {zoneActiveTab === 'CF3' && (
            <div className="pt-2 animate-in fade-in duration-200">
              <CF3ControlSection
                scopeLevel="ZONE"
                farmId={selectedFarm?.farmId}
                fieldId={selectedField?.fieldId}
                zoneId={selectedZone.zoneId}
                nodes={nodes.filter(n => (n.zoneId === selectedZone.zoneId || n.zoneId === (selectedZone as any).id))}
                gatewayOnline={selectedZoneGateway?.mqttConnected === true || String(selectedZoneGateway?.status || '').toUpperCase() === 'ONLINE'}
                title={`Điều khiển & Lịch tưới Vi khí hậu cho Zone "${selectedZone.name}"`}
                subtitle="Thiết lập ngưỡng vi khí hậu riêng cho vụ trồng, bật/tắt thiết bị rơ-le và xem lịch tưới trực tiếp tại Zone này."
              />
            </div>
          )}

          {/* TAB 5: HONEYCOMB IOT ESTIMATION */}
          {zoneActiveTab === 'ESTIMATION' && !isDepositPaidForZone && (
            <div className="pt-2 animate-in fade-in duration-200">
              <HoneycombEstimator
                areaM2={Number(selectedZone.areaM2) || 4500}
                cropName={selectedZone.currentCrop || selectedZone.cropName || 'Cà chua (Solanum lycopersicum)'}
                zoneName={selectedZone.name}
                farmId={selectedFarm?.farmId}
                zoneId={selectedZone.zoneId || (selectedZone as any).id}
              />
            </div>
          )}
        </div>
      )}

      {/* Modal Add Field inside Selected Farm */}
      {selectedZoneGateway && (
        <GatewayConfigModal
          isOpen={showZoneGatewayConfig}
          onClose={() => setShowZoneGatewayConfig(false)}
          gateway={selectedZoneGateway}
          onSuccess={async () => {
            const id = selectedZoneGateway.gatewayId || selectedZoneGateway.id;
            const [gateway, mqtt] = await Promise.all([
              deviceService.getGatewayById(id).catch(() => selectedZoneGateway),
              deviceService.getGatewayMqttStatus(id).catch(() => null),
            ]);
            setSelectedZoneGateway({ ...gateway, mqttConnected: mqtt?.mqttConnected === true });
          }}
        />
      )}

      <Modal isOpen={!!editFarmForm} title="Sửa thông tin Trang trại" onClose={() => setEditFarmForm(null)}>
        {editFarmForm && (
          <div className="space-y-4 text-xs">
            <div>
              <label className="block text-slate-700 font-bold mb-1">Tên Trang trại *</label>
              <Input value={editFarmForm.name} maxLength={200} onChange={e => setEditFarmForm({ ...editFarmForm, name: e.target.value })} />
            </div>
            <div>
              <label className="block text-slate-700 font-bold mb-1">Địa chỉ</label>
              <Input value={editFarmForm.locationText} maxLength={500} onChange={e => setEditFarmForm({ ...editFarmForm, locationText: e.target.value })} />
            </div>
            <div>
              <label className="block text-slate-700 font-bold mb-1">Tổng diện tích (m²) *</label>
              <Input type="number" min={1} value={editFarmForm.totalAreaM2} onChange={e => setEditFarmForm({ ...editFarmForm, totalAreaM2: e.target.value })} />
              <p className="text-[11px] text-slate-500 mt-1">Các Lô đất đang dùng {currentFarmAllocated.toLocaleString()} m²; không thể đặt nhỏ hơn mức này.</p>
            </div>
            <div className="flex justify-end gap-2 pt-2">
              <Button size="sm" variant="outline" onClick={() => setEditFarmForm(null)}>Hủy</Button>
              <Button size="sm" onClick={handleSaveFarm} disabled={isSavingStructure}>
                <Save size={14} className="mr-1" /> {isSavingStructure ? 'Đang lưu...' : 'Lưu thay đổi'}
              </Button>
            </div>
          </div>
        )}
      </Modal>

      <Modal isOpen={!!editFieldForm} title="Sửa thông tin Lô đất" onClose={() => setEditFieldForm(null)}>
        {editFieldForm && (
          <div className="space-y-4 text-xs">
            <div>
              <label className="block text-slate-700 font-bold mb-1">Tên Lô đất *</label>
              <Input value={editFieldForm.name} maxLength={200} onChange={e => setEditFieldForm({ ...editFieldForm, name: e.target.value })} />
            </div>
            <div>
              <label className="block text-slate-700 font-bold mb-1">Loại đất</label>
              <Input value={editFieldForm.soilType} maxLength={100} placeholder="Ví dụ: Đất bazan, đất thịt pha cát" onChange={e => setEditFieldForm({ ...editFieldForm, soilType: e.target.value })} />
            </div>
            <p className="text-[11px] text-slate-500">Diện tích và ranh giới Lô đất giữ nguyên.</p>
            <div className="flex justify-end gap-2 pt-2">
              <Button size="sm" variant="outline" onClick={() => setEditFieldForm(null)}>Hủy</Button>
              <Button size="sm" onClick={handleSaveField} disabled={isSavingStructure}>
                <Save size={14} className="mr-1" /> {isSavingStructure ? 'Đang lưu...' : 'Lưu thay đổi'}
              </Button>
            </div>
          </div>
        )}
      </Modal>

      <Modal isOpen={showAddFieldModal} title={`Thêm Phân khu Lô đất Mới vào "${selectedFarm?.name || 'Trang trại'}"`} onClose={() => setShowAddFieldModal(false)}>
        <div className="space-y-4 text-xs">
          <div className={`p-3 rounded-xl text-xs flex justify-between items-center ${farmAvailableArea <= 0 ? 'bg-red-50 border border-red-200 text-red-900' : 'bg-sky-50 border border-sky-200 text-sky-900'
            }`}>
            <span>Diện tích còn trống của Trang trại:</span>
            <strong className={`font-mono text-sm ${farmAvailableArea <= 0 ? 'text-red-700' : 'text-sky-800'}`}>
              {farmAvailableArea.toLocaleString()} m²
            </strong>
          </div>

          {farmAvailableArea <= 0 && (
            <div className="p-2.5 bg-red-50 border border-red-200 rounded-xl text-red-700 text-xs font-semibold flex items-center gap-1.5 animate-in fade-in">
              <span className="text-base">⚠️</span>
              <span>Trang trại này đã hết diện tích trống (còn 0 m²). Không thể tạo thêm Lô đất mới.</span>
            </div>
          )}

          <div>
            <label className="block text-slate-700 font-bold mb-1">Tên Phân khu Lô đất mới * (Tối thiểu 2 ký tự)</label>
            <Input
              value={newFieldName}
              onChange={e => setNewFieldName(e.target.value)}
              placeholder="Nhập tên Lô đất (vd: Lô C - Dưa màng)"
              minLength={2}
            />
          </div>

          <div>
            <label className="block text-slate-700 font-bold mb-1">
              Diện tích quy hoạch (m²) * <span className="text-emerald-700 font-normal">(Tự động đồng bộ từ bản đồ GIS)</span>
            </label>
            <Input
              type="number"
              value={newFieldArea}
              onChange={e => setNewFieldArea(e.target.value)}
              placeholder="VD: 5000"
            />
            <span className={`text-[10px] mt-0.5 block ${Number(newFieldArea) > farmAvailableArea ? 'text-red-600 font-semibold' : 'text-slate-500'
              }`}>
              {Number(newFieldArea) > farmAvailableArea
                ? `⚠️ Vượt quá diện tích còn lại của Trang trại (${farmAvailableArea.toLocaleString()} m²)!`
                : `Tối đa diện tích còn lại của Trang trại (${farmAvailableArea.toLocaleString()} m²).`}
            </span>
          </div>

          <div>
            <div className="flex items-center justify-between mb-1">
              <label className="text-slate-700 font-bold">Xác định Tọa độ GIS Lô đất (Lồng trong Farm)</label>
              <span className="text-[10px] text-slate-500">
                (Kéo ghim tâm điểm hoặc ghim #1..#4 để di chuyển vị trí Lô đất)
              </span>
            </div>
            <GISLocationPicker
              level="FIELD"
              center={fieldCenter}
              onCenterChange={setFieldCenter}
              polygon={fieldPolygon}
              onPolygonChange={p => {
                setFieldPolygon(p);
                const area = Math.round(calculatePolygonAreaM2(p));
                if (area > 0) {
                  setNewFieldArea(area.toString());
                }
              }}
              parentFarmPolygon={currentFarmPolygon.length >= 3 ? currentFarmPolygon : undefined}
              otherPolygons={existingOtherFields}
              onValidationChange={(isValid, err) => setFieldGisError(isValid ? null : err)}
              hideAddressSearch={false}
              height="300px"
            />
          </div>

          {fieldGisError && (
            <div className="p-2.5 bg-red-50 border border-red-200 rounded-xl text-red-700 text-xs font-semibold flex items-center gap-1.5 animate-in fade-in">
              <span className="text-base">🚫</span>
              <span>{fieldGisError}</span>
            </div>
          )}

          <div className="flex justify-end gap-2 pt-2 border-t border-slate-100">
            <Button variant="outline" onClick={() => setShowAddFieldModal(false)} disabled={isSubmittingField}>Hủy</Button>
            <Button
              onClick={handleAddFieldSubmit}
              disabled={isSubmittingField || !!fieldGisError || farmAvailableArea <= 0 || (Number(newFieldArea) || 0) > farmAvailableArea}
              className={(fieldGisError || farmAvailableArea <= 0 || (Number(newFieldArea) || 0) > farmAvailableArea) ? 'opacity-50 cursor-not-allowed bg-slate-400 hover:bg-slate-400' : ''}
              title={
                farmAvailableArea <= 0
                  ? 'Trang trại đã hết diện tích trống'
                  : (Number(newFieldArea) || 0) > farmAvailableArea
                    ? 'Diện tích vượt quá phần còn lại của Trang trại'
                    : fieldGisError || undefined
              }
            >
              {isSubmittingField ? 'Đang lưu vào DB...' : 'Thêm Lô đất vào Farm'}
            </Button>
          </div>
        </div>
      </Modal>

      {/* Modal Add Zone inside Selected Field */}
      <Modal isOpen={showAddZoneModal} title={`Thêm Zone Mới vào Lô đất "${selectedField?.name || 'Field'}"`} onClose={() => setShowAddZoneModal(false)}>
        <div className="space-y-4 text-xs">
          <div>
            <label className="block text-slate-700 font-bold mb-1">Tên Zone * (Tối thiểu 2 ký tự)</label>
            <Input
              value={newZoneName}
              onChange={e => setNewZoneName(e.target.value)}
              placeholder="Nhập tên Zone (vd: Zone 05)"
              minLength={2}
            />
          </div>

          <div>
            <label className="block text-slate-700 font-bold mb-1">
              Diện tích quy hoạch Zone (m²) * <span className="text-emerald-700 font-normal">(Tự động đồng bộ từ bản đồ GIS)</span>
            </label>
            <Input
              type="number"
              value={newZoneArea}
              onChange={e => setNewZoneArea(e.target.value)}
              placeholder="VD: 1000"
            />
          </div>

          <div>
            <label className="block text-slate-700 font-bold mb-1">Loài cây trồng *</label>
            <select
              value={newZoneCropSelection}
              onChange={e => { setNewZoneCropSelection(e.target.value); setNewZoneCustomCrop(''); }}
              className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm"
              required
            >
              <option value="">Chọn cây trồng từ danh sách</option>
              {cropCatalog.map(item => <option key={item.cropId} value={item.cropId}>{item.name}{item.category ? ` (${item.category})` : ''}</option>)}
              <option value="OTHER">Khác — nhập tên cây trồng</option>
            </select>
            {newZoneCropSelection === 'OTHER' && (
              <div className="mt-2">
                <Input
                  value={newZoneCustomCrop}
                  onChange={e => setNewZoneCustomCrop(e.target.value)}
                  placeholder="Nhập tên cây trồng (2–150 ký tự)"
                  minLength={2}
                  maxLength={150}
                  required
                />
                <p className="mt-1 text-xs text-slate-500">Cây nhập tay không tự ghép với cây hoặc Growth Profile khác.</p>
              </div>
            )}
          </div>

          <div>
            <label className="block text-slate-700 font-bold mb-1">Xác định Tọa độ GIS Zone (Lồng trong Field & Farm)</label>
            <GISLocationPicker
              level="ZONE"
              center={zoneCenter}
              onCenterChange={setZoneCenter}
              polygon={zonePolygon}
              onPolygonChange={p => {
                setZonePolygon(p);
                const area = Math.round(calculatePolygonAreaM2(p));
                if (area > 0) {
                  setNewZoneArea(area.toString());
                }
              }}
              parentFieldPolygon={currentFieldPolygon.length > 0 ? currentFieldPolygon : undefined}
              otherPolygons={existingOtherZones}
              onValidationChange={(isValid, err) => setZoneGisError(isValid ? null : err)}
              height="280px"
            />
          </div>

          {zoneGisError && (
            <div className="p-2.5 bg-red-50 border border-red-200 rounded-xl text-red-700 text-xs font-semibold flex items-center gap-1.5 animate-in fade-in">
              <span className="text-base">🚫</span>
              <span>{zoneGisError}</span>
            </div>
          )}

          <div className="flex justify-end gap-2 pt-2 border-t border-slate-100">
            <Button variant="outline" onClick={() => setShowAddZoneModal(false)} disabled={isSubmittingZone}>Hủy</Button>
            <Button
              onClick={handleAddZoneSubmit}
              disabled={isSubmittingZone || !!zoneGisError}
              className={zoneGisError ? 'opacity-50 cursor-not-allowed bg-slate-400 hover:bg-slate-400' : ''}
              title={zoneGisError || undefined}
            >
              {isSubmittingZone ? 'Đang lưu vào DB...' : 'Thêm Zone vào Lô đất'}
            </Button>
          </div>
        </div>
      </Modal>

      {/* Giao diện Hoàn thành Tạo Zone (Thay thế Alert) */}
      <Modal
        isOpen={!!createdZoneSuccessData}
        onClose={() => setCreatedZoneSuccessData(null)}
        title="Thông Báo Hoàn Tất Thiết Lập"
      >
        {createdZoneSuccessData && (
          <div className="text-center py-2 space-y-5 animate-in zoom-in-95 duration-200">
            {/* Success Icon with glowing badge */}
            <div className="relative mx-auto w-20 h-20 flex items-center justify-center">
              <div className="absolute inset-0 rounded-full bg-emerald-100 animate-ping opacity-30" />
              <div className="w-20 h-20 rounded-full bg-gradient-to-tr from-emerald-600 to-green-500 text-white flex items-center justify-center shadow-lg shadow-emerald-500/30">
                <CheckCircle2 size={44} strokeWidth={2.5} />
              </div>
            </div>

            <div>
              <span className="px-3 py-1 rounded-full text-xs font-bold uppercase tracking-wider bg-emerald-100 text-emerald-800 border border-emerald-300">
                ✓ Khởi tạo thành công
              </span>
              <h3 className="text-xl font-black text-slate-900 mt-2">
                Đã Lưu Phân Khu (Zone) Vào Hệ Thống!
              </h3>
              <p className="text-xs text-slate-500 mt-1 max-w-sm mx-auto">
                Zone mới đã được lưu thành công cùng dữ liệu tọa độ GIS vào cơ sở dữ liệu PostgreSQL.
              </p>
            </div>

            {/* Zone summary card */}
            <div className="bg-slate-50 rounded-2xl p-4 border border-slate-200/80 text-left text-xs space-y-2.5 shadow-2xs">
              <div className="flex items-center justify-between pb-2 border-b border-slate-200/60">
                <span className="text-slate-500 flex items-center gap-1.5">
                  <Sprout size={15} className="text-emerald-600" /> Tên Phân khu (Zone):
                </span>
                <span className="font-bold text-slate-900 text-sm">
                  {createdZoneSuccessData.zoneName}
                </span>
              </div>

              <div className="flex items-center justify-between pb-2 border-b border-slate-200/60">
                <span className="text-slate-500 flex items-center gap-1.5">
                  <Building2 size={15} className="text-sky-600" /> Thuộc Lô đất:
                </span>
                <span className="font-semibold text-sky-800">
                  {createdZoneSuccessData.fieldName} ({createdZoneSuccessData.farmName})
                </span>
              </div>

              <div className="flex items-center justify-between pb-2 border-b border-slate-200/60">
                <span className="text-slate-500 flex items-center gap-1.5">
                  <Layers size={15} className="text-amber-600" /> Diện tích quy hoạch:
                </span>
                <span className="font-bold font-mono text-emerald-700">
                  {createdZoneSuccessData.areaM2.toLocaleString()} m² ({(createdZoneSuccessData.areaM2 / 10000).toFixed(2)} ha)
                </span>
              </div>

              <div className="flex items-center justify-between pb-2 border-b border-slate-200/60">
                <span className="text-slate-500 flex items-center gap-1.5">
                  🌱 Cây trồng canh tác:
                </span>
                <span className="font-semibold text-slate-800">
                  {createdZoneSuccessData.crop}
                </span>
              </div>

              <div className="flex items-center justify-between">
                <span className="text-slate-500 flex items-center gap-1.5">
                  <MapPin size={15} className="text-teal-600" /> Tọa độ GIS:
                </span>
                <span className="font-semibold text-emerald-700 bg-emerald-50 px-2 py-0.5 rounded border border-emerald-200 text-[11px]">
                  ✓ Đã đồng bộ Polygon GIS ({createdZoneSuccessData.pointCount} đỉnh)
                </span>
              </div>
            </div>

            {createdZoneSuccessData.seasonProblem && (
              <div role="alert" className="rounded-xl border border-amber-300 bg-amber-50 p-3 text-sm text-amber-800">
                <p className="font-semibold">⚠ Zone đã được tạo nhưng chưa có vụ trồng</p>
                <p className="mt-1">{createdZoneSuccessData.seasonProblem}</p>
                <p className="mt-1">Mở chi tiết Zone → Vụ trồng để tạo vụ, sau đó mới đồng bộ được lịch tưới theo vụ.</p>
              </div>
            )}

            {/* Action buttons */}
            <div className="flex items-center justify-end gap-2 pt-2">
              <Button
                variant="outline"
                onClick={() => setCreatedZoneSuccessData(null)}
                className="w-full sm:w-auto font-medium"
              >
                Đóng
              </Button>
              <Button
                onClick={() => {
                  const targetZone = zones.find(z => z.name === createdZoneSuccessData.zoneName) ||
                    (createdZoneSuccessData.zoneId ? zones.find(z => z.zoneId === createdZoneSuccessData.zoneId) : null);
                  setCreatedZoneSuccessData(null);
                  if (targetZone) {
                    handleSelectZone(targetZone);
                  }
                }}
                className="w-full sm:w-auto bg-[#119653] hover:bg-[#0e8046] text-white font-bold shadow-md shadow-emerald-500/20"
              >
                <span>Xem Chi Tiết Zone Vừa Tạo ➔</span>
              </Button>
            </div>
          </div>
        )}
      </Modal>

      {/* Modal Submit Device Installation Request for Field or Zone */}
      <Modal
        isOpen={showInstallModal}
        title="Gửi Yêu cầu Lắp đặt Thiết bị IoT & Khảo sát Thực địa"
        onClose={() => setShowInstallModal(false)}
        size="lg"
      >
        <div className="space-y-4 text-xs">
          {/* Target Hierarchy Location Breadcrumb */}
          <div className="p-3 bg-gradient-to-r from-emerald-50 to-teal-50 border border-emerald-200 rounded-xl space-y-1.5 text-slate-700">
            <div className="flex items-center gap-1.5 font-bold text-emerald-900 text-[11px]">
              <Wrench size={14} className="text-emerald-700" />
              <span>Vị trí triển khai lắp đặt thiết bị:</span>
            </div>
            <div className="flex items-center gap-2 flex-wrap text-xs">
              <span className="px-2 py-0.5 bg-white border border-emerald-300 rounded text-emerald-800 font-semibold flex items-center gap-1">
                <Building2 size={12} /> {selectedFarm?.name || 'Trang trại'}
              </span>
              <span>➔</span>
              <span className="px-2 py-0.5 bg-white border border-sky-300 rounded text-sky-800 font-semibold flex items-center gap-1">
                <MapPin size={12} /> {installTargetField?.name || 'Lô đất'}
              </span>
              {installTargetZone && (
                <>
                  <span>➔</span>
                  <span className="px-2 py-0.5 bg-white border border-amber-300 rounded text-amber-800 font-semibold flex items-center gap-1">
                    <Sprout size={12} /> {installTargetZone.name}
                  </span>
                </>
              )}
            </div>
          </div>

          {/* Select Target Zone if opened from Field */}
          {installTargetField && (
            <div>
              <label className="block text-slate-700 font-bold mb-1">Khu vực Zone chỉ định lắp đặt:</label>
              <select
                className="w-full bg-white border border-slate-300 rounded-lg p-2.5 text-slate-900 focus:outline-none focus:border-[#119653]"
                value={installTargetZone?.zoneId || ''}
                onChange={e => {
                  const found = zones.find(z => z.zoneId === e.target.value);
                  setInstallTargetZone(found || null);
                }}
              >
                <option value="">-- Toàn bộ Lô đất (Khảo sát đo đạc thực địa / Đặt hàng mới) --</option>
                {zones
                  .filter(z => z.fieldId === installTargetField.fieldId)
                  .map(z => {
                    const c = getZoneActiveContract(z.zoneId || (z as any).id);
                    return (
                      <option key={z.zoneId} value={z.zoneId}>
                        {z.name} ({z.areaM2} m² - {zoneCropLabel(z)}) {c ? `• [ĐÃ CÓ HỢP ĐỒNG #${c.contractNumber} - Cần Tái ký]` : ''}
                      </option>
                    );
                  })}
              </select>
            </div>
          )}

          {/* Warning banner when a zone with contract is selected */}
          {installTargetZone && getZoneActiveContract(installTargetZone.zoneId || (installTargetZone as any).id) && (
            <div className="p-3 bg-amber-50 border border-amber-300 rounded-xl flex items-center justify-between text-xs text-amber-900">
              <div className="flex items-center gap-2">
                <AlertTriangle size={16} className="text-amber-600 shrink-0" />
                <span>
                  Zone <strong>{installTargetZone.name}</strong> đã có hợp đồng <strong>#{getZoneActiveContract(installTargetZone.zoneId || (installTargetZone as any).id)?.contractNumber}</strong>. Không cần yêu cầu lắp đặt mới!
                </span>
              </div>
              <Button
                size="sm"
                type="button"
                onClick={() => {
                  const c = getZoneActiveContract(installTargetZone.zoneId || (installTargetZone as any).id);
                  setShowInstallModal(false);
                  if (c) {
                    setSelectedContractForRenew(c);
                    setShowRenewContractModal(true);
                  }
                }}
                className="bg-indigo-600 hover:bg-indigo-700 text-white font-bold ml-2 shrink-0"
              >
                <RefreshCw size={12} className="mr-1" /> Tái kí hợp đồng
              </Button>
            </div>
          )}

          {/* Thuật toán tổ ong (Honeycomb Grid Estimation) tích hợp trực tiếp */}
          <div className="bg-slate-50 border border-emerald-200/90 rounded-xl p-3 space-y-2">
            <div className="flex items-center justify-between">
              <span className="font-bold text-slate-800 flex items-center gap-1.5 text-xs">
                <Radio size={14} className="text-emerald-600" />
                Dự toán cấu hình theo Thuật toán Mạng Tổ Ong (Honeycomb Grid):
              </span>
              <span className="text-[11px] text-emerald-800 bg-emerald-100/80 px-2 py-0.5 rounded font-semibold">
                Chuẩn hóa kỹ thuật IoT
              </span>
            </div>
            <HoneycombEstimator
              areaM2={Number(installTargetZone?.areaM2 || installTargetField?.areaM2 || selectedZone?.areaM2 || 2000)}
              cropName={installTargetZone?.currentCrop || installTargetZone?.cropName || (selectedZone as any)?.currentCrop || 'Cà chua (Solanum lycopersicum)'}
              zoneName={installTargetZone?.name || selectedZone?.name || installTargetField?.name || 'Khu vực'}
              farmId={selectedFarm?.farmId}
              zoneId={installTargetZone?.zoneId || (installTargetZone as any)?.id || selectedZone?.zoneId}
              defaultExpanded={true}
              onApplyEstimate={(res) => {
                setInstallCategory('ALL_IN_ONE');
                const area = Number(installTargetZone?.areaM2 || installTargetField?.areaM2 || selectedZone?.areaM2 || 2000);
                const targetName = installTargetZone?.name || installTargetField?.name || 'Khu vực';
                const text = `[Dự toán mạng Tổ Ong (Honeycomb Grid)]\n• Đối tượng: ${targetName} | Diện tích: ${area.toLocaleString()} m² | Bán kính phủ R = ${res.sensingRadiusM}m\n• Cấu hình khuyến nghị: ${res.gateways} LoRa Gateway, ${res.sensors} Trạm cảm biến vi khí hậu, ${res.actuators} Node điều khiển tưới\n• Dự toán thiết bị tạm tính: ${res.totalCostVnd.toLocaleString('vi-VN')} đ (Khoảng: ${res.minCostVnd.toLocaleString('vi-VN')} đ - ${res.maxCostVnd.toLocaleString('vi-VN')} đ)\n• Đề nghị kỹ thuật viên khảo sát thực địa bố trí mạng theo cấu hình tổ ong tối ưu này.`;
                setInstallDescription(text);
                setInstallTitle(`Yêu cầu gói thiết bị Tổ Ong cho ${targetName} (${res.sensors} Sensors + ${res.actuators} Actuators)`);
              }}
            />
          </div>

          {/* Device Category */}
          <div>
            <label className="block text-slate-700 font-bold mb-1">Hạng mục Thiết bị IoT cần lắp đặt *</label>
            <select
              className="w-full bg-white border border-slate-300 rounded-lg p-2.5 text-slate-900 focus:outline-none focus:border-[#119653]"
              value={installCategory}
              onChange={e => setInstallCategory(e.target.value)}
            >
              <option value="SENSOR_LORA">📡 Trạm Cảm biến Vi khí hậu LoRa (Nhiệt/Ẩm không khí, Ánh sáng, CO2)</option>
              <option value="SOIL_PH_EC">🌱 Cụm Cảm biến Đất & Dung dịch (Độ ẩm đất, EC, pH, NPK luống cây)</option>
              <option value="ACTUATOR_VALVE">⚡ Tủ điều khiển Actuator & Van điện từ Solenoid tưới tự động (Relay LoRa Gateway)</option>
              <option value="DRIP_IRRIGATION">💧 Hệ thống Châm phân & Tưới nhỏ giọt tự động áp lực cao</option>
              <option value="AI_CAMERA">📹 Camera AI Giám sát Sinh trưởng Cây trồng & Cảnh báo Sâu bệnh</option>
              <option value="ALL_IN_ONE">🚀 Gói Thiết bị Thông minh Toàn diện (All-in-one SmartFarm IoT Package)</option>
            </select>
          </div>

          {/* Title */}
          <div>
            <label className="block text-slate-700 font-bold mb-1">Tiêu đề Yêu cầu *</label>
            <Input
              value={installTitle}
              onChange={e => setInstallTitle(e.target.value)}
              placeholder="VD: Yêu cầu lắp đặt cảm biến vi khí hậu cho Lô đất A"
            />
          </div>

          {/* Detailed Description */}
          <div>
            <label className="block text-slate-700 font-bold mb-1">Mô tả chi tiết & Ghi chú kỹ thuật *</label>
            <textarea
              rows={3}
              className="w-full bg-white border border-slate-300 rounded-lg p-2.5 text-slate-900 focus:outline-none focus:border-[#119653] text-xs resize-none"
              value={installDescription}
              onChange={e => setInstallDescription(e.target.value)}
              placeholder="Nhập chi tiết nhu cầu: số lượng node cảm biến, loại cây trồng, van điều khiển, vị trí kéo dây điện/nguồn pin mặt trời..."
            />
          </div>

          {/* Priority */}
          <div>
            <label className="block text-slate-700 font-bold mb-1">Mức độ ưu tiên</label>
            <div className="grid grid-cols-3 gap-2">
              <button
                type="button"
                onClick={() => setInstallPriority('NORMAL')}
                className={`py-2 px-3 rounded-lg border text-center font-semibold transition-all ${installPriority === 'NORMAL'
                  ? 'bg-slate-100 border-slate-400 text-slate-900'
                  : 'bg-white border-slate-200 text-slate-600 hover:bg-slate-50'
                  }`}
              >
                Bình thường
              </button>
              <button
                type="button"
                onClick={() => setInstallPriority('HIGH')}
                className={`py-2 px-3 rounded-lg border text-center font-semibold transition-all ${installPriority === 'HIGH'
                  ? 'bg-amber-100 border-amber-400 text-amber-900 shadow-2xs'
                  : 'bg-white border-slate-200 text-slate-600 hover:bg-slate-50'
                  }`}
              >
                ⚡ Ưu tiên cao
              </button>
              <button
                type="button"
                onClick={() => setInstallPriority('CRITICAL')}
                className={`py-2 px-3 rounded-lg border text-center font-semibold transition-all ${installPriority === 'CRITICAL'
                  ? 'bg-rose-100 border-rose-400 text-rose-900 shadow-2xs'
                  : 'bg-white border-slate-200 text-slate-600 hover:bg-slate-50'
                  }`}
              >
                🚨 Khẩn cấp
              </button>
            </div>
          </div>

          <div className="flex justify-end gap-2 pt-3 border-t border-slate-100">
            <Button variant="outline" onClick={() => setShowInstallModal(false)} disabled={isSubmittingInstall}>
              Hủy
            </Button>
            <Button onClick={handleInstallSubmit} disabled={isSubmittingInstall} className="bg-emerald-600 hover:bg-emerald-700 text-white font-semibold">
              <Wrench size={14} className="mr-1.5" />
              {isSubmittingInstall ? 'Đang gửi yêu cầu lên API...' : 'Gửi Yêu cầu Thiết bị Ngay'}
            </Button>
          </div>
        </div>
      </Modal>

      {/* Sản lượng theo đợt thu hoạch của vụ đang hiển thị cho Zone */}
      {selectedZone && zoneYieldMap[selectedZone.zoneId]?.seasonId && (
        <SeasonHarvestModal
          isOpen={showYieldModal}
          onClose={() => setShowYieldModal(false)}
          zoneId={selectedZone.zoneId}
          seasonId={zoneYieldMap[selectedZone.zoneId]!.seasonId!}
          seasonName={zoneYieldMap[selectedZone.zoneId]?.seasonName}
          startDate={zoneYieldMap[selectedZone.zoneId]?.startDate}
          zoneName={selectedZone.name}
          areaM2={Number(selectedZone.areaM2) || null}
          canCloseSeason
          onChanged={(view, closed) => handleHarvestChanged(selectedZone.zoneId, view, closed)}
        />
      )}

      {/* Contract & Depreciation Modals (Feedback Requirements A.2, B.3, B.5, B.6, B.7) */}
      <ZoneContractDetailsModal
        isOpen={showContractDetailModal}
        onClose={() => setShowContractDetailModal(false)}
        contract={selectedContractForDetail}
        onOpenRenewModal={(contract) => {
          setSelectedContractForRenew(contract);
          setShowRenewContractModal(true);
        }}
        onOpenNewContractModal={(_parentContract) => {
          setShowContractDetailModal(false);
          navigate('/owner/support', {
            state: {
              farmId: selectedFarm?.farmId,
              farmName: selectedFarm?.name,
              zoneId: selectedZone?.zoneId || (selectedZone as any)?.id,
              zoneName: selectedZone?.name,
              createRequest: true,
            },
          });
        }}
      />

      <ZoneContractRenewModal
        isOpen={showRenewContractModal}
        onClose={() => setShowRenewContractModal(false)}
        contract={selectedContractForRenew}
        onSuccess={handleRenewSuccess}
      />

      <DeviceDepreciationModal
        isOpen={showCreateDepreciationModal}
        onClose={() => setShowCreateDepreciationModal(false)}
        zone={selectedZone}
        nodes={nodes.filter(n => n.zoneId === (selectedZone?.zoneId || (selectedZone as any)?.id))}
        onSuccess={handleCreateDepreciationSuccess}
      />
    </div>
  );
};
