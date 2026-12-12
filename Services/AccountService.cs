using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using KerkenezTicket.Models;

namespace KerkenezTicket.Services
{
    public static class AccountService
    {
        private static readonly object _syncRoot = new object();
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private static string? _initializedRoot;
        private static AccountsRegistry _registry = new AccountsRegistry();
        private static string _persistedActiveId = "default";
        private static string? _activeOverrideId;

        public static string RootDataFolder
        {
            get
            {
                string? overrideDir = Environment.GetEnvironmentVariable("KTICKET_DATA_DIR");
                if (!string.IsNullOrWhiteSpace(overrideDir))
                {
                    return Path.GetFullPath(overrideDir.Trim());
                }

                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Kerkenez", "ticket");
            }
        }

        public static string AccountsRootFolder => Path.Combine(RootDataFolder, "accounts");
        public static string AccountsRegistryPath => Path.Combine(RootDataFolder, "accounts.json");

        public static string ActiveAccountId
        {
            get
            {
                EnsureInitialized();
                lock (_syncRoot)
                {
                    return _activeOverrideId ?? _persistedActiveId;
                }
            }
        }

        public static void ResetCacheForTesting()
        {
            lock (_syncRoot)
            {
                _initializedRoot = null;
                _registry = new AccountsRegistry();
                _persistedActiveId = "default";
                _activeOverrideId = null;
            }
        }

        public static void EnsureInitialized()
        {
            string root = RootDataFolder;

            lock (_syncRoot)
            {
                if (_initializedRoot != null &&
                    string.Equals(_initializedRoot, root, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _activeOverrideId = null;
                Directory.CreateDirectory(root);
                Directory.CreateDirectory(Path.Combine(root, "accounts"));

                string registryPath = Path.Combine(root, "accounts.json");
                if (File.Exists(registryPath))
                {
                    LoadRegistryLocked(root, registryPath);
                }
                else
                {
                    MigrateOrCreateDefaultRegistryLocked(root, registryPath);
                }

                _initializedRoot = root;
            }
        }

        public static string GetAccountFolder(string accountId)
        {
            EnsureInitialized();
            string clean = string.IsNullOrWhiteSpace(accountId) ? "default" : accountId.Trim().ToLowerInvariant();
            string dir = Path.Combine(AccountsRootFolder, clean);
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            return dir;
        }

        public static string GetActiveAccountFolder()
        {
            return GetAccountFolder(ActiveAccountId);
        }

        public static List<AccountProfile> ListAccounts()
        {
            EnsureInitialized();
            lock (_syncRoot)
            {
                return _registry.Accounts
                    .Select(a => new AccountProfile
                    {
                        Id = a.Id,
                        Name = a.Name,
                        CreatedAtUtc = a.CreatedAtUtc
                    })
                    .ToList();
            }
        }

        public static AccountProfile GetActiveAccount()
        {
            EnsureInitialized();
            lock (_syncRoot)
            {
                string id = _activeOverrideId ?? _persistedActiveId;
                var found = _registry.Accounts.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
                if (found != null)
                {
                    return new AccountProfile
                    {
                        Id = found.Id,
                        Name = found.Name,
                        CreatedAtUtc = found.CreatedAtUtc
                    };
                }

                return new AccountProfile { Id = "default", Name = "Default (Local)" };
            }
        }

        public static bool TryResolveAccount(string? idOrName, out AccountProfile? profile, out string? error)
        {
            EnsureInitialized();
            lock (_syncRoot)
            {
                if (string.IsNullOrWhiteSpace(idOrName))
                {
                    string activeId = _activeOverrideId ?? _persistedActiveId;
                    profile = _registry.Accounts.FirstOrDefault(a => string.Equals(a.Id, activeId, StringComparison.OrdinalIgnoreCase))
                              ?? _registry.Accounts.FirstOrDefault();
                    error = null;
                    return profile != null;
                }

                string query = idOrName.Trim();
                var match = _registry.Accounts.FirstOrDefault(a =>
                    string.Equals(a.Id, query, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a.Name, query, StringComparison.OrdinalIgnoreCase));

                if (match != null)
                {
                    profile = new AccountProfile
                    {
                        Id = match.Id,
                        Name = match.Name,
                        CreatedAtUtc = match.CreatedAtUtc
                    };
                    error = null;
                    return true;
                }

                profile = null;
                error = $"Account '{query}' not found.";
                return false;
            }
        }

        public static bool SetActiveAccount(string idOrName, bool persist = true)
        {
            EnsureInitialized();
            lock (_syncRoot)
            {
                string query = (idOrName ?? "").Trim();
                var match = _registry.Accounts.FirstOrDefault(a =>
                    string.Equals(a.Id, query, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a.Name, query, StringComparison.OrdinalIgnoreCase));

                if (match == null)
                {
                    return false;
                }

                if (persist)
                {
                    _persistedActiveId = match.Id;
                    _activeOverrideId = null;
                    _registry.ActiveAccountId = match.Id;
                    SaveRegistryLocked(Path.Combine(RootDataFolder, "accounts.json"));
                }
                else
                {
                    _activeOverrideId = match.Id;
                }

                return true;
            }
        }

        public static AccountProfile CreateAccount(string id, string? displayName = null, string? ticketPrefix = null, bool setActive = false)
        {
            EnsureInitialized();

            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentException("Account ID is required.", nameof(id));
            }

            string cleanId = id.Trim().ToLowerInvariant();
            if (!IsValidAccountId(cleanId))
            {
                throw new ArgumentException("Account ID must be 1-32 characters of lowercase letters, digits, '-' or '_', and cannot be 'all'.", nameof(id));
            }

            string cleanName = string.IsNullOrWhiteSpace(displayName) ? cleanId : displayName.Trim();

            lock (_syncRoot)
            {
                if (_registry.Accounts.Any(a => string.Equals(a.Id, cleanId, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException($"Account '{cleanId}' already exists.");
                }

                string accountDir = Path.Combine(AccountsRootFolder, cleanId);
                Directory.CreateDirectory(accountDir);
                Directory.CreateDirectory(Path.Combine(accountDir, "backups"));
                Directory.CreateDirectory(Path.Combine(accountDir, "archives"));
                Directory.CreateDirectory(Path.Combine(accountDir, "attachments"));
                Directory.CreateDirectory(Path.Combine(accountDir, "exports"));

                string cfgPath = Path.Combine(accountDir, "config.json");
                if (!File.Exists(cfgPath))
                {
                    var settings = new AppSettings
                    {
                        TicketIdPrefix = string.IsNullOrWhiteSpace(ticketPrefix) ? "KT-" : ticketPrefix.Trim(),
                        DatabasePath = Path.Combine(accountDir, "tickets.db"),
                        BackupDirectory = Path.Combine(accountDir, "backups"),
                        ColdArchiveDirectory = Path.Combine(accountDir, "archives"),
                        CliAutoRegisterPath = false,
                        Sync = new SyncSettings
                        {
                            DeviceId = Guid.NewGuid().ToString("N")[..16]
                        }
                    };
                    string cfgJson = JsonSerializer.Serialize(settings, JsonOptions);
                    File.WriteAllText(cfgPath, cfgJson);
                }

                var profile = new AccountProfile
                {
                    Id = cleanId,
                    Name = cleanName,
                    CreatedAtUtc = DateTime.UtcNow
                };

                _registry.Accounts.Add(profile);
                if (setActive)
                {
                    _persistedActiveId = cleanId;
                    _activeOverrideId = null;
                    _registry.ActiveAccountId = cleanId;
                }

                SaveRegistryLocked(Path.Combine(RootDataFolder, "accounts.json"));

                return new AccountProfile
                {
                    Id = profile.Id,
                    Name = profile.Name,
                    CreatedAtUtc = profile.CreatedAtUtc
                };
            }
        }

        public static bool DeleteAccount(string id, bool deleteData = false)
        {
            EnsureInitialized();
            string cleanId = (id ?? "").Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(cleanId) || cleanId == "default")
            {
                return false;
            }

            lock (_syncRoot)
            {
                var target = _registry.Accounts.FirstOrDefault(a => string.Equals(a.Id, cleanId, StringComparison.OrdinalIgnoreCase));
                if (target == null)
                {
                    return false;
                }

                _registry.Accounts.Remove(target);
                if (string.Equals(_persistedActiveId, cleanId, StringComparison.OrdinalIgnoreCase))
                {
                    _persistedActiveId = "default";
                    _registry.ActiveAccountId = "default";
                }
                if (string.Equals(_activeOverrideId, cleanId, StringComparison.OrdinalIgnoreCase))
                {
                    _activeOverrideId = null;
                }

                SaveRegistryLocked(Path.Combine(RootDataFolder, "accounts.json"));

                if (deleteData)
                {
                    try { SqliteConnection.ClearAllPools(); } catch { }
                    string dir = Path.Combine(AccountsRootFolder, cleanId);
                    if (Directory.Exists(dir))
                    {
                        for (int attempt = 0; attempt < 3; attempt++)
                        {
                            try
                            {
                                Directory.Delete(dir, true);
                                break;
                            }
                            catch
                            {
                                System.Threading.Thread.Sleep(100);
                            }
                        }
                    }
                }

                return true;
            }
        }

        public static bool IsValidAccountId(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Length > 32 || id.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            foreach (char c in id)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!ok) return false;
            }

            return true;
        }

        private static void LoadRegistryLocked(string root, string registryPath)
        {
            AccountsRegistry? loaded = null;
            try
            {
                string json = File.ReadAllText(registryPath);
                loaded = JsonSerializer.Deserialize<AccountsRegistry>(json, JsonOptions);
            }
            catch { }

            loaded ??= new AccountsRegistry();
            loaded.Accounts ??= new List<AccountProfile>();

            if (!loaded.Accounts.Any(a => string.Equals(a.Id, "default", StringComparison.OrdinalIgnoreCase)))
            {
                loaded.Accounts.Insert(0, new AccountProfile
                {
                    Id = "default",
                    Name = "Default (Local)",
                    CreatedAtUtc = DateTime.UtcNow
                });
            }

            string defaultDir = Path.Combine(root, "accounts", "default");
            Directory.CreateDirectory(defaultDir);

            string active = string.IsNullOrWhiteSpace(loaded.ActiveAccountId) ? "default" : loaded.ActiveAccountId.Trim().ToLowerInvariant();
            if (!loaded.Accounts.Any(a => string.Equals(a.Id, active, StringComparison.OrdinalIgnoreCase)))
            {
                active = "default";
            }

            loaded.ActiveAccountId = active;
            _registry = loaded;
            _persistedActiveId = active;
        }

        private static void MigrateOrCreateDefaultRegistryLocked(string root, string registryPath)
        {
            string defaultDir = Path.Combine(root, "accounts", "default");
            Directory.CreateDirectory(defaultDir);

            string[] legacyFiles = { "tickets.db", "tickets.db-wal", "tickets.db-shm", "config.json" };
            string[] legacyDirs = { "attachments", "backups", "exports", "archives" };

            bool hasLegacyData = legacyFiles.Any(f => File.Exists(Path.Combine(root, f)))
                              || legacyDirs.Any(d => Directory.Exists(Path.Combine(root, d)));

            if (hasLegacyData)
            {
                try { SqliteConnection.ClearAllPools(); } catch { }

                foreach (string file in legacyFiles)
                {
                    string src = Path.Combine(root, file);
                    string dst = Path.Combine(defaultDir, file);
                    if (File.Exists(src))
                    {
                        MoveFileSafe(src, dst);
                    }
                }

                foreach (string dir in legacyDirs)
                {
                    string src = Path.Combine(root, dir);
                    string dst = Path.Combine(defaultDir, dir);
                    if (Directory.Exists(src))
                    {
                        MoveDirectorySafe(src, dst);
                    }
                }

                HealMigratedConfigPaths(root, defaultDir);
            }

            _registry = new AccountsRegistry
            {
                Version = 1,
                ActiveAccountId = "default",
                Accounts = new List<AccountProfile>
                {
                    new AccountProfile
                    {
                        Id = "default",
                        Name = "Default (Local)",
                        CreatedAtUtc = DateTime.UtcNow
                    }
                }
            };
            _persistedActiveId = "default";
            SaveRegistryLocked(registryPath);
        }

        private static void HealMigratedConfigPaths(string legacyRoot, string defaultDir)
        {
            string cfgPath = Path.Combine(defaultDir, "config.json");
            if (!File.Exists(cfgPath)) return;

            try
            {
                string raw = File.ReadAllText(cfgPath);
                var node = JsonNode.Parse(raw) as JsonObject;
                if (node == null) return;

                bool changed = false;
                string legacyDb = Path.Combine(legacyRoot, "tickets.db");
                string legacyBackups = Path.Combine(legacyRoot, "backups");
                string legacyArchives = Path.Combine(legacyRoot, "archives");

                if (node["DatabasePath"] is JsonValue dbVal &&
                    dbVal.TryGetValue<string>(out string? dbStr) &&
                    string.Equals(dbStr?.Trim(), legacyDb, StringComparison.OrdinalIgnoreCase))
                {
                    node["DatabasePath"] = Path.Combine(defaultDir, "tickets.db");
                    changed = true;
                }

                if (node["BackupDirectory"] is JsonValue bkVal &&
                    bkVal.TryGetValue<string>(out string? bkStr) &&
                    string.Equals(bkStr?.Trim().TrimEnd('\\', '/'), legacyBackups.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                {
                    node["BackupDirectory"] = Path.Combine(defaultDir, "backups");
                    changed = true;
                }

                if (node["ColdArchiveDirectory"] is JsonValue arVal &&
                    arVal.TryGetValue<string>(out string? arStr) &&
                    string.Equals(arStr?.Trim().TrimEnd('\\', '/'), legacyArchives.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                {
                    node["ColdArchiveDirectory"] = Path.Combine(defaultDir, "archives");
                    changed = true;
                }

                if (changed)
                {
                    File.WriteAllText(cfgPath, node.ToJsonString(JsonOptions));
                }
            }
            catch { }
        }

        private static void SaveRegistryLocked(string registryPath)
        {
            string json = JsonSerializer.Serialize(_registry, JsonOptions);
            string tmp = registryPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, registryPath, overwrite: true);
        }

        private static void MoveFileSafe(string src, string dst)
        {
            try
            {
                if (!File.Exists(dst))
                {
                    File.Move(src, dst);
                    return;
                }
            }
            catch { }

            try
            {
                if (!File.Exists(dst))
                {
                    File.Copy(src, dst, overwrite: false);
                }
                File.Delete(src);
            }
            catch { }
        }

        private static void MoveDirectorySafe(string src, string dst)
        {
            try
            {
                if (!Directory.Exists(dst))
                {
                    Directory.Move(src, dst);
                    return;
                }
            }
            catch { }

            try
            {
                CopyDirectoryMerge(src, dst);
                Directory.Delete(src, true);
            }
            catch { }
        }

        private static void CopyDirectoryMerge(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (string file in Directory.GetFiles(src))
            {
                string destFile = Path.Combine(dst, Path.GetFileName(file));
                if (!File.Exists(destFile))
                {
                    File.Copy(file, destFile);
                }
            }

            foreach (string sub in Directory.GetDirectories(src))
            {
                CopyDirectoryMerge(sub, Path.Combine(dst, Path.GetFileName(sub)));
            }
        }
    }
}
