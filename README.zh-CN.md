<div align="center">

<img src="docs/icon.png" width="76" height="76" alt="WhatHaveIDone 图标" />

# WhatHaveIDone

**跨 AI 编程助手的本地记忆中台——在 Claude Code 做完的事，直接自动下发给 Antigravity、Codex、Cursor 无缝接力。**

把个人偏好、项目规则与任务进展统一沉淀在自己电脑本地，不绑死单一云端账号。<br/>
支持**自动总结、拖拽调整、删除撤销、自动出入（MCP + Hook）**，核心能力**无需 API Key** 即可开箱使用。

[English](README.md) · **简体中文**

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10%20WPF-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6)](#快速开始)
[![MCP](https://img.shields.io/badge/Protocol-MCP%20%2B%20Hooks-10B981)](#接入客户端)

[核心特色](#核心特色) · [记忆可控管理](#完全可控的本地记忆管理) · [快速开始](#快速开始) · [接入客户端](#接入客户端) · [可选模型配置](#可选自动整理支持-gemini-或-openai-兼容接口)

</div>

<p align="center">
  <img src="docs/demo-sync-zh.gif" width="96%" alt="跨助手本地记忆中台动画：在 Claude Code 完成工作，中台自动拆解为个人偏好、项目知识与任务接力，并通过 Hook 和 MCP 自动下发给 Antigravity 和 Codex" />
</p>

## 核心特色

平时同时用 **Claude Code、Codex、Antigravity、Cursor**，或者换号、开新窗口接着干活，最痛的就是反复交代代码风格、技术方案和上次做到哪一步。WhatHaveIDone 是运行在 Windows 本机的**统一记忆与任务接力层**：

| 核心优势 | 具体帮你解决什么问题 |
| --- | --- |
| **自动出入（Hook + MCP）** | 里程碑、纠错或空闲后**自动沉淀**记忆；切到其他助手时，首轮通过 Hook 自动注入精简 `snapshot`，后续仅在变更时发 `delta`，无变化静默返回 `{}`，不浪费上下文。 |
| **自动总结 & 版本演化** | 自动把零散跨助手对话提炼为**个人偏好、项目知识、任务接力**三层结构。自动修订在本机保留最近 **10 个历史版本**，随时一键回滚。 |
| **记忆完全可控：调整 / 升级 / 删除 / 撤销** | 拒绝“黑盒记忆”：支持在浮窗里**磁吸拖拽**把规则移到正确项目、拖到底部**升级为个人全局偏好**或**一键删除**，操作后支持**撤销**，且永远不改动原始会话文件。 |
| **严格目录隔离 & 证据溯源** | 个人偏好跨项目跟随，项目知识严格按工作目录（`cwd`）隔离，杜绝串项目污染；每条规则和接力结论都带会话来源，可随时点开核对原对话。 |
| **本地优先 & 零 API Key 可用** | 本机会话检索、任务接力、单任务导图与跨助手同步**完全无需 API Key**；所有数据存在本机，彻底告别封号、换号或换工具导致的记忆清零。 |
| **桌面悬浮侧边栏 & 一键回跳** | 原生 WPF 浮窗，支持双屏自动明暗配色；可把下一步钉成优先待办、按关键词搜所有客户端历史对话，点卡片直接跳回原助手继续。 |

## 完全可控的本地记忆管理

云端黑盒记忆往往越用越乱、删不干净、还会串项目。WhatHaveIDone 把记忆的**沉淀、整理、调整、删除、下发**全流程透明化，让你随时掌控：

<p align="center">
  <img src="docs/demo-memory-zh.gif" width="96%" alt="可控的本地记忆管理系统动画：自动总结并留存依据、磁吸拖拽调整所属项目、一键删除并支持撤销、自动增量出入各助手" />
</p>

- **自动总结与演化回滚**：先复用人工确认结论与已有摘要，再从本机对话提取交付、决定、纠错与待核实项；规则更新自动保留最近 **10 个旧版本**，可在浮窗随时恢复上一版。
- **拖拽调整归属与删除撤销**：在「记忆 → 项目知识」直接拖动整条规则到目标项目卡片（靠近自动吸附高亮），拖到底部即可**删除**或**升级为个人偏好**；误删可一键**撤销**，原聊天记录完好无损。
- **指纹级增量自动出入**：`personal`（个人偏好）、`project`（项目知识）与 `working`（任务进展）分别计算指纹。无变化时不重复注入；遇到上下文压缩或未装钩子的客户端，助手可随时通过 MCP 主动拉取。

| 记忆分层 | 作用域与流转规则 |
| --- | --- |
| **个人偏好** | 如「回复先给结论再展开」——跨项目生效，你当前的新指令始终优先；自动提炼需来自不同项目的跨项目证据。 |
| **项目知识** | 如「使用 SQLite FTS5 + WAL 建索引」——严格按工作目录（`cwd`）匹配；归属不唯一时不输出项目正文。 |
| **任务接力与进展** | 最近会话的结论、下一步、优先待办与待核实项——独立于长期偏好按需刷新。 |
| **可溯源原始证据** | 按需检索或回跳原对话核对细节；自动下发绝不往提示词里硬塞整段历史原文。 |

## 实机界面预览

### 任务接力与单任务导图

在「记忆 → 任务接力」查看每个任务最近会话的结论与待核实项；点击任务标题打开**单任务导图**，按时间顺序把你的指令与 Claude Code、Codex、Antigravity 的回复一一配对。

<p align="center">
  <img src="docs/handoff.png" width="48%" alt="任务接力页展示最近报告与待核实结果" />
  <img src="docs/task-map.png" width="48%" alt="单任务导图按顺序配对展示 Claude Code 与 Codex 的指令和回复" />
</p>

### 桌面侧边栏与自适应主题

从「下一步」点 `＋` 加入优先待办，勾选完成自动同步回原话题；在「记忆」页管理规则，在「会话」页按关键词跨工具检索并一键跳回原对话。

<p align="center">
  <img src="docs/demo-sidebar.gif" width="444" alt="原生 WPF 侧边栏实机演示：勾选待办、查看记忆并检索跨助手历史会话" />
</p>

<details>
<summary>展开查看实机深浅色毛玻璃浮窗、项目知识与磁吸拖动截图</summary>

<p align="center">
  <img src="docs/ui-showcase.png" width="100%" alt="左侧浅色浮窗列出照片库搜索进展和待办，右侧深色浮窗展示不同助手沉淀的个人偏好" />
</p>

<p align="center">
  <img src="docs/project-knowledge.png" width="48%" alt="项目目标、验收条件、进展与规则对应的会话依据" />
  <img src="docs/move-rule.png" width="48%" alt="拖动规则吸附到目标项目卡片，松开即完成迁移" />
</p>

</details>

## 快速开始

### 方式一：下载便携包（推荐）

前往 [GitHub Releases](https://github.com/lyu-yx/WhatHaveIDone/releases/latest) 下载 `WhatHaveIDone-Windows-latest.zip`，完整解压到固定文件夹。

1. 确保 Windows 已安装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)。
2. 运行 `WhatHaveIDone.exe`。按 <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>D</kbd> 呼出或收起浮窗，拖动标题栏贴边即可停靠。

> **无需 API Key 即可立即体验：** 打开「会话」，输入项目名或关键词即可检索历史对话、查看任务导图、管理待办并一键回跳原助手。

### 方式二：从源码构建

安装 Windows [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，在 PowerShell 中运行：

```powershell
git clone https://github.com/lyu-yx/WhatHaveIDone.git
cd WhatHaveIDone
.\build.ps1
.\release\WhatHaveIDone.exe
```

## 接入客户端

1. **一键接入 MCP** — 打开浮窗右上角「设置 → 一键接入 MCP」，自动为 **Claude Code**、**Codex**、**Antigravity** 写入本地 MCP 配置，按提示重启客户端即可。
2. **安装自动记忆钩子（Hook）** — 在仓库或便携包根目录用 PowerShell 7 运行：
   ```powershell
   pwsh -NoProfile -File ./scripts/Install-MemoryHooks.ps1
   ```
   默认接入 **Codex**、**Claude Code** 和 **Antigravity**（Codex 需在 `/hooks` 中批准信任）；**Gemini CLI** 与 **Cursor** 可单独启用。详见[自动记忆钩子说明](docs/automatic-memory.md)。
3. **更多 MCP 客户端** — 通过 `scripts/Install-MemoryClients.ps1` 支持 **VS Code Copilot**、**Windsurf** 与 **OpenCode**。
4. **查看同步回执与跨设备交换** — 打开「设置 → 记忆与同步」或运行 `release\WhidMemoryHub.exe`，实时查看各客户端最近同步状态（`snapshot` / `delta` / `{}`），审核外部建议，或通过私人同步目录在多台电脑间交换偏好。

### 助手可调用的 MCP 工具

四个接口均传入相同的工作目录 `cwd`：

| 想解决什么 | MCP 工具 | 返回内容 |
| --- | --- | --- |
| 从当前目录接手 | `get_current_focus` | 个人偏好、匹配的项目知识、待办与最近交接 |
| 查看更早的跨助手工作 | `list_task_catalog` | 按最近进展列出会话索引（默认最多 50 条，可按助手筛选） |
| 按关键词找历史讨论 | `search_memory` | 按命中度排序的片段、来源与会话编号 |
| 核对原对话具体说法 | `get_session_transcript` | 指定会话的最近问答与可用本机路径 |

<details>
<summary>展开查看实机「记忆与同步」客户端活动表截图</summary>

<img src="docs/memory-hub.png" width="100%" alt="客户端活动表示例，展示每个助手的同步状态、检查时间、上次同步与指纹" />

</details>

### 客户端自动发现与自定义路径

标准安装下，**Claude Code、Codex、Antigravity 与 Cage 均自动发现**，无需手动填路径。若数据目录迁移过，可按需配置对应环境变量：

| 客户端 | 默认自动扫描位置 | 可选自定义环境变量 |
| --- | --- | --- |
| **Claude Code** | `~/.claude/projects`、`%APPDATA%\Claude\projects`、`%LOCALAPPDATA%\Claude\projects`；CLI 自动查 `~/.local/bin`、`%APPDATA%\npm` 与 `PATH` | `CLAUDE_CONFIG_DIR` |
| **Codex** | `~/.codex`（`sessions`、`archived_sessions`、`session_index.jsonl`）、`%APPDATA%\codex`、`%LOCALAPPDATA%\codex` | `CODEX_HOME` |
| **Antigravity** | `~/.gemini/antigravity/brain`、`%APPDATA%\antigravity\brain`、`%LOCALAPPDATA%\antigravity\brain`；程序查 `%LOCALAPPDATA%\Programs\antigravity`、`Program Files\Antigravity` 与 `PATH` | `ANTIGRAVITY_HOME` |
| **Cage（可选虚拟机）** | `~/.claude-cage`（`environment-storage.json`）；程序与 SSH 查 `PATH`、`%LOCALAPPDATA%\Programs\Cage`、`Program Files\Cage` 与系统 `OpenSSH` | `CAGE_HOME`、`CAGE_DATA_DIR`、`CLAUDE_CAGE_CONFIG` |
| **Gemini CLI / Cursor / Copilot / Windsurf / OpenCode** | 通过 `scripts/Install-MemoryHooks.ps1` 与 `scripts/Install-MemoryClients.ps1` 自动定位标准配置路径 | — |

深入文档：[更多客户端与设备同步](docs/memory-hub.md) · [记忆架构与协议](docs/memory-architecture.md) · [自动记忆钩子说明](docs/automatic-memory.md)

## 可选自动整理（支持 Gemini 或 OpenAI 兼容接口）

自动话题聚类、中文摘要与 AI 导图发散均为**可选能力**；本机会话检索、任务接力、任务导图与跨助手偏好同步**无需任何 API Key** 即可完整使用。

配置读取顺序（编辑 `.env` 后重启生效）：
1. Windows 用户 / 进程环境变量
2. `%LOCALAPPDATA%\WhatHaveIDone\.env`（推荐）
3. `WhatHaveIDone.exe` 同目录 `.env`

| 变量名 | 别名 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `GEMINI_API_KEY` | — | — | 启用 Google Gemini（自动降级：`gemini-4-hydrogen` → `gemini-4-neon` → `gemini-3.5-flash-lite`） |
| `OPENAI_API_KEY` | `LLM_API_KEY` | — | OpenAI 兼容接口密钥（`localhost` / `127.0.0.1` 本地模型可留空） |
| `OPENAI_BASE_URL` | `LLM_BASE_URL` | `https://api.openai.com/v1` | 接口地址，未带 `/chat/completions` 时自动补全 |
| `OPENAI_MODEL` | `LLM_MODEL` | `gpt-4o-mini` | 手动同步、整理与导图发散使用的主模型 |
| `OPENAI_BACKGROUND_MODEL` | `LLM_BACKGROUND_MODEL` | `OPENAI_MODEL` | 可选，为自动后台同步和偏好提炼指定更经济 / 更快的模型 |
| `LLM_PROVIDER` | — | `auto` | 同时配置 Gemini 与 OpenAI 时，可填 `openai` 或 `gemini` 强制指定通道 |

```env
# 方案 A：Google Gemini
GEMINI_API_KEY=你的密钥

# 方案 B：OpenAI 兼容接口（阿里云百炼 / DeepSeek / OpenAI / OpenRouter 等）
LLM_PROVIDER=openai
OPENAI_BASE_URL=https://dashscope.aliyuncs.com/compatible-mode/v1
OPENAI_API_KEY=你的密钥
OPENAI_MODEL=qwen-plus
OPENAI_BACKGROUND_MODEL=qwen-turbo

# 方案 C：本地模型（Ollama / LM Studio，无需 API Key）
OPENAI_BASE_URL=http://localhost:11434/v1
OPENAI_MODEL=qwen2.5:7b
```

> 后台整理会对常见密钥脱敏，并受每日预估额度与月度预算限制。处理敏感项目时可关闭后台同步，并在手动同步前预览。

## 开发与目录

基于 **WPF** 与 **.NET 10** 构建，**零第三方 NuGet 运行时依赖**。

| 目录 | 负责的部分 |
| --- | --- |
| [UI](UI/) · [Assets](Assets/) | 浮窗、方向工作台、同步面板、主题、动效与图标 |
| [Core](Core/) · [Services](Services/) | 话题、任务与思维导图、数据模型、会话扫描、跳转与模型调用 |
| [Memory](Memory/) · [Mcp](Mcp/) · [Sync](Sync/) | 本地 `MemoryV5` 记忆库、交接投影、增量读取、MCP 服务、钩子、预算与设备交换 |
| [Directions](Directions/) · [Dreaming](Dreaming/) · [Evidence](Evidence/) · [Context](Context/) | 项目归属、偏好提炼、规则演化、证据索引与上下文脱敏 |
| [scripts](scripts/) · [docs](docs/) | 客户端与钩子接入脚本、使用与架构文档 |

## 许可与致谢

本项目采用 [MIT License](LICENSE) 开源。

客户端图标来自 [Lobe Icons](https://github.com/lobehub/lobe-icons)，仅用于标识兼容工具。品牌归各自权利人所有。见[素材来源与许可](Assets/Clients/NOTICE.txt)。
