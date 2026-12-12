using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KerkenezTicket.Models;

namespace KerkenezTicket.Services
{
    public sealed class SyncService
    {
        private static readonly SemaphoreSlim SyncLock = new SemaphoreSlim(1, 1);

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };

        private readonly TicketDatabaseService _db;
        private readonly ConfigService _config;
        private readonly string _localAccountId;

        public SyncService(TicketDatabaseService db, ConfigService config, string? localAccountId = null)
        {
            _db = db ?? throw new ArgumentNullException(nameof(db));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _localAccountId = string.IsNullOrWhiteSpace(localAccountId)
                ? AccountService.ActiveAccountId
                : localAccountId.Trim().ToLowerInvariant();
        }

        private string RemoteAccountId
        {
            get
            {
                string raw = _config.Settings.Sync?.RemoteAccountId ?? "";
                return string.IsNullOrWhiteSpace(raw) ? _localAccountId : raw.Trim().ToLowerInvariant();
            }
        }

        public async Task<(bool Ok, SyncHubInfo? Info, long LatencyMs, string Message)> TestConnectionAsync(CancellationToken cancellationToken = default)
        {
            var sync = _config.Settings.Sync ?? new SyncSettings();
            if (string.IsNullOrWhiteSpace(sync.ServerBaseUrl))
            {
                return (false, null, 0, "Sync Server URL is not configured.");
            }

            if (!TryBuildEndpointUrl(sync.ServerBaseUrl, "/v1/info", out string? url, out string? urlErr))
            {
                return (false, null, 0, urlErr!);
            }

            var sw = Stopwatch.StartNew();
            try
            {
                using var client = CreateHttpClient(sync);
                var secrets = AccountSecretStore.LoadSecrets(_localAccountId);
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                AttachAuthHeaders(req, sync, secrets);

                using var resp = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
                sw.Stop();

                string body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    return (false, null, sw.ElapsedMilliseconds, $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}: {ExtractErrorText(body)}");
                }

                var info = JsonSerializer.Deserialize<SyncHubInfo>(body, JsonOptions);
                if (info == null || !string.Equals(info.Protocol, "kt-sync/1", StringComparison.OrdinalIgnoreCase))
                {
                    return (false, info, sw.ElapsedMilliseconds, $"Unsupported or invalid sync hub protocol '{info?.Protocol ?? "unknown"}' (expected 'kt-sync/1').");
                }

                return (true, info, sw.ElapsedMilliseconds, $"Connected to {info.ServerName} ({info.Protocol}, v{info.Version}) in {sw.ElapsedMilliseconds} ms.");
            }
            catch (Exception ex)
            {
                sw.Stop();
                return (false, null, sw.ElapsedMilliseconds, $"Connection failed: {ex.Message}");
            }
        }

        public async Task<SyncRunResult> SyncNowAsync(bool ignoreEnabledFlag = false, CancellationToken cancellationToken = default)
        {
            var sync = _config.Settings.Sync ?? new SyncSettings();
            if (!ignoreEnabledFlag && !sync.Enabled)
            {
                return new SyncRunResult
                {
                    Success = false,
                    Message = "Remote sync is disabled for this account."
                };
            }

            if (string.IsNullOrWhiteSpace(sync.ServerBaseUrl))
            {
                return new SyncRunResult
                {
                    Success = false,
                    Message = "Sync Server URL is not configured."
                };
            }

            if (!TryBuildEndpointUrl(sync.ServerBaseUrl, "", out string? normalizedBase, out string? baseErr))
            {
                return new SyncRunResult { Success = false, Message = baseErr! };
            }

            await SyncLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                _db.RecordSyncOutbox = sync.Enabled || ignoreEnabledFlag;
                _db.LocalDeviceId = string.IsNullOrWhiteSpace(sync.DeviceId) ? "local" : sync.DeviceId;

                string remoteAcct = RemoteAccountId;
                string targetKey = ComputeShortHash($"{normalizedBase}|{remoteAcct}");
                string cursorKey = $"cursor_{targetKey}";

                _db.EnqueueBaselineSnapshotIfNeeded(targetKey);

                using var client = CreateHttpClient(sync);
                var secrets = AccountSecretStore.LoadSecrets(_localAccountId);

                int pushedCount = 0;
                int pulledCount = 0;
                int blobsUploaded = 0;
                int blobsDownloaded = 0;

                // 1. Upload referenced blobs & push pending deltas
                long maxAttachmentBytes = Math.Clamp(sync.MaxAttachmentSyncMb, 1, 250) * 1024L * 1024L;

                while (true)
                {
                    var batch = _db.GetPendingOutbox(100);
                    if (batch.Count == 0) break;

                    foreach (var delta in batch)
                    {
                        if (string.Equals(delta.EntityType, "attachment", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(delta.Op, "add", StringComparison.OrdinalIgnoreCase) &&
                            sync.SyncAttachments)
                        {
                            string? sha = GetPayloadString(delta.Payload, "content_sha256");
                            string? relPath = GetPayloadString(delta.Payload, "stored_path");
                            if (!string.IsNullOrWhiteSpace(sha) && !string.IsNullOrWhiteSpace(relPath))
                            {
                                string fullPath = AttachmentStorageService.GetFullPath(relPath);
                                if (File.Exists(fullPath) && new FileInfo(fullPath).Length <= maxAttachmentBytes)
                                {
                                    bool uploaded = await UploadBlobIfMissingInternalAsync(client, normalizedBase!, remoteAcct, sync, secrets, sha, fullPath, cancellationToken).ConfigureAwait(false);
                                    if (uploaded) blobsUploaded++;
                                }
                            }
                        }
                        else if (string.Equals(delta.EntityType, "archive", StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(delta.Op, "record", StringComparison.OrdinalIgnoreCase) &&
                                 _config.Settings.ColdArchiveSyncToRemote)
                        {
                            string? sha = GetPayloadString(delta.Payload, "remote_blob_sha256") ?? GetPayloadString(delta.Payload, "archive_sha256");
                            string? archiveFile = GetPayloadString(delta.Payload, "archive_file");
                            if (!string.IsNullOrWhiteSpace(sha) && !string.IsNullOrWhiteSpace(archiveFile))
                            {
                                string archiveDir = !string.IsNullOrWhiteSpace(_config.Settings.ColdArchiveDirectory)
                                    ? _config.Settings.ColdArchiveDirectory
                                    : ConfigService.ArchivesFolder;
                                string fullArchivePath = Path.Combine(archiveDir, archiveFile);
                                if (File.Exists(fullArchivePath))
                                {
                                    bool uploaded = await UploadBlobIfMissingInternalAsync(client, normalizedBase!, remoteAcct, sync, secrets, sha, fullArchivePath, cancellationToken).ConfigureAwait(false);
                                    if (uploaded) blobsUploaded++;
                                }
                            }
                        }
                    }

                    string pushUrl = $"{normalizedBase}/v1/accounts/{Uri.EscapeDataString(remoteAcct)}/sync/push";
                    var pushReq = new SyncPushRequest
                    {
                        DeviceId = _db.LocalDeviceId,
                        Changes = batch
                    };

                    using var httpReq = new HttpRequestMessage(HttpMethod.Post, pushUrl);
                    AttachAuthHeaders(httpReq, sync, secrets);
                    httpReq.Content = new StringContent(JsonSerializer.Serialize(pushReq, JsonOptions), Encoding.UTF8, "application/json");

                    using var pushResp = await client.SendAsync(httpReq, cancellationToken).ConfigureAwait(false);
                    string pushBody = await pushResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    if (!pushResp.IsSuccessStatusCode)
                    {
                        string errMsg = $"Push failed (HTTP {(int)pushResp.StatusCode}): {ExtractErrorText(pushBody)}";
                        _db.SetSyncState("last_sync_error", errMsg);
                        return new SyncRunResult
                        {
                            Success = false,
                            PushedCount = pushedCount,
                            PulledCount = pulledCount,
                            BlobsUploaded = blobsUploaded,
                            BlobsDownloaded = blobsDownloaded,
                            Message = errMsg
                        };
                    }

                    _db.MarkOutboxPushed(batch.Select(c => c.ChangeId));
                    pushedCount += batch.Count;
                }

                // 2. Pull remote deltas incrementally
                long cursor = long.TryParse(_db.GetSyncState(cursorKey), out long parsedCursor) ? parsedCursor : 0;

                while (true)
                {
                    string pullUrl = $"{normalizedBase}/v1/accounts/{Uri.EscapeDataString(remoteAcct)}/sync/pull?cursor={cursor}&limit=200";
                    using var pullReq = new HttpRequestMessage(HttpMethod.Get, pullUrl);
                    AttachAuthHeaders(pullReq, sync, secrets);

                    using var pullResp = await client.SendAsync(pullReq, cancellationToken).ConfigureAwait(false);
                    string pullBody = await pullResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    if (!pullResp.IsSuccessStatusCode)
                    {
                        string errMsg = $"Pull failed (HTTP {(int)pullResp.StatusCode}): {ExtractErrorText(pullBody)}";
                        _db.SetSyncState("last_sync_error", errMsg);
                        return new SyncRunResult
                        {
                            Success = false,
                            PushedCount = pushedCount,
                            PulledCount = pulledCount,
                            BlobsUploaded = blobsUploaded,
                            BlobsDownloaded = blobsDownloaded,
                            Cursor = cursor,
                            Message = errMsg
                        };
                    }

                    var page = JsonSerializer.Deserialize<SyncPullResponse>(pullBody, JsonOptions);
                    if (page == null)
                    {
                        break;
                    }

                    foreach (var delta in page.Changes)
                    {
                        bool applied = _db.ApplyRemoteDelta(delta, out string? missingSha, out string? missingRelPath);
                        if (applied)
                        {
                            pulledCount++;
                        }

                        if (sync.SyncAttachments &&
                            !string.IsNullOrWhiteSpace(missingSha) &&
                            !string.IsNullOrWhiteSpace(missingRelPath))
                        {
                            string destPath = AttachmentStorageService.GetFullPath(missingRelPath);
                            bool downloaded = await DownloadBlobInternalAsync(client, normalizedBase!, remoteAcct, sync, secrets, missingSha, destPath, cancellationToken).ConfigureAwait(false);
                            if (downloaded)
                            {
                                blobsDownloaded++;
                            }
                        }
                    }

                    if (page.NextCursor > cursor)
                    {
                        cursor = page.NextCursor;
                        _db.SetSyncState(cursorKey, cursor.ToString());
                    }

                    if (!page.HasMore || page.Changes.Count == 0)
                    {
                        break;
                    }
                }

                _db.SetSyncState("last_sync_at", DateTime.UtcNow.ToString("o"));
                _db.SetSyncState("last_sync_error", "");

                return new SyncRunResult
                {
                    Success = true,
                    PushedCount = pushedCount,
                    PulledCount = pulledCount,
                    BlobsUploaded = blobsUploaded,
                    BlobsDownloaded = blobsDownloaded,
                    Cursor = cursor,
                    Message = $"Sync complete: pushed {pushedCount}, pulled {pulledCount} (cursor={cursor})."
                };
            }
            catch (Exception ex)
            {
                _db.SetSyncState("last_sync_error", ex.Message);
                return new SyncRunResult
                {
                    Success = false,
                    Message = $"Sync failed: {ex.Message}"
                };
            }
            finally
            {
                SyncLock.Release();
            }
        }

        public async Task<bool> UploadBlobIfMissingAsync(string sha256, string localFilePath, CancellationToken cancellationToken = default)
        {
            var sync = _config.Settings.Sync ?? new SyncSettings();
            if (string.IsNullOrWhiteSpace(sync.ServerBaseUrl) || !File.Exists(localFilePath)) return false;
            if (!TryBuildEndpointUrl(sync.ServerBaseUrl, "", out string? normalizedBase, out _)) return false;

            using var client = CreateHttpClient(sync);
            var secrets = AccountSecretStore.LoadSecrets(_localAccountId);
            return await UploadBlobIfMissingInternalAsync(client, normalizedBase!, RemoteAccountId, sync, secrets, sha256, localFilePath, cancellationToken).ConfigureAwait(false);
        }

        public async Task<bool> DownloadBlobToFileAsync(string sha256, string destinationPath, CancellationToken cancellationToken = default)
        {
            var sync = _config.Settings.Sync ?? new SyncSettings();
            if (string.IsNullOrWhiteSpace(sync.ServerBaseUrl)) return false;
            if (!TryBuildEndpointUrl(sync.ServerBaseUrl, "", out string? normalizedBase, out _)) return false;

            using var client = CreateHttpClient(sync);
            var secrets = AccountSecretStore.LoadSecrets(_localAccountId);
            return await DownloadBlobInternalAsync(client, normalizedBase!, RemoteAccountId, sync, secrets, sha256, destinationPath, cancellationToken).ConfigureAwait(false);
        }

        private static async Task<bool> UploadBlobIfMissingInternalAsync(
            HttpClient client,
            string normalizedBase,
            string remoteAccountId,
            SyncSettings sync,
            AccountSecrets secrets,
            string sha256,
            string localFilePath,
            CancellationToken ct)
        {
            string cleanSha = sha256.Trim().ToLowerInvariant();
            string blobUrl = $"{normalizedBase}/v1/accounts/{Uri.EscapeDataString(remoteAccountId)}/blobs/{cleanSha}";

            using (var headReq = new HttpRequestMessage(HttpMethod.Head, blobUrl))
            {
                AttachAuthHeaders(headReq, sync, secrets);
                using var headResp = await client.SendAsync(headReq, ct).ConfigureAwait(false);
                if (headResp.IsSuccessStatusCode)
                {
                    return false;
                }
            }

            using var fs = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var putReq = new HttpRequestMessage(HttpMethod.Put, blobUrl);
            AttachAuthHeaders(putReq, sync, secrets);
            var content = new StreamContent(fs);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Headers.ContentLength = fs.Length;
            putReq.Content = content;

            using var putResp = await client.SendAsync(putReq, ct).ConfigureAwait(false);
            return putResp.IsSuccessStatusCode;
        }

        private static async Task<bool> DownloadBlobInternalAsync(
            HttpClient client,
            string normalizedBase,
            string remoteAccountId,
            SyncSettings sync,
            AccountSecrets secrets,
            string sha256,
            string destinationPath,
            CancellationToken ct)
        {
            string cleanSha = sha256.Trim().ToLowerInvariant();
            string blobUrl = $"{normalizedBase}/v1/accounts/{Uri.EscapeDataString(remoteAccountId)}/blobs/{cleanSha}";

            using var getReq = new HttpRequestMessage(HttpMethod.Get, blobUrl);
            AttachAuthHeaders(getReq, sync, secrets);
            using var resp = await client.SendAsync(getReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return false;
            }

            string? dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmp = destinationPath + $".{Guid.NewGuid():N}.download";
            try
            {
                await using (var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                await using (var outFs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    await netStream.CopyToAsync(outFs, ct).ConfigureAwait(false);
                }

                string actualSha = ColdArchiveService.ComputeFileSha256Hex(tmp);
                if (!string.Equals(actualSha, cleanSha, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(tmp); } catch { }
                    return false;
                }

                File.Move(tmp, destinationPath, overwrite: true);
                return true;
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                return false;
            }
        }

        private static HttpClient CreateHttpClient(SyncSettings sync)
        {
            var handler = new HttpClientHandler();
            string normalizedPin = NormalizeThumbprint(sync.PinnedServerCertSha256);

            if (!string.IsNullOrEmpty(normalizedPin))
            {
                handler.ServerCertificateCustomValidationCallback = (msg, cert, chain, errors) =>
                {
                    if (cert == null) return false;
                    string actual = Convert.ToHexString(cert.GetCertHash(HashAlgorithmName.SHA256)).ToLowerInvariant();
                    return string.Equals(actual, normalizedPin, StringComparison.OrdinalIgnoreCase);
                };
            }
            else if (sync.AllowInsecureTls)
            {
                handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
            }

            return new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(Math.Clamp(sync.TimeoutSeconds, 3, 120))
            };
        }

        private static void AttachAuthHeaders(HttpRequestMessage req, SyncSettings sync, AccountSecrets secrets)
        {
            req.Headers.TryAddWithoutValidation("User-Agent", "KerkenezTicket/1.0");
            string mode = (sync.AuthMode ?? "bearer").Trim().ToLowerInvariant();

            if (mode == "bearer" && !string.IsNullOrWhiteSpace(secrets.SyncBearerToken))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secrets.SyncBearerToken.Trim());
            }
            else if (mode == "header" &&
                     !string.IsNullOrWhiteSpace(secrets.CustomAuthHeaderName) &&
                     !string.IsNullOrWhiteSpace(secrets.CustomAuthHeaderValue))
            {
                req.Headers.TryAddWithoutValidation(secrets.CustomAuthHeaderName.Trim(), secrets.CustomAuthHeaderValue.Trim());
            }
        }

        private static bool TryBuildEndpointUrl(string serverBaseUrl, string suffix, out string? fullUrl, out string? error)
        {
            fullUrl = null;
            error = null;

            string raw = (serverBaseUrl ?? "").Trim().TrimEnd('/');
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                error = $"Invalid Sync Server URL '{serverBaseUrl}'. Must start with http:// or https://.";
                return false;
            }

            fullUrl = raw + suffix;
            return true;
        }

        private static string NormalizeThumbprint(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            return raw.Replace(":", "").Replace(" ", "").Trim().ToLowerInvariant();
        }

        private static string ComputeShortHash(string value)
        {
            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
            return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
        }

        private static string ExtractErrorText(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("error", out var errProp) &&
                    errProp.ValueKind == JsonValueKind.String)
                {
                    return errProp.GetString() ?? body;
                }
            }
            catch { }
            return body.Length > 200 ? body[..200] + "..." : body;
        }

        private static string? GetPayloadString(JsonElement payload, string name)
        {
            if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty(name, out var prop)) return null;
            return prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
        }
    }
}
