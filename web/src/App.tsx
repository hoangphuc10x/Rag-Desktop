import { useEffect, useMemo, useRef, useState } from 'react'
import { marked } from 'marked'
import {
  getStatus, reveal, uploadFiles, ragAsk, ragStats, ragReset, listDocs, docOutline, summarize, findSources,
  type ConvertOptions, type FileResult, type Status, type RagAnswer, type RagStats,
  type DocInfo, type HeadingNode, type SummaryResult, type WebSourceResult,
} from './api'

export default function App() {
  const [status, setStatus] = useState<Status | null>(null)
  const [tab, setTab] = useState<'ingest' | 'ask' | 'summarize'>('ingest')
  const [outputDir, setOutputDir] = useState('')
  const [opts, setOpts] = useState<ConvertOptions>({ provider: 'local', model: '', ai: true, ocr: true, chunks: false, index: true })

  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [note, setNote] = useState<string | null>(null)
  const [results, setResults] = useState<FileResult[]>([])
  const [indexInfo, setIndexInfo] = useState<{ chunks: number; entities: number; relations: number } | null>(null)
  const [selected, setSelected] = useState(0)
  const [rawView, setRawView] = useState(false)
  const [dragOver, setDragOver] = useState(false)

  const fileInput = useRef<HTMLInputElement>(null)
  const dirInput = useRef<HTMLInputElement>(null)

  useEffect(() => {
    getStatus().then((s) => {
      setStatus(s)
      setOutputDir(s.defaultOutputDir)
      setOpts((o) => ({ ...o, provider: s.provider, model: s.model }))
    }).catch((e) => setError(String(e)))
  }, [])

  // Enable whole-folder selection on the hidden directory picker.
  useEffect(() => {
    const el = dirInput.current
    if (el) { el.setAttribute('webkitdirectory', ''); el.setAttribute('directory', ''); el.setAttribute('multiple', '') }
  }, [])

  function upload(files: FileList | null) {
    if (!files || files.length === 0) return
    setBusy(true); setError(null); setNote(null); setIndexInfo(null)
    uploadFiles(files, opts, outputDir.trim())
      .then((res) => {
        setResults(res.results); setNote(res.note ?? null); setOutputDir(res.outputDir); setSelected(0)
        setIndexInfo(res.indexedChunks != null
          ? { chunks: res.indexedChunks, entities: res.indexedEntities ?? 0, relations: res.indexedRelations ?? 0 }
          : null)
      })
      .catch((e) => setError(e instanceof Error ? e.message : String(e)))
      .finally(() => setBusy(false))
  }

  const current = results[selected]
  const okCount = results.filter((r) => r.success).length
  const failCount = results.filter((r) => !r.success && !r.skipped).length

  return (
    <div className="app">
      <header className="topbar">
        <div className="brand"><span className="logo">◆</span> BIND<span className="dim"> · Graph-RAG</span></div>
        <div className="tabs">
          <button className={'tab' + (tab === 'ingest' ? ' active' : '')} onClick={() => setTab('ingest')}>Nạp tài liệu</button>
          <button className={'tab' + (tab === 'ask' ? ' active' : '')} onClick={() => setTab('ask')}>Hỏi–đáp</button>
          <button className={'tab' + (tab === 'summarize' ? ' active' : '')} onClick={() => setTab('summarize')}>Tóm tắt</button>
        </div>
        <div className="badges">
          <Badge label="Marker" ok={status ? status.marker : undefined} />
          <Badge label="Pandoc" ok={status?.pandoc} />
          <Badge label={`OCR${status ? ' · ' + status.ocrLanguages : ''}`} ok={status?.tesseract} />
          <Badge label={`Embed${status ? ' · ' + status.embeddingsModel : ''}`} ok={status?.embeddingsAvailable} />
        </div>
      </header>

      {tab === 'ingest' ? (
        <div className="body">
          <aside className="panel">
            <div
              className={'dropzone big' + (dragOver ? ' over' : '')}
              onDragOver={(e) => { e.preventDefault(); setDragOver(true) }}
              onDragLeave={() => setDragOver(false)}
              onDrop={(e) => { e.preventDefault(); setDragOver(false); upload(e.dataTransfer.files) }}
              onClick={() => fileInput.current?.click()}
            >
              <div className="dz-icon">⬆</div>
              <div className="dz-title">Kéo–thả tài liệu vào đây</div>
              <div className="dim">PDF · Word · Excel · CSV · HTML · TXT — nhiều tệp cùng lúc</div>
              <input ref={fileInput} type="file" multiple hidden
                     onChange={(e) => { upload(e.target.files); e.currentTarget.value = '' }} />
              <input ref={dirInput} type="file" hidden
                     onChange={(e) => { upload(e.target.files); e.currentTarget.value = '' }} />
            </div>

            <div className="pickrow">
              <button className="primary" disabled={busy} onClick={() => fileInput.current?.click()}>
                {busy ? 'Đang xử lý…' : 'Chọn tệp'}
              </button>
            </div>

            <label className="field small">
              <span>Lưu kết quả vào</span>
              <input value={outputDir} onChange={(e) => setOutputDir(e.target.value)} spellCheck={false} />
            </label>

            <div className="options">
              <Toggle label="Sinh metadata bằng AI" checked={opts.ai} onChange={(v) => setOpts({ ...opts, ai: v })} />
              <Toggle label="OCR cho PDF scan" checked={opts.ocr} onChange={(v) => setOpts({ ...opts, ocr: v })} />
              <Toggle label="Lập chỉ mục Graph-RAG" checked={opts.index} onChange={(v) => setOpts({ ...opts, index: v })} />
              <Toggle label="Xuất kèm .chunks.json" checked={opts.chunks} onChange={(v) => setOpts({ ...opts, chunks: v })} />

              <label className="field small">
                <span>Mô hình AI (local)</span>
                <select value={opts.model}
                        onChange={(e) => setOpts({ ...opts, provider: 'local', model: e.target.value })}>
                  <option value="qwen2.5:3b">Qwen 2.5 3B — nhẹ, nhanh</option>
                  <option value="qwen3.5:9b">Qwen 3.5 9B — chất lượng cao</option>
                </select>
              </label>
            </div>

            {results.length > 0 && (
              <div className="summary">
                <span>
                  {okCount} chuyển · {failCount} lỗi
                  {indexInfo && <><br />{indexInfo.chunks} chunk · {indexInfo.entities} thực thể · {indexInfo.relations} quan hệ</>}
                </span>
                <button className="link" onClick={() => reveal(outputDir)}>Mở thư mục xuất</button>
              </div>
            )}
          </aside>

          <section className="results">
            {error && <div className="alert err">{error}</div>}
            {note && <div className="alert note">{note}</div>}

            <div className="reslist">
              {results.map((r, i) => (
                <button key={r.source + i}
                        className={'resitem' + (i === selected ? ' active' : '')}
                        onClick={() => setSelected(i)}>
                  <span className={'dot ' + (r.success ? 'ok' : r.skipped ? 'skip' : 'err')} />
                  <span className="name">{fileName(r.source)}</span>
                  {r.metadata?.language && <span className="tag">{r.metadata.language}</span>}
                  {r.metadata?.ocrUsed && <span className="tag">ocr</span>}
                </button>
              ))}
              {results.length === 0 && !busy && (
                <div className="empty">Chưa có kết quả. Kéo–thả hoặc chọn tệp để bắt đầu.</div>
              )}
              {busy && <div className="empty">Đang chuyển đổi &amp; lập chỉ mục…</div>}
            </div>
          </section>

          <main className="viewer">
            {current ? <Viewer result={current} raw={rawView} onToggle={() => setRawView(!rawView)} /> :
              <div className="placeholder">Chọn một tệp ở giữa để xem Markdown &amp; metadata.</div>}
          </main>
        </div>
      ) : tab === 'ask' ? (
        <AskView />
      ) : (
        <SummarizeView provider={status?.provider} />
      )}
    </div>
  )
}

function AskView() {
  const [q, setQ] = useState('')
  const [busy, setBusy] = useState(false)
  const [turns, setTurns] = useState<{ q: string; a: RagAnswer }[]>([])
  const [stats, setStats] = useState<RagStats | null>(null)
  const [err, setErr] = useState<string | null>(null)
  const scroller = useRef<HTMLDivElement>(null)

  useEffect(() => { ragStats().then(setStats).catch(() => {}) }, [])
  useEffect(() => { scroller.current?.scrollTo({ top: scroller.current.scrollHeight }) }, [turns, busy])

  function submit() {
    const question = q.trim()
    if (!question || busy) return
    setBusy(true); setErr(null)
    ragAsk(question)
      .then((a) => { setTurns((t) => [...t, { q: question, a }]); setQ(''); ragStats().then(setStats).catch(() => {}) })
      .catch((e) => setErr(e instanceof Error ? e.message : String(e)))
      .finally(() => setBusy(false))
  }

  function doReset() {
    if (!window.confirm('Xoá toàn bộ chỉ mục Graph-RAG? (không xoá file Markdown đã xuất)')) return
    ragReset().then((s) => { setStats(s); setTurns([]) }).catch((e) => setErr(String(e)))
  }

  const emptyMsg = stats && stats.chunks === 0
    ? 'Kho tri thức trống — hãy nạp tài liệu ở tab “Nạp tài liệu” trước.'
    : 'Đặt câu hỏi về các tài liệu đã nạp. Câu trả lời sẽ kèm trích dẫn nguồn.'

  return (
    <div className="askview">
      <div className="askmain">
        <div className="chat" ref={scroller}>
          {turns.length === 0 && !busy && <div className="empty">{emptyMsg}</div>}
          {turns.map((t, i) => <Turn key={i} q={t.q} a={t.a} />)}
          {busy && <div className="empty">Đang truy vấn đồ thị &amp; tổng hợp…</div>}
        </div>
        {err && <div className="alert err">{err}</div>}
        <div className="askbar">
          <textarea value={q} placeholder="Hỏi bằng tiếng Việt hoặc tiếng Anh…  (⌘/Ctrl + Enter để gửi)" rows={2}
                    onChange={(e) => setQ(e.target.value)}
                    onKeyDown={(e) => { if (e.key === 'Enter' && (e.metaKey || e.ctrlKey)) { e.preventDefault(); submit() } }} />
          <button className="primary" disabled={busy} onClick={submit}>Hỏi →</button>
        </div>
      </div>
      <aside className="askside">
        <div className="field small"><span>Kho tri thức</span></div>
        {stats && (
          <>
            <div className="statgrid">
              <Stat k="Tài liệu" v={stats.documents} />
              <Stat k="Chunk" v={stats.chunks} />
              <Stat k="Thực thể" v={stats.entities} />
              <Stat k="Quan hệ" v={stats.relations} />
            </div>
            <div className="dim" style={{ fontSize: 11 }}>Vector: {stats.vectorAcceleration ? 'sqlite-vec' : 'cosine (C#)'}</div>
          </>
        )}
        <button className="link" onClick={doReset}>Xoá chỉ mục</button>
      </aside>
    </div>
  )
}

function SummarizeView({ provider }: { provider?: string }) {
  const [docs, setDocs] = useState<DocInfo[]>([])
  const [path, setPath] = useState('')
  const [outline, setOutline] = useState<HeadingNode[]>([])
  const [headingId, setHeadingId] = useState<number | ''>('') // '' = whole document
  const [busy, setBusy] = useState(false)
  const [result, setResult] = useState<SummaryResult | null>(null)
  const [err, setErr] = useState<string | null>(null)

  const isCloud = provider === 'gemini'

  useEffect(() => { listDocs().then(setDocs).catch((e) => setErr(String(e))) }, [])

  function selectDoc(p: string) {
    setPath(p); setOutline([]); setHeadingId(''); setResult(null); setErr(null)
    if (!p) return
    docOutline(p).then(setOutline).catch((e) => setErr(e instanceof Error ? e.message : String(e)))
  }

  function run() {
    if (!path || busy) return
    setBusy(true); setErr(null); setResult(null)
    summarize(path, headingId === '' ? undefined : headingId)
      .then(setResult)
      .catch((e) => setErr(e instanceof Error ? e.message : String(e)))
      .finally(() => setBusy(false))
  }

  const html = useMemo(() => (result?.summary ? marked.parse(result.summary) as string : ''), [result])
  const docTitle = docs.find((d) => d.path === path)?.title

  return (
    <div className="askview">
      <div className="askmain">
        <div className="chat">
          {docs.length === 0 && <div className="empty">Chưa có tài liệu nào — hãy nạp tài liệu ở tab “Ingest” trước.</div>}
          {docs.length > 0 && !result && !busy && (
            <div className="empty">Chọn tài liệu và một chương/mục ở bên phải, rồi bấm “Tóm tắt”.</div>
          )}
          {busy && <div className="empty">Đang tóm tắt…</div>}
          {result && (
            <div className="turn">
              <div className="abubble">
                <div className="chips-label">
                  Nguồn: {docTitle ?? fileName(path)}
                  {result.sectionPath ? ` · ${result.sectionPath}` : ' · Toàn bộ tài liệu'}
                </div>
                {!result.grounded && result.note && <div className="alert note">{result.note}</div>}
                <div className="rendered" dangerouslySetInnerHTML={{ __html: html }} />
              </div>
            </div>
          )}
          {err && <div className="alert err">{err}</div>}
          <SourceFinder isCloud={isCloud} seed={result?.summary} />
        </div>
      </div>
      <aside className="askside">
        <label className="field small">
          <span>Tài liệu</span>
          <select value={path} onChange={(e) => selectDoc(e.target.value)}>
            <option value="">— chọn tài liệu —</option>
            {docs.map((d) => <option key={d.path} value={d.path}>{d.title}</option>)}
          </select>
        </label>

        {path && (
          <label className="field small">
            <span>Phạm vi</span>
            <select value={headingId} onChange={(e) => setHeadingId(e.target.value === '' ? '' : Number(e.target.value))}>
              <option value="">Toàn bộ tài liệu</option>
              {outline.map((h) => (
                <option key={h.id} value={h.id}>{' '.repeat((h.level - 1) * 2)}{h.title}</option>
              ))}
            </select>
          </label>
        )}

        <button className="primary" disabled={!path || busy} onClick={run}>{busy ? 'Đang tóm tắt…' : 'Tóm tắt →'}</button>
        {path && outline.length === 0 && (
          <div className="dim" style={{ fontSize: 11 }}>Tài liệu không có tiêu đề chương/mục — chỉ tóm tắt được toàn bộ.</div>
        )}
      </aside>
    </div>
  )
}

// Trace where a passage's information comes from on the public web (needs Gemini cloud mode).
function SourceFinder({ isCloud, seed }: { isCloud: boolean; seed?: string }) {
  const [text, setText] = useState('')
  const [busy, setBusy] = useState(false)
  const [res, setRes] = useState<WebSourceResult | null>(null)
  const [err, setErr] = useState<string | null>(null)

  function run() {
    const passage = text.trim()
    if (!passage || busy) return
    setBusy(true); setErr(null); setRes(null)
    findSources(passage)
      .then(setRes)
      .catch((e) => setErr(e instanceof Error ? e.message : String(e)))
      .finally(() => setBusy(false))
  }

  const answerHtml = useMemo(() => (res?.answer ? marked.parse(res.answer) as string : ''), [res])

  return (
    <div className="turn">
      <div className="abubble">
        <div className="chips-label">Tìm nguồn trên Internet</div>
        {!isCloud ? (
          <div className="alert note">
            Tính năng này dùng Google Search của Gemini. Hãy vào <b>Cài đặt</b> và chọn chế độ <b>Cloud · Gemini</b> để bật.
          </div>
        ) : (
          <>
            <p className="dim" style={{ fontSize: 12 }}>
              Dán một đoạn/nhận định để tra cứu nguồn gốc trên web.
              {seed && <> <button className="link" onClick={() => setText(seed)}>Dùng bản tóm tắt</button></>}
            </p>
            <textarea value={text} rows={3} placeholder="Dán đoạn văn cần tìm nguồn…"
                      onChange={(e) => setText(e.target.value)}
                      style={{ width: '100%', resize: 'vertical' }} />
            <div className="pickrow" style={{ marginTop: 6 }}>
              <button className="primary" disabled={busy || !text.trim()} onClick={run}>
                {busy ? 'Đang tra cứu…' : 'Tìm nguồn →'}
              </button>
            </div>
            {err && <div className="alert err">{err}</div>}
            {res && (
              <>
                {res.note && <div className="alert note">{res.note}</div>}
                {res.answer && <div className="rendered" dangerouslySetInnerHTML={{ __html: answerHtml }} />}
                {res.sources.length > 0 && (
                  <div className="cites">
                    <span className="chips-label">Nguồn web</span>
                    {res.sources.map((s, i) => (
                      <a key={i} className="cite" href={s.url} target="_blank" rel="noreferrer" title={s.url}>
                        [{i + 1}] {s.title}
                      </a>
                    ))}
                  </div>
                )}
              </>
            )}
          </>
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
        {chips('Thực thể', a.entities)}
        {chips('Quan hệ', a.relations)}
      </div>
    </div>
  )
}

function Viewer({ result, raw, onToggle }: { result: FileResult; raw: boolean; onToggle: () => void }) {
  const m = result.metadata
  const body = useMemo(() => stripFrontmatter(result.markdown ?? ''), [result.markdown])
  const html = useMemo(() => (raw ? '' : marked.parse(body) as string), [body, raw])

  if (!result.success) {
    return <div className="placeholder">
      <h3>{fileName(result.source)}</h3>
      <p className={result.skipped ? 'dim' : 'errtext'}>
        {result.skipped ? 'Bỏ qua: ' + (result.skipReason ?? '') : 'Lỗi: ' + (result.error ?? '')}
      </p>
    </div>
  }

  return (
    <div className="viewerinner">
      <div className="vhead">
        <h2>{m?.title ?? fileName(result.source)}</h2>
        <button className="link" onClick={onToggle}>{raw ? 'Xem đã render' : 'Xem Markdown thô'}</button>
      </div>

      {m && (
        <div className="meta">
          {m.summary && <p className="summary-text">{m.summary}</p>}
          <div className="metagrid">
            <Meta k="Loại" v={m.documentType} />
            <Meta k="Ngôn ngữ" v={m.language} />
            <Meta k="Số trang" v={m.pageCount?.toString()} />
            <Meta k="Số từ" v={m.wordCount?.toString()} />
            <Meta k="Tác giả" v={m.author} />
            <Meta k="Model" v={m.metadataModel} />
          </div>
          {chips('Tags', m.tags)}
          {chips('Keywords', m.keywords)}
          {chips('Thực thể', m.entities)}
        </div>
      )}

      {raw
        ? <pre className="rawmd">{result.markdown}</pre>
        : <div className="rendered" dangerouslySetInnerHTML={{ __html: html }} />}
    </div>
  )
}

function chips(label: string, items?: string[]) {
  if (!items || items.length === 0) return null
  return <div className="chips"><span className="chips-label">{label}</span>{items.map((t, i) => <span key={i} className="chip">{t}</span>)}</div>
}

const Meta = ({ k, v }: { k: string; v?: string }) => v ? <div className="metacell"><span className="mk">{k}</span><span className="mv">{v}</span></div> : null
const Stat = ({ k, v }: { k: string; v: number }) => <div className="metacell"><span className="mk">{k}</span><span className="mv">{v}</span></div>
const Badge = ({ label, ok }: { label: string; ok?: boolean }) =>
  <span className={'badge ' + (ok === undefined ? 'neutral' : ok ? 'ok' : 'off')}>{label} {ok === undefined ? '' : ok ? '✓' : '✗'}</span>
const Toggle = ({ label, checked, onChange }: { label: string; checked: boolean; onChange: (v: boolean) => void }) =>
  <label className="toggle"><input type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} /><span>{label}</span></label>

function fileName(p: string) { return p.split(/[\\/]/).pop() ?? p }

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
