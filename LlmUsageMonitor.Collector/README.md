# @elyspio/llm-usage-collector

Reads the Claude Code, Codex and Copilot CLI session logs of a workstation (`~/.claude/projects/**/*.jsonl`, `~/.codex/sessions/**/*.jsonl`, `~/.copilot/session-state/*/events.jsonl`) and uploads their hourly token usage to LLM Usage Monitor (`POST /api/token-usage`).

It also uploads the Claude Code sessions (`POST /api/sessions`): their name, whether they work, wait for the user or are closed, when they were opened and their tokens. The state comes from `claude agents --json`; without it (no or old Claude Code), no session is sent. Nothing of a conversation, nor the folder of the project, leaves the workstation.

On Linux, it follows as well the local models that Ollama runs as a systemd service (`ollama.service`, of the user or of the machine): the journal of the service gives the name of the model and the tokens of each request, `http://127.0.0.1:11434/api/ps` says when the model leaves the memory. A model is sent like a session, from its loading to its unloading. The journal only names a model when it loads: keep `OLLAMA_MAX_LOADED_MODELS=1`. The journal of a machine service is readable by the groups `adm` and `systemd-journal`.

The Copilot CLI logs what GitHub bills for each call: the collector sends that cost with the tokens, so a new Copilot model needs no update. The monitor prices the Claude Code and Codex tokens itself.

One package, two uses:

- **library**: for a desktop app that provides its own settings;
- **`llm-usage` CLI**: a standalone executable (Node SEA) for the workstations without Elytools.

## Standalone executable

Download `llm-usage-win-x64.exe`, `llm-usage-linux-x64` or `llm-usage-linux-arm64` (Raspberry Pi) from the latest [`collector-v*` release](https://github.com/Leo-LTdev/llm-usage-monitor/releases), then:

```sh
./llm-usage-linux-x64 install   # copies itself to ~/.local/bin/llm-usage and schedules `sync` every minute
llm-usage config set apiBaseUrl https://<machine>.<tailnet>.ts.net/llm-monitor-usage   # once: the address of the monitor (App:PublicUrl)
llm-usage status
```

This fork is not published on npm: only the executables of its releases are. macOS has no executable.

On Windows, `install` copies the executable to `%LOCALAPPDATA%\Programs\llm-usage\llm-usage.exe` and creates the scheduled task `LLM Usage Collector`. The task runs it through `conhost --headless`, so no window flashes. On Linux, `install` creates a `systemd --user` timer and a path unit that sends a Claude Code session as soon as its state changes, or a crontab line, every minute only, when systemd is not available. To keep a user timer running on a server without an open session, run `loginctl enable-linger $USER`.

The Linux binary needs `libatomic1` (`apt install libatomic1`), like the official Node.js 26 build.

| Command                                                    | Effect                                                                 |
| ---------------------------------------------------------- | ---------------------------------------------------------------------- |
| `sync`                                                     | Uploads the changed hours and the sessions (what the schedule runs)    |
| `review`                                                   | Shows the change of prompt, model and effort proposed in the monitor   |
| `status`                                                   | Workstation, session, last run and error, pending hours, installation  |
| `config`, `config set <key> <value>`, `config unset <key>` | `apiBaseUrl`, `machineName` (hostname when empty)                      |
| `install` / `uninstall [--purge]`                          | Stable copy + schedule / both removed (`--purge`: the data folder too) |
| `update [--check]`                                         | Replaces the installed executable with the latest release              |

`update` only accepts an executable signed, through [Sigstore](https://www.sigstore.dev), by the release workflow of this repository for the tag of that version: it needs access to `tuf-repo-cdn.sigstore.dev`. For a manual download: `gh attestation verify <file> --repo Leo-LTdev/llm-usage-monitor`. The versions before 0.5.0 have no attestation and check `SHA256SUMS` only.

There is no sign-in: the monitor is only reachable through Tailscale, which tells it the account of the workstation. The workstation must be signed in with the account set in `Tailscale:Login`, without a tag. The usage is only sent over `https` (`http` for this machine only).

## Prompt, model and effort of the new sessions

Each sync also sends what the new AI sessions of the workstation start with: the prompt in `~/.claude/guide.md`, and the default model and effort of Claude Code, Codex, the Copilot CLI and the Antigravity CLI. A change made in the settings of the monitor comes back as a proposal, announced once by a desktop notification on Linux.

**A proposal is never applied by the schedule.** `llm-usage review` shows every line that changes and only writes it after a `y` typed in a terminal: whoever takes over the monitor cannot instruct the AI sessions of the workstation. A prompt with invisible or control characters is refused. The other settings of each file are kept, and instructions already written for another assistant are left as they are.

## Data folder

`%LOCALAPPDATA%\elyspio\llm-usage` on Windows, `$XDG_DATA_HOME/elyspio/llm-usage` (default `~/.local/share/elyspio/llm-usage`) on Linux. `LLM_USAGE_DATA_DIR` overrides it; such a custom folder never takes over the Elytools data.

| File                        | Content                                                                     |
| --------------------------- | --------------------------------------------------------------------------- |
| `machine-id`                | Stable workstation id, generated once                                       |
| `state.json`, `status.json` | Read positions, hourly totals not uploaded yet; last run                    |
| `proposal.json`             | Last proposal announced, so that it is announced once                       |
| `previous-guide.md`         | The prompt replaced by the last accepted proposal                           |
| `sync.lock`                 | One sync at a time; taken over when its process is gone or after 15 minutes |
| `config.json`               | CLI settings                                                                |
| `install.json`              | Where `install` put the executable and which scheduler runs it              |
| `logs/collector.log`        | JSON lines, rotated at 1 MB (3 files kept)                                  |

Elytools and the CLI share this folder: on a workstation running both, they upload under the same machine id and take turns through the lock. The first run of either one moves the older Elytools data (`<app folder>/elytools/llm-usage`) here.

## Library

```ts
import { LlmUsageCollector, migrateLegacyData, defaultDataDir } from "@elyspio/llm-usage-collector";

await migrateLegacyData(defaultDataDir());
const collector = new LlmUsageCollector({
	holder: "elytools",
	getSettings: () => ({ apiBaseUrl: "https://<machine>.<tailnet>.ts.net", machineName: "" }),
	logger,
});
const { outcome, error } = await collector.sync(); // "uploaded" | "locked" | "failed"
```

## Development

```sh
pnpm install
pnpm check       # Oxfmt, Oxlint, types
pnpm test
pnpm build       # dist/: library + bin
pnpm build:exe   # build/: llm-usage-win-x64.exe, llm-usage-linux-x64, llm-usage-linux-arm64 (run it from PowerShell on Windows: the Git Bash tar cannot extract the Node archive)
```

Release: bump `version` in `package.json`, commit, then push the tag `collector-v<version>`. The release workflow (`.github/workflows/release.yml`) checks that the tag matches `package.json`, checks, tests and builds, then publishes the GitHub release `collector-v<version>` with the three executables, their `SHA256SUMS` and their attestation (`attestation.sigstore.json`). A version with a suffix (`0.3.0-rc.1`) is published as a prerelease.
