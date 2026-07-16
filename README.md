# Bind — RAG-DESKTOP (Graph-RAG)

A **desktop RAG** system: ingest **PDF / Word / Excel / CSV / HTML / Markdown / text** (mainly **PDF**) →
AI-friendly **Markdown + YAML frontmatter**, **automatic metadata tagging**, while also **building a knowledge graph**
(entities + relations) and a vector index — then **ask questions** in natural language, with answers **that include source citations**.

- **.NET 8** is the RAG brain (orchestrates extraction, graph building, embedding, retrieval, answering) — runs on both **macOS (Apple Silicon)** and Windows.
- **PDFs are converted by the [Docling](https://github.com/docling-project/docling) CLI** (`docling`, `pip install docling`) — far higher quality (layout, tables, formulas, images). If `docling` isn't installed → automatic **fallback** to PdfPig in-process.
- **Lightweight Graph-RAG (LightRAG)**: each chunk is extracted by the LLM (entities, relations); a query = vector search → 1–2 hop expansion in the graph → LLM answers with citations.
- **Embedded store**: **SQLite + sqlite-vec** (a single `rag.db` file, no server needed). Without the sqlite-vec binary, it falls back to cosine in C#.
- **Embeddings**: **Ollama `bge-m3`** (1024d, multilingual / good for Vietnamese) via an OpenAI-compatible endpoint.
- **AI answering/metadata**: local (Ollama/LM Studio) or cloud (Anthropic SDK, OpenAI, Gemini).
- Graceful degradation: even without Docling/AI/OCR/embeddings you can still ingest Markdown; only the query part is limited.

Use it **2 ways**: the **desktop app** (drag-and-drop to ingest documents, **Q&A** tab) or the **CLI** (`bind-ingest` to ingest, `bind-ingest ask` to query).

## Overall architecture

```
Desktop (Photino + React) / CLI
  ├── Ingest docs:   file → (PDF? → Docling CLI) → Markdown → chunk
  │                  → LLM extracts entities/relations → embed → SQLite (nodes/edges/chunks/vec)
  └── Q&A:           question → embed → vector search + graph expansion → LLM answer + citations
        │ subprocess                             │ OpenAI-compat (chat + /v1/embeddings)
        ▼                                        ▼
  docling CLI (PDF → Markdown)                 Ollama: bge-m3 (embed) · qwen/claude (chat)
```

---

## 0. Run the desktop app (window) — fastest

The desktop app = **Photino** (native window, using WKWebView on Mac) + a **React/Vite** UI + a **.NET (Kestrel)** backend
that calls the Ingestion pipeline directly. Runs on **both macOS and Windows**.

```bash
bash scripts/run-desktop.sh
```

On the first run the script automatically runs `npm install` + builds React into `wwwroot`, then opens the **BIND — Ingestion** window.

**First-run Setup** — the app shows a one-time screen to pick the AI source (change it anytime via the **Cài đặt** button):
- **Local · miễn phí, offline** — runs on **Ollama**. The screen detects Ollama and pulls the two small models it needs (`qwen2.5:3b` chat ~1.9GB + `bge-m3` embeddings ~1.1GB) with a progress bar. Nothing leaves the machine.
- **Cloud · Gemini miễn phí** — paste a free API key from [aistudio.google.com/apikey](https://aistudio.google.com/apikey). Uses Gemini for chat (`gemini-2.0-flash`) and embeddings (`text-embedding-004`) — **no model download**, needs internet.

The choice is saved to `~/Library/Application Support/BIND/settings.json` (survives app updates); **restart the app to apply**. Switching between Local and Cloud changes the embedding dimensions, so the vector index is cleared — **re-ingest your documents after switching**.

Then, in the app:
1. Paste the path to a document **file** or **folder** (or **drag and drop** files into the box).
2. Choose options: AI on/off, OCR, `.chunks`, AI provider + model.
3. Click **Convert →**. Browse the result list and click each file to view the rendered Markdown + metadata.

> Can't open a window (server/headless)? Run `bash scripts/run-desktop.sh --server` then open the printed URL in a browser.

---

## 1. Install dependencies

```bash
bash scripts/setup-macos.sh
```

The script installs: **pandoc** (DOCX→MD), **tesseract + vie** (OCR), **poppler** (optional), **ollama** + pulls `qwen3:8b`.
Requires the **.NET 8 SDK** (`dotnet --version` ≥ 8). If you don't have it:

```bash
curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0
export PATH="$HOME/.dotnet:$PATH"
```

## 2. Build & test

```bash
dotnet build Bind.Ingestion.sln -c Release
dotnet test  Bind.Ingestion.sln
```

## 3. Run

```bash
# Ingest an entire folder (recursively) → Markdown + Graph-RAG indexing (Ollama qwen + bge-m3)
dotnet run --project src/Bind.Ingestion.Cli -- ./tai-lieu -o ./out

# Q&A over the ingested corpus (use the same --db as the out folder)
dotnet run --project src/Bind.Ingestion.Cli -- ask "Which part is WOHHUP responsible for?" --db ./out/rag.db

# Convert only, without RAG indexing
dotnet run --project src/Bind.Ingestion.Cli -- ./bao-cao.pdf -o ./out --no-index

# Build the vector index but skip entity/relation extraction (faster, fewer LLM calls)
dotnet run --project src/Bind.Ingestion.Cli -- ./tai-lieu --no-graph

# Use Claude cloud to generate metadata + extract the graph
export ANTHROPIC_API_KEY=sk-ant-...
dotnet run --project src/Bind.Ingestion.Cli -- ./tai-lieu --provider anthropic --model claude-opus-4-8
```

> **High-quality PDF:** install the Docling CLI (`pipx install docling`). It's fine not to — the pipeline falls back to PdfPig automatically. The first conversion downloads Docling's models.
> **Embeddings:** you need `ollama pull bge-m3` and `ollama serve` for indexing & Q&A.

After building, you can call the launcher directly:
```bash
./src/Bind.Ingestion.Cli/bin/Release/net8.0/bind-ingest ./tai-lieu -o ./out
```

### CLI options

| Flag | Meaning |
|----|---------|
| `-o, --out <dir>` | Output folder (default `./out`) |
| `--provider <p>` | `local` \| `openai` \| `anthropic` \| `gemini` \| `none` |
| `--model <id>` | Model id (e.g. `qwen3:8b`, `claude-opus-4-8`, `gpt-4o-mini`, `gemini-2.0-flash`) |
| `--base-url <url>` | Local endpoint (default `http://localhost:11434/v1`) |
| `--no-ai` | Skip AI, heuristics only |
| `--ocr` / `--no-ocr` | Enable/disable OCR for scanned PDFs (default on) |
| `--overwrite` / `--no-overwrite` | Overwrite or skip existing files (default overwrite) |
| `--no-recursive` | Don't recurse into subfolders |
| `--chunks` | Emit a `.chunks.json` sidecar |
| `--no-index` | Convert only, no Graph-RAG indexing |
| `--no-graph` | Build the vector index, skip LLM entity/relation extraction |
| `--db <path>` | SQLite file for Graph-RAG (default `<out>/rag.db`) |
| `--top-k <n>` | Number of chunks retrieved on `ask` (default 12) |
| `-v, --verbose` | Debug logging |

## 4. Configuration (`appsettings.json`)

Located in `src/Bind.Ingestion.Cli/appsettings.json`. Example switching to Claude:

```json
{
  "Ai": { "Provider": "anthropic", "Model": "claude-opus-4-8" }
}
```

> **Choose a model based on your machine (Apple M2 Pro, 16GB unified):**
> - `qwen3:8b` (Q4 ~5GB) — **recommended**, a good balance of quality/RAM.
> - `qwen3:14b` (~9GB) — works but is tight on RAM; close other apps.
> - `qwen3:4b` — light, fast, for weaker machines or when speed matters most.
>
> **Cloud (cheap metadata, high volume):** Anthropic defaults to `claude-opus-4-8`; if you need something **cheaper** for
> thousands of documents, change `Model` to `claude-haiku-4-5-20251001`.

API keys are read from environment variables when not set in the config: `ANTHROPIC_API_KEY`, `OPENAI_API_KEY`, `GEMINI_API_KEY`.

## 5. Output format

Each source file → one `<slug>.md`:

```markdown
---
title: Factory steel structure
summary: Document describing the main steel structural system…
document_type: report
language: vi
tags: [structure, steel, factory-building]
keywords: [H-beam, bolt, load]
entities: [WOHHUP, John Doe]
source_file: ket-cau.pdf
source_sha256: b5cbd1…
page_count: 12
word_count: 3421
ingested_at: 2026-07-01T05:35:35Z
metadata_model: local:qwen3:8b
---

# Document content in Markdown…
```

Embedded images are saved to `<slug>_assets/` and referenced with `![](…)`. With `--chunks`, you also get `<slug>.chunks.json`.

## 6. Architecture

```
src/Bind.Ingestion/            # core ingestion library (cross-platform)
  Abstractions/                # IDocumentExtractor, IChatModel, IOcrEngine, IMetadataEnricher
  Extraction/                  # DoclingExtractor(CLI→PdfPig fallback) · PdfExtractor(PdfPig) · Pandoc · Xlsx · PlainText · DoclingOptions
  Ocr/                         # TesseractCliOcrEngine (optional)
  Ai/                          # local(OpenAI-compat) · Anthropic(SDK) · Gemini + ChatModelFactory
  Metadata/                    # HeuristicMetadataEnricher + AiMetadataEnricher
  Markdown/                    # MarkdownRenderer + FrontmatterWriter(YamlDotNet)
  Chunking/                    # MarkdownChunker
  Pipeline/                    # IngestionPipeline (orchestrates conversion)
src/Bind.Rag/                  # Graph-RAG brain (refs Bind.Ingestion)
  Embeddings/                  # IEmbeddingModel + OpenAiCompatibleEmbeddingModel (Ollama bge-m3)
  Store/                       # RagStore (SQLite + sqlite-vec, fallback cosine C#)
  Indexing/                    # GraphExtractor (LLM triple) + GraphRagIndexer
  Query/                       # GraphRagRetriever + AnswerService
  RagService.cs                # facade: index + ask + stats + reset
src/Bind.Ingestion.Cli/        # CLI: ingest (bind-ingest) + ask (bind-ingest ask)
src/Bind.Ingestion.Desktop/    # Photino + Kestrel API (/api/convert, /api/rag/*) + React (web/)
tests/Bind.Ingestion.Tests/    # xUnit (ingestion + RAG store/extractor/docling)
```

- **Ingest:** extract → heuristic metadata → save images & rewrite → render Markdown → AI metadata → write `.md` → **chunk → extract entities/relations → embed → store in SQLite**.
- **Ask:** embed the question → vector search chunks + entities → 1–2 hop graph expansion → gather context → LLM answers **with `[n]` citations**.

## 7. Embed the LLM directly with LLamaSharp (for the Windows build)

By default the pipeline uses an OpenAI-compatible endpoint (Ollama) because on Mac it runs Metal automatically, is stable, and makes swapping models easy.
To **embed a GGUF directly into the process** (matching the WOHHUP stack: LLamaSharp + Vulkan on Windows / Metal on Mac),
just add a new `IChatModel` implementation and register it in `ChatModelFactory` — the rest of the pipeline
is unchanged:

```csharp
// dotnet add package LLamaSharp ; and backend: LLamaSharp.Backend.Vulkan (Windows) or .Metal (macOS)
public sealed class LlamaSharpChatModel : IChatModel { /* load GGUF, StatelessExecutor, generate text */ }
```

## 8. Package & distribute the desktop app (auto-update)

The desktop app ships as a **self-contained macOS build** (no .NET needed by the user) and updates itself via
**[Velopack](https://velopack.io) + GitHub Releases**. In-app update is wired in
[Updater.cs](src/Bind.Ingestion.Desktop/Updater.cs) (button **"Cập nhật"** in the app header, endpoints
`/api/update/check` and `/api/update/apply`); it is a no-op during `dotnet run`.

**Automatic (recommended)** — push a version tag; GitHub Actions builds, packages and publishes the release:
```bash
git tag v1.0.1 && git push origin v1.0.1     # triggers .github/workflows/release.yml (macos-14 runner)
```

**Manual** (on a Mac):
```bash
bash scripts/publish.sh                          # -> publish/osx-arm64 (builds web + self-contained .NET)
GITHUB_TOKEN=ghp_xxx bash scripts/package-release.sh 1.0.1   # vpk pack + upload GitHub Release
```

How updates reach users: they install once from **GitHub Releases** (`.dmg`). Every later `v*` tag publishes a new
release; the installed app sees it (`CheckForUpdatesAsync`), downloads a **delta**, and relaunches — no manual re-download.

> **macOS signing:** builds are unsigned, so Gatekeeper warns on first launch (right-click → *Open*, or
> `xattr -cr /Applications/BIND.app`). For public distribution, add an Apple **Developer ID** and pass
> `--signAppIdentity` / `--notaryProfile` to `vpk pack` (see `scripts/package-release.sh`).
> Windows/Intel builds: publish with `RID=win-x64` / `RID=osx-x64` on a matching runner (no cross-build).

## Notes
- Legacy binary formats **`.doc` / `.xls`** aren't supported directly — save them as `.docx` / `.xlsx`.
- OCR currently runs on the embedded images of a PDF page; for higher-quality full-page OCR of scanned pages, install `poppler`
  (rasterization) — coming in a later release.
- **sqlite-vec**: if a native binary (`vec0.{dylib,dll,so}`) sits next to the app or is pointed to via `Rag:SqliteVecPath`/`SQLITE_VEC_PATH`, vector search runs inside SQLite; otherwise it falls back to brute-force cosine in C# (fast enough for desktop scale).
- **Changing the embeddings model**: bge-m3 = **1024 dimensions**. If you switch to `nomic-embed-text` (768) you must update `Rag:Embeddings:Dimensions` and **re-ingest** the store (`bind-ingest ask`/UI → “Clear index” then re-ingest).
- **Cost**: entity/relation extraction calls the LLM for every chunk. For a large corpus use a local model (qwen) or `claude-haiku-4-5-20251001`; or `--no-graph` for vectors only.
- Reranker / Florence-2 (image captioning) are the next upgrade directions, not in this release.
