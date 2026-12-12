# Kerkenez Ticket Open Sync Protocol (`kt-sync/1`)

`kt-sync/1` is a minimal, HTTP+JSON delta synchronization protocol for **Kerkenez Ticket**.  
Any developer can implement a compatible sync hub in Python, Go, Rust, Node.js, C#, or shell/CGI on top of SQLite, PostgreSQL, or flat files—and run it anywhere from a Raspberry Pi or Docker container to an embedded Entware router behind direct LAN IP, Tailscale, Cloudflare Tunnel, Nginx/Caddy subpath proxies, or **KeenDNS**.

---

## 1. Design Principles

1. **Local-first always:** Clients read/write local SQLite (`tickets.db`) immediately and work offline indefinitely. Sync runs asynchronously and is strictly opt-in.
2. **Delta-only & idempotent:** Clients push and pull ordered change envelopes (`change_id` is globally unique). Re-sending a batch on flaky mobile/WAN links never duplicates data.
3. **Append-only notes + LWW metadata:** Work notes merge by `note_id` set-union (two people/agents commenting offline never overwrite each other). Ticket metadata uses Last-Write-Wins ordered by `(timestamp_utc, device_id)`.
4. **Content-addressed blobs:** Binary attachments and cold-archive shards (`.ktarchive.gz`) are stored once by lowercase hex `sha256`, deduplicated automatically, and pulled on demand.
5. **Account bucket isolation:** Every sync endpoint is scoped by `{account_id}` so personal, work, and team workspaces never mix.
6. **Transport & proxy agnostic:** Clients accept any `ServerBaseUrl` including scheme, port, and optional reverse-proxy base path (e.g., `http://192.168.1.1:8787`, `https://mybox.keenetic.link/kticket`).

---

## 2. Network & TLS Configuration

Clients derive endpoint URLs by trimming any trailing `/` from `ServerBaseUrl` and appending `/v1/...`:

| Scenario | Example `ServerBaseUrl` | Resulting `info` URL |
| :--- | :--- | :--- |
| Direct LAN / Entware Router | `http://192.168.1.1:8787` | `http://192.168.1.1:8787/v1/info` |
| KeenDNS + Reverse Proxy Subpath | `https://mybox.keenetic.link/kticket` | `https://mybox.keenetic.link/kticket/v1/info` |
| Tailscale / WireGuard Host | `http://100.64.0.12:8787` | `http://100.64.0.12:8787/v1/info` |
| Dedicated Subdomain | `https://tickets-sync.example.com` | `https://tickets-sync.example.com/v1/info` |

### Authentication Modes
Servers may enforce one of three modes (configured per account on the client):
- **`bearer`** *(recommended)*: `Authorization: Bearer <token>`
- **`header`**: `<CustomAuthHeaderName>: <CustomAuthHeaderValue>` (useful for reverse proxies / Cloudflare Access / router auth headers such as `X-Api-Key`)
- **`none`**: Unauthenticated (only for trusted localhost/WireGuard/LAN links)

Unauthorized requests MUST return HTTP `401` (missing/invalid credentials) or `403` (authenticated token does not have access to `{account_id}`).

### Self-Signed TLS & Certificate Pinning
For LAN/router HTTPS with self-signed certificates, the client supports:
- `AllowInsecureTls`: accepts self-signed certificates when no pin is set.
- `PinnedServerCertSha256`: 64-character hex SHA-256 leaf certificate fingerprint (case-insensitive, colons ignored). When set, the client accepts the certificate **only if** its SHA-256 matches the pin.

---

## 3. HTTP Endpoints

All JSON responses use `Content-Type: application/json; charset=utf-8`.  
Account IDs match `^[a-z0-9_-]{1,32}$` (case-normalized to lowercase).  
Blob hashes match `^[a-f0-9]{64}$` (lowercase hex SHA-256).

### 3.1 `GET <base>/v1/info`
Health & capability discovery endpoint (used by **Test Connection**). Should respond quickly without touching heavy tables.

**Response `200 OK`:**
```json
{
  "protocol": "kt-sync/1",
  "server_name": "kticket-sync-hub",
  "version": "1.0.0",
  "auth_required": true,
  "max_blob_bytes": 52428800,
  "server_time_utc": "2026-12-13T00:40:00.0000000Z"
}
```
> Note: `/v1/info` may be unauthenticated or authenticated; if the hub requires auth on `/v1/info`, clients send their configured auth header on `info` as well.

---

### 3.2 `POST <base>/v1/accounts/{account_id}/sync/push`
Appends a batch of client change envelopes to the server's ordered change log for `{account_id}`.

**Request Body:**
```json
{
  "device_id": "a1b2c3d4e5f60708",
  "changes": [
    {
      "change_id": "9f1d4e8b7a2c4f3d9a8e1b2c3d4e5f60",
      "entity_type": "ticket",
      "entity_id": "KT-12",
      "op": "upsert",
      "timestamp_utc": "2026-12-13T00:41:12.1234567Z",
      "device_id": "a1b2c3d4e5f60708",
      "payload": { ... }
    }
  ]
}
```

**Server Behavior:**
- Assign a strictly increasing monotonic integer `seq` per `{account_id}` (e.g., SQLite `AUTOINCREMENT` or `MAX(seq) + 1` inside a write transaction).
- Deduplicate by `(account_id, change_id)`: if `change_id` was already stored, do **not** insert a duplicate row and count it in `duplicates`.
- Preserve `timestamp_utc`, `device_id`, `entity_type`, `entity_id`, `op`, and `payload` verbatim.

**Response `200 OK`:**
```json
{
  "accepted": 1,
  "duplicates": 0,
  "latest_seq": 42
}
```

---

### 3.3 `GET <base>/v1/accounts/{account_id}/sync/pull?cursor={seq}&limit={n}`
Returns ordered changes for `{account_id}` with `seq > cursor`.

**Query Parameters:**
- `cursor` (integer, default `0`): last `seq` processed by the client.
- `limit` (integer, default `200`, server-clamped e.g. `1..500`): max changes returned in this page.

**Response `200 OK`:**
```json
{
  "cursor": 0,
  "next_cursor": 42,
  "has_more": false,
  "changes": [
    {
      "seq": 41,
      "change_id": "9f1d4e8b7a2c4f3d9a8e1b2c3d4e5f60",
      "entity_type": "ticket",
      "entity_id": "KT-12",
      "op": "upsert",
      "timestamp_utc": "2026-12-13T00:41:12.1234567Z",
      "device_id": "a1b2c3d4e5f60708",
      "payload": { ... }
    }
  ]
}
```
> **Pagination invariant:** `next_cursor` MUST equal the `seq` of the last item in `changes` (or `cursor` when `changes` is empty). `has_more` is `true` only when additional rows exist with `seq > next_cursor`.

---

### 3.4 `HEAD | PUT | GET <base>/v1/accounts/{account_id}/blobs/{sha256}`
Content-addressed binary storage for attachments and cold archive shards (`.ktarchive.gz`).

- **`HEAD .../blobs/{sha256}`**:
  - `200 OK` (with `Content-Length`) if blob exists for `{account_id}`.
  - `404 Not Found` if missing.
- **`PUT .../blobs/{sha256}`**:
  - Raw binary body (`application/octet-stream`).
  - Server MUST stream-hash the upload and verify `actual_sha256 == sha256`. Return `400 Bad Request` on mismatch, `413 Payload Too Large` if exceeding `max_blob_bytes`.
  - Writing an already-existing valid blob is idempotent (`200 OK` or `201 Created`).
  - Response `200 OK` / `201 Created`: `{"sha256": "<hex>", "size_bytes": 12345}`.
- **`GET .../blobs/{sha256}`**:
  - Returns raw bytes with `Content-Type: application/octet-stream` and `Content-Length`, or `404 Not Found`.

---

### 3.5 `GET <base>/v1/accounts/{account_id}/stats` *(Optional Diagnostics)*
Returns basic hub metrics for `{account_id}`:
```json
{
  "account_id": "default",
  "latest_seq": 42,
  "change_count": 42,
  "blob_count": 3,
  "blob_bytes": 184320
}
```

---

## 4. Change Envelope & Payload Schemas

Every item in `changes` has:
- `change_id`: string (32-char UUID hex or unique ID)
- `entity_type`: `"ticket" | "note" | "app" | "attachment" | "archive"`
- `entity_id`: string (ticket ID `KT-12`, `note_id`, lowercase app key, attachment ID)
- `op`: `"upsert" | "delete" | "append" | "add" | "record"`
- `timestamp_utc`: ISO-8601 UTC timestamp (e.g. `2026-12-13T00:41:12.1234567Z`)
- `device_id`: stable client device identifier
- `payload`: JSON object defined below

### 4.1 `entity_type: "ticket"`, `op: "upsert"`
```json
{
  "id": "KT-12",
  "ticket_number": 12,
  "app": "ticket",
  "ticket_type": "Feature",
  "status": "doing",
  "priority": "high",
  "title": "Add cold archives",
  "description": "Markdown body...",
  "tags": ["sync", "data"],
  "notes": "[2026-12-13 00:41] Initial note",
  "created_at": "2026-12-13T00:40:00.0000000Z",
  "updated_at": "2026-12-13T00:41:00.0000000Z",
  "completed_at": null,
  "killed_at": null,
  "updated_by_device": "a1b2c3d4e5f60708"
}
```

### 4.2 `entity_type: "ticket"`, `op: "delete"`
```json
{
  "id": "KT-12",
  "deleted_at": "2026-12-13T00:45:00.0000000Z",
  "device_id": "a1b2c3d4e5f60708"
}
```

### 4.3 `entity_type: "note"`, `op: "append"`
```json
{
  "note_id": "b7a1f3d0c9e8451298ab12cd34ef5678",
  "ticket_id": "KT-12",
  "author": "ismail",
  "body": "Verified on Keenetic router.",
  "created_at": "2026-12-13T00:42:00.0000000Z",
  "device_id": "a1b2c3d4e5f60708"
}
```

### 4.4 `entity_type: "app"`, `op: "upsert"`
```json
{
  "name": "ticket",
  "display_name": "Kerkenez Ticket",
  "color_hex": "#0078D7",
  "description": "Desktop & CLI issue tracker"
}
```

### 4.5 `entity_type: "attachment"`, `op: "add"` / `"delete"`
**`add`:**
```json
{
  "id": "3c8d9e1f2a4b5c6d7e8f9a0b1c2d3e4f",
  "ticket_id": "KT-12",
  "file_name": "router.log",
  "stored_path": "KT-12\\3c8d9e1f2a4b5c6d7e8f9a0b1c2d3e4f_router.log",
  "file_size_bytes": 2048,
  "created_at": "2026-12-13T00:43:00.0000000Z",
  "content_sha256": "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
}
```
**`delete`:**
```json
{
  "id": "3c8d9e1f2a4b5c6d7e8f9a0b1c2d3e4f",
  "ticket_id": "KT-12",
  "deleted_at": "2026-12-13T00:44:00.0000000Z"
}
```

### 4.6 `entity_type: "archive"`, `op: "record"`
Records that a closed ticket has moved into a cold archive shard (uploaded separately to `/blobs/{remote_blob_sha256}`):
```json
{
  "id": "KT-5",
  "ticket_number": 5,
  "app": "ticket",
  "ticket_type": "Bug",
  "status": "done",
  "priority": "medium",
  "title": "Old completed ticket",
  "created_at": "2026-06-01T10:00:00.0000000Z",
  "closed_at": "2026-06-02T12:00:00.0000000Z",
  "archived_at": "2026-12-13T00:50:00.0000000Z",
  "archive_file": "archive_0001.ktarchive.gz",
  "archive_sha256": "6b86b273ff34fce19d6b804eff5a3f5747ada4eaa22f1d49c01e52ddb7875b4b",
  "remote_blob_sha256": "6b86b273ff34fce19d6b804eff5a3f5747ada4eaa22f1d49c01e52ddb7875b4b",
  "attachment_count": 1
}
```

---

## 5. Deterministic Client Merge Rules

1. **Ticket metadata (`ticket.upsert`)**: Compare `(remote.updated_at, remote.updated_by_device)` against local `(local.updated_at, local.updated_by_device)` and any tombstone `(tombstone.deleted_at, tombstone.device_id)`:
   - Apply only if strictly greater than local timestamps (with lexicographical `device_id` tie-breaker).
   - **Never overwrite local `notes_enc`** on an existing ticket during metadata updates—notes merge exclusively via `note.append`.
2. **Work notes (`note.append`)**: Insert by `note_id` (`INSERT OR IGNORE`). If newly inserted, append `[local_time] body` to `notes_enc`.
3. **Deletions (`ticket.delete`)**: Store a tombstone in `ticket_tombstones` and remove active rows when `(deleted_at, device_id)` is newer than local `updated_at`.
4. **Cold archives (`archive.record`)**: Store index metadata (`id`, `ticket_number`, `title`, `archive_file`, `remote_blob_sha256`) and purge the active ticket copy so active queries stay fast. Pull the `.ktarchive.gz` blob on demand when inspected or restored.

---

## 6. Implementing Your Own Hub (Conformance Checklist)

A custom sync hub is fully compatible if it satisfies:
- [ ] `GET <base>/v1/info` returns JSON with `"protocol": "kt-sync/1"`.
- [ ] `POST <base>/v1/accounts/{account_id}/sync/push` assigns monotonic `seq` per `account_id` and deduplicates by `(account_id, change_id)`.
- [ ] `GET <base>/v1/accounts/{account_id}/sync/pull?cursor=C&limit=N` returns items with `seq > C` ordered by `seq ASC`, plus `next_cursor` and `has_more`.
- [ ] `HEAD/PUT/GET <base>/v1/accounts/{account_id}/blobs/{sha256}` validates `sha256` on `PUT` and streams raw bytes on `GET`.
- [ ] Accounts are strictly isolated by `{account_id}` (and per-account auth tokens if hosting multiple users).
- [ ] Store data on a USB/SSD mount (e.g. `/opt/var/kticket-sync`) rather than router SPI flash if running on Entware!

### Quick `curl` Smoke Test
```bash
BASE="http://127.0.0.1:8787"
TOKEN="devtoken123"

curl -s "$BASE/v1/info"
curl -s -H "Authorization: Bearer $TOKEN" "$BASE/v1/accounts/default/sync/pull?cursor=0&limit=50"
curl -s -H "Authorization: Bearer $TOKEN" "$BASE/v1/accounts/default/stats"
```
