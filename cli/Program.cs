using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using KerkenezTicket.Models;
using KerkenezTicket.Services;

namespace KerkenezTicket.CLI
{
    internal sealed class GlobalCliOptions
    {
        public bool Json { get; set; }
        public string? Account { get; set; }
        public string? DataDir { get; set; }
        public string? DbPath { get; set; }
    }

    class Program
    {
        static int Main(string[] args)
        {
            bool jsonFlag = false;
            try
            {
                if (args == null || args.Length == 0)
                {
                    PrintHelp();
                    return CliExitCode.Success;
                }

                string rawFirst = args[0].ToLowerInvariant().TrimStart('-', '/');

                if (rawFirst == "mcp")
                {
                    return Mcp.McpServer.Run(args.Skip(1).ToArray());
                }

                if (rawFirst == "skill")
                {
                    TrySetUtf8Output();
                    Console.Write(SkillTemplate.Content);
                    if (!SkillTemplate.Content.EndsWith('\n')) Console.WriteLine();
                    return CliExitCode.Success;
                }

                if (!ExtractGlobalOptions(args, out var global, out var cmdArgs, out string? globalErr))
                {
                    jsonFlag = global.Json;
                    return WriteError(globalErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                }

                jsonFlag = global.Json;
                if (global.Json)
                {
                    TrySetUtf8Output();
                }

                // Apply --data-dir BEFORE touching ConfigService or TicketDatabaseService static fields.
                if (!string.IsNullOrWhiteSpace(global.DataDir))
                {
                    Environment.SetEnvironmentVariable("KTICKET_DATA_DIR", Path.GetFullPath(global.DataDir));
                }

                if (cmdArgs.Length == 0)
                {
                    PrintHelp();
                    return CliExitCode.Success;
                }

                string command = cmdArgs[0].ToLowerInvariant().TrimStart('-', '/');
                string[] subArgs = cmdArgs.Skip(1).ToArray();

                // Commands that don't require account bucket validation
                switch (command)
                {
                    case "help":
                    case "?":
                    case "h":
                        PrintHelp();
                        return CliExitCode.Success;

                    case "register":
                    case "install":
                        return HandleRegister();

                    case "uninstall":
                        return HandleCliUninstall(subArgs);

                    case "accounts":
                    case "account":
                        return HandleAccounts(subArgs, global);
                }

                if (!TryResolveAccount(global, out string resolvedAccount, out string? accountErr))
                {
                    return WriteError(accountErr!, "account_not_found", CliExitCode.NotFound, global.Json);
                }

                switch (command)
                {
                    case "add":
                    case "new":
                    case "create":
                        return HandleAdd(subArgs, global, resolvedAccount);

                    case "list":
                    case "ls":
                    case "all":
                        return HandleList(subArgs, global, resolvedAccount);

                    case "view":
                    case "show":
                    case "get":
                        return HandleView(subArgs, global);

                    case "status":
                    case "set-status":
                        return HandleStatus(subArgs, global, resolvedAccount);

                    case "draft":
                        return HandleQuickStatus(subArgs, TicketStatus.Draft, global, resolvedAccount);

                    case "backlog":
                        return HandleQuickStatus(subArgs, TicketStatus.Backlog, global, resolvedAccount);

                    case "todo":
                        return HandleQuickStatus(subArgs, TicketStatus.Todo, global, resolvedAccount);

                    case "doing":
                        return HandleQuickStatus(subArgs, TicketStatus.Doing, global, resolvedAccount);

                    case "done":
                    case "resolve":
                    case "close":
                        return HandleQuickStatus(subArgs, TicketStatus.Done, global, resolvedAccount);

                    case "kill":
                    case "drop":
                    case "cancel":
                        return HandleQuickStatus(subArgs, TicketStatus.Killed, global, resolvedAccount);

                    case "note":
                    case "append":
                        return HandleNote(subArgs, global, resolvedAccount);

                    case "edit":
                    case "notes":
                        return HandleEdit(subArgs, global, resolvedAccount);

                    case "attach":
                        return HandleAttach(subArgs, global, resolvedAccount);

                    case "delete":
                    case "del":
                    case "rm":
                        return HandleDelete(subArgs, global, resolvedAccount);

                    case "export":
                    case "backup":
                        return HandleExport(subArgs, global);

                    case "export-readable":
                    case "export-md":
                    case "md-export":
                        return HandleExportReadable(subArgs, global);

                    case "archive":
                    case "archives":
                        return HandleArchive(subArgs, global, resolvedAccount);

                    case "sync":
                        return HandleSync(subArgs, global, resolvedAccount);

                    default:
                        if (!cmdArgs[0].StartsWith("-"))
                        {
                            return HandleAdd(cmdArgs, global, resolvedAccount);
                        }
                        return WriteError($"Unknown command: {cmdArgs[0]}", "unknown_command", CliExitCode.InvalidArguments, global.Json);
                }
            }
            catch (Exception ex)
            {
                return WriteError(ex.Message, "unexpected_error", CliExitCode.GeneralError, jsonFlag);
            }
        }

        private static bool ExtractGlobalOptions(
            string[] args,
            out GlobalCliOptions options,
            out string[] remainingArgs,
            out string? error)
        {
            options = new GlobalCliOptions();
            error = null;
            var remaining = new List<string>(args.Length);

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];

                if (arg.Equals("--json", StringComparison.OrdinalIgnoreCase))
                {
                    options.Json = true;
                    continue;
                }

                if (TryMatchFlagValue(args, ref i, "--account", out string? accountVal, out error))
                {
                    if (error != null) { remainingArgs = Array.Empty<string>(); return false; }
                    options.Account = accountVal;
                    continue;
                }

                if (TryMatchFlagValue(args, ref i, "--data-dir", out string? dataDirVal, out error))
                {
                    if (error != null) { remainingArgs = Array.Empty<string>(); return false; }
                    options.DataDir = dataDirVal;
                    continue;
                }

                if (TryMatchFlagValue(args, ref i, "--db", out string? dbVal, out error))
                {
                    if (error != null) { remainingArgs = Array.Empty<string>(); return false; }
                    options.DbPath = dbVal;
                    continue;
                }

                remaining.Add(arg);
            }

            remainingArgs = remaining.ToArray();
            return true;
        }

        private static bool TryMatchFlagValue(
            string[] args,
            ref int index,
            string flagName,
            out string? value,
            out string? error)
        {
            value = null;
            error = null;
            string arg = args[index];

            if (arg.Equals(flagName, StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 >= args.Length)
                {
                    error = $"Option '{flagName}' requires a value.";
                    return true;
                }
                value = args[++index];
                return true;
            }

            string prefix = flagName + "=";
            if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                value = arg.Substring(prefix.Length);
                if (string.IsNullOrWhiteSpace(value))
                {
                    error = $"Option '{flagName}' cannot be empty.";
                }
                return true;
            }

            return false;
        }

        private static bool TryResolveAccount(GlobalCliOptions global, out string accountId, out string? error)
        {
            string? requested = !string.IsNullOrWhiteSpace(global.Account)
                ? global.Account
                : Environment.GetEnvironmentVariable("KTICKET_ACCOUNT");

            if (!AccountService.TryResolveAccount(requested, out var profile, out error) || profile == null)
            {
                accountId = "";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(requested))
            {
                AccountService.SetActiveAccount(profile.Id, persist: false);
            }

            accountId = profile.Id;
            return true;
        }

        private static TicketDatabaseService OpenDatabase(GlobalCliOptions global, out ConfigService config, out string resolvedDbPath)
        {
            config = new ConfigService();

            if (!string.IsNullOrWhiteSpace(global.DbPath))
            {
                resolvedDbPath = Path.GetFullPath(global.DbPath.Trim());
            }
            else if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KTICKET_DATA_DIR")) &&
                     !string.IsNullOrWhiteSpace(config.Settings.DatabasePath))
            {
                resolvedDbPath = config.Settings.DatabasePath;
            }
            else
            {
                resolvedDbPath = ConfigService.DatabaseFilePath;
            }

            var db = new TicketDatabaseService(resolvedDbPath)
            {
                RecordSyncOutbox = config.Settings.Sync?.Enabled ?? false,
                LocalDeviceId = string.IsNullOrWhiteSpace(config.Settings.Sync?.DeviceId) ? "local" : config.Settings.Sync.DeviceId
            };
            return db;
        }

        private static int HandleAccounts(string[] args, GlobalCliOptions global)
        {
            AccountService.EnsureInitialized();
            string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";

            switch (sub)
            {
                case "list":
                case "ls":
                case "current":
                {
                    if (!TryResolveAccount(global, out string resolvedId, out string? accErr))
                    {
                        return WriteError(accErr!, "account_not_found", CliExitCode.NotFound, global.Json);
                    }

                    var allProfiles = AccountService.ListAccounts();
                    var dtos = allProfiles.Select(p =>
                    {
                        string folder = AccountService.GetAccountFolder(p.Id);
                        return new AccountDto
                        {
                            Id = p.Id,
                            Name = p.Name,
                            Active = string.Equals(p.Id, resolvedId, StringComparison.OrdinalIgnoreCase),
                            DataDir = folder,
                            DatabasePath = Path.Combine(folder, "tickets.db")
                        };
                    }).ToList();

                    if (global.Json)
                    {
                        if (sub == "current")
                        {
                            var activeDto = dtos.First(d => d.Active);
                            Console.WriteLine(JsonSerializer.Serialize(activeDto, CliJsonContext.Default.AccountDto));
                        }
                        else
                        {
                            var resp = new AccountsResponse
                            {
                                ActiveAccount = resolvedId,
                                Accounts = dtos
                            };
                            Console.WriteLine(JsonSerializer.Serialize(resp, CliJsonContext.Default.AccountsResponse));
                        }
                        return CliExitCode.Success;
                    }

                    Console.WriteLine();
                    Console.WriteLine($"{"ID",-14} {"ACTIVE",-8} {"NAME",-22} {"DATABASE"}");
                    Console.WriteLine(new string('-', 86));
                    foreach (var d in dtos)
                    {
                        Console.WriteLine($"{d.Id,-14} {(d.Active ? "*" : ""),-8} {d.Name,-22} {d.DatabasePath}");
                    }
                    Console.WriteLine();
                    return CliExitCode.Success;
                }

                case "add":
                case "create":
                {
                    if (args.Length < 2 || args[1].StartsWith("-"))
                    {
                        return WriteError("Usage: kticket accounts add <id> [--name <name>] [--prefix <KT->] [--use] [--json]", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                    }

                    string newId = args[1];
                    string? displayName = null;
                    string? prefix = null;
                    bool setActive = false;

                    for (int i = 2; i < args.Length; i++)
                    {
                        string a = args[i].ToLowerInvariant();
                        if (a == "--name" && TryRequireNext(args, ref i, args[i], out string nm, out string? nmErr))
                            displayName = nm;
                        else if (a == "--name")
                            return WriteError("Option '--name' requires a value.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        else if (a == "--prefix" && TryRequireNext(args, ref i, args[i], out string pf, out string? pfErr))
                            prefix = pf;
                        else if (a == "--prefix")
                            return WriteError("Option '--prefix' requires a value.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        else if (a == "--use")
                            setActive = true;
                        else
                            return WriteError($"Unknown option for accounts add: {args[i]}", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                    }

                    AccountProfile created;
                    try
                    {
                        created = AccountService.CreateAccount(newId, displayName, prefix, setActive);
                    }
                    catch (ArgumentException ex)
                    {
                        return WriteError(ex.Message, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                    }
                    catch (InvalidOperationException ex)
                    {
                        return WriteError(ex.Message, "conflict", CliExitCode.ConflictOrLocked, global.Json);
                    }

                    string folder = AccountService.GetAccountFolder(created.Id);
                    var dto = new AccountDto
                    {
                        Id = created.Id,
                        Name = created.Name,
                        Active = string.Equals(AccountService.ActiveAccountId, created.Id, StringComparison.OrdinalIgnoreCase),
                        DataDir = folder,
                        DatabasePath = Path.Combine(folder, "tickets.db")
                    };

                    if (global.Json)
                    {
                        var resp = new AccountMutationResponse
                        {
                            Ok = true,
                            Action = "created",
                            ActiveAccount = AccountService.ActiveAccountId,
                            Account = dto
                        };
                        Console.WriteLine(JsonSerializer.Serialize(resp, CliJsonContext.Default.AccountMutationResponse));
                        return CliExitCode.Success;
                    }

                    Console.ForegroundColor = ConsoleColor.Green;
                    Console.WriteLine($"[SUCCESS] Created account '{created.Id}' ({created.Name}) at {folder}");
                    Console.ResetColor();
                    return CliExitCode.Success;
                }

                case "use":
                case "switch":
                {
                    if (args.Length < 2 || args[1].StartsWith("-"))
                    {
                        return WriteError("Usage: kticket accounts use <id|name> [--json]", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                    }

                    if (!AccountService.SetActiveAccount(args[1], persist: true))
                    {
                        return WriteError($"Account '{args[1]}' not found.", "account_not_found", CliExitCode.NotFound, global.Json);
                    }

                    var active = AccountService.GetActiveAccount();
                    string folder = AccountService.GetAccountFolder(active.Id);
                    var dto = new AccountDto
                    {
                        Id = active.Id,
                        Name = active.Name,
                        Active = true,
                        DataDir = folder,
                        DatabasePath = Path.Combine(folder, "tickets.db")
                    };

                    if (global.Json)
                    {
                        var resp = new AccountMutationResponse
                        {
                            Ok = true,
                            Action = "switched",
                            ActiveAccount = active.Id,
                            Account = dto
                        };
                        Console.WriteLine(JsonSerializer.Serialize(resp, CliJsonContext.Default.AccountMutationResponse));
                        return CliExitCode.Success;
                    }

                    Console.ForegroundColor = ConsoleColor.Green;
                    Console.WriteLine($"[SUCCESS] Switched active account to '{active.Id}' ({active.Name}).");
                    Console.ResetColor();
                    return CliExitCode.Success;
                }

                case "remove":
                case "delete":
                case "rm":
                {
                    if (args.Length < 2 || args[1].StartsWith("-"))
                    {
                        return WriteError("Usage: kticket accounts remove <id> [--delete-data] [--yes] [--json]", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                    }

                    string target = args[1].Trim().ToLowerInvariant();
                    if (target == "default")
                    {
                        return WriteError("The 'default' account cannot be removed.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                    }

                    bool deleteData = args.Any(a => a.Equals("--delete-data", StringComparison.OrdinalIgnoreCase));
                    bool autoYes = args.Any(a => a.Equals("--yes", StringComparison.OrdinalIgnoreCase) || a.Equals("-y", StringComparison.OrdinalIgnoreCase));

                    if (!AccountService.TryResolveAccount(target, out var resolved, out string? err) || resolved == null)
                    {
                        return WriteError(err!, "account_not_found", CliExitCode.NotFound, global.Json);
                    }

                    if (deleteData && !autoYes)
                    {
                        if (global.Json)
                        {
                            return WriteError("Non-interactive account removal with --delete-data and --json requires --yes.", "confirmation_required", CliExitCode.InvalidArguments, global.Json);
                        }
                        Console.Write($"Delete account '{resolved.Id}' and ALL its local tickets/archives? [y/N]: ");
                        string? ans = Console.ReadLine();
                        if (!string.Equals(ans?.Trim(), "y", StringComparison.OrdinalIgnoreCase))
                        {
                            Console.WriteLine("Cancelled.");
                            return CliExitCode.Success;
                        }
                    }

                    AccountService.DeleteAccount(resolved.Id, deleteData);
                    if (deleteData) AccountSecretStore.DeleteSecrets(resolved.Id);

                    if (global.Json)
                    {
                        var resp = new AccountMutationResponse
                        {
                            Ok = true,
                            Action = "removed",
                            ActiveAccount = AccountService.ActiveAccountId
                        };
                        Console.WriteLine(JsonSerializer.Serialize(resp, CliJsonContext.Default.AccountMutationResponse));
                        return CliExitCode.Success;
                    }

                    Console.ForegroundColor = ConsoleColor.Green;
                    Console.WriteLine($"[SUCCESS] Removed account '{resolved.Id}'{(deleteData ? " and its data folder" : "")}.");
                    Console.ResetColor();
                    return CliExitCode.Success;
                }

                default:
                    return WriteError($"Unknown accounts subcommand '{args[0]}'. Expected: list | current | add | use | remove.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
            }
        }

        private static int HandleAdd(string[] args, GlobalCliOptions global, string accountId)
        {
            if (args.Length == 0)
            {
                return WriteError("Usage: kticket add \"<title>\" [-a <app>] [-p <priority>] [-t <type>] [-d <desc>|--desc-file <path>] [-s <status>] [--json]", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
            }

            var db = OpenDatabase(global, out var configService, out _);

            string title = "";
            string app = configService.Settings.DefaultApp;
            string priorityRaw = configService.Settings.DefaultPriority;
            string type = configService.Settings.DefaultType;
            string desc = "";
            string notes = "";
            string statusRaw = "todo";
            string? descFile = null;
            string? noteFile = null;
            var tags = new List<string>();
            var attachFiles = new List<string>();

            int i = 0;
            if (!args[0].StartsWith("-"))
            {
                title = args[0];
                i = 1;
            }

            while (i < args.Length)
            {
                string arg = args[i];
                string lower = arg.ToLowerInvariant();

                switch (lower)
                {
                    case "--title":
                        if (!TryRequireNext(args, ref i, arg, out title, out string? titleErr))
                            return WriteError(titleErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "-a":
                    case "--app":
                        if (!TryRequireNext(args, ref i, arg, out app, out string? appErr))
                            return WriteError(appErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "-p":
                    case "--priority":
                        if (!TryRequireNext(args, ref i, arg, out priorityRaw, out string? priErr))
                            return WriteError(priErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "-t":
                    case "--type":
                        if (!TryRequireNext(args, ref i, arg, out type, out string? typeErr))
                            return WriteError(typeErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "-d":
                    case "--desc":
                    case "--description":
                        if (!TryRequireNext(args, ref i, arg, out desc, out string? descErr))
                            return WriteError(descErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "--desc-file":
                        if (!TryRequireNext(args, ref i, arg, out descFile, out string? dfErr))
                            return WriteError(dfErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "--notes":
                        if (!TryRequireNext(args, ref i, arg, out notes, out string? notesErr))
                            return WriteError(notesErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "--note-file":
                        if (!TryRequireNext(args, ref i, arg, out noteFile, out string? nfErr))
                            return WriteError(nfErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "-s":
                    case "--status":
                        if (!TryRequireNext(args, ref i, arg, out statusRaw, out string? stErr))
                            return WriteError(stErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "--tag":
                    case "--tags":
                    case "--add-tag":
                        if (!TryRequireNext(args, ref i, arg, out string tagList, out string? tagErr))
                            return WriteError(tagErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        AddTagsUnique(tags, tagList);
                        break;
                    case "--attach":
                    case "-att":
                    case "-f":
                    case "--file":
                        if (!TryRequireNext(args, ref i, arg, out string attPath, out string? attErr))
                            return WriteError(attErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        attachFiles.Add(attPath.Trim());
                        break;
                    default:
                        if (arg.StartsWith("-"))
                        {
                            return WriteError($"Unknown option for add: {arg}", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        }
                        if (string.IsNullOrEmpty(title))
                        {
                            title = arg;
                        }
                        else
                        {
                            return WriteError($"Unexpected argument: {arg}", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        }
                        i++;
                        continue;
                }

                i++;
            }

            if (string.IsNullOrWhiteSpace(title))
            {
                return WriteError("Ticket title is required.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
            }

            if (!TicketPriorityExtensions.TryParsePriority(priorityRaw, out var priority))
            {
                return WriteError($"Invalid priority '{priorityRaw}'. Valid values: low, medium, high, urgent.", "invalid_priority", CliExitCode.InvalidArguments, global.Json);
            }

            if (!TicketStatusExtensions.TryParseStatus(statusRaw, out var status))
            {
                return WriteError($"Invalid status '{statusRaw}'. Valid values: draft, backlog, todo, doing, done, killed.", "invalid_status", CliExitCode.InvalidArguments, global.Json);
            }

            if (descFile != null)
            {
                if (!TryReadTextFileOrStdin(descFile, out desc, out string? fileErr))
                    return WriteError(fileErr!, "file_not_found", CliExitCode.FileNotFound, global.Json);
            }

            if (noteFile != null)
            {
                if (!TryReadTextFileOrStdin(noteFile, out notes, out string? fileErr))
                    return WriteError(fileErr!, "file_not_found", CliExitCode.FileNotFound, global.Json);
            }

            foreach (var f in attachFiles)
            {
                if (!File.Exists(f))
                {
                    return WriteError($"Attachment file not found: {f}", "file_not_found", CliExitCode.FileNotFound, global.Json);
                }
            }

            DateTime nowUtc = DateTime.UtcNow;
            var ticket = new TicketItem
            {
                Title = title.Trim(),
                App = string.IsNullOrWhiteSpace(app) ? "general" : app.Trim().ToLowerInvariant(),
                TicketType = TicketTypeHelper.NormalizeType(type),
                Priority = priority,
                Status = status,
                Description = desc.Trim(),
                Notes = notes.Trim(),
                Tags = tags,
                CompletedAt = status == TicketStatus.Done ? nowUtc : null,
                KilledAt = status == TicketStatus.Killed ? nowUtc : null
            };

            var created = db.AddTicket(ticket);
            configService.SyncKnownApps(new[] { created.App });

            foreach (var f in attachFiles)
            {
                var att = AttachmentStorageService.SaveAttachmentFile(created.Id, f);
                db.AddAttachment(att);
                created.Attachments.Add(att);
            }

            if (global.Json)
            {
                var resp = new TicketMutationResponse
                {
                    Ok = true,
                    Action = "created",
                    Account = accountId,
                    Ticket = MapFullTicketDto(created, db)
                };
                Console.WriteLine(JsonSerializer.Serialize(resp, CliJsonContext.Default.TicketMutationResponse));
                return CliExitCode.Success;
            }

            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write("[SUCCESS] ");
            Console.ResetColor();
            Console.WriteLine($"Created ticket {created.FormattedId}");
            Console.WriteLine(new string('-', 50));
            Console.WriteLine($"  Title:    {created.Title}");
            Console.WriteLine($"  App:      {created.App}");
            Console.WriteLine($"  Type:     {created.TicketType}");
            Console.WriteLine($"  Priority: {created.Priority.ToDisplayName()}");
            Console.WriteLine($"  Status:   {created.Status.ToDisplayName()}");
            if (created.Tags != null && created.Tags.Count > 0)
            {
                Console.WriteLine($"  Tags:     {string.Join(", ", created.Tags)}");
            }
            if (created.Attachments != null && created.Attachments.Count > 0)
            {
                Console.WriteLine($"  Attachments ({created.Attachments.Count}):");
                foreach (var a in created.Attachments)
                {
                    Console.WriteLine($"    - {a.FileName} ({a.FormattedFileSize})");
                }
            }
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"  Storage:  {ConfigService.DatabaseFilePath}");
            Console.ResetColor();

            return CliExitCode.Success;
        }

        private static int HandleList(string[] args, GlobalCliOptions global, string accountId)
        {
            var db = OpenDatabase(global, out _, out _);

            string? app = null;
            string? type = null;
            TicketStatus? status = null;
            TicketPriority? priority = null;
            string? tag = null;
            string? search = null;
            bool openOnly = false;
            int? limit = null;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                string lower = arg.ToLowerInvariant();

                switch (lower)
                {
                    case "-a":
                    case "--app":
                        if (!TryRequireNext(args, ref i, arg, out app, out string? appErr))
                            return WriteError(appErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "-t":
                    case "--type":
                        if (!TryRequireNext(args, ref i, arg, out type, out string? typeErr))
                            return WriteError(typeErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "-s":
                    case "--status":
                        if (!TryRequireNext(args, ref i, arg, out string statusStr, out string? stErr))
                            return WriteError(stErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        if (!TicketStatusExtensions.TryParseStatus(statusStr, out var parsedStatus))
                            return WriteError($"Invalid status '{statusStr}'. Valid values: draft, backlog, todo, doing, done, killed.", "invalid_status", CliExitCode.InvalidArguments, global.Json);
                        status = parsedStatus;
                        break;
                    case "-p":
                    case "--priority":
                        if (!TryRequireNext(args, ref i, arg, out string priStr, out string? priErr))
                            return WriteError(priErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        if (!TicketPriorityExtensions.TryParsePriority(priStr, out var parsedPri))
                            return WriteError($"Invalid priority '{priStr}'. Valid values: low, medium, high, urgent.", "invalid_priority", CliExitCode.InvalidArguments, global.Json);
                        priority = parsedPri;
                        break;
                    case "--tag":
                        if (!TryRequireNext(args, ref i, arg, out tag, out string? tagErr))
                            return WriteError(tagErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "--search":
                    case "-q":
                        if (!TryRequireNext(args, ref i, arg, out search, out string? qErr))
                            return WriteError(qErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "--open-only":
                        openOnly = true;
                        break;
                    case "--limit":
                        if (!TryRequireNext(args, ref i, arg, out string limitStr, out string? limErr))
                            return WriteError(limErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        if (!int.TryParse(limitStr, out int parsedLimit) || parsedLimit < 1)
                            return WriteError($"Invalid limit '{limitStr}'. Must be an integer >= 1.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        limit = parsedLimit;
                        break;
                    case "--all":
                        status = null;
                        openOnly = false;
                        break;
                    default:
                        return WriteError($"Unknown option for list: {arg}", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                }
            }

            IEnumerable<TicketItem> query = db.GetFilteredTickets(app, type, status, search);

            if (priority.HasValue)
            {
                query = query.Where(t => t.Priority == priority.Value);
            }

            if (!string.IsNullOrWhiteSpace(tag))
            {
                string cleanTag = tag.Trim();
                query = query.Where(t => t.Tags != null && t.Tags.Any(tg => string.Equals(tg, cleanTag, StringComparison.OrdinalIgnoreCase)));
            }

            if (!status.HasValue && openOnly)
            {
                query = query.Where(t => t.Status != TicketStatus.Draft && t.Status != TicketStatus.Done && t.Status != TicketStatus.Killed);
            }

            var matched = query.ToList();
            int totalMatched = matched.Count;

            if (limit.HasValue)
            {
                matched = matched.Take(limit.Value).ToList();
            }

            var appNames = db.GetAppDisplayNameMap();
            var stats = db.GetStatistics(app);

            if (global.Json)
            {
                var resp = new TicketListResponse
                {
                    Account = accountId,
                    Count = matched.Count,
                    TotalMatched = totalMatched,
                    Stats = new StatsDto
                    {
                        Total = stats.Total,
                        Open = stats.Backlog + stats.Todo + stats.Doing,
                        Draft = stats.Draft,
                        Backlog = stats.Backlog,
                        Todo = stats.Todo,
                        Doing = stats.Doing,
                        Done = stats.Done,
                        Killed = stats.Killed
                    },
                    Tickets = matched.Select(t => MapSummaryTicketDto(t, appNames)).ToList()
                };
                Console.WriteLine(JsonSerializer.Serialize(resp, CliJsonContext.Default.TicketListResponse));
                return CliExitCode.Success;
            }

            if (matched.Count == 0)
            {
                Console.WriteLine("No tickets found matching the criteria.");
                return CliExitCode.Success;
            }

            Console.WriteLine();
            Console.WriteLine($"{"ID",-8} {"APP",-14} {"TYPE",-12} {"STATUS",-10} {"PRIORITY",-10} {"TITLE"}");
            Console.WriteLine(new string('-', 89));

            foreach (var t in matched)
            {
                Console.ForegroundColor = ConsoleColor.Cyan;
                Console.Write($"{t.FormattedId,-8} ");

                Console.ForegroundColor = ConsoleColor.White;
                string appDisp = appNames.TryGetValue(t.App, out var dn) && !string.IsNullOrWhiteSpace(dn) ? dn : t.App;
                if (appDisp.Length > 14) appDisp = appDisp.Substring(0, 13) + "…";
                Console.Write($"{appDisp,-14} ");

                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.Write($"{t.TicketType,-12} ");

                switch (t.Status)
                {
                    case TicketStatus.Draft:
                        Console.ForegroundColor = ConsoleColor.DarkCyan;
                        break;
                    case TicketStatus.Backlog:
                        Console.ForegroundColor = ConsoleColor.Magenta;
                        break;
                    case TicketStatus.Todo:
                        Console.ForegroundColor = ConsoleColor.Blue;
                        break;
                    case TicketStatus.Doing:
                        Console.ForegroundColor = ConsoleColor.DarkYellow;
                        break;
                    case TicketStatus.Done:
                        Console.ForegroundColor = ConsoleColor.Green;
                        break;
                    case TicketStatus.Killed:
                        Console.ForegroundColor = ConsoleColor.DarkGray;
                        break;
                }
                Console.Write($"{t.Status.ToDisplayName(),-10} ");

                switch (t.Priority)
                {
                    case TicketPriority.Urgent:
                        Console.ForegroundColor = ConsoleColor.Red;
                        break;
                    case TicketPriority.High:
                        Console.ForegroundColor = ConsoleColor.DarkRed;
                        break;
                    case TicketPriority.Medium:
                        Console.ForegroundColor = ConsoleColor.Cyan;
                        break;
                    case TicketPriority.Low:
                        Console.ForegroundColor = ConsoleColor.Gray;
                        break;
                }
                Console.Write($"{t.Priority.ToDisplayName(),-10} ");

                Console.ResetColor();
                string displayTitle = t.Title.Length > 35 ? t.Title.Substring(0, 32) + "..." : t.Title;
                Console.WriteLine(displayTitle);
            }

            Console.ResetColor();
            Console.WriteLine(new string('-', 85));
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"Total: {stats.Total} | Draft: {stats.Draft} | Backlog: {stats.Backlog} | Todo: {stats.Todo} | Doing: {stats.Doing} | Done: {stats.Done} | Killed: {stats.Killed}");
            Console.ResetColor();
            Console.WriteLine();

            return CliExitCode.Success;
        }

        private static int HandleView(string[] args, GlobalCliOptions global)
        {
            if (args.Length == 0 || args[0].StartsWith("-"))
            {
                return WriteError("Usage: kticket view <id|number> [--json]", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
            }

            var db = OpenDatabase(global, out var config, out _);
            var ticket = db.GetTicketById(args[0]);

            if (ticket == null)
            {
                var idx = db.GetArchivedTicketIndex(args[0]);
                if (idx != null)
                {
                    var archiveSvc = new ColdArchiveService(db, config);
                    var syncSvc = !string.IsNullOrWhiteSpace(config.Settings.Sync?.ServerBaseUrl)
                        ? new SyncService(db, config)
                        : null;
                    var pull = archiveSvc.PullArchivedTicketAsync(args[0], syncSvc).GetAwaiter().GetResult();
                    if (!pull.Success || pull.Entry == null)
                    {
                        return WriteError(pull.Message, "archive_pull_failed", CliExitCode.GeneralError, global.Json);
                    }

                    var archivedTicket = pull.Entry.Ticket;
                    if (global.Json)
                    {
                        var dto = MapFullTicketDto(archivedTicket, db);
                        dto.Archived = true;
                        dto.ArchiveFile = idx.ArchiveFile;
                        dto.AttachmentCount = pull.Entry.Attachments.Count;
                        Console.WriteLine(JsonSerializer.Serialize(dto, CliJsonContext.Default.TicketDto));
                        return CliExitCode.Success;
                    }

                    Console.WriteLine();
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine($"[COLD ARCHIVE: {idx.ArchiveFile}{(pull.PulledFromRemote ? " (pulled from remote)" : "")}]");
                    Console.ResetColor();
                    PrintTicketDetailsText(archivedTicket, db);
                    return CliExitCode.Success;
                }

                return WriteError($"Ticket not found: {args[0]}", "ticket_not_found", CliExitCode.NotFound, global.Json);
            }

            if (global.Json)
            {
                Console.WriteLine(JsonSerializer.Serialize(MapFullTicketDto(ticket, db), CliJsonContext.Default.TicketDto));
                return CliExitCode.Success;
            }

            PrintTicketDetailsText(ticket, db);
            return CliExitCode.Success;
        }

        private static void PrintTicketDetailsText(TicketItem ticket, TicketDatabaseService db)
        {
            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"=== {ticket.FormattedId}: {ticket.Title} ===");
            Console.ResetColor();
            string appDisp = db.GetAppDisplayName(ticket.App);
            string appLine = !string.Equals(appDisp, ticket.App, StringComparison.OrdinalIgnoreCase)
                ? $"{appDisp} ({ticket.App})"
                : ticket.App;
            Console.WriteLine($"App:         {appLine}");
            Console.WriteLine($"Type:        {ticket.TicketType}");
            Console.WriteLine($"Status:      {ticket.Status.ToDisplayName()}");
            Console.WriteLine($"Priority:    {ticket.Priority.ToDisplayName()}");
            Console.WriteLine($"Created:     {ticket.CreatedAt:yyyy-MM-dd HH:mm:ss} UTC");
            Console.WriteLine($"Updated:     {ticket.UpdatedAt:yyyy-MM-dd HH:mm:ss} UTC");
            if (ticket.CompletedAt.HasValue) Console.WriteLine($"Completed:   {ticket.CompletedAt.Value:yyyy-MM-dd HH:mm:ss} UTC");
            if (ticket.KilledAt.HasValue) Console.WriteLine($"Killed:      {ticket.KilledAt.Value:yyyy-MM-dd HH:mm:ss} UTC");
            if (ticket.Tags != null && ticket.Tags.Count > 0)
            {
                Console.WriteLine($"Tags:        {string.Join(", ", ticket.Tags)}");
            }
            Console.WriteLine(new string('-', 50));
            Console.WriteLine("Description:");
            Console.WriteLine(string.IsNullOrWhiteSpace(ticket.Description) ? "(No description)" : ticket.Description);
            if (!string.IsNullOrWhiteSpace(ticket.Notes))
            {
                Console.WriteLine(new string('-', 50));
                Console.WriteLine("Notes / History:");
                Console.WriteLine(ticket.Notes);
            }
            if (ticket.Attachments != null && ticket.Attachments.Count > 0)
            {
                Console.WriteLine(new string('-', 50));
                Console.WriteLine($"Attachments ({ticket.Attachments.Count}):");
                foreach (var a in ticket.Attachments)
                {
                    Console.WriteLine($"  - {a.FileName,-30} {a.FormattedFileSize,10}   [{a.CreatedAt:yyyy-MM-dd HH:mm}]");
                }
            }
            Console.WriteLine();
        }

        private static int HandleAttach(string[] args, GlobalCliOptions global, string accountId)
        {
            if (args.Length < 2)
            {
                return WriteError("Usage: kticket attach <id|number> <file_path> [--json]", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
            }

            string ticketId = args[0];
            string filePath = args[1];

            var db = OpenDatabase(global, out _, out _);
            var ticket = db.GetTicketById(ticketId);
            if (ticket == null)
            {
                return WriteError($"Ticket not found: {ticketId}", "ticket_not_found", CliExitCode.NotFound, global.Json);
            }

            if (!File.Exists(filePath))
            {
                return WriteError($"File not found: {filePath}", "file_not_found", CliExitCode.FileNotFound, global.Json);
            }

            var att = AttachmentStorageService.SaveAttachmentFile(ticket.Id, filePath);
            db.AddAttachment(att);

            if (global.Json)
            {
                var resp = new AttachResponse
                {
                    Ok = true,
                    Account = accountId,
                    TicketId = ticket.FormattedId,
                    Attachment = MapAttachmentDto(att)
                };
                Console.WriteLine(JsonSerializer.Serialize(resp, CliJsonContext.Default.AttachResponse));
                return CliExitCode.Success;
            }

            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write("[SUCCESS] ");
            Console.ResetColor();
            Console.WriteLine($"Attached {att.FileName} ({att.FormattedFileSize}) to ticket {ticket.FormattedId}");
            return CliExitCode.Success;
        }

        private static int HandleDelete(string[] args, GlobalCliOptions global, string accountId)
        {
            if (args.Length == 0 || args[0].StartsWith("-"))
            {
                return WriteError("Usage: kticket delete <id|number> [--yes] [--json]", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
            }

            string id = args[0];
            bool autoYes = args.Any(a => a.Equals("--yes", StringComparison.OrdinalIgnoreCase) || a.Equals("-y", StringComparison.OrdinalIgnoreCase));

            var db = OpenDatabase(global, out _, out _);
            var ticket = db.GetTicketById(id);
            if (ticket == null)
            {
                return WriteError($"Ticket not found: {id}", "ticket_not_found", CliExitCode.NotFound, global.Json);
            }

            if (!autoYes)
            {
                if (global.Json)
                {
                    return WriteError("Non-interactive deletion with --json requires --yes.", "confirmation_required", CliExitCode.InvalidArguments, global.Json);
                }

                Console.Write($"Are you sure you want to permanently delete ticket {ticket.FormattedId} (\"{ticket.Title}\")? [y/N]: ");
                string? answer = Console.ReadLine();
                if (string.IsNullOrWhiteSpace(answer) || !answer.Trim().Equals("y", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine("Cancelled.");
                    return CliExitCode.Success;
                }
            }

            bool ok = db.DeleteTicket(ticket.Id);
            if (!ok)
            {
                return WriteError($"Failed to delete ticket {ticket.FormattedId}", "delete_failed", CliExitCode.GeneralError, global.Json);
            }

            if (global.Json)
            {
                var resp = new TicketDeleteResponse
                {
                    Ok = true,
                    Account = accountId,
                    Deleted = true,
                    Id = ticket.FormattedId,
                    Title = ticket.Title
                };
                Console.WriteLine(JsonSerializer.Serialize(resp, CliJsonContext.Default.TicketDeleteResponse));
                return CliExitCode.Success;
            }

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"[SUCCESS] Permanently deleted ticket {ticket.FormattedId} and its attachments.");
            Console.ResetColor();
            return CliExitCode.Success;
        }

        private static int HandleStatus(string[] args, GlobalCliOptions global, string accountId)
        {
            if (args.Length < 2)
            {
                return WriteError("Usage: kticket status <id|number> <draft|backlog|todo|doing|done|killed> [--json]", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
            }

            if (!TicketStatusExtensions.TryParseStatus(args[1], out var newStatus))
            {
                return WriteError($"Invalid status '{args[1]}'. Valid values: draft, backlog, todo, doing, done, killed.", "invalid_status", CliExitCode.InvalidArguments, global.Json);
            }

            return ApplyStatusTransition(args[0], newStatus, global, accountId, isQuick: false);
        }

        private static int HandleQuickStatus(string[] args, TicketStatus status, GlobalCliOptions global, string accountId)
        {
            if (args.Length == 0 || args[0].StartsWith("-"))
            {
                return WriteError($"Usage: kticket {status.ToKey()} <id|number> [--json]", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
            }

            return ApplyStatusTransition(args[0], status, global, accountId, isQuick: true);
        }

        private static int ApplyStatusTransition(string idOrNumber, TicketStatus newStatus, GlobalCliOptions global, string accountId, bool isQuick)
        {
            var db = OpenDatabase(global, out _, out _);
            var ticket = db.GetTicketById(idOrNumber);
            if (ticket == null)
            {
                return WriteError($"Ticket not found: {idOrNumber}", "ticket_not_found", CliExitCode.NotFound, global.Json);
            }

            string prevStatus = ticket.Status.ToKey();
            ticket.Status = newStatus;
            if (!db.UpdateTicket(ticket))
            {
                return WriteError($"Failed to update ticket {ticket.FormattedId}.", "update_failed", CliExitCode.GeneralError, global.Json);
            }

            if (global.Json)
            {
                var resp = new TicketMutationResponse
                {
                    Ok = true,
                    Action = "status_updated",
                    Account = accountId,
                    PreviousStatus = prevStatus,
                    Ticket = MapFullTicketDto(ticket, db)
                };
                Console.WriteLine(JsonSerializer.Serialize(resp, CliJsonContext.Default.TicketMutationResponse));
                return CliExitCode.Success;
            }

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine(isQuick
                ? $"[SUCCESS] Marked ticket {ticket.FormattedId} as {newStatus.ToDisplayName()}"
                : $"[SUCCESS] Updated ticket {ticket.FormattedId} status to {newStatus.ToDisplayName()}");
            Console.ResetColor();
            return CliExitCode.Success;
        }

        private static int HandleExport(string[] args, GlobalCliOptions global)
        {
            if (args.Any(a => string.Equals(a, "--readable", StringComparison.OrdinalIgnoreCase) || string.Equals(a, "-r", StringComparison.OrdinalIgnoreCase)))
            {
                return HandleExportReadable(args.Where(a => !string.Equals(a, "--readable", StringComparison.OrdinalIgnoreCase) && !string.Equals(a, "-r", StringComparison.OrdinalIgnoreCase)).ToArray(), global);
            }

            var db = OpenDatabase(global, out var config, out _);
            var backupService = new BackupService(db, config);

            string? destination = args.Length > 0 ? args[0] : null;
            string path = backupService.CreateBackup(destination);

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"[SUCCESS] Backup file created at:");
            Console.ResetColor();
            Console.WriteLine($"  {path}");

            return CliExitCode.Success;
        }

        private static int HandleExportReadable(string[] args, GlobalCliOptions global)
        {
            var db = OpenDatabase(global, out var config, out _);

            string? targetId = null;
            bool exportAll = false;
            string? outputDir = null;
            string? formatStr = null;
            bool openExplorer = false;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg.Equals("--all", StringComparison.OrdinalIgnoreCase) || arg.Equals("-all", StringComparison.OrdinalIgnoreCase))
                {
                    exportAll = true;
                }
                else if (arg.Equals("-o", StringComparison.OrdinalIgnoreCase) || arg.Equals("--output", StringComparison.OrdinalIgnoreCase) || arg.Equals("--dir", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length)
                    {
                        outputDir = args[++i];
                    }
                }
                else if (arg.Equals("-f", StringComparison.OrdinalIgnoreCase) || arg.Equals("--format", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length)
                    {
                        formatStr = args[++i];
                    }
                }
                else if (arg.Equals("--open", StringComparison.OrdinalIgnoreCase))
                {
                    openExplorer = true;
                }
                else if (arg.Equals("--help", StringComparison.OrdinalIgnoreCase) || arg.Equals("-h", StringComparison.OrdinalIgnoreCase))
                {
                    PrintExportReadableHelp();
                    return CliExitCode.Success;
                }
                else if (!arg.StartsWith("-") && targetId == null)
                {
                    targetId = arg;
                }
            }

            string destination = !string.IsNullOrWhiteSpace(outputDir)
                ? Path.GetFullPath(outputDir)
                : config.GetExportDirectory();

            ExportFormat format = ParseExportFormat(formatStr ?? config.Settings.DefaultExportFormat);

            if (exportAll || (targetId == null && args.Length == 0))
            {
                var allTickets = db.GetAllTickets();
                if (allTickets.Count == 0)
                {
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine("[INFO] No tickets found in database to export.");
                    Console.ResetColor();
                    return CliExitCode.Success;
                }

                Console.WriteLine($"Exporting {allTickets.Count} tickets to human-readable format...");
                string result = TicketExportService.ExportBatchTickets(allTickets, destination, format);

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"[SUCCESS] Batch tickets exported successfully!");
                Console.ResetColor();
                Console.WriteLine($"  Destination: {result}");
                Console.WriteLine($"  Format:      {format}");
                Console.WriteLine($"  Count:       {allTickets.Count} tickets (with INDEX.md catalog)");

                if (openExplorer)
                {
                    TicketExportService.RevealInExplorer(result);
                }
                return CliExitCode.Success;
            }

            if (targetId != null)
            {
                var ticket = db.GetTicketById(targetId);
                if (ticket == null)
                {
                    return WriteError($"Ticket not found: {targetId}", "ticket_not_found", CliExitCode.NotFound, global.Json);
                }

                Console.WriteLine($"Exporting ticket {ticket.FormattedId}: \"{ticket.Title}\"...");
                string result = TicketExportService.ExportTicket(ticket, destination, format);

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"[SUCCESS] Ticket {ticket.FormattedId} exported successfully!");
                Console.ResetColor();
                Console.WriteLine($"  Destination: {result}");
                Console.WriteLine($"  Format:      {format}");
                Console.WriteLine($"  Attachments: {ticket.AttachmentCount}");

                if (openExplorer)
                {
                    TicketExportService.RevealInExplorer(result);
                }
                return CliExitCode.Success;
            }

            PrintExportReadableHelp();
            return CliExitCode.InvalidArguments;
        }

        private static ExportFormat ParseExportFormat(string? format)
        {
            if (string.IsNullOrWhiteSpace(format)) return ExportFormat.Zip;
            if (string.Equals(format, "Folder", StringComparison.OrdinalIgnoreCase) || string.Equals(format, "dir", StringComparison.OrdinalIgnoreCase)) return ExportFormat.Folder;
            if (string.Equals(format, "Markdown", StringComparison.OrdinalIgnoreCase) || string.Equals(format, "md", StringComparison.OrdinalIgnoreCase)) return ExportFormat.Markdown;
            return ExportFormat.Zip;
        }

        private static void PrintExportReadableHelp()
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("Usage: kticket export-readable [ticketId|--all] [options]");
            Console.ResetColor();
            Console.WriteLine("  Exports ticket(s) into clean human-readable Markdown format.");
            Console.WriteLine("  If attachments exist, bundles them in an attachments/ directory or .zip archive.");
            Console.WriteLine();
            Console.WriteLine("Options:");
            Console.WriteLine("  <ticketId>              Ticket ID or number to export (e.g. KT-1, 1)");
            Console.WriteLine("  --all                   Export all tickets in database with an INDEX.md catalog");
            Console.WriteLine("  -o, --output <dir>      Destination folder (defaults to configured export location)");
            Console.WriteLine("  -f, --format <format>   zip | folder | md (defaults to setting in config.json)");
            Console.WriteLine("  --open                  Reveal or open the exported item in Windows Explorer");
            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine("Examples:");
            Console.WriteLine("  kticket export-readable KT-1");
            Console.WriteLine("  kticket export-readable KT-1 --format folder");
            Console.WriteLine("  kticket export-readable --all -o C:\\Reports\\Tickets --open");
            Console.ResetColor();
        }

        private static int HandleRegister()
        {
            var res = CliInstallerService.EnsureInstalledAndRegisteredDetailed();
            switch (res.Status)
            {
                case CliInstallStatus.Installed:
                case CliInstallStatus.Migrated:
                case CliInstallStatus.UpToDate:
                    Console.ForegroundColor = ConsoleColor.Green;
                    Console.WriteLine($"[SUCCESS] {res.Message}");
                    Console.ResetColor();
                    Console.WriteLine($"Location: {res.ExecutablePath}");
                    return CliExitCode.Success;

                case CliInstallStatus.LegacyCleanupPending:
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine($"[PARTIAL] {res.Message}");
                    Console.ResetColor();
                    Console.WriteLine($"Location: {res.ExecutablePath}");
                    return CliExitCode.Success;

                case CliInstallStatus.LockedUpdatePending:
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine($"[PENDING] {res.Message}");
                    Console.ResetColor();
                    Console.WriteLine($"Location: {res.ExecutablePath}");
                    return CliExitCode.ConflictOrLocked;

                default:
                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine($"[ERROR] {res.Message}");
                    Console.ResetColor();
                    return CliExitCode.GeneralError;
            }
        }

        private static void PrintHelp()
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("==================================================");
            Console.WriteLine(" Kerkenez Ticket CLI (kticket)");
            Console.WriteLine(" Local-first ticket tracking");
            Console.WriteLine("==================================================");
            Console.ResetColor();
            Console.WriteLine();
            Console.WriteLine("Usage:");
            Console.WriteLine("  kticket add \"<title>\" [options]");
            Console.WriteLine("  kticket list [options]");
            Console.WriteLine("  kticket view <id|number>");
            Console.WriteLine("  kticket edit <id|number> [options]");
            Console.WriteLine("  kticket status <id|number> <draft|backlog|todo|doing|done|killed>");
            Console.WriteLine("  kticket draft|backlog|todo|doing|done|kill <id|number>");
            Console.WriteLine("  kticket note <id|number> [\"<text>\" | --note-file <path>]");
            Console.WriteLine("  kticket attach <id|number> <file_path>");
            Console.WriteLine("  kticket delete <id|number> [--yes]");
            Console.WriteLine("  kticket accounts [list|current|add|use|remove]");
            Console.WriteLine("  kticket archive [run|list|pull|restore]");
            Console.WriteLine("  kticket sync [status|test|now|config]");
            Console.WriteLine("  kticket export [filepath]");
            Console.WriteLine("  kticket export-readable [id|--all] [-o <dir>] [-f zip|folder|md]");
            Console.WriteLine("  kticket --skill             Print ready-to-save SKILL.md for AI agents");
            Console.WriteLine("  kticket --mcp               Start stdio MCP server for AI agents");
            Console.WriteLine("  kticket register");
            Console.WriteLine("  kticket uninstall [--yes]");
            Console.WriteLine("  kticket help");
            Console.WriteLine();
            Console.WriteLine("Global Options:");
            Console.WriteLine("  --json                  Machine-readable JSON output on stdout (errors on stderr)");
            Console.WriteLine("  --account <id|name>     Target account profile (defaults to 'default')");
            Console.WriteLine("  --data-dir <dir>        Override Kerkenez data directory");
            Console.WriteLine("  --db <path>             Override SQLite database path");
            Console.WriteLine();
            Console.WriteLine("Add / Edit / List Options:");
            Console.WriteLine("  --title <text>          Ticket title (edit)");
            Console.WriteLine("  -a, --app <name>        Target app or project (e.g. web, api, client)");
            Console.WriteLine("  -p, --priority <level>  urgent | high | medium | low");
            Console.WriteLine("  -t, --type <type>       bug | feature | sync | task | improvement");
            Console.WriteLine("  -s, --status <status>   draft | backlog | todo | doing | done | killed");
            Console.WriteLine("  -d, --desc <text>       Detailed description");
            Console.WriteLine("  --desc-file <path>      Read description from file (or '-' for stdin)");
            Console.WriteLine("  --notes <text>          Set notes text (add/edit)");
            Console.WriteLine("  --note-file <path>      Read note from file (or '-' for stdin)");
            Console.WriteLine("  --tag <tags>            Comma-separated tags (add)");
            Console.WriteLine("  --add-tag <tags>        Add tag(s) (edit)");
            Console.WriteLine("  --remove-tag <tags>     Remove tag(s) (edit)");
            Console.WriteLine("  --clear-tags            Remove all tags (edit)");
            Console.WriteLine("  --search, -q <query>    Search ID, title, description, notes, tags (list)");
            Console.WriteLine("  --open-only             Exclude draft/done/killed tickets (list)");
            Console.WriteLine("  --limit <n>             Max tickets to return (list)");
            Console.WriteLine("  --attach, -f <file>     Attach a log file, screenshot, or document (add)");
            Console.WriteLine();
            Console.WriteLine("Examples:");
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine("  kticket add \"Fix sync timeout\" -a myapp -p high -t sync --desc-file ./desc.md --json");
            Console.WriteLine("  kticket edit KT-3 --status doing --add-tag cli --json");
            Console.WriteLine("  kticket note KT-3 --note-file ./trace.log --json");
            Console.WriteLine("  kticket list --app myapp --open-only --json");
            Console.WriteLine("  kticket --skill > SKILL.md");
            Console.ResetColor();
            Console.WriteLine();
        }

        private static int HandleNote(string[] args, GlobalCliOptions global, string accountId)
        {
            if (args.Length == 0 || args[0].StartsWith("-"))
            {
                return WriteError("Usage: kticket note <id|number> [\"<text>\" | --note-file <path>] [--json]", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
            }

            string targetId = args[0];
            string? noteFile = null;
            var textParts = new List<string>();

            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg.Equals("--note-file", StringComparison.OrdinalIgnoreCase))
                {
                    if (!TryRequireNext(args, ref i, arg, out noteFile, out string? nfErr))
                        return WriteError(nfErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                }
                else
                {
                    textParts.Add(arg);
                }
            }

            var db = OpenDatabase(global, out _, out _);
            var ticket = db.GetTicketById(targetId);
            if (ticket == null)
            {
                return WriteError($"Ticket not found: {targetId}", "ticket_not_found", CliExitCode.NotFound, global.Json);
            }

            string noteText;
            if (noteFile != null)
            {
                if (!TryReadTextFileOrStdin(noteFile, out noteText, out string? fileErr))
                    return WriteError(fileErr!, "file_not_found", CliExitCode.FileNotFound, global.Json);
                noteText = noteText.Trim();
            }
            else
            {
                noteText = string.Join(" ", textParts).Trim();
            }

            if (string.IsNullOrWhiteSpace(noteText))
            {
                return WriteError("Note text cannot be empty.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
            }

            string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            string entry = $"[{timestamp}] {noteText}";

            if (!db.AppendStructuredNote(ticket.Id, noteText, Environment.UserName))
            {
                return WriteError($"Failed to update ticket {ticket.FormattedId}.", "update_failed", CliExitCode.GeneralError, global.Json);
            }

            ticket = db.GetTicketById(ticket.Id) ?? ticket;

            if (global.Json)
            {
                var resp = new TicketNoteResponse
                {
                    Ok = true,
                    Account = accountId,
                    Id = ticket.FormattedId,
                    Entry = entry,
                    Ticket = MapFullTicketDto(ticket, db)
                };
                Console.WriteLine(JsonSerializer.Serialize(resp, CliJsonContext.Default.TicketNoteResponse));
                return CliExitCode.Success;
            }

            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write("[NOTE] ");
            Console.ResetColor();
            Console.WriteLine($"Appended to {ticket.FormattedId}:");
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.WriteLine($"  {entry}");
            Console.ResetColor();
            return CliExitCode.Success;
        }

        private static int HandleEdit(string[] args, GlobalCliOptions global, string accountId)
        {
            if (args.Length == 0 || args[0].StartsWith("-"))
            {
                return WriteError("Usage: kticket edit <id|number> [options]", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
            }

            string targetId = args[0];
            var db = OpenDatabase(global, out var configService, out _);
            var ticket = db.GetTicketById(targetId);

            if (ticket == null)
            {
                return WriteError($"Ticket not found: {targetId}", "ticket_not_found", CliExitCode.NotFound, global.Json);
            }

            // Interactive editor path when zero mutation flags are passed
            if (args.Length == 1)
            {
                if (global.Json)
                {
                    return WriteError("Non-interactive edit with --json requires at least one update flag (e.g. --title, --status, --desc-file).", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                }
                return HandleInteractiveNotesEdit(ticket, db);
            }

            string? newTitle = null;
            string? newApp = null;
            string? newPriorityRaw = null;
            string? newType = null;
            string? newStatusRaw = null;
            string? newDesc = null;
            string? descFile = null;
            string? newNotes = null;
            string? noteFile = null;
            bool clearTags = false;
            var addTags = new List<string>();
            var removeTags = new List<string>();

            for (int i = 1; i < args.Length; i++)
            {
                string arg = args[i];
                string lower = arg.ToLowerInvariant();

                switch (lower)
                {
                    case "--title":
                        if (!TryRequireNext(args, ref i, arg, out newTitle, out string? tErr))
                            return WriteError(tErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "-a":
                    case "--app":
                        if (!TryRequireNext(args, ref i, arg, out newApp, out string? aErr))
                            return WriteError(aErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "-p":
                    case "--priority":
                        if (!TryRequireNext(args, ref i, arg, out newPriorityRaw, out string? pErr))
                            return WriteError(pErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "-t":
                    case "--type":
                        if (!TryRequireNext(args, ref i, arg, out newType, out string? tyErr))
                            return WriteError(tyErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "-s":
                    case "--status":
                        if (!TryRequireNext(args, ref i, arg, out newStatusRaw, out string? sErr))
                            return WriteError(sErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "-d":
                    case "--desc":
                    case "--description":
                        if (!TryRequireNext(args, ref i, arg, out newDesc, out string? dErr))
                            return WriteError(dErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "--desc-file":
                        if (!TryRequireNext(args, ref i, arg, out descFile, out string? dfErr))
                            return WriteError(dfErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "--notes":
                        if (!TryRequireNext(args, ref i, arg, out newNotes, out string? nErr))
                            return WriteError(nErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "--note-file":
                        if (!TryRequireNext(args, ref i, arg, out noteFile, out string? nfErr))
                            return WriteError(nfErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        break;
                    case "--add-tag":
                        if (!TryRequireNext(args, ref i, arg, out string addRaw, out string? atErr))
                            return WriteError(atErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        AddTagsUnique(addTags, addRaw);
                        break;
                    case "--remove-tag":
                        if (!TryRequireNext(args, ref i, arg, out string remRaw, out string? rtErr))
                            return WriteError(rtErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        AddTagsUnique(removeTags, remRaw);
                        break;
                    case "--clear-tags":
                        clearTags = true;
                        break;
                    default:
                        return WriteError($"Unknown option for edit: {arg}", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                }
            }

            if (newTitle != null)
            {
                if (string.IsNullOrWhiteSpace(newTitle))
                    return WriteError("Title cannot be empty.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                ticket.Title = newTitle.Trim();
            }

            if (newApp != null)
            {
                if (string.IsNullOrWhiteSpace(newApp))
                    return WriteError("App cannot be empty.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                ticket.App = newApp.Trim().ToLowerInvariant();
                db.EnsureAppCategoryExists(ticket.App);
                configService.SyncKnownApps(new[] { ticket.App });
            }

            if (newType != null)
            {
                if (string.IsNullOrWhiteSpace(newType))
                    return WriteError("Type cannot be empty.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                ticket.TicketType = TicketTypeHelper.NormalizeType(newType);
            }

            if (newPriorityRaw != null)
            {
                if (!TicketPriorityExtensions.TryParsePriority(newPriorityRaw, out var parsedPriority))
                    return WriteError($"Invalid priority '{newPriorityRaw}'. Valid values: low, medium, high, urgent.", "invalid_priority", CliExitCode.InvalidArguments, global.Json);
                ticket.Priority = parsedPriority;
            }

            if (newStatusRaw != null)
            {
                if (!TicketStatusExtensions.TryParseStatus(newStatusRaw, out var parsedStatus))
                    return WriteError($"Invalid status '{newStatusRaw}'. Valid values: draft, backlog, todo, doing, done, killed.", "invalid_status", CliExitCode.InvalidArguments, global.Json);
                ticket.Status = parsedStatus;
            }

            if (descFile != null)
            {
                if (!TryReadTextFileOrStdin(descFile, out string fileDesc, out string? fileErr))
                    return WriteError(fileErr!, "file_not_found", CliExitCode.FileNotFound, global.Json);
                ticket.Description = fileDesc.Trim();
            }
            else if (newDesc != null)
            {
                ticket.Description = newDesc.Trim();
            }

            if (noteFile != null)
            {
                if (!TryReadTextFileOrStdin(noteFile, out string fileNotes, out string? fileErr))
                    return WriteError(fileErr!, "file_not_found", CliExitCode.FileNotFound, global.Json);
                ticket.Notes = fileNotes.Trim();
            }
            else if (newNotes != null)
            {
                ticket.Notes = newNotes.Trim();
            }

            if (clearTags)
            {
                ticket.Tags = new List<string>();
            }

            ticket.Tags ??= new List<string>();
            if (removeTags.Count > 0)
            {
                var removeSet = new HashSet<string>(removeTags, StringComparer.OrdinalIgnoreCase);
                ticket.Tags = ticket.Tags.Where(t => !removeSet.Contains(t)).ToList();
            }
            if (addTags.Count > 0)
            {
                foreach (string t in addTags)
                {
                    if (!ticket.Tags.Contains(t, StringComparer.OrdinalIgnoreCase))
                    {
                        ticket.Tags.Add(t);
                    }
                }
            }

            if (!db.UpdateTicket(ticket))
            {
                return WriteError($"Failed to update ticket {ticket.FormattedId}.", "update_failed", CliExitCode.GeneralError, global.Json);
            }

            if (global.Json)
            {
                var resp = new TicketMutationResponse
                {
                    Ok = true,
                    Action = "updated",
                    Account = accountId,
                    Ticket = MapFullTicketDto(ticket, db)
                };
                Console.WriteLine(JsonSerializer.Serialize(resp, CliJsonContext.Default.TicketMutationResponse));
                return CliExitCode.Success;
            }

            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write("[UPDATED] ");
            Console.ResetColor();
            Console.WriteLine($"{ticket.FormattedId}: {ticket.Title}");
            Console.WriteLine($"  App: {ticket.App} | Type: {ticket.TicketType} | Status: {ticket.Status.ToDisplayName()} | Priority: {ticket.Priority.ToDisplayName()}");
            if (ticket.Tags.Count > 0)
            {
                Console.WriteLine($"  Tags: {string.Join(", ", ticket.Tags)}");
            }
            return CliExitCode.Success;
        }

        private static int HandleInteractiveNotesEdit(TicketItem ticket, TicketDatabaseService db)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "kticket");
            Directory.CreateDirectory(tempDir);
            string tempFile = Path.Combine(tempDir, $"{ticket.FormattedId}_notes.md");

            string header = $"# {ticket.FormattedId}: {ticket.Title}" + Environment.NewLine
                          + $"# Status: {ticket.Status.ToDisplayName()} | Priority: {ticket.Priority.ToDisplayName()} | App: {ticket.App}" + Environment.NewLine
                          + $"# Lines starting with # are comments and will be kept." + Environment.NewLine
                          + $"# Save and close the editor to apply changes. Empty file = no changes." + Environment.NewLine
                          + Environment.NewLine;

            string existingNotes = ticket.Notes ?? "";
            File.WriteAllText(tempFile, header + existingNotes);

            string? editor = Environment.GetEnvironmentVariable("EDITOR")
                          ?? Environment.GetEnvironmentVariable("VISUAL");

            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"Opening notes for {ticket.FormattedId} in {(string.IsNullOrEmpty(editor) ? "notepad" : Path.GetFileName(editor))}...");
            Console.ResetColor();

            try
            {
                Process editorProcess = Process.Start(new ProcessStartInfo
                {
                    FileName = !string.IsNullOrWhiteSpace(editor) ? editor : "notepad.exe",
                    Arguments = $"\"{tempFile}\"",
                    UseShellExecute = false
                })!;

                editorProcess.WaitForExit();
            }
            catch (Exception ex)
            {
                try { File.Delete(tempFile); } catch { }
                return WriteError($"Failed to launch editor: {ex.Message}", "editor_error", CliExitCode.GeneralError, false);
            }

            if (!File.Exists(tempFile))
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("Temp file was deleted. No changes saved.");
                Console.ResetColor();
                return CliExitCode.Success;
            }

            string editedContent = File.ReadAllText(tempFile).Trim();
            var lines = editedContent.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            int contentStart = 0;
            bool passedHeader = false;
            for (int i = 0; i < lines.Length; i++)
            {
                if (!passedHeader && lines[i].TrimStart().StartsWith("#"))
                {
                    contentStart = i + 1;
                    continue;
                }
                if (!passedHeader && string.IsNullOrWhiteSpace(lines[i]))
                {
                    contentStart = i + 1;
                    passedHeader = true;
                    continue;
                }
                break;
            }

            string newNotes = string.Join(Environment.NewLine, lines.Skip(contentStart)).Trim();
            try { File.Delete(tempFile); } catch { }

            if (newNotes == (ticket.Notes ?? "").Trim())
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.WriteLine("No changes detected.");
                Console.ResetColor();
                return CliExitCode.Success;
            }

            ticket.Notes = newNotes;
            if (!db.UpdateTicket(ticket))
            {
                return WriteError($"Failed to save notes for {ticket.FormattedId}.", "update_failed", CliExitCode.GeneralError, false);
            }

            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write("[SAVED] ");
            Console.ResetColor();
            Console.WriteLine($"Notes updated for {ticket.FormattedId}.");
            if (!string.IsNullOrWhiteSpace(newNotes))
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                var previewLines = newNotes.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).Take(3);
                foreach (var line in previewLines)
                {
                    Console.WriteLine($"  {line}");
                }
                if (newNotes.Split('\n').Length > 3)
                {
                    Console.WriteLine($"  ... ({newNotes.Split('\n').Length - 3} more lines)");
                }
                Console.ResetColor();
            }
            return CliExitCode.Success;
        }

        private static int HandleArchive(string[] args, GlobalCliOptions global, string accountId)
        {
            string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
            var db = OpenDatabase(global, out var config, out _);
            var archiveSvc = new ColdArchiveService(db, config);
            var syncSvc = !string.IsNullOrWhiteSpace(config.Settings.Sync?.ServerBaseUrl)
                ? new SyncService(db, config, accountId)
                : null;

            switch (sub)
            {
                case "run":
                {
                    int? days = null;
                    int? maxShardMb = null;
                    for (int i = 1; i < args.Length; i++)
                    {
                        string a = args[i].ToLowerInvariant();
                        if (a == "--days" && TryRequireNext(args, ref i, args[i], out string dStr, out string? dErr))
                        {
                            if (!int.TryParse(dStr, out int d) || d < 0)
                                return WriteError($"Invalid --days '{dStr}'.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                            days = d;
                        }
                        else if (a == "--max-shard-mb" && TryRequireNext(args, ref i, args[i], out string mStr, out string? mErr))
                        {
                            if (!int.TryParse(mStr, out int m) || m < 1)
                                return WriteError($"Invalid --max-shard-mb '{mStr}'.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                            maxShardMb = m;
                        }
                        else
                        {
                            return WriteError($"Unknown option for archive run: {args[i]}", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        }
                    }

                    var res = archiveSvc.RunColdArchive(days, maxShardMb);
                    if (global.Json)
                    {
                        var dto = new ArchiveRunResponse
                        {
                            Ok = res.Success,
                            Account = accountId,
                            ArchivedCount = res.ArchivedCount,
                            ArchivedTicketIds = res.ArchivedTicketIds,
                            ShardFilesTouched = res.ShardFilesTouched,
                            Message = res.Message
                        };
                        Console.WriteLine(JsonSerializer.Serialize(dto, CliJsonContext.Default.ArchiveRunResponse));
                        return CliExitCode.Success;
                    }

                    Console.WriteLine(res.Message);
                    return CliExitCode.Success;
                }

                case "list":
                case "ls":
                {
                    string? app = null;
                    string? search = null;
                    for (int i = 1; i < args.Length; i++)
                    {
                        string a = args[i].ToLowerInvariant();
                        if ((a == "-a" || a == "--app") && TryRequireNext(args, ref i, args[i], out string ap, out _))
                            app = ap;
                        else if ((a == "--search" || a == "-q") && TryRequireNext(args, ref i, args[i], out string q, out _))
                            search = q;
                        else
                            return WriteError($"Unknown option for archive list: {args[i]}", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                    }

                    var items = db.GetAllArchivedTicketIndices(app, search);
                    if (global.Json)
                    {
                        var dto = new ArchiveListResponse
                        {
                            Account = accountId,
                            Count = items.Count,
                            ArchivedTickets = items.Select(x => new ArchiveIndexDto
                            {
                                Id = x.Id,
                                TicketNumber = x.TicketNumber,
                                App = x.App,
                                Type = x.TicketType,
                                Status = x.Status.ToKey(),
                                Priority = x.Priority.ToKey(),
                                Title = x.Title,
                                CreatedAt = FormatUtc(x.CreatedAtUtc),
                                ClosedAt = FormatUtc(x.ClosedAtUtc),
                                ArchivedAt = FormatUtc(x.ArchivedAtUtc),
                                ArchiveFile = x.ArchiveFile,
                                ArchiveSha256 = x.ArchiveSha256,
                                AttachmentCount = x.AttachmentCount
                            }).ToList()
                        };
                        Console.WriteLine(JsonSerializer.Serialize(dto, CliJsonContext.Default.ArchiveListResponse));
                        return CliExitCode.Success;
                    }

                    if (items.Count == 0)
                    {
                        Console.WriteLine("No archived tickets found.");
                        return CliExitCode.Success;
                    }

                    Console.WriteLine();
                    Console.WriteLine($"{"ID",-8} {"APP",-12} {"STATUS",-8} {"SHARD",-22} {"TITLE"}");
                    Console.WriteLine(new string('-', 86));
                    foreach (var x in items)
                    {
                        Console.WriteLine($"{x.Id,-8} {x.App,-12} {x.Status.ToDisplayName(),-8} {x.ArchiveFile,-22} {x.Title}");
                    }
                    Console.WriteLine();
                    return CliExitCode.Success;
                }

                case "pull":
                case "restore":
                {
                    if (args.Length < 2 || args[1].StartsWith("-"))
                    {
                        return WriteError($"Usage: kticket archive {sub} <id|number> [--json]", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                    }

                    bool restore = sub == "restore";
                    var res = restore
                        ? archiveSvc.RestoreArchivedTicketAsync(args[1], syncSvc).GetAwaiter().GetResult()
                        : archiveSvc.PullArchivedTicketAsync(args[1], syncSvc).GetAwaiter().GetResult();

                    if (!res.Success || res.Entry == null || res.Index == null)
                    {
                        int code = res.Message.Contains("not found", StringComparison.OrdinalIgnoreCase) && res.Index == null
                            ? CliExitCode.NotFound
                            : CliExitCode.GeneralError;
                        return WriteError(res.Message, "archive_error", code, global.Json);
                    }

                    if (global.Json)
                    {
                        var tDto = MapFullTicketDto(res.Entry.Ticket, db);
                        tDto.Archived = !restore;
                        tDto.ArchiveFile = res.Index.ArchiveFile;
                        tDto.AttachmentCount = res.Entry.Attachments.Count;
                        var dto = new ArchivePullResponse
                        {
                            Ok = true,
                            Action = restore ? "restored" : "pulled",
                            Account = accountId,
                            PulledFromRemote = res.PulledFromRemote,
                            ArchiveFile = res.Index.ArchiveFile,
                            Ticket = tDto
                        };
                        Console.WriteLine(JsonSerializer.Serialize(dto, CliJsonContext.Default.ArchivePullResponse));
                        return CliExitCode.Success;
                    }

                    Console.ForegroundColor = ConsoleColor.Green;
                    Console.WriteLine($"[SUCCESS] {res.Message}");
                    Console.ResetColor();
                    if (!restore)
                    {
                        PrintTicketDetailsText(res.Entry.Ticket, db);
                    }
                    return CliExitCode.Success;
                }

                default:
                    return WriteError($"Unknown archive subcommand '{args[0]}'. Expected: run | list | pull | restore.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
            }
        }

        private static int HandleSync(string[] args, GlobalCliOptions global, string accountId)
        {
            string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
            var db = OpenDatabase(global, out var config, out _);

            switch (sub)
            {
                case "status":
                {
                    var sync = config.Settings.Sync ?? new SyncSettings();
                    var secrets = AccountSecretStore.LoadSecrets(accountId);
                    bool hasSecret = !string.IsNullOrWhiteSpace(secrets.SyncBearerToken) ||
                                     (!string.IsNullOrWhiteSpace(secrets.CustomAuthHeaderName) && !string.IsNullOrWhiteSpace(secrets.CustomAuthHeaderValue));
                    int pending = db.GetPendingOutboxCount();
                    string? lastAt = db.GetSyncState("last_sync_at");
                    string? lastErr = db.GetSyncState("last_sync_error");

                    var dto = new SyncStatusResponse
                    {
                        Account = accountId,
                        Enabled = sync.Enabled,
                        ServerBaseUrl = sync.ServerBaseUrl,
                        RemoteAccountId = string.IsNullOrWhiteSpace(sync.RemoteAccountId) ? accountId : sync.RemoteAccountId,
                        AuthMode = sync.AuthMode,
                        HasSecretConfigured = hasSecret,
                        DeviceId = sync.DeviceId,
                        PendingOutboxCount = pending,
                        LastSyncAt = string.IsNullOrWhiteSpace(lastAt) ? null : lastAt,
                        LastSyncError = string.IsNullOrWhiteSpace(lastErr) ? null : lastErr
                    };

                    if (global.Json)
                    {
                        Console.WriteLine(JsonSerializer.Serialize(dto, CliJsonContext.Default.SyncStatusResponse));
                        return CliExitCode.Success;
                    }

                    Console.WriteLine($"Account:         {dto.Account} (remote: {dto.RemoteAccountId})");
                    Console.WriteLine($"Sync Enabled:    {dto.Enabled}");
                    Console.WriteLine($"Server URL:      {(string.IsNullOrWhiteSpace(dto.ServerBaseUrl) ? "(not set)" : dto.ServerBaseUrl)}");
                    Console.WriteLine($"Auth Mode:       {dto.AuthMode} (secret configured: {dto.HasSecretConfigured})");
                    Console.WriteLine($"Device ID:       {dto.DeviceId}");
                    Console.WriteLine($"Pending Outbox:  {dto.PendingOutboxCount}");
                    if (!string.IsNullOrWhiteSpace(dto.LastSyncAt)) Console.WriteLine($"Last Sync:       {dto.LastSyncAt}");
                    if (!string.IsNullOrWhiteSpace(dto.LastSyncError)) Console.WriteLine($"Last Error:      {dto.LastSyncError}");
                    return CliExitCode.Success;
                }

                case "config":
                {
                    var sync = config.Settings.Sync ?? new SyncSettings();
                    var secrets = AccountSecretStore.LoadSecrets(accountId);
                    bool secretsChanged = false;

                    for (int i = 1; i < args.Length; i++)
                    {
                        string a = args[i].ToLowerInvariant();
                        switch (a)
                        {
                            case "--url":
                                if (!TryRequireNext(args, ref i, args[i], out string url, out string? urlErr))
                                    return WriteError(urlErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                                sync.ServerBaseUrl = url.Trim();
                                break;
                            case "--enable":
                                sync.Enabled = true;
                                break;
                            case "--disable":
                                sync.Enabled = false;
                                break;
                            case "--auth":
                                if (!TryRequireNext(args, ref i, args[i], out string mode, out string? authErr))
                                    return WriteError(authErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                                string m = mode.Trim().ToLowerInvariant();
                                if (m != "bearer" && m != "header" && m != "none")
                                    return WriteError("Invalid --auth mode. Expected: bearer | header | none.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                                sync.AuthMode = m;
                                break;
                            case "--token":
                                if (!TryRequireNext(args, ref i, args[i], out string tok, out string? tokErr))
                                    return WriteError(tokErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                                secrets.SyncBearerToken = tok;
                                secretsChanged = true;
                                break;
                            case "--header-name":
                                if (!TryRequireNext(args, ref i, args[i], out string hn, out string? hnErr))
                                    return WriteError(hnErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                                secrets.CustomAuthHeaderName = hn.Trim();
                                secretsChanged = true;
                                break;
                            case "--header-value":
                                if (!TryRequireNext(args, ref i, args[i], out string hv, out string? hvErr))
                                    return WriteError(hvErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                                secrets.CustomAuthHeaderValue = hv;
                                secretsChanged = true;
                                break;
                            case "--remote-account":
                                if (!TryRequireNext(args, ref i, args[i], out string ra, out string? raErr))
                                    return WriteError(raErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                                sync.RemoteAccountId = ra.Trim().ToLowerInvariant();
                                break;
                            case "--insecure-tls":
                                if (!TryRequireNext(args, ref i, args[i], out string insStr, out string? insErr))
                                    return WriteError(insErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                                if (!bool.TryParse(insStr, out bool ins))
                                    return WriteError("Invalid --insecure-tls value (expected true|false).", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                                sync.AllowInsecureTls = ins;
                                break;
                            case "--cert-pin":
                                if (!TryRequireNext(args, ref i, args[i], out string pin, out string? pinErr))
                                    return WriteError(pinErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                                sync.PinnedServerCertSha256 = pin.Trim();
                                break;
                            case "--interval":
                                if (!TryRequireNext(args, ref i, args[i], out string intStr, out string? intErr))
                                    return WriteError(intErr!, "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                                if (!int.TryParse(intStr, out int sec) || sec < 0)
                                    return WriteError("Invalid --interval seconds.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                                sync.AutoSyncIntervalSeconds = sec;
                                break;
                            default:
                                return WriteError($"Unknown option for sync config: {args[i]}", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
                        }
                    }

                    config.Settings.Sync = sync;
                    config.SaveConfig(config.Settings);
                    if (secretsChanged)
                    {
                        AccountSecretStore.SaveSecrets(accountId, secrets);
                    }

                    return HandleSync(new[] { "status" }, global, accountId);
                }

                case "test":
                {
                    var syncSvc = new SyncService(db, config, accountId);
                    var (ok, info, latencyMs, msg) = syncSvc.TestConnectionAsync().GetAwaiter().GetResult();

                    if (global.Json)
                    {
                        var dto = new SyncTestResponse
                        {
                            Ok = ok,
                            Account = accountId,
                            LatencyMs = latencyMs,
                            Protocol = info?.Protocol,
                            ServerName = info?.ServerName,
                            Version = info?.Version,
                            Message = msg
                        };
                        Console.WriteLine(JsonSerializer.Serialize(dto, CliJsonContext.Default.SyncTestResponse));
                        return ok ? CliExitCode.Success : CliExitCode.GeneralError;
                    }

                    if (!ok) return WriteError(msg, "sync_test_failed", CliExitCode.GeneralError, false);
                    Console.ForegroundColor = ConsoleColor.Green;
                    Console.WriteLine($"[SUCCESS] {msg}");
                    Console.ResetColor();
                    return CliExitCode.Success;
                }

                case "now":
                case "run":
                {
                    bool force = args.Any(a => a.Equals("--force", StringComparison.OrdinalIgnoreCase));
                    var syncSvc = new SyncService(db, config, accountId);
                    var res = syncSvc.SyncNowAsync(ignoreEnabledFlag: force).GetAwaiter().GetResult();

                    if (global.Json)
                    {
                        var dto = new SyncRunResponse
                        {
                            Ok = res.Success,
                            Account = accountId,
                            PushedCount = res.PushedCount,
                            PulledCount = res.PulledCount,
                            BlobsUploaded = res.BlobsUploaded,
                            BlobsDownloaded = res.BlobsDownloaded,
                            Cursor = res.Cursor,
                            Message = res.Message
                        };
                        Console.WriteLine(JsonSerializer.Serialize(dto, CliJsonContext.Default.SyncRunResponse));
                        return res.Success ? CliExitCode.Success : CliExitCode.GeneralError;
                    }

                    if (!res.Success) return WriteError(res.Message, "sync_failed", CliExitCode.GeneralError, false);
                    Console.ForegroundColor = ConsoleColor.Green;
                    Console.WriteLine($"[SUCCESS] {res.Message}");
                    Console.ResetColor();
                    return CliExitCode.Success;
                }

                default:
                    return WriteError($"Unknown sync subcommand '{args[0]}'. Expected: status | config | test | now.", "invalid_arguments", CliExitCode.InvalidArguments, global.Json);
            }
        }

        private static int HandleCliUninstall(string[] args)
        {
            bool isQuiet = args.Any(a => a.Equals("--yes", StringComparison.OrdinalIgnoreCase) ||
                                         a.Equals("-y", StringComparison.OrdinalIgnoreCase) ||
                                         a.Equals("--quiet", StringComparison.OrdinalIgnoreCase) ||
                                         a.Equals("-q", StringComparison.OrdinalIgnoreCase) ||
                                         a.Equals("--silent", StringComparison.OrdinalIgnoreCase) ||
                                         a.Equals("-s", StringComparison.OrdinalIgnoreCase));

            if (!isQuiet)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("WARNING: This will completely uninstall Kerkenez Ticket, remove the CLI from PATH,");
                Console.WriteLine("and delete all local ticket databases and configuration in %APPDATA%\\Kerkenez\\ticket.");
                Console.ResetColor();
                Console.Write("Are you sure you want to proceed? [y/N]: ");

                var response = Console.ReadLine()?.Trim().ToLowerInvariant();
                if (response != "y" && response != "yes")
                {
                    Console.WriteLine("Uninstall cancelled.");
                    return CliExitCode.Success;
                }
            }

            bool success = ConfigService.Uninstall();
            if (success)
            {
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("[SUCCESS] Kerkenez Ticket and all associated databases and registrations were successfully removed.");
                Console.ResetColor();
                return CliExitCode.Success;
            }
            else
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("[WARNING] Uninstall completed with some warnings. Please verify %APPDATA%\\Kerkenez\\ticket.");
                Console.ResetColor();
                return CliExitCode.GeneralError;
            }
        }

        private static bool TryRequireNext(string[] args, ref int index, string flag, out string value, out string? error)
        {
            if (index + 1 >= args.Length)
            {
                value = "";
                error = $"Option '{flag}' requires a value.";
                return false;
            }
            value = args[++index];
            error = null;
            return true;
        }

        private static bool TryReadTextFileOrStdin(string path, out string content, out string? error)
        {
            if (path == "-")
            {
                content = Console.In.ReadToEnd();
                error = null;
                return true;
            }

            if (!File.Exists(path))
            {
                content = "";
                error = $"Input file not found: {path}";
                return false;
            }

            content = File.ReadAllText(path);
            error = null;
            return true;
        }

        private static void AddTagsUnique(List<string> target, string rawCommaSeparated)
        {
            if (string.IsNullOrWhiteSpace(rawCommaSeparated)) return;
            foreach (string raw in rawCommaSeparated.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = raw.Trim();
                if (!string.IsNullOrEmpty(trimmed) && !target.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                {
                    target.Add(trimmed);
                }
            }
        }

        private static TicketSummaryDto MapSummaryTicketDto(TicketItem t, Dictionary<string, string> appNames)
        {
            string appDisplayName = appNames.TryGetValue(t.App, out var dn) && !string.IsNullOrWhiteSpace(dn)
                ? dn
                : t.App;

            return new TicketSummaryDto
            {
                Id = t.FormattedId,
                TicketNumber = t.TicketNumber,
                Title = t.Title,
                App = t.App,
                AppDisplayName = appDisplayName,
                Type = t.TicketType,
                Status = t.Status.ToKey(),
                Priority = t.Priority.ToKey(),
                Tags = t.Tags ?? new List<string>(),
                AttachmentCount = t.AttachmentCount,
                HasDescription = !string.IsNullOrWhiteSpace(t.Description),
                HasNotes = !string.IsNullOrWhiteSpace(t.Notes),
                CreatedAt = FormatUtc(t.CreatedAt),
                UpdatedAt = FormatUtc(t.UpdatedAt),
                CompletedAt = t.CompletedAt.HasValue ? FormatUtc(t.CompletedAt.Value) : null,
                KilledAt = t.KilledAt.HasValue ? FormatUtc(t.KilledAt.Value) : null
            };
        }

        private static TicketDto MapFullTicketDto(TicketItem t, TicketDatabaseService db)
        {
            return new TicketDto
            {
                Id = t.FormattedId,
                TicketNumber = t.TicketNumber,
                Title = t.Title,
                App = t.App,
                AppDisplayName = db.GetAppDisplayName(t.App),
                Type = t.TicketType,
                Status = t.Status.ToKey(),
                Priority = t.Priority.ToKey(),
                Tags = t.Tags ?? new List<string>(),
                Description = t.Description ?? "",
                Notes = t.Notes ?? "",
                AttachmentCount = t.AttachmentCount,
                Attachments = (t.Attachments ?? new List<TicketAttachment>()).Select(MapAttachmentDto).ToList(),
                CreatedAt = FormatUtc(t.CreatedAt),
                UpdatedAt = FormatUtc(t.UpdatedAt),
                CompletedAt = t.CompletedAt.HasValue ? FormatUtc(t.CompletedAt.Value) : null,
                KilledAt = t.KilledAt.HasValue ? FormatUtc(t.KilledAt.Value) : null
            };
        }

        private static AttachmentDto MapAttachmentDto(TicketAttachment att)
        {
            return new AttachmentDto
            {
                Id = att.Id,
                FileName = att.FileName,
                FileSizeBytes = att.FileSizeBytes,
                FormattedSize = att.FormattedFileSize,
                IsImage = att.IsImage,
                IsLogOrText = att.IsLogOrText,
                FullPath = AttachmentStorageService.GetAttachmentFullPath(att),
                CreatedAt = FormatUtc(att.CreatedAt)
            };
        }

        private static string FormatUtc(DateTime dt)
        {
            DateTime utc = dt.Kind == DateTimeKind.Local
                ? dt.ToUniversalTime()
                : DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            return utc.ToString("o");
        }

        private static int WriteError(string message, string code, int exitCode, bool json)
        {
            string singleLine = (message ?? "Unknown error").Replace("\r", " ").Replace("\n", " ").Trim();
            if (json)
            {
                var err = new ErrorResponse { Ok = false, Code = code, Error = singleLine };
                Console.Error.WriteLine(JsonSerializer.Serialize(err, CliJsonCompactContext.Default.ErrorResponse));
            }
            else
            {
                Console.Error.WriteLine($"[ERROR] {singleLine}");
            }
            return exitCode;
        }

        private static void TrySetUtf8Output()
        {
            try
            {
                Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            }
            catch { }
        }
    }
}
