import type { FarmTaskType, MaterialTypeName } from '../types';

/** Nhãn loại công việc (khớp enum FarmTaskType của backend). */
export const farmTaskTypes: Record<FarmTaskType, string> = {
  Fertilizing: 'Bón phân',
  Spraying: 'Phun thuốc',
  Weeding: 'Làm cỏ',
  Planting: 'Gieo trồng',
  Pruning: 'Tỉa cành',
  Harvesting: 'Thu hoạch',
  Other: 'Khác',
};

export const materialTypes: Record<MaterialTypeName, string> = {
  Seed: 'Giống',
  Fertilizer: 'Phân bón',
  Pesticide: 'Thuốc BVTV',
  GrowingMedium: 'Giá thể',
  Tool: 'Dụng cụ',
  Other: 'Khác',
};
