using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KerkenezTicket.Models;
using KerkenezTicket.Services;

namespace KerkenezTicket.CLI.Mcp
{
    public sealed record McpToolResult(JsonArray Content, bool IsError);

    public sealed class McpToolRegistry
    {
        private const int MaxTextAttachmentBytes = 256 * 1024;
        private const long MaxImageAttachmentBytes = 5L * 1024 * 1024;

        private static readonly JsonSerializerOptions IndentedJsonOptions = new()
        {
            WriteIndented = true
        };

        private static readonly HashSet<string> ExtraTextExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".svg", ".html", ".htm", ".css", ".js", ".jsx", ".ts", ".tsx",
            ".py", ".sh", ".ps1", ".bat", ".cmd", ".toml", ".diff", ".patch",
            ".c", ".cpp", ".h", ".hpp", ".java", ".go", ".rs", ".rb", ".php",
            ".sln", ".slnx", ".csproj", ".config"
        };

        private readonly TicketDatabaseService _defaultDb;
        private readonly ConfigService _defaultConfig;
        private readonly string _defaultAccount;
        private readonly string _defaultDatabasePath;

        private TicketDatabaseService _db;
        private ConfigService _config;
        private string _activeAccount;
        private string _databasePath;

        public McpToolRegistry(
            TicketDatabaseService db,
            ConfigService config,
            string activeAccount = "default",
            string? databasePath = null)
        {
            _defaultDb = db ?? throw new ArgumentNullException(nameof(db));
            _defaultConfig = config ?? throw new ArgumentNullException(nameof(config));
            _defaultAccount = string.IsNullOrWhiteSpace(activeAccount) ? "default" : activeAccount.Trim().ToLowerInvariant();
            _defaultDatabasePath = string.IsNullOrWhiteSpace(databasePath) ? ConfigService.DatabaseFilePath : databasePath;

            _db = _defaultDb;
            _config = _defaultConfig;
            _activeAccount = _defaultAccount;
            _databasePath = _defaultDatabasePath;
        }

        public JsonArray GetToolDefinitions()
        {
            return new JsonArray
            {
                BuildTool(
                    "list_tickets",
                    "List or search local tickets with optional filtering by app, type, status, priority, tag, or text search.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["app"] = Prop("string", "Filter by app/project key (e.g. 'auth', 'api')."),
                            ["type"] = Prop("string", "Filter by ticket type (e.g. 'Bug', 'Feature', 'Sync', 'Task', 'Improvement')."),
                            ["status"] = PropEnum("Filter by status.", "draft", "backlog", "todo", "doing", "done", "killed"),
                            ["priority"] = PropEnum("Filter by priority.", "low", "medium", "high", "urgent"),
                            ["tag"] = Prop("string", "Filter by tag (case-insensitive exact match)."),
                            ["search"] = Prop("string", "Search query matched against ticket ID, title, description, notes, and tags."),
                            ["open_only"] = Prop("boolean", "When true and status is omitted, excludes 'draft', 'done', and 'killed' tickets."),
                            ["limit"] = Prop("integer", "Maximum number of tickets to return (minimum 1)."),
                            ["account"] = Prop("string", "Optional account ID or name (defaults to active account 'default').")
                        }
                    },
                    readOnly: true, destructive: false, idempotent: true
                ),
                BuildTool(
                    "get_ticket",
                    "Get full details of a single ticket including description, work notes, and attachment metadata.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["id"] = Prop("string", "Ticket ID or number (e.g. 'KT-1' or '1')."),
                            ["account"] = Prop("string", "Optional account ID or name (defaults to active account 'default').")
                        },
                        ["required"] = new JsonArray("id")
                    },
                    readOnly: true, destructive: false, idempotent: true
                ),
                BuildTool(
                    "get_stats",
                    "Get ticket counts broken down by status, optionally filtered to a single app.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["app"] = Prop("string", "Optional app/project key to scope statistics."),
                            ["account"] = Prop("string", "Optional account ID or name (defaults to active account 'default').")
                        }
                    },
                    readOnly: true, destructive: false, idempotent: true
                ),
                BuildTool(
                    "list_apps",
                    "List all tracked apps/projects along with display names, colors, descriptions, and ticket counts.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject()
                    },
                    readOnly: true, destructive: false, idempotent: true
                ),
                BuildTool(
                    "list_ticket_types",
                    "List all configured ticket types and how many tickets use each type.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject()
                    },
                    readOnly: true, destructive: false, idempotent: true
                ),
                BuildTool(
                    "list_accounts",
                    "List configured local/remote account buckets and show the active account.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject()
                    },
                    readOnly: true, destructive: false, idempotent: true
                ),
                BuildTool(
                    "create_ticket",
                    "Create a new local ticket with optional metadata, tags, initial notes, and file attachments.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["title"] = Prop("string", "Short, descriptive ticket title."),
                            ["app"] = Prop("string", "Target app or project key (defaults to configured DefaultApp or 'general')."),
                            ["type"] = Prop("string", "Ticket type such as 'Bug', 'Feature', 'Sync', 'Task', or 'Improvement'."),
                            ["priority"] = PropEnum("Priority level.", "low", "medium", "high", "urgent"),
                            ["status"] = PropEnum("Initial status (defaults to 'todo').", "draft", "backlog", "todo", "doing", "done", "killed"),
                            ["description"] = Prop("string", "Detailed ticket description."),
                            ["notes"] = Prop("string", "Initial work notes text."),
                            ["tags"] = PropStringArray("List of tags to associate with the ticket."),
                            ["attach_files"] = PropStringArray("Local file paths to attach to the ticket."),
                            ["account"] = Prop("string", "Optional account ID or name (defaults to active account 'default').")
                        },
                        ["required"] = new JsonArray("title")
                    },
                    readOnly: false, destructive: false, idempotent: false
                ),
                BuildTool(
                    "update_ticket",
                    "Partially update an existing ticket. Only fields supplied in the request are modified.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["id"] = Prop("string", "Ticket ID or number (e.g. 'KT-1' or '1')."),
                            ["title"] = Prop("string", "Updated title (cannot be empty)."),
                            ["description"] = Prop("string", "Updated description."),
                            ["app"] = Prop("string", "Updated app/project key."),
                            ["type"] = Prop("string", "Updated ticket type."),
                            ["status"] = PropEnum("Updated status.", "draft", "backlog", "todo", "doing", "done", "killed"),
                            ["priority"] = PropEnum("Updated priority.", "low", "medium", "high", "urgent"),
                            ["tags"] = PropStringArray("Replacement list of tags."),
                            ["add_tags"] = PropStringArray("Tags to add without replacing existing tags."),
                            ["remove_tags"] = PropStringArray("Tags to remove."),
                            ["notes"] = Prop("string", "Replacement full work notes text."),
                            ["account"] = Prop("string", "Optional account ID or name (defaults to active account 'default').")
                        },
                        ["required"] = new JsonArray("id")
                    },
                    readOnly: false, destructive: false, idempotent: true
                ),
                BuildTool(
                    "set_ticket_status",
                    "Transition a ticket to a new status and optionally append a timestamped note.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["id"] = Prop("string", "Ticket ID or number (e.g. 'KT-1' or '1')."),
                            ["status"] = PropEnum("Target status.", "draft", "backlog", "todo", "doing", "done", "killed"),
                            ["note"] = Prop("string", "Optional note to append with a timestamp when changing status."),
                            ["account"] = Prop("string", "Optional account ID or name (defaults to active account 'default').")
                        },
                        ["required"] = new JsonArray("id", "status")
                    },
                    readOnly: false, destructive: false, idempotent: false
                ),
                BuildTool(
                    "add_note",
                    "Append a timestamped work note to a ticket's history.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["id"] = Prop("string", "Ticket ID or number (e.g. 'KT-1' or '1')."),
                            ["note"] = Prop("string", "Note text to append.")
                        },
                        ["required"] = new JsonArray("id", "note")
                    },
                    readOnly: false, destructive: false, idempotent: false
                ),
                BuildTool(
                    "delete_ticket",
                    "Permanently delete a ticket and all of its attachments from local storage.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["id"] = Prop("string", "Ticket ID or number (e.g. 'KT-1' or '1').")
                        },
                        ["required"] = new JsonArray("id")
                    },
                    readOnly: false, destructive: true, idempotent: true
                ),
                BuildTool(
                    "attach_file",
                    "Attach a local file (log, screenshot, report, etc.) to an existing ticket.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["id"] = Prop("string", "Ticket ID or number (e.g. 'KT-1' or '1')."),
                            ["file_path"] = Prop("string", "Path to the local file to attach."),
                            ["file_name"] = Prop("string", "Optional custom filename to store in the ticket.")
                        },
                        ["required"] = new JsonArray("id", "file_path")
                    },
                    readOnly: false, destructive: false, idempotent: false
                ),
                BuildTool(
                    "get_attachment",
                    "Inspect or retrieve an attachment's content. Returns text for logs/code/configs, image blocks for supported images up to 5 MB, or metadata for large/binary files.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["attachment_id"] = Prop("string", "Unique attachment ID (required unless ticket_id and file_name are both provided)."),
                            ["ticket_id"] = Prop("string", "Ticket ID or number when looking up by file_name."),
                            ["file_name"] = Prop("string", "Attachment file name when looking up within ticket_id.")
                        }
                    },
                    readOnly: true, destructive: false, idempotent: true
                ),
                BuildTool(
                    "delete_attachment",
                    "Permanently delete a ticket attachment by its attachment ID.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["attachment_id"] = Prop("string", "Unique attachment ID to delete.")
                        },
                        ["required"] = new JsonArray("attachment_id")
                    },
                    readOnly: false, destructive: true, idempotent: true
                ),
                BuildTool(
                    "upsert_app",
                    "Create or update a tracked app/project category while preserving omitted fields on existing apps.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["name"] = Prop("string", "App key (normalized to lowercase)."),
                            ["display_name"] = Prop("string", "Human-friendly display name."),
                            ["color_hex"] = Prop("string", "Hex color badge such as '#0078D7'."),
                            ["description"] = Prop("string", "Short description of the app or project.")
                        },
                        ["required"] = new JsonArray("name")
                    },
                    readOnly: false, destructive: false, idempotent: true
                ),
                BuildTool(
                    "export_tickets",
                    "Export a single ticket or all tickets (with INDEX.md) to readable Markdown, a folder, or a ZIP archive.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["id"] = Prop("string", "Optional ticket ID or number. Omit to export all tickets."),
                            ["format"] = PropEnum("Export format (defaults to configured DefaultExportFormat or 'zip').", "zip", "folder", "markdown"),
                            ["output_dir"] = Prop("string", "Optional destination directory (defaults to configured export folder)."),
                            ["account"] = Prop("string", "Optional account ID or name (defaults to active account).")
                        }
                    },
                    readOnly: false, destructive: false, idempotent: false
                ),
                BuildTool(
                    "list_archived_tickets",
                    "List cold-archived ticket stubs stored in the index table without reading archive shards.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["app"] = Prop("string", "Optional app/project filter."),
                            ["search"] = Prop("string", "Optional search query on ticket ID or title."),
                            ["account"] = Prop("string", "Optional account ID or name (defaults to active account).")
                        }
                    },
                    readOnly: true, destructive: false, idempotent: true
                ),
                BuildTool(
                    "pull_archived_ticket",
                    "Pull a cold-archived ticket's full details (from local shard or remote hub) and optionally restore it to the active database.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["id"] = Prop("string", "Archived ticket ID or number (e.g. 'KT-5')."),
                            ["restore"] = Prop("boolean", "When true, restores the ticket and its attachments back into the active database."),
                            ["account"] = Prop("string", "Optional account ID or name (defaults to active account).")
                        },
                        ["required"] = new JsonArray("id")
                    },
                    readOnly: false, destructive: false, idempotent: true
                ),
                BuildTool(
                    "run_cold_archive",
                    "Move old Done/Killed tickets into size-capped compressed cold archive shards.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["older_than_days"] = Prop("integer", "Archive closed tickets older than N days (defaults to configured ColdArchiveAfterDays)."),
                            ["max_shard_mb"] = Prop("integer", "Max shard file size in MB before rotating (defaults to configured ColdArchiveMaxShardSizeMb)."),
                            ["account"] = Prop("string", "Optional account ID or name (defaults to active account).")
                        }
                    },
                    readOnly: false, destructive: false, idempotent: false
                ),
                BuildTool(
                    "sync_status",
                    "Inspect remote sync configuration, pending outbox delta count, and last sync cursor/error for an account.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["account"] = Prop("string", "Optional account ID or name (defaults to active account).")
                        }
                    },
                    readOnly: true, destructive: false, idempotent: true
                ),
                BuildTool(
                    "sync_now",
                    "Run a bidirectional delta + blob sync cycle against the configured remote kt-sync/1 hub.",
                    new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["force"] = Prop("boolean", "Run sync even if auto-sync Enabled flag is false (requires ServerBaseUrl)."),
                            ["account"] = Prop("string", "Optional account ID or name (defaults to active account).")
                        }
                    },
                    readOnly: false, destructive: false, idempotent: false
                )
            };
        }

        public (bool Found, McpToolResult Result) ExecuteTool(string toolName, JsonElement arguments)
        {
            string prevActive = _defaultAccount;
            bool switched = false;
            try
            {
                if (!TryValidateAccount(arguments, out string resolvedAccount, out string? accErr))
                {
                    return (true, ErrorResult(accErr!));
                }

                if (!string.Equals(resolvedAccount, _defaultAccount, StringComparison.OrdinalIgnoreCase))
                {
                    AccountService.SetActiveAccount(resolvedAccount, persist: false);
                    switched = true;
                    _activeAccount = resolvedAccount;
                    _config = new ConfigService();
                    _databasePath = ConfigService.DatabaseFilePath;
                    _db = new TicketDatabaseService(_databasePath)
                    {
                        RecordSyncOutbox = _config.Settings.Sync?.Enabled ?? false,
                        LocalDeviceId = string.IsNullOrWhiteSpace(_config.Settings.Sync?.DeviceId) ? "local" : _config.Settings.Sync.DeviceId
                    };
                }

                return toolName switch
                {
                    "list_tickets" => (true, HandleListTickets(arguments)),
                    "get_ticket" => (true, HandleGetTicket(arguments)),
                    "get_stats" => (true, HandleGetStats(arguments)),
                    "list_apps" => (true, HandleListApps()),
                    "list_ticket_types" => (true, HandleListTicketTypes()),
                    "list_accounts" => (true, HandleListAccounts()),
                    "create_ticket" => (true, HandleCreateTicket(arguments)),
                    "update_ticket" => (true, HandleUpdateTicket(arguments)),
                    "set_ticket_status" => (true, HandleSetTicketStatus(arguments)),
                    "add_note" => (true, HandleAddNote(arguments)),
                    "delete_ticket" => (true, HandleDeleteTicket(arguments)),
                    "attach_file" => (true, HandleAttachFile(arguments)),
                    "get_attachment" => (true, HandleGetAttachment(arguments)),
                    "delete_attachment" => (true, HandleDeleteAttachment(arguments)),
                    "upsert_app" => (true, HandleUpsertApp(arguments)),
                    "export_tickets" => (true, HandleExportTickets(arguments)),
                    "list_archived_tickets" => (true, HandleListArchivedTickets(arguments)),
                    "pull_archived_ticket" => (true, HandlePullArchivedTicket(arguments)),
                    "run_cold_archive" => (true, HandleRunColdArchive(arguments)),
                    "sync_status" => (true, HandleSyncStatus()),
                    "sync_now" => (true, HandleSyncNow(arguments)),
                    _ => (false, ErrorResult($"Unknown tool: {toolName}"))
                };
            }
            catch (Exception ex)
            {
                return (true, ErrorResult($"Tool '{toolName}' failed: {ex.Message}"));
            }
            finally
            {
                if (switched)
                {
                    AccountService.SetActiveAccount(prevActive, persist: false);
                    _db = _defaultDb;
                    _config = _defaultConfig;
                    _activeAccount = _defaultAccount;
                    _databasePath = _defaultDatabasePath;
                }
            }
        }

        private McpToolResult HandleListTickets(JsonElement args)
        {
            string? app = GetOptionalString(args, "app");
            string? type = GetOptionalString(args, "type");
            string? statusStr = GetOptionalString(args, "status");
            string? priorityStr = GetOptionalString(args, "priority");
            string? tag = GetOptionalString(args, "tag");
            string? search = GetOptionalString(args, "search");
            bool openOnly = GetOptionalBool(args, "open_only") ?? false;

            if (!TryGetOptionalInt(args, "limit", out int? limit, out string? limitErr))
            {
                return ErrorResult(limitErr!);
            }
            if (limit.HasValue && limit.Value < 1)
            {
                return ErrorResult("Parameter 'limit' must be at least 1.");
            }

            TicketStatus? parsedStatus = null;
            if (!string.IsNullOrWhiteSpace(statusStr))
            {
                if (!TryParseStatus(statusStr, out var s))
                {
                    return ErrorResult($"Invalid status '{statusStr}'. Valid values: draft, backlog, todo, doing, done, killed.");
                }
                parsedStatus = s;
            }

            TicketPriority? parsedPriority = null;
            if (!string.IsNullOrWhiteSpace(priorityStr))
            {
                if (!TryParsePriority(priorityStr, out var p))
                {
                    return ErrorResult($"Invalid priority '{priorityStr}'. Valid values: low, medium, high, urgent.");
                }
                parsedPriority = p;
            }

            IEnumerable<TicketItem> query = _db.GetFilteredTickets(app, type, parsedStatus, null);

            if (parsedPriority.HasValue)
            {
                query = query.Where(t => t.Priority == parsedPriority.Value);
            }

            if (!string.IsNullOrWhiteSpace(tag))
            {
                string cleanTag = tag.Trim();
                query = query.Where(t => t.Tags != null && t.Tags.Any(tg => string.Equals(tg, cleanTag, StringComparison.OrdinalIgnoreCase)));
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                string s = search.Trim();
                query = query.Where(t =>
                    t.FormattedId.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    (t.Title?.Contains(s, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (t.Description?.Contains(s, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (t.Notes?.Contains(s, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (t.Tags != null && t.Tags.Any(tg => tg.Contains(s, StringComparison.OrdinalIgnoreCase)))
                );
            }

            if (!parsedStatus.HasValue && openOnly)
            {
                query = query.Where(t => t.Status != TicketStatus.Draft && t.Status != TicketStatus.Done && t.Status != TicketStatus.Killed);
            }

            var matched = query.ToList();
            int totalMatched = matched.Count;

            if (limit.HasValue)
            {
                matched = matched.Take(limit.Value).ToList();
            }

            var appNames = _db.GetAppDisplayNameMap();
            var summaries = matched.Select(t => MapSummaryTicket(t, appNames)).ToList();

            return TextResult(new
            {
                count = summaries.Count,
                total_matched = totalMatched,
                tickets = summaries
            });
        }

        private McpToolResult HandleGetTicket(JsonElement args)
        {
            if (!TryGetRequiredString(args, "id", out string id, out string? err))
            {
                return ErrorResult(err!);
            }

            var ticket = _db.GetTicketById(id);
            if (ticket == null)
            {
                return ErrorResult($"Ticket not found: {id}");
            }

            return TextResult(MapFullTicket(ticket));
        }

        private McpToolResult HandleGetStats(JsonElement args)
        {
            string? app = GetOptionalString(args, "app");
            var stats = _db.GetStatistics(app);
            int open = stats.Backlog + stats.Todo + stats.Doing;

            return TextResult(new
            {
                app = string.IsNullOrWhiteSpace(app) ? "all" : app.Trim().ToLowerInvariant(),
                total = stats.Total,
                open,
                draft = stats.Draft,
                backlog = stats.Backlog,
                todo = stats.Todo,
                doing = stats.Doing,
                done = stats.Done,
                killed = stats.Killed
            });
        }

        private McpToolResult HandleListApps()
        {
            var apps = _db.GetAppCategories().Select(a => new
            {
                name = a.Name,
                display_name = a.DisplayName,
                color_hex = a.ColorHex,
                description = a.Description,
                open_count = a.OpenCount,
                total_count = a.TotalCount
            }).ToList();

            return TextResult(new
            {
                default_app = _config.Settings.DefaultApp,
                apps
            });
        }

        private McpToolResult HandleListAccounts()
        {
            var accounts = AccountService.ListAccounts().Select(a =>
            {
                string folder = AccountService.GetAccountFolder(a.Id);
                return new
                {
                    id = a.Id,
                    name = a.Name,
                    active = string.Equals(a.Id, _defaultAccount, StringComparison.OrdinalIgnoreCase),
                    data_dir = folder,
                    database_path = Path.Combine(folder, "tickets.db")
                };
            }).ToList();

            return TextResult(new
            {
                active_account = _defaultAccount,
                accounts
            });
        }

        private McpToolResult HandleListTicketTypes()
        {
            var types = _db.GetDetailedTicketTypes().Select(t => new
            {
                name = t.Name,
                color_hex = t.ColorHex,
                ticket_count = t.TicketCount
            }).ToList();

            return TextResult(new
            {
                default_type = _config.Settings.DefaultType,
                types
            });
        }

        private McpToolResult HandleCreateTicket(JsonElement args)
        {
            if (!TryGetRequiredString(args, "title", out string title, out string? titleErr))
            {
                return ErrorResult(titleErr!);
            }

            string? appArg = GetOptionalString(args, "app");
            string? typeArg = GetOptionalString(args, "type");
            string? priorityArg = GetOptionalString(args, "priority");
            string? statusArg = GetOptionalString(args, "status");
            string description = GetOptionalString(args, "description") ?? "";
            string notes = GetOptionalString(args, "notes") ?? "";

            if (!TryGetOptionalStringArray(args, "tags", out var tags, out string? tagsErr))
            {
                return ErrorResult(tagsErr!);
            }

            if (!TryGetOptionalStringArray(args, "attach_files", out var attachFiles, out string? attachErr))
            {
                return ErrorResult(attachErr!);
            }

            TicketStatus status = TicketStatus.Todo;
            if (HasNonNullProperty(args, "status"))
            {
                if (!TryParseStatus(statusArg, out status))
                {
                    return ErrorResult($"Invalid status '{statusArg}'. Valid values: draft, backlog, todo, doing, done, killed.");
                }
            }

            TicketPriority priority = TicketPriorityExtensions.ParsePriority(_config.Settings.DefaultPriority);
            if (HasNonNullProperty(args, "priority"))
            {
                if (!TryParsePriority(priorityArg, out priority))
                {
                    return ErrorResult($"Invalid priority '{priorityArg}'. Valid values: low, medium, high, urgent.");
                }
            }

            var resolvedAttachPaths = new List<string>();
            if (attachFiles != null)
            {
                foreach (string rawPath in attachFiles)
                {
                    if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
                    {
                        return ErrorResult($"Attachment file not found: {rawPath}");
                    }
                    resolvedAttachPaths.Add(rawPath);
                }
            }

            string resolvedApp = !string.IsNullOrWhiteSpace(appArg)
                ? appArg.Trim()
                : _config.Settings.DefaultApp;
            resolvedApp = string.IsNullOrWhiteSpace(resolvedApp) ? "general" : resolvedApp.Trim().ToLowerInvariant();

            string resolvedType = !string.IsNullOrWhiteSpace(typeArg)
                ? typeArg.Trim()
                : _config.Settings.DefaultType;
            resolvedType = TicketTypeHelper.NormalizeType(resolvedType);

            DateTime nowUtc = DateTime.UtcNow;
            var ticket = new TicketItem
            {
                Title = title.Trim(),
                App = resolvedApp,
                TicketType = resolvedType,
                Priority = priority,
                Status = status,
                Description = description.Trim(),
                Notes = notes.Trim(),
                Tags = tags ?? new List<string>(),
                CompletedAt = status == TicketStatus.Done ? nowUtc : null,
                KilledAt = status == TicketStatus.Killed ? nowUtc : null
            };

            var created = _db.AddTicket(ticket);

            foreach (string filePath in resolvedAttachPaths)
            {
                var att = AttachmentStorageService.SaveAttachmentFile(created.Id, filePath);
                _db.AddAttachment(att);
                created.Attachments.Add(att);
            }

            _config.SyncKnownApps(new[] { created.App });

            return TextResult(new
            {
                created = true,
                ticket = MapFullTicket(created)
            });
        }

        private McpToolResult HandleUpdateTicket(JsonElement args)
        {
            if (!TryGetRequiredString(args, "id", out string id, out string? idErr))
            {
                return ErrorResult(idErr!);
            }

            var ticket = _db.GetTicketById(id);
            if (ticket == null)
            {
                return ErrorResult($"Ticket not found: {id}");
            }

            if (HasNonNullProperty(args, "title"))
            {
                if (!TryGetStringProperty(args, "title", out string? newTitle) || string.IsNullOrWhiteSpace(newTitle))
                {
                    return ErrorResult("Parameter 'title' cannot be empty.");
                }
                ticket.Title = newTitle.Trim();
            }

            if (HasNonNullProperty(args, "description"))
            {
                if (!TryGetStringProperty(args, "description", out string? newDesc))
                {
                    return ErrorResult("Parameter 'description' must be a string.");
                }
                ticket.Description = (newDesc ?? "").Trim();
            }

            if (HasNonNullProperty(args, "notes"))
            {
                if (!TryGetStringProperty(args, "notes", out string? newNotes))
                {
                    return ErrorResult("Parameter 'notes' must be a string.");
                }
                ticket.Notes = newNotes ?? "";
            }

            if (HasNonNullProperty(args, "app"))
            {
                if (!TryGetStringProperty(args, "app", out string? newApp) || string.IsNullOrWhiteSpace(newApp))
                {
                    return ErrorResult("Parameter 'app' cannot be empty.");
                }
                ticket.App = newApp.Trim().ToLowerInvariant();
                _db.EnsureAppCategoryExists(ticket.App);
                _config.SyncKnownApps(new[] { ticket.App });
            }

            if (HasNonNullProperty(args, "type"))
            {
                if (!TryGetStringProperty(args, "type", out string? newType) || string.IsNullOrWhiteSpace(newType))
                {
                    return ErrorResult("Parameter 'type' cannot be empty.");
                }
                ticket.TicketType = TicketTypeHelper.NormalizeType(newType);
            }

            if (HasNonNullProperty(args, "status"))
            {
                if (!TryGetStringProperty(args, "status", out string? statusStr) || !TryParseStatus(statusStr, out var newStatus))
                {
                    return ErrorResult($"Invalid status '{GetOptionalString(args, "status")}'. Valid values: draft, backlog, todo, doing, done, killed.");
                }
                ticket.Status = newStatus;
            }

            if (HasNonNullProperty(args, "priority"))
            {
                if (!TryGetStringProperty(args, "priority", out string? priorityStr) || !TryParsePriority(priorityStr, out var newPriority))
                {
                    return ErrorResult($"Invalid priority '{GetOptionalString(args, "priority")}'. Valid values: low, medium, high, urgent.");
                }
                ticket.Priority = newPriority;
            }

            if (HasNonNullProperty(args, "tags"))
            {
                if (!TryGetOptionalStringArray(args, "tags", out var newTags, out string? tagsErr))
                {
                    return ErrorResult(tagsErr!);
                }
                ticket.Tags = newTags ?? new List<string>();
            }

            if (HasNonNullProperty(args, "remove_tags"))
            {
                if (!TryGetOptionalStringArray(args, "remove_tags", out var remTags, out string? remErr))
                {
                    return ErrorResult(remErr!);
                }
                if (remTags != null && remTags.Count > 0 && ticket.Tags != null)
                {
                    var remSet = new HashSet<string>(remTags, StringComparer.OrdinalIgnoreCase);
                    ticket.Tags = ticket.Tags.Where(t => !remSet.Contains(t)).ToList();
                }
            }

            if (HasNonNullProperty(args, "add_tags"))
            {
                if (!TryGetOptionalStringArray(args, "add_tags", out var addTags, out string? addErr))
                {
                    return ErrorResult(addErr!);
                }
                if (addTags != null)
                {
                    ticket.Tags ??= new List<string>();
                    foreach (string t in addTags)
                    {
                        if (!ticket.Tags.Contains(t, StringComparer.OrdinalIgnoreCase))
                        {
                            ticket.Tags.Add(t);
                        }
                    }
                }
            }

            if (!_db.UpdateTicket(ticket))
            {
                return ErrorResult($"Failed to update ticket: {ticket.FormattedId}");
            }

            return TextResult(new
            {
                updated = true,
                ticket = MapFullTicket(ticket)
            });
        }

        private McpToolResult HandleSetTicketStatus(JsonElement args)
        {
            if (!TryGetRequiredString(args, "id", out string id, out string? idErr))
            {
                return ErrorResult(idErr!);
            }
            if (!TryGetRequiredString(args, "status", out string statusStr, out string? statusErr))
            {
                return ErrorResult(statusErr!);
            }
            if (!TryParseStatus(statusStr, out var newStatus))
            {
                return ErrorResult($"Invalid status '{statusStr}'. Valid values: draft, backlog, todo, doing, done, killed.");
            }

            var ticket = _db.GetTicketById(id);
            if (ticket == null)
            {
                return ErrorResult($"Ticket not found: {id}");
            }

            string previousStatus = ticket.Status.ToKey();
            ticket.Status = newStatus;

            if (!_db.UpdateTicket(ticket))
            {
                return ErrorResult($"Failed to update ticket status: {ticket.FormattedId}");
            }

            string? note = GetOptionalString(args, "note");
            bool noteAppended = false;
            if (!string.IsNullOrWhiteSpace(note))
            {
                _db.AppendStructuredNote(ticket.Id, note.Trim(), Environment.UserName);
                ticket = _db.GetTicketById(ticket.Id) ?? ticket;
                noteAppended = true;
            }

            return TextResult(new
            {
                id = ticket.FormattedId,
                previous_status = previousStatus,
                status = ticket.Status.ToKey(),
                note_appended = noteAppended,
                updated_at = FormatUtc(ticket.UpdatedAt),
                completed_at = FormatNullableUtc(ticket.CompletedAt),
                killed_at = FormatNullableUtc(ticket.KilledAt)
            });
        }

        private McpToolResult HandleAddNote(JsonElement args)
        {
            if (!TryGetRequiredString(args, "id", out string id, out string? idErr))
            {
                return ErrorResult(idErr!);
            }
            if (!TryGetRequiredString(args, "note", out string note, out string? noteErr))
            {
                return ErrorResult(noteErr!);
            }

            var ticket = _db.GetTicketById(id);
            if (ticket == null)
            {
                return ErrorResult($"Ticket not found: {id}");
            }

            string entry = BuildTimestampedNote(note);
            if (!_db.AppendStructuredNote(ticket.Id, note.Trim(), Environment.UserName))
            {
                return ErrorResult($"Failed to append note to ticket: {ticket.FormattedId}");
            }

            ticket = _db.GetTicketById(ticket.Id) ?? ticket;

            return TextResult(new
            {
                id = ticket.FormattedId,
                appended_entry = entry,
                updated_at = FormatUtc(ticket.UpdatedAt)
            });
        }

        private McpToolResult HandleDeleteTicket(JsonElement args)
        {
            if (!TryGetRequiredString(args, "id", out string id, out string? idErr))
            {
                return ErrorResult(idErr!);
            }

            var ticket = _db.GetTicketById(id);
            if (ticket == null)
            {
                return ErrorResult($"Ticket not found: {id}");
            }

            if (!_db.DeleteTicket(ticket.Id))
            {
                return ErrorResult($"Failed to delete ticket: {ticket.FormattedId}");
            }

            return TextResult(new
            {
                deleted = true,
                id = ticket.FormattedId,
                title = ticket.Title
            });
        }

        private McpToolResult HandleAttachFile(JsonElement args)
        {
            if (!TryGetRequiredString(args, "id", out string id, out string? idErr))
            {
                return ErrorResult(idErr!);
            }
            if (!TryGetRequiredString(args, "file_path", out string filePath, out string? fileErr))
            {
                return ErrorResult(fileErr!);
            }

            var ticket = _db.GetTicketById(id);
            if (ticket == null)
            {
                return ErrorResult($"Ticket not found: {id}");
            }

            if (!File.Exists(filePath))
            {
                return ErrorResult($"File not found: {filePath}");
            }

            string? customFileName = GetOptionalString(args, "file_name");
            var att = AttachmentStorageService.SaveAttachmentFile(ticket.Id, filePath, customFileName);
            _db.AddAttachment(att);

            return TextResult(new
            {
                attached = true,
                ticket_id = ticket.FormattedId,
                attachment = MapAttachment(att)
            });
        }

        private McpToolResult HandleGetAttachment(JsonElement args)
        {
            string? attachmentId = GetOptionalString(args, "attachment_id");
            string? ticketId = GetOptionalString(args, "ticket_id");
            string? fileName = GetOptionalString(args, "file_name");

            TicketAttachment? att = null;

            if (!string.IsNullOrWhiteSpace(attachmentId))
            {
                string targetId = attachmentId.Trim();
                if (!string.IsNullOrWhiteSpace(ticketId))
                {
                    var ticket = _db.GetTicketById(ticketId);
                    if (ticket == null)
                    {
                        return ErrorResult($"Ticket not found: {ticketId}");
                    }
                    att = ticket.Attachments?.FirstOrDefault(a => string.Equals(a.Id, targetId, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    att = _db.GetAllAttachmentsGrouped().Values
                        .SelectMany(list => list)
                        .FirstOrDefault(a => string.Equals(a.Id, targetId, StringComparison.OrdinalIgnoreCase));
                }

                if (att == null)
                {
                    return ErrorResult($"Attachment not found: {targetId}");
                }
            }
            else if (!string.IsNullOrWhiteSpace(ticketId) && !string.IsNullOrWhiteSpace(fileName))
            {
                var ticket = _db.GetTicketById(ticketId);
                if (ticket == null)
                {
                    return ErrorResult($"Ticket not found: {ticketId}");
                }

                string cleanName = fileName.Trim();
                att = ticket.Attachments?.FirstOrDefault(a => string.Equals(a.FileName, cleanName, StringComparison.OrdinalIgnoreCase));
                if (att == null)
                {
                    return ErrorResult($"Attachment '{cleanName}' not found on ticket {ticket.FormattedId}.");
                }
            }
            else
            {
                return ErrorResult("Provide either 'attachment_id' or both 'ticket_id' and 'file_name'.");
            }

            string fullPath = AttachmentStorageService.GetAttachmentFullPath(att);
            if (!File.Exists(fullPath))
            {
                return ErrorResult($"Attachment file is missing on disk: {fullPath}");
            }

            var fileInfo = new FileInfo(fullPath);
            string ext = att.FileExtension;
            string? imageMimeType = GetSupportedImageMimeType(ext);

            if (imageMimeType != null && fileInfo.Length <= MaxImageAttachmentBytes)
            {
                byte[] imageBytes = File.ReadAllBytes(fullPath);
                string base64 = Convert.ToBase64String(imageBytes);

                var metadataText = JsonSerializer.Serialize(new
                {
                    attachment = MapAttachment(att),
                    mime_type = imageMimeType,
                    inlined_as = "image"
                }, IndentedJsonOptions);

                return new McpToolResult(
                    new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = metadataText
                        },
                        new JsonObject
                        {
                            ["type"] = "image",
                            ["data"] = base64,
                            ["mimeType"] = imageMimeType
                        }
                    },
                    IsError: false
                );
            }

            if (IsTextAttachment(att, ext))
            {
                bool truncated = fileInfo.Length > MaxTextAttachmentBytes;
                string textContent = ReadUtf8Snippet(fullPath, MaxTextAttachmentBytes);

                return TextResult(new
                {
                    attachment = MapAttachment(att),
                    truncated,
                    content = textContent
                });
            }

            return TextResult(new
            {
                attachment = MapAttachment(att),
                inlined = false,
                note = imageMimeType != null
                    ? $"Image exceeds the {MaxImageAttachmentBytes / (1024 * 1024)} MB inline limit; inspect via full_path."
                    : "Binary attachment content was not inlined; inspect via full_path."
            });
        }

        private McpToolResult HandleDeleteAttachment(JsonElement args)
        {
            if (!TryGetRequiredString(args, "attachment_id", out string attachmentId, out string? err))
            {
                return ErrorResult(err!);
            }

            string cleanId = attachmentId.Trim();
            if (!_db.DeleteAttachment(cleanId))
            {
                return ErrorResult($"Attachment not found: {cleanId}");
            }

            return TextResult(new
            {
                deleted = true,
                attachment_id = cleanId
            });
        }

        private McpToolResult HandleUpsertApp(JsonElement args)
        {
            if (!TryGetRequiredString(args, "name", out string name, out string? err))
            {
                return ErrorResult(err!);
            }

            string cleanName = name.Trim().ToLowerInvariant();
            var existing = _db.GetAppCategories()
                .FirstOrDefault(a => string.Equals(a.Name, cleanName, StringComparison.OrdinalIgnoreCase));

            string? displayNameArg = GetOptionalString(args, "display_name");
            string displayName = !string.IsNullOrWhiteSpace(displayNameArg)
                ? displayNameArg.Trim()
                : existing?.DisplayName ?? cleanName;

            string? colorHexArg = GetOptionalString(args, "color_hex");
            string colorHex = !string.IsNullOrWhiteSpace(colorHexArg)
                ? colorHexArg.Trim()
                : existing?.ColorHex ?? "#0078D7";

            string description;
            if (HasNonNullProperty(args, "description"))
            {
                if (!TryGetStringProperty(args, "description", out string? descVal))
                {
                    return ErrorResult("Parameter 'description' must be a string.");
                }
                description = descVal ?? "";
            }
            else
            {
                description = existing?.Description ?? "";
            }

            if (!_db.AddAppCategory(cleanName, displayName, colorHex, description))
            {
                return ErrorResult($"Failed to save app category '{cleanName}'.");
            }

            _config.SyncKnownApps(new[] { cleanName });

            var saved = _db.GetAppCategories()
                .FirstOrDefault(a => string.Equals(a.Name, cleanName, StringComparison.OrdinalIgnoreCase));

            return TextResult(new
            {
                saved = true,
                app = saved != null
                    ? new
                    {
                        name = saved.Name,
                        display_name = saved.DisplayName,
                        color_hex = saved.ColorHex,
                        description = saved.Description,
                        open_count = saved.OpenCount,
                        total_count = saved.TotalCount
                    }
                    : new
                    {
                        name = cleanName,
                        display_name = displayName,
                        color_hex = colorHex,
                        description,
                        open_count = 0,
                        total_count = 0
                    }
            });
        }

        private McpToolResult HandleExportTickets(JsonElement args)
        {
            string? id = GetOptionalString(args, "id");
            string? formatArg = GetOptionalString(args, "format");
            string? outputDir = GetOptionalString(args, "output_dir");

            ExportFormat format;
            if (HasNonNullProperty(args, "format"))
            {
                if (!TryParseExportFormat(formatArg, out format))
                {
                    return ErrorResult($"Invalid export format '{formatArg}'. Valid values: zip, folder, markdown.");
                }
            }
            else
            {
                if (!TryParseExportFormat(_config.Settings.DefaultExportFormat, out format))
                {
                    format = ExportFormat.Zip;
                }
            }

            string destination = !string.IsNullOrWhiteSpace(outputDir)
                ? Path.GetFullPath(outputDir.Trim())
                : _config.GetExportDirectory();

            if (!string.IsNullOrWhiteSpace(id))
            {
                var ticket = _db.GetTicketById(id);
                if (ticket == null)
                {
                    return ErrorResult($"Ticket not found: {id}");
                }

                string path = TicketExportService.ExportTicket(ticket, destination, format);
                return TextResult(new
                {
                    exported = true,
                    path,
                    format = format.ToString().ToLowerInvariant(),
                    count = 1
                });
            }

            var allTickets = _db.GetAllTickets();
            if (allTickets.Count == 0)
            {
                return TextResult(new
                {
                    exported = false,
                    count = 0,
                    message = "No tickets found in database to export."
                });
            }

            string batchPath = TicketExportService.ExportBatchTickets(allTickets, destination, format);
            return TextResult(new
            {
                exported = true,
                path = batchPath,
                format = format.ToString().ToLowerInvariant(),
                count = allTickets.Count
            });
        }

        private object MapSummaryTicket(TicketItem t, Dictionary<string, string> appNames)
        {
            string appDisplayName = appNames.TryGetValue(t.App, out var dn) && !string.IsNullOrWhiteSpace(dn)
                ? dn
                : t.App;

            return new
            {
                id = t.FormattedId,
                ticket_number = t.TicketNumber,
                title = t.Title,
                app = t.App,
                app_display_name = appDisplayName,
                type = t.TicketType,
                status = t.Status.ToKey(),
                priority = t.Priority.ToKey(),
                tags = t.Tags ?? new List<string>(),
                attachment_count = t.AttachmentCount,
                has_description = !string.IsNullOrWhiteSpace(t.Description),
                has_notes = !string.IsNullOrWhiteSpace(t.Notes),
                created_at = FormatUtc(t.CreatedAt),
                updated_at = FormatUtc(t.UpdatedAt),
                completed_at = FormatNullableUtc(t.CompletedAt),
                killed_at = FormatNullableUtc(t.KilledAt)
            };
        }

        private object MapFullTicket(TicketItem t)
        {
            return new
            {
                id = t.FormattedId,
                ticket_number = t.TicketNumber,
                title = t.Title,
                app = t.App,
                app_display_name = _db.GetAppDisplayName(t.App),
                type = t.TicketType,
                status = t.Status.ToKey(),
                priority = t.Priority.ToKey(),
                tags = t.Tags ?? new List<string>(),
                description = t.Description ?? "",
                notes = t.Notes ?? "",
                attachment_count = t.AttachmentCount,
                attachments = (t.Attachments ?? new List<TicketAttachment>()).Select(MapAttachment).ToList(),
                created_at = FormatUtc(t.CreatedAt),
                updated_at = FormatUtc(t.UpdatedAt),
                completed_at = FormatNullableUtc(t.CompletedAt),
                killed_at = FormatNullableUtc(t.KilledAt)
            };
        }

        private static object MapAttachment(TicketAttachment att)
        {
            return new
            {
                id = att.Id,
                file_name = att.FileName,
                file_size_bytes = att.FileSizeBytes,
                formatted_size = att.FormattedFileSize,
                is_image = att.IsImage,
                is_log_or_text = att.IsLogOrText,
                full_path = AttachmentStorageService.GetAttachmentFullPath(att),
                created_at = FormatUtc(att.CreatedAt)
            };
        }

        private McpToolResult HandleListArchivedTickets(JsonElement args)
        {
            string? app = GetOptionalString(args, "app");
            string? search = GetOptionalString(args, "search");
            var items = _db.GetAllArchivedTicketIndices(app, search);

            return TextResult(new
            {
                account = _activeAccount,
                count = items.Count,
                archived_tickets = items.Select(x => new
                {
                    id = x.Id,
                    ticket_number = x.TicketNumber,
                    app = x.App,
                    type = x.TicketType,
                    status = x.Status.ToKey(),
                    priority = x.Priority.ToKey(),
                    title = x.Title,
                    created_at = FormatUtc(x.CreatedAtUtc),
                    closed_at = FormatUtc(x.ClosedAtUtc),
                    archived_at = FormatUtc(x.ArchivedAtUtc),
                    archive_file = x.ArchiveFile,
                    archive_sha256 = x.ArchiveSha256,
                    attachment_count = x.AttachmentCount
                }).ToList()
            });
        }

        private McpToolResult HandlePullArchivedTicket(JsonElement args)
        {
            if (!TryGetRequiredString(args, "id", out string id, out string? idErr))
            {
                return ErrorResult(idErr!);
            }

            bool restore = GetOptionalBool(args, "restore") ?? false;
            var archiveSvc = new ColdArchiveService(_db, _config);
            var syncSvc = !string.IsNullOrWhiteSpace(_config.Settings.Sync?.ServerBaseUrl)
                ? new SyncService(_db, _config, _activeAccount)
                : null;

            var res = restore
                ? archiveSvc.RestoreArchivedTicketAsync(id, syncSvc).GetAwaiter().GetResult()
                : archiveSvc.PullArchivedTicketAsync(id, syncSvc).GetAwaiter().GetResult();

            if (!res.Success || res.Entry == null || res.Index == null)
            {
                return ErrorResult(res.Message);
            }

            return TextResult(new
            {
                restored = restore,
                pulled_from_remote = res.PulledFromRemote,
                archive_file = res.Index.ArchiveFile,
                ticket = MapFullTicket(res.Entry.Ticket)
            });
        }

        private McpToolResult HandleRunColdArchive(JsonElement args)
        {
            if (!TryGetOptionalInt(args, "older_than_days", out int? days, out string? dErr))
            {
                return ErrorResult(dErr!);
            }
            if (!TryGetOptionalInt(args, "max_shard_mb", out int? maxMb, out string? mErr))
            {
                return ErrorResult(mErr!);
            }

            var archiveSvc = new ColdArchiveService(_db, _config);
            var res = archiveSvc.RunColdArchive(days, maxMb);
            return TextResult(new
            {
                account = _activeAccount,
                archived_count = res.ArchivedCount,
                archived_ticket_ids = res.ArchivedTicketIds,
                shard_files_touched = res.ShardFilesTouched,
                message = res.Message
            });
        }

        private McpToolResult HandleSyncStatus()
        {
            var sync = _config.Settings.Sync ?? new SyncSettings();
            var secrets = AccountSecretStore.LoadSecrets(_activeAccount);
            bool hasSecret = !string.IsNullOrWhiteSpace(secrets.SyncBearerToken) ||
                             (!string.IsNullOrWhiteSpace(secrets.CustomAuthHeaderName) && !string.IsNullOrWhiteSpace(secrets.CustomAuthHeaderValue));

            return TextResult(new
            {
                account = _activeAccount,
                enabled = sync.Enabled,
                server_base_url = sync.ServerBaseUrl,
                remote_account_id = string.IsNullOrWhiteSpace(sync.RemoteAccountId) ? _activeAccount : sync.RemoteAccountId,
                auth_mode = sync.AuthMode,
                has_secret_configured = hasSecret,
                device_id = sync.DeviceId,
                pending_outbox_count = _db.GetPendingOutboxCount(),
                last_sync_at = _db.GetSyncState("last_sync_at"),
                last_sync_error = _db.GetSyncState("last_sync_error")
            });
        }

        private McpToolResult HandleSyncNow(JsonElement args)
        {
            bool force = GetOptionalBool(args, "force") ?? false;
            var syncSvc = new SyncService(_db, _config, _activeAccount);
            var res = syncSvc.SyncNowAsync(ignoreEnabledFlag: force).GetAwaiter().GetResult();
            if (!res.Success)
            {
                return ErrorResult(res.Message);
            }

            return TextResult(new
            {
                account = _activeAccount,
                pushed_count = res.PushedCount,
                pulled_count = res.PulledCount,
                blobs_uploaded = res.BlobsUploaded,
                blobs_downloaded = res.BlobsDownloaded,
                cursor = res.Cursor,
                message = res.Message
            });
        }

        private bool TryValidateAccount(JsonElement args, out string accountId, out string? error)
        {
            accountId = _defaultAccount;
            error = null;
            if (!HasNonNullProperty(args, "account")) return true;

            if (!TryGetStringProperty(args, "account", out string? requested) || string.IsNullOrWhiteSpace(requested))
            {
                return true;
            }

            if (!AccountService.TryResolveAccount(requested, out var profile, out error) || profile == null)
            {
                return false;
            }

            accountId = profile.Id;
            return true;
        }

        private static bool TryParseStatus(string? value, out TicketStatus status)
        {
            return TicketStatusExtensions.TryParseStatus(value, out status);
        }

        private static bool TryParsePriority(string? value, out TicketPriority priority)
        {
            return TicketPriorityExtensions.TryParsePriority(value, out priority);
        }

        private static bool TryParseExportFormat(string? value, out ExportFormat format)
        {
            format = default;
            if (string.IsNullOrWhiteSpace(value)) return false;

            switch (value.Trim().ToLowerInvariant())
            {
                case "zip":
                    format = ExportFormat.Zip;
                    return true;
                case "folder":
                case "dir":
                    format = ExportFormat.Folder;
                    return true;
                case "markdown":
                case "md":
                    format = ExportFormat.Markdown;
                    return true;
                default:
                    return false;
            }
        }

        private static string? GetSupportedImageMimeType(string ext) => ext switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            _ => null
        };

        private static bool IsTextAttachment(TicketAttachment att, string ext)
        {
            return att.IsLogOrText || ExtraTextExtensions.Contains(ext);
        }

        private static string ReadUtf8Snippet(string fullPath, int maxBytes)
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int toRead = (int)Math.Min(maxBytes, fs.Length);
            byte[] buffer = new byte[toRead];
            int totalRead = 0;
            while (totalRead < toRead)
            {
                int read = fs.Read(buffer, totalRead, toRead - totalRead);
                if (read == 0) break;
                totalRead += read;
            }
            return Encoding.UTF8.GetString(buffer, 0, totalRead);
        }

        private static string BuildTimestampedNote(string note)
        {
            return $"[{DateTime.Now:yyyy-MM-dd HH:mm}] {note.Trim()}";
        }

        private static string AppendNoteEntry(string? existingNotes, string entry)
        {
            if (string.IsNullOrWhiteSpace(existingNotes))
            {
                return entry;
            }
            return existingNotes.TrimEnd() + Environment.NewLine + entry;
        }

        private static string FormatUtc(DateTime dt)
        {
            DateTime utc = dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            return utc.ToString("o");
        }

        private static string? FormatNullableUtc(DateTime? dt)
        {
            return dt.HasValue ? FormatUtc(dt.Value) : null;
        }

        private static McpToolResult TextResult(object payload)
        {
            string json = JsonSerializer.Serialize(payload, IndentedJsonOptions);
            return new McpToolResult(
                new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = json
                    }
                },
                IsError: false
            );
        }

        private static McpToolResult ErrorResult(string message)
        {
            return new McpToolResult(
                new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = message
                    }
                },
                IsError: true
            );
        }

        private static JsonObject BuildTool(
            string name,
            string description,
            JsonObject inputSchema,
            bool readOnly,
            bool destructive,
            bool idempotent)
        {
            return new JsonObject
            {
                ["name"] = name,
                ["description"] = description,
                ["inputSchema"] = inputSchema,
                ["annotations"] = new JsonObject
                {
                    ["readOnlyHint"] = readOnly,
                    ["destructiveHint"] = destructive,
                    ["idempotentHint"] = idempotent,
                    ["openWorldHint"] = false
                }
            };
        }

        private static JsonObject Prop(string type, string description) => new()
        {
            ["type"] = type,
            ["description"] = description
        };

        private static JsonObject PropEnum(string description, params string[] values)
        {
            var arr = new JsonArray();
            foreach (string v in values)
            {
                arr.Add(v);
            }
            return new JsonObject
            {
                ["type"] = "string",
                ["description"] = description,
                ["enum"] = arr
            };
        }

        private static JsonObject PropStringArray(string description) => new()
        {
            ["type"] = "array",
            ["description"] = description,
            ["items"] = new JsonObject
            {
                ["type"] = "string"
            }
        };

        private static bool HasNonNullProperty(JsonElement obj, string name)
        {
            return obj.ValueKind == JsonValueKind.Object &&
                   obj.TryGetProperty(name, out var prop) &&
                   prop.ValueKind != JsonValueKind.Null &&
                   prop.ValueKind != JsonValueKind.Undefined;
        }

        private static string? GetOptionalString(JsonElement obj, string name)
        {
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var prop))
            {
                return null;
            }
            return prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
        }

        private static bool TryGetStringProperty(JsonElement obj, string name, out string? value)
        {
            value = null;
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var prop))
            {
                return false;
            }
            if (prop.ValueKind != JsonValueKind.String)
            {
                return false;
            }
            value = prop.GetString();
            return true;
        }

        private static bool TryGetRequiredString(JsonElement obj, string name, out string value, out string? error)
        {
            value = "";
            error = null;

            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            {
                error = $"Missing required parameter '{name}'.";
                return false;
            }
            if (prop.ValueKind != JsonValueKind.String)
            {
                error = $"Parameter '{name}' must be a string.";
                return false;
            }
            string? raw = prop.GetString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = $"Parameter '{name}' cannot be empty.";
                return false;
            }
            value = raw;
            return true;
        }

        private static bool? GetOptionalBool(JsonElement obj, string name)
        {
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var prop))
            {
                return null;
            }
            return prop.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null
            };
        }

        private static bool TryGetOptionalInt(JsonElement obj, string name, out int? value, out string? error)
        {
            value = null;
            error = null;
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            {
                return true;
            }
            if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out int num))
            {
                error = $"Parameter '{name}' must be an integer.";
                return false;
            }
            value = num;
            return true;
        }

        private static bool TryGetOptionalStringArray(JsonElement obj, string name, out List<string>? list, out string? error)
        {
            list = null;
            error = null;
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            {
                return true;
            }
            if (prop.ValueKind != JsonValueKind.Array)
            {
                error = $"Parameter '{name}' must be an array of strings.";
                return false;
            }

            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in prop.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    error = $"All elements in '{name}' must be strings.";
                    return false;
                }
                string? val = item.GetString();
                if (!string.IsNullOrWhiteSpace(val))
                {
                    string trimmed = val.Trim();
                    if (seen.Add(trimmed))
                    {
                        result.Add(trimmed);
                    }
                }
            }

            list = result;
            return true;
        }
    }
}
