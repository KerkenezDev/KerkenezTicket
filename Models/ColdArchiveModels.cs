using System;
using System.Collections.Generic;

namespace KerkenezTicket.Models
{
    public sealed class ArchivedTicketIndex
    {
        public string Id { get; set; } = "";
        public int TicketNumber { get; set; }
        public string App { get; set; } = "general";
        public string TicketType { get; set; } = "Bug";
        public TicketStatus Status { get; set; } = TicketStatus.Done;
        public TicketPriority Priority { get; set; } = TicketPriority.Medium;
        public string Title { get; set; } = "";
        public DateTime CreatedAtUtc { get; set; }
        public DateTime ClosedAtUtc { get; set; }
        public DateTime ArchivedAtUtc { get; set; }
        public string ArchiveFile { get; set; } = "";
        public string ArchiveSha256 { get; set; } = "";
        public string? RemoteBlobSha256 { get; set; }
        public int AttachmentCount { get; set; }
    }

    public sealed class ColdArchiveAttachmentPayload
    {
        public string Id { get; set; } = "";
        public string TicketId { get; set; } = "";
        public string FileName { get; set; } = "";
        public string StoredRelativePath { get; set; } = "";
        public long FileSizeBytes { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public string? ContentSha256 { get; set; }
        public string? Base64Data { get; set; }
    }

    public sealed class ColdArchiveEntry
    {
        public TicketItem Ticket { get; set; } = new TicketItem();
        public List<SyncNoteEntry> StructuredNotes { get; set; } = new List<SyncNoteEntry>();
        public List<ColdArchiveAttachmentPayload> Attachments { get; set; } = new List<ColdArchiveAttachmentPayload>();
        public DateTime ArchivedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public sealed class ColdArchiveShard
    {
        public string Format { get; set; } = "KerkenezColdArchive";
        public int Version { get; set; } = 1;
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
        public List<ColdArchiveEntry> Entries { get; set; } = new List<ColdArchiveEntry>();
    }

    public sealed class ColdArchiveRunResult
    {
        public bool Success { get; set; }
        public int ArchivedCount { get; set; }
        public List<string> ArchivedTicketIds { get; set; } = new List<string>();
        public List<string> ShardFilesTouched { get; set; } = new List<string>();
        public string Message { get; set; } = "";
    }

    public sealed class ColdArchivePullResult
    {
        public bool Success { get; set; }
        public ArchivedTicketIndex? Index { get; set; }
        public ColdArchiveEntry? Entry { get; set; }
        public bool PulledFromRemote { get; set; }
        public string Message { get; set; } = "";
    }
}
