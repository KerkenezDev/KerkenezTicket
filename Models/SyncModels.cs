using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KerkenezTicket.Models
{
    public sealed class SyncNoteEntry
    {
        [JsonPropertyName("note_id")]
        public string NoteId { get; set; } = "";

        [JsonPropertyName("ticket_id")]
        public string TicketId { get; set; } = "";

        [JsonPropertyName("author")]
        public string Author { get; set; } = "";

        [JsonPropertyName("body")]
        public string Body { get; set; } = "";

        [JsonPropertyName("created_at")]
        public string CreatedAtUtc { get; set; } = "";

        [JsonPropertyName("device_id")]
        public string DeviceId { get; set; } = "";
    }

    public sealed class SyncDeltaEnvelope
    {
        [JsonPropertyName("change_id")]
        public string ChangeId { get; set; } = "";

        [JsonPropertyName("seq")]
        public long? Seq { get; set; }

        [JsonPropertyName("entity_type")]
        public string EntityType { get; set; } = "";

        [JsonPropertyName("entity_id")]
        public string EntityId { get; set; } = "";

        [JsonPropertyName("op")]
        public string Op { get; set; } = "";

        [JsonPropertyName("timestamp_utc")]
        public string TimestampUtc { get; set; } = "";

        [JsonPropertyName("device_id")]
        public string DeviceId { get; set; } = "";

        [JsonPropertyName("payload")]
        public JsonElement Payload { get; set; }
    }

    public sealed class SyncPushRequest
    {
        [JsonPropertyName("device_id")]
        public string DeviceId { get; set; } = "";

        [JsonPropertyName("changes")]
        public List<SyncDeltaEnvelope> Changes { get; set; } = new List<SyncDeltaEnvelope>();
    }

    public sealed class SyncPushResponse
    {
        [JsonPropertyName("accepted")]
        public int Accepted { get; set; }

        [JsonPropertyName("duplicates")]
        public int Duplicates { get; set; }

        [JsonPropertyName("latest_seq")]
        public long LatestSeq { get; set; }
    }

    public sealed class SyncPullResponse
    {
        [JsonPropertyName("cursor")]
        public long Cursor { get; set; }

        [JsonPropertyName("next_cursor")]
        public long NextCursor { get; set; }

        [JsonPropertyName("has_more")]
        public bool HasMore { get; set; }

        [JsonPropertyName("changes")]
        public List<SyncDeltaEnvelope> Changes { get; set; } = new List<SyncDeltaEnvelope>();
    }

    public sealed class SyncHubInfo
    {
        [JsonPropertyName("protocol")]
        public string Protocol { get; set; } = "";

        [JsonPropertyName("server_name")]
        public string ServerName { get; set; } = "";

        [JsonPropertyName("version")]
        public string Version { get; set; } = "";

        [JsonPropertyName("auth_required")]
        public bool AuthRequired { get; set; }

        [JsonPropertyName("max_blob_bytes")]
        public long MaxBlobBytes { get; set; }

        [JsonPropertyName("server_time_utc")]
        public string ServerTimeUtc { get; set; } = "";
    }

    public sealed class SyncRunResult
    {
        public bool Success { get; set; }
        public int PushedCount { get; set; }
        public int PulledCount { get; set; }
        public int BlobsUploaded { get; set; }
        public int BlobsDownloaded { get; set; }
        public long Cursor { get; set; }
        public string Message { get; set; } = "";
    }
}
