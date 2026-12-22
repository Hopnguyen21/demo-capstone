import { PageHeader, pageTitleClassName } from "../../components/ui/PageHeader";
import React, { useState, useEffect } from 'react';
import { Tenant } from '../../types';
import { tenantService } from '../../services';
import { StatusBadge, Button, Input, Modal } from '../../components/ui/BaseUI';
import { Building2, Search, MapPin, Mail } from 'lucide-react';

export const TenantsPage: React.FC = () => {
  const [tenants, setTenants] = useState<Tenant[]>([]);
  const [search, setSearch] = useState('');

  const loadTenants = async () => {
    try {
      const data = await tenantService.getTenants();
      if (Array.isArray(data)) setTenants(data);
    } catch (err) {
      console.error('Failed to load tenants:', err);
    }
  };

  useEffect(() => {
    loadTenants();
  }, []);

  const filtered = (tenants || []).filter(t => {
    if (!t) return false;
    const name = String(t.name || (t as any).companyName || '').toLowerCase();
    const code = String(t.code || (t as any).subdomain || (t as any).taxCode || '').toLowerCase();
    const query = String(search || '').toLowerCase().trim();
    if (!query) return true;
    return name.includes(query) || code.includes(query);
  });

  return (
    <div className="space-y-6">
      <PageHeader>
        <div>
          <h1 className={pageTitleClassName}>
            <Building2 className="text-[#119653]" size={22} /> Quản lý Nông trại &amp; Khách hàng
          </h1>
        </div>
      </PageHeader>

      {/* Filter Bar */}
      <div className="p-4 bg-white border border-slate-200 rounded-xl shadow-xs flex items-center justify-between">
        <div className="relative w-full max-w-sm">
          <Search size={15} className="absolute left-3 top-1/2 -translate-y-1/2 text-slate-400" />
          <Input
            placeholder="Tìm theo tên tổ chức hoặc mã khách hàng..."
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            className="pl-9"
          />
        </div>
        <span className="text-xs text-slate-500">Hiển thị {filtered.length} tổ chức</span>
      </div>

      {/* Tenants Cards Grid */}
      {filtered.length === 0 ? (
        <div className="p-12 text-center bg-white border border-slate-200 rounded-xl">
          <Building2 size={36} className="mx-auto text-slate-300 mb-2" />
          <p className="text-sm font-semibold text-slate-700">Chưa có nông trại / khách hàng nào đăng ký</p>
          <p className="text-xs text-slate-500 mt-1">Danh sách sẽ tự động cập nhật khi Chủ trang trại đăng ký và khởi tạo nông trang.</p>
        </div>
      ) : (
        <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
          {filtered.map((t, idx) => {
            const tenantName = t.name || (t as any).companyName || 'Hợp tác xã nông nghiệp';
            const tenantCode = t.code || (t as any).subdomain || (t as any).taxCode || `HTX-${idx + 1}`;
            const farmCount = t.farmsCount ?? (t as any).stats?.totalFarms ?? 0;
            const userCount = t.usersCount ?? (t as any).stats?.activeUsers ?? 0;
            return (
              <div key={t.tenantId || idx} className="p-5 bg-white border border-slate-200 rounded-xl space-y-4 shadow-xs hover:border-[#119653]/40 transition-all">
                <div className="flex items-start justify-between">
                  <div>
                    <span className="text-[10px] font-mono font-bold px-2 py-0.5 rounded bg-emerald-50 text-emerald-800 border border-emerald-200">
                      {tenantCode}
                    </span>
                    <h3 className="text-base font-bold text-slate-900 mt-1.5">{tenantName}</h3>
                  </div>
                  <StatusBadge status={t.status || 'ACTIVE'} />
                </div>

                <div className="space-y-1.5 text-xs text-slate-600">
                  <div className="flex items-center gap-2 text-slate-600">
                    <MapPin size={14} className="text-[#119653] shrink-0" />
                    <span className="truncate">{t.address || 'Chưa cập nhật địa chỉ'}</span>
                  </div>
                  <div className="flex items-center gap-1.5 text-slate-600">
                    <Mail size={13} /> <span>{t.email || 'Chưa cập nhật email'}</span>
                  </div>
                </div>

                <div className="pt-3 border-t border-slate-100 flex items-center justify-between text-xs">
                  <div className="flex items-center gap-3">
                    <span className="text-slate-500">Trang trại: <strong className="text-slate-900">{farmCount}</strong></span>
                    <span className="text-slate-500">Tài khoản: <strong className="text-slate-900">{userCount}</strong></span>
                  </div>
                </div>
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
};
