using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using KerkenezTicket.Models;

namespace KerkenezTicket.Services
{
    public class TicketDatabaseService
    {
        private string _connectionString = "";
        private static readonly object _dbLock = new object();

        public string DatabasePath { get; private set; } = "";
        public bool RecordSyncOutbox { get; set; } = false;
        public string LocalDeviceId { get; set; } = "local";

        public TicketDatabaseService(string? databasePath = null)
        {
            SwitchDatabasePath(databasePath);
        }

        public void SwitchDatabasePath(string? newDatabasePath = null)
        {
            lock (_dbLock)
            {
                string dbPath = string.IsNullOrWhiteSpace(newDatabasePath)
                    ? ConfigService.DatabaseFilePath
                    : Path.GetFullPath(newDatabasePath.Trim());

                string? dir = Path.GetDirectoryName(dbPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                try { SqliteConnection.ClearAllPools(); } catch { }

                DatabasePath = dbPath;
                _connectionString = new SqliteConnectionStringBuilder
                {
                    DataSource = dbPath,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    DefaultTimeout = 5
                }.ToString();

                InitializeDatabase();
            }
        }

        private SqliteConnection CreateConnection()
        {
            var conn = new SqliteConnection(_connectionString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA busy_timeout = 5000;";
            cmd.ExecuteNonQuery();

            return conn;
        }

        public void InitializeDatabase()
        {
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    CREATE TABLE IF NOT EXISTS tickets (
                        id TEXT PRIMARY KEY,
                        ticket_number INTEGER UNIQUE,
                        app TEXT NOT NULL,
                        ticket_type TEXT NOT NULL,
                        status TEXT NOT NULL,
                        priority TEXT NOT NULL,
                        title_enc TEXT NOT NULL,
                        description_enc TEXT,
                        tags_enc TEXT,
                        notes_enc TEXT,
                        created_at TEXT NOT NULL,
                        updated_at TEXT NOT NULL,
                        completed_at TEXT,
                        killed_at TEXT
                    );

                    CREATE INDEX IF NOT EXISTS idx_tickets_app ON tickets(app);
                    CREATE INDEX IF NOT EXISTS idx_tickets_status ON tickets(status);
                    CREATE INDEX IF NOT EXISTS idx_tickets_type ON tickets(ticket_type);
                    CREATE INDEX IF NOT EXISTS idx_tickets_priority ON tickets(priority);

                    CREATE TABLE IF NOT EXISTS app_categories (
                        name TEXT PRIMARY KEY,
                        display_name TEXT NOT NULL,
                        color_hex TEXT,
                        description TEXT
                    );

                    CREATE TABLE IF NOT EXISTS ticket_types (
                        name TEXT PRIMARY KEY,
                        color_hex TEXT,
                        icon TEXT
                    );

                    CREATE TABLE IF NOT EXISTS ticket_attachments (
                        id TEXT PRIMARY KEY,
                        ticket_id TEXT NOT NULL,
                        file_name TEXT NOT NULL,
                        stored_path TEXT NOT NULL,
                        file_size_bytes INTEGER NOT NULL,
                        created_at TEXT NOT NULL
                    );

                    CREATE INDEX IF NOT EXISTS idx_attachments_ticket_id ON ticket_attachments(ticket_id);

                    CREATE TABLE IF NOT EXISTS schema_meta (
                        key TEXT PRIMARY KEY,
                        value TEXT NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS cold_archive_index (
                        id TEXT PRIMARY KEY,
                        ticket_number INTEGER UNIQUE,
                        app TEXT NOT NULL,
                        ticket_type TEXT NOT NULL,
                        status TEXT NOT NULL,
                        priority TEXT NOT NULL,
                        title TEXT NOT NULL,
                        created_at TEXT NOT NULL,
                        closed_at TEXT NOT NULL,
                        archived_at TEXT NOT NULL,
                        archive_file TEXT NOT NULL,
                        archive_sha256 TEXT NOT NULL,
                        remote_blob_sha256 TEXT,
                        attachment_count INTEGER NOT NULL DEFAULT 0
                    );

                    CREATE INDEX IF NOT EXISTS idx_cold_archive_app ON cold_archive_index(app);
                    CREATE INDEX IF NOT EXISTS idx_cold_archive_at ON cold_archive_index(archived_at);

                    CREATE TABLE IF NOT EXISTS ticket_notes (
                        note_id TEXT PRIMARY KEY,
                        ticket_id TEXT NOT NULL,
                        author TEXT NOT NULL,
                        body TEXT NOT NULL,
                        created_at TEXT NOT NULL,
                        device_id TEXT NOT NULL
                    );

                    CREATE INDEX IF NOT EXISTS idx_ticket_notes_ticket_id ON ticket_notes(ticket_id);

                    CREATE TABLE IF NOT EXISTS ticket_tombstones (
                        ticket_id TEXT PRIMARY KEY,
                        deleted_at TEXT NOT NULL,
                        device_id TEXT NOT NULL
                    );

                    CREATE TABLE IF NOT EXISTS sync_outbox (
                        change_id TEXT PRIMARY KEY,
                        entity_type TEXT NOT NULL,
                        entity_id TEXT NOT NULL,
                        op TEXT NOT NULL,
                        timestamp_utc TEXT NOT NULL,
                        device_id TEXT NOT NULL,
                        payload_json TEXT NOT NULL,
                        pushed_at TEXT
                    );

                    CREATE INDEX IF NOT EXISTS idx_sync_outbox_pending ON sync_outbox(pushed_at, timestamp_utc);

                    CREATE TABLE IF NOT EXISTS sync_state (
                        key TEXT PRIMARY KEY,
                        value TEXT NOT NULL
                    );

                    INSERT OR REPLACE INTO schema_meta (key, value) VALUES ('schema_version', '2');
                ";
                cmd.ExecuteNonQuery();

                EnsureColumnExists(conn, "tickets", "updated_by_device", "TEXT NOT NULL DEFAULT ''");
                EnsureColumnExists(conn, "ticket_attachments", "content_sha256", "TEXT NOT NULL DEFAULT ''");

                // Automatically sync and restore any apps found in tickets to app_categories
                SyncAppsFromTickets(conn);

                // Ensure minimal clean defaults for apps and types
                EnsureDefaultSeedData(conn);

                // One-time migration: decrypt any legacy DPAPI encrypted tickets to plaintext
                MigrateEncryptedTicketsToPlaintext(conn);
            }
        }

        private static void EnsureColumnExists(SqliteConnection conn, string tableName, string columnName, string columnDef)
        {
            using var checkCmd = conn.CreateCommand();
            checkCmd.CommandText = $"PRAGMA table_info({tableName});";
            using var reader = checkCmd.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            using var alterCmd = conn.CreateCommand();
            alterCmd.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDef};";
            alterCmd.ExecuteNonQuery();
        }

        private static void EnsureDefaultSeedData(SqliteConnection conn)
        {
            try
            {
                // Solo developer tool: No hardcoded default proprietary apps
                // Users create their own tracked applications and projects in the Apps & Types menu

                using var cmdCountTypes = conn.CreateCommand();
                cmdCountTypes.CommandText = "SELECT COUNT(*) FROM ticket_types;";
                long typeCount = Convert.ToInt64(cmdCountTypes.ExecuteScalar() ?? 0);
                if (typeCount == 0)
                {
                    using var cmdSeedType = conn.CreateCommand();
                    cmdSeedType.CommandText = @"
                        INSERT INTO ticket_types (name, color_hex) VALUES
                        ('Bug', '#D9534F'),
                        ('Feature', '#0275D8'),
                        ('Sync', '#5BC0DE'),
                        ('Task', '#F0AD4E'),
                        ('Improvement', '#5CB85C');
                    ";
                    cmdSeedType.ExecuteNonQuery();
                }
            }
            catch { }
        }

        private static void MigrateEncryptedTicketsToPlaintext(SqliteConnection conn)
        {
            try
            {
                using var selectCmd = conn.CreateCommand();
                selectCmd.CommandText = "SELECT id, title_enc, description_enc, tags_enc, notes_enc FROM tickets;";
                var updates = new List<(string Id, string Title, string Desc, string Tags, string Notes)>();

                using (var reader = selectCmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        string id = reader.GetString(0);
                        string t = reader.IsDBNull(1) ? "" : reader.GetString(1);
                        string d = reader.IsDBNull(2) ? "" : reader.GetString(2);
                        string g = reader.IsDBNull(3) ? "" : reader.GetString(3);
                        string n = reader.IsDBNull(4) ? "" : reader.GetString(4);

                        string decT = TicketCryptoService.DecryptString(t);
                        string decD = TicketCryptoService.DecryptString(d);
                        string decG = TicketCryptoService.DecryptString(g);
                        string decN = TicketCryptoService.DecryptString(n);

                        if (decT != t || decD != d || decG != g || decN != n)
                        {
                            updates.Add((id, decT, decD, decG, decN));
                        }
                    }
                }

                if (updates.Count > 0)
                {
                    using var updateTx = conn.BeginTransaction();
                    foreach (var u in updates)
                    {
                        using var upCmd = conn.CreateCommand();
                        upCmd.Transaction = updateTx;
                        upCmd.CommandText = @"
                            UPDATE tickets 
                            SET title_enc = @t, description_enc = @d, tags_enc = @g, notes_enc = @n 
                            WHERE id = @id;
                        ";
                        upCmd.Parameters.AddWithValue("@id", u.Id);
                        upCmd.Parameters.AddWithValue("@t", u.Title);
                        upCmd.Parameters.AddWithValue("@d", u.Desc);
                        upCmd.Parameters.AddWithValue("@g", u.Tags);
                        upCmd.Parameters.AddWithValue("@n", u.Notes);
                        upCmd.ExecuteNonQuery();
                    }
                    updateTx.Commit();
                }
            }
            catch { }
        }

        private static void SyncAppsFromTickets(SqliteConnection conn)
        {
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    INSERT OR IGNORE INTO app_categories (name, display_name, color_hex, description)
                    SELECT DISTINCT lower(app), app, '#0078D7', ''
                    FROM tickets
                    WHERE app IS NOT NULL AND trim(app) != '';
                ";
                cmd.ExecuteNonQuery();
            }
            catch { }
        }

        public int GetNextTicketNumber()
        {
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT COALESCE(MAX(n), 0) + 1 FROM (
                        SELECT ticket_number AS n FROM tickets
                        UNION ALL
                        SELECT ticket_number AS n FROM cold_archive_index
                    );
                ";
                return Convert.ToInt32(cmd.ExecuteScalar() ?? 1);
            }
        }

        public TicketItem AddTicket(TicketItem ticket)
        {
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var transaction = conn.BeginTransaction();

                if (ticket.TicketNumber <= 0)
                {
                    using var nextCmd = conn.CreateCommand();
                    nextCmd.Transaction = transaction;
                    nextCmd.CommandText = @"
                        SELECT COALESCE(MAX(n), 0) + 1 FROM (
                            SELECT ticket_number AS n FROM tickets
                            UNION ALL
                            SELECT ticket_number AS n FROM cold_archive_index
                        );
                    ";
                    ticket.TicketNumber = Convert.ToInt32(nextCmd.ExecuteScalar() ?? 1);
                }

                if (string.IsNullOrWhiteSpace(ticket.Id))
                {
                    ticket.Id = $"KT-{ticket.TicketNumber}";
                }

                DateTime nowUtc = DateTime.UtcNow;
                ticket.CreatedAt = nowUtc;
                ticket.UpdatedAt = nowUtc;

                string titleEnc = ticket.Title ?? "";
                string descEnc = ticket.Description ?? "";
                string tagsJson = JsonSerializer.Serialize(ticket.Tags ?? new List<string>());
                string tagsEnc = tagsJson;
                string notesEnc = ticket.Notes ?? "";
                string devId = string.IsNullOrWhiteSpace(LocalDeviceId) ? "local" : LocalDeviceId;

                using var cmd = conn.CreateCommand();
                cmd.Transaction = transaction;
                cmd.CommandText = @"
                    INSERT INTO tickets (
                        id, ticket_number, app, ticket_type, status, priority,
                        title_enc, description_enc, tags_enc, notes_enc,
                        created_at, updated_at, completed_at, killed_at, updated_by_device
                    ) VALUES (
                        @id, @num, @app, @type, @status, @priority,
                        @title_enc, @desc_enc, @tags_enc, @notes_enc,
                        @created, @updated, @completed, @killed, @dev
                    );
                ";

                cmd.Parameters.AddWithValue("@id", ticket.Id);
                cmd.Parameters.AddWithValue("@num", ticket.TicketNumber);
                cmd.Parameters.AddWithValue("@app", (ticket.App ?? "general").ToLowerInvariant());
                cmd.Parameters.AddWithValue("@type", ticket.TicketType ?? "Bug");
                cmd.Parameters.AddWithValue("@status", ticket.Status.ToKey());
                cmd.Parameters.AddWithValue("@priority", ticket.Priority.ToKey());
                cmd.Parameters.AddWithValue("@title_enc", titleEnc);
                cmd.Parameters.AddWithValue("@desc_enc", descEnc);
                cmd.Parameters.AddWithValue("@tags_enc", tagsEnc);
                cmd.Parameters.AddWithValue("@notes_enc", notesEnc);
                cmd.Parameters.AddWithValue("@created", ticket.CreatedAt.ToString("o"));
                cmd.Parameters.AddWithValue("@updated", ticket.UpdatedAt.ToString("o"));
                cmd.Parameters.AddWithValue("@completed", ticket.CompletedAt?.ToString("o") ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@killed", ticket.KilledAt?.ToString("o") ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@dev", devId);

                cmd.ExecuteNonQuery();

                try
                {
                    using var appCmd = conn.CreateCommand();
                    appCmd.Transaction = transaction;
                    appCmd.CommandText = @"
                        INSERT OR IGNORE INTO app_categories (name, display_name, color_hex, description)
                        VALUES (@name, @display, '#0078D7', '');
                    ";
                    string cleanApp = (ticket.App ?? "general").Trim().ToLowerInvariant();
                    appCmd.Parameters.AddWithValue("@name", cleanApp);
                    appCmd.Parameters.AddWithValue("@display", cleanApp);
                    appCmd.ExecuteNonQuery();
                }
                catch { }

                if (RecordSyncOutbox)
                {
                    EnqueueOutboxLocked(conn, transaction, "ticket", ticket.Id, "upsert", ticket.UpdatedAt, BuildTicketSyncPayload(ticket, devId));
                }

                transaction.Commit();
                return ticket;
            }
        }

        public bool UpdateTicket(TicketItem ticket)
        {
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var tx = conn.BeginTransaction();

                ticket.UpdatedAt = DateTime.UtcNow;

                if (ticket.Status == TicketStatus.Done && ticket.CompletedAt == null)
                {
                    ticket.CompletedAt = DateTime.UtcNow;
                }
                else if (ticket.Status != TicketStatus.Done)
                {
                    ticket.CompletedAt = null;
                }

                if (ticket.Status == TicketStatus.Killed && ticket.KilledAt == null)
                {
                    ticket.KilledAt = DateTime.UtcNow;
                }
                else if (ticket.Status != TicketStatus.Killed)
                {
                    ticket.KilledAt = null;
                }

                string titleEnc = ticket.Title ?? "";
                string descEnc = ticket.Description ?? "";
                string tagsJson = JsonSerializer.Serialize(ticket.Tags ?? new List<string>());
                string tagsEnc = tagsJson;
                string notesEnc = ticket.Notes ?? "";
                string devId = string.IsNullOrWhiteSpace(LocalDeviceId) ? "local" : LocalDeviceId;

                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    UPDATE tickets SET
                        app = @app,
                        ticket_type = @type,
                        status = @status,
                        priority = @priority,
                        title_enc = @title_enc,
                        description_enc = @desc_enc,
                        tags_enc = @tags_enc,
                        notes_enc = @notes_enc,
                        updated_at = @updated,
                        completed_at = @completed,
                        killed_at = @killed,
                        updated_by_device = @dev
                    WHERE id = @id;
                ";

                cmd.Parameters.AddWithValue("@id", ticket.Id);
                cmd.Parameters.AddWithValue("@app", (ticket.App ?? "general").ToLowerInvariant());
                cmd.Parameters.AddWithValue("@type", ticket.TicketType ?? "Bug");
                cmd.Parameters.AddWithValue("@status", ticket.Status.ToKey());
                cmd.Parameters.AddWithValue("@priority", ticket.Priority.ToKey());
                cmd.Parameters.AddWithValue("@title_enc", titleEnc);
                cmd.Parameters.AddWithValue("@desc_enc", descEnc);
                cmd.Parameters.AddWithValue("@tags_enc", tagsEnc);
                cmd.Parameters.AddWithValue("@notes_enc", notesEnc);
                cmd.Parameters.AddWithValue("@updated", ticket.UpdatedAt.ToString("o"));
                cmd.Parameters.AddWithValue("@completed", ticket.CompletedAt?.ToString("o") ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@killed", ticket.KilledAt?.ToString("o") ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@dev", devId);

                int rows = cmd.ExecuteNonQuery();
                if (rows > 0 && RecordSyncOutbox)
                {
                    EnqueueOutboxLocked(conn, tx, "ticket", ticket.Id, "upsert", ticket.UpdatedAt, BuildTicketSyncPayload(ticket, devId));
                }

                tx.Commit();
                return rows > 0;
            }
        }

        public bool UpdateTicketStatus(string idOrNumber, TicketStatus newStatus)
        {
            var ticket = GetTicketById(idOrNumber);
            if (ticket == null) return false;

            ticket.Status = newStatus;
            return UpdateTicket(ticket);
        }

        public bool DeleteTicket(string id)
        {
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var tx = conn.BeginTransaction();
                DateTime nowUtc = DateTime.UtcNow;
                string devId = string.IsNullOrWhiteSpace(LocalDeviceId) ? "local" : LocalDeviceId;

                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM ticket_attachments WHERE ticket_id = @id; DELETE FROM ticket_notes WHERE ticket_id = @id; DELETE FROM tickets WHERE id = @id;";
                cmd.Parameters.AddWithValue("@id", id);
                bool deleted = cmd.ExecuteNonQuery() > 0;

                if (deleted)
                {
                    using var tombCmd = conn.CreateCommand();
                    tombCmd.Transaction = tx;
                    tombCmd.CommandText = @"
                        INSERT OR REPLACE INTO ticket_tombstones (ticket_id, deleted_at, device_id)
                        VALUES (@id, @deleted_at, @dev);
                    ";
                    tombCmd.Parameters.AddWithValue("@id", id);
                    tombCmd.Parameters.AddWithValue("@deleted_at", nowUtc.ToString("o"));
                    tombCmd.Parameters.AddWithValue("@dev", devId);
                    tombCmd.ExecuteNonQuery();

                    if (RecordSyncOutbox)
                    {
                        EnqueueOutboxLocked(conn, tx, "ticket", id, "delete", nowUtc, new JsonObject
                        {
                            ["id"] = id,
                            ["deleted_at"] = nowUtc.ToString("o"),
                            ["device_id"] = devId
                        });
                    }
                }

                tx.Commit();

                if (deleted)
                {
                    AttachmentStorageService.DeleteTicketAttachmentsFolder(id);
                }
                return deleted;
            }
        }

        public int DeleteTickets(IEnumerable<string> ids)
        {
            var idList = ids.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            if (idList.Count == 0) return 0;

            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var tx = conn.BeginTransaction();
                int deletedCount = 0;
                DateTime nowUtc = DateTime.UtcNow;
                string devId = string.IsNullOrWhiteSpace(LocalDeviceId) ? "local" : LocalDeviceId;
                var deletedIds = new List<string>();

                foreach (var id in idList)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "DELETE FROM ticket_attachments WHERE ticket_id = @id; DELETE FROM ticket_notes WHERE ticket_id = @id; DELETE FROM tickets WHERE id = @id;";
                    cmd.Parameters.AddWithValue("@id", id);
                    if (cmd.ExecuteNonQuery() > 0)
                    {
                        deletedCount++;
                        deletedIds.Add(id);

                        using var tombCmd = conn.CreateCommand();
                        tombCmd.Transaction = tx;
                        tombCmd.CommandText = @"
                            INSERT OR REPLACE INTO ticket_tombstones (ticket_id, deleted_at, device_id)
                            VALUES (@id, @deleted_at, @dev);
                        ";
                        tombCmd.Parameters.AddWithValue("@id", id);
                        tombCmd.Parameters.AddWithValue("@deleted_at", nowUtc.ToString("o"));
                        tombCmd.Parameters.AddWithValue("@dev", devId);
                        tombCmd.ExecuteNonQuery();

                        if (RecordSyncOutbox)
                        {
                            EnqueueOutboxLocked(conn, tx, "ticket", id, "delete", nowUtc, new JsonObject
                            {
                                ["id"] = id,
                                ["deleted_at"] = nowUtc.ToString("o"),
                                ["device_id"] = devId
                            });
                        }
                    }
                }

                tx.Commit();

                foreach (var id in deletedIds)
                {
                    try
                    {
                        AttachmentStorageService.DeleteTicketAttachmentsFolder(id);
                    }
                    catch { }
                }

                return deletedCount;
            }
        }

        public int UpdateTicketsStatus(IEnumerable<string> ids, TicketStatus newStatus)
        {
            var idList = ids.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            if (idList.Count == 0) return 0;

            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var tx = conn.BeginTransaction();
                int updatedCount = 0;
                DateTime nowUtc = DateTime.UtcNow;
                string now = nowUtc.ToString("o");
                string devId = string.IsNullOrWhiteSpace(LocalDeviceId) ? "local" : LocalDeviceId;

                foreach (var id in idList)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"
                        UPDATE tickets SET
                            status = @status,
                            updated_at = @updated,
                            updated_by_device = @dev,
                            completed_at = CASE WHEN @status = 'done' AND completed_at IS NULL THEN @updated WHEN @status != 'done' THEN NULL ELSE completed_at END,
                            killed_at = CASE WHEN @status = 'killed' AND killed_at IS NULL THEN @updated WHEN @status != 'killed' THEN NULL ELSE killed_at END
                        WHERE id = @id;
                    ";
                    cmd.Parameters.AddWithValue("@status", newStatus.ToKey());
                    cmd.Parameters.AddWithValue("@updated", now);
                    cmd.Parameters.AddWithValue("@dev", devId);
                    cmd.Parameters.AddWithValue("@id", id);
                    int rows = cmd.ExecuteNonQuery();
                    if (rows > 0)
                    {
                        updatedCount += rows;
                        if (RecordSyncOutbox)
                        {
                            var updatedTicket = ReadTicketByIdInternal(conn, tx, id);
                            if (updatedTicket != null)
                            {
                                EnqueueOutboxLocked(conn, tx, "ticket", id, "upsert", nowUtc, BuildTicketSyncPayload(updatedTicket, devId));
                            }
                        }
                    }
                }

                tx.Commit();
                return updatedCount;
            }
        }

        public int UpdateTicketsPriority(IEnumerable<string> ids, TicketPriority newPriority)
        {
            var idList = ids.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            if (idList.Count == 0) return 0;

            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var tx = conn.BeginTransaction();
                int updatedCount = 0;
                DateTime nowUtc = DateTime.UtcNow;
                string now = nowUtc.ToString("o");
                string devId = string.IsNullOrWhiteSpace(LocalDeviceId) ? "local" : LocalDeviceId;

                foreach (var id in idList)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"
                        UPDATE tickets SET
                            priority = @priority,
                            updated_at = @updated,
                            updated_by_device = @dev
                        WHERE id = @id;
                    ";
                    cmd.Parameters.AddWithValue("@priority", newPriority.ToKey());
                    cmd.Parameters.AddWithValue("@updated", now);
                    cmd.Parameters.AddWithValue("@dev", devId);
                    cmd.Parameters.AddWithValue("@id", id);
                    int rows = cmd.ExecuteNonQuery();
                    if (rows > 0)
                    {
                        updatedCount += rows;
                        if (RecordSyncOutbox)
                        {
                            var updatedTicket = ReadTicketByIdInternal(conn, tx, id);
                            if (updatedTicket != null)
                            {
                                EnqueueOutboxLocked(conn, tx, "ticket", id, "upsert", nowUtc, BuildTicketSyncPayload(updatedTicket, devId));
                            }
                        }
                    }
                }

                tx.Commit();
                return updatedCount;
            }
        }

        public TicketItem? GetTicketById(string idOrNumber)
        {
            if (string.IsNullOrWhiteSpace(idOrNumber)) return null;

            string normalized = idOrNumber.Trim();
            int parsedNum = 0;
            if (normalized.StartsWith("KT-", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(normalized.Substring(3), out parsedNum);
            }
            else
            {
                int.TryParse(normalized, out parsedNum);
            }

            TicketItem? ticket = null;

            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT id, ticket_number, app, ticket_type, status, priority,
                           title_enc, description_enc, tags_enc, notes_enc,
                           created_at, updated_at, completed_at, killed_at
                    FROM tickets
                    WHERE id = @id OR (@num > 0 AND ticket_number = @num)
                    LIMIT 1;
                ";
                cmd.Parameters.AddWithValue("@id", normalized);
                cmd.Parameters.AddWithValue("@num", parsedNum);

                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    ticket = MapTicketFromReader(reader);
                }
            }

            if (ticket != null)
            {
                ticket.Attachments = GetAttachmentsForTicket(ticket.Id);
            }

            return ticket;
        }

        public List<TicketItem> GetAllTickets()
        {
            lock (_dbLock)
            {
                var list = new List<TicketItem>();
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT id, ticket_number, app, ticket_type, status, priority,
                           title_enc, description_enc, tags_enc, notes_enc,
                           created_at, updated_at, completed_at, killed_at
                    FROM tickets
                    ORDER BY ticket_number DESC;
                ";

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(MapTicketFromReader(reader));
                }

                var attMap = GetAllAttachmentsGrouped();
                foreach (var t in list)
                {
                    if (attMap.TryGetValue(t.Id, out var atts))
                    {
                        t.Attachments = atts;
                    }
                }

                return list;
            }
        }

        public List<TicketAttachment> GetAttachmentsForTicket(string ticketId)
        {
            if (string.IsNullOrWhiteSpace(ticketId)) return new List<TicketAttachment>();

            lock (_dbLock)
            {
                var list = new List<TicketAttachment>();
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT id, ticket_id, file_name, stored_path, file_size_bytes, created_at
                    FROM ticket_attachments
                    WHERE ticket_id = @tid
                    ORDER BY created_at ASC;
                ";
                cmd.Parameters.AddWithValue("@tid", ticketId);

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(MapAttachmentFromReader(reader));
                }
                return list;
            }
        }

        public Dictionary<string, List<TicketAttachment>> GetAllAttachmentsGrouped()
        {
            lock (_dbLock)
            {
                var dict = new Dictionary<string, List<TicketAttachment>>(StringComparer.OrdinalIgnoreCase);
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT id, ticket_id, file_name, stored_path, file_size_bytes, created_at
                    FROM ticket_attachments
                    ORDER BY created_at ASC;
                ";

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var att = MapAttachmentFromReader(reader);
                    if (!dict.TryGetValue(att.TicketId, out var attList))
                    {
                        attList = new List<TicketAttachment>();
                        dict[att.TicketId] = attList;
                    }
                    attList.Add(att);
                }
                return dict;
            }
        }

        public TicketAttachment AddAttachment(TicketAttachment attachment)
        {
            if (string.IsNullOrWhiteSpace(attachment.Id))
            {
                attachment.Id = Guid.NewGuid().ToString("N");
            }

            string sha256 = ComputeAttachmentSha256Safe(attachment.StoredRelativePath);

            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var tx = conn.BeginTransaction();
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT OR REPLACE INTO ticket_attachments (
                        id, ticket_id, file_name, stored_path, file_size_bytes, created_at, content_sha256
                    ) VALUES (
                        @id, @ticket_id, @file_name, @stored_path, @size, @created_at, @sha256
                    );
                ";
                cmd.Parameters.AddWithValue("@id", attachment.Id);
                cmd.Parameters.AddWithValue("@ticket_id", attachment.TicketId);
                cmd.Parameters.AddWithValue("@file_name", attachment.FileName ?? "");
                cmd.Parameters.AddWithValue("@stored_path", attachment.StoredRelativePath ?? "");
                cmd.Parameters.AddWithValue("@size", attachment.FileSizeBytes);
                cmd.Parameters.AddWithValue("@created_at", attachment.CreatedAt.ToString("o"));
                cmd.Parameters.AddWithValue("@sha256", sha256);

                cmd.ExecuteNonQuery();

                if (RecordSyncOutbox)
                {
                    EnqueueOutboxLocked(conn, tx, "attachment", attachment.Id, "add", DateTime.UtcNow, new JsonObject
                    {
                        ["id"] = attachment.Id,
                        ["ticket_id"] = attachment.TicketId,
                        ["file_name"] = attachment.FileName ?? "",
                        ["stored_path"] = attachment.StoredRelativePath ?? "",
                        ["file_size_bytes"] = attachment.FileSizeBytes,
                        ["created_at"] = attachment.CreatedAt.ToString("o"),
                        ["content_sha256"] = sha256
                    });
                }

                tx.Commit();
                return attachment;
            }
        }

        public bool DeleteAttachment(string attachmentId)
        {
            if (string.IsNullOrWhiteSpace(attachmentId)) return false;

            lock (_dbLock)
            {
                string? storedPath = null;
                string? ticketId = null;
                using var conn = CreateConnection();
                using var tx = conn.BeginTransaction();

                using (var cmdGet = conn.CreateCommand())
                {
                    cmdGet.Transaction = tx;
                    cmdGet.CommandText = "SELECT stored_path, ticket_id FROM ticket_attachments WHERE id = @id LIMIT 1;";
                    cmdGet.Parameters.AddWithValue("@id", attachmentId);
                    using var r = cmdGet.ExecuteReader();
                    if (r.Read())
                    {
                        storedPath = r.IsDBNull(0) ? null : r.GetString(0);
                        ticketId = r.IsDBNull(1) ? null : r.GetString(1);
                    }
                }

                using var cmdDel = conn.CreateCommand();
                cmdDel.Transaction = tx;
                cmdDel.CommandText = "DELETE FROM ticket_attachments WHERE id = @id;";
                cmdDel.Parameters.AddWithValue("@id", attachmentId);
                bool deleted = cmdDel.ExecuteNonQuery() > 0;

                if (deleted && RecordSyncOutbox)
                {
                    DateTime nowUtc = DateTime.UtcNow;
                    EnqueueOutboxLocked(conn, tx, "attachment", attachmentId, "delete", nowUtc, new JsonObject
                    {
                        ["id"] = attachmentId,
                        ["ticket_id"] = ticketId ?? "",
                        ["deleted_at"] = nowUtc.ToString("o")
                    });
                }

                tx.Commit();

                if (deleted && !string.IsNullOrWhiteSpace(storedPath))
                {
                    AttachmentStorageService.DeleteAttachmentFile(storedPath);
                }

                return deleted;
            }
        }

        private static TicketAttachment MapAttachmentFromReader(SqliteDataReader reader)
        {
            var att = new TicketAttachment
            {
                Id = reader.GetString(0),
                TicketId = reader.GetString(1),
                FileName = reader.GetString(2),
                StoredRelativePath = reader.GetString(3),
                FileSizeBytes = reader.GetInt64(4)
            };

            if (DateTime.TryParse(reader.GetString(5), null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
            {
                att.CreatedAt = dt;
            }

            return att;
        }

        public List<TicketItem> GetFilteredTickets(string? app = null, string? type = null, TicketStatus? status = null, string? search = null)
        {
            var all = GetAllTickets();

            IEnumerable<TicketItem> query = all;

            if (!string.IsNullOrWhiteSpace(app) && !app.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(t => string.Equals(t.App, app.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(type) && !type.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(t => string.Equals(t.TicketType, type.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            if (status.HasValue)
            {
                query = query.Where(t => t.Status == status.Value);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                string s = search.Trim();
                query = query.Where(t =>
                    t.FormattedId.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    t.Title.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    t.Description.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    (t.Tags != null && t.Tags.Any(tag => tag.Contains(s, StringComparison.OrdinalIgnoreCase)))
                );
            }

            return query.ToList();
        }

        private static TicketItem MapTicketFromReader(SqliteDataReader reader)
        {
            var item = new TicketItem
            {
                Id = reader.GetString(0),
                TicketNumber = reader.GetInt32(1),
                App = reader.GetString(2),
                TicketType = reader.GetString(3),
                Status = TicketStatusExtensions.ParseStatus(reader.GetString(4)),
                Priority = TicketPriorityExtensions.ParsePriority(reader.GetString(5))
            };

            string titleEnc = reader.IsDBNull(6) ? "" : reader.GetString(6);
            string descEnc = reader.IsDBNull(7) ? "" : reader.GetString(7);
            string tagsEnc = reader.IsDBNull(8) ? "" : reader.GetString(8);
            string notesEnc = reader.IsDBNull(9) ? "" : reader.GetString(9);

            // Read fields (with backwards-compatible fallback for legacy DPAPI data)
            item.Title = TicketCryptoService.DecryptString(titleEnc);
            item.Description = TicketCryptoService.DecryptString(descEnc);
            item.Notes = TicketCryptoService.DecryptString(notesEnc);

            string tagsJson = TicketCryptoService.DecryptString(tagsEnc);
            if (!string.IsNullOrWhiteSpace(tagsJson))
            {
                try
                {
                    item.Tags = JsonSerializer.Deserialize<List<string>>(tagsJson) ?? new List<string>();
                }
                catch
                {
                    item.Tags = new List<string>();
                }
            }

            if (DateTime.TryParse(reader.GetString(10), null, System.Globalization.DateTimeStyles.RoundtripKind, out var dtCreated))
            {
                item.CreatedAt = dtCreated;
            }

            if (DateTime.TryParse(reader.GetString(11), null, System.Globalization.DateTimeStyles.RoundtripKind, out var dtUpdated))
            {
                item.UpdatedAt = dtUpdated;
            }

            if (!reader.IsDBNull(12) && DateTime.TryParse(reader.GetString(12), null, System.Globalization.DateTimeStyles.RoundtripKind, out var dtCompleted))
            {
                item.CompletedAt = dtCompleted;
            }

            if (!reader.IsDBNull(13) && DateTime.TryParse(reader.GetString(13), null, System.Globalization.DateTimeStyles.RoundtripKind, out var dtKilled))
            {
                item.KilledAt = dtKilled;
            }

            return item;
        }

        public List<AppCategory> GetAppCategories()
        {
            lock (_dbLock)
            {
                var list = new List<AppCategory>();
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT a.name, a.display_name, a.color_hex, a.description,
                           COALESCE(SUM(CASE WHEN t.status IN ('backlog', 'todo', 'doing') THEN 1 ELSE 0 END), 0) as open_count,
                           COUNT(t.id) as total_count
                    FROM app_categories a
                    LEFT JOIN tickets t ON lower(t.app) = lower(a.name)
                    GROUP BY a.name, a.display_name, a.color_hex, a.description
                    ORDER BY a.name ASC;
                ";

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(new AppCategory
                    {
                        Name = reader.GetString(0),
                        DisplayName = reader.GetString(1),
                        ColorHex = reader.IsDBNull(2) ? "#0078D7" : reader.GetString(2),
                        Description = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        OpenCount = Convert.ToInt32(reader.GetInt64(4)),
                        TotalCount = Convert.ToInt32(reader.GetInt64(5))
                    });
                }

                return list;
            }
        }

        public bool AddAppCategory(string name, string displayName, string colorHex, string description)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;

            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var tx = conn.BeginTransaction();
                string cleanName = name.Trim().ToLowerInvariant();
                string cleanDisplay = string.IsNullOrWhiteSpace(displayName) ? name.Trim() : displayName.Trim();
                string cleanColor = string.IsNullOrWhiteSpace(colorHex) ? "#0078D7" : colorHex.Trim();
                string cleanDesc = description ?? "";

                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT OR REPLACE INTO app_categories (name, display_name, color_hex, description)
                    VALUES (@name, @display, @color, @desc);
                ";
                cmd.Parameters.AddWithValue("@name", cleanName);
                cmd.Parameters.AddWithValue("@display", cleanDisplay);
                cmd.Parameters.AddWithValue("@color", cleanColor);
                cmd.Parameters.AddWithValue("@desc", cleanDesc);
                bool ok = cmd.ExecuteNonQuery() > 0;

                if (ok && RecordSyncOutbox)
                {
                    EnqueueOutboxLocked(conn, tx, "app", cleanName, "upsert", DateTime.UtcNow, new JsonObject
                    {
                        ["name"] = cleanName,
                        ["display_name"] = cleanDisplay,
                        ["color_hex"] = cleanColor,
                        ["description"] = cleanDesc
                    });
                }

                tx.Commit();
                return ok;
            }
        }

        public bool DeleteAppCategory(string name)
        {
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM app_categories WHERE lower(name) = lower(@name);";
                cmd.Parameters.AddWithValue("@name", name.Trim());
                return cmd.ExecuteNonQuery() > 0;
            }
        }

        public void EnsureAppCategoryExists(string name, string? displayName = null, string? colorHex = null)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            lock (_dbLock)
            {
                try
                {
                    using var conn = CreateConnection();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
                        INSERT OR IGNORE INTO app_categories (name, display_name, color_hex, description)
                        VALUES (@name, @display, @color, '');
                    ";
                    string clean = name.Trim().ToLowerInvariant();
                    cmd.Parameters.AddWithValue("@name", clean);
                    cmd.Parameters.AddWithValue("@display", string.IsNullOrWhiteSpace(displayName) ? clean : displayName.Trim());
                    cmd.Parameters.AddWithValue("@color", string.IsNullOrWhiteSpace(colorHex) ? "#0078D7" : colorHex.Trim());
                    cmd.ExecuteNonQuery();
                }
                catch { }
            }
        }

        public List<string> GetAllAppNames()
        {
            lock (_dbLock)
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    using var conn = CreateConnection();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
                        SELECT name FROM app_categories
                        UNION
                        SELECT DISTINCT app FROM tickets WHERE app IS NOT NULL AND trim(app) != '';
                    ";
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        if (!reader.IsDBNull(0))
                        {
                            string val = reader.GetString(0).Trim();
                            if (!string.IsNullOrEmpty(val))
                            {
                                set.Add(val);
                            }
                        }
                    }
                }
                catch { }
                return set.OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        public Dictionary<string, string> GetAppDisplayNameMap()
        {
            lock (_dbLock)
            {
                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    using var conn = CreateConnection();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT name, display_name FROM app_categories;";
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        if (!reader.IsDBNull(0))
                        {
                            string name = reader.GetString(0).Trim();
                            string display = (!reader.IsDBNull(1) && !string.IsNullOrWhiteSpace(reader.GetString(1)))
                                ? reader.GetString(1).Trim()
                                : name;
                            dict[name] = display;
                        }
                    }
                }
                catch { }
                return dict;
            }
        }

        public string GetAppDisplayName(string? appKey)
        {
            if (string.IsNullOrWhiteSpace(appKey)) return "general";
            lock (_dbLock)
            {
                try
                {
                    using var conn = CreateConnection();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT display_name FROM app_categories WHERE lower(name) = lower(@name) LIMIT 1;";
                    cmd.Parameters.AddWithValue("@name", appKey.Trim());
                    var res = cmd.ExecuteScalar();
                    if (res != null && res != DBNull.Value)
                    {
                        string display = res.ToString()?.Trim() ?? "";
                        if (!string.IsNullOrWhiteSpace(display)) return display;
                    }
                }
                catch { }
                return appKey;
            }
        }

        public Dictionary<string, string> GetAppColorMap()
        {
            lock (_dbLock)
            {
                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    using var conn = CreateConnection();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT name, color_hex FROM app_categories;";
                    using var reader = cmd.ExecuteReader();
                    while (reader.Read())
                    {
                        if (!reader.IsDBNull(0))
                        {
                            string name = reader.GetString(0).Trim();
                            string color = (!reader.IsDBNull(1) && !string.IsNullOrWhiteSpace(reader.GetString(1)))
                                ? reader.GetString(1).Trim()
                                : "#0078D7";
                            dict[name] = color;
                        }
                    }
                }
                catch { }
                return dict;
            }
        }

        public string GetAppColorHex(string? appKey)
        {
            if (string.IsNullOrWhiteSpace(appKey)) return "#0078D7";
            lock (_dbLock)
            {
                try
                {
                    using var conn = CreateConnection();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT color_hex FROM app_categories WHERE lower(name) = lower(@name) LIMIT 1;";
                    cmd.Parameters.AddWithValue("@name", appKey.Trim());
                    var res = cmd.ExecuteScalar();
                    if (res != null && res != DBNull.Value)
                    {
                        string color = res.ToString()?.Trim() ?? "";
                        if (!string.IsNullOrWhiteSpace(color)) return color;
                    }
                }
                catch { }
                return "#0078D7";
            }
        }

        public (int Total, int Draft, int Backlog, int Todo, int Doing, int Done, int Killed) GetStatistics(string? appFilter = null)
        {
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();

                string sql = @"
                    SELECT
                        COUNT(*),
                        COALESCE(SUM(CASE WHEN status = 'draft' THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN status = 'backlog' THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN status = 'todo' THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN status = 'doing' THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN status = 'done' THEN 1 ELSE 0 END), 0),
                        COALESCE(SUM(CASE WHEN status = 'killed' THEN 1 ELSE 0 END), 0)
                    FROM tickets
                ";

                if (!string.IsNullOrWhiteSpace(appFilter) && !appFilter.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    sql += " WHERE lower(app) = lower(@app);";
                    cmd.Parameters.AddWithValue("@app", appFilter.Trim());
                }

                cmd.CommandText = sql;

                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    return (
                        Convert.ToInt32(reader.GetInt64(0)),
                        Convert.ToInt32(reader.GetInt64(1)),
                        Convert.ToInt32(reader.GetInt64(2)),
                        Convert.ToInt32(reader.GetInt64(3)),
                        Convert.ToInt32(reader.GetInt64(4)),
                        Convert.ToInt32(reader.GetInt64(5)),
                        Convert.ToInt32(reader.GetInt64(6))
                    );
                }

                return (0, 0, 0, 0, 0, 0, 0);
            }
        }

        public List<string> GetTicketTypes()
        {
            lock (_dbLock)
            {
                var list = new List<string>();
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT name FROM ticket_types ORDER BY name ASC;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(reader.GetString(0));
                }
                return list;
            }
        }

        public bool AddTicketType(string name, string colorHex = "#0078D7")
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "INSERT OR REPLACE INTO ticket_types (name, color_hex) VALUES (@name, @color);";
                cmd.Parameters.AddWithValue("@name", name.Trim());
                cmd.Parameters.AddWithValue("@color", string.IsNullOrWhiteSpace(colorHex) ? "#0078D7" : colorHex.Trim());
                return cmd.ExecuteNonQuery() > 0;
            }
        }

        public List<TicketTypeCategory> GetDetailedTicketTypes()
        {
            lock (_dbLock)
            {
                var list = new List<TicketTypeCategory>();
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT y.name, y.color_hex, COUNT(t.id) as ticket_count
                    FROM ticket_types y
                    LEFT JOIN tickets t ON lower(t.ticket_type) = lower(y.name)
                    GROUP BY y.name, y.color_hex
                    ORDER BY y.name ASC;
                ";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(new TicketTypeCategory
                    {
                        Name = reader.GetString(0),
                        ColorHex = reader.IsDBNull(1) ? "#0078D7" : reader.GetString(1),
                        TicketCount = Convert.ToInt32(reader.GetInt64(2))
                    });
                }
                return list;
            }
        }

        public bool DeleteTicketType(string name)
        {
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM ticket_types WHERE lower(name) = lower(@name);";
                cmd.Parameters.AddWithValue("@name", name.Trim());
                return cmd.ExecuteNonQuery() > 0;
            }
        }

        // ==================== Structured Append-Only Notes ====================

        public bool AppendStructuredNote(
            string idOrNumber,
            string body,
            string author = "",
            string? noteId = null,
            DateTime? createdAtUtc = null,
            string? deviceId = null,
            bool recordOutbox = true)
        {
            if (string.IsNullOrWhiteSpace(idOrNumber) || string.IsNullOrWhiteSpace(body))
            {
                return false;
            }

            string cleanBody = body.Trim();
            string resolvedNoteId = string.IsNullOrWhiteSpace(noteId) ? Guid.NewGuid().ToString("N") : noteId.Trim();
            DateTime tsUtc = (createdAtUtc ?? DateTime.UtcNow).ToUniversalTime();
            string resolvedDevice = string.IsNullOrWhiteSpace(deviceId)
                ? (string.IsNullOrWhiteSpace(LocalDeviceId) ? "local" : LocalDeviceId)
                : deviceId.Trim();

            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var tx = conn.BeginTransaction();

                var ticket = ReadTicketByIdOrNumberInternal(conn, tx, idOrNumber);
                if (ticket == null)
                {
                    return false;
                }

                using var insNote = conn.CreateCommand();
                insNote.Transaction = tx;
                insNote.CommandText = @"
                    INSERT OR IGNORE INTO ticket_notes (note_id, ticket_id, author, body, created_at, device_id)
                    VALUES (@nid, @tid, @author, @body, @created, @dev);
                ";
                insNote.Parameters.AddWithValue("@nid", resolvedNoteId);
                insNote.Parameters.AddWithValue("@tid", ticket.Id);
                insNote.Parameters.AddWithValue("@author", author ?? "");
                insNote.Parameters.AddWithValue("@body", cleanBody);
                insNote.Parameters.AddWithValue("@created", tsUtc.ToString("o"));
                insNote.Parameters.AddWithValue("@dev", resolvedDevice);
                int inserted = insNote.ExecuteNonQuery();

                string entry = FormatNoteLine(tsUtc, cleanBody);
                string mergedNotes = string.IsNullOrWhiteSpace(ticket.Notes)
                    ? entry
                    : ticket.Notes.TrimEnd() + Environment.NewLine + entry;

                DateTime updatedAtUtc = DateTime.UtcNow > ticket.UpdatedAt ? DateTime.UtcNow : ticket.UpdatedAt;

                using var upCmd = conn.CreateCommand();
                upCmd.Transaction = tx;
                upCmd.CommandText = @"
                    UPDATE tickets SET notes_enc = @notes, updated_at = @updated, updated_by_device = @dev
                    WHERE id = @id;
                ";
                upCmd.Parameters.AddWithValue("@notes", mergedNotes);
                upCmd.Parameters.AddWithValue("@updated", updatedAtUtc.ToString("o"));
                upCmd.Parameters.AddWithValue("@dev", resolvedDevice);
                upCmd.Parameters.AddWithValue("@id", ticket.Id);
                upCmd.ExecuteNonQuery();

                if (inserted > 0 && RecordSyncOutbox && recordOutbox)
                {
                    EnqueueOutboxLocked(conn, tx, "note", resolvedNoteId, "append", tsUtc, new JsonObject
                    {
                        ["note_id"] = resolvedNoteId,
                        ["ticket_id"] = ticket.Id,
                        ["author"] = author ?? "",
                        ["body"] = cleanBody,
                        ["created_at"] = tsUtc.ToString("o"),
                        ["device_id"] = resolvedDevice
                    });
                }

                tx.Commit();
                return true;
            }
        }

        public List<SyncNoteEntry> GetStructuredNotes(string ticketId)
        {
            var list = new List<SyncNoteEntry>();
            if (string.IsNullOrWhiteSpace(ticketId)) return list;

            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT note_id, ticket_id, author, body, created_at, device_id
                    FROM ticket_notes
                    WHERE ticket_id = @tid
                    ORDER BY created_at ASC;
                ";
                cmd.Parameters.AddWithValue("@tid", ticketId);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(new SyncNoteEntry
                    {
                        NoteId = reader.GetString(0),
                        TicketId = reader.GetString(1),
                        Author = reader.IsDBNull(2) ? "" : reader.GetString(2),
                        Body = reader.IsDBNull(3) ? "" : reader.GetString(3),
                        CreatedAtUtc = reader.GetString(4),
                        DeviceId = reader.IsDBNull(5) ? "" : reader.GetString(5)
                    });
                }
            }
            return list;
        }

        // ==================== Cold Archive Index & Restore ====================

        public List<TicketItem> GetColdArchiveCandidates(int olderThanDays)
        {
            DateTime cutoff = DateTime.UtcNow.AddDays(-Math.Max(0, olderThanDays));
            var all = GetAllTickets();
            var candidates = new List<TicketItem>();

            foreach (var t in all)
            {
                if (t.Status != TicketStatus.Done && t.Status != TicketStatus.Killed)
                {
                    continue;
                }

                DateTime closedAt = t.Status == TicketStatus.Done
                    ? (t.CompletedAt ?? t.UpdatedAt)
                    : (t.KilledAt ?? t.UpdatedAt);

                if (closedAt.ToUniversalTime() <= cutoff)
                {
                    candidates.Add(t);
                }
            }

            return candidates.OrderBy(t => t.TicketNumber).ToList();
        }

        public void CommitColdArchiveBatch(List<ArchivedTicketIndex> archivedItems, bool recordOutbox = true)
        {
            if (archivedItems == null || archivedItems.Count == 0) return;

            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var tx = conn.BeginTransaction();

                foreach (var item in archivedItems)
                {
                    using (var insCmd = conn.CreateCommand())
                    {
                        insCmd.Transaction = tx;
                        insCmd.CommandText = @"
                            INSERT OR REPLACE INTO cold_archive_index (
                                id, ticket_number, app, ticket_type, status, priority, title,
                                created_at, closed_at, archived_at, archive_file, archive_sha256,
                                remote_blob_sha256, attachment_count
                            ) VALUES (
                                @id, @num, @app, @type, @status, @priority, @title,
                                @created, @closed, @archived, @file, @sha, @rsha, @att_cnt
                            );
                        ";
                        insCmd.Parameters.AddWithValue("@id", item.Id);
                        insCmd.Parameters.AddWithValue("@num", item.TicketNumber);
                        insCmd.Parameters.AddWithValue("@app", (item.App ?? "general").ToLowerInvariant());
                        insCmd.Parameters.AddWithValue("@type", item.TicketType ?? "Bug");
                        insCmd.Parameters.AddWithValue("@status", item.Status.ToKey());
                        insCmd.Parameters.AddWithValue("@priority", item.Priority.ToKey());
                        insCmd.Parameters.AddWithValue("@title", item.Title ?? "");
                        insCmd.Parameters.AddWithValue("@created", item.CreatedAtUtc.ToString("o"));
                        insCmd.Parameters.AddWithValue("@closed", item.ClosedAtUtc.ToString("o"));
                        insCmd.Parameters.AddWithValue("@archived", item.ArchivedAtUtc.ToString("o"));
                        insCmd.Parameters.AddWithValue("@file", item.ArchiveFile ?? "");
                        insCmd.Parameters.AddWithValue("@sha", item.ArchiveSha256 ?? "");
                        insCmd.Parameters.AddWithValue("@rsha", (object?)item.RemoteBlobSha256 ?? DBNull.Value);
                        insCmd.Parameters.AddWithValue("@att_cnt", item.AttachmentCount);
                        insCmd.ExecuteNonQuery();
                    }

                    using (var delCmd = conn.CreateCommand())
                    {
                        delCmd.Transaction = tx;
                        delCmd.CommandText = "DELETE FROM ticket_attachments WHERE ticket_id = @id; DELETE FROM ticket_notes WHERE ticket_id = @id; DELETE FROM tickets WHERE id = @id;";
                        delCmd.Parameters.AddWithValue("@id", item.Id);
                        delCmd.ExecuteNonQuery();
                    }

                    if (RecordSyncOutbox && recordOutbox)
                    {
                        EnqueueOutboxLocked(conn, tx, "archive", item.Id, "record", item.ArchivedAtUtc, BuildArchiveIndexPayload(item));
                    }
                }

                tx.Commit();
            }
        }

        public ArchivedTicketIndex? GetArchivedTicketIndex(string idOrNumber)
        {
            if (string.IsNullOrWhiteSpace(idOrNumber)) return null;
            string normalized = idOrNumber.Trim();
            int parsedNum = 0;
            if (normalized.StartsWith("KT-", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(normalized.Substring(3), out parsedNum);
            }
            else
            {
                int.TryParse(normalized, out parsedNum);
            }

            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT id, ticket_number, app, ticket_type, status, priority, title,
                           created_at, closed_at, archived_at, archive_file, archive_sha256,
                           remote_blob_sha256, attachment_count
                    FROM cold_archive_index
                    WHERE id = @id OR (@num > 0 AND ticket_number = @num)
                    LIMIT 1;
                ";
                cmd.Parameters.AddWithValue("@id", normalized);
                cmd.Parameters.AddWithValue("@num", parsedNum);

                using var reader = cmd.ExecuteReader();
                return reader.Read() ? MapArchivedIndexFromReader(reader) : null;
            }
        }

        public List<ArchivedTicketIndex> GetAllArchivedTicketIndices(string? appFilter = null, string? search = null)
        {
            var list = new List<ArchivedTicketIndex>();
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT id, ticket_number, app, ticket_type, status, priority, title,
                           created_at, closed_at, archived_at, archive_file, archive_sha256,
                           remote_blob_sha256, attachment_count
                    FROM cold_archive_index
                    ORDER BY ticket_number DESC;
                ";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(MapArchivedIndexFromReader(reader));
                }
            }

            IEnumerable<ArchivedTicketIndex> query = list;
            if (!string.IsNullOrWhiteSpace(appFilter) && !appFilter.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(x => string.Equals(x.App, appFilter.Trim(), StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                string s = search.Trim();
                query = query.Where(x =>
                    x.Id.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    x.Title.Contains(s, StringComparison.OrdinalIgnoreCase));
            }
            return query.ToList();
        }

        public bool RestoreTicketFromColdArchive(TicketItem ticket, List<TicketAttachment> attachments, List<SyncNoteEntry>? notes = null)
        {
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var tx = conn.BeginTransaction();

                DateTime nowUtc = DateTime.UtcNow;
                ticket.UpdatedAt = nowUtc;
                string devId = string.IsNullOrWhiteSpace(LocalDeviceId) ? "local" : LocalDeviceId;
                string tagsJson = JsonSerializer.Serialize(ticket.Tags ?? new List<string>());

                using (var insCmd = conn.CreateCommand())
                {
                    insCmd.Transaction = tx;
                    insCmd.CommandText = @"
                        INSERT OR REPLACE INTO tickets (
                            id, ticket_number, app, ticket_type, status, priority,
                            title_enc, description_enc, tags_enc, notes_enc,
                            created_at, updated_at, completed_at, killed_at, updated_by_device
                        ) VALUES (
                            @id, @num, @app, @type, @status, @priority,
                            @title_enc, @desc_enc, @tags_enc, @notes_enc,
                            @created, @updated, @completed, @killed, @dev
                        );
                    ";
                    insCmd.Parameters.AddWithValue("@id", ticket.Id);
                    insCmd.Parameters.AddWithValue("@num", ticket.TicketNumber);
                    insCmd.Parameters.AddWithValue("@app", (ticket.App ?? "general").ToLowerInvariant());
                    insCmd.Parameters.AddWithValue("@type", ticket.TicketType ?? "Bug");
                    insCmd.Parameters.AddWithValue("@status", ticket.Status.ToKey());
                    insCmd.Parameters.AddWithValue("@priority", ticket.Priority.ToKey());
                    insCmd.Parameters.AddWithValue("@title_enc", ticket.Title ?? "");
                    insCmd.Parameters.AddWithValue("@desc_enc", ticket.Description ?? "");
                    insCmd.Parameters.AddWithValue("@tags_enc", tagsJson);
                    insCmd.Parameters.AddWithValue("@notes_enc", ticket.Notes ?? "");
                    insCmd.Parameters.AddWithValue("@created", ticket.CreatedAt.ToString("o"));
                    insCmd.Parameters.AddWithValue("@updated", ticket.UpdatedAt.ToString("o"));
                    insCmd.Parameters.AddWithValue("@completed", ticket.CompletedAt?.ToString("o") ?? (object)DBNull.Value);
                    insCmd.Parameters.AddWithValue("@killed", ticket.KilledAt?.ToString("o") ?? (object)DBNull.Value);
                    insCmd.Parameters.AddWithValue("@dev", devId);
                    insCmd.ExecuteNonQuery();
                }

                if (notes != null)
                {
                    foreach (var n in notes)
                    {
                        using var nCmd = conn.CreateCommand();
                        nCmd.Transaction = tx;
                        nCmd.CommandText = @"
                            INSERT OR IGNORE INTO ticket_notes (note_id, ticket_id, author, body, created_at, device_id)
                            VALUES (@nid, @tid, @author, @body, @created, @dev);
                        ";
                        nCmd.Parameters.AddWithValue("@nid", n.NoteId);
                        nCmd.Parameters.AddWithValue("@tid", ticket.Id);
                        nCmd.Parameters.AddWithValue("@author", n.Author ?? "");
                        nCmd.Parameters.AddWithValue("@body", n.Body ?? "");
                        nCmd.Parameters.AddWithValue("@created", n.CreatedAtUtc);
                        nCmd.Parameters.AddWithValue("@dev", n.DeviceId ?? "");
                        nCmd.ExecuteNonQuery();
                    }
                }

                foreach (var att in attachments)
                {
                    string sha = ComputeAttachmentSha256Safe(att.StoredRelativePath);
                    using var aCmd = conn.CreateCommand();
                    aCmd.Transaction = tx;
                    aCmd.CommandText = @"
                        INSERT OR REPLACE INTO ticket_attachments (
                            id, ticket_id, file_name, stored_path, file_size_bytes, created_at, content_sha256
                        ) VALUES (
                            @id, @tid, @fname, @path, @size, @created, @sha
                        );
                    ";
                    aCmd.Parameters.AddWithValue("@id", att.Id);
                    aCmd.Parameters.AddWithValue("@tid", ticket.Id);
                    aCmd.Parameters.AddWithValue("@fname", att.FileName ?? "");
                    aCmd.Parameters.AddWithValue("@path", att.StoredRelativePath ?? "");
                    aCmd.Parameters.AddWithValue("@size", att.FileSizeBytes);
                    aCmd.Parameters.AddWithValue("@created", att.CreatedAt.ToString("o"));
                    aCmd.Parameters.AddWithValue("@sha", sha);
                    aCmd.ExecuteNonQuery();
                }

                using (var delIdx = conn.CreateCommand())
                {
                    delIdx.Transaction = tx;
                    delIdx.CommandText = "DELETE FROM cold_archive_index WHERE id = @id;";
                    delIdx.Parameters.AddWithValue("@id", ticket.Id);
                    delIdx.ExecuteNonQuery();
                }

                if (RecordSyncOutbox)
                {
                    EnqueueOutboxLocked(conn, tx, "ticket", ticket.Id, "upsert", nowUtc, BuildTicketSyncPayload(ticket, devId));
                }

                tx.Commit();
                return true;
            }
        }

        // ==================== Sync Outbox, State & Deterministic Merge ====================

        public string? GetSyncState(string key)
        {
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT value FROM sync_state WHERE key = @k LIMIT 1;";
                cmd.Parameters.AddWithValue("@k", key);
                var val = cmd.ExecuteScalar();
                return val != null && val != DBNull.Value ? val.ToString() : null;
            }
        }

        public void SetSyncState(string key, string value)
        {
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "INSERT OR REPLACE INTO sync_state (key, value) VALUES (@k, @v);";
                cmd.Parameters.AddWithValue("@k", key);
                cmd.Parameters.AddWithValue("@v", value ?? "");
                cmd.ExecuteNonQuery();
            }
        }

        public int GetPendingOutboxCount()
        {
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM sync_outbox WHERE pushed_at IS NULL;";
                return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
            }
        }

        public List<SyncDeltaEnvelope> GetPendingOutbox(int limit = 100)
        {
            var list = new List<SyncDeltaEnvelope>();
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    SELECT change_id, entity_type, entity_id, op, timestamp_utc, device_id, payload_json
                    FROM sync_outbox
                    WHERE pushed_at IS NULL
                    ORDER BY timestamp_utc ASC, rowid ASC
                    LIMIT @lim;
                ";
                cmd.Parameters.AddWithValue("@lim", Math.Max(1, limit));

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    string payloadStr = reader.GetString(6);
                    using var doc = JsonDocument.Parse(payloadStr);
                    list.Add(new SyncDeltaEnvelope
                    {
                        ChangeId = reader.GetString(0),
                        EntityType = reader.GetString(1),
                        EntityId = reader.GetString(2),
                        Op = reader.GetString(3),
                        TimestampUtc = reader.GetString(4),
                        DeviceId = reader.GetString(5),
                        Payload = doc.RootElement.Clone()
                    });
                }
            }
            return list;
        }

        public void MarkOutboxPushed(IEnumerable<string> changeIds)
        {
            var list = changeIds.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            if (list.Count == 0) return;

            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var tx = conn.BeginTransaction();
                string now = DateTime.UtcNow.ToString("o");
                foreach (string id in list)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "UPDATE sync_outbox SET pushed_at = @now WHERE change_id = @id;";
                    cmd.Parameters.AddWithValue("@now", now);
                    cmd.Parameters.AddWithValue("@id", id);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
        }

        public void EnqueueBaselineSnapshotIfNeeded(string syncTargetKey)
        {
            string stateKey = $"baseline_seeded_{syncTargetKey}";
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using (var checkCmd = conn.CreateCommand())
                {
                    checkCmd.CommandText = "SELECT value FROM sync_state WHERE key = @k LIMIT 1;";
                    checkCmd.Parameters.AddWithValue("@k", stateKey);
                    var existing = checkCmd.ExecuteScalar();
                    if (existing != null && existing != DBNull.Value && existing.ToString() == "1")
                    {
                        return;
                    }
                }

                using var tx = conn.BeginTransaction();
                string devId = string.IsNullOrWhiteSpace(LocalDeviceId) ? "local" : LocalDeviceId;
                DateTime nowUtc = DateTime.UtcNow;

                // 1. Apps
                using (var appCmd = conn.CreateCommand())
                {
                    appCmd.Transaction = tx;
                    appCmd.CommandText = "SELECT name, display_name, color_hex, description FROM app_categories;";
                    using var r = appCmd.ExecuteReader();
                    while (r.Read())
                    {
                        string name = r.GetString(0);
                        EnqueueOutboxLocked(conn, tx, "app", name, "upsert", nowUtc, new JsonObject
                        {
                            ["name"] = name,
                            ["display_name"] = r.IsDBNull(1) ? name : r.GetString(1),
                            ["color_hex"] = r.IsDBNull(2) ? "#0078D7" : r.GetString(2),
                            ["description"] = r.IsDBNull(3) ? "" : r.GetString(3)
                        });
                    }
                }

                // 2. Active Tickets
                var tickets = new List<TicketItem>();
                using (var tCmd = conn.CreateCommand())
                {
                    tCmd.Transaction = tx;
                    tCmd.CommandText = @"
                        SELECT id, ticket_number, app, ticket_type, status, priority,
                               title_enc, description_enc, tags_enc, notes_enc,
                               created_at, updated_at, completed_at, killed_at
                        FROM tickets;
                    ";
                    using var r = tCmd.ExecuteReader();
                    while (r.Read())
                    {
                        tickets.Add(MapTicketFromReader(r));
                    }
                }
                foreach (var t in tickets)
                {
                    EnqueueOutboxLocked(conn, tx, "ticket", t.Id, "upsert", t.UpdatedAt, BuildTicketSyncPayload(t, devId));
                }

                // 3. Structured Notes
                using (var nCmd = conn.CreateCommand())
                {
                    nCmd.Transaction = tx;
                    nCmd.CommandText = "SELECT note_id, ticket_id, author, body, created_at, device_id FROM ticket_notes;";
                    using var r = nCmd.ExecuteReader();
                    while (r.Read())
                    {
                        string nid = r.GetString(0);
                        DateTime ts = ParseUtcOrNow(r.GetString(4));
                        EnqueueOutboxLocked(conn, tx, "note", nid, "append", ts, new JsonObject
                        {
                            ["note_id"] = nid,
                            ["ticket_id"] = r.GetString(1),
                            ["author"] = r.IsDBNull(2) ? "" : r.GetString(2),
                            ["body"] = r.IsDBNull(3) ? "" : r.GetString(3),
                            ["created_at"] = r.GetString(4),
                            ["device_id"] = r.IsDBNull(5) ? devId : r.GetString(5)
                        });
                    }
                }

                // 4. Attachments
                var attachments = new List<(TicketAttachment Att, string Sha)>();
                using (var aCmd = conn.CreateCommand())
                {
                    aCmd.Transaction = tx;
                    aCmd.CommandText = "SELECT id, ticket_id, file_name, stored_path, file_size_bytes, created_at, content_sha256 FROM ticket_attachments;";
                    using var r = aCmd.ExecuteReader();
                    while (r.Read())
                    {
                        var att = MapAttachmentFromReader(r);
                        string sha = r.IsDBNull(6) ? "" : r.GetString(6);
                        if (string.IsNullOrWhiteSpace(sha))
                        {
                            sha = ComputeAttachmentSha256Safe(att.StoredRelativePath);
                        }
                        attachments.Add((att, sha));
                    }
                }
                foreach (var pair in attachments)
                {
                    if (!string.IsNullOrWhiteSpace(pair.Sha))
                    {
                        using var updSha = conn.CreateCommand();
                        updSha.Transaction = tx;
                        updSha.CommandText = "UPDATE ticket_attachments SET content_sha256 = @sha WHERE id = @id;";
                        updSha.Parameters.AddWithValue("@sha", pair.Sha);
                        updSha.Parameters.AddWithValue("@id", pair.Att.Id);
                        updSha.ExecuteNonQuery();
                    }
                    EnqueueOutboxLocked(conn, tx, "attachment", pair.Att.Id, "add", pair.Att.CreatedAt, new JsonObject
                    {
                        ["id"] = pair.Att.Id,
                        ["ticket_id"] = pair.Att.TicketId,
                        ["file_name"] = pair.Att.FileName,
                        ["stored_path"] = pair.Att.StoredRelativePath,
                        ["file_size_bytes"] = pair.Att.FileSizeBytes,
                        ["created_at"] = pair.Att.CreatedAt.ToString("o"),
                        ["content_sha256"] = pair.Sha
                    });
                }

                // 5. Cold Archive Index entries
                using (var arCmd = conn.CreateCommand())
                {
                    arCmd.Transaction = tx;
                    arCmd.CommandText = @"
                        SELECT id, ticket_number, app, ticket_type, status, priority, title,
                               created_at, closed_at, archived_at, archive_file, archive_sha256,
                               remote_blob_sha256, attachment_count
                        FROM cold_archive_index;
                    ";
                    using var r = arCmd.ExecuteReader();
                    while (r.Read())
                    {
                        var idx = MapArchivedIndexFromReader(r);
                        EnqueueOutboxLocked(conn, tx, "archive", idx.Id, "record", idx.ArchivedAtUtc, BuildArchiveIndexPayload(idx));
                    }
                }

                using (var markCmd = conn.CreateCommand())
                {
                    markCmd.Transaction = tx;
                    markCmd.CommandText = "INSERT OR REPLACE INTO sync_state (key, value) VALUES (@k, '1');";
                    markCmd.Parameters.AddWithValue("@k", stateKey);
                    markCmd.ExecuteNonQuery();
                }

                tx.Commit();
            }
        }

        public string? GetAttachmentSha256(string attachmentId)
        {
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT content_sha256 FROM ticket_attachments WHERE id = @id LIMIT 1;";
                cmd.Parameters.AddWithValue("@id", attachmentId);
                var val = cmd.ExecuteScalar();
                return val != null && val != DBNull.Value ? val.ToString() : null;
            }
        }

        public string? GetAttachmentRelativePath(string attachmentId)
        {
            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT stored_path FROM ticket_attachments WHERE id = @id LIMIT 1;";
                cmd.Parameters.AddWithValue("@id", attachmentId);
                var val = cmd.ExecuteScalar();
                return val != null && val != DBNull.Value ? val.ToString() : null;
            }
        }

        public bool ApplyRemoteDelta(SyncDeltaEnvelope delta, out string? missingBlobSha256, out string? missingBlobRelPath)
        {
            missingBlobSha256 = null;
            missingBlobRelPath = null;

            lock (_dbLock)
            {
                using var conn = CreateConnection();
                using var tx = conn.BeginTransaction();
                bool applied = false;

                switch (delta.EntityType?.ToLowerInvariant())
                {
                    case "ticket":
                        if (string.Equals(delta.Op, "delete", StringComparison.OrdinalIgnoreCase))
                        {
                            applied = ApplyRemoteTicketDeleteLocked(conn, tx, delta);
                        }
                        else
                        {
                            applied = ApplyRemoteTicketUpsertLocked(conn, tx, delta);
                        }
                        break;

                    case "note":
                        applied = ApplyRemoteNoteAppendLocked(conn, tx, delta);
                        break;

                    case "app":
                        applied = ApplyRemoteAppUpsertLocked(conn, tx, delta);
                        break;

                    case "attachment":
                        if (string.Equals(delta.Op, "delete", StringComparison.OrdinalIgnoreCase))
                        {
                            applied = ApplyRemoteAttachmentDeleteLocked(conn, tx, delta);
                        }
                        else
                        {
                            applied = ApplyRemoteAttachmentAddLocked(conn, tx, delta, out missingBlobSha256, out missingBlobRelPath);
                        }
                        break;

                    case "archive":
                        applied = ApplyRemoteArchiveRecordLocked(conn, tx, delta);
                        break;
                }

                tx.Commit();
                return applied;
            }
        }

        private static bool ApplyRemoteTicketUpsertLocked(SqliteConnection conn, SqliteTransaction tx, SyncDeltaEnvelope delta)
        {
            JsonElement p = delta.Payload;
            string id = GetJsonString(p, "id") ?? delta.EntityId;
            if (string.IsNullOrWhiteSpace(id)) return false;

            DateTime remoteUpdated = ParseUtcOrNow(GetJsonString(p, "updated_at") ?? delta.TimestampUtc);
            string remoteDev = GetJsonString(p, "updated_by_device") ?? delta.DeviceId ?? "";

            // Check tombstone first
            using (var tombCmd = conn.CreateCommand())
            {
                tombCmd.Transaction = tx;
                tombCmd.CommandText = "SELECT deleted_at, device_id FROM ticket_tombstones WHERE ticket_id = @id LIMIT 1;";
                tombCmd.Parameters.AddWithValue("@id", id);
                using var r = tombCmd.ExecuteReader();
                if (r.Read())
                {
                    DateTime tombAt = ParseUtcOrNow(r.GetString(0));
                    string tombDev = r.IsDBNull(1) ? "" : r.GetString(1);
                    if (CompareLww(tombAt, tombDev, remoteUpdated, remoteDev) >= 0)
                    {
                        return false;
                    }
                }
            }

            // Check existing ticket
            bool exists = false;
            DateTime localUpdated = DateTime.MinValue;
            string localDev = "";
            string localNotes = "";

            using (var curCmd = conn.CreateCommand())
            {
                curCmd.Transaction = tx;
                curCmd.CommandText = "SELECT updated_at, updated_by_device, notes_enc FROM tickets WHERE id = @id LIMIT 1;";
                curCmd.Parameters.AddWithValue("@id", id);
                using var r = curCmd.ExecuteReader();
                if (r.Read())
                {
                    exists = true;
                    localUpdated = ParseUtcOrNow(r.GetString(0));
                    localDev = r.IsDBNull(1) ? "" : r.GetString(1);
                    localNotes = r.IsDBNull(2) ? "" : r.GetString(2);
                }
            }

            if (exists && CompareLww(remoteUpdated, remoteDev, localUpdated, localDev) <= 0)
            {
                return false;
            }

            int ticketNumber = p.TryGetProperty("ticket_number", out var numProp) && numProp.ValueKind == JsonValueKind.Number
                ? numProp.GetInt32()
                : ParseTicketNumberFromId(id);
            string app = (GetJsonString(p, "app") ?? "general").ToLowerInvariant();
            string type = GetJsonString(p, "ticket_type") ?? "Bug";
            string status = TicketStatusExtensions.ParseStatus(GetJsonString(p, "status")).ToKey();
            string priority = TicketPriorityExtensions.ParsePriority(GetJsonString(p, "priority")).ToKey();
            string title = GetJsonString(p, "title") ?? "";
            string desc = GetJsonString(p, "description") ?? "";
            string remoteNotes = GetJsonString(p, "notes") ?? "";
            string createdAt = GetJsonString(p, "created_at") ?? remoteUpdated.ToString("o");
            string? completedAt = GetJsonString(p, "completed_at");
            string? killedAt = GetJsonString(p, "killed_at");

            var tagsList = new List<string>();
            if (p.TryGetProperty("tags", out var tagsProp) && tagsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in tagsProp.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        string? tv = item.GetString();
                        if (!string.IsNullOrWhiteSpace(tv)) tagsList.Add(tv.Trim());
                    }
                }
            }
            string tagsJson = JsonSerializer.Serialize(tagsList);

            // Preserve local notes on existing tickets so metadata edits never overwrite appended notes;
            // if brand new, merge any out-of-order structured notes that already arrived in ticket_notes.
            string finalNotes = exists
                ? (!string.IsNullOrWhiteSpace(localNotes) ? localNotes : remoteNotes)
                : BuildInitialNotesWithStructured(conn, tx, id, remoteNotes);

            using (var upCmd = conn.CreateCommand())
            {
                upCmd.Transaction = tx;
                upCmd.CommandText = @"
                    INSERT OR REPLACE INTO tickets (
                        id, ticket_number, app, ticket_type, status, priority,
                        title_enc, description_enc, tags_enc, notes_enc,
                        created_at, updated_at, completed_at, killed_at, updated_by_device
                    ) VALUES (
                        @id, @num, @app, @type, @status, @priority,
                        @title, @desc, @tags, @notes,
                        @created, @updated, @completed, @killed, @dev
                    );
                ";
                upCmd.Parameters.AddWithValue("@id", id);
                upCmd.Parameters.AddWithValue("@num", ticketNumber);
                upCmd.Parameters.AddWithValue("@app", app);
                upCmd.Parameters.AddWithValue("@type", type);
                upCmd.Parameters.AddWithValue("@status", status);
                upCmd.Parameters.AddWithValue("@priority", priority);
                upCmd.Parameters.AddWithValue("@title", title);
                upCmd.Parameters.AddWithValue("@desc", desc);
                upCmd.Parameters.AddWithValue("@tags", tagsJson);
                upCmd.Parameters.AddWithValue("@notes", finalNotes);
                upCmd.Parameters.AddWithValue("@created", createdAt);
                upCmd.Parameters.AddWithValue("@updated", remoteUpdated.ToString("o"));
                upCmd.Parameters.AddWithValue("@completed", (object?)completedAt ?? DBNull.Value);
                upCmd.Parameters.AddWithValue("@killed", (object?)killedAt ?? DBNull.Value);
                upCmd.Parameters.AddWithValue("@dev", remoteDev);
                upCmd.ExecuteNonQuery();
            }

            using (var appIns = conn.CreateCommand())
            {
                appIns.Transaction = tx;
                appIns.CommandText = "INSERT OR IGNORE INTO app_categories (name, display_name, color_hex, description) VALUES (@name, @name, '#0078D7', '');";
                appIns.Parameters.AddWithValue("@name", app);
                appIns.ExecuteNonQuery();
            }

            return true;
        }

        private static string BuildInitialNotesWithStructured(SqliteConnection conn, SqliteTransaction tx, string ticketId, string remoteNotes)
        {
            string result = remoteNotes ?? "";
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT created_at, body FROM ticket_notes WHERE ticket_id = @tid ORDER BY created_at ASC;";
            cmd.Parameters.AddWithValue("@tid", ticketId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                DateTime ts = ParseUtcOrNow(r.GetString(0));
                string body = r.IsDBNull(1) ? "" : r.GetString(1);
                string line = FormatNoteLine(ts, body);
                if (!result.Contains(body, StringComparison.Ordinal))
                {
                    result = string.IsNullOrWhiteSpace(result) ? line : result.TrimEnd() + Environment.NewLine + line;
                }
            }
            return result;
        }

        private static bool ApplyRemoteTicketDeleteLocked(SqliteConnection conn, SqliteTransaction tx, SyncDeltaEnvelope delta)
        {
            JsonElement p = delta.Payload;
            string id = GetJsonString(p, "id") ?? delta.EntityId;
            if (string.IsNullOrWhiteSpace(id)) return false;

            DateTime remoteDeleted = ParseUtcOrNow(GetJsonString(p, "deleted_at") ?? delta.TimestampUtc);
            string remoteDev = GetJsonString(p, "device_id") ?? delta.DeviceId ?? "";

            using (var curCmd = conn.CreateCommand())
            {
                curCmd.Transaction = tx;
                curCmd.CommandText = "SELECT updated_at, updated_by_device FROM tickets WHERE id = @id LIMIT 1;";
                curCmd.Parameters.AddWithValue("@id", id);
                using var r = curCmd.ExecuteReader();
                if (r.Read())
                {
                    DateTime localUpdated = ParseUtcOrNow(r.GetString(0));
                    string localDev = r.IsDBNull(1) ? "" : r.GetString(1);
                    if (CompareLww(remoteDeleted, remoteDev, localUpdated, localDev) <= 0)
                    {
                        return false;
                    }
                }
            }

            using (var tombCmd = conn.CreateCommand())
            {
                tombCmd.Transaction = tx;
                tombCmd.CommandText = @"
                    INSERT OR REPLACE INTO ticket_tombstones (ticket_id, deleted_at, device_id)
                    VALUES (@id, @deleted, @dev);
                ";
                tombCmd.Parameters.AddWithValue("@id", id);
                tombCmd.Parameters.AddWithValue("@deleted", remoteDeleted.ToString("o"));
                tombCmd.Parameters.AddWithValue("@dev", remoteDev);
                tombCmd.ExecuteNonQuery();
            }

            using (var delCmd = conn.CreateCommand())
            {
                delCmd.Transaction = tx;
                delCmd.CommandText = "DELETE FROM ticket_attachments WHERE ticket_id = @id; DELETE FROM ticket_notes WHERE ticket_id = @id; DELETE FROM tickets WHERE id = @id;";
                delCmd.Parameters.AddWithValue("@id", id);
                delCmd.ExecuteNonQuery();
            }

            return true;
        }

        private static bool ApplyRemoteNoteAppendLocked(SqliteConnection conn, SqliteTransaction tx, SyncDeltaEnvelope delta)
        {
            JsonElement p = delta.Payload;
            string noteId = GetJsonString(p, "note_id") ?? delta.EntityId;
            string ticketId = GetJsonString(p, "ticket_id") ?? "";
            string author = GetJsonString(p, "author") ?? "";
            string body = GetJsonString(p, "body") ?? "";
            string createdAtStr = GetJsonString(p, "created_at") ?? delta.TimestampUtc;
            string devId = GetJsonString(p, "device_id") ?? delta.DeviceId ?? "";

            if (string.IsNullOrWhiteSpace(noteId) || string.IsNullOrWhiteSpace(ticketId) || string.IsNullOrWhiteSpace(body))
            {
                return false;
            }

            int inserted;
            using (var insCmd = conn.CreateCommand())
            {
                insCmd.Transaction = tx;
                insCmd.CommandText = @"
                    INSERT OR IGNORE INTO ticket_notes (note_id, ticket_id, author, body, created_at, device_id)
                    VALUES (@nid, @tid, @author, @body, @created, @dev);
                ";
                insCmd.Parameters.AddWithValue("@nid", noteId);
                insCmd.Parameters.AddWithValue("@tid", ticketId);
                insCmd.Parameters.AddWithValue("@author", author);
                insCmd.Parameters.AddWithValue("@body", body);
                insCmd.Parameters.AddWithValue("@created", createdAtStr);
                insCmd.Parameters.AddWithValue("@dev", devId);
                inserted = insCmd.ExecuteNonQuery();
            }

            if (inserted == 0)
            {
                return false;
            }

            string? existingNotes = null;
            using (var getCmd = conn.CreateCommand())
            {
                getCmd.Transaction = tx;
                getCmd.CommandText = "SELECT notes_enc FROM tickets WHERE id = @tid LIMIT 1;";
                getCmd.Parameters.AddWithValue("@tid", ticketId);
                var val = getCmd.ExecuteScalar();
                if (val == null || val == DBNull.Value)
                {
                    return true;
                }
                existingNotes = val.ToString() ?? "";
            }

            DateTime tsUtc = ParseUtcOrNow(createdAtStr);
            string line = FormatNoteLine(tsUtc, body);
            if (!existingNotes.Contains(line, StringComparison.Ordinal))
            {
                string merged = string.IsNullOrWhiteSpace(existingNotes)
                    ? line
                    : existingNotes.TrimEnd() + Environment.NewLine + line;

                using var updCmd = conn.CreateCommand();
                updCmd.Transaction = tx;
                updCmd.CommandText = "UPDATE tickets SET notes_enc = @notes WHERE id = @tid;";
                updCmd.Parameters.AddWithValue("@notes", merged);
                updCmd.Parameters.AddWithValue("@tid", ticketId);
                updCmd.ExecuteNonQuery();
            }

            return true;
        }

        private static bool ApplyRemoteAppUpsertLocked(SqliteConnection conn, SqliteTransaction tx, SyncDeltaEnvelope delta)
        {
            JsonElement p = delta.Payload;
            string name = (GetJsonString(p, "name") ?? delta.EntityId ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(name)) return false;

            string display = GetJsonString(p, "display_name") ?? name;
            string color = GetJsonString(p, "color_hex") ?? "#0078D7";
            string desc = GetJsonString(p, "description") ?? "";

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT OR REPLACE INTO app_categories (name, display_name, color_hex, description)
                VALUES (@name, @display, @color, @desc);
            ";
            cmd.Parameters.AddWithValue("@name", name);
            cmd.Parameters.AddWithValue("@display", display);
            cmd.Parameters.AddWithValue("@color", color);
            cmd.Parameters.AddWithValue("@desc", desc);
            return cmd.ExecuteNonQuery() > 0;
        }

        private static bool ApplyRemoteAttachmentAddLocked(
            SqliteConnection conn,
            SqliteTransaction tx,
            SyncDeltaEnvelope delta,
            out string? missingSha,
            out string? missingRelPath)
        {
            missingSha = null;
            missingRelPath = null;

            JsonElement p = delta.Payload;
            string id = GetJsonString(p, "id") ?? delta.EntityId;
            string ticketId = GetJsonString(p, "ticket_id") ?? "";
            string fileName = GetJsonString(p, "file_name") ?? "file";
            string relPath = GetJsonString(p, "stored_path") ?? "";
            long size = p.TryGetProperty("file_size_bytes", out var sProp) && sProp.ValueKind == JsonValueKind.Number ? sProp.GetInt64() : 0;
            string created = GetJsonString(p, "created_at") ?? delta.TimestampUtc;
            string sha = GetJsonString(p, "content_sha256") ?? "";

            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(ticketId) || string.IsNullOrWhiteSpace(relPath))
            {
                return false;
            }

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT OR REPLACE INTO ticket_attachments (
                    id, ticket_id, file_name, stored_path, file_size_bytes, created_at, content_sha256
                ) VALUES (
                    @id, @tid, @fname, @path, @size, @created, @sha
                );
            ";
            cmd.Parameters.AddWithValue("@id", id);
            cmd.Parameters.AddWithValue("@tid", ticketId);
            cmd.Parameters.AddWithValue("@fname", fileName);
            cmd.Parameters.AddWithValue("@path", relPath);
            cmd.Parameters.AddWithValue("@size", size);
            cmd.Parameters.AddWithValue("@created", created);
            cmd.Parameters.AddWithValue("@sha", sha);
            cmd.ExecuteNonQuery();

            if (!string.IsNullOrWhiteSpace(sha))
            {
                string fullPath = AttachmentStorageService.GetFullPath(relPath);
                if (!File.Exists(fullPath))
                {
                    missingSha = sha;
                    missingRelPath = relPath;
                }
            }

            return true;
        }

        private static bool ApplyRemoteAttachmentDeleteLocked(SqliteConnection conn, SqliteTransaction tx, SyncDeltaEnvelope delta)
        {
            JsonElement p = delta.Payload;
            string id = GetJsonString(p, "id") ?? delta.EntityId;
            if (string.IsNullOrWhiteSpace(id)) return false;

            string? storedPath = null;
            using (var getCmd = conn.CreateCommand())
            {
                getCmd.Transaction = tx;
                getCmd.CommandText = "SELECT stored_path FROM ticket_attachments WHERE id = @id LIMIT 1;";
                getCmd.Parameters.AddWithValue("@id", id);
                var val = getCmd.ExecuteScalar();
                if (val != null && val != DBNull.Value) storedPath = val.ToString();
            }

            using (var delCmd = conn.CreateCommand())
            {
                delCmd.Transaction = tx;
                delCmd.CommandText = "DELETE FROM ticket_attachments WHERE id = @id;";
                delCmd.Parameters.AddWithValue("@id", id);
                delCmd.ExecuteNonQuery();
            }

            if (!string.IsNullOrWhiteSpace(storedPath))
            {
                AttachmentStorageService.DeleteAttachmentFile(storedPath);
            }

            return true;
        }

        private static bool ApplyRemoteArchiveRecordLocked(SqliteConnection conn, SqliteTransaction tx, SyncDeltaEnvelope delta)
        {
            JsonElement p = delta.Payload;
            string id = GetJsonString(p, "id") ?? delta.EntityId;
            if (string.IsNullOrWhiteSpace(id)) return false;

            int num = p.TryGetProperty("ticket_number", out var numProp) && numProp.ValueKind == JsonValueKind.Number
                ? numProp.GetInt32()
                : ParseTicketNumberFromId(id);

            using (var insCmd = conn.CreateCommand())
            {
                insCmd.Transaction = tx;
                insCmd.CommandText = @"
                    INSERT OR REPLACE INTO cold_archive_index (
                        id, ticket_number, app, ticket_type, status, priority, title,
                        created_at, closed_at, archived_at, archive_file, archive_sha256,
                        remote_blob_sha256, attachment_count
                    ) VALUES (
                        @id, @num, @app, @type, @status, @priority, @title,
                        @created, @closed, @archived, @file, @sha, @rsha, @att_cnt
                    );
                ";
                insCmd.Parameters.AddWithValue("@id", id);
                insCmd.Parameters.AddWithValue("@num", num);
                insCmd.Parameters.AddWithValue("@app", (GetJsonString(p, "app") ?? "general").ToLowerInvariant());
                insCmd.Parameters.AddWithValue("@type", GetJsonString(p, "ticket_type") ?? "Bug");
                insCmd.Parameters.AddWithValue("@status", GetJsonString(p, "status") ?? "done");
                insCmd.Parameters.AddWithValue("@priority", GetJsonString(p, "priority") ?? "medium");
                insCmd.Parameters.AddWithValue("@title", GetJsonString(p, "title") ?? "");
                insCmd.Parameters.AddWithValue("@created", GetJsonString(p, "created_at") ?? delta.TimestampUtc);
                insCmd.Parameters.AddWithValue("@closed", GetJsonString(p, "closed_at") ?? delta.TimestampUtc);
                insCmd.Parameters.AddWithValue("@archived", GetJsonString(p, "archived_at") ?? delta.TimestampUtc);
                insCmd.Parameters.AddWithValue("@file", GetJsonString(p, "archive_file") ?? "");
                insCmd.Parameters.AddWithValue("@sha", GetJsonString(p, "archive_sha256") ?? "");
                insCmd.Parameters.AddWithValue("@rsha", (object?)GetJsonString(p, "remote_blob_sha256") ?? DBNull.Value);
                insCmd.Parameters.AddWithValue("@att_cnt", p.TryGetProperty("attachment_count", out var acProp) && acProp.ValueKind == JsonValueKind.Number ? acProp.GetInt32() : 0);
                insCmd.ExecuteNonQuery();
            }

            using (var delCmd = conn.CreateCommand())
            {
                delCmd.Transaction = tx;
                delCmd.CommandText = "DELETE FROM ticket_attachments WHERE ticket_id = @id; DELETE FROM ticket_notes WHERE ticket_id = @id; DELETE FROM tickets WHERE id = @id;";
                delCmd.Parameters.AddWithValue("@id", id);
                delCmd.ExecuteNonQuery();
            }

            return true;
        }

        // ==================== Internal Helpers ====================

        private void EnqueueOutboxLocked(
            SqliteConnection conn,
            SqliteTransaction tx,
            string entityType,
            string entityId,
            string op,
            DateTime timestampUtc,
            JsonObject payload)
        {
            string devId = string.IsNullOrWhiteSpace(LocalDeviceId) ? "local" : LocalDeviceId;
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO sync_outbox (change_id, entity_type, entity_id, op, timestamp_utc, device_id, payload_json, pushed_at)
                VALUES (@cid, @etype, @eid, @op, @ts, @dev, @payload, NULL);
            ";
            cmd.Parameters.AddWithValue("@cid", Guid.NewGuid().ToString("N"));
            cmd.Parameters.AddWithValue("@etype", entityType);
            cmd.Parameters.AddWithValue("@eid", entityId);
            cmd.Parameters.AddWithValue("@op", op);
            cmd.Parameters.AddWithValue("@ts", timestampUtc.ToUniversalTime().ToString("o"));
            cmd.Parameters.AddWithValue("@dev", devId);
            cmd.Parameters.AddWithValue("@payload", payload.ToJsonString());
            cmd.ExecuteNonQuery();
        }

        private static JsonObject BuildTicketSyncPayload(TicketItem ticket, string deviceId)
        {
            var tagsArr = new JsonArray();
            if (ticket.Tags != null)
            {
                foreach (var tg in ticket.Tags)
                {
                    tagsArr.Add(tg);
                }
            }

            return new JsonObject
            {
                ["id"] = ticket.Id,
                ["ticket_number"] = ticket.TicketNumber,
                ["app"] = (ticket.App ?? "general").ToLowerInvariant(),
                ["ticket_type"] = ticket.TicketType ?? "Bug",
                ["status"] = ticket.Status.ToKey(),
                ["priority"] = ticket.Priority.ToKey(),
                ["title"] = ticket.Title ?? "",
                ["description"] = ticket.Description ?? "",
                ["tags"] = tagsArr,
                ["notes"] = ticket.Notes ?? "",
                ["created_at"] = ticket.CreatedAt.ToUniversalTime().ToString("o"),
                ["updated_at"] = ticket.UpdatedAt.ToUniversalTime().ToString("o"),
                ["completed_at"] = ticket.CompletedAt.HasValue ? ticket.CompletedAt.Value.ToUniversalTime().ToString("o") : null,
                ["killed_at"] = ticket.KilledAt.HasValue ? ticket.KilledAt.Value.ToUniversalTime().ToString("o") : null,
                ["updated_by_device"] = deviceId
            };
        }

        private static JsonObject BuildArchiveIndexPayload(ArchivedTicketIndex item)
        {
            return new JsonObject
            {
                ["id"] = item.Id,
                ["ticket_number"] = item.TicketNumber,
                ["app"] = (item.App ?? "general").ToLowerInvariant(),
                ["ticket_type"] = item.TicketType ?? "Bug",
                ["status"] = item.Status.ToKey(),
                ["priority"] = item.Priority.ToKey(),
                ["title"] = item.Title ?? "",
                ["created_at"] = item.CreatedAtUtc.ToUniversalTime().ToString("o"),
                ["closed_at"] = item.ClosedAtUtc.ToUniversalTime().ToString("o"),
                ["archived_at"] = item.ArchivedAtUtc.ToUniversalTime().ToString("o"),
                ["archive_file"] = item.ArchiveFile ?? "",
                ["archive_sha256"] = item.ArchiveSha256 ?? "",
                ["remote_blob_sha256"] = item.RemoteBlobSha256 ?? item.ArchiveSha256 ?? "",
                ["attachment_count"] = item.AttachmentCount
            };
        }

        private static TicketItem? ReadTicketByIdInternal(SqliteConnection conn, SqliteTransaction tx, string id)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                SELECT id, ticket_number, app, ticket_type, status, priority,
                       title_enc, description_enc, tags_enc, notes_enc,
                       created_at, updated_at, completed_at, killed_at
                FROM tickets WHERE id = @id LIMIT 1;
            ";
            cmd.Parameters.AddWithValue("@id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? MapTicketFromReader(r) : null;
        }

        private static TicketItem? ReadTicketByIdOrNumberInternal(SqliteConnection conn, SqliteTransaction tx, string idOrNumber)
        {
            string normalized = idOrNumber.Trim();
            int parsedNum = 0;
            if (normalized.StartsWith("KT-", StringComparison.OrdinalIgnoreCase))
            {
                int.TryParse(normalized.Substring(3), out parsedNum);
            }
            else
            {
                int.TryParse(normalized, out parsedNum);
            }

            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                SELECT id, ticket_number, app, ticket_type, status, priority,
                       title_enc, description_enc, tags_enc, notes_enc,
                       created_at, updated_at, completed_at, killed_at
                FROM tickets
                WHERE id = @id OR (@num > 0 AND ticket_number = @num)
                LIMIT 1;
            ";
            cmd.Parameters.AddWithValue("@id", normalized);
            cmd.Parameters.AddWithValue("@num", parsedNum);
            using var r = cmd.ExecuteReader();
            return r.Read() ? MapTicketFromReader(r) : null;
        }

        private static ArchivedTicketIndex MapArchivedIndexFromReader(SqliteDataReader reader)
        {
            return new ArchivedTicketIndex
            {
                Id = reader.GetString(0),
                TicketNumber = reader.GetInt32(1),
                App = reader.GetString(2),
                TicketType = reader.GetString(3),
                Status = TicketStatusExtensions.ParseStatus(reader.GetString(4)),
                Priority = TicketPriorityExtensions.ParsePriority(reader.GetString(5)),
                Title = reader.GetString(6),
                CreatedAtUtc = ParseUtcOrNow(reader.GetString(7)),
                ClosedAtUtc = ParseUtcOrNow(reader.GetString(8)),
                ArchivedAtUtc = ParseUtcOrNow(reader.GetString(9)),
                ArchiveFile = reader.GetString(10),
                ArchiveSha256 = reader.GetString(11),
                RemoteBlobSha256 = reader.IsDBNull(12) ? null : reader.GetString(12),
                AttachmentCount = reader.GetInt32(13)
            };
        }

        private static string FormatNoteLine(DateTime utcTime, string body)
        {
            DateTime local = utcTime.Kind == DateTimeKind.Utc ? utcTime.ToLocalTime() : utcTime;
            return $"[{local:yyyy-MM-dd HH:mm}] {body.Trim()}";
        }

        private static string ComputeAttachmentSha256Safe(string? relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return "";
            try
            {
                string full = AttachmentStorageService.GetFullPath(relativePath);
                if (!File.Exists(full)) return "";
                using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sha = SHA256.Create();
                return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
            }
            catch
            {
                return "";
            }
        }

        private static DateTime ParseUtcOrNow(string? iso)
        {
            if (!string.IsNullOrWhiteSpace(iso) &&
                DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt))
            {
                return dt.ToUniversalTime();
            }
            return DateTime.UtcNow;
        }

        private static int CompareLww(DateTime aTime, string aDev, DateTime bTime, string bDev)
        {
            int tCmp = aTime.ToUniversalTime().CompareTo(bTime.ToUniversalTime());
            if (tCmp != 0) return tCmp;
            return string.CompareOrdinal(aDev ?? "", bDev ?? "");
        }

        private static int ParseTicketNumberFromId(string id)
        {
            int dash = id.IndexOf('-');
            if (dash >= 0 && int.TryParse(id.Substring(dash + 1), out int n)) return n;
            return int.TryParse(id, out int n2) ? n2 : 0;
        }

        private static string? GetJsonString(JsonElement obj, string propName)
        {
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(propName, out var prop)) return null;
            return prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
        }
    }

    public class TicketTypeCategory
    {
        public string Name { get; set; } = "";
        public string ColorHex { get; set; } = "#0078D7";
        public int TicketCount { get; set; } = 0;
    }
}
