import React, { useState, useEffect } from 'react';
import { Modal, Button, Input } from '../ui/BaseUI';
import { ZoneContract, ContractPackage, Bill } from '../../types';
import { zoneContractService, contractPackageService } from '../../services';
import { useBusinessParameters } from '../../services/businessParameters';
import { PayOSPaymentModal } from '../finance/PayOSPaymentModal';
import {
  RefreshCw, CheckCircle2, ArrowRight, Sparkles, PackageCheck,
  CreditCard, AlertCircle, Calendar, ShieldCheck
} from 'lucide-react';

interface ZoneContractRenewModalProps {
  isOpen: boolean;
  onClose: () => void;
  contract: ZoneContract | null;
  onSuccess: (updatedContract: ZoneContract) => void;
}

export const ZoneContractRenewModal: React.FC<ZoneContractRenewModalProps> = ({
  isOpen,
  onClose,
  contract,
  onSuccess,
}) => {
  const businessParams = useBusinessParameters();

  // Danh sách gói dịch vụ gia hạn
  const [packages, setPackages] = useState<ContractPackage[]>([]);
  const [loadingPackages, setLoadingPackages] = useState<boolean>(false);
  const [selectedPackageId, setSelectedPackageId] = useState<string>('');

  // Chính sách giảm giá / chiết khấu
  const isSecondPurchaseInTwoMonths = React.useMemo(() => {
    if (!contract) return false;
    const twoMonthsAgo = new Date();
    twoMonthsAgo.setDate(twoMonthsAgo.getDate() - 60);

    const dateStr = contract.createdAtUtc || contract.signedAtUtc || contract.startDate;
    if (!dateStr) return false;
    const d = new Date(dateStr);
    return !isNaN(d.getTime()) && d >= twoMonthsAgo;
  }, [contract]);

  const [discountPercent, setDiscountPercent] = useState<number>(
    isSecondPurchaseInTwoMonths ? businessParams.repeatPurchaseDiscountPercent : businessParams.renewalDiscountPercent
  );
  const [notes, setNotes] = useState<string>('');
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  const [step, setStep] = useState<'FORM' | 'CONFIRM'>('FORM');

  // Hóa đơn tạo ra cho lần gia hạn gói dịch vụ & modal thanh toán PayOS
  const [pendingBill, setPendingBill] = useState<Bill | null>(null);
  const [showPayOSModal, setShowPayOSModal] = useState<boolean>(false);

  useEffect(() => {
    if (!isOpen || !contract) return;
    setStep('FORM');
    setErrorMsg(null);
    setPendingBill(null);
    setShowPayOSModal(false);
    setLoadingPackages(true);
    contractPackageService
      .getAll(true, false)
      .then((list) => {
        const activeList = Array.isArray(list) ? list : [];
        setPackages(activeList);
        if (contract.contractPackageId && activeList.some((p) => p.id === contract.contractPackageId)) {
          setSelectedPackageId(contract.contractPackageId);
        } else if (activeList.length > 0) {
          setSelectedPackageId(activeList[0].id);
        } else {
          setSelectedPackageId('');
        }
      })
      .catch(() => {
        setPackages([]);
      })
      .finally(() => setLoadingPackages(false));
  }, [isOpen, contract?.id, contract?.contractPackageId]);

  useEffect(() => {
    setDiscountPercent(
      isSecondPurchaseInTwoMonths ? businessParams.repeatPurchaseDiscountPercent : businessParams.renewalDiscountPercent
    );
  }, [isSecondPurchaseInTwoMonths, businessParams.repeatPurchaseDiscountPercent, businessParams.renewalDiscountPercent]);

  const selectedPackage = packages.find((p) => p.id === selectedPackageId) || null;
  const monthsAdded = selectedPackage?.durationMonths || 0;

  const computedNewEndDate = React.useMemo(() => {
    if (!contract) return '';
    if (!selectedPackage) return contract.endDate;
    const today = new Date();
    const currentEnd = contract.endDate ? new Date(contract.endDate) : today;
    const base = currentEnd > today ? new Date(currentEnd) : new Date(today);
    base.setMonth(base.getMonth() + Math.max(1, selectedPackage.durationMonths));
    return base.toISOString().split('T')[0];
  }, [contract?.endDate, selectedPackage]);

  if (!contract) return null;

  const rawPackagePrice = selectedPackage ? Number(selectedPackage.price || 0) : 0;
  const calculatedDiscount = Math.round(rawPackagePrice * (discountPercent / 100));
  const finalRenewalTotal = Math.max(0, rawPackagePrice - calculatedDiscount);

  const handleProceedToPayment = async () => {
    if (!selectedPackage) {
      setErrorMsg('Vui lòng chọn một gói dịch vụ để gia hạn.');
      return;
    }

    setIsSubmitting(true);
    setErrorMsg(null);
    try {
      const res = await zoneContractService.requestPackageRenewal(contract.id, {
        contractPackageId: selectedPackage.id,
        discountPercent,
        discountAmount: calculatedDiscount,
        paymentMethod: 'PayOS (VietQR)',
        notes: notes.trim() || undefined,
      });

      if (res?.bill?.status === 'Paid' || res?.bill?.remainingAmount <= 0 || finalRenewalTotal === 0) {
        alert(`🎉 Gia hạn gói dịch vụ "${selectedPackage.packageName}" thành công! Thời hạn mới đến ${res.proposedEndDate}.`);
        onSuccess(res.contract || contract);
        onClose();
        return;
      }

      if (res?.bill) {
        setPendingBill(res.bill);
        setShowPayOSModal(true);
      } else {
        setErrorMsg('Không nhận được thông tin hóa đơn thanh toán từ hệ thống.');
      }
    } catch (err: any) {
      setErrorMsg(err?.response?.data?.detail || err?.response?.data?.message || err?.message || 'Không thể khởi tạo yêu cầu gia hạn gói dịch vụ.');
    } finally {
      setIsSubmitting(false);
    }
  };

  const handlePaymentSuccess = async () => {
    setShowPayOSModal(false);
    try {
      const refreshed = await zoneContractService.getContractById(contract.id);
      alert(`🎉 Thanh toán hoàn tất! Hợp đồng #${contract.contractNumber} đã được gia hạn gói "${selectedPackage?.packageName}" đến ngày ${refreshed?.endDate || computedNewEndDate}.`);
      onSuccess(refreshed || contract);
    } catch {
      onSuccess(contract);
    }
    onClose();
  };

  const handleClosePayOSWithoutPaying = () => {
    setShowPayOSModal(false);
    if (pendingBill) {
      setErrorMsg(`Hóa đơn gia hạn #${pendingBill.billCode} đã được tạo (Chờ thanh toán). Hợp đồng chỉ được gia hạn thời hạn mới sau khi hoàn tất thanh toán tại mục Hóa đơn.`);
    }
  };

  return (
    <>
      <Modal
        isOpen={isOpen && !showPayOSModal}
        onClose={onClose}
        title={`🔄 Gia Hạn Gói Dịch Vụ Hợp Đồng #${contract.contractNumber}`}
        size="lg"
      >
        <div className="space-y-4 text-xs text-slate-700">
          {/* Info summary */}
          <div className="p-3.5 bg-amber-50 border border-amber-200 rounded-xl space-y-1 text-amber-950">
            <div className="flex items-center justify-between font-bold">
              <span className="flex items-center gap-1.5">
                <RefreshCw size={14} className="text-amber-700" />
                Gia hạn gói dịch vụ cho Zone: <strong>{contract.zoneName}</strong> ({contract.farmName})
              </span>
              <span className="font-mono text-xs">{contract.contractNumber}</span>
            </div>
            <div className="flex flex-wrap justify-between gap-2 text-[11px] text-amber-900/80 pt-1">
              <span>
                Gói hiện tại: <strong>{contract.contractPackageName || 'Chưa gắn gói'}</strong>
              </span>
              <span>
                Hạn hiện tại: <strong className="font-mono">{contract.endDate}</strong>
              </span>
            </div>
          </div>

          {isSecondPurchaseInTwoMonths && (
            <div className="p-3.5 bg-gradient-to-r from-amber-500/15 via-orange-500/10 to-amber-500/5 border-2 border-amber-400 rounded-xl space-y-1 text-amber-950 shadow-xs">
              <div className="flex items-center justify-between">
                <div className="flex items-center gap-1.5 font-bold text-amber-950 text-xs">
                  <Sparkles size={16} className="text-amber-600" />
                  <span>ƯU ĐÃI TÁI KÝ / MUA LẦN 2 TRONG 2 THÁNG</span>
                </div>
                <span className="px-2.5 py-0.5 rounded-full bg-amber-500 text-white font-extrabold text-xs">
                  -{businessParams.repeatPurchaseDiscountPercent}% CHIẾT KHẤU
                </span>
              </div>
              <p className="text-[11px] text-amber-900">
                Hợp đồng kích hoạt trong 60 ngày gần đây, tự động áp dụng mức ưu đãi <strong>{businessParams.repeatPurchaseDiscountPercent}%</strong> trên giá gói dịch vụ.
              </p>
            </div>
          )}

          {errorMsg && (
            <div className="p-3 bg-rose-50 border border-rose-200 text-rose-800 rounded-xl flex items-start gap-2">
              <AlertCircle size={16} className="shrink-0 mt-0.5 text-rose-600" />
              <span>{errorMsg}</span>
            </div>
          )}

          {step === 'FORM' ? (
            <div className="space-y-4">
              {/* 1. Chọn Gói dịch vụ gia hạn */}
              <div className="space-y-2">
                <div className="flex items-center justify-between">
                  <label className="font-bold text-slate-800 text-xs flex items-center gap-1.5">
                    <PackageCheck size={15} className="text-emerald-600" />
                    1. Chọn Gói Dịch Vụ Gia Hạn *
                  </label>
                  {selectedPackage && (
                    <span className="text-[11px] text-emerald-700 font-medium">
                      Thời hạn mới: <strong className="font-mono">{computedNewEndDate}</strong> (+{monthsAdded} tháng)
                    </span>
                  )}
                </div>

                {loadingPackages ? (
                  <div className="p-4 text-center text-slate-500 bg-slate-50 rounded-xl border border-slate-200">
                    Đang tải danh sách gói dịch vụ...
                  </div>
                ) : packages.length === 0 ? (
                  <div className="p-4 text-center text-amber-800 bg-amber-50 rounded-xl border border-amber-200">
                    Chưa có gói dịch vụ nào đang hoạt động. Vui lòng liên hệ Quản trị viên để cấu hình gói dịch vụ.
                  </div>
                ) : (
                  <div className="grid grid-cols-1 sm:grid-cols-2 gap-2.5">
                    {packages.map((pkg) => {
                      const isSelected = pkg.id === selectedPackageId;
                      const isCurrent = pkg.id === contract.contractPackageId;
                      return (
                        <button
                          key={pkg.id}
                          type="button"
                          onClick={() => setSelectedPackageId(pkg.id)}
                          className={`p-3.5 rounded-xl border text-left transition-all cursor-pointer space-y-1.5 ${
                            isSelected
                              ? 'bg-emerald-50 border-[#119653] ring-2 ring-emerald-500/25 shadow-xs'
                              : 'bg-white border-slate-200 hover:border-emerald-300 hover:bg-slate-50/70'
                          }`}
                        >
                          <div className="flex items-start justify-between gap-2">
                            <div className="font-bold text-slate-900 text-xs flex items-center gap-1.5 flex-wrap">
                              <span>{pkg.packageName}</span>
                              {isCurrent && (
                                <span className="text-[10px] px-1.5 py-0.5 rounded bg-sky-100 text-sky-800 font-semibold">
                                  Gói hiện tại
                                </span>
                              )}
                            </div>
                            <span className="px-2 py-0.5 rounded-full text-[10px] font-bold bg-emerald-100 text-emerald-800 shrink-0">
                              +{pkg.durationMonths} tháng
                            </span>
                          </div>
                          {pkg.description && (
                            <p className="text-[11px] text-slate-500 line-clamp-2">{pkg.description}</p>
                          )}
                          <div className="pt-1 flex items-center justify-between border-t border-slate-100">
                            <span className="text-[10px] text-slate-500">Tối đa {pkg.maxZones} Zone</span>
                            <span className="font-mono font-black text-emerald-700 text-sm">
                              {Number(pkg.price || 0).toLocaleString('vi-VN')} đ
                            </span>
                          </div>
                        </button>
                      );
                    })}
                  </div>
                )}
              </div>

              {/* 2. Tổng hợp thanh toán */}
              {selectedPackage && (
                <div className="p-4 bg-white border-2 border-amber-300 rounded-xl space-y-2 shadow-xs">
                  <h5 className="font-bold text-amber-950 flex items-center justify-between border-b border-amber-100 pb-1.5">
                    <span>CHI TIẾT THANH TOÁN GIA HẠN GÓI DỊCH VỤ</span>
                    <span className="text-[10px] text-slate-400 font-mono">Đơn vị: VNĐ</span>
                  </h5>
                  <div className="space-y-1.5">
                    <div className="flex justify-between text-slate-600">
                      <span>Gói dịch vụ chọn:</span>
                      <strong className="text-slate-900">{selectedPackage.packageName} (+{monthsAdded} tháng)</strong>
                    </div>
                    <div className="flex justify-between text-slate-600">
                      <span>Thời hạn sử dụng mới sau thanh toán:</span>
                      <span className="font-mono font-bold text-emerald-700">{computedNewEndDate}</span>
                    </div>
                    <div className="flex justify-between text-slate-600">
                      <span>Giá gói dịch vụ:</span>
                      <span className="font-mono">{rawPackagePrice.toLocaleString('vi-VN')} đ</span>
                    </div>
                    <div className="flex justify-between text-indigo-800 font-semibold">
                      <span>Ưu đãi chiết khấu gia hạn ({discountPercent}%):</span>
                      <span className="font-mono">-{calculatedDiscount.toLocaleString('vi-VN')} đ</span>
                    </div>
                    <div className="flex justify-between font-bold text-slate-900 text-sm pt-1.5 border-t border-slate-200">
                      <span>TỔNG TIỀN CẦN THANH TOÁN:</span>
                      <span className="font-mono text-emerald-700 text-base">{finalRenewalTotal.toLocaleString('vi-VN')} VNĐ</span>
                    </div>
                  </div>
                </div>
              )}

              {/* Ghi chú */}
              <div>
                <label className="block text-[11px] font-bold text-slate-700 mb-1">Ghi chú gia hạn (tùy chọn):</label>
                <Input
                  value={notes}
                  onChange={(e) => setNotes(e.target.value)}
                  placeholder="Nhập ghi chú cho hóa đơn gia hạn gói dịch vụ..."
                />
              </div>

              <div className="p-3 bg-emerald-50/70 border border-emerald-200 rounded-xl flex items-start gap-2 text-[11px] text-emerald-900">
                <ShieldCheck size={16} className="text-emerald-700 shrink-0 mt-0.5" />
                <span>
                  Hợp đồng sẽ tự động cộng thêm thời hạn và kích hoạt gói dịch vụ mới ngay sau khi giao dịch thanh toán qua <strong>PayOS (VietQR)</strong> hoàn tất.
                </span>
              </div>

              <div className="flex justify-end gap-2 pt-2 border-t border-slate-200">
                <Button size="sm" variant="outline" onClick={onClose} disabled={isSubmitting}>
                  Hủy bỏ
                </Button>
                <Button
                  size="sm"
                  onClick={() => setStep('CONFIRM')}
                  disabled={!selectedPackage || isSubmitting}
                  className="bg-amber-600 hover:bg-amber-700 text-white font-bold"
                >
                  Tiếp tục Thanh toán <ArrowRight size={14} className="ml-1" />
                </Button>
              </div>
            </div>
          ) : (
            /* STEP 2: REVIEW & CREATE PAYMENT */
            <div className="space-y-4">
              <div className="p-4 bg-emerald-50 border border-emerald-300 rounded-xl space-y-3">
                <h4 className="font-bold text-emerald-950 text-sm flex items-center gap-2">
                  <CreditCard size={18} className="text-emerald-600" />
                  Xác Nhận Gia Hạn Gói Dịch Vụ & Thanh Toán
                </h4>

                <div className="p-3 bg-white border border-emerald-200 rounded-lg space-y-2 text-xs">
                  <div className="flex justify-between">
                    <span className="text-slate-500">Hợp đồng:</span>
                    <strong className="font-mono">{contract.contractNumber}</strong>
                  </div>
                  <div className="flex justify-between">
                    <span className="text-slate-500">Gói dịch vụ gia hạn:</span>
                    <strong className="text-emerald-800">{selectedPackage?.packageName} (+{monthsAdded} tháng)</strong>
                  </div>
                  <div className="flex justify-between">
                    <span className="text-slate-500">Hạn hiện tại:</span>
                    <span className="font-mono">{contract.endDate}</span>
                  </div>
                  <div className="flex justify-between bg-amber-50 p-1.5 rounded font-bold text-amber-950">
                    <span className="flex items-center gap-1"><Calendar size={13} /> Hạn mới sau thanh toán:</span>
                    <span className="font-mono text-sm">{computedNewEndDate}</span>
                  </div>
                  <div className="flex justify-between text-indigo-700">
                    <span>Chiết khấu ưu đãi ({discountPercent}%):</span>
                    <span className="font-mono font-bold">-{calculatedDiscount.toLocaleString('vi-VN')} đ</span>
                  </div>
                  <div className="flex justify-between text-base font-bold text-emerald-800 pt-1 border-t border-slate-200">
                    <span>Số tiền thanh toán:</span>
                    <span className="font-mono">{finalRenewalTotal.toLocaleString('vi-VN')} VNĐ</span>
                  </div>
                </div>
              </div>

              <div className="flex justify-between items-center pt-2 border-t border-slate-200">
                <Button size="sm" variant="outline" onClick={() => setStep('FORM')} disabled={isSubmitting}>
                  ← Chọn lại gói
                </Button>
                <Button
                  size="sm"
                  onClick={handleProceedToPayment}
                  disabled={isSubmitting || !selectedPackage}
                  className="bg-emerald-600 hover:bg-emerald-700 text-white font-bold shadow-md"
                >
                  <CreditCard size={14} className="mr-1.5" />
                  {isSubmitting ? 'Đang tạo hóa đơn...' : 'Thanh toán qua PayOS (VietQR)'}
                </Button>
              </div>
            </div>
          )}
        </div>
      </Modal>

      <PayOSPaymentModal
        isOpen={showPayOSModal}
        onClose={handleClosePayOSWithoutPaying}
        bill={pendingBill}
        onPaymentSuccess={handlePaymentSuccess}
      />
    </>
  );
};
