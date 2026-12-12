#!/usr/bin/env python3
"""
Kerkenez Ticket Reference Sync Hub (kt-sync/1)

Lightweight, zero-dependency HTTP+JSON + SQLite sync server.
Runs on Docker, Linux servers, Raspberry Pi, or embedded Entware routers.
"""

from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import hmac
import http.server
import json
import os
import re
import shutil
import sqlite3
import sys
import threading
import urllib.parse
from pathlib import Path
from typing import Dict, Optional, Tuple

PROTOCOL_VERSION = "kt-sync/1"
HUB_VERSION = "1.0.0"

ACCOUNT_RE = re.compile(r"^[a-z0-9_-]{1,32}$")
SHA256_RE = re.compile(r"^[a-f0-9]{64}$")


def utc_now_iso() -> str:
    return dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%fZ")


class HubStore:
    def __init__(self, data_dir: Path, max_blob_bytes: int) -> None:
        self.data_dir = data_dir
        self.db_path = data_dir / "hub.db"
        self.blobs_dir = data_dir / "blobs"
        self.max_blob_bytes = max_blob_bytes
        self._lock = threading.Lock()
        self.data_dir.mkdir(parents=True, exist_ok=True)
        self.blobs_dir.mkdir(parents=True, exist_ok=True)
        self._init_db()

    def _connect(self) -> sqlite3.Connection:
        conn = sqlite3.connect(str(self.db_path), timeout=10.0, check_same_thread=False)
        conn.row_factory = sqlite3.Row
        conn.execute("PRAGMA journal_mode = WAL;")
        conn.execute("PRAGMA synchronous = NORMAL;")
        conn.execute("PRAGMA busy_timeout = 5000;")
        return conn

    def _init_db(self) -> None:
        with self._lock:
            conn = self._connect()
            try:
                conn.executescript(
                    """
                    CREATE TABLE IF NOT EXISTS changes (
                        seq INTEGER PRIMARY KEY AUTOINCREMENT,
                        account_id TEXT NOT NULL,
                        change_id TEXT NOT NULL,
                        entity_type TEXT NOT NULL,
                        entity_id TEXT NOT NULL,
                        op TEXT NOT NULL,
                        timestamp_utc TEXT NOT NULL,
                        device_id TEXT NOT NULL,
                        payload_json TEXT NOT NULL,
                        received_at TEXT NOT NULL,
                        UNIQUE(account_id, change_id)
                    );

                    CREATE INDEX IF NOT EXISTS idx_changes_account_seq
                        ON changes(account_id, seq);

                    CREATE TABLE IF NOT EXISTS blobs (
                        account_id TEXT NOT NULL,
                        sha256 TEXT NOT NULL,
                        size_bytes INTEGER NOT NULL,
                        created_at TEXT NOT NULL,
                        PRIMARY KEY (account_id, sha256)
                    );
                    """
                )
                conn.commit()
            finally:
                conn.close()

    def push_changes(self, account_id: str, changes: list) -> Tuple[int, int, int]:
        accepted = 0
        duplicates = 0
        now_iso = utc_now_iso()

        with self._lock:
            conn = self._connect()
            try:
                with conn:
                    for item in changes:
                        if not isinstance(item, dict):
                            raise ValueError("Each change must be a JSON object.")

                        change_id = str(item.get("change_id", "")).strip()
                        entity_type = str(item.get("entity_type", "")).strip()
                        entity_id = str(item.get("entity_id", "")).strip()
                        op = str(item.get("op", "")).strip()
                        ts = str(item.get("timestamp_utc", "")).strip() or now_iso
                        dev_id = str(item.get("device_id", "")).strip()
                        payload = item.get("payload")
                        if not isinstance(payload, dict):
                            raise ValueError(f"Change '{change_id}' payload must be a JSON object.")
                        if not change_id or not entity_type or not entity_id or not op:
                            raise ValueError("Change envelope missing required field(s).")

                        payload_json = json.dumps(payload, separators=(",", ":"), ensure_ascii=False)
                        cur = conn.execute(
                            """
                            INSERT OR IGNORE INTO changes (
                                account_id, change_id, entity_type, entity_id, op,
                                timestamp_utc, device_id, payload_json, received_at
                            ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)
                            """,
                            (account_id, change_id, entity_type, entity_id, op, ts, dev_id, payload_json, now_iso),
                        )
                        if cur.rowcount > 0:
                            accepted += 1
                        else:
                            duplicates += 1

                row = conn.execute(
                    "SELECT COALESCE(MAX(seq), 0) AS latest_seq FROM changes WHERE account_id = ?",
                    (account_id,),
                ).fetchone()
                latest_seq = int(row["latest_seq"]) if row else 0
                return accepted, duplicates, latest_seq
            finally:
                conn.close()

    def pull_changes(self, account_id: str, cursor: int, limit: int) -> Tuple[list, int, bool]:
        clamped_limit = max(1, min(limit, 500))
        with self._lock:
            conn = self._connect()
            try:
                rows = conn.execute(
                    """
                    SELECT seq, change_id, entity_type, entity_id, op, timestamp_utc, device_id, payload_json
                    FROM changes
                    WHERE account_id = ? AND seq > ?
                    ORDER BY seq ASC
                    LIMIT ?
                    """,
                    (account_id, cursor, clamped_limit + 1),
                ).fetchall()
            finally:
                conn.close()

        has_more = len(rows) > clamped_limit
        page = rows[:clamped_limit]

        items = []
        next_cursor = cursor
        for r in page:
            seq = int(r["seq"])
            next_cursor = seq
            items.append(
                {
                    "seq": seq,
                    "change_id": r["change_id"],
                    "entity_type": r["entity_type"],
                    "entity_id": r["entity_id"],
                    "op": r["op"],
                    "timestamp_utc": r["timestamp_utc"],
                    "device_id": r["device_id"],
                    "payload": json.loads(r["payload_json"]),
                }
            )

        return items, next_cursor, has_more

    def blob_path(self, account_id: str, sha256: str) -> Path:
        return self.blobs_dir / account_id / sha256[:2] / sha256

    def blob_exists(self, account_id: str, sha256: str) -> Optional[int]:
        path = self.blob_path(account_id, sha256)
        if path.is_file():
            return path.stat().st_size
        return None

    def put_blob_stream(self, account_id: str, sha256: str, rfile, content_length: int) -> Tuple[int, Optional[str]]:
        if content_length < 0:
            return 411, "Content-Length header is required."
        if content_length > self.max_blob_bytes:
            return 413, f"Blob exceeds max_blob_bytes ({self.max_blob_bytes})."

        target = self.blob_path(account_id, sha256)
        target.parent.mkdir(parents=True, exist_ok=True)
        tmp = target.with_suffix(".tmp." + threading.current_thread().name)

        hasher = hashlib.sha256()
        remaining = content_length
        total_written = 0

        try:
            with open(tmp, "wb") as out:
                while remaining > 0:
                    chunk = rfile.read(min(65536, remaining))
                    if not chunk:
                        break
                    out.write(chunk)
                    hasher.update(chunk)
                    remaining -= len(chunk)
                    total_written += len(chunk)

            if total_written != content_length:
                return 400, "Incomplete request body."

            actual = hasher.hexdigest().lower()
            if actual != sha256:
                return 400, f"SHA-256 mismatch: expected {sha256}, got {actual}."

            os.replace(tmp, target)
        finally:
            if tmp.exists():
                try:
                    tmp.unlink()
                except OSError:
                    pass

        with self._lock:
            conn = self._connect()
            try:
                with conn:
                    conn.execute(
                        """
                        INSERT OR REPLACE INTO blobs (account_id, sha256, size_bytes, created_at)
                        VALUES (?, ?, ?, ?)
                        """,
                        (account_id, sha256, total_written, utc_now_iso()),
                    )
            finally:
                conn.close()

        return 200, None

    def get_stats(self, account_id: str) -> dict:
        with self._lock:
            conn = self._connect()
            try:
                chg = conn.execute(
                    "SELECT COUNT(*) AS cnt, COALESCE(MAX(seq), 0) AS latest_seq FROM changes WHERE account_id = ?",
                    (account_id,),
                ).fetchone()
                blb = conn.execute(
                    "SELECT COUNT(*) AS cnt, COALESCE(SUM(size_bytes), 0) AS bytes FROM blobs WHERE account_id = ?",
                    (account_id,),
                ).fetchone()
            finally:
                conn.close()

        return {
            "account_id": account_id,
            "latest_seq": int(chg["latest_seq"]) if chg else 0,
            "change_count": int(chg["cnt"]) if chg else 0,
            "blob_count": int(blb["cnt"]) if blb else 0,
            "blob_bytes": int(blb["bytes"]) if blb else 0,
        }


class SyncConfig:
    def __init__(
        self,
        store: HubStore,
        base_path: str,
        global_token: Optional[str],
        account_tokens: Dict[str, str],
        auth_header: str,
        auth_info: bool,
    ) -> None:
        self.store = store
        self.base_path = self._normalize_base_path(base_path)
        self.global_token = global_token or ""
        self.account_tokens = {k.lower(): v for k, v in account_tokens.items()}
        self.auth_header = auth_header or "Authorization"
        self.auth_info = auth_info

    @staticmethod
    def _normalize_base_path(raw: str) -> str:
        s = (raw or "").strip()
        if not s or s == "/":
            return ""
        if not s.startswith("/"):
            s = "/" + s
        return s.rstrip("/")

    @property
    def auth_required(self) -> bool:
        return bool(self.global_token) or bool(self.account_tokens)

    def authorize(self, headers, account_id: Optional[str] = None) -> Tuple[bool, int, str]:
        if not self.auth_required:
            return True, 200, ""

        raw_val = headers.get(self.auth_header, "")
        if not raw_val:
            return False, 401, "Missing authentication credentials."

        presented = raw_val.strip()
        if self.auth_header.lower() == "authorization" and presented.lower().startswith("bearer "):
            presented = presented[7:].strip()

        if not presented:
            return False, 401, "Empty authentication token."

        if account_id and account_id in self.account_tokens:
            expected = self.account_tokens[account_id]
            if hmac.compare_digest(presented, expected):
                return True, 200, ""
            if self.global_token and hmac.compare_digest(presented, self.global_token):
                return True, 200, ""
            return False, 403, f"Token not authorized for account '{account_id}'."

        if self.global_token:
            if hmac.compare_digest(presented, self.global_token):
                return True, 200, ""
            return False, 401, "Invalid authentication token."

        # If only per-account tokens exist, check whether presented token is valid for any account on /v1/info
        if account_id is None and any(hmac.compare_digest(presented, tok) for tok in self.account_tokens.values()):
            return True, 200, ""

        return False, 403, "Access denied for account."


def make_handler(cfg: SyncConfig):
    class SyncRequestHandler(http.server.BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def log_message(self, format: str, *args) -> None:
            sys.stderr.write(f"[{utc_now_iso()}] {self.address_string()} {format % args}\n")

        def _strip_base_path(self, raw_path: str) -> Optional[str]:
            parsed = urllib.parse.urlsplit(raw_path)
            path = parsed.path
            if cfg.base_path:
                if path == cfg.base_path:
                    return "/"
                if not path.startswith(cfg.base_path + "/"):
                    return None
                return path[len(cfg.base_path):]
            return path

        def _send_json(self, status: int, payload: dict) -> None:
            body = json.dumps(payload, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            if self.command != "HEAD":
                self.wfile.write(body)

        def _send_error(self, status: int, message: str) -> None:
            self._send_json(status, {"error": message})

        def _read_json_body(self) -> Optional[dict]:
            try:
                length = int(self.headers.get("Content-Length", "0"))
            except ValueError:
                self._send_error(400, "Invalid Content-Length header.")
                return None

            if length <= 0 or length > 32 * 1024 * 1024:
                self._send_error(400, "Invalid JSON body size.")
                return None

            raw = self.rfile.read(length)
            try:
                data = json.loads(raw.decode("utf-8"))
            except Exception as ex:
                self._send_error(400, f"Invalid JSON: {ex}")
                return None

            if not isinstance(data, dict):
                self._send_error(400, "JSON body must be an object.")
                return None
            return data

        def _parse_account_route(self, rel_path: str) -> Optional[Tuple[str, str]]:
            parts = [p for p in rel_path.split("/") if p]
            # Expected: v1 / accounts / {account_id} / ...
            if len(parts) < 4 or parts[0] != "v1" or parts[1] != "accounts":
                return None
            account_id = urllib.parse.unquote(parts[2]).lower()
            if not ACCOUNT_RE.match(account_id):
                self._send_error(400, f"Invalid account_id '{account_id}'.")
                return ("", "")
            sub = "/".join(parts[3:])
            return account_id, sub

        def do_GET(self) -> None:
            rel = self._strip_base_path(self.path)
            if rel is None:
                self._send_error(404, "Not found.")
                return

            if rel == "/v1/info" or rel == "/health":
                if cfg.auth_info:
                    ok, code, msg = cfg.authorize(self.headers, None)
                    if not ok:
                        self._send_error(code, msg)
                        return
                self._send_json(
                    200,
                    {
                        "protocol": PROTOCOL_VERSION,
                        "server_name": "kticket-sync-hub",
                        "version": HUB_VERSION,
                        "auth_required": cfg.auth_required,
                        "max_blob_bytes": cfg.store.max_blob_bytes,
                        "server_time_utc": utc_now_iso(),
                    },
                )
                return

            parsed_route = self._parse_account_route(rel)
            if parsed_route is None:
                self._send_error(404, "Not found.")
                return
            account_id, sub = parsed_route
            if not account_id:
                return

            ok, code, msg = cfg.authorize(self.headers, account_id)
            if not ok:
                self._send_error(code, msg)
                return

            if sub == "sync/pull":
                qs = urllib.parse.parse_qs(urllib.parse.urlsplit(self.path).query)
                try:
                    cursor = max(0, int(qs.get("cursor", ["0"])[0]))
                    limit = int(qs.get("limit", ["200"])[0])
                except ValueError:
                    self._send_error(400, "Invalid cursor or limit.")
                    return

                items, next_cursor, has_more = cfg.store.pull_changes(account_id, cursor, limit)
                self._send_json(
                    200,
                    {
                        "cursor": cursor,
                        "next_cursor": next_cursor,
                        "has_more": has_more,
                        "changes": items,
                    },
                )
                return

            if sub == "stats":
                self._send_json(200, cfg.store.get_stats(account_id))
                return

            if sub.startswith("blobs/"):
                sha = sub[len("blobs/"):].strip().lower()
                if not SHA256_RE.match(sha):
                    self._send_error(400, "Invalid SHA-256 blob identifier.")
                    return

                path = cfg.store.blob_path(account_id, sha)
                if not path.is_file():
                    self._send_error(404, "Blob not found.")
                    return

                size = path.stat().st_size
                self.send_response(200)
                self.send_header("Content-Type", "application/octet-stream")
                self.send_header("Content-Length", str(size))
                self.send_header("ETag", f'"{sha}"')
                self.end_headers()
                with open(path, "rb") as f:
                    shutil.copyfileobj(f, self.wfile, length=65536)
                return

            self._send_error(404, "Not found.")

        def do_HEAD(self) -> None:
            rel = self._strip_base_path(self.path)
            if rel is None:
                self.send_response(404)
                self.end_headers()
                return

            parsed_route = self._parse_account_route(rel)
            if parsed_route is None:
                self.send_response(404)
                self.end_headers()
                return
            account_id, sub = parsed_route
            if not account_id:
                return

            ok, code, _ = cfg.authorize(self.headers, account_id)
            if not ok:
                self.send_response(code)
                self.end_headers()
                return

            if sub.startswith("blobs/"):
                sha = sub[len("blobs/"):].strip().lower()
                if not SHA256_RE.match(sha):
                    self.send_response(400)
                    self.end_headers()
                    return
                size = cfg.store.blob_exists(account_id, sha)
                if size is None:
                    self.send_response(404)
                    self.end_headers()
                    return
                self.send_response(200)
                self.send_header("Content-Type", "application/octet-stream")
                self.send_header("Content-Length", str(size))
                self.send_header("ETag", f'"{sha}"')
                self.end_headers()
                return

            self.send_response(404)
            self.end_headers()

        def do_POST(self) -> None:
            rel = self._strip_base_path(self.path)
            if rel is None:
                self._send_error(404, "Not found.")
                return

            parsed_route = self._parse_account_route(rel)
            if parsed_route is None:
                self._send_error(404, "Not found.")
                return
            account_id, sub = parsed_route
            if not account_id:
                return

            ok, code, msg = cfg.authorize(self.headers, account_id)
            if not ok:
                self._send_error(code, msg)
                return

            if sub != "sync/push":
                self._send_error(404, "Not found.")
                return

            body = self._read_json_body()
            if body is None:
                return

            changes = body.get("changes")
            if not isinstance(changes, list):
                self._send_error(400, "Field 'changes' must be a JSON array.")
                return

            try:
                accepted, duplicates, latest_seq = cfg.store.push_changes(account_id, changes)
            except ValueError as ex:
                self._send_error(400, str(ex))
                return

            self._send_json(
                200,
                {
                    "accepted": accepted,
                    "duplicates": duplicates,
                    "latest_seq": latest_seq,
                },
            )

        def do_PUT(self) -> None:
            rel = self._strip_base_path(self.path)
            if rel is None:
                self._send_error(404, "Not found.")
                return

            parsed_route = self._parse_account_route(rel)
            if parsed_route is None:
                self._send_error(404, "Not found.")
                return
            account_id, sub = parsed_route
            if not account_id:
                return

            ok, code, msg = cfg.authorize(self.headers, account_id)
            if not ok:
                self._send_error(code, msg)
                return

            if not sub.startswith("blobs/"):
                self._send_error(404, "Not found.")
                return

            sha = sub[len("blobs/"):].strip().lower()
            if not SHA256_RE.match(sha):
                self._send_error(400, "Invalid SHA-256 blob identifier.")
                return

            try:
                length = int(self.headers.get("Content-Length", "-1"))
            except ValueError:
                self._send_error(400, "Invalid Content-Length header.")
                return

            status, err = cfg.store.put_blob_stream(account_id, sha, self.rfile, length)
            if err:
                self._send_error(status, err)
                return

            self._send_json(200, {"sha256": sha, "size_bytes": length})

    return SyncRequestHandler


def load_tokens_file(path: Optional[str]) -> Dict[str, str]:
    if not path:
        return {}
    p = Path(path)
    if not p.is_file():
        raise FileNotFoundError(f"Tokens file not found: {path}")
    data = json.loads(p.read_text(encoding="utf-8"))
    if not isinstance(data, dict):
        raise ValueError("Tokens file must contain a JSON object mapping account_id -> token.")
    return {str(k).strip().lower(): str(v).strip() for k, v in data.items() if str(v).strip()}


def main() -> int:
    parser = argparse.ArgumentParser(description="Kerkenez Ticket Reference Sync Hub (kt-sync/1)")
    parser.add_argument("--host", default=os.environ.get("KTICKET_SYNC_HOST", "0.0.0.0"), help="Bind address (default: 0.0.0.0)")
    parser.add_argument("--port", type=int, default=int(os.environ.get("KTICKET_SYNC_PORT", "8787")), help="Listen port (default: 8787)")
    parser.add_argument("--data-dir", default=os.environ.get("KTICKET_SYNC_DATA_DIR", "./sync-data"), help="Directory for hub.db and blobs/")
    parser.add_argument("--base-path", default=os.environ.get("KTICKET_SYNC_BASE_PATH", ""), help="Optional URL base path prefix (e.g. /kticket)")
    parser.add_argument("--token", default=os.environ.get("KTICKET_SYNC_TOKEN", ""), help="Global Bearer/header token")
    parser.add_argument("--tokens-file", default=os.environ.get("KTICKET_SYNC_TOKENS_FILE", ""), help="JSON file mapping account_id -> token")
    parser.add_argument("--auth-header", default=os.environ.get("KTICKET_SYNC_AUTH_HEADER", "Authorization"), help="HTTP header to read token from")
    parser.add_argument("--auth-info", action="store_true", help="Require authentication on /v1/info as well")
    parser.add_argument("--max-blob-mb", type=int, default=int(os.environ.get("KTICKET_SYNC_MAX_BLOB_MB", "50")), help="Max blob upload size in MB")

    args = parser.parse_args()

    account_tokens = load_tokens_file(args.tokens_file)
    store = HubStore(Path(args.data_dir), max_blob_bytes=max(1, args.max_blob_mb) * 1024 * 1024)
    cfg = SyncConfig(
        store=store,
        base_path=args.base_path,
        global_token=args.token,
        account_tokens=account_tokens,
        auth_header=args.auth_header,
        auth_info=args.auth_info,
    )

    server = http.server.ThreadingHTTPServer((args.host, args.port), make_handler(cfg))
    sys.stderr.write(
        f"[kticket-sync-hub] Listening on http://{args.host}:{args.port}{cfg.base_path} "
        f"(protocol={PROTOCOL_VERSION}, auth={'on' if cfg.auth_required else 'off'}, data={store.data_dir})\n"
    )
    sys.stderr.flush()

    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
