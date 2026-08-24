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
  mode: 'local' | 'cloud'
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
  grounded: boolean
  note?: string
}

export interface RagStats {
  documents: number
  chunks: number
  databasePath: string
  vectorAcceleration: boolean
}

export interface DocInfo {
  path: string
  title: string
  sourceExt?: string
  sizeBytes?: number
  pageCount?: number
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

export interface SetupInfo {
  mode: 'local' | 'cloud'
  chatModel: string
  hasApiKey: boolean
  hasGroundingKey: boolean
}

export interface SetupResult {
  ok: boolean
  restartRequired: boolean
  storeReset: boolean
}

export interface TestGeminiResult {
  ok: boolean
  model?: string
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

// XHR (not fetch) so onUploadPct can report real byte-level transfer progress — fetch has no
// portable upload-progress hook. Used while the file itself is going over the wire, before the
// server even starts extracting/embedding it (see /api/progress for that later phase).
export function uploadFiles(
  files: FileList, opts: ConvertOptions, outputDir: string, onUploadPct?: (pct: number) => void,
): Promise<ConvertResponse> {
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

  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest()
    xhr.open('POST', '/api/upload')
    xhr.upload.onprogress = (e) => {
      if (onUploadPct && e.lengthComputable) onUploadPct(Math.round((e.loaded / e.total) * 100))
    }
    xhr.onload = () => {
      if (xhr.status >= 200 && xhr.status < 300) {
        try { resolve(JSON.parse(xhr.responseText)) }
        catch { reject(new Error('Phản hồi không hợp lệ từ server.')) }
        return
      }
      let msg = `HTTP ${xhr.status}`
      try { msg = JSON.parse(xhr.responseText).error ?? msg } catch { /* ignore */ }
      reject(new Error(msg))
    }
    xhr.onerror = () => reject(new Error('Lỗi kết nối tới server.'))
    xhr.send(fd)
  })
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

export async function docContent(path: string): Promise<{ path: string; markdown: string }> {
  const r = await fetch('/api/docs/content?path=' + encodeURIComponent(path))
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

export async function summarizeText(text: string): Promise<SummaryResult> {
  const r = await fetch('/api/summarize-text', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ text }),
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

export interface Progress {
  active: boolean
  stage: 'embedding' | ''
  done: number
  total: number
  pct: number
}

export async function getProgress(): Promise<Progress> {
  const r = await fetch('/api/progress')
  if (!r.ok) return asError(r)
  return r.json()
}

export async function getSetup(): Promise<SetupInfo> {
  const r = await fetch('/api/setup')
  if (!r.ok) return asError(r)
  return r.json()
}

export async function saveSetup(
  mode: 'local' | 'cloud', apiKey?: string, chatModel?: string,
  groundingApiKey?: string, clearGroundingKey?: boolean,
): Promise<SetupResult> {
  const r = await fetch('/api/setup', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ mode, apiKey, chatModel, groundingApiKey, clearGroundingKey }),
  })
  if (!r.ok) return asError(r)
  return r.json()
}

// Tests a Gemini key before saving it (or, with apiKey omitted, re-tests whichever key is already
// saved for `which`). Never round-trips the key to anywhere but this one request.
export async function testGeminiKey(apiKey: string | undefined, which: 'main' | 'grounding', model?: string): Promise<TestGeminiResult> {
  const r = await fetch('/api/setup/test-gemini', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ apiKey, which, model }),
  })
  if (!r.ok) return asError(r)
  return r.json()
}
