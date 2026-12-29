using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KerkenezTicket.Services;

namespace KerkenezTicket.CLI.Mcp
{
    public static class McpServer
    {
        private const string LatestProtocolVersion = "2025-11-25";

        private static readonly HashSet<string> SupportedProtocolVersions = new(StringComparer.Ordinal)
        {
            "2025-11-25",
            "2025-06-18",
            "2025-03-26",
            "2024-11-05"
        };

        private static readonly JsonSerializerOptions SingleLineJsonOptions = new()
        {
            WriteIndented = false
        };

        private static readonly JsonDocument EmptyObjectDocument = JsonDocument.Parse("{}");

        public static int Run(string[]? args = null)
        {
            try
            {
                string? dataDirOverride = null;
                string? dbOverride = null;
                string? accountOverride = null;

                if (args != null)
                {
                    for (int i = 0; i < args.Length; i++)
                    {
                        string arg = args[i];
                        if (arg.Equals("--data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        {
                            dataDirOverride = args[++i];
                        }
                        else if (arg.StartsWith("--data-dir=", StringComparison.OrdinalIgnoreCase))
                        {
                            dataDirOverride = arg.Substring("--data-dir=".Length);
                        }
                        else if (arg.Equals("--db", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        {
                            dbOverride = args[++i];
                        }
                        else if (arg.StartsWith("--db=", StringComparison.OrdinalIgnoreCase))
                        {
                            dbOverride = arg.Substring("--db=".Length);
                        }
                        else if (arg.Equals("--account", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        {
                            accountOverride = args[++i];
                        }
                        else if (arg.StartsWith("--account=", StringComparison.OrdinalIgnoreCase))
                        {
                            accountOverride = arg.Substring("--account=".Length);
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(dataDirOverride))
                {
                    Environment.SetEnvironmentVariable("KTICKET_DATA_DIR", Path.GetFullPath(dataDirOverride.Trim()));
                }

                string? requestedAccount = !string.IsNullOrWhiteSpace(accountOverride)
                    ? accountOverride.Trim()
                    : Environment.GetEnvironmentVariable("KTICKET_ACCOUNT")?.Trim();

                AccountService.EnsureInitialized();
                if (!AccountService.TryResolveAccount(requestedAccount, out var resolvedProfile, out string? accErr) || resolvedProfile == null)
                {
                    Console.Error.WriteLine($"[kticket --mcp] {accErr ?? "Account not found."}");
                    return CliExitCode.NotFound;
                }

                if (!string.IsNullOrWhiteSpace(requestedAccount))
                {
                    AccountService.SetActiveAccount(resolvedProfile.Id, persist: false);
                }

                using Stream stdin = Console.OpenStandardInput();
                using Stream stdout = Console.OpenStandardOutput();

                // Ensure any accidental Console.Write/WriteLine calls never corrupt stdout JSON-RPC
                Console.SetOut(Console.Error);

                var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                using var reader = new StreamReader(stdin, utf8NoBom, detectEncodingFromByteOrderMarks: true);
                using var writer = new StreamWriter(stdout, utf8NoBom)
                {
                    NewLine = "\n",
                    AutoFlush = true
                };

                var config = new ConfigService();
                string resolvedDbPath;
                if (!string.IsNullOrWhiteSpace(dbOverride))
                {
                    resolvedDbPath = Path.GetFullPath(dbOverride.Trim());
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
                var registry = new McpToolRegistry(db, config, resolvedProfile.Id, resolvedDbPath);

                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    line = line.TrimStart('\uFEFF');
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    JsonNode? responseNode = ProcessLine(line, registry);
                    if (responseNode != null)
                    {
                        writer.WriteLine(responseNode.ToJsonString(SingleLineJsonOptions));
                    }
                }

                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[kticket --mcp] Fatal error: {ex.Message}");
                return 1;
            }
        }

        private static JsonNode? ProcessLine(string line, McpToolRegistry registry)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(line);
            }
            catch (JsonException ex)
            {
                return CreateErrorResponse(null, -32700, $"Parse error: {ex.Message}");
            }

            using (doc)
            {
                JsonElement root = doc.RootElement;

                if (root.ValueKind == JsonValueKind.Object)
                {
                    return HandleSingleMessage(root, registry);
                }

                if (root.ValueKind == JsonValueKind.Array)
                {
                    if (root.GetArrayLength() == 0)
                    {
                        return CreateErrorResponse(null, -32600, "Invalid Request: empty batch.");
                    }

                    var batchResponses = new JsonArray();
                    foreach (JsonElement item in root.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object)
                        {
                            batchResponses.Add(CreateErrorResponse(null, -32600, "Invalid Request: batch element must be an object."));
                            continue;
                        }

                        JsonNode? itemResp = HandleSingleMessage(item, registry);
                        if (itemResp != null)
                        {
                            batchResponses.Add(itemResp);
                        }
                    }

                    return batchResponses.Count > 0 ? batchResponses : null;
                }

                return CreateErrorResponse(null, -32600, "Invalid Request: message must be a JSON object or batch array.");
            }
        }

        private static JsonObject? HandleSingleMessage(JsonElement request, McpToolRegistry registry)
        {
            bool hasId = request.TryGetProperty("id", out JsonElement idElement);
            JsonNode? responseId = hasId ? CloneIdNode(idElement) : null;

            if (hasId &&
                idElement.ValueKind != JsonValueKind.String &&
                idElement.ValueKind != JsonValueKind.Number &&
                idElement.ValueKind != JsonValueKind.Null)
            {
                return CreateErrorResponse(null, -32600, "Invalid Request: 'id' must be a string, number, or null.");
            }

            if (!request.TryGetProperty("jsonrpc", out JsonElement jsonRpcProp) ||
                jsonRpcProp.ValueKind != JsonValueKind.String ||
                !string.Equals(jsonRpcProp.GetString(), "2.0", StringComparison.Ordinal))
            {
                return CreateErrorResponse(responseId, -32600, "Invalid Request: 'jsonrpc' must be '2.0'.");
            }

            if (!request.TryGetProperty("method", out JsonElement methodProp) ||
                methodProp.ValueKind != JsonValueKind.String)
            {
                return CreateErrorResponse(responseId, -32600, "Invalid Request: 'method' must be a non-empty string.");
            }

            string? method = methodProp.GetString();
            if (string.IsNullOrWhiteSpace(method))
            {
                return CreateErrorResponse(responseId, -32600, "Invalid Request: 'method' cannot be empty.");
            }

            // Notifications (no id, or MCP notifications/* methods) must not produce a response
            if (!hasId || method.StartsWith("notifications/", StringComparison.Ordinal))
            {
                return null;
            }

            request.TryGetProperty("params", out JsonElement paramsElement);

            switch (method)
            {
                case "initialize":
                    return CreateSuccessResponse(responseId, HandleInitialize(paramsElement));

                case "ping":
                    return CreateSuccessResponse(responseId, new JsonObject());

                case "tools/list":
                    return CreateSuccessResponse(responseId, new JsonObject
                    {
                        ["tools"] = registry.GetToolDefinitions()
                    });

                case "tools/call":
                    return HandleToolsCall(responseId, paramsElement, registry);

                default:
                    return CreateErrorResponse(responseId, -32601, $"Method not found: {method}");
            }
        }

        private static JsonObject HandleInitialize(JsonElement paramsElement)
        {
            string negotiatedVersion = LatestProtocolVersion;

            if (paramsElement.ValueKind == JsonValueKind.Object &&
                paramsElement.TryGetProperty("protocolVersion", out JsonElement versionProp) &&
                versionProp.ValueKind == JsonValueKind.String)
            {
                string? requested = versionProp.GetString();
                if (!string.IsNullOrWhiteSpace(requested) && SupportedProtocolVersions.Contains(requested))
                {
                    negotiatedVersion = requested;
                }
            }

            return new JsonObject
            {
                ["protocolVersion"] = negotiatedVersion,
                ["capabilities"] = new JsonObject
                {
                    ["tools"] = new JsonObject
                    {
                        ["listChanged"] = false
                    }
                },
                ["serverInfo"] = new JsonObject
                {
                    ["name"] = "kticket",
                    ["version"] = GetServerVersion()
                },
                ["instructions"] = "Manage local Kerkenez Ticket issues, notes, apps, attachments, statistics, and Markdown/ZIP exports stored on this machine."
            };
        }

        private static JsonObject HandleToolsCall(JsonNode? responseId, JsonElement paramsElement, McpToolRegistry registry)
        {
            if (paramsElement.ValueKind != JsonValueKind.Object)
            {
                return CreateErrorResponse(responseId, -32602, "Invalid params: 'params' must be an object.");
            }

            if (!paramsElement.TryGetProperty("name", out JsonElement nameProp) ||
                nameProp.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(nameProp.GetString()))
            {
                return CreateErrorResponse(responseId, -32602, "Invalid params: 'name' must be a non-empty string.");
            }

            string toolName = nameProp.GetString()!;

            JsonElement argsElement = EmptyObjectDocument.RootElement;
            if (paramsElement.TryGetProperty("arguments", out JsonElement providedArgs) &&
                providedArgs.ValueKind != JsonValueKind.Null &&
                providedArgs.ValueKind != JsonValueKind.Undefined)
            {
                if (providedArgs.ValueKind != JsonValueKind.Object)
                {
                    return CreateErrorResponse(responseId, -32602, "Invalid params: 'arguments' must be an object.");
                }
                argsElement = providedArgs;
            }

            var (found, result) = registry.ExecuteTool(toolName, argsElement);
            if (!found)
            {
                return CreateErrorResponse(responseId, -32602, $"Unknown tool: {toolName}");
            }

            return CreateSuccessResponse(responseId, new JsonObject
            {
                ["content"] = result.Content,
                ["isError"] = result.IsError
            });
        }

        private static string GetServerVersion()
        {
            var infoVer = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion;
            if (!string.IsNullOrWhiteSpace(infoVer))
            {
                int plusIdx = infoVer.IndexOf('+');
                string clean = (plusIdx > 0 ? infoVer.Substring(0, plusIdx) : infoVer).Trim();
                if (!string.IsNullOrEmpty(clean))
                {
                    return clean;
                }
            }

            Version? version = Assembly.GetExecutingAssembly().GetName().Version;
            if (version == null)
            {
                return "0.0.0";
            }
            return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        }

        private static JsonNode? CloneIdNode(JsonElement idElement)
        {
            if (idElement.ValueKind == JsonValueKind.Null)
            {
                return null;
            }
            return JsonNode.Parse(idElement.GetRawText());
        }

        private static JsonObject CreateSuccessResponse(JsonNode? id, JsonObject result)
        {
            return new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["result"] = result
            };
        }

        private static JsonObject CreateErrorResponse(JsonNode? id, int code, string message)
        {
            return new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = new JsonObject
                {
                    ["code"] = code,
                    ["message"] = message
                }
            };
        }
    }
}
