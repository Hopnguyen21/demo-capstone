import { PageHeader, pageTitleClassName } from "../../components/ui/PageHeader";
import React, { useEffect, useMemo, useState } from "react";
import { CheckCircle2, CloudDownload, ExternalLink, Search, XCircle } from "lucide-react";
import { firmwareService, FirmwareReleaseView } from "../../services";
import { Button, Modal } from "../../components/ui/BaseUI";

const pageSize = 10;

const statusLabel: Record<string, string> = { Imported: "Đã import", PendingReview: "Chờ duyệt", Approved: "Đã duyệt", Denied: "Từ chối", Deprecated: "Ngừng dùng", Revoked: "Thu hồi" };
const statusTone: Record<string, string> = { Approved: "bg-emerald-50 text-emerald-700 border-emerald-200", PendingReview: "bg-amber-50 text-amber-700 border-amber-200", Denied: "bg-rose-50 text-rose-700 border-rose-200", Deprecated: "bg-slate-100 text-slate-600 border-slate-200", Imported: "bg-blue-50 text-blue-700 border-blue-200" };
const sourcePath = (target: string) => target.includes("ESP32") ? "esp32-gateway" : "arduino-nano-node";
const sourceUrl = (release: FirmwareReleaseView) => { const repo = (release.sourceRepository || "").replace(/\/releases\/tag\/.*$/, "").replace(/\/$/, ""); return repo && release.gitTag ? `${repo}/tree/${release.gitTag}/${sourcePath(release.hardwareTarget)}` : repo || "#"; };

export const FirmwareRegistryPage: React.FC = () => {
  const [items, setItems] = useState<FirmwareReleaseView[]>([]); const [query, setQuery] = useState(""); const [target, setTarget] = useState("ALL"); const [status, setStatus] = useState("ALL"); const [selected, setSelected] = useState<FirmwareReleaseView | null>(null); const [error, setError] = useState(""); const [notice, setNotice] = useState(""); const [busy, setBusy] = useState(false);
  const load = async () => { try { setItems(await firmwareService.listReleases()); setError(""); } catch (e: any) { setError(e?.response?.data?.detail || "Không tải được Firmware Registry."); } };
  const [page, setPage] = useState(1);
  const [approvalChecksum, setApprovalChecksum] = useState("");
  const openRelease = (release: FirmwareReleaseView) => {
    setApprovalChecksum("");
    setError("");
    setSelected(release);
  };
  useEffect(() => { void load(); }, []);
  const filtered = useMemo(() => items.filter(x => (target === "ALL" || x.hardwareTarget === target) && (status === "ALL" || x.status === status) && `${x.version} ${x.hardwareTarget} ${x.gitTag} ${x.commitSha}`.toLowerCase().includes(query.toLowerCase())), [items, query, target, status]);
  const totalPages = Math.max(1, Math.ceil(filtered.length / pageSize));
  const currentPage = Math.min(page, totalPages);
  const pageStart = (currentPage - 1) * pageSize;
  const pageItems = filtered.slice(pageStart, pageStart + pageSize);

  const sync = async () => { setBusy(true); setError(""); setNotice(""); try { const imported = await firmwareService.syncFromGitHub(); await load(); setNotice(`Đã đồng bộ ${Array.isArray(imported) ? imported.length : 0} bản ghi từ GitHub Releases.`); } catch (e: any) { setError(e?.response?.data?.detail || e?.message || "Không đồng bộ được GitHub Releases."); } finally { setBusy(false); } };
  const changeStatus = async (release: FirmwareReleaseView, next: string) => {
    const checksum = next === "Approved" ? release.artifactSha256 || approvalChecksum.trim() : undefined;
    if (next === "Approved" && !checksum) return;
    try {
      await firmwareService.setStatus(release.id, next, checksum);
      setSelected(null);
      await load();
    } catch (e: any) {
      setError(e?.response?.data?.detail || e?.message || "Không cập nhật được trạng thái.");
    }
  };
  return <div className="space-y-6">
    <PageHeader>
      <h1 className={pageTitleClassName}>Firmware</h1>
      <Button onClick={() => void sync()} disabled={busy} className="bg-indigo-600 text-white">
        <CloudDownload size={16}/>{busy ? "Đang đồng bộ..." : "Đồng bộ GitHub"}
      </Button>
    </PageHeader>
    {notice && <div className="rounded-xl border border-emerald-200 bg-emerald-50 p-3 text-sm text-emerald-700">{notice}</div>}{error && !selected && <div className="rounded-xl border border-rose-200 bg-rose-50 p-3 text-sm text-rose-700">{error}</div>}
    <div className="grid grid-cols-2 lg:grid-cols-4 gap-3"><div className="rounded-2xl border bg-white p-4"><div className="text-xs text-slate-500">Tổng release</div><div className="mt-1 text-2xl font-bold text-slate-900">{items.length}</div></div><div className="rounded-2xl border bg-white p-4"><div className="text-xs text-slate-500">Đã duyệt</div><div className="mt-1 text-2xl font-bold text-emerald-600">{items.filter(x => x.status === "Approved").length}</div></div><div className="rounded-2xl border bg-white p-4"><div className="text-xs text-slate-500">Chờ duyệt</div><div className="mt-1 text-2xl font-bold text-amber-600">{items.filter(x => x.status === "PendingReview").length}</div></div><div className="rounded-2xl border bg-white p-4"><div className="text-xs text-slate-500">ESP32 / Node</div><div className="mt-1 text-2xl font-bold text-indigo-600">{items.filter(x => x.hardwareTarget.includes("ESP32")).length} / {items.filter(x => !x.hardwareTarget.includes("ESP32")).length}</div></div></div>
    <div className="rounded-2xl border bg-white p-4"><div className="flex flex-col gap-3 lg:flex-row"><label className="relative flex-1"><Search size={16} className="absolute left-3 top-3 text-slate-400"/><input value={query} onChange={e => { setQuery(e.target.value); setPage(1); }} placeholder="Tìm theo version, tag, commit..." className="w-full rounded-xl border border-slate-200 py-2.5 pl-9 pr-3 text-sm outline-none focus:border-indigo-400"/></label><div className="flex gap-2"><select value={target} onChange={e => { setTarget(e.target.value); setPage(1); }} className="rounded-xl border border-slate-200 px-3 text-sm"><option value="ALL">Tất cả hardware</option><option value="ESP32_GATEWAY_RUNTIME">ESP32 Gateway Runtime</option><option value="ESP32_GATEWAY_BOOTSTRAP">ESP32 Bootstrap</option><option value="ARDUINO_NANO_NODE">Arduino Nano Node</option></select><select value={status} onChange={e => { setStatus(e.target.value); setPage(1); }} className="rounded-xl border border-slate-200 px-3 text-sm"><option value="ALL">Tất cả trạng thái</option>{Object.entries(statusLabel).map(([k, v]) => <option key={k} value={k}>{v}</option>)}</select></div></div></div>
    <div className="overflow-hidden rounded-2xl border bg-white"><div className="overflow-x-auto"><table className="w-full text-sm"><thead className="bg-slate-50 text-left text-xs uppercase text-slate-500"><tr>{["Hardware", "Version", "Nguồn", "Artifact", "Trạng thái", ""].map(x => <th key={x} className="px-5 py-3">{x}</th>)}</tr></thead><tbody>{pageItems.map(x => <tr key={x.id} className="border-t hover:bg-slate-50"><td className="px-5 py-4"><div className="font-semibold text-slate-800">{x.hardwareTarget}</div><div className="text-xs text-slate-400">Protocol {x.protocolVersion}</div></td><td className="px-5 py-4"><div className="font-mono font-bold text-indigo-700">v{x.version}</div><div className="text-xs text-slate-400">{x.gitTag || x.commitSha || "Chưa có tag"}</div></td><td className="px-5 py-4">{x.sourceRepository ? <a href={sourceUrl(x)} target="_blank" rel="noreferrer" className="inline-flex items-center gap-1 text-indigo-600 hover:underline">Source <ExternalLink size={13}/></a> : "—"}</td><td className="px-5 py-4">{x.artifactUrl ? <a href={x.artifactUrl} target="_blank" rel="noreferrer" className="inline-flex items-center gap-1 text-blue-600 hover:underline">Mở file <ExternalLink size={13}/></a> : "—"}</td><td className="px-5 py-4"><span className={`rounded-full border px-2.5 py-1 text-xs font-semibold ${statusTone[x.status] || "bg-slate-50 text-slate-600 border-slate-200"}`}>{statusLabel[x.status] || x.status}</span></td><td className="px-5 py-4 text-right"><button onClick={() => openRelease(x)} className="rounded-lg border px-3 py-1.5 text-xs font-semibold text-slate-700 hover:border-indigo-300 hover:text-indigo-700">Chi tiết</button></td></tr>)}{filtered.length === 0 && <tr><td colSpan={6} className="p-12 text-center text-slate-500">Không có release phù hợp bộ lọc.</td></tr>}</tbody></table></div>
      {filtered.length > 0 && (
        <nav aria-label="Phân trang firmware" className="flex flex-wrap items-center justify-between gap-3 border-t px-5 py-3 text-sm">
          <span className="text-slate-600">{pageStart + 1}–{pageStart + pageItems.length} / {filtered.length} kết quả</span>
          {totalPages > 1 && (
            <div className="flex items-center gap-3">
              <button type="button" disabled={currentPage === 1} onClick={() => setPage(currentPage - 1)}
                className="rounded-lg border px-3 py-1.5 font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-40">Trước</button>
              <span aria-live="polite" className="tabular-nums text-slate-600">Trang {currentPage} / {totalPages}</span>
              <button type="button" disabled={currentPage === totalPages} onClick={() => setPage(currentPage + 1)}
                className="rounded-lg border px-3 py-1.5 font-medium text-slate-700 hover:bg-slate-50 disabled:opacity-40">Sau</button>
            </div>
          )}
        </nav>
      )}
    </div>
    <Modal isOpen={Boolean(selected)} onClose={() => setSelected(null)} title={selected ? `Firmware v${selected.version}` : "Firmware"} size="lg">{selected && <div className="space-y-4"><div className="grid grid-cols-2 gap-3">{[["Hardware", selected.hardwareTarget], ["Protocol", selected.protocolVersion], ["Git tag", selected.gitTag || "—"], ["Commit", selected.commitSha || "—"], ["SHA-256", selected.artifactSha256 || "Chưa có"], ["Trạng thái", statusLabel[selected.status] || selected.status]].map(([k, v]) => <div key={k} className="rounded-xl bg-slate-50 p-3"><div className="text-xs text-slate-500">{k}</div><div className="mt-1 break-all text-sm font-semibold text-slate-800">{v}</div></div>)}</div>{selected.status === "PendingReview" && !selected.artifactSha256 && (
      <label className="block text-sm font-medium text-slate-700">
        SHA-256 của firmware
        <input
          value={approvalChecksum}
          onChange={e => setApprovalChecksum(e.target.value)}
          placeholder="64 ký tự hex"
          className="mt-1 block w-full rounded-xl border border-slate-200 px-3 py-2 font-mono"
        />
      </label>
    )}{error && <p role="alert" className="text-sm text-rose-700">{error}</p>}{selected.releaseNotes && <div className="rounded-xl border border-indigo-100 bg-indigo-50 p-3 text-sm text-indigo-900">{selected.releaseNotes}</div>}<div className="flex flex-wrap justify-end gap-2 border-t pt-4"><button onClick={() => setSelected(null)} className="rounded-xl border px-4 py-2 text-sm">Đóng</button>{selected.status === "PendingReview" && <><Button onClick={() => void changeStatus(selected, "Denied")} className="bg-rose-600 text-white"><XCircle size={15}/> Từ chối</Button><Button disabled={!selected.artifactSha256 && !/^[a-f0-9]{64}$/i.test(approvalChecksum.trim())} onClick={() => void changeStatus(selected, "Approved")} className="bg-emerald-600 text-white"><CheckCircle2 size={15}/> Duyệt release</Button></>}{selected.status === "Approved" && <Button onClick={() => void changeStatus(selected, "Deprecated")} className="bg-amber-500 text-white">Ngừng sử dụng</Button>}</div></div>}</Modal>
  </div>;
};
