using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KerkenezTicket.Models;

namespace KerkenezTicket.Services
{
    public static class AccountSecretStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNameCaseInsensitive = true
        };

        private static string GetSecretFilePath(string accountId)
        {
            return Path.Combine(AccountService.GetAccountFolder(accountId), "secrets.dat");
        }

        private static byte[] GetEntropy(string accountId)
        {
            string clean = string.IsNullOrWhiteSpace(accountId) ? "default" : accountId.Trim().ToLowerInvariant();
            return Encoding.UTF8.GetBytes($"KerkenezTicket.AccountSecret.v1:{clean}");
        }

        public static AccountSecrets LoadSecrets(string? accountId = null)
        {
            string id = string.IsNullOrWhiteSpace(accountId) ? AccountService.ActiveAccountId : accountId.Trim().ToLowerInvariant();
            string path = GetSecretFilePath(id);
            if (!File.Exists(path))
            {
                return new AccountSecrets();
            }

            try
            {
                byte[] encrypted = File.ReadAllBytes(path);
                byte[] plain = ProtectedData.Unprotect(encrypted, GetEntropy(id), DataProtectionScope.CurrentUser);
                string json = Encoding.UTF8.GetString(plain);
                return JsonSerializer.Deserialize<AccountSecrets>(json, JsonOptions) ?? new AccountSecrets();
            }
            catch
            {
                return new AccountSecrets();
            }
        }

        public static void SaveSecrets(string? accountId, AccountSecrets secrets)
        {
            string id = string.IsNullOrWhiteSpace(accountId) ? AccountService.ActiveAccountId : accountId.Trim().ToLowerInvariant();
            string path = GetSecretFilePath(id);
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(secrets ?? new AccountSecrets(), JsonOptions);
            byte[] plain = Encoding.UTF8.GetBytes(json);
            byte[] encrypted = ProtectedData.Protect(plain, GetEntropy(id), DataProtectionScope.CurrentUser);

            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, encrypted);
            File.Move(tmp, path, overwrite: true);
        }

        public static void DeleteSecrets(string? accountId = null)
        {
            string id = string.IsNullOrWhiteSpace(accountId) ? AccountService.ActiveAccountId : accountId.Trim().ToLowerInvariant();
            string path = GetSecretFilePath(id);
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch { }
        }
    }
}
