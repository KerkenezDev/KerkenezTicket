# Kerkenez Ticket

A local-first, zero-telemetry ticket and issue tracking desktop application and CLI tailored specifically for solo developers and independent software engineers.

---

## Highlights

- **Local-First & Private**: Stores all data on your machine in standard SQLite (`%APPDATA%\Kerkenez\ticket\accounts\<id>\tickets.db`). No cloud accounts, no external servers required, and zero telemetry.
- **Multi-Account Buckets**: Isolate personal, work, or team workspaces (`accounts/<id>/`) with per-account preferences, prefixes, and DPAPI-isolated sync secrets.
- **Cold Archives**: Automatically move aged `Done`/`Killed` tickets into size-capped `.ktarchive.gz` shards while keeping searchable index stubs for instant on-demand pull or restore.
- **Optional Open Remote Sync (`kt-sync/1`)**: Sync deltas, append-only notes, and content-addressed attachments/archives with any self-hosted hub (Docker, Raspberry Pi, or embedded Entware routers over direct IP, Tailscale, or KeenDNS). See [docs/SYNC_PROTOCOL.md](docs/SYNC_PROTOCOL.md) and [sync-hub/README.md](sync-hub/README.md).
- **Custom Projects & Apps**: Track issues across any number of projects without rigid presets. Add, customize, and badge projects with your own colors.
- **Full CLI (`kticket`)**: Create, list, inspect, and transition tickets directly from your command line or scripts.
- **Built-in MCP Server (`kticket --mcp`)**: Connect local AI coding agents directly to your tickets over stdio.
- **Flexible UI**: Dual-pane layout with persistent splitter memory, live real-time system logs, automated single-file JSON backups, and multi-monitor DPI support.
- **Single Executable Deployment**: Runs cleanly on Windows without external services, databases, or cloud accounts.

---

## Command Line Interface (`kticket`)

The optional companion CLI provides instant ticket management from PowerShell, Windows Terminal, or Command Prompt.

**Opt-In Installation:** Kerkenez Ticket ships as a single desktop executable (`KerkenezTicket.exe`) and never silently drops binaries or modifies `PATH` at startup. To install the CLI, open **Settings → Terminal CLI & MCP Server** and click **Install CLI** (downloads `kticket.exe` from GitHub Releases and verifies its published SHA-256 checksum), then optionally click **Add to PATH** (or **Remove CLI** at any time to undo everything).

```bash
# 1. Create a ticket
kticket add "Fix authentication token refresh timeout" -a auth -p high -t bug

# 2. List tickets (with optional filters)
kticket list
kticket list --app auth --status doing
kticket list --type bug --status todo

# 3. View ticket details & work notes
kticket view KT-1

# 4. Update status
kticket status KT-1 doing
kticket done KT-1
kticket kill KT-1

# 5. Append quick notes (timestamped) without the GUI
kticket note KT-1 "NullReferenceException at Foo.Bar() line 42"
kticket note 1 "repro: open dashboard -> click refresh -> crash"

# 6. Open notes in $EDITOR or notepad for freeform editing
kticket edit KT-1

# 7. Export single-file unencrypted JSON backup
kticket export my_tickets.json

# 8. Register CLI in user PATH
kticket register

# 9. Complete uninstallation (removes registry, PATH, CLI, and data)
kticket uninstall [--yes]
```

---

## MCP Server (AI Agents)

`kticket --mcp` runs a local stdio MCP (Model Context Protocol) server so AI coding agents and assistants can read and manage your tickets directly.

Make sure `kticket` is installed (via **Settings → Install CLI**) and either on your `PATH` (via **Settings → Add to PATH** or `kticket register`) or referenced by its full path (`%LOCALAPPDATA%\Programs\Kerkenez\bin\kticket.exe`). **Settings → Copy MCP Config** generates the matching JSON automatically.

Add this to your agent's MCP configuration (Claude Desktop, Cursor, Windsurf, Antigravity, Cline, etc.):

```json
{
  "mcpServers": {
    "kticket": {
      "command": "kticket",
      "args": ["--mcp"]
    }
  }
}
```

Or with Claude Code:

```bash
claude mcp add kticket -- kticket --mcp
```

Once connected, agents can list/search/inspect tickets and attachments, create/update/delete tickets, transition statuses, append work notes, manage tracked apps, export Markdown/ZIP reports, and view ticket statistics.

---

## Uninstallation & Windows Settings Integration

Kerkenez Ticket registers with Windows Settings (`HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\KerkenezTicket`). It automatically health-checks and heals its registry entry and executable path on every startup.

You can uninstall Kerkenez Ticket at any time via:
- **Windows Settings**: Go to **Settings -> Apps -> Installed Apps**, find **Kerkenez Ticket**, and click **Uninstall**.
- **Desktop Application Command**: `KerkenezTicket.exe --uninstall` (or `--uninstall --quiet` for silent mode).
- **CLI Command**: `kticket uninstall` (or `kticket uninstall --yes`).

A complete uninstall cleans:
1. Windows Settings Installed Apps registration
2. User `PATH` environment variable registration
3. `kticket.exe` in `%LOCALAPPDATA%\Programs\Kerkenez\bin\` (only removing the shared `bin` folder and its `PATH` entry if no other Kerkenez CLIs remain)
4. All tickets database, configuration, and backups in `%APPDATA%\Kerkenez\ticket\`

---

## Building from Source

### Prerequisites
- [.NET 10.0 SDK](https://dotnet.microsoft.com/download) on Windows 10/11.

### Standalone Build & Release Assets
To compile standalone binaries for the Desktop GUI (`KerkenezTicket.exe`) and optional CLI (`kticket.exe`):
```powershell
dotnet publish KerkenezTicket.csproj -c Release -r win-x64 --self-contained -o .\publish\app\
dotnet publish cli\KTicketCli.csproj -c Release -r win-x64 --self-contained -o .\publish\cli\
```
When publishing GitHub Releases, attach `KerkenezTicket.exe` for the desktop app release alongside `kticket.exe` and `kticket.exe.sha256` for on-demand CLI installation.

---

## License

This project is licensed under the [MIT License](LICENSE).
Third-party component attributions and licenses are documented in [NOTICES.md](NOTICES.md).
