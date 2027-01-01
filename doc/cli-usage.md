# SuperDownload CLI Command Usage Guide

**English** | [简体中文](cli-usage.zh-CN.md)

`SuperDownload.ConsoleApp` supports both an interactive htop-style TUI (when launched with no arguments) and a full-featured `System.CommandLine`-powered CLI for automation, scripting, and quick downloads.

---

## 1. Entry Modes

| Invocation | Behavior |
| :--- | :--- |
| `SuperDownload.ConsoleApp` | Launches the interactive Download Center TUI. |
| `SuperDownload.ConsoleApp <url> [options]` | Shortcut for `download <url> [options]`. |
| `SuperDownload.ConsoleApp curl ...` | Direct `curl` command passthrough (parsed by `InputUrlParser`). |
| `SuperDownload.ConsoleApp <subcommand> ...` | Runs a specific subcommand (`download`, `resume`, `config`, `history`, `update`, `about`, `completion`). |
| `SuperDownload.ConsoleApp --help` / `--version` | Displays localized help or application version. |

---

## 2. `download` (and Root Shortcut)

Downloads a file in non-interactive mode from an HTTP/HTTPS URL, dirty/Markdown link, mirror list, or `curl` command.

```bash
SuperDownload.ConsoleApp download <input> [options]
SuperDownload.ConsoleApp <input> [options]
```

### Options

| Option | Alias | Description |
| :--- | :--- | :--- |
| `--dir <path>` | `-d` | Override the save directory for this run. |
| `--output <name>` | `-o` | Override the output file name for this run (file name only; use `--dir` for directory). |
| `--overwrite` | — | Overwrite an existing destination file instead of auto-renaming. |
| `--conflict <mode>` | — | Conflict policy when destination exists: `ask`, `keep`, or `overwrite`. |
| `--limit-rate <rate>` | — | Limit download speed (e.g., `500K`, `10M`, `100Mbps`, or `0` for unlimited). |
| `--mirror <url>` | `-m` | Add a mirror URL (can be specified multiple times). |
| `--hash <digest>` | — | Expected checksum for verification (e.g., `sha256:<hex>` or `<hex>`). |
| `--header <header>` | `-H` | Custom HTTP header in `'Name: Value'` format (repeatable). |
| `--proxy <proxy>` | `-x` | Proxy setting: `http://...`, `socks5://...`, `system`, or `direct`. |
| `--user-agent <ua>` | `-A` | Override the HTTP `User-Agent` header. |
| `--referer <url>` | `-e` | Override the HTTP `Referer` header. |
| `--cookie <cookie>` | `-b` | Override the HTTP `Cookie` header. |
| `--insecure` | `-k` | Allow insecure TLS/SSL server certificates for this run. |
| `--quiet` | `-q` | Suppress non-essential informational notices. |

> [!NOTE]
> `--overwrite` and `--conflict` cannot contradict each other. Passing `--overwrite` together with `--conflict keep` or `--conflict ask` fails immediately with exit code `2` (`InvalidInput`).

### Combining Options with `curl` Passthrough

Because `curl` has its own flags (`-H`, `-A`, `-X`, etc.), use `--` to separate SuperDownload options from the `curl` command:

```bash
SuperDownload.ConsoleApp download -d ./downloads --limit-rate 20M -A "MyAgent/1.0" -- \
  curl -H "Authorization: Bearer token" -e "https://ref.example.com/" "https://example.com/archive.tar.gz"
```

**Override precedence (highest to lowest):**
1. **Explicit CLI options** (e.g. `-A "MyAgent/1.0"`, `-H`, `-d`, `--limit-rate`)
2. **Parsed `curl` metadata** (headers, `Referer`, `Cookie`, `User-Agent`, `Authorization`)
3. **Configuration file defaults** (`settings.superdownload.jsonc`)

---

## 3. Subcommands

### `resume` — List or Resume Incomplete Tasks

```bash
SuperDownload.ConsoleApp resume                  # List incomplete tasks (same as `resume list`)
SuperDownload.ConsoleApp resume list             # List incomplete tasks with 1-based index & integrity status
SuperDownload.ConsoleApp resume <index|name>     # Resume a specific task by 1-based index or filename match
SuperDownload.ConsoleApp resume --all            # Resume all valid incomplete tasks
```

### `config` — Inspect, Validate, or Edit Configuration

```bash
SuperDownload.ConsoleApp config                  # Print path to settings.superdownload.jsonc
SuperDownload.ConsoleApp config path             # Print path to settings.superdownload.jsonc
SuperDownload.ConsoleApp config show             # Display effective settings summary
SuperDownload.ConsoleApp config validate         # Validate JSONC syntax and deserialization
SuperDownload.ConsoleApp config edit             # Open settings.superdownload.jsonc in an editor
```

> [!TIP]
> On Linux/macOS/headless environments, `config edit` checks `$VISUAL`, then `$EDITOR`, then GUI desktop openers (`open`/`xdg-open` when a display session is active), and falls back to `nano` or `vi`. If no editor is available, it exits cleanly with an actionable message.

### `history` — View or Clear Download History

```bash
SuperDownload.ConsoleApp history                 # List recent 20 entries
SuperDownload.ConsoleApp history list -n 50      # List up to 50 recent entries (`--limit`)
SuperDownload.ConsoleApp history clear           # Clear all saved download history
```

### `update` — Check for Updates

```bash
SuperDownload.ConsoleApp update                         # Check using configured channel
SuperDownload.ConsoleApp update --channel prerelease    # Check `stable` or `prerelease` channel (`-c`)
```

### `about` — Version & Environment Diagnostics

```bash
SuperDownload.ConsoleApp about
```

Prints version, SwarmShift™ deployment mode, .NET runtime, OS/architecture, CPU/RAM, terminal capabilities, and key directories.

### `completion` — Shell Auto-Completion

Generates dynamic shell auto-completion scripts powered by `System.CommandLine`'s `[suggest]` directive (supporting subcommands, options, `--conflict`, `--channel`, `--proxy`, `--limit-rate`, `--hash`, and live `resume` task targets).

#### Temporary (Current Session Only)

```powershell
# PowerShell (Windows / macOS / Linux)
.\SuperDownload.ConsoleApp.exe completion powershell | Out-String | Invoke-Expression
```

```bash
# Bash (Linux / macOS)
eval "$(./SuperDownload.ConsoleApp completion bash --command ./SuperDownload.ConsoleApp)"

# Zsh (macOS / Linux)
eval "$(./SuperDownload.ConsoleApp completion zsh --command ./SuperDownload.ConsoleApp)"

# Fish (Linux / macOS)
./SuperDownload.ConsoleApp completion fish --command ./SuperDownload.ConsoleApp | source
```

#### Permanent Registration (Recommended)

Once `SuperDownload.ConsoleApp` is on your `PATH` (or replace with its full path / alias using `--command <name>`):

- **PowerShell (Windows / macOS / Linux)** — add to your `$PROFILE`:
  ```powershell
  if (Get-Command SuperDownload.ConsoleApp -ErrorAction SilentlyContinue) {
      SuperDownload.ConsoleApp completion powershell | Out-String | Invoke-Expression
  }
  ```
- **Bash (Linux / macOS)** — add to `~/.bashrc` (or `~/.bash_profile` on macOS):
  ```bash
  eval "$(SuperDownload.ConsoleApp completion bash)"
  ```
- **Zsh (macOS / Linux)** — add to `~/.zshrc`:
  ```zsh
  eval "$(SuperDownload.ConsoleApp completion zsh)"
  ```
- **Fish (Linux / macOS)** — save to `~/.config/fish/completions/` for lazy loading (recommended), or source in `~/.config/fish/config.fish`:
  ```fish
  SuperDownload.ConsoleApp completion fish > ~/.config/fish/completions/SuperDownload.ConsoleApp.fish
  ```

> [!TIP]
> If you alias or rename the binary (e.g., `sd`), pass `--command sd` (`-c sd`) when generating the script. After editing your shell profile, restart your terminal (or reload the profile) and press **`Tab`** to trigger completions.

---

## 4. Process Exit Codes

| Code | Name | Meaning |
| :--- | :--- | :--- |
| `0` | `Success` | Operation completed successfully (including `--help` / `--version`). |
| `1` | `GeneralFailure` | General runtime, network, or update check failure. |
| `2` | `InvalidInput` | Invalid CLI syntax, conflicting options, invalid URL/hash/rate, or config validation failure. |
| `3` | `FileSystemOrPermissionError` | Insufficient disk space, permission denied, or editor launch failure. |
| `4` | `IntegrityMismatch` | Checkpoint HMAC-SHA256 integrity or file hash verification mismatch. |
| `130` | `Cancelled` | Cancelled by user or signal (`Ctrl+C`). |
