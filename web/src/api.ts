export interface Status {
  pandoc: boolean
  tesseract: boolean
  marker: boolean
  markerEnabled: boolean
  provider: string
  model: string
  baseUrl: string
  defaultOutputDir: string
  ocrLanguages: string
  embeddingsModel: string
  embeddingsAvailable: boolean
  ragGraph: boolean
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
