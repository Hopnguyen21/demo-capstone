/** Phân loại chất lượng khi thu hoạch (web và mobile dùng cùng danh sách). */
export const YIELD_QUALITY_GRADES = [
  'Loại 1 (Xuất khẩu / Siêu thị cao cấp)',
  'Loại 2 (Thương phẩm nội địa / Chợ đầu mối)',
  'Loại 3 (Nhà máy chế biến / Đóng hộp)',
  'Đạt chuẩn VietGAP / GlobalGAP',
  'Hữu cơ Organic',
];

export const formatKg = (kg?: number | null) =>
  kg == null ? '—' : `${Number(kg).toLocaleString('vi-VN', { maximumFractionDigits: 2 })} kg`;

/** dd/MM/yyyy từ chuỗi yyyy-MM-dd (không đổi múi giờ). */
export const formatHarvestDate = (date: string) => {
  const [y, m, d] = date.split('-');
  return d && m && y ? `${d}/${m}/${y}` : date;
};
