import { PageHeader, pageTitleClassName } from "../../components/ui/PageHeader";
import React, { useState, useEffect, useRef, useMemo } from 'react';
import { useNavigate } from 'react-router-dom';
import { 
  Bot, 
  Send, 
  CheckCircle2, 
  XCircle, 
  Sparkles, 
  Sprout, 
  ShieldAlert,
  Lock, 
  Cpu, 
  Clock, 
  RefreshCw, 
  Trash2, 
  BookOpen,
  Droplets,
  Terminal,
  ChevronDown,
  ChevronUp,
  Copy,
  Check,
  FileCode,
  Gauge,
  ClipboardList,
  Database,
  ExternalLink,
  FileText,
  Layers,
  Radio
  ,Plus, History as HistoryIcon
} from 'lucide-react';
import { Button, Input } from '../../components/ui/BaseUI';
import { aiService, controlService, knowledgeService, zoneService } from '../../services';
import { useAuth } from '@/app/providers/AuthContext';

const COMMAND_LABEL: Record<string, string> = {
  Pending: 'Lệnh đang chờ gửi',
  Sent: 'Đã gửi lệnh, chờ thiết bị xác nhận',
  Acknowledged: 'Thiết bị đã xác nhận lệnh',
  Failed: 'Gửi lệnh thất bại',
  TimedOut: 'Thiết bị không xác nhận trước thời hạn',
  Cancelled: 'Lệnh đã bị hủy',
};

/** Helper loại bỏ mã ID kỹ thuật (GUID / UUID / ID thiết bị) và các số 0 thừa phần thập phân khỏi câu trả lời của AI */
const cleanTechnicalIds = (text?: string): string => {
  if (!text) return '';
  return text
    .replace(/\s*\((?:Mã\s*(?:ID|thiết bị)?|ID|ActuatorId)?:?\s*[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\)/gi, '')
    .replace(/(?:mã\s*(?:ID|thiết bị)?|ID\s*thiết\s*bị|thiết\s*bị\s*mã)?:?\s*[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}/gi, '')
    .replace(/[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}/g, '')
    .replace(/\(\s*\)/g, '')
    .replace(/\s{2,}/g, ' ')
    .trim();
};

/** Helper gom mapping các cấu trúc recommendation từ API / History / Ask về một card chuẩn */
const toRecommendationCard = (raw: any): any => {
  if (!raw) return undefined;
  const conf = typeof raw.confidence === 'number' 
    ? raw.confidence * 100 
    : (typeof raw.confidenceScore === 'number' 
        ? (raw.confidenceScore > 1 ? raw.confidenceScore : raw.confidenceScore * 100) 
        : 85);

  return {
    recommendationId: raw.recommendationId || raw.id,
    title: cleanTechnicalIds(raw.summary || raw.title || 'Khuyến nghị Vi khí hậu'),
    recommendationText: cleanTechnicalIds(raw.details || raw.summary || raw.recommendationText || ''),
    reasoning: cleanTechnicalIds(Array.isArray(raw.limitations)
      ? raw.limitations.join('; ')
      : (raw.reasoning || 'Dựa trên bối cảnh cảm biến và quy chuẩn VietGAP')),
    confidenceScore: Math.round(conf),
    status: (raw.status || 'READY').toUpperCase(),
    proposedAction: raw.proposedAction,
    proposedDurationSeconds: raw.proposedDurationSeconds,
    validUntilUtc: raw.validUntilUtc,
    sources: Array.isArray(raw.sources) && raw.sources.length > 0 ? raw.sources : undefined,
    commandStatus: raw.commandStatus,
    recommendationType: raw.recommendationType || 'NÔNG HỌC VIETGAP',
    contextSnapshotJson: raw.contextSnapshotJson
  };
};

const actionLabel = (action?: string) => {
  if (action === 'TurnOn') return 'Bật máy bơm tưới nước';
  if (action === 'TurnOff') return 'Tắt máy bơm tưới';
  return action || 'Điều khiển thiết bị';
};

/** Component hiển thị toàn bộ Log dữ liệu Backend gửi cho AI (Prompt XML, Cảm biến, Ngưỡng VietGAP, RAG passages) */
const AiPayloadLogViewer: React.FC<{ snapshotJson?: string }> = ({ snapshotJson }) => {
  const [isOpen, setIsOpen] = useState(false);
  const [activeTab, setActiveTab] = useState<'prompt' | 'telemetry' | 'requirements' | 'passages' | 'raw'>('prompt');
  const [copied, setCopied] = useState(false);

  if (!snapshotJson) return null;

  let data: any = null;
  try {
    data = typeof snapshotJson === 'string' ? JSON.parse(snapshotJson) : snapshotJson;
  } catch {
    return null;
  }

  const promptText = data?.Prompt || data?.prompt || '';
  const systemPrompt = data?.SystemPrompt || data?.systemPrompt || '';
  const context = data?.Context || data?.context || {};
  const passages = data?.Passages || data?.passages || [];
  const telemetry = context?.Telemetry || context?.telemetry || [];
  const requirements = context?.Requirements || context?.requirements || [];
  const actuators = context?.Actuators || context?.actuators || [];
  const weather = context?.Weather || context?.weather || {};

  const handleCopy = (text: string) => {
    navigator.clipboard.writeText(text);
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  };

  return (
    <div className="mt-2.5 pt-2 border-t border-slate-100">
      <div className="flex items-center justify-between">
        <button
          type="button"
          onClick={() => setIsOpen(!isOpen)}
          className="inline-flex items-center gap-1.5 px-2.5 py-1 text-[11px] font-semibold text-emerald-700 hover:text-emerald-800 bg-emerald-50 hover:bg-emerald-100/70 rounded-md border border-emerald-200 transition-colors shadow-2xs"
        >
          <Terminal size={12} className="text-emerald-600" />
          <span>Log dữ liệu BE gửi cho AI</span>
          {isOpen ? <ChevronUp size={12} /> : <ChevronDown size={12} />}
        </button>

        {isOpen && (
          <span className="text-[10px] text-slate-400 font-mono">
            {telemetry.length} cảm biến • {requirements.length} ngưỡng VietGAP • {passages.length} tài liệu RAG
          </span>
        )}
      </div>

      {isOpen && (
        <div className="mt-2.5 rounded-xl border border-slate-700 bg-slate-900 text-slate-100 overflow-hidden shadow-md text-[11px]">
          {/* Header tabs */}
          <div className="flex items-center justify-between bg-slate-950 px-3 py-1.5 border-b border-slate-800">
            <div className="flex items-center gap-1 overflow-x-auto py-0.5">
              <button
                type="button"
                onClick={() => setActiveTab('prompt')}
                className={`px-2.5 py-1 rounded text-[11px] font-medium flex items-center gap-1 transition-colors ${
                  activeTab === 'prompt' ? 'bg-emerald-700 text-white' : 'text-slate-400 hover:text-slate-200 hover:bg-slate-800'
                }`}
              >
                <FileCode size={12} /> XML Prompt
              </button>
              <button
                type="button"
                onClick={() => setActiveTab('telemetry')}
                className={`px-2.5 py-1 rounded text-[11px] font-medium flex items-center gap-1 transition-colors ${
                  activeTab === 'telemetry' ? 'bg-emerald-700 text-white' : 'text-slate-400 hover:text-slate-200 hover:bg-slate-800'
                }`}
              >
                <Gauge size={12} /> Cảm biến ({telemetry.length})
              </button>
              <button
                type="button"
                onClick={() => setActiveTab('requirements')}
                className={`px-2.5 py-1 rounded text-[11px] font-medium flex items-center gap-1 transition-colors ${
                  activeTab === 'requirements' ? 'bg-emerald-700 text-white' : 'text-slate-400 hover:text-slate-200 hover:bg-slate-800'
                }`}
              >
                <ClipboardList size={12} /> Ngưỡng VietGAP ({requirements.length})
              </button>
              <button
                type="button"
                onClick={() => setActiveTab('passages')}
                className={`px-2.5 py-1 rounded text-[11px] font-medium flex items-center gap-1 transition-colors ${
                  activeTab === 'passages' ? 'bg-emerald-700 text-white' : 'text-slate-400 hover:text-slate-200 hover:bg-slate-800'
                }`}
              >
                <BookOpen size={12} /> RAG VietGAP ({passages.length})
              </button>
              <button
                type="button"
                onClick={() => setActiveTab('raw')}
                className={`px-2.5 py-1 rounded text-[11px] font-medium flex items-center gap-1 transition-colors ${
                  activeTab === 'raw' ? 'bg-emerald-700 text-white' : 'text-slate-400 hover:text-slate-200 hover:bg-slate-800'
                }`}
              >
                Raw JSON
              </button>
            </div>

            <button
              type="button"
              onClick={() => handleCopy(activeTab === 'prompt' ? (promptText || JSON.stringify(data, null, 2)) : JSON.stringify(data, null, 2))}
              className="text-[10px] text-slate-300 hover:text-white bg-slate-800 hover:bg-slate-700 px-2 py-1 rounded flex items-center gap-1 shrink-0 transition-colors"
            >
              {copied ? <Check size={11} className="text-emerald-400" /> : <Copy size={11} />}
              <span>{copied ? 'Đã chép' : 'Sao chép'}</span>
            </button>
          </div>

          {/* Tab content */}
          <div className="p-3 max-h-72 overflow-y-auto font-mono text-[11px] leading-relaxed">
            {activeTab === 'prompt' && (
              <div className="space-y-3">
                {systemPrompt && (
                  <div>
                    <div className="text-[10px] text-emerald-400 font-sans font-bold uppercase tracking-wider mb-1">
                      System Instructions & Safety Rules:
                    </div>
                    <pre className="text-slate-300 bg-slate-950/80 p-2.5 rounded-lg border border-slate-800 whitespace-pre-wrap">
                      {systemPrompt}
                    </pre>
                  </div>
                )}
                <div>
                  <div className="text-[10px] text-sky-400 font-sans font-bold uppercase tracking-wider mb-1">
                    Structured Prompt (XML Data Payload gửi AI):
                  </div>
                  <pre className="text-emerald-300 bg-slate-950/80 p-2.5 rounded-lg border border-slate-800 whitespace-pre-wrap">
                    {promptText || 'Không có raw prompt string, xem tab Raw JSON.'}
                  </pre>
                </div>
              </div>
            )}

            {activeTab === 'telemetry' && (
              <div className="space-y-2">
                <div className="text-slate-400 font-sans text-[10px]">Dữ liệu đo đạc cảm biến thời gian thực tại Zone được đính kèm vào prompt:</div>
                <div className="grid grid-cols-1 sm:grid-cols-2 gap-2">
                  {telemetry.map((t: any, idx: number) => (
                    <div key={idx} className="bg-slate-950 p-2 rounded-lg border border-slate-800 flex items-center justify-between">
                      <div>
                        <div className="text-emerald-400 font-bold">{t.ParameterCode || t.parameterCode}</div>
                        <div className="text-[10px] text-slate-400">
                          {t.CapturedAtUtc || t.capturedAtUtc ? new Date(t.CapturedAtUtc || t.capturedAtUtc).toLocaleTimeString() : 'Vừa xong'}
                        </div>
                      </div>
                      <div className="text-right">
                        <div className="text-white font-bold">{t.Value ?? t.value} {t.Unit || t.unit}</div>
                        <span className={`text-[9px] px-1.5 py-0.5 rounded ${
                          (t.IsFresh ?? t.isFresh) ? 'bg-emerald-950 text-emerald-400 border border-emerald-800' : 'bg-amber-950 text-amber-400 border border-amber-800'
                        }`}>
                          {(t.IsFresh ?? t.isFresh) ? 'Tươi mới (Fresh)' : 'Cũ (Stale)'}
                        </span>
                      </div>
                    </div>
                  ))}
                </div>
              </div>
            )}

            {activeTab === 'requirements' && (
              <div className="space-y-2">
                <div className="text-slate-400 font-sans text-[10px]">Ngưỡng quy chuẩn VietGAP (TCVN 11892-1:2017) cho giai đoạn sinh trưởng hiện tại:</div>
                <div className="grid grid-cols-1 sm:grid-cols-2 gap-2">
                  {requirements.map((r: any, idx: number) => (
                    <div key={idx} className="bg-slate-950 p-2 rounded-lg border border-slate-800">
                      <div className="text-amber-400 font-bold">{r.ParameterCode || r.parameterCode}</div>
                      <div className="text-slate-300 text-[10px] flex justify-between mt-1">
                        <span>Min: <strong>{r.MinValue ?? r.minValue}</strong></span>
                        <span>Mục tiêu: <strong className="text-emerald-400">{r.TargetValue ?? r.targetValue}</strong></span>
                        <span>Max: <strong>{r.MaxValue ?? r.maxValue}</strong> ({r.Unit || r.unit})</span>
                      </div>
                    </div>
                  ))}
                </div>
              </div>
            )}

            {activeTab === 'passages' && (
              <div className="space-y-2 font-sans">
                <div className="text-slate-400 text-[10px]">Các đoạn trích tài liệu VietGAP được RAG truy vấn tự động và nạp vào prompt cho AI:</div>
                {passages.length === 0 ? (
                  <div className="p-3 bg-slate-950 rounded-lg border border-slate-800 text-slate-400 text-xs italic">
                    Không có trích đoạn nào từ kho tri thức RAG khớp với ngưỡng tương đồng cho câu hỏi này. AI sử dụng dữ liệu cảm biến thời gian thực và tiêu chuẩn vi khí hậu đã cấu hình trong hồ sơ mùa vụ.
                  </div>
                ) : (
                  passages.map((p: any, idx: number) => (
                    <div key={idx} className="bg-slate-950 p-2.5 rounded-lg border border-slate-800 space-y-1.5">
                      <div className="flex items-center justify-between text-[10px]">
                        <span className="font-bold text-emerald-400 flex items-center gap-1">
                          <BookOpen size={11} /> #{idx + 1} {p.DocumentTitle || p.documentTitle || p.Category || p.category}
                        </span>
                        <span className="text-slate-400 font-mono bg-slate-900 px-1.5 py-0.5 rounded border border-slate-800">
                          Độ tương đồng: {Math.round((p.SimilarityScore ?? p.similarityScore ?? 0.8) * 100)}%
                        </span>
                      </div>
                      {(p.AuthorOrganization || p.authorOrganization) && (
                        <div className="text-[10px] text-slate-400">
                          Đơn vị ban hành: <span className="text-slate-300 font-medium">{p.AuthorOrganization || p.authorOrganization}</span>
                        </div>
                      )}
                      <p className="text-slate-300 text-[11px] leading-relaxed bg-slate-900/80 p-2 rounded border border-slate-800/80 whitespace-pre-wrap">
                        {p.Content || p.content}
                      </p>
                    </div>
                  ))
                )}
              </div>
            )}

            {activeTab === 'raw' && (
              <pre className="text-slate-300 bg-slate-950/80 p-2.5 rounded-lg border border-slate-800 whitespace-pre-wrap overflow-x-auto text-[10px]">
                {JSON.stringify(data, null, 2)}
              </pre>
            )}
          </div>
        </div>
      )}
    </div>
  );
};

interface RagSourceCardProps {
  source: any;
  index: number;
}

const RagSourceCard: React.FC<RagSourceCardProps> = ({ source, index }) => {
  const navigate = useNavigate();
  const [isExpanded, setIsExpanded] = useState(false);
  const [isLoadingContent, setIsLoadingContent] = useState(false);
  const [detailContent, setDetailContent] = useState<string | null>(null);
  const [chunks, setChunks] = useState<any[]>([]);

  const title = typeof source === 'string' ? source : (source.title || source.name || 'Tài liệu VietGAP');
  const org = typeof source === 'object' ? (source.organization || source.authorOrganization) : undefined;
  const category = typeof source === 'object' ? source.category : undefined;
  const version = typeof source === 'object' ? (source.version || source.Version) : undefined;
  const standardCode = typeof source === 'object' ? (source.standardCode || source.StandardCode) : undefined;
  const similarity = typeof source === 'object' && source.similarity != null ? Math.round(source.similarity * 100) : undefined;
  const docId = typeof source === 'object' ? (source.documentId || source.DocumentId) : undefined;
  const snippet = typeof source === 'object' ? (source.contentSnippet || source.content) : undefined;
  // Trang và mục của đoạn được trích (SRS 3.4: trích nguồn tới mục liên quan).
  const location = typeof source === 'object'
    ? [source.pageNumber ? `Trang ${source.pageNumber}` : null, source.sectionTitle ? `Mục: ${source.sectionTitle}` : null].filter(Boolean).join(' · ')
    : '';

  // Chỉ hiển thị đoạn trích server gửi kèm câu trả lời: FarmOwner/Farmer không có quyền xem toàn văn tài liệu.
  const handleToggle = () => setIsExpanded(!isExpanded);

  return (
    <div className="bg-white/95 rounded-xl border border-emerald-200 shadow-xs overflow-hidden transition-all">
      <div 
        onClick={handleToggle}
        className="p-3 cursor-pointer hover:bg-emerald-50/60 flex flex-col gap-2 transition-colors"
      >
        <div className="flex items-start justify-between gap-3 text-xs md:text-sm">
          <span className="font-bold text-slate-800 flex items-center gap-2 leading-snug flex-wrap">
            <span className="text-emerald-700 font-mono font-bold bg-emerald-50 px-1.5 py-0.5 rounded border border-emerald-200">#{index + 1}</span>
            {standardCode && (
              <span className="text-blue-800 font-mono font-bold bg-blue-50 px-1.5 py-0.5 rounded border border-blue-200 text-xs">
                {standardCode}
              </span>
            )}
            {version && (
              <span className="text-cyan-800 font-mono font-bold bg-cyan-50 px-1.5 py-0.5 rounded border border-cyan-200 text-xs">
                {version}
              </span>
            )}
            <span className="text-slate-900">{title}</span>
          </span>
          {similarity != null && (
            <span className="text-emerald-800 font-mono font-bold bg-emerald-100/80 px-2.5 py-1 rounded-full border border-emerald-300 shrink-0 text-xs shadow-2xs">
              {similarity}% khớp
            </span>
          )}
        </div>

        <div className="flex items-center justify-between text-xs text-slate-600 flex-wrap gap-2 pt-0.5">
          <div className="flex items-center gap-2.5 flex-wrap">
            {location && <span className="font-semibold text-sky-700">{location}</span>}
            {org ? (
              <span className="font-medium text-slate-700">
                Tác giả / Nguồn: <strong className="text-slate-900">{org}</strong>
              </span>
            ) : (
              <span className="font-medium text-slate-500 italic">
                Nguồn: Cơ sở tri thức VietGAP SmartFarm
              </span>
            )}
            {category && (
              <span className="bg-slate-100 text-slate-700 px-2 py-0.5 rounded-md font-mono text-[11px] border border-slate-200 font-semibold">
                DM: {category}
              </span>
            )}
          </div>
          <button 
            type="button" 
            className="text-emerald-700 hover:text-emerald-900 font-bold flex items-center gap-1.5 text-xs py-0.5 px-1.5 rounded hover:bg-emerald-100/50 transition-colors"
          >
            {isExpanded ? (
              <>Thu gọn <ChevronUp size={14} /></>
            ) : (
              <>Xem trích đoạn tri thức <ChevronDown size={14} /></>
            )}
          </button>
        </div>
      </div>

      {isExpanded && (
        <div className="p-2.5 bg-slate-900 text-slate-200 border-t border-emerald-200/60 text-xs space-y-2">
          {/* Nội dung trích xuất từ tài liệu */}
          <div className="space-y-1">
            <div className="text-emerald-400 font-bold text-[11px] flex items-center justify-between">
              <span className="flex items-center gap-1.5">
                <BookOpen size={13} className="text-emerald-400" />
                <span>Trích đoạn tri thức VietGAP:</span>
              </span>
            </div>

            {isLoadingContent ? (
              <div className="p-3 rounded-lg bg-slate-950/60 flex items-center gap-2 text-slate-400 text-[11px]">
                <RefreshCw size={12} className="animate-spin text-emerald-400" />
                Đang nạp trích đoạn tiêu chuẩn từ Database...
              </div>
            ) : (snippet || detailContent || chunks.length > 0) ? (
              <div className="p-2.5 rounded-lg bg-slate-950/90 border border-slate-800 text-[11px] text-slate-200 leading-relaxed max-h-56 overflow-y-auto whitespace-pre-line font-sans">
                {snippet ? (
                  snippet
                ) : chunks.length > 0 ? (
                  chunks.map((chk, ci) => (
                    <div key={ci} className="mb-2.5 pb-2.5 border-b border-slate-800 last:border-b-0 last:mb-0">
                      <div className="text-[10px] font-bold text-emerald-400 mb-1 flex items-center justify-between">
                        <span>Đoạn #{chk.chunkIndex != null ? chk.chunkIndex + 1 : ci + 1}</span>
                        {chk.cropTags && <span className="text-slate-400 font-mono">Cây: {chk.cropTags}</span>}
                      </div>
                      <div className="text-slate-300">{chk.content}</div>
                    </div>
                  ))
                ) : (
                  detailContent
                )}
              </div>
            ) : (
              <div className="p-2.5 rounded-lg bg-slate-950/60 text-[11px] text-slate-400 italic">
                Quy trình tưới nhỏ giọt và dinh dưỡng VietGAP được quản trị viên đồng bộ trong kho tri thức hệ thống.
              </div>
            )}
          </div>

          <div className="pt-1.5 flex items-center justify-between border-t border-slate-800 text-[10px] text-slate-400">
            <span>
              Trạng thái tài liệu: <strong className="text-emerald-400">Đã được quản trị viên duyệt</strong>
            </span>
            {org && <span className="font-medium text-slate-300">Đơn vị ban hành: {org}</span>}
          </div>
        </div>
      )}
    </div>
  );
};

interface RagSourcesAccordionProps {
  sources: any[];
}

const RagSourcesAccordion: React.FC<RagSourcesAccordionProps> = ({ sources }) => {
  const [isOpen, setIsOpen] = useState(false);

  if (!sources || sources.length === 0) return null;

  return (
    <div className="mt-2.5 rounded-xl border border-emerald-200/90 overflow-hidden bg-emerald-50/60 shadow-2xs transition-all text-xs">
      <button
        type="button"
        onClick={() => setIsOpen(!isOpen)}
        className="w-full px-3 py-2 flex items-center justify-between font-semibold text-emerald-950 hover:bg-emerald-100/70 transition-colors cursor-pointer text-left"
        title="Nhấn để xem / ẩn tài liệu VietGAP tham chiếu"
      >
        <span className="flex items-center gap-1.5">
          <BookOpen size={14} className="text-emerald-700" />
          <span>Tài liệu VietGAP tham chiếu ({sources.length}):</span>
        </span>
        <div className="flex items-center gap-1.5">
          <span className="text-[10px] bg-emerald-100 text-emerald-800 px-2 py-0.5 rounded-full font-mono border border-emerald-300 font-bold">
            Nguồn đã duyệt
          </span>
          {isOpen ? <ChevronUp size={14} className="text-emerald-700" /> : <ChevronDown size={14} className="text-emerald-700" />}
        </div>
      </button>

      {isOpen && (
        <div className="p-2.5 pt-1.5 space-y-2 border-t border-emerald-200/70 animate-fadeIn bg-emerald-50/40">
          {sources.map((s: any, idx: number) => (
            <RagSourceCard key={idx} source={s} index={idx} />
          ))}
        </div>
      )}
    </div>
  );
};

export const AIAssistantPage: React.FC = () => {
  const navigate = useNavigate();
  const { user, zones, farms, selectedFarmId, setSelectedFarmId, selectedZoneId, setSelectedZoneId, refreshFarmsAndZones } = useAuth();
  const isPrivileged = user?.role === 'PLATFORM_ADMIN' || user?.role === 'PLATFORM_TECHNICIAN';
  const [isRefreshingZones, setIsRefreshingZones] = useState(false);
  const pollTimersRef = useRef<NodeJS.Timeout[]>([]);
  const [allZones, setAllZones] = useState<any[]>([]);

  useEffect(() => {
    let active = true;
    zoneService.getZones().then((res: any) => {
      if (!active) return;
      if (Array.isArray(res) && res.length > 0) {
        setAllZones(res);
      }
    }).catch(() => {});
    return () => { active = false; };
  }, []);

  const handleRefreshZones = async () => {
    setIsRefreshingZones(true);
    try {
      await refreshFarmsAndZones();
      const res = await zoneService.getZones().catch(() => []);
      if (Array.isArray(res) && res.length > 0) setAllZones(res);
    } finally {
      setIsRefreshingZones(false);
    }
  };

  useEffect(() => {
    if (zones.length === 0 && allZones.length === 0) {
      void handleRefreshZones();
    }
  }, []);

  const effectiveZones = useMemo(() => {
    if (allZones.length > 0) return allZones;
    return zones;
  }, [allZones, zones]);

  const zoneIdList = effectiveZones.map((z: any) => z.zoneId || z.id).filter(Boolean);
  const currentZoneId = (selectedZoneId && zoneIdList.includes(selectedZoneId))
    ? selectedZoneId
    : (zoneIdList[0] || '');
  
  const [aiContext, setAiContext] = useState<any>(null);
  const [loadingContext, setLoadingContext] = useState(false);
  const [messages, setMessages] = useState<any[]>([
    { messageId: 'm1', sender: 'AI', text: 'Xin chào! Tôi là Trợ lý AI Nông học VietGAP. Tôi có thể hỗ trợ bạn theo dõi vi khí hậu, tưới tiêu và phát hiện sâu bệnh.', timestamp: 'Hôm nay' }
  ]);
  const [showHistory, setShowHistory] = useState(false);
  const [conversations, setConversations] = useState<any[]>([]);
  const [activeConversationId, setActiveConversationId] = useState<string | null>(null);
  const [showRecommendations, setShowRecommendations] = useState(false);
  const [expandedRecommendationId, setExpandedRecommendationId] = useState<string | null>(null);
  const [inputText, setInputText] = useState('');
  const [recommendations, setRecommendations] = useState<any[]>([]);
  const [isSending, setIsSending] = useState(false);
  const [showNodeDetails, setShowNodeDetails] = useState(false);
  const [showSensorDetails, setShowSensorDetails] = useState(false);
  const messagesEndRef = React.useRef<HTMLDivElement>(null);
  const historyLoadSequenceRef = useRef(0);

  const scrollToBottom = () => {
    messagesEndRef.current?.scrollIntoView({ behavior: 'smooth' });
  };

  useEffect(() => {
    scrollToBottom();
  }, [messages, isSending]);

  useEffect(() => {
    let active = true;
    let contextTimer: any = null;
    if (currentZoneId) {
      historyLoadSequenceRef.current += 1;
      setActiveConversationId(null);
      setLoadingContext(true);
      setAiContext(null);
      // Immediately reset chat and recommendations to prevent showing old zone data
      setMessages([
        { messageId: 'm1', sender: 'AI', text: 'Xin chào! Tôi là Trợ lý AI Nông học VietGAP. Tôi có thể hỗ trợ bạn theo dõi vi khí hậu, tưới tiêu và phát hiện sâu bệnh.', timestamp: 'Hôm nay' }
      ]);
      setRecommendations([]);

      const loadContext = (isInitial = false) => {
        aiService.getContext(currentZoneId)
          .then(ctx => { if (active) setAiContext(ctx); })
          .catch(err => {
            console.error('Failed to load AI context:', err);
            if (active && isInitial) setAiContext(null);
          })
          .finally(() => { if (active && isInitial) setLoadingContext(false); });
      };

      loadContext(true);
      // Polling bối cảnh cảm biến mỗi 10 giây để đồng bộ với Bảng Điều khiển
      contextTimer = setInterval(() => loadContext(false), 10000);

      aiService.getMessages(currentZoneId)
        .then(hist => {
          if (!active) return;
          // The sidebar owns conversation history; keep the active chat isolated.
          const mapped = (Array.isArray(hist) ? hist : [])
            .filter((h: any) => h.isActionable && h.proposedAction &&
              (h.status === 'Ready' || h.status === 'READY') &&
              (!h.validUntilUtc || new Date(h.validUntilUtc).getTime() > Date.now()))
            .map(toRecommendationCard);
          setRecommendations(mapped);
        })
        .catch(() => {
          if (active) setRecommendations([]);
        });
      aiService.listConversations(currentZoneId).then((items: any[]) => { if (active) setConversations(items || []); }).catch(() => {});
    } else {
      setAiContext(null);
      setLoadingContext(false);
      setRecommendations([]);
    }
    return () => { 
      active = false; 
      if (contextTimer) clearInterval(contextTimer);
      pollTimersRef.current.forEach(clearTimeout);
      pollTimersRef.current = [];
    };
  }, [currentZoneId]);

  const handleNewChat = () => {
    if (!currentZoneId) return;
    historyLoadSequenceRef.current += 1;
    setActiveConversationId(null);
    setMessages([{ messageId: `new-${Date.now()}`, sender: 'AI', text: 'Cuộc trò chuyện mới đã sẵn sàng. Bạn muốn kiểm tra vấn đề nào trên phân khu này?', timestamp: new Date().toLocaleTimeString() }]);
    setRecommendations([]);
    setInputText('');
  };

  const openConversation = async (conversationId: string) => {
    if (!currentZoneId) return;
    const loadSequence = ++historyLoadSequenceRef.current;
    const zoneId = currentZoneId;
    const hist = await aiService.getConversationMessages(zoneId, conversationId);
    // Ignore an older history response if the user has opened another chat,
    // started a new one, or switched Zone while this request was in flight.
    if (loadSequence !== historyLoadSequenceRef.current) return;
    const items: any[] = [];
    // The API orders turns by the time the user submitted each question.
    // Recommendation timestamps can be later and may reorder the opening turn.
    (Array.isArray(hist) ? hist : []).forEach((h: any, idx: number) => {
      const ts = h.createdAtUtc ? new Date(h.createdAtUtc).toLocaleTimeString() : '';
      items.push({ messageId: `q-${idx}`, sender: 'USER', text: h.question, timestamp: ts });
      items.push({ messageId: `a-${idx}`, sender: 'AI', text: h.details || h.summary, timestamp: ts, recommendation: h.isActionable ? toRecommendationCard(h) : undefined });
    });
    setActiveConversationId(conversationId);
    setMessages(items.length ? items : [{ messageId: `empty-${conversationId}`, sender: 'AI', text: 'Bắt đầu cuộc trò chuyện này bằng cách gửi câu hỏi.', timestamp: '' }]);
  };

  const handleArchiveConversation = async (conversationId: string) => {
    if (!currentZoneId) return;
    const conversation = conversations.find((item: any) => item.id === conversationId);
    if (!window.confirm(`Xóa “${conversation?.title || 'cuộc trò chuyện này'}” khỏi lịch sử? Nội dung sẽ được lưu trữ, không xóa vĩnh viễn.`)) return;
    try {
      await aiService.archiveConversation(currentZoneId, conversationId);
      setConversations((prev: any[]) => prev.filter(c => c.id !== conversationId));
      if (activeConversationId === conversationId) {
        setActiveConversationId(null);
        setMessages([
          { messageId: `m-reset-${Date.now()}`, sender: 'AI', text: 'Cuộc trò chuyện đã được xóa khỏi lịch sử. Bạn có thể bắt đầu cuộc trò chuyện mới.', timestamp: new Date().toLocaleTimeString() }
        ]);
        setRecommendations([]);
      }
    } catch (error) {
      console.error('Failed to archive AI conversation:', error);
      alert('Không thể xóa cuộc trò chuyện khỏi lịch sử lúc này. Vui lòng thử lại.');
    }
  };

  const handleSend = async (e?: React.FormEvent, customQuestion?: string) => {
    if (e) e.preventDefault();
    const userText = (customQuestion || inputText).trim();
    if (!userText || isSending) return;
    if (!currentZoneId) {
      setMessages(prev => [...prev, { messageId: `msg-${Date.now()}`, sender: 'AI', text: 'Tài khoản chưa có Zone được phân quyền để tư vấn AI.', timestamp: new Date().toLocaleTimeString() }]);
      return;
    }
    setInputText('');
    setIsSending(true);
    setMessages(prev => [...prev, { messageId: `msg-${Date.now()}`, sender: 'USER', text: userText, timestamp: new Date().toLocaleTimeString() }]);
    try {
      let conversationId = activeConversationId;
      if (!conversationId) {
        const created = await aiService.createConversation(currentZoneId, userText.slice(0, 80));
        conversationId = created.id;
        setActiveConversationId(conversationId);
        setConversations((prev: any[]) => [created, ...prev]);
      }
      const reply = await aiService.sendMessage(currentZoneId, userText, conversationId || undefined);
      aiService.listConversations(currentZoneId).then((items: any[]) => setConversations(items || []));
      const textToDisplay = reply?.details || reply?.summary || reply?.text || reply?.answer || 'Mô hình AI Nông học đã ghi nhận yêu cầu.';
      const hasActionableRec = reply?.recommendationId && reply?.isActionable && reply?.proposedAction;
      const recCard = hasActionableRec ? toRecommendationCard(reply) : undefined;
      const rawSources = reply?.sources && Array.isArray(reply.sources) && reply.sources.length > 0 ? reply.sources : undefined;

      setMessages(prev => [...prev, { 
        messageId: `msg-${Date.now() + 1}`, 
        sender: 'AI', 
        text: textToDisplay,
        recommendation: recCard,
        sources: rawSources,
        contextSnapshotJson: reply?.contextSnapshotJson,
        timestamp: new Date().toLocaleTimeString() 
      }]);

      if (recCard) {
        setRecommendations(prev => [recCard, ...prev]);
      }
    } catch (err: any) {
      const detail = err?.response?.data?.detail || err?.response?.data?.title || 'Không thể lấy tư vấn AI từ dữ liệu hiện tại. Vui lòng kiểm tra kết nối và thử lại.';
      setMessages(prev => [...prev, { messageId: `msg-${Date.now() + 1}`, sender: 'AI', text: detail, timestamp: new Date().toLocaleTimeString() }]);
    } finally {
      setIsSending(false);
    }
  };

  const handleApply = async (id: string) => {
    try {
      const result = await aiService.applyRecommendation(currentZoneId, id, 'Accepted');
      const cmd = result?.command;
      const initialStatus = cmd?.status ?? 'Pending';

      // Cập nhật trạng thái thực tế trả về từ backend API
      setMessages(prev => prev.map(m => {
        if (m.recommendation && m.recommendation.recommendationId === id) {
          return {
            ...m,
            recommendation: {
              ...m.recommendation,
              status: 'ACCEPTED',
              commandStatus: initialStatus,
              commandId: cmd?.commandId
            }
          };
        }
        return m;
      }));

      // Xóa khỏi danh sách chờ xử lý ở cột bên phải
      setRecommendations(prev => prev.filter(r => (r.recommendationId || r.id) !== id));

      // Poll command status từ control logs để cập nhật nhãn chính xác từ thiết bị
      if (cmd?.commandId) {
        const pollCmdStatus = async () => {
          try {
            const logs = await controlService.getControlLogs(currentZoneId);
            const matchingCmd = Array.isArray(logs) ? logs.find((c: any) => c.commandId === cmd.commandId || c.id === cmd.commandId) : null;
            const realStatus = matchingCmd?.status;
            if (realStatus && realStatus in COMMAND_LABEL) {
              setMessages(prev => prev.map(m => {
                if (m.recommendation && m.recommendation.recommendationId === id) {
                  return {
                    ...m,
                    recommendation: {
                      ...m.recommendation,
                      commandStatus: realStatus
                    }
                  };
                }
                return m;
              }));
            }
          } catch { }
        };
        const t1 = setTimeout(pollCmdStatus, 2500);
        const t2 = setTimeout(pollCmdStatus, 5500);
        pollTimersRef.current.push(t1, t2);
      }
    } catch (err: any) {
      console.error('Failed to apply recommendation:', err);
      const detailMsg = err?.response?.data?.detail || err?.response?.data?.title || 'Điều kiện vi khí hậu không cho phép thực hiện lúc này.';
      
      // Nếu khuyến nghị đã được duyệt/xử lý trước đó (409 Conflict), đóng nút bấm để tránh bấm lại
      if (err?.response?.status === 409) {
        setMessages(prev => prev.map(m => {
          if (m.recommendation && (m.recommendation.recommendationId === id || m.recommendation.id === id)) {
            return {
              ...m,
              recommendation: {
                ...m.recommendation,
                status: 'ACCEPTED'
              }
            };
          }
          return m;
        }));
        setRecommendations(prev => prev.filter(r => (r.recommendationId || r.id) !== id));
      }

      setMessages(prev => [...prev,
        {
          messageId: `msg-alert-${Date.now()}`,
          sender: 'AI',
          text: `⚠️ Chưa thể duyệt khuyến nghị: ${detailMsg}`,
          timestamp: new Date().toLocaleTimeString()
        }
      ]);
    }
  };

  const handleReject = async (id: string) => {
    try {
      await aiService.applyRecommendation(currentZoneId, id, 'Rejected', 'Từ chối bởi chủ trang trại');
      setMessages(prev => prev.map(m => {
        if (m.recommendation && m.recommendation.recommendationId === id) {
          return { ...m, recommendation: { ...m.recommendation, status: 'REJECTED' } };
        }
        return m;
      }));
      setRecommendations(prev => prev.filter(r => (r.recommendationId || r.id) !== id));
    } catch (err) {
      console.error('Failed to reject recommendation:', err);
      const detail = (err as any)?.response?.data?.detail || (err as any)?.response?.data?.title || 'Không thể lưu quyết định từ chối.';
      setMessages(prev => [...prev, { messageId: `msg-alert-${Date.now()}`, sender: 'AI', text: detail, timestamp: new Date().toLocaleTimeString() }]);
    }
  };

  return (
    <div className="space-y-4">
      <PageHeader>
        <div>
          <h1 className={pageTitleClassName}>
            <Bot className="text-[#119653]" size={24} /> Trợ lý AI nông học
          </h1>
        </div>
      </PageHeader>

      <div className="flex flex-col xl:flex-row gap-3 items-stretch">
        <div className="flex-1 min-w-0 bg-white border border-slate-200 rounded-2xl shadow-sm flex flex-col h-[min(78vh,900px)] min-h-[600px] overflow-hidden">
          <div className="px-4 py-3 border-b border-slate-100 flex flex-wrap items-center justify-between gap-3">
            <div className="min-w-0">
              <p className="text-[10px] uppercase tracking-wide font-semibold text-slate-400">Đang trò chuyện</p>
              <h2 className="text-sm font-semibold text-slate-900 truncate">
                {conversations.find((conversation: any) => conversation.id === activeConversationId)?.title || 'Cuộc trò chuyện mới'}
              </h2>
            </div>
            <div className="flex items-center justify-end gap-1.5 flex-wrap shrink-0">
              {effectiveZones.length > 0 ? (
                <div className="flex items-center gap-1.5 bg-white px-2 py-1 rounded-lg border border-slate-200">
                  <span className="text-[11px] font-semibold text-slate-500 whitespace-nowrap">Khu vực</span>
                  <select
                    aria-label="Khu vực"
                    value={currentZoneId}
                    onChange={(e) => {
                      const newZId = e.target.value;
                      setSelectedZoneId(newZId);
                      const picked = effectiveZones.find((z: any) => (z.zoneId || z.id) === newZId);
                      if (picked?.farmId && setSelectedFarmId && picked.farmId !== selectedFarmId) {
                        setSelectedFarmId(picked.farmId);
                      }
                    }}
                    className="max-w-[200px] truncate bg-transparent text-xs font-semibold text-slate-800 focus:outline-hidden focus:ring-2 focus:ring-emerald-500"
                  >
                    {effectiveZones.map((z: any) => {
                      const zId = z.zoneId || z.id;
                      const farm = farms?.find((f: any) => f.farmId === z.farmId);
                      return <option key={zId} value={zId}>{farm ? `[${farm.name}] ` : ''}{z.name || `Zone ${zId?.slice(0, 8)}`}</option>;
                    })}
                  </select>
                </div>
              ) : (
                <button
                  onClick={handleRefreshZones}
                  disabled={isRefreshingZones}
                  className="flex items-center gap-1.5 text-xs font-semibold text-emerald-700 bg-emerald-50 border border-emerald-200 hover:bg-emerald-100 px-2.5 py-1.5 rounded-lg transition-colors cursor-pointer"
                >
                  <RefreshCw size={13} className={isRefreshingZones ? 'animate-spin' : ''} />
                  {isRefreshingZones ? 'Đang tải...' : 'Tải lại khu vực'}
                </button>
              )}
              {currentZoneId && (
                <button
                  onClick={handleNewChat}
                  className="inline-flex items-center gap-1 px-2.5 py-1.5 rounded-lg bg-emerald-700 text-white text-xs font-semibold shadow-xs hover:bg-emerald-800"
                >
                  <Plus size={13} /> Chat mới
                </button>
              )}
              <button
                type="button"
                onClick={() => setShowHistory(value => !value)}
                aria-label={showHistory ? 'Thu gọn lịch sử chat' : 'Mở lịch sử chat'}
                aria-pressed={showHistory}
                title={showHistory ? 'Thu gọn lịch sử chat' : 'Mở lịch sử chat'}
                className={`w-8 h-8 inline-flex items-center justify-center rounded-lg border transition-colors ${showHistory ? 'bg-emerald-700 text-white border-emerald-700' : 'bg-white text-slate-600 border-slate-200 hover:bg-emerald-50 hover:text-emerald-800'}`}
              >
                <HistoryIcon size={15} />
              </button>
              <button
                type="button"
                onClick={() => setShowRecommendations(value => !value)}
                aria-label={showRecommendations ? 'Thu gọn khuyến nghị' : 'Mở khuyến nghị'}
                aria-pressed={showRecommendations}
                title={showRecommendations ? 'Thu gọn khuyến nghị' : 'Mở khuyến nghị'}
                className={`w-8 h-8 inline-flex items-center justify-center rounded-lg border transition-colors ${showRecommendations ? 'bg-emerald-700 text-white border-emerald-700' : 'bg-white text-slate-600 border-slate-200 hover:bg-emerald-50 hover:text-emerald-800'}`}
              >
                <Sparkles size={15} />
              </button>
            </div>
          </div>
          {/* Chat Context Header */}
          <div className="p-3 bg-slate-50/90 border-b border-slate-200 text-sm space-y-2">
            <div className="flex flex-wrap items-center justify-between gap-2.5">
              <div className="flex flex-wrap items-center gap-2 text-slate-700 min-w-0">
                <span className={`w-2.5 h-2.5 rounded-full shrink-0 ${aiContext ? 'bg-emerald-500 animate-pulse' : 'bg-amber-400'}`} />
                <span className="flex flex-wrap items-center gap-1.5 text-xs sm:text-sm">
                  Bối cảnh AI: <strong className="text-slate-900 font-bold">
                    {aiContext?.zoneName || (loadingContext ? 'Đang tải bối cảnh Zone...' : (zones.length === 0 ? 'Chưa đồng bộ danh sách Zone' : 'Chưa có dữ liệu Zone'))}
                  </strong>
                  {aiContext?.cropName && (
                    <span className="text-emerald-900 font-semibold bg-emerald-100/80 px-2.5 py-0.5 rounded-full border border-emerald-300 text-xs">
                      🌿 {aiContext.cropName}{aiContext.growthStageName ? ` • ${aiContext.growthStageName}` : ''}{(aiContext.seasonAgeDays ?? aiContext.daysSinceStart) !== undefined ? ` (Ngày ${aiContext.seasonAgeDays ?? aiContext.daysSinceStart})` : ''}
                    </span>
                  )}
                </span>
              </div>
              <button
                type="button"
                onClick={() => setShowSensorDetails(!showSensorDetails)}
                className={`text-[11px] font-mono px-3 py-1 rounded-md border font-semibold shrink-0 whitespace-nowrap shadow-2xs transition-all flex items-center gap-1.5 cursor-pointer ${
                  showSensorDetails 
                    ? 'bg-emerald-600 text-white border-emerald-700 hover:bg-emerald-700' 
                    : 'bg-emerald-50 text-emerald-800 border-emerald-200 hover:bg-emerald-100 hover:border-emerald-300'
                }`}
                title="Nhấn để xem / thu gọn thông số cảm biến vi khí hậu & thời tiết"
              >
                <span>
                  {loadingContext 
                    ? 'Đang cập nhật...' 
                    : aiContext 
                      ? (() => { const sensorCount = aiContext.deviceNodes?.filter((n: any) => n.deviceType === 'SensorNode').length ?? 0; return `${sensorCount > 0 ? `${sensorCount} trạm đo` : 'Chưa có trạm đo'} · ${aiContext.telemetry?.length ?? 0} thông số vi khí hậu ${aiContext.weather?.available ? '· 🌤️ Thời tiết' : ''}`; })()
                      : (zones.length === 0 ? 'Vui lòng bấm tải lại Zone' : 'Chưa tải được dữ liệu')}
                </span>
                {showSensorDetails ? <ChevronUp size={13} className="text-white" /> : <ChevronDown size={13} className="text-emerald-700" />}
              </button>
            </div>

            {/* Micro Sensor Bar: Chỉ xổ xuống khi người dùng bấm xem chi tiết */}
            {showSensorDetails && aiContext?.telemetry && aiContext.telemetry.length > 0 && (
              <div className="pt-2.5 border-t border-slate-200/90 mt-1 flex flex-wrap items-center gap-2 text-xs animate-fadeIn">
                {aiContext.telemetry
                  .sort((a: any, b: any) => {
                    const order = ['temperature', 'soilmoisture', 'airhumidity', 'light', 'lightintensity', 'ph', 'ec'];
                    const idxA = order.indexOf((a.parameterCode || '').toLowerCase());
                    const idxB = order.indexOf((b.parameterCode || '').toLowerCase());
                    return (idxA !== -1 ? idxA : 99) - (idxB !== -1 ? idxB : 99);
                  })
                  .map((t: any) => {
                    const req = aiContext.requirements?.find((r: any) => r.parameterCode === t.parameterCode);
                    const formattedValue = !isNaN(Number(t.value)) ? Number(t.value) : t.value;
                    const minVal = req?.minValue !== undefined && !isNaN(Number(req.minValue)) ? Number(req.minValue) : req?.minValue;
                    const maxVal = req?.maxValue !== undefined && !isNaN(Number(req.maxValue)) ? Number(req.maxValue) : req?.maxValue;

                    return (
                      <div key={t.parameterCode} className="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-lg bg-white border border-slate-200 shadow-2xs whitespace-nowrap text-xs">
                        <span className="text-slate-500 font-medium">
                          {t.parameterCode === 'Temperature' ? '🌡️ Nhiệt độ' :
                           t.parameterCode === 'SoilMoisture' ? '🌱 Ẩm đất' :
                           t.parameterCode === 'AirHumidity' ? '💧 Ẩm KK' :
                           (t.parameterCode === 'Light' || t.parameterCode === 'LightIntensity') ? '☀️ Ánh sáng' :
                           (t.parameterCode === 'Ph' || t.parameterCode?.toLowerCase() === 'ph') ? '🧪 Độ pH' :
                           (t.parameterCode === 'Ec' || t.parameterCode?.toLowerCase() === 'ec') ? '⚡ Dinh dưỡng EC' : t.parameterCode}:
                        </span>
                        <strong className="text-slate-900 font-mono font-bold">{formattedValue} {t.unit}</strong>
                        {req && minVal !== undefined && maxVal !== undefined && (
                          <span className="text-[11px] text-emerald-700 font-sans ml-0.5 font-medium">
                            (chuẩn: {minVal}-{maxVal})
                          </span>
                        )}
                      </div>
                    );
                })}
                {aiContext.weather?.temperatureCelsius !== undefined && (
                  <div className="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-lg bg-sky-50 border border-sky-200 text-sky-800 shadow-2xs whitespace-nowrap text-xs font-medium">
                    <span>Dự báo 6h:</span>
                    <strong className="font-bold text-sky-900">{aiContext.weather.rainProbabilityNext6HoursMaxPercent !== undefined && aiContext.weather.rainProbabilityNext6HoursMaxPercent !== null ? `${aiContext.weather.rainProbabilityNext6HoursMaxPercent}% mưa` : 'Chưa có dữ liệu mưa'}</strong>
                  </div>
                )}
              </div>
            )}

            {/* [TẠM COMMENT - MẠNG LƯỚI ĐA TRẠM ĐO NODE: Mở lại khi cần hiển thị nhiều trạm đo trong Luống]
            {aiContext?.deviceNodes && aiContext.deviceNodes.length > 0 && (
              <div className="pt-2 border-t border-slate-200/80 mt-1">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-md bg-emerald-50 text-emerald-800 border border-emerald-200 text-xs font-semibold shadow-2xs">
                      <Radio size={13} className="text-emerald-600 animate-pulse" />
                      Mạng lưới IoT: {aiContext.deviceNodes.filter((n: any) => n.deviceType === 'SensorNode').length} trạm đo Sensor · {aiContext.deviceNodes.filter((n: any) => n.deviceType === 'ActuatorNode').length} tủ Actuator
                    </span>

                    {(() => {
                      const sensorNodes = aiContext.deviceNodes.filter((n: any) => n.deviceType === 'SensorNode' && n.telemetry?.length > 0);
                      if (sensorNodes.length >= 2) {
                        const s1 = sensorNodes[0]?.telemetry?.find((t: any) => t.parameterCode === 'SoilMoisture')?.value;
                        const s2 = sensorNodes[1]?.telemetry?.find((t: any) => t.parameterCode === 'SoilMoisture')?.value;
                        if (s1 !== undefined && s2 !== undefined) {
                          const diff = Math.abs(Number(s1) - Number(s2)).toFixed(1);
                          return (
                            <span className="inline-flex items-center gap-1 text-[11px] text-amber-900 bg-amber-50 px-2.5 py-1 rounded-md border border-amber-300 font-medium shadow-2xs">
                              ⚡ Chênh lệch ẩm đất: <strong>{diff}%</strong> ({sensorNodes[0].hardwareAddress}: {s1}% vs {sensorNodes[1].hardwareAddress}: {s2}%)
                            </span>
                          );
                        }
                      }
                      return null;
                    })()}
                  </div>

                  <button
                    type="button"
                    onClick={() => setShowNodeDetails(!showNodeDetails)}
                    className="text-xs font-semibold text-emerald-800 hover:text-emerald-950 bg-emerald-100/70 hover:bg-emerald-200/80 px-3 py-1 rounded-md border border-emerald-300 transition-colors flex items-center gap-1 cursor-pointer shadow-2xs"
                  >
                    <span>{showNodeDetails ? '▲ Thu gọn trạm đo' : '▼ Chi tiết phân tích các Node'}</span>
                  </button>
                </div>

                {showNodeDetails && (
                  <div className="mt-2.5 p-3 rounded-xl bg-slate-50 border border-slate-200 space-y-2.5 animate-fadeIn">
                    <div className="text-xs text-slate-600 font-semibold flex items-center justify-between">
                      <span>Phân tích dữ liệu từng trạm đo & bộ điều khiển tại khu vực:</span>
                      <span className="text-[11px] text-slate-400 font-normal">Cập nhật realtime qua MQTT</span>
                    </div>

                    <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-2.5">
                      {aiContext.deviceNodes.map((node: any) => (
                        <div key={node.deviceId} className="p-2.5 rounded-lg bg-white border border-slate-200 shadow-2xs space-y-2 text-xs">
                          <div className="flex items-center justify-between border-b border-slate-100 pb-1.5">
                            <div className="flex items-center gap-1.5">
                              <span className={`w-2 h-2 rounded-full ${node.status === 'Online' ? 'bg-emerald-500 animate-pulse' : 'bg-rose-500'}`} />
                              <strong className="text-slate-900 font-mono font-bold">{node.hardwareAddress}</strong>
                            </div>
                            <span className={`text-[10px] px-2 py-0.5 rounded font-medium ${
                              node.deviceType === 'SensorNode' 
                                ? 'bg-sky-50 text-sky-800 border border-sky-200' 
                                : 'bg-purple-50 text-purple-800 border border-purple-200'
                            }`}>
                              {node.deviceType === 'SensorNode' ? 'Trạm Cảm biến' : 'Tủ Điều khiển'}
                            </span>
                          </div>

                          {node.installationNotes && (
                            <p className="text-[11px] text-slate-500 italic line-clamp-2">
                              📍 {node.installationNotes}
                            </p>
                          )}

                          {node.telemetry && node.telemetry.length > 0 && (
                            <div className="grid grid-cols-2 gap-1.5 pt-1">
                              {node.telemetry.map((t: any) => (
                                <div key={t.parameterCode} className="px-1.5 py-1 rounded bg-slate-50 border border-slate-150 flex items-center justify-between text-[11px]">
                                  <span className="text-slate-500">
                                    {t.parameterCode === 'Temperature' ? '🌡️ Nhiệt' :
                                     t.parameterCode === 'SoilMoisture' ? '🌱 Ẩm đất' :
                                     t.parameterCode === 'AirHumidity' ? '💧 Ẩm KK' :
                                     t.parameterCode === 'Ec' ? '⚡ EC' :
                                     t.parameterCode === 'Ph' ? '🧪 pH' :
                                     (t.parameterCode === 'Light' || t.parameterCode === 'LightIntensity') ? '☀️ Sáng' : t.parameterCode}:
                                  </span>
                                  <span className="font-mono font-bold text-slate-800">{t.value} {t.unit}</span>
                                </div>
                              ))}
                            </div>
                          )}

                          {node.actuators && node.actuators.length > 0 && (
                            <div className="pt-1">
                              <span className="text-slate-500 text-[11px]">Thiết bị chấp hành:</span>
                              <div className="flex flex-wrap gap-1 mt-1">
                                {node.actuators.map((act: string, idx: number) => (
                                  <span key={idx} className="px-2 py-0.5 rounded bg-emerald-50 text-emerald-800 border border-emerald-200 font-mono text-[10px] font-semibold">
                                    ⚙️ {act}
                                  </span>
                                ))}
                              </div>
                            </div>
                          )}
                        </div>
                      ))}
                    </div>

                    <div className="p-2 rounded bg-amber-50/70 border border-amber-200 text-amber-900 text-[11px] flex items-center justify-between">
                      <span>💡 <strong>Nhận định vi khí hậu:</strong> Khi chênh lệch độ ẩm đất giữa các điểm đo &gt; 8%, VietGAP khuyến nghị kiểm tra áp lực cuối đường ống tưới nhỏ giọt hoặc vệ sinh béc tưới.</span>
                      <button
                        type="button"
                        onClick={() => handleSend(undefined, 'Phân tích và đối chiếu dữ liệu giữa các trạm đo node khác nhau trong luống 00')}
                        className="px-2.5 py-1 rounded bg-emerald-600 hover:bg-emerald-700 text-white font-semibold transition-colors shrink-0 ml-2 cursor-pointer shadow-xs"
                      >
                        Hỏi AI phân tích sâu
                      </button>
                    </div>
                  </div>
                )}
              </div>
            )}
            */}
          </div>

          {/* Messages Stream */}
          <div className="flex-1 p-5 overflow-y-auto space-y-5 text-sm md:text-[15px] bg-slate-50/50">
            {messages.map(msg => {
              const isUser = msg.senderType === 'USER' || msg.sender === 'USER';
              const textContent = cleanTechnicalIds(msg.messageText || msg.text || '');
              return (
                <div key={msg.messageId} className={`flex gap-3.5 ${isUser ? 'justify-end' : 'justify-start'}`}>
                  {!isUser && (
                    <div className="w-9 h-9 rounded-full bg-[#119653] text-white flex items-center justify-center shrink-0 shadow-xs mt-0.5">
                      <Bot size={20} />
                    </div>
                  )}

                  <div className={`max-w-[85%] rounded-2xl shadow-xs transition-all ${
                    isUser
                      ? 'bg-[#119653] text-white px-4 py-2.5 rounded-br-sm'
                      : 'bg-white border border-slate-200/90 text-slate-800 p-4 rounded-bl-sm space-y-3'
                  }`}>
                    <p className="leading-relaxed whitespace-pre-wrap break-words [overflow-wrap:anywhere] text-[14px] md:text-[15px] font-normal">{textContent}</p>

                  {/* Embedded Recommendation Card inside AI message */}
                  {msg.recommendation && (
                    <div className="mt-3 p-4 bg-gradient-to-br from-emerald-50/90 to-teal-50/50 border border-emerald-200/90 rounded-xl space-y-3 shadow-xs">
                      {/* Header with Title and Badges */}
                      <div className="flex items-start justify-between gap-2 border-b border-emerald-100 pb-2.5">
                        <div className="flex items-center gap-2">
                          <div className="w-6 h-6 rounded-md bg-emerald-600 text-white flex items-center justify-center shrink-0 shadow-xs">
                            <Sparkles size={13} />
                          </div>
                          <div>
                            <span className="text-[10px] font-bold tracking-wider uppercase text-emerald-800 bg-emerald-100/80 px-2 py-0.5 rounded-full border border-emerald-200 inline-block mb-0.5">
                              Đề xuất giải pháp
                            </span>
                            <h4 className="text-xs font-bold text-slate-900">{msg.recommendation.title}</h4>
                          </div>
                        </div>

                        <span className="inline-flex items-center px-2 py-0.5 rounded-full text-[11px] font-medium bg-emerald-100 text-emerald-800 border border-emerald-200 font-mono shrink-0">
                          {msg.recommendation.confidenceScore}% Tin cậy
                        </span>
                      </div>

                      {/* Action proposal if available */}
                      {msg.recommendation.proposedAction && (
                        <div className="flex items-center justify-between p-3 rounded-lg bg-emerald-100/70 border border-emerald-300 text-xs">
                          <div className="flex items-center gap-2">
                            <div className="w-6 h-6 rounded-md bg-emerald-600 text-white flex items-center justify-center shrink-0">
                              <Cpu size={14} />
                            </div>
                            <div>
                              <div className="text-[10px] text-emerald-800 font-bold uppercase tracking-wider">Hành động đề xuất</div>
                              <div className="text-slate-900 font-bold text-xs">
                                {msg.recommendation.proposedAction === 'TurnOn' ? 'Bật máy bơm tưới nước' : msg.recommendation.proposedAction === 'TurnOff' ? 'Tắt máy bơm tưới' : msg.recommendation.proposedAction}
                              </div>
                            </div>
                          </div>
                          <span className="px-2.5 py-1 rounded bg-white font-mono font-bold text-emerald-800 border border-emerald-200 text-xs">
                            ⏱️ {msg.recommendation.proposedDurationSeconds ? `${Math.round(msg.recommendation.proposedDurationSeconds / 60)} phút (${msg.recommendation.proposedDurationSeconds}s)` : 'Theo chu kỳ'}
                          </span>
                        </div>
                      )}

                      {/* Details text */}
                      <p className="text-slate-700 text-xs leading-relaxed font-sans bg-white/80 p-2.5 rounded-lg border border-emerald-100/80">
                        {msg.recommendation.recommendationText}
                      </p>

                      {/* Analysis and Notes */}
                      {msg.recommendation.reasoning && (
                        <div className="text-[11px] text-slate-600 bg-slate-50/90 p-2.5 rounded-lg border border-slate-200/70 space-y-1">
                          <div className="font-semibold text-slate-700 flex items-center gap-1">
                            <ShieldAlert size={12} className="text-emerald-600" /> Căn cứ kỹ thuật & Lưu ý:
                          </div>
                          <p className="leading-relaxed text-slate-600">{msg.recommendation.reasoning}</p>
                        </div>
                      )}

                      {/* Action buttons */}
                      <div className="flex items-center justify-between pt-1">
                        <span className="text-[11px] text-slate-500 italic">Xác nhận để kích hoạt thiết bị</span>
                        {msg.recommendation.status === 'ACCEPTED' ? (
                          <div className={`inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg font-semibold text-xs border transition-all ${
                            msg.recommendation.commandStatus === 'Failed' || msg.recommendation.commandStatus === 'TimedOut' || msg.recommendation.commandStatus === 'Cancelled'
                              ? 'bg-rose-50 text-rose-700 border-rose-200'
                              : msg.recommendation.commandStatus === 'Pending'
                              ? 'bg-amber-50 text-amber-700 border-amber-200'
                              : msg.recommendation.commandStatus === 'Sent'
                              ? 'bg-sky-50 text-sky-700 border-sky-200'
                              : 'bg-emerald-100 text-emerald-800 border-emerald-300'
                          }`}>
                            {msg.recommendation.commandStatus === 'Failed' || msg.recommendation.commandStatus === 'Cancelled' ? (
                              <>
                                <XCircle size={14} className="text-rose-600" />
                                <span>{COMMAND_LABEL[msg.recommendation.commandStatus] || 'Lệnh thất bại'}</span>
                              </>
                            ) : msg.recommendation.commandStatus === 'TimedOut' ? (
                              <>
                                <Clock size={14} className="text-rose-500" />
                                <span>{COMMAND_LABEL.TimedOut}</span>
                              </>
                            ) : msg.recommendation.commandStatus === 'Pending' ? (
                              <>
                                <Clock size={14} className="text-amber-600 animate-pulse" />
                                <span>{COMMAND_LABEL.Pending}</span>
                              </>
                            ) : msg.recommendation.commandStatus === 'Sent' ? (
                              <>
                                <RefreshCw size={14} className="text-sky-600 animate-spin" />
                                <span>{COMMAND_LABEL.Sent}</span>
                              </>
                            ) : (
                              <>
                                <CheckCircle2 size={14} className="text-emerald-600" />
                                <span>{COMMAND_LABEL[msg.recommendation.commandStatus] || 'Thiết bị đã xác nhận lệnh'}</span>
                              </>
                            )}
                          </div>
                        ) : msg.recommendation.status === 'REJECTED' ? (
                          <div className="inline-flex items-center gap-1 px-3 py-1.5 rounded-lg bg-rose-50 text-rose-700 font-semibold text-xs border border-rose-200">
                            <XCircle size={14} className="text-rose-600" /> Đã từ chối khuyến nghị
                          </div>
                        ) : (msg.recommendation.validUntilUtc && new Date(msg.recommendation.validUntilUtc).getTime() <= Date.now()) ? (
                          <div className="inline-flex items-center gap-1 px-2.5 py-1 rounded-lg bg-slate-100 text-slate-500 font-medium text-xs border border-slate-200">
                            <Clock size={13} className="text-slate-400" /> Khuyến nghị đã hết hạn (15p)
                          </div>
                        ) : (
                          <div className="flex items-center gap-2">
                            <Button 
                              size="sm" 
                              variant="outline"
                              className="text-xs text-slate-600 border-slate-300 hover:bg-slate-100 px-3 py-1.5 rounded-lg"
                              onClick={() => handleReject(msg.recommendation!.recommendationId)}
                            >
                              <XCircle size={13} className="mr-1 text-slate-500" /> Bỏ qua
                            </Button>
                            <Button 
                              size="sm" 
                              className="bg-emerald-700 hover:bg-emerald-800 text-white font-semibold shadow-xs px-3.5 py-1.5 rounded-lg transition-all"
                              onClick={() => handleApply(msg.recommendation!.recommendationId)}
                            >
                              <CheckCircle2 size={13} className="mr-1" /> 
                              {msg.recommendation.proposedAction === 'TurnOn' 
                                ? `Duyệt bật bơm (${msg.recommendation.proposedDurationSeconds ? `${Math.round(msg.recommendation.proposedDurationSeconds / 60)}p` : '10p'})` 
                                : msg.recommendation.proposedAction === 'TurnOff'
                                  ? 'Duyệt tắt bơm'
                                  : `Duyệt ${actionLabel(msg.recommendation.proposedAction)}`}
                            </Button>
                          </div>
                        )}
                      </div>
                    </div>
                  )}


                  {/* Tài liệu & Quy chuẩn VietGAP trích dẫn từ RAG (Dạng Dropdown) */}
                  {!isUser && msg.sources && msg.sources.length > 0 && (
                    <RagSourcesAccordion sources={msg.sources} />
                  )}

                  <span className={`text-[10px] block text-right font-medium opacity-75 pt-1 ${isUser ? 'text-emerald-100' : 'text-slate-400'}`}>
                    {msg.createdAt || msg.timestamp}
                  </span>
                </div>
              </div>
            );
          })}

          {/* AI Thinking Indicator */}
          {isSending && (
            <div className="flex gap-3.5 justify-start">
              <div className="w-9 h-9 rounded-full flex items-center justify-center shrink-0 bg-[#119653] text-white">
                <Bot size={18} className="animate-pulse" />
              </div>
              <div className="p-3.5 rounded-2xl bg-white border border-slate-200 shadow-xs flex items-center gap-2 text-slate-600 text-xs md:text-sm">
                <span className="w-2 h-2 rounded-full bg-emerald-500 animate-bounce" />
                <span className="w-2 h-2 rounded-full bg-emerald-500 animate-bounce [animation-delay:0.2s]" />
                <span className="w-2 h-2 rounded-full bg-emerald-500 animate-bounce [animation-delay:0.4s]" />
                <span className="text-xs md:text-sm text-slate-500 font-medium ml-1">AI đang đối chiếu dữ liệu cảm biến & quy chuẩn VietGAP...</span>
              </div>
            </div>
          )}

          <div ref={messagesEndRef} />
          </div>

          {/* Quick Prompts Suggestions */}
          <div className="px-3 py-1.5 bg-slate-50 border-t border-slate-200/90 flex items-center gap-1.5 overflow-x-auto text-xs">
            <span className="text-slate-500 font-semibold whitespace-nowrap text-xs">Gợi ý nhanh:</span>
            <button
              type="button"
              onClick={() => handleSend(undefined, 'Nhiệt độ và độ ẩm đất hiện tại thế nào, có cần kích hoạt tưới nhỏ giọt không?')}
              disabled={isSending}
              className="px-2.5 py-1 rounded-full bg-white hover:bg-emerald-50 hover:text-emerald-800 text-slate-700 font-medium border border-slate-200 hover:border-emerald-300 transition-colors whitespace-nowrap cursor-pointer disabled:opacity-50 text-xs shadow-2xs"
            >
              💧 Nhu cầu tưới
            </button>
            <button
              type="button"
              onClick={() => handleSend(undefined, 'Cây trồng ở giai đoạn hiện tại có nguy cơ mắc bệnh gì và cách phòng trừ IPM theo VietGAP?')}
              disabled={isSending}
              className="px-2.5 py-1 rounded-full bg-white hover:bg-emerald-50 hover:text-emerald-800 text-slate-700 font-medium border border-slate-200 hover:border-emerald-300 transition-colors whitespace-nowrap cursor-pointer disabled:opacity-50 text-xs shadow-2xs"
            >
              🐛 Sâu bệnh hại
            </button>
            <button
              type="button"
              onClick={() => handleSend(undefined, 'Thời tiết dự báo tiếp theo có thích hợp cho sự phát triển của cây không?')}
              disabled={isSending}
              className="px-2.5 py-1 rounded-full bg-white hover:bg-emerald-50 hover:text-emerald-800 text-slate-700 font-medium border border-slate-200 hover:border-emerald-300 transition-colors whitespace-nowrap cursor-pointer disabled:opacity-50 text-xs shadow-2xs"
            >
              🌤️ Thời tiết
            </button>
            <button
              type="button"
              onClick={() => handleSend(undefined, 'Có lịch tưới tự động nào sắp chạy trong hôm nay không?')}
              disabled={isSending}
              className="px-2.5 py-1 rounded-full bg-white hover:bg-emerald-50 hover:text-emerald-800 text-slate-700 font-medium border border-slate-200 hover:border-emerald-300 transition-colors whitespace-nowrap cursor-pointer disabled:opacity-50 text-xs shadow-2xs"
            >
              ⏰ Lịch tưới
            </button>
          </div>

          {/* Input Bar */}
          <form onSubmit={handleSend} className="p-2.5 bg-white border-t border-slate-200 flex gap-2 items-center">
            <Input
              value={inputText}
              onChange={e => setInputText(e.target.value)}
              placeholder="Hỏi AI về vi khí hậu, nước tưới, sâu bệnh..."
              className="flex-1 h-10 text-sm px-3"
              disabled={isSending}
            />
            <Button type="submit" disabled={isSending || !inputText.trim()} className="h-10 px-4">
              <Send size={16} />
            </Button>
          </form>
          <div className="px-3 py-1 bg-slate-50 border-t border-slate-100 flex items-center justify-center gap-1.5 text-[10.5px] text-slate-500">
            <Lock size={11} className="text-emerald-600 shrink-0" />
            <span>Bảo mật dữ liệu: AI chỉ xử lý thông số kỹ thuật Zone & thời tiết vùng. Vui lòng không gửi số điện thoại, thông tin liên hệ hoặc hợp đồng.</span>
          </div>
        </div>

        {/* Right Col: Active Recommendation Cards Inbox */}
        {(showHistory || showRecommendations) && <aside className="w-full xl:w-[min(25vw,340px)] xl:shrink-0 min-w-0 flex flex-col gap-3 xl:h-[min(78vh,900px)] xl:min-h-[600px]">
        {showHistory && (
          <section className={`min-h-0 max-h-72 xl:max-h-none ${showRecommendations ? 'xl:flex-[0_0_42%]' : 'xl:flex-1'} xl:min-h-0 bg-white border border-slate-200 rounded-2xl shadow-sm p-3 flex flex-col overflow-hidden`}>
            <div className="flex items-center justify-between px-1 pb-3 border-b border-slate-100">
              <h3 className="text-sm font-bold text-slate-900">Lịch sử chat</h3>
            </div>
            {conversations.length === 0 ? (
              <div className="flex-1 min-h-24 flex flex-col items-center justify-center text-center px-3 text-slate-500">
                <HistoryIcon size={20} className="mb-2 text-slate-300" />
                <p className="text-xs font-medium">Chưa có cuộc trò chuyện</p>
                <p className="text-[11px] mt-1">Gửi câu hỏi đầu tiên để bắt đầu.</p>
              </div>
            ) : (
              <div className="flex-1 min-h-0 overflow-y-auto pt-2 space-y-1.5">
                {conversations.map((c: any) => (
                  <div key={c.id} className={`group flex items-center gap-1 p-1.5 rounded-lg border text-xs transition-colors ${activeConversationId === c.id ? 'border-emerald-200 bg-emerald-50 text-emerald-950' : 'border-transparent text-slate-700 hover:border-slate-200 hover:bg-slate-50'}`}>
                    <button onClick={() => void openConversation(c.id)} className="flex-1 min-w-0 text-left focus:outline-hidden focus-visible:ring-2 focus-visible:ring-emerald-500 rounded-md px-1 py-0.5">
                      <div className="truncate font-semibold leading-5">{c.title}</div>
                      <div className="text-[10px] text-slate-400">{new Date(c.updatedAtUtc || c.createdAtUtc).toLocaleDateString()}</div>
                    </button>
                    <button onClick={() => void handleArchiveConversation(c.id)} aria-label={`Xóa ${c.title} khỏi lịch sử`} title="Xóa khỏi lịch sử" className="shrink-0 p-1.5 rounded-md text-slate-400 hover:text-rose-700 hover:bg-rose-50 focus:outline-hidden focus-visible:ring-2 focus-visible:ring-rose-400">
                      <Trash2 size={13} />
                    </button>
                  </div>
                ))}
              </div>
            )}
          </section>
        )}
        {showRecommendations && <section className="min-h-0 xl:flex-1 xl:overflow-y-auto bg-white border border-slate-200 rounded-2xl shadow-sm p-2.5 flex flex-col">
          <div className="flex items-center justify-between gap-2 px-1.5 py-1.5">
            <span className="text-sm font-bold text-slate-900 flex items-center gap-2">
              <Sparkles size={15} className="text-emerald-600" /> Khuyến nghị
              {recommendations.length > 0 && (
                <span className="px-1.5 py-0.5 rounded-full text-[10px] leading-none font-bold bg-emerald-100 text-emerald-800">{recommendations.length}</span>
              )}
            </span>
          </div>

            <div className="mt-2 space-y-1.5">
              {recommendations.length === 0 ? (
                <div className="px-3 py-4 border border-dashed border-slate-200 rounded-lg text-center">
                  <p className="text-[11px] text-slate-500">Chưa có khuyến nghị cần duyệt</p>
                </div>
              ) : recommendations.map((rec, idx) => {
                const recommendationId = rec.recommendationId || rec.id || `rec-${idx}`;
                const isExpanded = expandedRecommendationId === recommendationId;
                return (
                  <div key={recommendationId} className="border border-slate-200 hover:border-emerald-200 rounded-lg transition-colors">
                    <button
                      type="button"
                      onClick={() => setExpandedRecommendationId(isExpanded ? null : recommendationId)}
                      aria-expanded={isExpanded}
                      className="w-full min-w-0 flex items-center gap-2 px-2.5 py-2 text-left"
                    >
                      <span className={`w-2 h-2 rounded-full shrink-0 ${rec.status === 'ACCEPTED' ? 'bg-emerald-500' : 'bg-amber-400'}`} />
                      <span className="flex-1 min-w-0 truncate text-[11px] font-semibold text-slate-800">{rec.title}</span>
                      {rec.status === 'ACCEPTED' ? (
                        <span className="shrink-0 text-[9px] font-medium text-emerald-700">Đã duyệt</span>
                      ) : (
                        <span className="shrink-0 text-[9px] font-medium text-slate-500">{rec.confidenceScore}%</span>
                      )}
                      {isExpanded ? <ChevronUp size={13} className="shrink-0 text-slate-400" /> : <ChevronDown size={13} className="shrink-0 text-slate-400" />}
                    </button>
                    {isExpanded && (
                      <div className="px-2.5 pb-2.5 pt-1 border-t border-slate-100 space-y-2">
                        <p className="text-[11px] text-slate-600 leading-relaxed">{rec.recommendationText}</p>
                        {rec.reasoning && <p className="text-[10px] text-slate-500 leading-relaxed"><strong className="text-slate-700">Căn cứ:</strong> {rec.reasoning}</p>}
                        {rec.status === 'ACCEPTED' ? (
                          <span className="text-[10px] text-emerald-700 font-semibold flex items-center gap-1"><CheckCircle2 size={12} /> Đã phê duyệt</span>
                        ) : (
                          <div className="flex gap-1.5">
                            <Button size="sm" variant="outline" className="flex-1 h-7 text-[10px] px-2" onClick={() => handleReject(rec.recommendationId || rec.id)}>
                              <XCircle size={12} className="mr-1" /> Bỏ qua
                            </Button>
                            <Button size="sm" className="flex-1 h-7 text-[10px] px-2 bg-emerald-700 hover:bg-emerald-800 text-white" onClick={() => handleApply(rec.recommendationId || rec.id)}>
                              <CheckCircle2 size={12} className="mr-1" />
                              {rec.proposedAction === 'TurnOn' ? 'Duyệt bật bơm' : rec.proposedAction === 'TurnOff' ? 'Duyệt tắt bơm' : 'Duyệt'}
                            </Button>
                          </div>
                        )}
                      </div>
                    )}
                  </div>
                );
              })}
            </div>
        </section>}
        </aside>}
      </div>
    </div>
  );
};
