# Kerkenez Ticket Sync Hub (`kticket_sync_hub.py`)

A tiny, zero-dependency reference implementation of the **`kt-sync/1`** protocol ([docs/SYNC_PROTOCOL.md](../docs/SYNC_PROTOCOL.md)).  
Runs anywhere Python 3 is available—Docker, Linux VPS, Raspberry Pi, or embedded **Entware** routers (Keenetic, OpenWrt, Asuswrt-Merlin) behind direct LAN IP, Tailscale, Nginx/Caddy, or **KeenDNS**.

---

## 1. Docker Quick Start

```bash
cd sync-hub
docker build -t kticket-sync-hub .

docker run -d \
  --name kticket-sync \
  --restart unless-stopped \
  -p 8787:8787 \
  -v kticket_sync_data:/data \
  -e KTICKET_SYNC_TOKEN="replace-with-a-strong-random-token" \
  kticket-sync-hub
```

Test it:
```bash
curl http://127.0.0.1:8787/v1/info
```

In Kerkenez Ticket (**Settings → Remote Sync Hub**) or CLI:
```bash
kticket sync config --url "http://<server-ip>:8787" --token "replace-with-a-strong-random-token" --enable
kticket sync test
kticket sync now
```

---

## 2. Embedded Entware Router Setup (Keenetic / OpenWrt)

> **Important:** Store `hub.db` and `blobs/` on an attached USB/SSD drive (`/opt/var/kticket-sync`), **not** on router internal flash.

1. Install Python 3 via `opkg`:
   ```sh
   opkg update
   opkg install python3-light python3-sqlite3 python3-urllib python3-email
   ```
   *(If using the full `python3` package, all stdlib modules are already included.)*

2. Copy `kticket_sync_hub.py` to `/opt/bin/kticket_sync_hub.py` and make it executable:
   ```sh
   chmod +x /opt/bin/kticket_sync_hub.py
   mkdir -p /opt/var/kticket-sync
   ```

3. Create `/opt/etc/init.d/S99kticket-sync`:
   ```sh
   #!/bin/sh
   ENABLED=yes
   PROCS=python3
   ARGS="/opt/bin/kticket_sync_hub.py --host 0.0.0.0 --port 8787 --data-dir /opt/var/kticket-sync --token YOUR_STRONG_TOKEN"
   PREARGS=""
   DESC="Kerkenez Ticket Sync Hub"

   . /opt/etc/init.d/rc.func
   ```
   ```sh
   chmod +x /opt/etc/init.d/S99kticket-sync
   /opt/etc/init.d/S99kticket-sync start
   ```

4. **Connecting over KeenDNS or Nginx/Caddy subpath:**
   - **Direct LAN IP:** `http://192.168.1.1:8787`
   - **KeenDNS / Reverse Proxy Subpath** *(e.g. forwarding `https://mybox.keenetic.link/kticket/*` → `http://127.0.0.1:8787/kticket/*`)*:
     Pass `--base-path /kticket` to `kticket_sync_hub.py` (or strip `/kticket` in your reverse proxy) and set `ServerBaseUrl` to `https://mybox.keenetic.link/kticket`.

---

## 3. Multi-User / Per-Account Tokens

To isolate tokens per account (`default`, `work`, `team-alpha`), pass `--tokens-file /data/tokens.json`:

```json
{
  "default": "token-for-personal-bucket",
  "work": "token-for-work-bucket",
  "team-alpha": "shared-team-token"
}
```

Each account maintains an independent sequence cursor, change log, and `blobs/<account_id>/` directory.
