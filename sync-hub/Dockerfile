FROM python:3.12-alpine

WORKDIR /app
COPY kticket_sync_hub.py /app/kticket_sync_hub.py

ENV KTICKET_SYNC_HOST=0.0.0.0 \
    KTICKET_SYNC_PORT=8787 \
    KTICKET_SYNC_DATA_DIR=/data \
    KTICKET_SYNC_MAX_BLOB_MB=50

VOLUME ["/data"]
EXPOSE 8787

ENTRYPOINT ["python3", "/app/kticket_sync_hub.py"]
