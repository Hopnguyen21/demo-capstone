import React, { useState, useEffect, useRef } from 'react';
import { useNavigate } from 'react-router-dom';
import { useAuth } from '@/app/providers/AuthContext';
import { UserProfileModal } from '../profile/UserProfileModal';
import { UserRole, Alert } from '../../types';
import { alertService, supportService, notificationService, NotificationItem, isAuthenticated, zoneContractService } from '../../services';
import { fetchBusinessParameters, FALLBACK_BUSINESS_PARAMETERS } from '../../services/businessParameters';
import {
  Sprout, Bell, LogOut, User,
  ChevronDown, Check, ExternalLink, Clock,
  Menu, X
} from 'lucide-react';

interface TopbarProps {
  onToggleMobileMenu?: () => void;
  isMobileMenuOpen?: boolean;
}

export const Topbar: React.FC<TopbarProps> = ({ onToggleMobileMenu, isMobileMenuOpen }) => {
  const { user, role, logout, selectedFarmId, farms } = useAuth();
  const activeFarmId = user?.farmId || selectedFarmId || farms[0]?.farmId || '';
  const navigate = useNavigate();
  const [showNotificationMenu, setShowNotificationMenu] = useState(false);
  const [showProfileModal, setShowProfileModal] = useState(false);
  const [showUserMenu, setShowUserMenu] = useState(false);
  const userMenuRef = useRef<HTMLDivElement>(null);
  const [alerts, setAlerts] = useState<Alert[]>([]);
  const [notifications, setNotifications] = useState<NotificationItem[]>([]);
  const [unreadCount, setUnreadCount] = useState<number>(0);
  const [liveToast, setLiveToast] = useState<NotificationItem | null>(null);
  const knownNotifIdsRef = useRef<Set<string>>(new Set());
  const isFirstFetchRef = useRef<boolean>(true);

  const notificationRef = useRef<HTMLDivElement>(null);

  // Close menus when clicking outside
  useEffect(() => {
    const handleClickOutside = (event: MouseEvent) => {
      if (notificationRef.current && !notificationRef.current.contains(event.target as Node)) {
        setShowNotificationMenu(false);
      }
      if (userMenuRef.current && !userMenuRef.current.contains(event.target as Node)) {
        setShowUserMenu(false);
      }
    };

    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        setShowNotificationMenu(false);
        setShowUserMenu(false);
      }
    };

    document.addEventListener('mousedown', handleClickOutside);
    document.addEventListener('keydown', handleKeyDown);
    return () => {
      document.removeEventListener('mousedown', handleClickOutside);
      document.removeEventListener('keydown', handleKeyDown);
    };
  }, []);

  const fetchNotifications = async () => {
    if (!isAuthenticated()) {
      setNotifications([]);
      setUnreadCount(0);
      return;
    }
    try {
      const bizParams = await fetchBusinessParameters().catch(() => FALLBACK_BUSINESS_PARAMETERS);
      const warningDays = bizParams.contractExpiryWarningDays || 30;
      const [list, count, expContracts] = await Promise.all([
        notificationService.getNotifications(undefined, 1, 15).catch(() => []),
        notificationService.getUnreadCount().catch(() => 0),
        role !== 'FARMER' ? zoneContractService.getExpiringContracts(undefined, warningDays).catch(() => []) : Promise.resolve([]),
      ]);
      const currentAlerts = activeFarmId && role !== 'PLATFORM_TECHNICIAN'
        ? await alertService.getAlerts(activeFarmId).catch(() => [])
        : [];
      setAlerts(Array.isArray(currentAlerts) ? currentAlerts : []);

      // Deduplicate contracts by contractNumber and only show actively expiring ones (0 to warningDays)
      const validContracts = Array.from(
        new Map(
          (expContracts || [])
            .filter((c: any) => c.daysRemaining >= 0 && c.daysRemaining <= warningDays)
            .map((c: any) => [c.contractNumber || c.contractId, c])
        ).values()
      );

      const contractNotifs: NotificationItem[] = validContracts.map((c: any) => ({
        notificationId: `contract-${c.contractId}`,
        userId: user?.userId || '',
        title: `⚠️ Hợp đồng [${c.contractNumber}] sắp hết hạn`,
        message: `Phân khu: ${c.zoneName} (${c.farmName}). Hạn kết thúc: ${c.endDate} (còn ${c.daysRemaining} ngày). Nhấn để gia hạn ngay.`,
        type: 'Alert' as const,
        severity: c.daysRemaining <= 7 ? 'Critical' : 'Warning',
        isRead: false,
        createdAtUtc: new Date().toISOString(),
        targetUrl: '/owner/farms',
      }));

      const notificationList = Array.isArray(list) ? list : [];
      const notificationReferences = new Set(notificationList.map((n: any) => String(n.referenceId || '')));
      const alertNotifs: NotificationItem[] = (Array.isArray(currentAlerts) ? currentAlerts : [])
        .filter((a: any) => String(a.status).toUpperCase() === 'OPEN' && !notificationReferences.has(String(a.alertId)))
        .map((a: any) => ({
          notificationId: `alert-${a.alertId}`,
          userId: user?.userId || '',
          title: a.title || 'Cảnh báo vi khí hậu',
          message: a.message || 'Zone đang có cảnh báo cần xử lý.',
          type: 'Alert' as const,
          severity: a.severity === 'CRITICAL' ? 'Critical' : 'Warning',
          isRead: false,
          createdAtUtc: a.triggeredAt || new Date().toISOString(),
          targetUrl: role === 'FARMER' ? '/farmer/alerts' : '/owner/alerts',
          referenceId: a.alertId,
        }));

      const combined = [...contractNotifs, ...alertNotifs, ...notificationList];
      setNotifications(combined);
      // Alerts that are still OPEN may be synthesized from the alert endpoint
      // when the notification row is missing. Count them in the bell badge too;
      // otherwise the list contains a warning while the badge misleadingly
      // stays unchanged.
      const unreadAlertFallbacks = alertNotifs.filter(n => !n.isRead).length;
      setUnreadCount(count + contractNotifs.length + unreadAlertFallbacks);

      // Phát hiện thông báo phân công việc mới để hiện toast pop-up
      if (!isFirstFetchRef.current) {
        const brandNew = combined.find(
          n => !n.isRead && !knownNotifIdsRef.current.has(n.notificationId)
        );
        if (brandNew) {
          setLiveToast(brandNew);
        }
      }
      isFirstFetchRef.current = false;
      combined.forEach(n => knownNotifIdsRef.current.add(n.notificationId));
    } catch {
      // Fallback
    }
  };

  const resolveTargetUrl = (n: NotificationItem): string => {
    // Phiếu xuất kho mở trang phiếu theo vai trò (thông báo cũ lưu nhầm trang Kho của KTV).
    if ((n as any).type === 'StockOut') return role === 'PLATFORM_ADMIN' ? '/admin/stock-outs' : '/technician/stock-outs';
    if (n.targetUrl) return n.targetUrl;
    if (n.type === 'Task') return `/farmer/tasks${(n as any).referenceId ? `?taskId=${(n as any).referenceId}` : ''}`;
    if (n.type === 'Service') return `/technician/dashboard${(n as any).referenceId ? `?requestId=${(n as any).referenceId}` : ''}`;
    if (n.type === 'IoT') return '/technician/inventory';
    if (n.type === 'Contract') return '/owner/farms';
    return role === 'FARMER' ? '/farmer/tasks' : role === 'PLATFORM_TECHNICIAN' ? '/technician/dashboard' : '/owner/alerts';
  };

  useEffect(() => {
    if (!liveToast) return;
    const timer = setTimeout(() => {
      setLiveToast(null);
    }, 7000);
    return () => clearTimeout(timer);
  }, [liveToast]);

  useEffect(() => {
    fetchNotifications();
    const interval = setInterval(fetchNotifications, 15000);
    const handleRefresh = () => fetchNotifications();
    window.addEventListener('notification-refresh', handleRefresh);
    return () => {
      clearInterval(interval);
      window.removeEventListener('notification-refresh', handleRefresh);
    };
  }, [user, activeFarmId]);

  const activeAlerts = alerts.filter(a => a.status === 'OPEN');

  const roleLabels: Record<UserRole, { label: string; color: string }> = {
    PLATFORM_ADMIN: { label: 'Platform Admin', color: 'bg-rose-50 text-rose-700 border-rose-200' },
    PLATFORM_TECHNICIAN: { label: 'Technician', color: 'bg-sky-50 text-sky-700 border-sky-200' },
    FARM_OWNER: { label: 'Farm Owner', color: 'bg-emerald-50 text-emerald-800 border-emerald-200' },
    FARMER: { label: 'Farm Worker', color: 'bg-amber-50 text-amber-800 border-amber-200' },
  };

  const handleLogout = async () => {
    await logout();
    navigate('/login');
  };

  const handleLogoClick = () => {
    if (!user || !isAuthenticated()) {
      navigate('/');
    } else {
      switch (role) {
        case 'PLATFORM_ADMIN':
          navigate('/admin/dashboard');
          break;
        case 'PLATFORM_TECHNICIAN':
          navigate('/technician/dashboard');
          break;
        case 'FARM_OWNER':
          navigate('/owner/dashboard');
          break;
        case 'FARMER':
          navigate('/farmer/home');
          break;
        default:
          navigate('/owner/dashboard');
          break;
      }
    }
  };

  return (
    <header className="sticky top-0 z-40 w-full h-16 bg-[#119653] text-white border-b border-[#0e8046] px-3 sm:px-4 flex items-center justify-between shadow-md">
      {/* Left section: Hamburger (mobile), Logo & Farm Selector */}
      <div className="flex items-center gap-2.5 sm:gap-6">
        {onToggleMobileMenu && (
          <button
            onClick={onToggleMobileMenu}
            className="p-2 rounded-xl bg-white/15 hover:bg-white/25 active:scale-95 text-white lg:hidden transition-all border border-white/20"
            aria-label="Toggle navigation menu"
          >
            {isMobileMenuOpen ? <X size={20} /> : <Menu size={20} />}
          </button>
        )}
        <div
          onClick={handleLogoClick}
          className="flex items-center gap-2 sm:gap-2.5 cursor-pointer hover:opacity-90 active:scale-[0.98] transition-all select-none group"
          title={!user || !isAuthenticated() ? 'Về Trang chủ' : 'Về Trang tổng quan'}
          role="button"
          tabIndex={0}
          onKeyDown={(e) => {
            if (e.key === 'Enter' || e.key === ' ') {
              e.preventDefault();
              handleLogoClick();
            }
          }}
        >
          <div className="p-1.5 sm:p-2 rounded-xl bg-white/20 border border-white/30 text-white shadow-xs shrink-0 group-hover:bg-white/25 transition-colors">
            <Sprout size={20} className="sm:w-[22px] sm:h-[22px]" />
          </div>
          <div>
            <span className="font-bold text-sm sm:text-base tracking-tight text-white flex items-center gap-1.5">
              SmartFarm
            </span>
            <p className="text-[10px] text-emerald-100/90 hidden sm:block">Nền tảng Nông nghiệp Thông minh</p>
          </div>
        </div>
      </div>

      {/* Right section: Weather, Notifications, Dev Role Switcher, Profile */}
      <div className="flex items-center gap-1.5 sm:gap-3">

        {/* Notifications Bell */}
        <div className="relative" ref={notificationRef}>
          <button
            onClick={() => setShowNotificationMenu(!showNotificationMenu)}
            className="relative p-2 rounded-lg bg-[#0e8046] border border-[#14a85e] text-white hover:bg-[#0c733f] transition-colors"
            title="Thông báo"
          >
            <Bell size={17} />
            {(unreadCount > 0 || activeAlerts.length > 0) && (
              <span className="absolute -top-1 -right-1 flex h-4 min-w-4 px-1 items-center justify-center rounded-full bg-rose-500 text-[10px] font-bold text-white shadow-xs">
                {unreadCount > 0 ? unreadCount : activeAlerts.length}
              </span>
            )}
          </button>

          {/* Notifications Dropdown */}
          {showNotificationMenu && (
            <div className="absolute right-0 mt-2 w-[420px] sm:w-[460px] max-w-[calc(100vw-1.5rem)] bg-white border border-slate-200/90 rounded-2xl shadow-2xl p-4 z-50 text-slate-800 animate-in fade-in zoom-in-95">
              <div className="flex items-center justify-between pb-3 border-b border-slate-100 mb-3">
                <span className="text-sm font-bold text-slate-900 flex items-center gap-2">
                  <div className="p-1 rounded-lg bg-emerald-50 text-[#119653]">
                    <Bell size={16} />
                  </div>
                  Thông báo & Cảnh báo
                  {unreadCount > 0 && (
                    <span className="bg-rose-100 text-rose-700 text-xs px-2 py-0.5 rounded-full font-bold ml-1">
                      {unreadCount} mới
                    </span>
                  )}
                </span>
                {unreadCount > 0 && (
                  <button
                    onClick={async () => {
                      try {
                        await notificationService.markAllAsRead();
                        fetchNotifications();
                      } catch {
                        // Ignore transient error
                      }
                    }}
                    className="text-xs text-[#119653] font-semibold hover:underline flex items-center gap-1 hover:text-[#0c733f] transition-colors"
                  >
                    <Check size={13} /> Đã đọc tất cả
                  </button>
                )}
              </div>

              <div className="space-y-2.5 max-h-[380px] overflow-y-auto pr-1">
                {/* Real Notifications from Backend */}
                {notifications.length > 0 ? (
                  notifications.map((n) => (
                    <div
                      key={n.notificationId}
                      onClick={async () => {
                        if (!n.isRead && !n.notificationId.startsWith('contract-') && !n.notificationId.startsWith('alert-')) {
                          await notificationService.markAsRead(n.notificationId).catch(() => null);
                        }
                        setShowNotificationMenu(false);
                        const target = resolveTargetUrl(n);
                        if (target) navigate(target);
                      }}
                      className={`p-3 rounded-xl border text-xs cursor-pointer transition-all hover:shadow-sm ${n.isRead
                        ? 'bg-slate-50/70 border-slate-200/60 opacity-80'
                        : 'bg-emerald-50/40 border-emerald-200/90 font-medium'
                        } hover:bg-emerald-50/80`}
                    >
                      <div className="flex items-start justify-between gap-2">
                        <span className="font-semibold text-slate-900 text-[13px] leading-snug">{n.title}</span>
                        <span
                          className={`text-[10px] px-2 py-0.5 rounded-full font-semibold shrink-0 uppercase tracking-wider ${n.severity === 'Critical'
                            ? 'bg-rose-100 text-rose-700 border border-rose-200'
                            : n.severity === 'Warning'
                              ? 'bg-amber-100 text-amber-700 border border-amber-200'
                              : 'bg-slate-100 text-slate-700 border border-slate-200'
                            }`}
                        >
                          {n.type}
                        </span>
                      </div>
                      <p className="text-xs text-slate-600 mt-1.5 leading-relaxed">{n.message}</p>
                      <div className="flex items-center justify-between text-[11px] text-slate-400 mt-2 pt-1 border-t border-slate-100/80">
                        <span className="flex items-center gap-1.5">
                          <Clock size={12} className="text-slate-400" />
                          {new Date(n.createdAtUtc).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}{' '}
                          {new Date(n.createdAtUtc).toLocaleDateString()}
                        </span>
                        {n.targetUrl ? (
                          <span className="text-[#119653] font-bold text-[10px] flex items-center gap-1 hover:underline">
                            Mở đối tượng <ExternalLink size={10} />
                          </span>
                        ) : !n.isRead ? (
                          <span className="text-[#119653] font-bold text-[10px] flex items-center gap-1"><span className="h-1.5 w-1.5 rounded-full bg-[#119653]"></span>Mới</span>
                        ) : null}
                      </div>
                    </div>
                  ))
                ) : (
                  /* Fallback to system alerts if notifications table has no items yet */
                  alerts.length > 0 ? (
                    alerts.map((a) => (
                      <div key={a.alertId} className="p-2.5 rounded-lg bg-slate-50 border border-slate-200/80 text-xs">
                        <div className="flex items-center justify-between font-semibold text-rose-600">
                          <span>{a.title}</span>
                          <span className="text-[9px] bg-rose-100 text-rose-700 px-1 py-0.2 rounded font-medium">{a.severity}</span>
                        </div>
                        <p className="text-[11px] text-slate-600 mt-1 leading-snug">{a.message}</p>
                        <span className="text-[9px] text-slate-400 block mt-1">{a.triggeredAt}</span>
                      </div>
                    ))
                  ) : (
                    <div className="text-center py-6 text-slate-400 text-xs">Không có thông báo nào</div>
                  )
                )}
              </div>

              {/* Footer: View All Alerts */}
              <div className="pt-2.5 mt-2 border-t border-slate-100 flex items-center justify-between">
                <span className="text-[11px] text-slate-400">Hiển thị {notifications.length} thông báo gần nhất</span>
                <button
                  onClick={() => {
                    setShowNotificationMenu(false);
                    navigate(role === 'FARMER' ? '/farmer/tasks' : role === 'PLATFORM_TECHNICIAN' ? '/technician/dashboard' : '/owner/alerts');
                  }}
                  className="text-xs font-semibold text-[#119653] hover:underline flex items-center gap-1 hover:text-[#0c733f] transition-colors"
                >
                  {role === 'FARMER' ? 'Xem danh sách công việc' : role === 'PLATFORM_TECHNICIAN' ? 'Xem điều hành kỹ thuật' : 'Xem tất cả cảnh báo'} <ExternalLink size={11} />
                </button>
              </div>
            </div>
          )}
        </div>


        {/* User Avatar & Profile Dropdown */}
        <div className="relative pl-2 border-l border-white/20" ref={userMenuRef}>
          <button
            onClick={() => setShowUserMenu(!showUserMenu)}
            className="flex items-center gap-2 p-1 rounded-xl hover:bg-[#0e8046] transition-colors text-left focus:outline-none"
            title="Tài khoản & Hồ sơ cá nhân"
          >
            <div className="hidden lg:flex flex-col text-right">
              <span className="text-xs font-semibold leading-tight text-white max-w-[140px] truncate">
                {user?.fullName || 'Người dùng'}
              </span>
              <span className="text-[10px] text-emerald-100/80 leading-tight max-w-[140px] truncate">
                {user?.email || ''}
              </span>
            </div>
            <div className="w-8 h-8 rounded-full bg-white/20 border border-white/30 flex items-center justify-center text-white font-bold text-xs shadow-xs">
              {user?.fullName?.charAt(0)?.toUpperCase() || 'U'}
            </div>
            <ChevronDown size={13} className="text-emerald-200 hidden sm:block" />
          </button>

          {showUserMenu && (
            <div className="absolute right-0 mt-2 w-64 max-w-[calc(100vw-1.5rem)] bg-white border border-slate-200 rounded-2xl shadow-2xl p-2.5 z-50 animate-in fade-in zoom-in-95 text-slate-800">
              <div className="p-2 border-b border-slate-100 mb-1.5">
                <p className="font-bold text-xs text-slate-900 truncate">{user?.fullName || 'Người dùng'}</p>
                <p className="text-[11px] text-slate-500 truncate">{user?.email}</p>
                <span className="inline-block mt-1.5 px-2 py-0.5 rounded text-[10px] font-semibold bg-emerald-50 text-[#119653] border border-emerald-200">
                  {roleLabels[role]?.label || role}
                </span>
              </div>

              <button
                onClick={() => {
                  setShowUserMenu(false);
                  setShowProfileModal(true);
                }}
                className="w-full text-left px-3 py-2 rounded-xl text-xs font-medium hover:bg-emerald-50 text-slate-700 hover:text-[#119653] flex items-center gap-2.5 transition-colors"
              >
                <User size={15} className="text-slate-500" />
                <span>Hồ sơ cá nhân &amp; Đổi mật khẩu</span>
              </button>

              <div className="h-px bg-slate-100 my-1" />

              <button
                onClick={() => {
                  setShowUserMenu(false);
                  handleLogout();
                }}
                className="w-full text-left px-3 py-2 rounded-xl text-xs font-medium hover:bg-rose-50 text-rose-600 flex items-center gap-2.5 transition-colors"
              >
                <LogOut size={15} className="text-rose-500" />
                <span>Đăng xuất khỏi hệ thống</span>
              </button>
            </div>
          )}
        </div>
      </div>
      <UserProfileModal isOpen={showProfileModal} onClose={() => setShowProfileModal(false)} />

      {/* Live Toast Popup for Newly Assigned Work */}
      {liveToast && (
        <div className="fixed top-20 right-4 z-50 w-96 max-w-[calc(100vw-2rem)] bg-white text-slate-900 rounded-2xl shadow-2xl border-2 border-[#119653] p-4 animate-in slide-in-from-top-4 duration-300">
          <div className="flex items-start justify-between gap-3">
            <div className="flex items-start gap-3">
              <div className="p-2 rounded-xl bg-emerald-500 text-white shrink-0 mt-0.5">
                <Bell size={18} className="animate-bounce" />
              </div>
              <div>
                <div className="flex items-center gap-2">
                  <span className="font-bold text-xs uppercase tracking-wider text-emerald-700 bg-emerald-50 px-2 py-0.5 rounded-full border border-emerald-200">
                    {liveToast.type === 'Task' ? 'Công việc mới' : liveToast.type === 'Service' ? 'Yêu cầu kỹ thuật' : 'Thông báo mới'}
                  </span>
                  <span className="text-[10px] text-slate-400">Vừa xong</span>
                </div>
                <h4 className="font-bold text-sm text-slate-900 mt-1 leading-snug">{liveToast.title}</h4>
                <p className="text-xs text-slate-600 mt-1 leading-relaxed line-clamp-2">{liveToast.message}</p>
                <div className="flex items-center gap-2 mt-3">
                  <button
                    onClick={async () => {
                      if (!liveToast.isRead && !liveToast.notificationId.startsWith('contract-')) {
                        await notificationService.markAsRead(liveToast.notificationId).catch(() => null);
                      }
                      const dest = resolveTargetUrl(liveToast);
                      setLiveToast(null);
                      if (dest) navigate(dest);
                    }}
                    className="px-3 py-1.5 rounded-lg bg-[#119653] hover:bg-[#0e8046] text-white text-xs font-bold flex items-center gap-1 shadow-xs transition-colors"
                  >
                    Xem ngay <ExternalLink size={12} />
                  </button>
                  <button
                    onClick={() => setLiveToast(null)}
                    className="px-2.5 py-1.5 rounded-lg bg-slate-100 hover:bg-slate-200 text-slate-600 text-xs font-medium transition-colors"
                  >
                    Bỏ qua
                  </button>
                </div>
              </div>
            </div>
            <button
              onClick={() => setLiveToast(null)}
              className="p-1 rounded-lg hover:bg-slate-100 text-slate-400 hover:text-slate-600 transition-colors"
            >
              <X size={16} />
            </button>
          </div>
        </div>
      )}
    </header>
  );
};
