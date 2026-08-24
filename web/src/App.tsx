import { forwardRef, useEffect, useImperativeHandle, useMemo, useRef, useState } from 'react'
import { marked } from 'marked'
import {
  getStatus, reveal, uploadFiles, ragAsk, ragStats, ragReset, listDocs, docContent,
  summarize, summarizeText, findSources, getSetup, saveSetup, testGeminiKey, getProgress,
  type ConvertOptions, type Status, type RagAnswer, type RagStats,
  type DocInfo, type SummaryResult, type WebSourceResult, type Progress, type TestGeminiResult,
} from './api'

// A single unified timeline of turns in the center chat — asking a question, summarizing a document,
// and tracing web sources all land in the same conversational stream (like Claude chat / NotebookLM),
// instead of being split across separate tabs/screens. `q` is always what shows in the user bubble
// (either the literal chat message, or a synthetic label for a Studio-triggered action); `label` is an
// optional caption inside the answer bubble clarifying what got processed when the chat composer
// auto-routed the message (e.g. summarized a pasted passage vs. the previous answer).
type TimelineTurn =
  | { kind: 'ask'; q: string; a: RagAnswer }
  | { kind: 'summary'; q: string; label?: string; result: SummaryResult }
  | { kind: 'sources'; q: string; label?: string; result: WebSourceResult }

// Reads the theme actually in effect right now: an explicit data-theme override (set by the toggle,
// persisted in localStorage — see index.html for the pre-paint version of this) takes priority, else
// it follows the OS light/dark setting.
function resolveTheme(): 'light' | 'dark' {
  const explicit = document.documentElement.getAttribute('data-theme')
  if (explicit === 'light' || explicit === 'dark') return explicit
  return window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'
}

function useTheme() {
  const [theme, setTheme] = useState<'light' | 'dark'>(resolveTheme)

  useEffect(() => {
    const mq = window.matchMedia('(prefers-color-scheme: dark)')
    // Only react to OS changes when the user hasn't explicitly picked a theme here.
    const onChange = () => { if (!localStorage.getItem('bind-theme')) setTheme(resolveTheme()) }
    mq.addEventListener('change', onChange)
    return () => mq.removeEventListener('change', onChange)
  }, [])

  function toggle() {
    const next: 'light' | 'dark' = resolveTheme() === 'dark' ? 'light' : 'dark'
    document.documentElement.setAttribute('data-theme', next)
    localStorage.setItem('bind-theme', next)
    setTheme(next)
  }

  return { theme, toggle }
}

export default function App() {
  const { theme, toggle: toggleTheme } = useTheme()
  const [status, setStatus] = useState<Status | null>(null)
  const [settingsOpen, setSettingsOpen] = useState(false)
  const [docs, setDocs] = useState<DocInfo[]>([])
  const [selectedPath, setSelectedPath] = useState('')
  const [stats, setStats] = useState<RagStats | null>(null)
  const [timeline, setTimeline] = useState<TimelineTurn[]>([])
  const [ingesting, setIngesting] = useState(false)

  const [docDrawerOpen, setDocDrawerOpen] = useState(false)
  const [docDrawerLoading, setDocDrawerLoading] = useState(false)
  const [docDrawerRaw, setDocDrawerRaw] = useState(false)
  const [docDrawer, setDocDrawer] = useState<{ path: string; title: string; markdown: string } | null>(null)
  const sourcesRef = useRef<SourcesPanelHandle>(null)

  useEffect(() => { getStatus().then(setStatus).catch(() => {}) }, [])
  useEffect(() => { refreshDocs() }, [])
  useEffect(() => { ragStats().then(setStats).catch(() => {}) }, [])

  function refreshDocs() { listDocs().then(setDocs).catch(() => {}) }

  function appendTurn(t: TimelineTurn) {
    setTimeline((ts) => [...ts, t])
    ragStats().then(setStats).catch(() => {})
  }

  function openDoc(path: string) {
    const title = docs.find((d) => d.path === path)?.title ?? fileName(path)
    setDocDrawerOpen(true); setDocDrawerLoading(true); setDocDrawerRaw(false)
    docContent(path)
      .then((c) => setDocDrawer({ path: c.path, title, markdown: c.markdown }))
      .catch((e) => setDocDrawer({ path, title, markdown: 'Lỗi tải tài liệu: ' + (e instanceof Error ? e.message : String(e)) }))
      .finally(() => setDocDrawerLoading(false))
  }

  const isCloud = status?.provider === 'gemini'

  return (
    <div className="app">
      <header className="topbar">
        <div className="brand"><span className="logo">◆</span> BIND<span className="dim"> · RAG</span></div>
        <div className="badges">
          <Badge label="Docling" ok={status ? status.docling : undefined} />
          <Badge label="Pandoc" ok={status?.pandoc} />
          <Badge label={`OCR${status ? ' · ' + status.ocrLanguages : ''}`} ok={status?.tesseract} />
          <Badge label={`Embed${status ? ' · ' + status.embeddingsModel : ''}`} ok={status?.embeddingsAvailable} />
          <button className="themebtn" title={theme === 'dark' ? 'Chuyển sang giao diện sáng' : 'Chuyển sang giao diện tối'}
                  onClick={toggleTheme}>
            {theme === 'dark' ? '☀' : '☾'}
          </button>
          <button className="iconbtn" title="Cài đặt AI provider" onClick={() => setSettingsOpen((v) => !v)}>
            ⚙ Cài đặt
          </button>
        </div>
      </header>

      {settingsOpen && <SettingsPanel onClose={() => setSettingsOpen(false)} />}

      <div className="workspace">
        <SourcesPanel
          ref={sourcesRef}
          status={status} docs={docs} selectedPath={selectedPath}
          onSelect={setSelectedPath} onView={openDoc}
          onIngested={() => { refreshDocs(); ragStats().then(setStats).catch(() => {}) }}
          onBusyChange={setIngesting}
        />
        <ChatPane
          docs={docs} selectedPath={selectedPath} stats={stats} timeline={timeline} onAppend={appendTurn}
          onAttachClick={() => sourcesRef.current?.triggerUpload()}
          attachDisabled={ingesting}
        />
        <StudioPanel isCloud={isCloud} stats={stats} onStatsChange={setStats} onAppend={appendTurn} />
      </div>

      <Drawer open={docDrawerOpen} onClose={() => setDocDrawerOpen(false)} title={docDrawer?.title ?? 'Xem tài liệu'}>
        {docDrawerLoading ? <div className="empty">Đang tải…</div> : docDrawer && (
          <>
            <div className="pickrow" style={{ marginBottom: 8 }}>
              <button className="link" onClick={() => setDocDrawerRaw(!docDrawerRaw)}>
                {docDrawerRaw ? 'Xem đã render' : 'Xem Markdown thô'}
              </button>
              <button className="link" onClick={() => reveal(docDrawer.path)}>Mở file</button>
            </div>
            {docDrawerRaw
              ? <pre className="rawmd">{docDrawer.markdown}</pre>
              : <div className="rendered" dangerouslySetInnerHTML={{ __html: marked.parse(stripFrontmatter(docDrawer.markdown)) as string }} />}
          </>
        )}
      </Drawer>
    </div>
  )
}

// Handle exposed so the chat composer's 📎 button can open the same file picker as the dropzone
// below, without duplicating the upload/progress/error handling that lives here.
type SourcesPanelHandle = { triggerUpload: () => void }

// Left panel: drag-drop / pick documents to ingest, plus the running list of already-ingested
// sources. Ingestion knobs (provider, OCR, chunks…) are tucked into a collapsed <details> so they
// stay reachable without occupying screen center — see .claude/rules/ui-ux.md.
const SourcesPanel = forwardRef<SourcesPanelHandle, {
  status: Status | null
  docs: DocInfo[]
  selectedPath: string
  onSelect: (path: string) => void
  onView: (path: string) => void
  onIngested: () => void
  onBusyChange?: (busy: boolean) => void
}>(function SourcesPanel({ status, docs, selectedPath, onSelect, onView, onIngested, onBusyChange }, ref) {
  const [outputDir, setOutputDir] = useState('')
  const [opts, setOpts] = useState<ConvertOptions>({ provider: 'local', model: '', ai: true, ocr: true, chunks: false, index: true })
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [note, setNote] = useState<string | null>(null)
  const [dragOver, setDragOver] = useState(false)
  const [progress, setProgress] = useState<Progress | null>(null)
  const [uploadPct, setUploadPct] = useState<number | null>(null)
  const fileInput = useRef<HTMLInputElement>(null)
  const pollRef = useRef<number | null>(null)

  useImperativeHandle(ref, () => ({ triggerUpload: () => { if (!busy) fileInput.current?.click() } }), [busy])

  useEffect(() => { onBusyChange?.(busy) }, [busy, onBusyChange])

  useEffect(() => {
    if (!status) return
    setOutputDir((d) => d || status.defaultOutputDir)
    setOpts((o) => ({ ...o, provider: status.provider, model: status.model }))
  }, [status])

  // Stop the poller on unmount so it doesn't keep firing after the panel is gone.
  useEffect(() => () => { if (pollRef.current != null) window.clearInterval(pollRef.current) }, [])

  function upload(files: FileList | null) {
    if (!files || files.length === 0 || busy) return
    setBusy(true); setError(null); setNote(null); setProgress(null); setUploadPct(0)
    // Poll embedding progress AND the docs list while the request is in flight: a long document can
    // take a while to convert/embed, and without this the dropzone would just say "Đang xử lý…" with
    // no feedback — and a newly-written .md only shows up in "Nguồn" once we refetch it. The file is
    // written to docs/ during conversion, well before indexing/embedding finishes, so this makes it
    // appear as soon as it exists rather than only after the whole request completes.
    pollRef.current = window.setInterval(() => { getProgress().then(setProgress).catch(() => {}); onIngested() }, 500)
    uploadFiles(files, opts, outputDir.trim(), (pct) => setUploadPct(pct))
      .then((res) => {
        const ok = res.results.filter((r) => r.success).length
        const fail = res.results.filter((r) => !r.success && !r.skipped).length
        setNote(`✓ ${ok} tài liệu đã nạp` + (fail > 0 ? ` · ${fail} lỗi` : '')
          + (res.indexedChunks != null ? ` · ${res.indexedChunks} chunk` : ''))
        onIngested()
      })
      .catch((e) => setError(e instanceof Error ? e.message : String(e)))
      .finally(() => {
        setBusy(false); setProgress(null); setUploadPct(null)
        if (pollRef.current != null) { window.clearInterval(pollRef.current); pollRef.current = null }
      })
  }

  return (
    <aside className="sources">
      <div className="srchead">Nguồn</div>

      <div
        className={'dropzone' + (dragOver ? ' over' : '') + (busy ? ' busy' : '')}
        onDragOver={(e) => { e.preventDefault(); if (!busy) setDragOver(true) }}
        onDragLeave={() => setDragOver(false)}
        onDrop={(e) => { e.preventDefault(); setDragOver(false); if (!busy) upload(e.dataTransfer.files) }}
        onClick={() => { if (!busy) fileInput.current?.click() }}
      >
        <div className="dz-icon">⬆</div>
        <div className="dz-title">{ingestStatusLabel(busy, uploadPct, progress)}</div>
        {(() => {
          if (!busy) return <div className="dim" style={{ fontSize: 11 }}>Kéo–thả hoặc bấm để chọn PDF/Word/Excel/CSV…</div>
          const barPct = uploadPct != null && uploadPct < 100 ? uploadPct : progress?.active ? progress.pct : null
          // Between "upload done" and "embedding reports active" there's no known %— show an
          // indeterminate sliding bar instead of nothing, so the dropzone never goes visually dead
          // while a document is still converting.
          return barPct != null
            ? <div className="progressbar"><div className="progressbar-fill" style={{ width: barPct + '%' }} /></div>
            : <div className="progressbar indeterminate"><div className="progressbar-fill" /></div>
        })()}
        <input ref={fileInput} type="file" multiple hidden disabled={busy}
               onChange={(e) => { upload(e.target.files); e.currentTarget.value = '' }} />
      </div>

      {note && <div className="srcnote">{note}</div>}
      {error && <div className="alert err" style={{ margin: 0 }}>{error}</div>}

      <details className="advopts">
        <summary>Tuỳ chọn nâng cao</summary>
        <label className="field small">
          <span>Lưu kết quả vào</span>
          <input value={outputDir} onChange={(e) => setOutputDir(e.target.value)} spellCheck={false} />
        </label>
        <Toggle label="Sinh metadata bằng AI" checked={opts.ai} onChange={(v) => setOpts({ ...opts, ai: v })} />
        <Toggle label="OCR cho PDF scan" checked={opts.ocr} onChange={(v) => setOpts({ ...opts, ocr: v })} />
        <Toggle label="Lập chỉ mục RAG" checked={opts.index} onChange={(v) => setOpts({ ...opts, index: v })} />
        <Toggle label="Xuất kèm .chunks.json" checked={opts.chunks} onChange={(v) => setOpts({ ...opts, chunks: v })} />
        <label className="field small">
          <span>Mô hình AI (local)</span>
          <select value={opts.model} onChange={(e) => setOpts({ ...opts, provider: 'local', model: e.target.value })}>
            <option value="qwen2.5:3b">Qwen 2.5 3B — nhẹ, nhanh</option>
            <option value="qwen3.5:9b">Qwen 3.5 9B — chất lượng cao</option>
          </select>
        </label>
      </details>

      <div className="srclist">
        {docs.length === 0 && <div className="dim srcempty">Chưa có tài liệu nào.</div>}
        {docs.map((d) => {
          const icon = docIconInfo(d.sourceExt)
          const size = formatSize(d.sizeBytes)
          return (
            <div key={d.path} className={'doccard' + (d.path === selectedPath ? ' active' : '')}
                 onClick={() => { onSelect(d.path); onView(d.path) }} title={`${d.title} — bấm để xem`}>
              <span className={'doc-icon ' + icon.cls}>{icon.label}</span>
              <span className="doc-body">
                <span className="doc-title">{d.title}</span>
                <span className="doc-meta">
                  {size && <span>{size}</span>}
                  {d.pageCount != null && <span>· {d.pageCount} trang</span>}
                  <span className="doc-status"><span className="doc-status-dot" /> Đã xử lý</span>
                </span>
              </span>
              <span className="doc-actions">
                <button className="doc-actionbtn" title="Mở thư mục"
                        onClick={(e) => { e.stopPropagation(); reveal(d.path) }}>📂</button>
              </span>
            </div>
          )
        })}
      </div>
    </aside>
  )
})

// Vietnamese + English cues the composer uses to route a message instead of always asking the RAG index.
const SUMMARIZE_RE = /(tóm tắt|tom tat|summar(y|ize|ise)|tldr)/i
const SOURCE_RE = /(nguồn|nguon|trích dẫn|trich dan|bằng chứng|bang chung|evidence|citation|(where\W+(.*\W)?(from|come)))/i
// A message at least this long is treated as a pasted passage to act on, not just an instruction.
const PASTE_MIN_LEN = 220

// Finds the most recent AI-generated text in the timeline, so "cái này nguồn ở đâu?" / "summarize
// that" without a pasted passage can fall back to whatever the assistant said last.
function lastTurnText(timeline: TimelineTurn[]): string | null {
  for (let i = timeline.length - 1; i >= 0; i--) {
    const t = timeline[i]
    if (t.kind === 'ask' && t.a.answer) return t.a.answer
    if (t.kind === 'summary' && t.result.summary) return t.result.summary
    if (t.kind === 'sources' && t.result.answer) return t.result.answer
  }
  return null
}

// Center panel: one continuous chat, like Claude chat / NotebookLM. The composer understands intent
// instead of requiring separate screens — paste a passage and ask "tóm tắt giúp tôi" / "summarize
// this" or "nguồn ở đâu" / "give me the evidence" and it routes to the right tool automatically,
// falling back to a plain RAG question otherwise. The Studio panel's forms remain for precise,
// manual control (pick an exact document + section).
function ChatPane({ docs, selectedPath, stats, timeline, onAppend, onAttachClick, attachDisabled }: {
  docs: DocInfo[]
  selectedPath: string
  stats: RagStats | null
  timeline: TimelineTurn[]
  onAppend: (t: TimelineTurn) => void
  onAttachClick: () => void
  attachDisabled?: boolean
}) {
  const [q, setQ] = useState('')
  const [busy, setBusy] = useState(false)
  const [err, setErr] = useState<string | null>(null)
  const scroller = useRef<HTMLDivElement>(null)

  useEffect(() => { scroller.current?.scrollTo({ top: scroller.current.scrollHeight }) }, [timeline, busy])

  function submit(overrideText?: string) {
    const raw = (overrideText ?? q).trim()
    if (!raw || busy) return
    setBusy(true); setErr(null)

    const pasted = raw.length >= PASTE_MIN_LEN ? raw : null
    const selectedTitle = docs.find((d) => d.path === selectedPath)?.title
    let job: Promise<void>

    if (SOURCE_RE.test(raw)) {
      const ctx = lastTurnText(timeline)
      const passage = pasted ?? ctx ?? raw
      const label = pasted ? 'Tìm nguồn cho đoạn bạn vừa dán' : ctx ? 'Tìm nguồn cho câu trả lời trước' : undefined
      job = findSources(passage).then((result) => onAppend({ kind: 'sources', q: raw, label, result }))
    } else if (SUMMARIZE_RE.test(raw) && pasted) {
      job = summarizeText(pasted).then((result) => onAppend({ kind: 'summary', q: raw, label: 'Đã tóm tắt đoạn bạn vừa dán', result }))
    } else if (SUMMARIZE_RE.test(raw) && selectedPath) {
      job = summarize(selectedPath).then((result) => onAppend({
        kind: 'summary', q: raw, label: `Đã tóm tắt tài liệu: ${selectedTitle ?? fileName(selectedPath)}`, result,
      }))
    } else if (SUMMARIZE_RE.test(raw) && lastTurnText(timeline)) {
      job = summarizeText(lastTurnText(timeline)!).then((result) => onAppend({
        kind: 'summary', q: raw, label: 'Đã tóm tắt nội dung câu trả lời trước', result,
      }))
    } else {
      job = ragAsk(raw).then((a) => onAppend({ kind: 'ask', q: raw, a }))
    }

    job.then(() => setQ(''))
      .catch((e) => setErr(e instanceof Error ? e.message : String(e)))
      .finally(() => setBusy(false))
  }

  const emptyMsg = docs.length === 0
    ? 'Kéo tài liệu vào panel "Nguồn" bên trái để bắt đầu.'
    : stats && stats.chunks === 0
      ? 'Tài liệu đã nạp nhưng chưa lập chỉ mục — bật "Lập chỉ mục RAG" khi nạp tài liệu mới.'
      : 'Đặt câu hỏi, dán một đoạn văn để tóm tắt, hoặc hỏi nguồn của một nhận định — mình sẽ tự hiểu.'

  return (
    <div className="askmain">
      <div className="chat" ref={scroller}>
        {timeline.length === 0 && !busy && (
          <div className="chat-empty">
            <div className="chat-empty-icon">◆</div>
            <div className="chat-empty-title">Sẵn sàng đọc tài liệu cùng bạn</div>
            <div className="chat-empty-sub">{emptyMsg}</div>
            {docs.length > 0 && (
              <div className="suggest-grid">
                <div className="suggest-card" onClick={() => submit('Tóm tắt giúp tôi')}>
                  <span className="suggest-icon">💬</span>
                  <span>
                    <div className="suggest-title">Tóm tắt giúp tôi</div>
                    <div className="suggest-desc">Tóm tắt nội dung chính của tài liệu</div>
                  </span>
                </div>
                <div className="suggest-card" onClick={() => submit('Cái này nguồn ở đâu?')}>
                  <span className="suggest-icon">📍</span>
                  <span>
                    <div className="suggest-title">Cái này nguồn ở đâu?</div>
                    <div className="suggest-desc">Trích dẫn và nguồn gốc của thông tin</div>
                  </span>
                </div>
                <div className="suggest-card" onClick={() => submit('Give me the evidence for this')}>
                  <span className="suggest-icon">🔍</span>
                  <span>
                    <div className="suggest-title">Give me the evidence for this</div>
                    <div className="suggest-desc">Tìm bằng chứng trong tài liệu hỗ trợ cho nhận định</div>
                  </span>
                </div>
              </div>
            )}
          </div>
        )}
        {timeline.map((t, i) => <TimelineItem key={i} t={t} />)}
        {busy && <div className="empty">Đang xử lý…</div>}
      </div>
      {err && <div className="alert err">{err}</div>}
      <div className="askbar">
        <div className="askbar-row">
          <button className="composer-iconbtn" title="Đính kèm tài liệu" disabled={busy || attachDisabled} onClick={onAttachClick}>📎</button>
          <textarea value={q} placeholder="Hỏi, dán đoạn văn để tóm tắt, hoặc hỏi nguồn…" rows={2}
                    onChange={(e) => setQ(e.target.value)}
                    onKeyDown={(e) => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); submit() } }} />
          <button className="primary" disabled={busy} onClick={() => submit()}>Gửi →</button>
        </div>
        <div className="askbar-hint">Enter để gửi, Shift+Enter xuống dòng</div>
      </div>
    </div>
  )
}

// Right panel: tools that act on free text and post their result into the shared chat timeline
// instead of opening a separate screen. Summarizing a specific document/section is handled by the
// chat composer itself (paste text or say "tóm tắt" — see SUMMARIZE_RE in ChatPane).
function StudioPanel({ isCloud, stats, onStatsChange, onAppend }: {
  isCloud: boolean
  stats: RagStats | null
  onStatsChange: (s: RagStats) => void
  onAppend: (t: TimelineTurn) => void
}) {
  const [sfText, setSfText] = useState('')
  const [sfBusy, setSfBusy] = useState(false)
  const [sfErr, setSfErr] = useState<string | null>(null)

  function runFindSources() {
    const passage = sfText.trim()
    if (!passage || sfBusy) return
    setSfBusy(true); setSfErr(null)
    findSources(passage)
      .then((result) => {
        onAppend({ kind: 'sources', q: `Tìm nguồn · ${passage.length > 80 ? passage.slice(0, 80) + '…' : passage}`, result })
        setSfText('')
      })
      .catch((e) => setSfErr(e instanceof Error ? e.message : String(e)))
      .finally(() => setSfBusy(false))
  }

  function doReset() {
    if (!window.confirm('Xoá toàn bộ chỉ mục RAG? (không xoá file Markdown đã xuất)')) return
    ragReset().then(onStatsChange).catch(() => {})
  }

  return (
    <aside className="studio">
      <div className="srchead">Studio</div>

      <div className="tool">
        <div className="tool-title"><span className="tool-icon">🌐</span> Tìm nguồn trên web</div>
        {!isCloud ? (
          <div className="dim" style={{ fontSize: 12 }}>Cần chế độ <b>Cloud · Gemini</b> — bấm "⚙ Cài đặt" ở trên.</div>
        ) : (
          <>
            <textarea value={sfText} rows={3} placeholder="Dán đoạn văn cần tìm nguồn…"
                      onChange={(e) => setSfText(e.target.value)} style={{ width: '100%', resize: 'vertical' }} />
            <button className="primary" disabled={sfBusy || !sfText.trim()} onClick={runFindSources}>
              {sfBusy ? 'Đang tra cứu…' : 'Tìm nguồn →'}
            </button>
            {sfErr && <div className="alert err">{sfErr}</div>}
          </>
        )}
      </div>

      {stats && (
        <div className="tool">
          <div className="tool-title">Kho tri thức</div>
          <div className="statgrid">
            <Stat icon="📑" k="Tài liệu" v={stats.documents} />
            <Stat icon="🧩" k="Chunk" v={stats.chunks} />
          </div>
          <div className="dim" style={{ fontSize: 11 }}>Vector: {stats.vectorAcceleration ? 'sqlite-vec' : 'cosine (C#)'}</div>
          <button className="link" onClick={doReset}>Xoá chỉ mục</button>
        </div>
      )}
    </aside>
  )
}

function TimelineItem({ t }: { t: TimelineTurn }) {
  if (t.kind === 'ask') return <Turn q={t.q} a={t.a} />
  if (t.kind === 'summary') return <SummaryTurn q={t.q} label={t.label} result={t.result} />
  return <SourcesTurn q={t.q} label={t.label} result={t.result} />
}

function SummaryTurn({ q, label, result }: { q: string; label?: string; result: SummaryResult }) {
  const html = useMemo(() => marked.parse(result.summary || '') as string, [result.summary])
  return (
    <div className="turn">
      <div className="qbubble">{q}</div>
      <div className="abubble">
        {label && <div className="turn-note">{label}</div>}
        {!result.grounded && result.note && <div className="alert note">{result.note}</div>}
        <div className="rendered" dangerouslySetInnerHTML={{ __html: html }} />
      </div>
    </div>
  )
}

function SourcesTurn({ q, label, result }: { q: string; label?: string; result: WebSourceResult }) {
  const html = useMemo(() => marked.parse(result.answer || '') as string, [result.answer])

  return (
    <div className="turn">
      <div className="qbubble">{q}</div>
      <div className="abubble">
        {label && <div className="turn-note">{label}</div>}
        {result.note && <div className="alert note">{result.note}</div>}
        {result.answer && <div className="rendered" dangerouslySetInnerHTML={{ __html: html }} />}
        {result.sources.length > 0 && (
          <div className="cites">
            <span className="chips-label">Nguồn web</span>
            {result.sources.map((s, i) => (
              <a key={i} className="cite" href={s.url} target="_blank" rel="noreferrer" title={s.url}>
                [{i + 1}] {s.title}
              </a>
            ))}
          </div>
        )}
      </div>
    </div>
  )
}

function Turn({ q, a }: { q: string; a: RagAnswer }) {
  const html = useMemo(() => marked.parse(a.answer || '') as string, [a.answer])

  return (
    <div className="turn">
      <div className="qbubble">{q}</div>
      <div className="abubble">
        {!a.grounded && a.note && <div className="alert note">{a.note}</div>}
        <div className="rendered" dangerouslySetInnerHTML={{ __html: html }} />
        {a.citations.length > 0 && (
          <div className="cites">
            <span className="chips-label">Nguồn</span>
            {a.citations.map((c) => (
              <button key={c.index} className="cite" title={c.snippet}
                      onClick={() => c.sourcePath && reveal(c.sourcePath)}>
                [{c.index}] {c.docTitle ?? fileName(c.sourcePath ?? '?')}{c.page != null ? `, tr.${c.page}` : ''}
              </button>
            ))}
          </div>
        )}
      </div>
    </div>
  )
}

// Lets the user switch the AI provider between Local (Ollama, offline) and Cloud (Gemini free-tier
// API key). In Local mode, a separate Gemini key can also be set just for "Tìm nguồn web" — it runs
// alongside Local (chat/embeddings stay offline) instead of requiring a full switch to Cloud mode.
// Both are saved via /api/setup and applied on next app restart (the chat/embedding/grounding clients
// are built once at startup, so there is no live hot-swap).
function SettingsPanel({ onClose }: { onClose: () => void }) {
  const [mode, setMode] = useState<'local' | 'cloud'>('local')
  const [apiKey, setApiKey] = useState('')
  const [chatModel, setChatModel] = useState('gemini-3.7-flash')
  const [hasKey, setHasKey] = useState(false)
  const [busy, setBusy] = useState(false)
  const [note, setNote] = useState<string | null>(null)
  const [err, setErr] = useState<string | null>(null)
  const [guideOpen, setGuideOpen] = useState(false)
  const [mainTest, setMainTest] = useState<{ busy: boolean; result: TestGeminiResult | null }>({ busy: false, result: null })

  // Independent Gemini key that runs *alongside* Local mode just for "Tìm nguồn web" (web grounding
  // needs Gemini; Ollama can't do it) — lets chat/embeddings stay Local/offline/private while this one
  // feature borrows Gemini in parallel, instead of forcing a full switch to Cloud mode.
  const [hasGroundingKey, setHasGroundingKey] = useState(false)
  const [groundingKey, setGroundingKey] = useState('')
  const [groundingBusy, setGroundingBusy] = useState(false)
  const [groundingTest, setGroundingTest] = useState<{ busy: boolean; result: TestGeminiResult | null }>({ busy: false, result: null })

  useEffect(() => {
    getSetup().then((s) => {
      setMode(s.mode)
      setHasKey(s.hasApiKey)
      setHasGroundingKey(s.hasGroundingKey)
      if (s.mode === 'cloud' && s.chatModel) setChatModel(s.chatModel)
    }).catch(() => {})
  }, [])

  function save() {
    if (mode === 'cloud' && !apiKey.trim() && !hasKey) { setErr('Nhập API key của Gemini trước khi lưu.'); return }
    setBusy(true); setErr(null); setNote(null)
    saveSetup(mode, apiKey.trim() || undefined, mode === 'cloud' ? chatModel : undefined, groundingKey.trim() || undefined)
      .then((r) => {
        setHasKey(mode === 'cloud' ? (hasKey || !!apiKey.trim()) : false)
        setHasGroundingKey(hasGroundingKey || !!groundingKey.trim())
        setApiKey('')
        setGroundingKey('')
        setNote(r.storeReset
          ? 'Đã lưu. Model embedding đã đổi nên chỉ mục RAG bị xoá — khởi động lại ứng dụng rồi nạp lại tài liệu.'
          : 'Đã lưu. Khởi động lại ứng dụng để áp dụng.')
      })
      .catch((e) => setErr(e instanceof Error ? e.message : String(e)))
      .finally(() => setBusy(false))
  }

  function removeGrounding() {
    setGroundingBusy(true); setErr(null)
    saveSetup(mode, undefined, undefined, undefined, true)
      .then(() => {
        setHasGroundingKey(false); setGroundingKey(''); setGroundingTest({ busy: false, result: null })
        setNote('Đã gỡ key Tìm nguồn web. Khởi động lại ứng dụng để áp dụng.')
      })
      .catch((e) => setErr(e instanceof Error ? e.message : String(e)))
      .finally(() => setGroundingBusy(false))
  }

  function testKey(which: 'main' | 'grounding') {
    const key = (which === 'main' ? apiKey : groundingKey).trim()
    const has = which === 'main' ? hasKey : hasGroundingKey
    if (!key && !has) return
    const setState = which === 'main' ? setMainTest : setGroundingTest
    setState({ busy: true, result: null })
    testGeminiKey(key || undefined, which, which === 'main' ? chatModel : undefined)
      .then((result) => setState({ busy: false, result }))
      .catch((e) => setState({ busy: false, result: { ok: false, error: e instanceof Error ? e.message : String(e) } }))
  }

  return (
    <>
      <div className={'settingspop' + (guideOpen ? ' pushed' : '')}>
        <div className="settingshead">
          <span>Cài đặt AI</span>
          <button className="link" onClick={onClose}>✕</button>
        </div>

        <div className="modepick">
          <label className={'modeopt' + (mode === 'local' ? ' active' : '')}>
            <input type="radio" name="ai-mode" checked={mode === 'local'} onChange={() => setMode('local')} />
            <div>
              <div className="modetitle">Local · Ollama</div>
              <div className="dim" style={{ fontSize: 11 }}>Chạy offline trên máy, riêng tư, miễn phí</div>
            </div>
          </label>
          <label className={'modeopt' + (mode === 'cloud' ? ' active' : '')}>
            <input type="radio" name="ai-mode" checked={mode === 'cloud'} onChange={() => setMode('cloud')} />
            <div>
              <div className="modetitle">Cloud · Gemini</div>
              <div className="dim" style={{ fontSize: 11 }}>Dùng API key miễn phí của Google, chất lượng cao hơn</div>
            </div>
          </label>
        </div>

        {mode === 'cloud' && (
          <div className="cloudform">
            <label className="field small">
              <span>Gemini API key{hasKey && !apiKey ? ' (đã lưu — để trống nếu không đổi)' : ''}</span>
              <div className="keyrow">
                <input type="password" value={apiKey} placeholder={hasKey ? '••••••••••••' : 'Dán API key vào đây'}
                       onChange={(e) => { setApiKey(e.target.value); setMainTest({ busy: false, result: null }) }} spellCheck={false} />
                <button type="button" className="link" disabled={mainTest.busy || (!apiKey.trim() && !hasKey)}
                        onClick={() => testKey('main')}>{mainTest.busy ? 'Đang kiểm tra…' : 'Test kết nối'}</button>
              </div>
              {mainTest.result && <TestResultLine result={mainTest.result} />}
              <button className="link" onClick={() => setGuideOpen(true)}>Hướng dẫn tại đây →</button>
            </label>
            <label className="field small">
              <span>Model</span>
              <select value={chatModel} onChange={(e) => setChatModel(e.target.value)}>
                <option value="gemini-3.7-flash">Gemini 3.7 Flash — mới nhất, miễn phí</option>
                <option value="gemini-3.1-flash-lite">Gemini 3.1 Flash-Lite — nhanh & rẻ hơn</option>
              </select>
            </label>
          </div>
        )}

        {mode === 'local' && (
          <div className="cloudform">
            <label className="field small">
              <span>🔎 Tìm nguồn web bằng Gemini (tuỳ chọn){hasGroundingKey && !groundingKey ? ' — đã bật, để trống nếu không đổi' : ''}</span>
              <div className="keyrow">
                <input type="password" value={groundingKey}
                       placeholder={hasGroundingKey ? '••••••••••••' : 'Dán Gemini API key để bật Tìm nguồn web'}
                       onChange={(e) => { setGroundingKey(e.target.value); setGroundingTest({ busy: false, result: null }) }} spellCheck={false} />
                <button type="button" className="link" disabled={groundingTest.busy || (!groundingKey.trim() && !hasGroundingKey)}
                        onClick={() => testKey('grounding')}>{groundingTest.busy ? 'Đang kiểm tra…' : 'Test kết nối'}</button>
              </div>
              {groundingTest.result && <TestResultLine result={groundingTest.result} />}
              <div className="dim" style={{ fontSize: 11 }}>
                Chat và embeddings vẫn chạy Local (Ollama) như bình thường — key này chỉ dùng riêng cho Tìm nguồn web, chạy song song với Local.
              </div>
              {hasGroundingKey && (
                <button type="button" className="link" disabled={groundingBusy} onClick={removeGrounding}>
                  {groundingBusy ? 'Đang gỡ…' : 'Gỡ key này'}
                </button>
              )}
            </label>
          </div>
        )}

        {note && <div className="alert note">{note}</div>}
        {err && <div className="alert err">{err}</div>}

        <div className="pickrow">
          <button className="primary" disabled={busy} onClick={save}>{busy ? 'Đang lưu…' : 'Lưu'}</button>
        </div>
      </div>

      <Drawer open={guideOpen} onClose={() => setGuideOpen(false)} title="Cách lấy Gemini API key miễn phí">
        <ol className="guide-steps">
          <li>Mở <a href="https://aistudio.google.com/apikey" target="_blank" rel="noreferrer">Google AI Studio</a> và đăng nhập bằng tài khoản Google.</li>
          <li>Bấm <b>Create API key</b> (hoặc <b>Get API key</b>).</li>
          <li>Chọn hoặc tạo một Google Cloud project khi được hỏi — gói miễn phí không cần thẻ tín dụng.</li>
          <li>Copy chuỗi API key vừa tạo.</li>
          <li>Quay lại ô <b>Gemini API key</b> ở Cài đặt và dán vào, rồi bấm <b>Lưu</b>.</li>
        </ol>
        <div className="alert note">
          Gói miễn phí có giới hạn số lượt gọi/phút — đủ dùng cho cá nhân. Bạn có thể để panel này mở
          và vẫn thao tác trên ô nhập key hoặc phần còn lại của ứng dụng cùng lúc.
        </div>
      </Drawer>
    </>
  )
}

function TestResultLine({ result }: { result: TestGeminiResult }) {
  return (
    <div className="dim" style={{ fontSize: 11, color: result.ok ? 'var(--ok)' : 'var(--err)' }}>
      {result.ok ? `✓ Kết nối OK (${result.model})` : `✗ ${result.error}`}
    </div>
  )
}

// Slides in from the right without a blocking backdrop, so the user can read this panel and keep
// working elsewhere in the app (Settings form, source list, chat…) at the same time.
function Drawer({ open, title, onClose, children }: { open: boolean; title: string; onClose: () => void; children?: React.ReactNode }) {
  return (
    <aside className={'drawer' + (open ? ' open' : '')} aria-hidden={!open}>
      <div className="drawerhead">
        <span>{title}</span>
        <button className="link" onClick={onClose}>✕ Đóng</button>
      </div>
      <div className="drawerbody">{children}</div>
    </aside>
  )
}

const Stat = ({ icon, k, v }: { icon: string; k: string; v: number }) => (
  <div className="statcard">
    <span className="statcard-icon">{icon}</span>
    <span className="metacell"><span className="mk">{k}</span><span className="mv">{v}</span></span>
  </div>
)
const Badge = ({ label, ok }: { label: string; ok?: boolean }) =>
  <span className={'badge ' + (ok === undefined ? 'neutral' : ok ? 'ok' : 'off')}>{label} {ok === undefined ? '' : ok ? '✓' : '✗'}</span>
const Toggle = ({ label, checked, onChange }: { label: string; checked: boolean; onChange: (v: boolean) => void }) =>
  <label className="toggle"><input type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} /><span>{label}</span></label>

function fileName(p: string) { return p.split(/[\\/]/).pop() ?? p }

// Maps the original source file's extension to a colored icon badge for the Sources list, so
// PDFs/Word/Excel are visually distinct at a glance. Deliberately keyed off the file extension
// (backend's source_file frontmatter field) rather than the document_type field — an AI metadata
// pass can freely rewrite document_type to any free-form string ("manual", "report"…), but the
// extension is a fixed, reliable signal.
function docIconInfo(sourceExt?: string): { cls: string; label: string } {
  switch (sourceExt) {
    case '.pdf': return { cls: 't-pdf', label: 'PDF' }
    case '.docx': case '.doc': case '.rtf': case '.odt': return { cls: 't-word', label: 'DOC' }
    case '.xlsx': case '.xls': return { cls: 't-sheet', label: 'XLS' }
    case '.csv': return { cls: 't-sheet', label: 'CSV' }
    case '.html': case '.htm': return { cls: 't-web', label: 'WEB' }
    case '.epub': return { cls: 't-book', label: 'PUB' }
    case '.md': case '.markdown': return { cls: 't-text', label: 'MD' }
    default: return { cls: 't-text', label: 'TXT' }
  }
}

function formatSize(bytes?: number): string | null {
  if (!bytes) return null
  if (bytes < 1024 * 1024) return Math.round(bytes / 1024) + ' KB'
  return (bytes / (1024 * 1024)).toFixed(1) + ' MB'
}

// Picks the right label for whichever phase of the ingest is actually running right now, so the
// dropzone never just says a generic "processing" the whole time a large document is converting
// and embedding.
function ingestStatusLabel(busy: boolean, uploadPct: number | null, progress: Progress | null): string {
  if (!busy) return '+ Thêm tài liệu'
  if (uploadPct != null && uploadPct < 100) return `Đang tải lên… ${uploadPct}%`
  if (progress?.active && progress.stage === 'embedding')
    return `Đang tạo embedding… ${progress.done}/${progress.total} (${progress.pct}%)`
  return 'Đang chuyển đổi tài liệu…'
}

function stripFrontmatter(md: string): string {
  if (md.startsWith('---')) {
    const end = md.indexOf('\n---', 3)
    if (end >= 0) {
      const after = md.indexOf('\n', end + 1)
      return after >= 0 ? md.slice(after + 1) : ''
    }
  }
  return md
}
