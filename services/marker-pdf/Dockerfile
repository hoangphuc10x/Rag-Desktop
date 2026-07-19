# Marker PDF service on an NVIDIA GPU box.
# Build:  docker build -t bind-marker services/marker-pdf
# Run:    docker run --gpus all -p 8100:8100 bind-marker
FROM nvidia/cuda:12.1.1-runtime-ubuntu22.04

ENV DEBIAN_FRONTEND=noninteractive \
    PYTHONUNBUFFERED=1 \
    TORCH_DEVICE=cuda \
    PORT=8100

RUN apt-get update && apt-get install -y --no-install-recommends \
        python3.10 python3.10-venv python3-pip \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY requirements.txt .

# CUDA build of torch first, then the rest.
RUN python3.10 -m pip install --no-cache-dir --upgrade pip \
    && python3.10 -m pip install --no-cache-dir torch --index-url https://download.pytorch.org/whl/cu121 \
    && python3.10 -m pip install --no-cache-dir -r requirements.txt

COPY app.py .

EXPOSE 8100
CMD ["python3.10", "-m", "uvicorn", "app:app", "--host", "0.0.0.0", "--port", "8100"]
