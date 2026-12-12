namespace KerkenezTicket.Models
{
    public sealed class SyncSettings
    {
        public bool Enabled { get; set; } = false;
        public string ServerBaseUrl { get; set; } = "";
        public string RemoteAccountId { get; set; } = "";
        public string AuthMode { get; set; } = "bearer"; // "bearer" | "header" | "none"
        public bool AllowInsecureTls { get; set; } = false;
        public string PinnedServerCertSha256 { get; set; } = "";
        public int TimeoutSeconds { get; set; } = 15;
        public int AutoSyncIntervalSeconds { get; set; } = 60;
        public bool SyncAttachments { get; set; } = true;
        public int MaxAttachmentSyncMb { get; set; } = 25;
        public string DeviceId { get; set; } = "";
    }
}
