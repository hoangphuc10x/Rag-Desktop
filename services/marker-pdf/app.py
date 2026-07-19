"""BIND Marker PDF service.

A small FastAPI wrapper around `marker-pdf` that turns a PDF into high-quality
Markdown + extracted images. Runs on GPU (CUDA), Apple Silicon (MPS) or CPU.

The .NET ingestion pipeline calls this over HTTP instead of extracting PDFs
in-process, so PDF quality (layout, tables, equations, figures) is much better.

Endpoints
  GET  /health        -> device / model status
  POST /convert       -> multipart file upload  -> { markdown, images, metadata }
  POST /convert-path  -> { "path": "<local>" }   -> same (only when the file is
                         reachable on this machine's filesystem)

Marker's models are heavy, so they are loaded once at startup and reused. Marker
is not safe to run concurrently on one GPU, so conversions are serialised behind
a lock and executed in a worker thread to keep the event loop responsive.
"""
from __future__ import annotations

import asyncio
import base64
import io
import os
import tempfile
import time
from concurrent.futures import ThreadPoolExecutor
from contextlib import asynccontextmanager
from typing import Any

from fastapi import FastAPI, File, HTTPException, UploadFile
from fastapi.responses import JSONResponse
from pydantic import BaseModel

# --- device selection (must be set before importing torch/marker) -------------
DEVICE = os.environ.get("TORCH_DEVICE", "").strip().lower()
if not DEVICE:
    try:
        import torch

        if torch.cuda.is_available():
            DEVICE = "cuda"
        elif getattr(torch.backends, "mps", None) and torch.backends.mps.is_available():
            DEVICE = "mps"
        else:
            DEVICE = "cpu"
    except Exception:
        DEVICE = "cpu"
# Marker reads this env var to place its models.
os.environ.setdefault("TORCH_DEVICE", DEVICE)

PORT = int(os.environ.get("PORT", "8100"))

# Populated at startup.
_STATE: dict[str, Any] = {"models": None, "converter_cls": None, "load_error": None}
_convert_lock = asyncio.Lock()
_executor = ThreadPoolExecutor(max_workers=1)


def _load_models() -> None:
    """Load Marker models once. Records any error instead of crashing the server."""
    try:
        from marker.converters.pdf import PdfConverter  # noqa: F401
        from marker.models import create_model_dict

        _STATE["models"] = create_model_dict()
        _STATE["converter_cls"] = PdfConverter
        _STATE["load_error"] = None
    except Exception as exc:  # pragma: no cover - depends on env
        _STATE["load_error"] = f"{type(exc).__name__}: {exc}"


@asynccontextmanager
async def lifespan(_: FastAPI):
    # Load in a thread so a slow import doesn't block the event loop startup.
    await asyncio.get_event_loop().run_in_executor(_executor, _load_models)
    yield
    _executor.shutdown(wait=False)


app = FastAPI(title="BIND Marker PDF service", version="1.0", lifespan=lifespan)


class ConvertPathRequest(BaseModel):
    path: str


def _pil_to_base64_png(image) -> str | None:
    try:
        buf = io.BytesIO()
        # marker returns PIL images; normalise to PNG bytes.
        image.save(buf, format="PNG")
        return base64.b64encode(buf.getvalue()).decode("ascii")
    except Exception:
        return None


def _run_marker(pdf_path: str) -> dict[str, Any]:
    """Blocking Marker conversion. Runs inside the executor thread."""
    from marker.output import text_from_rendered

    converter = _STATE["converter_cls"](artifact_dict=_STATE["models"])
    rendered = converter(pdf_path)

    # text_from_rendered -> (markdown, extension, images{name: PIL.Image})
    markdown, _ext, images = text_from_rendered(rendered)

    encoded: dict[str, str] = {}
    for name, image in (images or {}).items():
        b64 = _pil_to_base64_png(image)
        if b64 is not None:
            encoded[name] = b64

    metadata = getattr(rendered, "metadata", None) or {}
    page_count = None
    if isinstance(metadata, dict):
        stats = metadata.get("page_stats")
        if isinstance(stats, list):
            page_count = len(stats)

    return {
        "markdown": markdown or "",
        "images": encoded,
        "metadata": {
            "page_count": page_count,
            "image_count": len(encoded),
            "marker": _summarize_metadata(metadata),
        },
    }


def _summarize_metadata(metadata: Any) -> dict[str, Any]:
    """Keep the metadata blob small — the full page_stats list can be large."""
    if not isinstance(metadata, dict):
        return {}
    keep = {}
    for key in ("table_of_contents", "languages"):
        if key in metadata:
            keep[key] = metadata[key]
    return keep


async def _convert(pdf_path: str) -> dict[str, Any]:
    if _STATE["converter_cls"] is None:
        raise HTTPException(
            status_code=503,
            detail=f"Marker models not loaded: {_STATE['load_error'] or 'still loading'}",
        )
    async with _convert_lock:
        started = time.time()
        loop = asyncio.get_event_loop()
        result = await loop.run_in_executor(_executor, _run_marker, pdf_path)
        result["metadata"]["elapsed_ms"] = int((time.time() - started) * 1000)
        return result


@app.get("/health")
async def health() -> JSONResponse:
    cuda = False
    try:
        import torch

        cuda = torch.cuda.is_available()
    except Exception:
        pass
    return JSONResponse(
        {
            "status": "ok" if _STATE["converter_cls"] is not None else "loading",
            "device": DEVICE,
            "cuda_available": cuda,
            "model_loaded": _STATE["converter_cls"] is not None,
            "load_error": _STATE["load_error"],
        }
    )


@app.post("/convert")
async def convert(file: UploadFile = File(...)) -> JSONResponse:
    name = file.filename or "upload.pdf"
    if not name.lower().endswith(".pdf"):
        raise HTTPException(status_code=400, detail="Only .pdf is supported")

    data = await file.read()
    if not data:
        raise HTTPException(status_code=400, detail="Empty upload")

    # Marker works from a path, so stage the upload to a temp file.
    with tempfile.NamedTemporaryFile(suffix=".pdf", delete=False) as tmp:
        tmp.write(data)
        tmp_path = tmp.name
    try:
        result = await _convert(tmp_path)
    finally:
        try:
            os.unlink(tmp_path)
        except OSError:
            pass
    return JSONResponse(result)


@app.post("/convert-path")
async def convert_path(req: ConvertPathRequest) -> JSONResponse:
    if not req.path or not os.path.isfile(req.path):
        raise HTTPException(status_code=400, detail=f"File not found: {req.path}")
    if not req.path.lower().endswith(".pdf"):
        raise HTTPException(status_code=400, detail="Only .pdf is supported")
    result = await _convert(req.path)
    return JSONResponse(result)


if __name__ == "__main__":
    import uvicorn

    uvicorn.run(app, host="0.0.0.0", port=PORT)
