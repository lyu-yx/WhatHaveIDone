<div align="center">

<img src="docs/icon.png" width="76" height="76" alt="WhatHaveIDone Icon" />

# WhatHaveIDone

**Keep your AI memory in your own hands—switch accounts or coding agents with your preferences, results, and next steps intact.**

WhatHaveIDone stores local Claude Code, Codex and Antigravity sessions and durable memory on Windows.<br/>
Never lose accumulated context to an account ban or tool switch—review work in a desktop sidebar and hand off relevant context through MCP or hooks.

**English** · [简体中文](README.zh-CN.md)

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10%20WPF-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6)](#quick-start)
[![MCP](https://img.shields.io/badge/Protocol-MCP%20%2B%20Hooks-10B981)](#connect-your-ai-clients)

[Quick Start](#quick-start) · [Live Demo](#see-it-in-action) · [Optional LLM Setup](#optional-ai-summarization-gemini-or-openai-compatible) · [Connect Clients](#connect-your-ai-clients) · [Architecture](#architecture--build)

</div>

## See It in Action

You asked Claude Code to index photo locations. Codex then ran the offline tests. Before another agent takes over, one distinction matters. **All 18 offline tests passed. Mixed-language search still needs verification.**

<p align="center">
  <img src="docs/demo-sync.gif" width="88%" alt="Animated cross-agent memory handoff: decisions from Claude Code automatically surface when switching to Codex" />
</p>

<p align="center">
  <img src="docs/handoff.png" width="47%" alt="Handoff view with the latest reports and an unverified result" />
  <img src="docs/task-map.png" width="47%" alt="One task map pairs three requests with replies from Claude Code and Codex" />
</p>

1. **Check the handoff.** Open Memory → Task handoff (记忆 → 任务接力). Each task card shows the latest available conclusions from up to three sessions, with the agent and time. Verify agent reports against the code or test output.
2. **Trace the work.** Click a task title to see your requests paired with agent replies in order. Each map follows a single task. Unassigned sessions have their own maps. Editing a live map creates a separate copy.
3. **Resume in another agent.** Open the same workspace in a connected client and ask it to continue the mixed-language tests. A hook can supply recent work. The agent can request the project brief and look up the original session through MCP when it needs more detail.

## What follows you across agents?

| Context | Example and scope |
| --- | --- |
| Personal preferences | “Start with a runnable example” can apply across projects. Your current request takes precedence. |
| Project knowledge | “Use SQLite for the index” stays with the matching workspace. Ambiguous matches withhold project content. |
| Work in progress | Results, next steps, priority todos and reports from up to five recent sessions can update independently of preferences. |
| Evidence | Search or reopen the source conversation on demand. Automatic handoffs omit full transcripts. |

**Drag a rule to the project where it belongs.** Open Memory → Project knowledge and drag the whole row. The destination card highlights as the rule snaps into place. Release to move, drag to the edge to scroll, or press Esc to cancel. Drop on the bottom targets to delete or promote to personal preferences. You can undo the last change. Source conversations and native configuration files stay intact.

<details>
<summary>See project context, supporting conversations and drag targets</summary>

<p align="center">
  <img src="docs/project-knowledge.png" width="45%" alt="Project scope, acceptance criteria and evidence for each rule" />
  <img src="docs/move-rule.png" width="45%" alt="Moving a rule to a highlighted project" />
</p>

</details>

Local inference runs automatically after milestones or idle periods. Promoting an inferred rule to personal preferences requires evidence from separate projects. Incoming suggestions from other devices still require review.

**How does “continue” work?** A connected hook supplies a compact snapshot for a matched project. Later events check local changes. Task reports and long-term rules have separate fingerprints. If nothing changed, the hook sends no additional memory text. When a hook is unavailable or the conversation loses context, the agent can request a fresh snapshot through MCP.

| Question | MCP tool | Result |
| --- | --- | --- |
| Where did we leave off? | `get_current_focus` | Preferences, project rules, open todos and recent handoffs |
| What did the other agent work on? | `list_task_catalog` | A project index of up to 50 session reports by default, filterable by agent |
| Where did we discuss an issue? | `search_memory` | Ranked excerpts and session IDs for one or more keywords |
| What exactly did the agent say? | `get_session_transcript` | Recent turns and a local source path if available |

Pass the same `cwd` to all four calls. Original files may contain unredacted material. Only open them when needed and authorized.

**Reuse comes first.** WhatHaveIDone checks curated notes and existing summaries, then extracts useful results from replies locally. Task maps, handoffs and change detection need no model key. Topic summarization skips sessions with matching local evidence and waits for unanswered requests. Clicking Sync with no changes no longer triggers a 60-day reanalysis. Background preference extraction and translation have separate schedules.

### Sidebar Walkthrough & Adaptive Themes

Pin a next step with `＋`. Checking it off also updates the source thread. Inspect preferences in **Memory**, or search by keyword in **Sessions** to jump straight back to the original conversation.

<p align="center">
  <img src="docs/demo-sidebar.gif" width="444" alt="Checking a task, inspecting preferences and searching sessions" />
</p>

<details>
<summary>See side-by-side light and dark desktop dock views</summary>

<img src="docs/ui-showcase.png" width="100%" alt="Light and dark WPF sidebar views rendered with sample data" />

</details>

## Quick Start

### Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows and run the following commands in PowerShell.

```powershell
git clone https://github.com/lyu-yx/WhatHaveIDone.git
cd WhatHaveIDone
.\build.ps1
.\release\WhatHaveIDone.exe
```

### Run a portable build (recommended)

Download `WhatHaveIDone-Windows-latest.zip` from [GitHub Releases](https://github.com/lyu-yx/WhatHaveIDone/releases/latest) and extract the whole archive into a permanent folder.

1. Ensure [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) is installed on Windows.
2. Run `WhatHaveIDone.exe`. Press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>D</kbd> to toggle the sidebar, or drag the title bar to either screen edge to dock it.

**Try it immediately without any API key:** Open **Sessions**, search a project name or keyword from a past chat, inspect the local task map, and click a card to jump back into the original assistant.

## Optional AI Summarization (Gemini or OpenAI-Compatible)

Automatic topic clustering, Chinese summary generation, and AI mind-map expansion are completely optional. Local session search, task handoff, task maps, and cross-agent preference sync work **without any API key**.

When enabled, WhatHaveIDone reads settings in order from:
1. Windows user/process environment variables
2. `%LOCALAPPDATA%\WhatHaveIDone\.env` (recommended)
3. `.env` in the same folder as `WhatHaveIDone.exe`

Restart the app after editing `.env`.

### Configuration Reference

| Variable | Alias | Default | Purpose |
| --- | --- | --- | --- |
| `GEMINI_API_KEY` | — | — | Enables Google Gemini (`gemini-4-hydrogen` → `gemini-4-neon` → `gemini-3.5-flash-lite`) |
| `OPENAI_API_KEY` | `LLM_API_KEY` | — | API key for any OpenAI-compatible provider (optional for `localhost` / `127.0.0.1`) |
| `OPENAI_BASE_URL` | `LLM_BASE_URL` | `https://api.openai.com/v1` | Base URL (`/chat/completions` is appended automatically if omitted) |
| `OPENAI_MODEL` | `LLM_MODEL` | `gpt-4o-mini` | Primary model for manual sync, dreaming, and mind-map generation |
| `OPENAI_BACKGROUND_MODEL` | `LLM_BACKGROUND_MODEL` | `OPENAI_MODEL` | Optional cheaper/faster model for automatic background sync and preference distillation |
| `LLM_PROVIDER` | — | `auto` | Set `openai` or `gemini` to force a provider when both keys exist (`auto` prefers Gemini if set, otherwise OpenAI-compatible) |

### Option A: Google Gemini

```env
GEMINI_API_KEY=your_gemini_api_key
```

### Option B: OpenAI-Compatible (OpenAI, DeepSeek, Aliyun DashScope/MaaS, OpenRouter, Groq, etc.)

```env
LLM_PROVIDER=openai
OPENAI_BASE_URL=https://dashscope.aliyuncs.com/compatible-mode/v1
OPENAI_API_KEY=your_api_key
OPENAI_MODEL=qwen-plus
# Optional: use a lighter model for background tasks
OPENAI_BACKGROUND_MODEL=qwen-turbo
```

> Works with any standard `/v1` or `/compatible-mode/v1` Chat Completions endpoint. If a provider does not support `response_format: { "type": "json_object" }`, the client retries automatically without it, and strips `<think>...</think>` blocks from reasoning models before parsing JSON.

### Option C: Local Models (Ollama / LM Studio — No API Key Needed)

```env
OPENAI_BASE_URL=http://localhost:11434/v1
OPENAI_MODEL=qwen2.5:7b
```

> Background processing can send excerpts to your model provider. The app filters common secrets and estimates costs for its background budget. Compatible providers share a single cost estimate, so actual charges may differ. For sensitive work, disable background sync and enable the manual preview.

## Connect Your AI Clients

1. **One-Click MCP Setup** — Open **Settings** in the sidebar and click **One-Click MCP Setup** to register the local MCP server for **Claude Code**, **Codex**, and **Antigravity**, then reload/restart your client.
2. **Event-based memory updates** — Run this in PowerShell 7 from the built repository or the extracted package.
   ```powershell
   pwsh -NoProfile -File ./scripts/Install-MemoryHooks.ps1
   ```
   The script registers hooks for Codex, Claude Code and Antigravity by default. Approve the Codex hook in `/hooks`. Enable Gemini CLI and Cursor separately. See [automatic memory & hook setup](docs/automatic-memory.md).
3. **Extended MCP Clients** — Also supports **VS Code Copilot**, **Windsurf**, and **OpenCode** via `scripts/Install-MemoryClients.ps1`.
4. **Monitor & Sync** — Open **Settings → Memory & Sync** or run `release\WhidMemoryHub.exe` to inspect per-client delivery receipts, review extracted suggestions, or sync preferences across machines using your own private sync folder.

<p align="center">
  <img src="docs/demo-hub.gif" width="88%" alt="Memory Hub walkthrough: client receipts, manual review of shared suggestions, and device sync" />
</p>

<details>
<summary>See the real WPF client activity table screenshot</summary>

<img src="docs/memory-hub.png" width="100%" alt="Memory Hub activity panel showing per-client sync status, check times, last delivery, and fingerprint" />

</details>

### Client Auto-Discovery & Custom Path Configuration

For standard installations, **Claude Code, Codex, Antigravity, and Cage are all auto-discovered**—no manual path setup is required. If you moved a client's install or data folder to a custom location, set the optional Windows environment variable below:

| Client | Auto-Discovered Locations | Optional Custom Path Override |
| --- | --- | --- |
| **Claude Code** | `~/.claude/projects`, `%APPDATA%\Claude\projects`, `%LOCALAPPDATA%\Claude\projects`; CLI in `~/.local/bin`, `%APPDATA%\npm`, or `PATH` | `CLAUDE_CONFIG_DIR` |
| **Codex** | `~/.codex` (`sessions`, `archived_sessions`, `session_index.jsonl`), `%APPDATA%\codex`, `%LOCALAPPDATA%\codex` | `CODEX_HOME` |
| **Antigravity** | `~/.gemini/antigravity/brain`, `%APPDATA%\antigravity\brain`, `%LOCALAPPDATA%\antigravity\brain`; executable in `%LOCALAPPDATA%\Programs\antigravity`, `Program Files\Antigravity`, or `PATH` | `ANTIGRAVITY_HOME` |
| **Cage (optional VM)** | Profile in `~/.claude-cage` (reads `environment-storage.json`); app/SSH in `PATH`, `%LOCALAPPDATA%\Programs\Cage`, `Program Files\Cage`, or Windows `OpenSSH` | `CAGE_HOME` (install dir), `CAGE_DATA_DIR` (VM data root), `CLAUDE_CAGE_CONFIG` (profile dir) |
| **Gemini CLI / Cursor / Copilot / Windsurf / OpenCode** | Standard user-profile config paths via `scripts/Install-MemoryHooks.ps1` and `scripts/Install-MemoryClients.ps1` | — |

> **Syncing shared preferences into a Cage VM (optional):** Create `%LOCALAPPDATA%\WhatHaveIDone\cage-memory-target.txt` containing the target Cage VM directory name and restart the bridge. Only online local VMs are synced; see [automatic-memory.md](docs/automatic-memory.md) for details.

- Hover over a client name to compare the last reporting build with the panel. A handshake confirms a connection. Delivery receipts show what the app returned. Check the conversation to see whether the assistant used it.
- Automatic hooks deliver a full `snapshot` once per session, then only `delta` changes (or silent `{}` when unchanged).
- Cross-device sharing uses a user-selected private folder with explicit review before adopting incoming rules.

[Memory Hub & Device Sync](docs/memory-hub.md) · [Memory Architecture & Protocols](docs/memory-architecture.md) · [Automatic Memory Hooks](docs/automatic-memory.md)

## Architecture & Build

Built with **WPF** and **.NET 10** with **zero third-party NuGet runtime dependencies**. Run `.\build.ps1` in PowerShell to publish a portable build to `.\release\`.

| Directory | Responsibility |
| --- | --- |
| [UI](UI/) · [Assets](Assets/) | Floating sidebar, direction workbench, Memory Hub, themes, motion & icons |
| [Core](Core/) · [Services](Services/) | Topic threads, task & mind maps, session scanning, client launcher & LLM providers |
| [Memory](Memory/) · [Mcp](Mcp/) · [Sync](Sync/) | Local `MemoryV5` store, handoff projection, incremental delivery, MCP server, hooks, budgets & device exchange |
| [Directions](Directions/) · [Dreaming](Dreaming/) · [Evidence](Evidence/) · [Context](Context/) | Project scoping, preference distillation, evidence index & prompt redaction |
| [scripts](scripts/) · [docs](docs/) | Hook/client installers & documentation |

## License & Attribution

Released under the [MIT License](LICENSE).

Client icons are sourced from [Lobe Icons](https://github.com/lobehub/lobe-icons) solely to identify compatible tools. All trademarks belong to their respective owners. See [Assets/Clients/NOTICE.txt](Assets/Clients/NOTICE.txt).
