using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KerkenezTicket.Services
{
    public enum CliInstallStatus
    {
        UpToDate,
        Installed,
        Downloaded,
        Migrated,
        LockedUpdatePending,
        LegacyCleanupPending,
        SourceNotFound,
        ChecksumMismatch,
        NetworkError,
        PathAdded,
        PathRemoved,
        Removed,
        Cancelled,
        PathRegistrationFailed,
        Error
    }

    public sealed class CliInstallResult
    {
        public bool Success { get; init; }
        public CliInstallStatus Status { get; init; }
        public bool IsLocked { get; init; }
        public bool LegacyCleanupPending { get; init; }
        public string ExecutablePath { get; init; } = "";
        public string Message { get; init; } = "";
    }

    internal sealed class CliInstallEnvironment
    {
        public required string BinDirectory { get; init; }
        public required string LegacyDirectory { get; init; }
        public string? SourceCliOverride { get; init; }
        public required Func<string> GetUserPath { get; init; }
        public required Action<string> SetUserPath { get; init; }
        public required Action BroadcastEnvChange { get; init; }

        public static CliInstallEnvironment Default => new()
        {
            BinDirectory = CliInstallerService.CliInstallDirectory,
            LegacyDirectory = CliInstallerService.LegacyCliInstallDirectory,
            SourceCliOverride = null,
            GetUserPath = () => Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "",
            SetUserPath = p => Environment.SetEnvironmentVariable("PATH", p, EnvironmentVariableTarget.User),
            BroadcastEnvChange = CliInstallerService.BroadcastEnvironmentChange
        };
    }

    public static class CliInstallerService
    {
        public const string GitHubLatestReleaseApiUrl = "https://api.github.com/repos/KerkenezDev/KerkenezTicket/releases/latest";
        private const string GitHubUserAgent = "KerkenezTicket/1.0";

        private static readonly string[] KticketOwnedFileNames =
        {
            "kticket.exe",
            "kticket.cmd",
            "kticket.dll",
            "kticket.pdb",
            "kticket.deps.json",
            "kticket.runtimeconfig.json"
        };

        private static readonly JsonSerializerOptions IndentedJsonOptions = new()
        {
            WriteIndented = true
        };

        public static string CliInstallDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Kerkenez", "bin");

        public static string LegacyCliInstallDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Kerkenez", "ticket");

        public static string CliExecutablePath => Path.Combine(CliInstallDirectory, "kticket.exe");
        public static string CliCmdPath => Path.Combine(CliInstallDirectory, "kticket.cmd");

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint Msg,
            UIntPtr wParam,
            string lParam,
            uint fuFlags,
            uint uTimeout,
            out UIntPtr lpdwResult);

        private const int HWND_BROADCAST = 0xffff;
        private const uint WM_SETTINGCHANGE = 0x001A;
        private const uint SMTO_ABORTIFHUNG = 0x0002;

        public static bool IsCliInstalled()
        {
            return File.Exists(CliExecutablePath);
        }

        public static bool IsPathRegistered()
        {
            return IsPathEntryPresent(
                Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "",
                CliInstallDirectory);
        }

        public static bool HasAnyCliArtifacts()
        {
            string userPath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "";
            return IsCliInstalled()
                || IsPathEntryPresent(userPath, CliInstallDirectory)
                || Directory.Exists(LegacyCliInstallDirectory)
                || IsPathEntryPresent(userPath, LegacyCliInstallDirectory);
        }

        public static string GetMcpConfigJson(bool? useFullPath = null)
        {
            bool resolveFullPath = useFullPath ?? !IsPathRegistered();
            string command = resolveFullPath ? CliExecutablePath : "kticket";
            var payload = new
            {
                mcpServers = new
                {
                    kticket = new
                    {
                        command,
                        args = new[] { "--mcp" }
                    }
                }
            };
            return JsonSerializer.Serialize(payload, IndentedJsonOptions);
        }

        public static Task<CliInstallResult> DownloadAndInstallCliAsync(
            IProgress<string>? statusProgress = null,
            CancellationToken cancellationToken = default)
        {
            return DownloadAndInstallCliAsync(statusProgress, cancellationToken, null, null);
        }

        internal static async Task<CliInstallResult> DownloadAndInstallCliAsync(
            IProgress<string>? statusProgress,
            CancellationToken cancellationToken,
            HttpClient? httpClient,
            CliInstallEnvironment? env)
        {
            env ??= CliInstallEnvironment.Default;
            string binExePath = Path.Combine(env.BinDirectory, "kticket.exe");
            string tempDownloadPath = Path.Combine(env.BinDirectory, $"kticket.exe.{Guid.NewGuid():N}.download");
            bool ownsClient = httpClient == null;
            HttpClient client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(2) };

            try
            {
                statusProgress?.Report("Querying latest GitHub release...");
                using var releaseReq = new HttpRequestMessage(HttpMethod.Get, GitHubLatestReleaseApiUrl);
                releaseReq.Headers.TryAddWithoutValidation("User-Agent", GitHubUserAgent);
                releaseReq.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

                using var releaseResp = await client.SendAsync(releaseReq, cancellationToken).ConfigureAwait(false);
                if (!releaseResp.IsSuccessStatusCode)
                {
                    return new CliInstallResult
                    {
                        Success = false,
                        Status = CliInstallStatus.NetworkError,
                        ExecutablePath = binExePath,
                        Message = $"GitHub Release check failed (HTTP {(int)releaseResp.StatusCode} {releaseResp.ReasonPhrase})."
                    };
                }

                string releaseJson = await releaseResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(releaseJson);
                JsonElement root = doc.RootElement;

                string tagName = root.TryGetProperty("tag_name", out var tagProp) && tagProp.ValueKind == JsonValueKind.String
                    ? (tagProp.GetString() ?? "latest")
                    : "latest";

                if (!root.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
                {
                    return new CliInstallResult
                    {
                        Success = false,
                        Status = CliInstallStatus.SourceNotFound,
                        ExecutablePath = binExePath,
                        Message = $"Release {tagName} has no downloadable assets."
                    };
                }

                string? exeUrl = null;
                string? exeDigest = null;
                string? preferredChecksumUrl = null;
                string? fallbackChecksumUrl = null;

                foreach (var asset in assetsProp.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out var nProp) && nProp.ValueKind == JsonValueKind.String
                        ? (nProp.GetString() ?? "")
                        : "";
                    string url = asset.TryGetProperty("browser_download_url", out var uProp) && uProp.ValueKind == JsonValueKind.String
                        ? (uProp.GetString() ?? "")
                        : "";

                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                    {
                        continue;
                    }

                    if (string.Equals(name, "kticket.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        exeUrl = url;
                        if (asset.TryGetProperty("digest", out var dProp) && dProp.ValueKind == JsonValueKind.String)
                        {
                            exeDigest = dProp.GetString();
                        }
                    }
                    else if (string.Equals(name, "kticket.exe.sha256", StringComparison.OrdinalIgnoreCase))
                    {
                        preferredChecksumUrl = url;
                    }
                    else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(name, "checksums.txt", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(name, "SHA256SUMS", StringComparison.OrdinalIgnoreCase))
                    {
                        fallbackChecksumUrl ??= url;
                    }
                }

                if (string.IsNullOrWhiteSpace(exeUrl))
                {
                    return new CliInstallResult
                    {
                        Success = false,
                        Status = CliInstallStatus.SourceNotFound,
                        ExecutablePath = binExePath,
                        Message = $"Release {tagName} does not include kticket.exe."
                    };
                }

                // Resolve published SHA-256 checksum before accepting any binary
                string? expectedSha256 = null;
                string? checksumUrl = preferredChecksumUrl ?? fallbackChecksumUrl;
                if (!string.IsNullOrWhiteSpace(checksumUrl))
                {
                    statusProgress?.Report("Fetching published SHA-256 checksum...");
                    using var sumReq = new HttpRequestMessage(HttpMethod.Get, checksumUrl);
                    sumReq.Headers.TryAddWithoutValidation("User-Agent", GitHubUserAgent);
                    using var sumResp = await client.SendAsync(sumReq, cancellationToken).ConfigureAwait(false);
                    if (sumResp.IsSuccessStatusCode)
                    {
                        string sumContent = await sumResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                        if (TryParseSha256ForFile(sumContent, "kticket.exe", out string parsed))
                        {
                            expectedSha256 = parsed;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(expectedSha256) &&
                    !string.IsNullOrWhiteSpace(exeDigest) &&
                    exeDigest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                {
                    string candidate = exeDigest.Substring("sha256:".Length).Trim();
                    if (IsSha256Hex(candidate))
                    {
                        expectedSha256 = candidate.ToLowerInvariant();
                    }
                }

                if (string.IsNullOrWhiteSpace(expectedSha256))
                {
                    return new CliInstallResult
                    {
                        Success = false,
                        Status = CliInstallStatus.ChecksumMismatch,
                        ExecutablePath = binExePath,
                        Message = $"Release {tagName} does not provide a published SHA-256 checksum for kticket.exe. Download aborted."
                    };
                }

                if (!Directory.Exists(env.BinDirectory))
                {
                    Directory.CreateDirectory(env.BinDirectory);
                }

                statusProgress?.Report($"Downloading kticket.exe ({tagName})...");
                using (var exeReq = new HttpRequestMessage(HttpMethod.Get, exeUrl))
                {
                    exeReq.Headers.TryAddWithoutValidation("User-Agent", GitHubUserAgent);
                    using var exeResp = await client.SendAsync(exeReq, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                    if (!exeResp.IsSuccessStatusCode)
                    {
                        return new CliInstallResult
                        {
                            Success = false,
                            Status = CliInstallStatus.NetworkError,
                            ExecutablePath = binExePath,
                            Message = $"Failed to download kticket.exe (HTTP {(int)exeResp.StatusCode} {exeResp.ReasonPhrase})."
                        };
                    }

                    long? totalBytes = exeResp.Content.Headers.ContentLength;
                    await using var netStream = await exeResp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    await using (var fs = new FileStream(tempDownloadPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    {
                        byte[] buffer = new byte[81920];
                        long totalRead = 0;
                        int lastPercent = -1;
                        int read;
                        while ((read = await netStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            totalRead += read;
                            if (totalBytes.HasValue && totalBytes.Value > 0)
                            {
                                int pct = (int)Math.Clamp((totalRead * 100L) / totalBytes.Value, 0, 100);
                                if (pct != lastPercent && (pct % 10 == 0 || pct == 100))
                                {
                                    lastPercent = pct;
                                    statusProgress?.Report($"Downloading kticket.exe ({tagName})... {pct}%");
                                }
                            }
                        }
                    }
                }

                statusProgress?.Report("Verifying SHA-256 checksum...");
                string actualSha256 = Convert.ToHexString(ComputeFileSha256(tempDownloadPath)).ToLowerInvariant();
                if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDeleteFileQuietly(tempDownloadPath);
                    return new CliInstallResult
                    {
                        Success = false,
                        Status = CliInstallStatus.ChecksumMismatch,
                        ExecutablePath = binExePath,
                        Message = $"SHA-256 verification failed for kticket.exe (expected {expectedSha256[..12]}..., got {actualSha256[..12]}...). File was discarded."
                    };
                }

                try
                {
                    File.Move(tempDownloadPath, binExePath, overwrite: true);
                }
                catch (Exception ex) when (IsFileLockException(ex))
                {
                    TryDeleteFileQuietly(tempDownloadPath);
                    return new CliInstallResult
                    {
                        Success = false,
                        Status = CliInstallStatus.LockedUpdatePending,
                        IsLocked = true,
                        ExecutablePath = binExePath,
                        Message = "kticket.exe is currently in use by a running AI agent or MCP process. Close it and try again."
                    };
                }

                CleanupStaleCompanionFilesInBin(env.BinDirectory, keepExe: true);

                return new CliInstallResult
                {
                    Success = true,
                    Status = CliInstallStatus.Downloaded,
                    ExecutablePath = binExePath,
                    Message = $"Installed kticket.exe ({tagName}) and verified SHA-256 ({actualSha256[..12]}...)."
                };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                TryDeleteFileQuietly(tempDownloadPath);
                return new CliInstallResult
                {
                    Success = false,
                    Status = CliInstallStatus.Cancelled,
                    ExecutablePath = binExePath,
                    Message = "CLI download cancelled."
                };
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is JsonException)
            {
                TryDeleteFileQuietly(tempDownloadPath);
                return new CliInstallResult
                {
                    Success = false,
                    Status = CliInstallStatus.NetworkError,
                    ExecutablePath = binExePath,
                    Message = $"Could not download kticket.exe from GitHub: {ex.Message}"
                };
            }
            catch (Exception ex)
            {
                TryDeleteFileQuietly(tempDownloadPath);
                return new CliInstallResult
                {
                    Success = false,
                    Status = CliInstallStatus.Error,
                    ExecutablePath = binExePath,
                    Message = $"Failed to install kticket.exe: {ex.Message}"
                };
            }
            finally
            {
                if (ownsClient)
                {
                    client.Dispose();
                }
            }
        }

        public static CliInstallResult AddToUserPath()
        {
            return AddToUserPath(CliInstallEnvironment.Default);
        }

        internal static CliInstallResult AddToUserPath(CliInstallEnvironment env)
        {
            string binExePath = Path.Combine(env.BinDirectory, "kticket.exe");
            bool ok = EnsurePathRegistered(env.BinDirectory, env);
            return new CliInstallResult
            {
                Success = ok,
                Status = ok ? CliInstallStatus.PathAdded : CliInstallStatus.PathRegistrationFailed,
                ExecutablePath = binExePath,
                Message = ok
                    ? $"Added {env.BinDirectory} to Windows User PATH."
                    : $"Could not register {env.BinDirectory} in the Windows User PATH."
            };
        }

        public static CliInstallResult RemoveFromUserPath()
        {
            return RemoveFromUserPath(CliInstallEnvironment.Default);
        }

        internal static CliInstallResult RemoveFromUserPath(CliInstallEnvironment env)
        {
            string binExePath = Path.Combine(env.BinDirectory, "kticket.exe");
            bool ok = RemovePathEntry(env.BinDirectory, env);
            return new CliInstallResult
            {
                Success = ok,
                Status = ok ? CliInstallStatus.PathRemoved : CliInstallStatus.Error,
                ExecutablePath = binExePath,
                Message = ok
                    ? $"Removed {env.BinDirectory} from Windows User PATH."
                    : $"Could not update Windows User PATH."
            };
        }

        public static CliInstallResult RemoveCli()
        {
            return RemoveCli(CliInstallEnvironment.Default);
        }

        internal static CliInstallResult RemoveCli(CliInstallEnvironment env)
        {
            string binExePath = Path.Combine(env.BinDirectory, "kticket.exe");
            bool ok = UninstallCli(env);
            if (File.Exists(binExePath))
            {
                return new CliInstallResult
                {
                    Success = false,
                    Status = CliInstallStatus.LockedUpdatePending,
                    IsLocked = true,
                    ExecutablePath = binExePath,
                    Message = "kticket.exe could not be deleted because it is currently in use by a running process."
                };
            }

            return new CliInstallResult
            {
                Success = ok,
                Status = ok ? CliInstallStatus.Removed : CliInstallStatus.Error,
                ExecutablePath = binExePath,
                Message = ok
                    ? "Removed kticket CLI and cleaned up User PATH registration."
                    : "Could not fully remove kticket CLI."
            };
        }

        public static bool TryParseSha256ForFile(string checksumContent, string fileName, out string sha256Hex)
        {
            sha256Hex = "";
            if (string.IsNullOrWhiteSpace(checksumContent))
            {
                return false;
            }

            var lines = checksumContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
                {
                    continue;
                }

                // Bare 64-char hex checksum (typical for single-asset .sha256 files)
                if (IsSha256Hex(line))
                {
                    sha256Hex = line.ToLowerInvariant();
                    return true;
                }

                // Format: SHA256 (kticket.exe) = <hash>
                int eqIdx = line.IndexOf('=');
                if (eqIdx > 0 && line.StartsWith("SHA256", StringComparison.OrdinalIgnoreCase))
                {
                    string left = line.Substring(0, eqIdx);
                    string right = line.Substring(eqIdx + 1).Trim();
                    if (left.Contains(fileName, StringComparison.OrdinalIgnoreCase) && IsSha256Hex(right))
                    {
                        sha256Hex = right.ToLowerInvariant();
                        return true;
                    }
                }

                // Format: <hash>  kticket.exe or <hash> *kticket.exe
                string[] parts = line.Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2 && IsSha256Hex(parts[0]))
                {
                    string target = parts[1].Trim().TrimStart('*');
                    string targetName = Path.GetFileName(target);
                    if (string.Equals(targetName, fileName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(target, fileName, StringComparison.OrdinalIgnoreCase))
                    {
                        sha256Hex = parts[0].ToLowerInvariant();
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsSha256Hex(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length != 64)
            {
                return false;
            }

            foreach (char c in value)
            {
                bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!isHex)
                {
                    return false;
                }
            }

            return true;
        }

        private static void TryDeleteFileQuietly(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch { }
        }

        public static bool EnsureInstalledAndRegistered()
        {
            return EnsureInstalledAndRegisteredDetailed().Success;
        }

        public static CliInstallResult EnsureInstalledAndRegisteredDetailed()
        {
            return EnsureInstalledAndRegisteredDetailed(CliInstallEnvironment.Default);
        }

        internal static CliInstallResult EnsureInstalledAndRegisteredDetailed(CliInstallEnvironment env)
        {
            string binExePath = Path.Combine(env.BinDirectory, "kticket.exe");
            string legacyExePath = Path.Combine(env.LegacyDirectory, "kticket.exe");

            try
            {
                string? sourceCli = ResolveSourceCli(env, legacyExePath);
                bool wasInstalledOrUpdated = false;

                if (string.IsNullOrEmpty(sourceCli) || !File.Exists(sourceCli))
                {
                    if (!File.Exists(binExePath))
                    {
                        return new CliInstallResult
                        {
                            Success = false,
                            Status = CliInstallStatus.SourceNotFound,
                            ExecutablePath = binExePath,
                            Message = "Source kticket.exe was not found next to the application."
                        };
                    }
                }
                else
                {
                    string sourceDir = Path.GetDirectoryName(sourceCli)!;
                    bool isSingleFile = !File.Exists(Path.Combine(sourceDir, "kticket.deps.json"));

                    if (!Directory.Exists(env.BinDirectory))
                    {
                        Directory.CreateDirectory(env.BinDirectory);
                    }

                    bool exeMatches = File.Exists(binExePath) && FilesHaveSameSha256(sourceCli, binExePath);
                    bool devNeedsCopy = !isSingleFile && NeedsDevCompanionUpdate(sourceDir, env.BinDirectory);

                    if (!exeMatches || devNeedsCopy)
                    {
                        if (!exeMatches)
                        {
                            try
                            {
                                File.Copy(sourceCli, binExePath, true);
                                wasInstalledOrUpdated = true;
                            }
                            catch (Exception ex) when (IsFileLockException(ex))
                            {
                                if (File.Exists(binExePath))
                                {
                                    EnsurePathRegistered(env.BinDirectory, env);
                                }

                                return new CliInstallResult
                                {
                                    Success = false,
                                    Status = CliInstallStatus.LockedUpdatePending,
                                    IsLocked = true,
                                    ExecutablePath = binExePath,
                                    Message = "kticket.exe is currently in use by a running AI agent or MCP process. Restart your agent and click Retry to finish updating."
                                };
                            }
                        }

                        if (isSingleFile)
                        {
                            CleanupStaleCompanionFilesInBin(env.BinDirectory, keepExe: true);
                        }
                        else
                        {
                            CopyDevCompanionFiles(sourceDir, env.BinDirectory);
                            wasInstalledOrUpdated = true;
                        }
                    }
                    else if (isSingleFile)
                    {
                        CleanupStaleCompanionFilesInBin(env.BinDirectory, keepExe: true);
                    }
                }

                if (!EnsurePathRegistered(env.BinDirectory, env))
                {
                    return new CliInstallResult
                    {
                        Success = false,
                        Status = CliInstallStatus.PathRegistrationFailed,
                        ExecutablePath = binExePath,
                        Message = $"Could not register {env.BinDirectory} in the Windows User PATH."
                    };
                }

                bool legacyDirExists = Directory.Exists(env.LegacyDirectory);
                bool legacyPathExists = IsPathEntryPresent(env.GetUserPath(), env.LegacyDirectory);
                bool didMigrate = false;

                if ((legacyDirExists || legacyPathExists) && File.Exists(binExePath))
                {
                    if (legacyPathExists)
                    {
                        RemovePathEntry(env.LegacyDirectory, env);
                        didMigrate = true;
                    }

                    if (legacyDirExists)
                    {
                        if (File.Exists(legacyExePath))
                        {
                            try
                            {
                                File.Delete(legacyExePath);
                            }
                            catch (Exception ex) when (IsFileLockException(ex))
                            {
                                return new CliInstallResult
                                {
                                    Success = true,
                                    Status = CliInstallStatus.LegacyCleanupPending,
                                    IsLocked = false,
                                    LegacyCleanupPending = true,
                                    ExecutablePath = binExePath,
                                    Message = "kticket was installed in %LOCALAPPDATA%\\Programs\\Kerkenez\\bin, but the legacy binary in Programs\\Kerkenez\\ticket is still locked by a running agent. Restart your agent and click Retry to finish cleanup."
                                };
                            }
                        }

                        try
                        {
                            Directory.Delete(env.LegacyDirectory, true);
                            didMigrate = true;
                        }
                        catch (Exception ex) when (IsFileLockException(ex))
                        {
                            return new CliInstallResult
                            {
                                Success = true,
                                Status = CliInstallStatus.LegacyCleanupPending,
                                IsLocked = false,
                                LegacyCleanupPending = true,
                                ExecutablePath = binExePath,
                                Message = "kticket was installed in %LOCALAPPDATA%\\Programs\\Kerkenez\\bin, but the legacy Programs\\Kerkenez\\ticket folder is still locked. Restart your agent and click Retry to finish cleanup."
                            };
                        }
                    }
                }

                if (didMigrate)
                {
                    return new CliInstallResult
                    {
                        Success = true,
                        Status = CliInstallStatus.Migrated,
                        ExecutablePath = binExePath,
                        Message = $"Migrated kticket to {binExePath} and updated User PATH."
                    };
                }

                if (wasInstalledOrUpdated)
                {
                    return new CliInstallResult
                    {
                        Success = true,
                        Status = CliInstallStatus.Installed,
                        ExecutablePath = binExePath,
                        Message = $"Installed kticket to {binExePath} and registered User PATH."
                    };
                }

                return new CliInstallResult
                {
                    Success = true,
                    Status = CliInstallStatus.UpToDate,
                    ExecutablePath = binExePath,
                    Message = $"kticket is up to date at {binExePath}."
                };
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CliInstallerService] Install error: {ex.Message}");
                return new CliInstallResult
                {
                    Success = false,
                    Status = CliInstallStatus.Error,
                    ExecutablePath = binExePath,
                    Message = $"Failed to install kticket: {ex.Message}"
                };
            }
        }

        public static bool EnsureInstalled()
        {
            var res = EnsureInstalledAndRegisteredDetailed();
            return res.Success || File.Exists(CliExecutablePath);
        }

        public static bool EnsurePathRegistered()
        {
            return EnsurePathRegistered(CliInstallDirectory, CliInstallEnvironment.Default);
        }

        internal static bool EnsurePathRegistered(string targetDirectory, CliInstallEnvironment env)
        {
            try
            {
                string targetDir = NormalizePathEntry(targetDirectory);
                string currentPath = env.GetUserPath() ?? "";

                if (!IsPathEntryPresent(currentPath, targetDir))
                {
                    string newPath = string.IsNullOrWhiteSpace(currentPath)
                        ? targetDir
                        : currentPath.TrimEnd(';') + ";" + targetDir;

                    env.SetUserPath(newPath);
                    env.BroadcastEnvChange();
                }

                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CliInstallerService] PATH registration error: {ex.Message}");
                return false;
            }
        }

        public static bool RemovePathRegistration()
        {
            return RemovePathEntry(CliInstallDirectory, CliInstallEnvironment.Default);
        }

        internal static bool RemovePathEntry(string directoryToRemove, CliInstallEnvironment env)
        {
            try
            {
                string targetDir = NormalizePathEntry(directoryToRemove);
                string currentPath = env.GetUserPath() ?? "";

                var parts = currentPath.Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.Trim())
                    .Where(p => !string.Equals(NormalizePathEntry(p), targetDir, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                string newPath = string.Join(";", parts);
                if (!string.Equals(currentPath, newPath, StringComparison.Ordinal))
                {
                    env.SetUserPath(newPath);
                    env.BroadcastEnvChange();
                }
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CliInstallerService] Remove PATH error: {ex.Message}");
                return false;
            }
        }

        public static bool UninstallCli()
        {
            return UninstallCli(CliInstallEnvironment.Default);
        }

        internal static bool UninstallCli(CliInstallEnvironment env)
        {
            try
            {
                // 1. Delete only kticket-owned files from shared bin folder
                if (Directory.Exists(env.BinDirectory))
                {
                    foreach (string fileName in KticketOwnedFileNames)
                    {
                        string filePath = Path.Combine(env.BinDirectory, fileName);
                        if (File.Exists(filePath))
                        {
                            try
                            {
                                File.Delete(filePath);
                            }
                            catch (Exception ex)
                            {
                                System.Diagnostics.Debug.WriteLine($"[CliInstallerService] Could not delete {filePath}: {ex.Message}");
                            }
                        }
                    }
                }

                // 2. Clean up legacy ticket CLI folder & PATH entry if present
                RemovePathEntry(env.LegacyDirectory, env);
                if (Directory.Exists(env.LegacyDirectory))
                {
                    try
                    {
                        Directory.Delete(env.LegacyDirectory, true);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[CliInstallerService] Legacy delete error: {ex.Message}");
                    }
                }

                // 3. Only remove bin from PATH and delete bin/ if completely empty (never break kmail or sibling CLIs)
                if (!Directory.Exists(env.BinDirectory))
                {
                    RemovePathEntry(env.BinDirectory, env);
                }
                else if (!Directory.EnumerateFileSystemEntries(env.BinDirectory).Any())
                {
                    RemovePathEntry(env.BinDirectory, env);
                    try
                    {
                        Directory.Delete(env.BinDirectory, false);
                    }
                    catch { }

                    string? parent = Path.GetDirectoryName(env.BinDirectory);
                    if (parent != null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                    {
                        try { Directory.Delete(parent, false); } catch { }
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CliInstallerService] Uninstall CLI error: {ex.Message}");
                return false;
            }
        }

        internal static void BroadcastEnvironmentChange()
        {
            try
            {
                SendMessageTimeout(
                    (IntPtr)HWND_BROADCAST,
                    WM_SETTINGCHANGE,
                    UIntPtr.Zero,
                    "Environment",
                    SMTO_ABORTIFHUNG,
                    1500,
                    out _);
            }
            catch { }
        }

        private static string? ResolveSourceCli(CliInstallEnvironment env, string legacyExePath)
        {
            if (!string.IsNullOrWhiteSpace(env.SourceCliOverride))
            {
                return File.Exists(env.SourceCliOverride) ? env.SourceCliOverride : null;
            }

            string? sourceCli = FindSourceCliExecutable();
            if (!string.IsNullOrEmpty(sourceCli) && File.Exists(sourceCli))
            {
                return sourceCli;
            }

            if (File.Exists(legacyExePath))
            {
                return legacyExePath;
            }

            return null;
        }

        private static string? FindSourceCliExecutable()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;

            string p1 = Path.Combine(baseDir, "kticket.exe");
            if (File.Exists(p1)) return p1;

            string[] relativeCandidates =
            {
                Path.Combine(baseDir, "cli", "kticket.exe"),
                Path.Combine(baseDir, "..", "..", "..", "cli", "bin", "Release", "net10.0-windows10.0.19041.0", "kticket.exe"),
                Path.Combine(baseDir, "..", "..", "..", "cli", "bin", "Debug", "net10.0-windows10.0.19041.0", "kticket.exe"),
                Path.Combine(baseDir, "..", "KTicketCli", "bin", "Release", "net10.0-windows10.0.19041.0", "kticket.exe"),
                Path.Combine(baseDir, "..", "KTicketCli", "bin", "Debug", "net10.0-windows10.0.19041.0", "kticket.exe")
            };

            foreach (string cand in relativeCandidates)
            {
                try
                {
                    string full = Path.GetFullPath(cand);
                    if (File.Exists(full)) return full;
                }
                catch { }
            }

            return null;
        }

        private static bool NeedsDevCompanionUpdate(string sourceDir, string binDir)
        {
            string sourceDll = Path.Combine(sourceDir, "kticket.dll");
            string binDll = Path.Combine(binDir, "kticket.dll");
            if (File.Exists(sourceDll) && (!File.Exists(binDll) || !FilesHaveSameSha256(sourceDll, binDll)))
            {
                return true;
            }

            string binDeps = Path.Combine(binDir, "kticket.deps.json");
            if (!File.Exists(binDeps))
            {
                return true;
            }

            return false;
        }

        private static void CopyDevCompanionFiles(string sourceDir, string binDir)
        {
            foreach (string file in Directory.GetFiles(sourceDir, "kticket.*"))
            {
                if (string.Equals(Path.GetFileName(file), "kticket.exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                try
                {
                    File.Copy(file, Path.Combine(binDir, Path.GetFileName(file)), true);
                }
                catch (Exception ex) when (IsFileLockException(ex)) { }
            }

            foreach (string file in Directory.GetFiles(sourceDir, "*.dll"))
            {
                string destFile = Path.Combine(binDir, Path.GetFileName(file));
                try
                {
                    if (!File.Exists(destFile) || !FilesHaveSameSha256(file, destFile))
                    {
                        File.Copy(file, destFile, true);
                    }
                }
                catch (Exception ex) when (IsFileLockException(ex)) { }
            }

            string runtimesDir = Path.Combine(sourceDir, "runtimes");
            if (Directory.Exists(runtimesDir))
            {
                CopyDirectoryMissingOrNewer(runtimesDir, Path.Combine(binDir, "runtimes"));
            }
        }

        private static void CleanupStaleCompanionFilesInBin(string binDir, bool keepExe)
        {
            foreach (string fileName in KticketOwnedFileNames)
            {
                if (keepExe && string.Equals(fileName, "kticket.exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string path = Path.Combine(binDir, fileName);
                if (File.Exists(path))
                {
                    try { File.Delete(path); } catch { }
                }
            }
        }

        private static void CopyDirectoryMissingOrNewer(string sourceDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string dest = Path.Combine(targetDir, Path.GetFileName(file));
                try
                {
                    if (!File.Exists(dest) || File.GetLastWriteTimeUtc(file) > File.GetLastWriteTimeUtc(dest))
                    {
                        File.Copy(file, dest, true);
                    }
                }
                catch (Exception ex) when (IsFileLockException(ex)) { }
            }

            foreach (string sub in Directory.GetDirectories(sourceDir))
            {
                CopyDirectoryMissingOrNewer(sub, Path.Combine(targetDir, Path.GetFileName(sub)));
            }
        }

        private static bool FilesHaveSameSha256(string pathA, string pathB)
        {
            try
            {
                if (!File.Exists(pathA) || !File.Exists(pathB)) return false;
                var infoA = new FileInfo(pathA);
                var infoB = new FileInfo(pathB);
                if (infoA.Length != infoB.Length) return false;

                byte[] hashA = ComputeFileSha256(pathA);
                byte[] hashB = ComputeFileSha256(pathB);
                return hashA.SequenceEqual(hashB);
            }
            catch
            {
                return false;
            }
        }

        private static byte[] ComputeFileSha256(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sha = SHA256.Create();
            return sha.ComputeHash(fs);
        }

        private static bool IsPathEntryPresent(string pathValue, string directory)
        {
            string target = NormalizePathEntry(directory);
            return (pathValue ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(NormalizePathEntry)
                .Any(p => string.Equals(p, target, StringComparison.OrdinalIgnoreCase));
        }

        private static string NormalizePathEntry(string path)
        {
            return (path ?? "").Trim().TrimEnd('\\', '/');
        }

        private static bool IsFileLockException(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException;
        }
    }
}
