using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KerkenezTicket.Models;

namespace KerkenezTicket.Services
{
    public sealed class ColdArchiveService
    {
        private readonly TicketDatabaseService _db;
        private readonly ConfigService _config;

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNameCaseInsensitive = true
        };

        public ColdArchiveService(TicketDatabaseService db, ConfigService config)
        {
            _db = db ?? throw new ArgumentNullException(nameof(db));
            _config = config ?? throw new ArgumentNullException(nameof(config));
        }

        public string GetArchiveDirectory()
        {
            string dir = !string.IsNullOrWhiteSpace(_config.Settings.ColdArchiveDirectory)
                ? _config.Settings.ColdArchiveDirectory
                : ConfigService.ArchivesFolder;

            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            return dir;
        }

        public ColdArchiveRunResult RunColdArchive(int? overrideOlderThanDays = null, int? overrideMaxShardMb = null)
        {
            int olderThanDays = overrideOlderThanDays ?? _config.Settings.ColdArchiveAfterDays;
            int maxShardMb = Math.Clamp(overrideMaxShardMb ?? _config.Settings.ColdArchiveMaxShardSizeMb, 1, 250);
            long maxShardBytes = maxShardMb * 1024L * 1024L;

            var candidates = _db.GetColdArchiveCandidates(olderThanDays);
            if (candidates.Count == 0)
            {
                return new ColdArchiveRunResult
                {
                    Success = true,
                    ArchivedCount = 0,
                    Message = $"No Done or Killed tickets older than {olderThanDays} day(s) to archive."
                };
            }

            string archiveDir = GetArchiveDirectory();
            var (currentShardFile, currentShard) = LoadOrInitLatestShard(archiveDir, maxShardBytes);
            var touchedShards = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var batchIndices = new List<(TicketItem Ticket, ColdArchiveEntry Entry, string ShardFile)>();
            var pendingForCurrentShard = new List<ArchivedTicketIndex>();
            var allArchivedIds = new List<string>();

            const long maxEmbedBytes = 25L * 1024L * 1024L;

            foreach (var ticket in candidates)
            {
                var entry = new ColdArchiveEntry
                {
                    Ticket = ticket.Clone(),
                    StructuredNotes = _db.GetStructuredNotes(ticket.Id),
                    ArchivedAtUtc = DateTime.UtcNow
                };

                if (ticket.Attachments != null)
                {
                    foreach (var att in ticket.Attachments)
                    {
                        string fullPath = AttachmentStorageService.GetFullPath(att.StoredRelativePath);
                        string? base64 = null;
                        string? sha = null;
                        if (File.Exists(fullPath))
                        {
                            sha = ComputeFileSha256Hex(fullPath);
                            if (new FileInfo(fullPath).Length <= maxEmbedBytes)
                            {
                                base64 = Convert.ToBase64String(File.ReadAllBytes(fullPath));
                            }
                        }

                        entry.Attachments.Add(new ColdArchiveAttachmentPayload
                        {
                            Id = att.Id,
                            TicketId = att.TicketId,
                            FileName = att.FileName,
                            StoredRelativePath = att.StoredRelativePath,
                            FileSizeBytes = att.FileSizeBytes,
                            CreatedAtUtc = att.CreatedAt,
                            ContentSha256 = sha,
                            Base64Data = base64
                        });
                    }
                }

                // Estimate compressed entry footprint (~55% of JSON UTF8 length) and rotate if shard exceeds limit
                int estimatedEntryBytes = (int)(Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(entry, JsonOptions)) * 0.6);
                string currentShardPath = Path.Combine(archiveDir, currentShardFile);
                long currentOnDisk = File.Exists(currentShardPath) ? new FileInfo(currentShardPath).Length : 0;

                if (currentShard.Entries.Count > 0 && currentOnDisk + estimatedEntryBytes > maxShardBytes)
                {
                    string sha = WriteShardAtomic(currentShardPath, currentShard);
                    touchedShards.Add(currentShardFile);
                    foreach (var p in pendingForCurrentShard)
                    {
                        p.ArchiveSha256 = sha;
                        p.RemoteBlobSha256 = sha;
                    }
                    _db.CommitColdArchiveBatch(pendingForCurrentShard);
                    CleanupTicketAttachments(pendingForCurrentShard);
                    pendingForCurrentShard.Clear();

                    currentShardFile = AllocateNextShardFileName(archiveDir);
                    currentShard = new ColdArchiveShard();
                }

                currentShard.Entries.Add(entry);
                currentShard.UpdatedAtUtc = DateTime.UtcNow;

                DateTime closedAt = ticket.Status == TicketStatus.Done
                    ? (ticket.CompletedAt ?? ticket.UpdatedAt)
                    : (ticket.KilledAt ?? ticket.UpdatedAt);

                pendingForCurrentShard.Add(new ArchivedTicketIndex
                {
                    Id = ticket.Id,
                    TicketNumber = ticket.TicketNumber,
                    App = ticket.App,
                    TicketType = ticket.TicketType,
                    Status = ticket.Status,
                    Priority = ticket.Priority,
                    Title = ticket.Title,
                    CreatedAtUtc = ticket.CreatedAt.ToUniversalTime(),
                    ClosedAtUtc = closedAt.ToUniversalTime(),
                    ArchivedAtUtc = entry.ArchivedAtUtc,
                    ArchiveFile = currentShardFile,
                    AttachmentCount = ticket.AttachmentCount
                });
                allArchivedIds.Add(ticket.Id);
                batchIndices.Add((ticket, entry, currentShardFile));
            }

            if (pendingForCurrentShard.Count > 0)
            {
                string finalPath = Path.Combine(archiveDir, currentShardFile);
                string sha = WriteShardAtomic(finalPath, currentShard);
                touchedShards.Add(currentShardFile);
                foreach (var p in pendingForCurrentShard)
                {
                    p.ArchiveSha256 = sha;
                    p.RemoteBlobSha256 = sha;
                }
                _db.CommitColdArchiveBatch(pendingForCurrentShard);
                CleanupTicketAttachments(pendingForCurrentShard);
            }

            return new ColdArchiveRunResult
            {
                Success = true,
                ArchivedCount = allArchivedIds.Count,
                ArchivedTicketIds = allArchivedIds,
                ShardFilesTouched = touchedShards.ToList(),
                Message = $"Archived {allArchivedIds.Count} ticket(s) into {touchedShards.Count} shard(s)."
            };
        }

        public async Task<ColdArchivePullResult> PullArchivedTicketAsync(
            string idOrNumber,
            SyncService? syncService = null,
            CancellationToken cancellationToken = default)
        {
            var idx = _db.GetArchivedTicketIndex(idOrNumber);
            if (idx == null)
            {
                return new ColdArchivePullResult
                {
                    Success = false,
                    Message = $"Archived ticket not found: {idOrNumber}"
                };
            }

            string archiveDir = GetArchiveDirectory();
            string shardPath = Path.Combine(archiveDir, idx.ArchiveFile);
            bool pulledFromRemote = false;

            if (!File.Exists(shardPath))
            {
                string? remoteSha = !string.IsNullOrWhiteSpace(idx.RemoteBlobSha256)
                    ? idx.RemoteBlobSha256
                    : idx.ArchiveSha256;

                if (syncService != null && !string.IsNullOrWhiteSpace(remoteSha))
                {
                    bool downloaded = await syncService.DownloadBlobToFileAsync(remoteSha, shardPath, cancellationToken).ConfigureAwait(false);
                    if (downloaded)
                    {
                        pulledFromRemote = true;
                    }
                }
            }

            if (!File.Exists(shardPath))
            {
                return new ColdArchivePullResult
                {
                    Success = false,
                    Index = idx,
                    Message = $"Cold archive shard '{idx.ArchiveFile}' was not found locally{(syncService == null ? " (and remote sync is not configured)" : " or on the remote hub")}."
                };
            }

            if (!string.IsNullOrWhiteSpace(idx.ArchiveSha256))
            {
                string actualSha = ComputeFileSha256Hex(shardPath);
                if (!string.Equals(actualSha, idx.ArchiveSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return new ColdArchivePullResult
                    {
                        Success = false,
                        Index = idx,
                        Message = $"Archive shard integrity check failed for {idx.ArchiveFile}."
                    };
                }
            }

            var shard = ReadShard(shardPath);
            var entry = shard?.Entries.FirstOrDefault(e =>
                string.Equals(e.Ticket.Id, idx.Id, StringComparison.OrdinalIgnoreCase) ||
                e.Ticket.TicketNumber == idx.TicketNumber);

            if (entry == null)
            {
                return new ColdArchivePullResult
                {
                    Success = false,
                    Index = idx,
                    Message = $"Ticket {idx.Id} was not found inside shard '{idx.ArchiveFile}'."
                };
            }

            return new ColdArchivePullResult
            {
                Success = true,
                Index = idx,
                Entry = entry,
                PulledFromRemote = pulledFromRemote,
                Message = $"Loaded archived ticket {idx.Id} from {idx.ArchiveFile}."
            };
        }

        public async Task<ColdArchivePullResult> RestoreArchivedTicketAsync(
            string idOrNumber,
            SyncService? syncService = null,
            CancellationToken cancellationToken = default)
        {
            var pull = await PullArchivedTicketAsync(idOrNumber, syncService, cancellationToken).ConfigureAwait(false);
            if (!pull.Success || pull.Entry == null || pull.Index == null)
            {
                return pull;
            }

            var restoredAttachments = new List<TicketAttachment>();
            foreach (var attPayload in pull.Entry.Attachments)
            {
                if (!string.IsNullOrWhiteSpace(attPayload.Base64Data) && !string.IsNullOrWhiteSpace(attPayload.StoredRelativePath))
                {
                    string fullPath = AttachmentStorageService.GetFullPath(attPayload.StoredRelativePath);
                    string? dir = Path.GetDirectoryName(fullPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    byte[] bytes = Convert.FromBase64String(attPayload.Base64Data);
                    File.WriteAllBytes(fullPath, bytes);
                }

                restoredAttachments.Add(new TicketAttachment
                {
                    Id = attPayload.Id,
                    TicketId = pull.Entry.Ticket.Id,
                    FileName = attPayload.FileName,
                    StoredRelativePath = attPayload.StoredRelativePath,
                    FileSizeBytes = attPayload.FileSizeBytes,
                    CreatedAt = attPayload.CreatedAtUtc
                });
            }

            _db.RestoreTicketFromColdArchive(pull.Entry.Ticket, restoredAttachments, pull.Entry.StructuredNotes);

            return new ColdArchivePullResult
            {
                Success = true,
                Index = pull.Index,
                Entry = pull.Entry,
                PulledFromRemote = pull.PulledFromRemote,
                Message = $"Restored {pull.Entry.Ticket.FormattedId} back to active database."
            };
        }

        private static (string FileName, ColdArchiveShard Shard) LoadOrInitLatestShard(string archiveDir, long maxShardBytes)
        {
            var existing = Directory.GetFiles(archiveDir, "archive_*.ktarchive.gz")
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (existing.Count > 0)
            {
                string latestName = existing[^1]!;
                string latestPath = Path.Combine(archiveDir, latestName);
                long size = new FileInfo(latestPath).Length;
                if (size < (long)(maxShardBytes * 0.85))
                {
                    try
                    {
                        var shard = ReadShard(latestPath);
                        if (shard != null)
                        {
                            return (latestName, shard);
                        }
                    }
                    catch { }
                }
            }

            string nextName = AllocateNextShardFileName(archiveDir);
            return (nextName, new ColdArchiveShard());
        }

        private static string AllocateNextShardFileName(string archiveDir)
        {
            int maxNum = 0;
            foreach (string path in Directory.GetFiles(archiveDir, "archive_*.ktarchive.gz"))
            {
                string name = Path.GetFileName(path);
                if (name.StartsWith("archive_", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(".ktarchive.gz", StringComparison.OrdinalIgnoreCase))
                {
                    string middle = name.Substring("archive_".Length, name.Length - "archive_".Length - ".ktarchive.gz".Length);
                    if (int.TryParse(middle, out int n) && n > maxNum)
                    {
                        maxNum = n;
                    }
                }
            }
            return $"archive_{maxNum + 1:D4}.ktarchive.gz";
        }

        private static ColdArchiveShard? ReadShard(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var sr = new StreamReader(gz, Encoding.UTF8);
            string json = sr.ReadToEnd();
            return JsonSerializer.Deserialize<ColdArchiveShard>(json, JsonOptions);
        }

        private static string WriteShardAtomic(string path, ColdArchiveShard shard)
        {
            string tmp = path + ".tmp";
            string json = JsonSerializer.Serialize(shard, JsonOptions);
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
            using (var sw = new StreamWriter(gz, new UTF8Encoding(false)))
            {
                sw.Write(json);
            }

            File.Move(tmp, path, overwrite: true);
            return ComputeFileSha256Hex(path);
        }

        private static void CleanupTicketAttachments(List<ArchivedTicketIndex> indices)
        {
            foreach (var idx in indices)
            {
                AttachmentStorageService.DeleteTicketAttachmentsFolder(idx.Id);
            }
        }

        internal static string ComputeFileSha256Hex(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
        }
    }
}
