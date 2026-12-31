<div align="center">

<img src="docs/icon.png" width="76" height="76" alt="WhatHaveIDone Icon" />

# WhatHaveIDone

**Your local-first memory hub across AI coding agents—finish in Claude Code, pick up seamlessly in Antigravity, Codex, or Cursor.**

Keep your preferences, project rules, and work-in-progress on your own Windows machine.<br/>
Auto-capture, summarize, drag-to-adjust, delete with undo, and auto-dispatch context via **MCP + Hooks**—with **zero API key required** for core workflows and zero vendor lock-in.

**English** · [简体中文](README.zh-CN.md)

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10%20WPF-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6)](#quick-start)
[![MCP](https://img.shields.io/badge/Protocol-MCP%20%2B%20Hooks-10B981)](#connect-your-ai-clients)

[Why WhatHaveIDone](#why-whathaveidone) · [Memory Control](#full-control-over-your-memory) · [Quick Start](#quick-start) · [Connect Clients](#connect-your-ai-clients) · [Optional AI Setup](#optional-ai-summarization-gemini-or-openai-compatible)

</div>

<p align="center">
  <img src="docs/demo-sync.gif" width="96%" alt="Cross-Agent Local Memory Hub: finish work in Claude Code, automatically structure into Personal Prefs, Project Rules, and Task Handoff, and dispatch to Antigravity and Codex via Hook and MCP" />
</p>

## Why WhatHaveIDone?

Switching between **Claude Code, Codex, Antigravity, Cursor, or new accounts** usually means repeating your coding style, architecture decisions, and where you left off. WhatHaveIDone acts as a **local memory & handoff layer** sitting underneath all your AI coding assistants:

| Advantage | What it actually does for you |
| --- | --- |
| **Auto In & Out (Hook + MCP)** | Captures outcomes after milestones or idle periods and automatically injects a compact `snapshot` on the first turn—then sends only `delta` updates on change (or silent `{}` when unchanged). |
| **Auto Summarize & Evolve** | Distills scattered multi-agent chats into structured **Personal Preferences**, **Project Knowledge**, and **Task Handoffs**. Keeps up to **10 previous revisions** locally so you can roll back any change. |
| **Adjust, Promote, Delete & Undo** | Memory isn't a black box: **drag any rule** to another project with magnetic snapping, **promote** cross-project rules to global preferences, or **delete** stale rules with one-click **Undo**. Original chat logs are never modified. |
| **Strict Scoping & Evidence** | Personal preferences travel across workspaces; project rules stay strictly isolated by directory (`cwd`). Every summary and handoff links back to the original session so you can verify agent claims. |
| **Zero API Key Core & Local-First** | Local session search, task handoffs, task maps, and cross-agent sync work **without any API key**. Everything lives on your machine—immune to account bans or tool switches. |
| **Floating Sidebar & One-Click Jump** | Adaptive light/dark WPF dock on Windows: review history, pin next steps, inspect task maps, search across clients, and jump straight back into the original conversation. |

## Full Control Over Your Memory

Unlike opaque cloud memory that silently drifts or pollutes other projects, WhatHaveIDone makes every memory item **visible, editable, traceable, and reversible**:

<p align="center">
  <img src="docs/demo-memory.gif" width="96%" alt="Controllable Local Memory: auto summarize with traceable evidence, drag-and-drop adjust across projects, safe delete with undo, and incremental auto in/out delivery" />
</p>

- **Auto Summarize & Version History** — Extracts conclusions, decisions, corrections, and pending verifications locally first (reusing curated notes and verified results before ever calling an optional LLM). Auto-revisions keep the last **10 versions** locally for one-click rollback.
- **Drag to Adjust Scope** — In **Memory → Project knowledge**, drag any rule row to another project card (cards highlight and snap magnetically), drop onto the bottom bar to **delete** or **promote to Personal Preferences**, and hit **Undo** anytime.
- **Auto In & Out Delivery** — Separate fingerprints track `personal`, `project`, and `working` memory. Connected hooks stay silent (`{}`) when nothing changed; when context is compacted or a hook isn't active, agents can pull fresh context on demand via MCP.

| Context Layer | Scope & Behavior |
| --- | --- |
| **Personal Preferences** | e.g., *"Give conclusions first, then details"* — applies globally across projects; your current prompt always takes precedence. Auto-promotion requires cross-project evidence. |
| **Project Knowledge** | e.g., *"Use SQLite FTS5 + WAL for indexing"* — strictly bound to the matching workspace directory (`cwd`); ambiguous matches withhold project rules. |
| **Task Handoff & Progress** | Latest conclusions, next steps, priority todos, and reports from recent sessions—updated independently of long-term rules. |
| **Traceable Evidence** | Search or jump straight back to the source session on demand; automatic handoffs never dump raw full transcripts. |

## Real Desktop App Views

### Task Handoff & Single-Task Maps

Check the latest conclusions from up to three sessions per task in **Memory → Task handoff**, and click any task title to open its chronological **Task Map** pairing your prompts with replies across Claude Code, Codex, and Antigravity.

<p align="center">
  <img src="docs/handoff.png" width="48%" alt="Task handoff view with latest reports and pending verification" />
  <img src="docs/task-map.png" width="48%" alt="Single-task map pairing user requests with replies from Claude Code and Codex" />
</p>

### Floating Sidebar & Adaptive Themes

Pin a next step with `＋`, check it off to sync back to the source thread, browse **Memory**, or search by keyword in **Sessions** to jump straight back to the original assistant.

<p align="center">
  <img src="docs/demo-sidebar.gif" width="444" alt="Native WPF floating sidebar: checking tasks, inspecting preferences, and searching sessions" />
</p>

<details>
<summary>See more real WPF screenshots (Light/Dark dock, Project Knowledge & Drag-to-Move)</summary>

<p align="center">
  <img src="docs/ui-showcase.png" width="100%" alt="Light and dark WPF sidebar views rendered with sample data" />
</p>

<p align="center">
  <img src="docs/project-knowledge.png" width="48%" alt="Project scope, acceptance criteria and supporting evidence for each rule" />
  <img src="docs/move-rule.png" width="48%" alt="Dragging a rule onto a highlighted target project" />
</p>

</details>

## Quick Start

### Option 1: Portable Release (Recommended)

Download `WhatHaveIDone-Windows-latest.zip` from [GitHub Releases](https://github.com/lyu-yx/WhatHaveIDone/releases/latest) and extract the archive into a permanent folder.

1. Ensure [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) is installed on Windows.
2. Run `WhatHaveIDone.exe`. Press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>D</kbd> to toggle the sidebar, or drag the title bar to either screen edge to dock it.

> **Try it immediately with zero API key:** Open **Sessions**, search a project name or keyword from a past chat, inspect the local task map, and click a card to jump back into the original assistant.

### Option 2: Build from Source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows and run in PowerShell:

```powershell
git clone https://github.com/lyu-yx/WhatHaveIDone.git
cd WhatHaveIDone
.\build.ps1
.\release\WhatHaveIDone.exe
```

## Connect Your AI Clients

1. **One-Click MCP Setup** — Open **Settings** in the sidebar and click **One-Click MCP Setup** to register the local MCP server for **Claude Code**, **Codex**, and **Antigravity**, then reload/restart your client.
2. **Automatic Event Hooks** — Run from the repository or extracted package root in PowerShell 7:
   ```powershell
   pwsh -NoProfile -File ./scripts/Install-MemoryHooks.ps1
   ```
   Registers hooks for **Codex**, **Claude Code**, and **Antigravity** by default (approve the Codex hook in `/hooks`). **Gemini CLI** and **Cursor** can be enabled separately. See [Automatic Memory & Hook Setup](docs/automatic-memory.md).
3. **Extended MCP Clients** — Also supports **VS Code Copilot**, **Windsurf**, and **OpenCode** via `scripts/Install-MemoryClients.ps1`.
4. **Monitor Receipts & Device Sync** — Open **Settings → Memory & Sync** or run `release\WhidMemoryHub.exe` to inspect per-client delivery receipts (`snapshot` / `delta` / `{}`), review external suggestions, or sync preferences across machines via your own private folder.

### MCP Tools Available to Agents

Pass the same workspace `cwd` to all four tools:

| Question | MCP Tool | Result |
| --- | --- | --- |
| Where did we leave off? | `get_current_focus` | Personal preferences, matched project rules, open todos, and recent handoffs |
| What did other agents work on? | `list_task_catalog` | Project index of up to 50 session reports by default, filterable by agent |
| Where did we discuss an issue? | `search_memory` | Ranked excerpts and session IDs for one or more keywords |
| What exactly was said? | `get_session_transcript` | Recent turns and local source path if available |

<details>
<summary>See real WPF Memory Hub client activity panel</summary>

<img src="docs/memory-hub.png" width="100%" alt="Memory Hub activity panel showing per-client sync status, check times, last delivery, and fingerprint" />

</details>

### Client Auto-Discovery & Custom Path Overrides

For standard installations, **Claude Code, Codex, Antigravity, and Cage are all auto-discovered**—no manual path setup needed. Override with environment variables only if you moved a data directory:

| Client | Auto-Discovered Locations | Optional Custom Override |
| --- | --- | --- |
| **Claude Code** | `~/.claude/projects`, `%APPDATA%\Claude\projects`, `%LOCALAPPDATA%\Claude\projects`; CLI in `~/.local/bin`, `%APPDATA%\npm`, or `PATH` | `CLAUDE_CONFIG_DIR` |
| **Codex** | `~/.codex` (`sessions`, `archived_sessions`, `session_index.jsonl`), `%APPDATA%\codex`, `%LOCALAPPDATA%\codex` | `CODEX_HOME` |
| **Antigravity** | `~/.gemini/antigravity/brain`, `%APPDATA%\antigravity\brain`, `%LOCALAPPDATA%\antigravity\brain`; app in `%LOCALAPPDATA%\Programs\antigravity`, `Program Files\Antigravity`, or `PATH` | `ANTIGRAVITY_HOME` |
| **Cage (optional VM)** | `~/.claude-cage` (`environment-storage.json`); app/SSH in `PATH`, `%LOCALAPPDATA%\Programs\Cage`, `Program Files\Cage`, or Windows `OpenSSH` | `CAGE_HOME`, `CAGE_DATA_DIR`, `CLAUDE_CAGE_CONFIG` |
| **Gemini CLI / Cursor / Copilot / Windsurf / OpenCode** | Standard user-profile config paths via `scripts/Install-MemoryHooks.ps1` and `scripts/Install-MemoryClients.ps1` | — |

Deep-dive docs: [Memory Hub & Device Sync](docs/memory-hub.md) · [Memory Architecture & Protocols](docs/memory-architecture.md) · [Automatic Memory Hooks](docs/automatic-memory.md)

## Optional AI Summarization (Gemini or OpenAI-Compatible)

Automatic topic clustering, Chinese summary generation, and AI mind-map expansion are **completely optional**. Local session search, task handoff, task maps, and cross-agent preference sync work **without any API key**.

Settings load in order from:
1. Windows user/process environment variables
2. `%LOCALAPPDATA%\WhatHaveIDone\.env` (recommended)
3. `.env` next to `WhatHaveIDone.exe`

Restart the app after editing `.env`.

| Variable | Alias | Default | Purpose |
| --- | --- | --- | --- |
| `GEMINI_API_KEY` | — | — | Enables Google Gemini (`gemini-4-hydrogen` → `gemini-4-neon` → `gemini-3.5-flash-lite`) |
| `OPENAI_API_KEY` | `LLM_API_KEY` | — | API key for any OpenAI-compatible provider (optional for `localhost` / `127.0.0.1`) |
| `OPENAI_BASE_URL` | `LLM_BASE_URL` | `https://api.openai.com/v1` | Base URL (`/chat/completions` appended automatically if omitted) |
| `OPENAI_MODEL` | `LLM_MODEL` | `gpt-4o-mini` | Primary model for manual sync, dreaming, and mind-map generation |
| `OPENAI_BACKGROUND_MODEL` | `LLM_BACKGROUND_MODEL` | `OPENAI_MODEL` | Optional cheaper/faster model for background sync and preference distillation |
| `LLM_PROVIDER` | — | `auto` | Set `openai` or `gemini` to force a provider when both keys exist |

```env
# Option A: Google Gemini
GEMINI_API_KEY=your_gemini_api_key

# Option B: OpenAI-Compatible (OpenAI, DeepSeek, DashScope/Qwen, OpenRouter, etc.)
LLM_PROVIDER=openai
OPENAI_BASE_URL=https://dashscope.aliyuncs.com/compatible-mode/v1
OPENAI_API_KEY=your_api_key
OPENAI_MODEL=qwen-plus
OPENAI_BACKGROUND_MODEL=qwen-turbo

# Option C: Local Models (Ollama / LM Studio — no API key needed)
OPENAI_BASE_URL=http://localhost:11434/v1
OPENAI_MODEL=qwen2.5:7b
```

> Background processing redacts common secrets and respects daily token & monthly budget caps. For sensitive work, disable background sync and use manual preview.

## Architecture & Build

Built with **WPF** and **.NET 10** with **zero third-party NuGet runtime dependencies**.

| Directory | Responsibility |
| --- | --- |
| [UI](UI/) · [Assets](Assets/) | Floating sidebar, direction workbench, Memory Hub, themes, motion & icons |
| [Core](Core/) · [Services](Services/) | Topic threads, task & mind maps, session scanning, client launcher & LLM providers |
| [Memory](Memory/) · [Mcp](Mcp/) · [Sync](Sync/) | Local `MemoryV5` store, handoff projection, incremental delivery, MCP server, hooks, budgets & device exchange |
| [Directions](Directions/) · [Dreaming](Dreaming/) · [Evidence](Evidence/) · [Context](Context/) | Project scoping, preference distillation, rule evolution, evidence index & prompt redaction |
| [scripts](scripts/) · [docs](docs/) | Hook/client installers & documentation |

## License & Attribution

Released under the [MIT License](LICENSE).

Client icons are sourced from [Lobe Icons](https://github.com/lobehub/lobe-icons) solely to identify compatible tools. All trademarks belong to their respective owners. See [Assets/Clients/NOTICE.txt](Assets/Clients/NOTICE.txt).
