export interface Status {
  pandoc: boolean
  tesseract: boolean
  docling: boolean
  doclingEnabled: boolean
  provider: string
  model: string
  baseUrl: string
  defaultOutputDir: string
  ocrLanguages: string
  embeddingsModel: string
  embeddingsAvailable: boolean
  ragGraph: boolean
  configured: boolean
  mode: string
}

export interface OllamaStatus {
  installed: boolean
  serverUp: boolean
  models: string[]
  needed: string[]
  missing: string[]
}

export interface SetupConfig {
  mode: 'local' | 'cloud'
  provider?: string
  model?: string
  apiKey?: string
}

export interface SaveSetupResult {
  ok: boolean
  restartRequired: boolean
  storeReset: boolean
}

export interface Metadata {
  title?: string
  summary?: string
  documentType?: string
  language?: string
  tags?: string[]
  keywords?: string[]
  entities?: string[]
  author?: string
  sourceFileName?: string
  pageCount?: number
  wordCount?: number
  ocrUsed?: boolean
  metadataModel?: string
  sourceBytes?: number
}

export interface FileResult {
  source: string
  output?: string
  success: boolean
  skipped: boolean
  skipReason?: string
  error?: string
  metadata?: Metadata
  markdown?: string
}

export interface ConvertResponse {
  outputDir: string
  note?: string
  results: FileResult[]
  indexedChunks?: number
  indexedEntities?: number
  indexedRelations?: number
}

export interface ConvertOptions {
  provider: string
  model: string
  ai: boolean
  ocr: boolean
  chunks: boolean
  index: boolean
}

export interface Citation {
  index: number
  chunkId: number
  docTitle?: string
  sourcePath?: string
  page?: number
  snippet: string
}

export interface RagAnswer {
  answer: string
  citations: Citation[]
  entities: string[]
  relations: string[]
  grounded: boolean
  note?: string
}

export interface RagStats {
  documents: number
  chunks: number
  entities: number
  relations: number
  databasePath: string
  vectorAcceleration: boolean
}

export interface DocInfo {
  path: string
  title: string
}

export interface HeadingNode {
  id: number
  level: number
  title: string
  path: string
}

export interface SummaryResult {
  summary: string
  sectionTitle?: string
  sectionPath?: string
  sourceChars: number
  grounded: boolean
  note?: string
}

export interface WebSource {
  title: string
  url: string
}

export interface WebSourceResult {
  available: boolean
  answer: string
  sources: WebSource[]
  note?: string
}

export interface UpdateStatus {
  installed: boolean
  currentVersion?: string
  newVersion?: string
  error?: string
}

async function asError(r: Response): Promise<never> {
  let msg = `HTTP ${r.status}`
  try { msg = (await r.json()).error ?? msg } catch { /* ignore */ }
  throw new Error(msg)
}

export async function getStatus(): Promise<Status> {
  const r = await fetch('/api/status')
  if (!r.ok) return asError(r)
  return r.json()
}

export async function convertPath(
  inputPath: string,
  outputDir: string,
  opts: ConvertOptions,
): Promise<ConvertResponse> {
  const r = await fetch('/api/convert', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ inputPath, outputDir, ...opts }),
  })
  if (!r.ok) return asError(r)
  return r.json()
}

export async function uploadFiles(files: FileList, opts: ConvertOptions, outputDir: string): Promise<ConvertResponse> {
  const fd = new FormData()
  // Preserve the folder structure when a directory is picked (webkitRelativePath).
  Array.from(files).forEach((f) => {
    const rel = (f as File & { webkitRelativePath?: string }).webkitRelativePath
    fd.append('files', f, rel && rel.length > 0 ? rel : f.name)
  })
  fd.append('outputDir', outputDir)
  fd.append('provider', opts.provider)
  fd.append('model', opts.model)
  fd.append('ai', String(opts.ai))
  fd.append('ocr', String(opts.ocr))
  fd.append('chunks', String(opts.chunks))
  const r = await fetch('/api/upload', { method: 'POST', body: fd })
  if (!r.ok) return asError(r)
  return r.json()
}

export async function reveal(path: string): Promise<void> {
  await fetch('/api/reveal', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ path }),
  })
}

export async function ragAsk(question: string): Promise<RagAnswer> {
  const r = await fetch('/api/rag/ask', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ question }),
  })
  if (!r.ok) return asError(r)
  return r.json()
}

export async function ragStats(): Promise<RagStats> {
  const r = await fetch('/api/rag/stats')
  if (!r.ok) return asError(r)
  return r.json()
}

export async function ragReset(): Promise<RagStats> {
  const r = await fetch('/api/rag/reset', { method: 'POST' })
  if (!r.ok) return asError(r)
  return r.json()
}

export async function listDocs(): Promise<DocInfo[]> {
  const r = await fetch('/api/docs')
  if (!r.ok) return asError(r)
  return r.json()
}

export async function docOutline(path: string): Promise<HeadingNode[]> {
  const r = await fetch('/api/docs/outline?path=' + encodeURIComponent(path))
  if (!r.ok) return asError(r)
  return r.json()
}

export async function summarize(path: string, headingId?: number): Promise<SummaryResult> {
  const r = await fetch('/api/summarize', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ path, headingId: headingId ?? null }),
  })
  if (!r.ok) return asError(r)
  return r.json()
}

export async function findSources(text: string): Promise<WebSourceResult> {
  const r = await fetch('/api/find-sources', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ text }),
  })
  if (!r.ok) return asError(r)
  return r.json()
}

export async function getOllama(): Promise<OllamaStatus> {
  const r = await fetch('/api/setup/ollama')
  if (!r.ok) return asError(r)
  return r.json()
}

export async function saveSetup(cfg: SetupConfig): Promise<SaveSetupResult> {
  const r = await fetch('/api/setup', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(cfg),
  })
  if (!r.ok) return asError(r)
  return r.json()
}

// Streams `ollama pull <model>` progress via Server-Sent Events. onProgress gets Ollama's raw
// status object ({status,total?,completed?}); returns a disposer to abort early.
export function pullModel(
  model: string,
  onProgress: (p: { status?: string; total?: number; completed?: number }) => void,
  onDone: () => void,
  onError: (msg: string) => void,
): () => void {
  const es = new EventSource(`/api/setup/ollama/pull?model=${encodeURIComponent(model)}`)
  es.onmessage = (e) => { try { onProgress(JSON.parse(e.data)) } catch { /* ignore */ } }
  es.addEventListener('done', () => { es.close(); onDone() })
  es.addEventListener('error', (e) => {
    es.close()
    let msg = 'Kết nối tải model thất bại'
    try { msg = JSON.parse((e as MessageEvent).data).error ?? msg } catch { /* ignore */ }
    onError(msg)
  })
  return () => es.close()
}

export async function checkUpdate(): Promise<UpdateStatus> {
  const r = await fetch('/api/update/check')
  if (!r.ok) return asError(r)
  return r.json()
}

export async function applyUpdate(): Promise<UpdateStatus> {
  const r = await fetch('/api/update/apply', { method: 'POST' })
  if (!r.ok) return asError(r)
  return r.json()
}
