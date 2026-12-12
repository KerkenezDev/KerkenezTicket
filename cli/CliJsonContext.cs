using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace KerkenezTicket.CLI
{
    internal sealed class AttachmentDto
    {
        public string Id { get; set; } = "";
        public string FileName { get; set; } = "";
        public long FileSizeBytes { get; set; }
        public string FormattedSize { get; set; } = "";
        public bool IsImage { get; set; }
        public bool IsLogOrText { get; set; }
        public string FullPath { get; set; } = "";
        public string CreatedAt { get; set; } = "";
    }

    internal sealed class TicketSummaryDto
    {
        public string Id { get; set; } = "";
        public int TicketNumber { get; set; }
        public string Title { get; set; } = "";
        public string App { get; set; } = "";
        public string AppDisplayName { get; set; } = "";
        public string Type { get; set; } = "";
        public string Status { get; set; } = "";
        public string Priority { get; set; } = "";
        public List<string> Tags { get; set; } = new();
        public int AttachmentCount { get; set; }
        public bool HasDescription { get; set; }
        public bool HasNotes { get; set; }
        public string CreatedAt { get; set; } = "";
        public string UpdatedAt { get; set; } = "";
        public string? CompletedAt { get; set; }
        public string? KilledAt { get; set; }
        public bool? Archived { get; set; }
        public string? ArchiveFile { get; set; }
    }

    internal sealed class TicketDto
    {
        public string Id { get; set; } = "";
        public int TicketNumber { get; set; }
        public string Title { get; set; } = "";
        public string App { get; set; } = "";
        public string AppDisplayName { get; set; } = "";
        public string Type { get; set; } = "";
        public string Status { get; set; } = "";
        public string Priority { get; set; } = "";
        public List<string> Tags { get; set; } = new();
        public string Description { get; set; } = "";
        public string Notes { get; set; } = "";
        public int AttachmentCount { get; set; }
        public List<AttachmentDto> Attachments { get; set; } = new();
        public string CreatedAt { get; set; } = "";
        public string UpdatedAt { get; set; } = "";
        public string? CompletedAt { get; set; }
        public string? KilledAt { get; set; }
        public bool? Archived { get; set; }
        public string? ArchiveFile { get; set; }
    }

    internal sealed class StatsDto
    {
        public int Total { get; set; }
        public int Open { get; set; }
        public int Draft { get; set; }
        public int Backlog { get; set; }
        public int Todo { get; set; }
        public int Doing { get; set; }
        public int Done { get; set; }
        public int Killed { get; set; }
    }

    internal sealed class TicketListResponse
    {
        public string Account { get; set; } = "default";
        public int Count { get; set; }
        public int TotalMatched { get; set; }
        public StatsDto Stats { get; set; } = new();
        public List<TicketSummaryDto> Tickets { get; set; } = new();
    }

    internal sealed class TicketMutationResponse
    {
        public bool Ok { get; set; } = true;
        public string Action { get; set; } = "";
        public string Account { get; set; } = "default";
        public string? PreviousStatus { get; set; }
        public TicketDto Ticket { get; set; } = new();
    }

    internal sealed class TicketNoteResponse
    {
        public bool Ok { get; set; } = true;
        public string Account { get; set; } = "default";
        public string Id { get; set; } = "";
        public string Entry { get; set; } = "";
        public TicketDto Ticket { get; set; } = new();
    }

    internal sealed class TicketDeleteResponse
    {
        public bool Ok { get; set; } = true;
        public string Account { get; set; } = "default";
        public bool Deleted { get; set; } = true;
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
    }

    internal sealed class AttachResponse
    {
        public bool Ok { get; set; } = true;
        public string Account { get; set; } = "default";
        public string TicketId { get; set; } = "";
        public AttachmentDto Attachment { get; set; } = new();
    }

    internal sealed class AccountDto
    {
        public string Id { get; set; } = "default";
        public string Name { get; set; } = "Default (Local)";
        public bool Active { get; set; } = true;
        public string DataDir { get; set; } = "";
        public string DatabasePath { get; set; } = "";
    }

    internal sealed class AccountsResponse
    {
        public string ActiveAccount { get; set; } = "default";
        public List<AccountDto> Accounts { get; set; } = new();
    }

    internal sealed class AccountMutationResponse
    {
        public bool Ok { get; set; } = true;
        public string Action { get; set; } = "";
        public string ActiveAccount { get; set; } = "default";
        public AccountDto? Account { get; set; }
    }

    internal sealed class ArchiveIndexDto
    {
        public string Id { get; set; } = "";
        public int TicketNumber { get; set; }
        public string App { get; set; } = "";
        public string Type { get; set; } = "";
        public string Status { get; set; } = "";
        public string Priority { get; set; } = "";
        public string Title { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public string ClosedAt { get; set; } = "";
        public string ArchivedAt { get; set; } = "";
        public string ArchiveFile { get; set; } = "";
        public string ArchiveSha256 { get; set; } = "";
        public int AttachmentCount { get; set; }
    }

    internal sealed class ArchiveListResponse
    {
        public string Account { get; set; } = "default";
        public int Count { get; set; }
        public List<ArchiveIndexDto> ArchivedTickets { get; set; } = new();
    }

    internal sealed class ArchiveRunResponse
    {
        public bool Ok { get; set; } = true;
        public string Account { get; set; } = "default";
        public int ArchivedCount { get; set; }
        public List<string> ArchivedTicketIds { get; set; } = new();
        public List<string> ShardFilesTouched { get; set; } = new();
        public string Message { get; set; } = "";
    }

    internal sealed class ArchivePullResponse
    {
        public bool Ok { get; set; } = true;
        public string Action { get; set; } = "pulled";
        public string Account { get; set; } = "default";
        public bool PulledFromRemote { get; set; }
        public string ArchiveFile { get; set; } = "";
        public TicketDto Ticket { get; set; } = new();
    }

    internal sealed class SyncStatusResponse
    {
        public string Account { get; set; } = "default";
        public bool Enabled { get; set; }
        public string ServerBaseUrl { get; set; } = "";
        public string RemoteAccountId { get; set; } = "";
        public string AuthMode { get; set; } = "bearer";
        public bool HasSecretConfigured { get; set; }
        public string DeviceId { get; set; } = "";
        public int PendingOutboxCount { get; set; }
        public string? LastSyncAt { get; set; }
        public string? LastSyncError { get; set; }
    }

    internal sealed class SyncTestResponse
    {
        public bool Ok { get; set; }
        public string Account { get; set; } = "default";
        public long LatencyMs { get; set; }
        public string? Protocol { get; set; }
        public string? ServerName { get; set; }
        public string? Version { get; set; }
        public string Message { get; set; } = "";
    }

    internal sealed class SyncRunResponse
    {
        public bool Ok { get; set; }
        public string Account { get; set; } = "default";
        public int PushedCount { get; set; }
        public int PulledCount { get; set; }
        public int BlobsUploaded { get; set; }
        public int BlobsDownloaded { get; set; }
        public long Cursor { get; set; }
        public string Message { get; set; } = "";
    }

    internal sealed class ErrorResponse
    {
        public bool Ok { get; set; } = false;
        public string Code { get; set; } = "";
        public string Error { get; set; } = "";
    }

    [JsonSourceGenerationOptions(
        WriteIndented = true,
        PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(TicketDto))]
    [JsonSerializable(typeof(TicketSummaryDto))]
    [JsonSerializable(typeof(AttachmentDto))]
    [JsonSerializable(typeof(StatsDto))]
    [JsonSerializable(typeof(TicketListResponse))]
    [JsonSerializable(typeof(TicketMutationResponse))]
    [JsonSerializable(typeof(TicketNoteResponse))]
    [JsonSerializable(typeof(TicketDeleteResponse))]
    [JsonSerializable(typeof(AttachResponse))]
    [JsonSerializable(typeof(AccountDto))]
    [JsonSerializable(typeof(AccountsResponse))]
    [JsonSerializable(typeof(AccountMutationResponse))]
    [JsonSerializable(typeof(ArchiveIndexDto))]
    [JsonSerializable(typeof(ArchiveListResponse))]
    [JsonSerializable(typeof(ArchiveRunResponse))]
    [JsonSerializable(typeof(ArchivePullResponse))]
    [JsonSerializable(typeof(SyncStatusResponse))]
    [JsonSerializable(typeof(SyncTestResponse))]
    [JsonSerializable(typeof(SyncRunResponse))]
    [JsonSerializable(typeof(ErrorResponse))]
    internal partial class CliJsonContext : JsonSerializerContext
    {
    }

    [JsonSourceGenerationOptions(
        WriteIndented = false,
        PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(ErrorResponse))]
    internal partial class CliJsonCompactContext : JsonSerializerContext
    {
    }
}
