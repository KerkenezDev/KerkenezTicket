using System;
using System.Collections.Generic;

namespace KerkenezTicket.Models
{
    public sealed class AccountProfile
    {
        public string Id { get; set; } = "default";
        public string Name { get; set; } = "Default (Local)";
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public sealed class AccountsRegistry
    {
        public int Version { get; set; } = 1;
        public string ActiveAccountId { get; set; } = "default";
        public List<AccountProfile> Accounts { get; set; } = new List<AccountProfile>();
    }

    public sealed class AccountSecrets
    {
        public string SyncBearerToken { get; set; } = "";
        public string CustomAuthHeaderName { get; set; } = "";
        public string CustomAuthHeaderValue { get; set; } = "";
    }
}
