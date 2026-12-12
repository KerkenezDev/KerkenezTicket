namespace KerkenezTicket.CLI
{
    internal static class SkillTemplate
    {
        public const string Content = """
---
name: kticket
description: Manage local Kerkenez Ticket issues, work notes, statuses, tags, and file attachments using the kticket CLI with structured JSON output.
---

# Kerkenez Ticket CLI (`kticket`)

Use `kticket` to read, create, update, transition, annotate, and attach files to tickets stored in the local Kerkenez Ticket database.

## Agent Rules

1. **Always pass `--json`** on read and write commands (`list`, `view`, `add`, `edit`, `note`, `status`, `attach`, `delete`, `accounts`). Never scrape formatted terminal tables.
2. **Avoid shell quoting issues** by passing `--desc-file <path>` (for `add` / `edit`) and `--note-file <path>` (for `note` / `add` / `edit`) whenever content contains newlines, Markdown, stack traces, or quotes. Pass `-` as the file path to read from `stdin`.
3. **Never spawn interactive editors.** Always supply at least one mutation flag to `kticket edit <id>` (bare `kticket edit <id>` launches `$EDITOR` / Notepad).
4. **Check exit codes** before retrying:
   - `0`: Success
   - `1`: Runtime or database error
   - `2`: Invalid arguments, missing required flag, or invalid status/priority
   - `3`: Ticket or account not found
   - `4`: Input file (`--desc-file`, `--note-file`, or attachment) not found
   - `5`: Resource conflict or file lock
5. **Errors are written to `stderr`** (as single-line JSON `{"ok":false,"code":"...","error":"..."}` when `--json` is set), keeping `stdout` clean for JSON parsing.
6. **Multi-account forward compatibility:** Pass `--account <id|name>` (or set `KTICKET_ACCOUNT`) when acting on a specific account bucket; omit it to use the active account (`default`).

## Core Commands

```bash
# List open tickets for an app as JSON
kticket list --app myapp --open-only --json

# Search and filter tickets
kticket list --status todo --priority high --tag sync --limit 20 --json
kticket list --search "timeout" --json

# Inspect full ticket details, notes, and attachments
kticket view KT-12 --json

# Create a ticket using a description file
kticket add "Fix refresh timeout" -a myapp -p high -t bug --tag "sync,timeout" --desc-file ./desc.md --json

# Non-interactive edit (mutates SQLite directly without opening an editor)
kticket edit KT-12 --title "Fix token refresh timeout" --priority urgent --add-tag auth --remove-tag wip --json
kticket edit KT-12 --desc-file ./updated-desc.md --json

# Transition status (draft | backlog | todo | doing | done | killed)
kticket status KT-12 doing --json
kticket done KT-12 --json

# Append a timestamped work note (inline or from file / stdin)
kticket note KT-12 "Root cause: expired refresh token was cached." --json
kticket note KT-12 --note-file ./trace.txt --json

# Attach a log or screenshot
kticket attach KT-12 ./crash.log --json

# Delete a ticket non-interactively
kticket delete KT-12 --yes --json

# Manage account buckets
kticket accounts --json
kticket accounts add work --name "Work" --prefix "WK-" --json
kticket accounts use work --json

# Cold archives (archive old closed tickets, list, pull, restore)
kticket archive run --days 90 --json
kticket archive list --json
kticket archive pull KT-5 --json
kticket archive restore KT-5 --json

# Remote sync hub (kt-sync/1)
kticket sync status --json
kticket sync config --url "http://192.168.1.1:8787" --token "<secret>" --enable --json
kticket sync test --json
kticket sync now --json
```

## Environment & Database Overrides

- `KTICKET_DATA_DIR=<dir>` or `--data-dir <dir>`: Override the Kerkenez Ticket data folder.
- `--db <path>`: Target a specific SQLite database file.
- `KTICKET_ACCOUNT=<id|name>` or `--account <id|name>`: Target a specific account profile.
""";
    }
}
