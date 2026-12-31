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

[Why WhatHaveIDone](#why-whathaveidone) · [Memory Control](#full-control-over-your-memory) · [Desktop Workbench](#desktop-workbench) · [Quick Start](#quick-start) · [Connect Clients](#connect-your-ai-clients)

</div>

<br/>

<p align="center">
  <img src="docs/demo-sync.gif" width="96%" alt="Cross-Agent Local Memory Hub: finish work in Claude Code, automatically structure into Personal Prefs, Project Rules, and Task Handoff, and dispatch to Antigravity and Codex via Hook and MCP" />
</p>

---

## Why WhatHaveIDone?

Switching between **Claude Code, Codex, Antigravity, Cursor, or new accounts** usually means repeating your coding style, architecture decisions, and where you left off. WhatHaveIDone runs locally on Windows as a **unified memory & task-handoff layer** underneath all your AI coding assistants:

| Advantage | What it actually does for you |
| --- | --- |
| **Auto In & Out (Hook + MCP)** | Captures outcomes after milestones or idle periods and injects a compact `snapshot` on the first turn—then sends only `delta` updates on change (or silent `{}` when unchanged). |
| **Auto Summarize & Evolve** | Distills scattered multi-agent chats into structured **Personal Preferences**, **Project Knowledge**, and **Task Handoffs**, keeping up to **10 local revisions** for one-click rollback. |
| **Adjust, Promote, Delete & Undo** | Memory is never a black box: **drag any rule** to another project with magnetic snapping, **promote** cross-project rules to global preferences, or **delete** stale rules with one-click **Undo**. Source logs stay untouched. |
| **Strict Scoping & Evidence** | Personal preferences travel across workspaces; project rules stay strictly isolated by directory (`cwd`). Every summary and handoff links back to the original session for verification. |
| **Local-First & Zero API Key Core** | Local session search, task handoffs, task maps, and cross-agent sync work **without any API key**. Your memory stays on your machine—immune to account bans or tool switches. |
| **Adaptive Desktop Dock & Jump-Back** | Native WPF sidebar with automatic multi-monitor light/dark theming: pin next steps, inspect task maps, search across clients, and jump straight back into the original chat. |

---

## Full Control Over Your Memory

Unlike opaque cloud memory that silently drifts or leaks across repositories, WhatHaveIDone makes every memory item **visible, editable, traceable, and reversible**:

<p align="center">
  <img src="docs/demo-memory.gif" width="96%" alt="Controllable Local Memory: auto summarize with traceable evidence, drag-and-drop adjust across projects, safe delete with undo, and incremental auto in/out delivery" />
</p>

| Memory Layer | Scope & Behavior |
| --- | --- |
| **Personal Preferences** | e.g., *"Give conclusions first, then details"* — applies globally across projects; your current prompt always wins. Auto-promotion requires evidence across separate projects. |
| **Project Knowledge** | e.g., *"Use SQLite FTS5 + WAL for indexing"* — strictly bound to the matching workspace directory (`cwd`); ambiguous matches withhold project rules. |
| **Task Handoff & Progress** | Latest conclusions, next steps, priority todos, and pending verifications from recent sessions—updated independently of long-term rules. |
| **Traceable Evidence** | Search or jump straight back to the source session on demand; automatic handoffs never dump raw full transcripts into your prompt. |

---

## Desktop Workbench

Press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>D</kbd> to summon the floating sidebar on any screen edge. It adapts automatically to light and dark wallpapers, pairs multi-agent history into single-task maps, and lets you jump back to any source chat in one click.

<table>
  <tr>
    <td width="33.3%" align="center" valign="top">
      <img src="docs/demo-sidebar-en.gif" width="100%" alt="Interactive floating sidebar: check off priority todos and search sessions across clients" />
      <br/><sub><b>Interactive Sidebar (Light)</b><br/>Check off priority todos & search across clients</sub>
    </td>
    <td width="33.3%" align="center" valign="top">
      <img src="docs/handoff-en.png" width="100%" alt="Task Handoff view showing latest reports and pending verifications across agents" />
      <br/><sub><b>Task Handoff (Light)</b><br/>Latest conclusions & pending checks per task</sub>
    </td>
    <td width="33.3%" align="center" valign="top">
      <img src="docs/task-map-en.png" width="100%" alt="Dark-mode Single-Task Map pairing prompts with Claude Code and Codex replies" />
      <br/><sub><b>Single-Task Map (Dark)</b><br/>Chronological prompts paired with agent replies</sub>
    </td>
  </tr>
</table>

---

## Quick Start

### Option 1 · Portable Release (Recommended)

Download `WhatHaveIDone-Windows-latest.zip` from [GitHub Releases](https://github.com/lyu-yx/WhatHaveIDone/releases/latest) and extract it into a permanent folder.

1. Ensure [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) is installed on Windows.
2. Launch `WhatHaveIDone.exe` and press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>D</kbd> to toggle the sidebar (drag the title bar to dock to either screen edge).

> **Zero-config tryout:** No API key needed—open **Sessions**, search any past project or keyword, inspect its local task map, and click to jump straight back into the original assistant.

### Option 2 · Build from Source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows and run in PowerShell:

```powershell
git clone https://github.com/lyu-yx/WhatHaveIDone.git
cd WhatHaveIDone
.\build.ps1
.\release\WhatHaveIDone.exe
```

---

## Connect Your AI Clients

1. **One-Click MCP Setup** — Open **Settings** in the sidebar and click **One-Click MCP Setup** to register the local MCP server for **Claude Code**, **Codex**, and **Antigravity**, then reload your client.
2. **Automatic Event Hooks** — Run in PowerShell 7 from the repository or extracted package root:
   ```powershell
   pwsh -NoProfile -File ./scripts/Install-MemoryHooks.ps1
   ```
   Registers hooks for **Codex**, **Claude Code**, and **Antigravity** by default (approve the Codex hook in `/hooks`). **Gemini CLI** and **Cursor** can be enabled separately. See [Automatic Memory & Hook Setup](docs/automatic-memory.md).
3. **Extended MCP Clients** — Also supports **VS Code Copilot**, **Windsurf**, and **OpenCode** via `scripts/Install-MemoryClients.ps1`.
4. **Monitor Receipts & Device Sync** — Open **Settings → Memory & Sync** or run `release\WhidMemoryHub.exe` to inspect per-client delivery receipts (`snapshot` / `delta` / `{}`), review pending suggestions, or sync preferences across machines via your own private folder.

### MCP Tools Available to Agents

Pass the same workspace `cwd` to all four tools:

| Need | MCP Tool | Returns |
| --- | --- | --- |
| Pick up current workspace | `get_current_focus` | Personal preferences, matched project rules, open todos, and recent handoffs |
| Browse earlier agent work | `list_task_catalog` | Project index of up to 50 session reports by default, filterable by agent |
| Find past discussions | `search_memory` | Ranked excerpts and session IDs for one or more keywords |
| Verify exact quotes | `get_session_transcript` | Recent turns and local source path if available |

<details>
<summary><b>Preview Memory & Sync Hub (Client Activity & Delivery Receipts)</b></summary>
<br/>
<p align="center">
  <img src="docs/memory-hub-en.png" width="92%" alt="Memory & Sync Hub showing per-client delivery status, check times, last delivery, and fingerprint" />
</p>
</details>

<details>
<summary><b>Client Auto-Discovery & Custom Path Overrides</b></summary>
<br/>

For standard installations, **Claude Code, Codex, Antigravity, and Cage are auto-discovered** with zero manual path setup. Override with environment variables only if you moved a data folder:

| Client | Auto-Discovered Locations | Optional Custom Override |
| --- | --- | --- |
| **Claude Code** | `~/.claude/projects`, `%APPDATA%\Claude\projects`, `%LOCALAPPDATA%\Claude\projects`; CLI in `~/.local/bin`, `%APPDATA%\npm`, or `PATH` | `CLAUDE_CONFIG_DIR` |
| **Codex** | `~/.codex` (`sessions`, `archived_sessions`, `session_index.jsonl`), `%APPDATA%\codex`, `%LOCALAPPDATA%\codex` | `CODEX_HOME` |
| **Antigravity** | `~/.gemini/antigravity/brain`, `%APPDATA%\antigravity\brain`, `%LOCALAPPDATA%\antigravity\brain`; app in `%LOCALAPPDATA%\Programs\antigravity`, `Program Files\Antigravity`, or `PATH` | `ANTIGRAVITY_HOME` |
| **Cage (optional VM)** | `~/.claude-cage` (`environment-storage.json`); app/SSH in `PATH`, `%LOCALAPPDATA%\Programs\Cage`, `Program Files\Cage`, or Windows `OpenSSH` | `CAGE_HOME`, `CAGE_DATA_DIR`, `CLAUDE_CAGE_CONFIG` |
| **Gemini CLI / Cursor / Copilot / Windsurf / OpenCode** | Standard user-profile config paths via `scripts/Install-MemoryHooks.ps1` and `scripts/Install-MemoryClients.ps1` | — |

</details>

Deep-dive docs: [Memory Hub & Device Sync](docs/memory-hub.md) · [Memory Architecture & Protocols](docs/memory-architecture.md) · [Automatic Memory Hooks](docs/automatic-memory.md)

---

## Optional AI Summarization (Gemini or OpenAI-Compatible)

Automatic topic clustering, AI summaries, and AI mind-map expansion are **completely optional**—local search, handoffs, task maps, and cross-agent sync work **with zero API key**.

Settings load in order from: Windows environment variables → `%LOCALAPPDATA%\WhatHaveIDone\.env` (recommended) → `.env` next to `WhatHaveIDone.exe`. Restart the app after editing `.env`.

| Variable | Alias | Default | Purpose |
| --- | --- | --- | --- |
| `GEMINI_API_KEY` | — | — | Enables Google Gemini (`gemini-4-hydrogen` → `gemini-4-neon` → `gemini-3.5-flash-lite`) |
| `OPENAI_API_KEY` | `LLM_API_KEY` | — | API key for any OpenAI-compatible provider (optional for `localhost` / `127.0.0.1`) |
| `OPENAI_BASE_URL` | `LLM_BASE_URL` | `https://api.openai.com/v1` | Base URL (`/chat/completions` appended automatically if omitted) |
| `OPENAI_MODEL` | `LLM_MODEL` | `gpt-4o-mini` | Primary model for manual sync, dreaming, and mind-map generation |
| `OPENAI_BACKGROUND_MODEL` | `LLM_BACKGROUND_MODEL` | `OPENAI_MODEL` | Optional cheaper/faster model for automatic background sync and preference distillation |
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

> Background processing redacts common secrets and respects daily token & monthly budget caps. For sensitive workspaces, disable background sync and use manual preview.

---

## Architecture & License

Built with **WPF** and **.NET 10** with **zero third-party NuGet runtime dependencies**.

| Directory | Responsibility |
| --- | --- |
| [UI](UI/) · [Assets](Assets/) | Floating sidebar, direction workbench, Memory Hub, themes, motion & icons |
| [Core](Core/) · [Services](Services/) | Topic threads, task & mind maps, session scanning, client launcher & LLM providers |
| [Memory](Memory/) · [Mcp](Mcp/) · [Sync](Sync/) | Local `MemoryV5` store, handoff projection, incremental delivery, MCP server, hooks, budgets & device exchange |
| [Directions](Directions/) · [Dreaming](Dreaming/) · [Evidence](Evidence/) · [Context](Context/) | Project scoping, preference distillation, rule evolution, evidence index & prompt redaction |
| [scripts](scripts/) · [docs](docs/) | Hook/client installers & documentation |

Released under the [MIT License](LICENSE). Client icons are sourced from [Lobe Icons](https://github.com/lobehub/lobe-icons) solely to identify compatible tools; see [Assets/Clients/NOTICE.txt](Assets/Clients/NOTICE.txt).
