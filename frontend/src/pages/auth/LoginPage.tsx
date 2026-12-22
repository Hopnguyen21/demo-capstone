import React, { useState, useEffect } from 'react';
import { useNavigate, useLocation, Link } from 'react-router-dom';
import { useAuth } from '@/app/providers/AuthContext';
import { UserRole } from '../../types';
import {
  Sprout, ShieldCheck, ArrowRight, KeyRound,
  Mail, AlertCircle, Loader2, Eye, EyeOff, CheckCircle2
} from 'lucide-react';
import { Button, Input } from '../../components/ui/BaseUI';
import { extractApiError } from '../../services';
import { ForgotPasswordModal } from '../../components/auth/ForgotPasswordModal';

export const LoginPage: React.FC = () => {
  const { login } = useAuth();
  const navigate = useNavigate();
  const location = useLocation();

  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [loading, setLoading] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [successMessage, setSuccessMessage] = useState<string | null>(null);
  const [isForgotPasswordOpen, setIsForgotPasswordOpen] = useState(false);

  useEffect(() => {
    const state = location.state as { registeredEmail?: string; message?: string } | null;
    if (state?.registeredEmail) {
      setEmail(state.registeredEmail);
      setPassword('');
      setSuccessMessage('Đăng ký tài khoản thành công! Hãy nhập mật khẩu của bạn để đăng nhập.');
    } else if (state?.message) {
      setSuccessMessage(state.message);
    }
  }, [location.state]);

  const navigateForRole = (role: UserRole) => {
    switch (role) {
      case 'PLATFORM_ADMIN': navigate('/admin/dashboard'); break;
      case 'PLATFORM_TECHNICIAN': navigate('/technician/dashboard'); break;
      case 'FARM_OWNER': navigate('/owner/dashboard'); break;
      case 'FARMER': navigate('/farmer/home'); break;
      default: navigate('/owner/dashboard');
    }
  };

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setLoading(true);
    setErrorMessage(null);
    setSuccessMessage(null);
    try {
      const loggedUser = await login(email, password);
      navigateForRole(loggedUser.role);
    } catch (err) {
      setErrorMessage(extractApiError(err) || 'Đăng nhập thất bại. Vui lòng kiểm tra email và mật khẩu.');
    } finally {
      setLoading(false);
    }
  };


  const handleQuickLogin = async (demoEmail: string, demoPassword: string) => {
    if (loading) return;
    setEmail(demoEmail);
    setPassword(demoPassword);
    setLoading(true);
    setErrorMessage(null);
    setSuccessMessage(null);
    try {
      const loggedUser = await login(demoEmail, demoPassword);
      navigateForRole(loggedUser.role);
    } catch (err) {
      setErrorMessage(extractApiError(err) || 'Đăng nhập thất bại. Vui lòng kiểm tra email và mật khẩu.');
    } finally {
      setLoading(false);
    }
  };

  const demoAccounts = [
    { label: 'Chủ trang trại', email: 'owner@smartfarm.demo' },
    { label: 'Nông dân', email: 'farmer@smartfarm.demo' },
    { label: 'Kỹ thuật viên', email: 'technician@smartfarm.demo' },
    { label: 'Quản trị viên', email: 'admin@smartfarm.demo' },
  ];

  // Ẩn tài khoản mẫu khi build phát hành thực tế; chỉ hiển thị ở môi trường dev hoặc khi bật VITE_SHOW_DEMO_ACCOUNTS=true.
  const viteEnv = (import.meta as unknown as { env?: Record<string, string | boolean | undefined> }).env;
  const showDemoAccounts = viteEnv?.VITE_SHOW_DEMO_ACCOUNTS !== undefined
    ? String(viteEnv.VITE_SHOW_DEMO_ACCOUNTS).toLowerCase() === 'true'
    : Boolean(viteEnv?.DEV);

  return (
    <div className="min-h-screen relative flex items-center justify-center p-3 sm:p-4 bg-slate-900 overflow-hidden">
      {/* Background landscape image with subtle dark overlay */}
      <div
        className="absolute inset-0 bg-cover bg-center bg-no-repeat transform scale-105 transition-transform duration-1000"
        style={{ backgroundImage: `url('/login-bg.jpg')` }}
      />
      <div className="absolute inset-0 bg-slate-900/40 backdrop-blur-[2px]" />

      {/* Main Login Card */}
      <div className="relative z-10 w-full max-w-4xl grid md:grid-cols-2 bg-white/95 backdrop-blur-md border border-white/40 rounded-3xl shadow-2xl overflow-hidden text-slate-800 ring-1 ring-black/10">
        {/* Left column: Branding & Feature summary */}
        <div className="p-5 sm:p-8 bg-gradient-to-br from-[#119653] via-emerald-700 to-emerald-800 text-white flex flex-col justify-between border-b md:border-b-0 md:border-r border-emerald-600/40">
          <div>
            <Link to="/" className="inline-flex items-center gap-3 cursor-pointer hover:opacity-90 active:scale-[0.98] transition-all select-none group" title="Về trang chủ">
              <div className="p-2 sm:p-2.5 rounded-xl bg-white/20 border border-white/30 text-white backdrop-blur-xs shrink-0 group-hover:bg-white/25 transition-colors">
                <Sprout size={24} className="sm:w-7 sm:h-7" />
              </div>
              <span className="font-bold text-lg sm:text-xl tracking-tight text-white">SmartFarm</span>
            </Link>

            <h1 className="mt-4 sm:mt-8 text-xl sm:text-2xl font-bold text-white leading-tight">
              Nền tảng Quản lý Nông nghiệp Thông minh Tích hợp AI
            </h1>
            <p className="mt-2 sm:mt-3 text-xs text-emerald-100/90 leading-relaxed">
              Hệ thống giám sát nông trại thông minh kết hợp cảm biến ngoài trời, tự động điều chỉnh tưới tiêu theo từng giai đoạn cây trồng và Trợ lý AI tư vấn canh tác.
            </p>

            <div className="mt-4 sm:mt-8 space-y-2.5 sm:space-y-3 hidden sm:block">
              <div className="flex items-center gap-2.5 text-xs text-emerald-100">
                <ShieldCheck size={16} className="text-emerald-300 shrink-0" />
                <span>Dữ liệu từng trang trại được tách biệt và bảo mật tuyệt đối</span>
              </div>
              <div className="flex items-center gap-2.5 text-xs text-emerald-100">
                <ShieldCheck size={16} className="text-emerald-300 shrink-0" />
                <span>Tự động điều chỉnh nhiệt độ, độ ẩm phù hợp với từng loại cây trồng</span>
              </div>
              <div className="flex items-center gap-2.5 text-xs text-emerald-100">
                <ShieldCheck size={16} className="text-emerald-300 shrink-0" />
                <span>Trợ lý AI tư vấn kỹ thuật canh tác theo tiêu chuẩn VietGAP/GlobalGAP</span>
              </div>
            </div>
          </div>

          <div className="mt-8 pt-4 border-t border-emerald-600/40 text-[11px] text-emerald-200/80">
            SmartFarm &copy; 2026 · Nền tảng Nông nghiệp Thông minh.
          </div>
        </div>

        {/* Right column: Form & Quick Role Switcher */}
        <div className="p-5 sm:p-8 flex flex-col justify-between bg-white">
          <div>
            <div className="flex items-center justify-between gap-2">
              <div>
                <h2 className="text-lg font-bold text-slate-900">Đăng nhập Hệ thống</h2>
                <p className="text-xs text-slate-500 mt-0.5">Nhập tài khoản của bạn để truy cập không gian làm việc</p>
              </div>
              <Link
                to="/register"
                className="text-xs font-semibold text-[#119653] hover:underline shrink-0"
              >
                Đăng ký ngay
              </Link>
            </div>

            {successMessage && (
              <div className="mt-4 p-3 bg-emerald-50 border border-emerald-200 rounded-lg text-xs text-emerald-800 flex items-start gap-2">
                <CheckCircle2 size={16} className="shrink-0 mt-0.5 text-[#119653]" />
                <span>{successMessage}</span>
              </div>
            )}

            {errorMessage && (
              <div className="mt-4 p-3 bg-rose-50 border border-rose-200 rounded-lg text-xs text-rose-700 flex items-start gap-2">
                <AlertCircle size={16} className="shrink-0 mt-0.5 text-rose-500" />
                <span>{errorMessage}</span>
              </div>
            )}

            <form onSubmit={handleSubmit} className="mt-5 space-y-4">
              <div>
                <label htmlFor="login-email" className="block text-xs font-medium text-slate-700 mb-1">Email / Tên đăng nhập</label>
                <div className="relative">
                  <Mail size={15} className="absolute left-3 top-1/2 -translate-y-1/2 text-slate-400" aria-hidden="true" />
                  <Input
                    id="login-email"
                    type="email"
                    autoComplete="email"
                    value={email}
                    onChange={(e) => setEmail(e.target.value)}
                    className="pl-9 text-xs"
                    placeholder="tenban@example.com"
                    required
                  />
                </div>
              </div>

              <div>
                <label htmlFor="login-password" className="block text-xs font-medium text-slate-700 mb-1">Mật khẩu</label>
                <div className="relative">
                  <KeyRound size={15} className="absolute left-3 top-1/2 -translate-y-1/2 text-slate-400" aria-hidden="true" />
                  <Input
                    id="login-password"
                    type={showPassword ? 'text' : 'password'}
                    autoComplete="current-password"
                    value={password}
                    onChange={(e) => setPassword(e.target.value)}
                    className="pl-9 pr-10 text-xs"
                    placeholder="Mật khẩu của bạn..."
                    required
                  />
                  <button
                    type="button"
                    aria-label={showPassword ? 'Ẩn mật khẩu' : 'Hiện mật khẩu'}
                    aria-pressed={showPassword}
                    onClick={() => setShowPassword(!showPassword)}
                    className="absolute right-1.5 top-1/2 -translate-y-1/2 p-2 rounded-lg text-slate-500 hover:text-slate-700 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-emerald-600"
                  >
                    {showPassword ? <EyeOff size={15} aria-hidden="true" /> : <Eye size={15} aria-hidden="true" />}
                  </button>
                </div>
              </div>

              <div className="flex items-center justify-end text-xs text-slate-500">
                <button
                  type="button"
                  onClick={() => setIsForgotPasswordOpen(true)}
                  className="text-amber-700 font-semibold hover:underline hover:text-amber-800"
                >
                  Quên mật khẩu?
                </button>
              </div>

              <Button type="submit" disabled={loading} className="w-full mt-2 bg-[#119653] hover:bg-emerald-700 text-white font-bold flex items-center justify-center gap-2 py-2.5 shadow-md shadow-emerald-700/20">
                {loading ? (
                  <>
                    <Loader2 size={16} className="animate-spin" /> Đang xác thực...
                  </>
                ) : (
                  <>
                    Đăng nhập ngay <ArrowRight size={16} className="ml-1" />
                  </>
                )}
              </Button>
            </form>

            {showDemoAccounts && (
              <div className="mt-5 pt-4 border-t border-slate-100">
                <div className="text-[11px] font-semibold uppercase tracking-wide text-slate-500 mb-2">
                  Tài khoản mẫu (đăng nhập nhanh)
                </div>
                <div className="grid grid-cols-1 sm:grid-cols-2 gap-2">
                  {demoAccounts.map((acc) => (
                    <button
                      key={acc.email}
                      type="button"
                      disabled={loading}
                      onClick={() => handleQuickLogin(acc.email, 'Demo@12345')}
                      className="flex flex-col items-start p-2.5 rounded-xl border border-slate-200 bg-slate-50/70 hover:bg-emerald-50 hover:border-emerald-300 transition-colors text-left disabled:opacity-50 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-emerald-600"
                    >
                      <span className="text-xs font-semibold text-slate-800 truncate w-full">{acc.label}</span>
                      <span className="text-[10px] text-slate-500 truncate w-full mt-0.5">{acc.email}</span>
                    </button>
                  ))}
                </div>
              </div>
            )}
          </div>


        </div>
      </div>
      <ForgotPasswordModal
        isOpen={isForgotPasswordOpen}
        onClose={() => setIsForgotPasswordOpen(false)}
        onSuccessReset={(resetEmail) => {
          setEmail(resetEmail);
          setPassword('');
          setSuccessMessage('Đặt lại mật khẩu thành công! Hãy nhập mật khẩu mới để đăng nhập.');
        }}
      />
    </div>
  );
};
