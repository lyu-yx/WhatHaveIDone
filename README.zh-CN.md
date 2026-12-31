<div align="center">

<img src="docs/icon.png" width="76" height="76" alt="WhatHaveIDone 图标" />

# WhatHaveIDone

**把 AI 记忆掌握在自己手里——换账号、换编程助手，进展、偏好和下一步依然完整接过来。**

WhatHaveIDone 在 Windows 本机沉淀 Claude Code、Codex 和 Antigravity 的会话记录与长期记忆，<br/>
不依赖单一云端账号，彻底避免封号或切换工具后记忆丢失；通过桌面侧边栏统一梳理，并借由 MCP 或钩子把相关上下文交接给下一个助手。

[English](README.md) · **简体中文**

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10%20WPF-512BD4)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6)](#快速开始)
[![MCP](https://img.shields.io/badge/Protocol-MCP%20%2B%20Hooks-10B981)](#接入客户端)

[快速开始](#快速开始) · [操作演示](#操作演示) · [可选模型配置](#可选自动整理支持-gemini-或-openai-兼容接口) · [接入客户端](#接入客户端) · [开发与目录](#开发与目录)

</div>

## 操作演示

假设你先让 **Claude Code** 为照片库建立位置索引，接着让 **Codex** 跑完离线测试。在把任务交给下一位助手前，有一点最关键：**18 项离线测试已通过，但中英文混合检索仍待验证。**

<p align="center">
  <img src="docs/demo-sync.gif" width="88%" alt="跨助手记忆流转动画演示：在 Claude Code 沉淀偏好与方案，切到 Codex 自动命中本地记忆" />
</p>

<p align="center">
  <img src="docs/handoff.png" width="47%" alt="任务接力页展示最近报告与待核实结果" />
  <img src="docs/task-map.png" width="47%" alt="单任务导图按顺序配对展示 Claude Code 与 Codex 的指令和回复" />
</p>

1. **先看接力。** 在「记忆 → 任务接力」里，每个任务最多展示三个会话的最近结论。助手说“通过”时，先看来源和时间。重要结果可以回到原会话核实。
2. **再看过程。** 点标题打开这一个任务的导图。每条指令都连着对应助手的回复，正在处理的指令显示“等待回复”。点「切换任务」可搜索其他任务。无法唯一归组的会话单独展示，手动编辑自动图会另存一份。
3. **换助手继续。** 在接好钩子的客户端打开同一工作目录，试着说“继续验证中英文混合检索”。匹配到唯一项目后，助手可获得最近的交接记录。要找更早的决定，可以先查任务目录，再按会话编号回看。

## 哪些上下文会跟着你跨助手流转？

| 上下文类型 | 示例与作用域 |
| --- | --- |
| **个人偏好** | 例如「技术说明先给可运行示例」，可跨项目生效；你当前的新指令始终优先。 |
| **项目知识** | 例如「使用 SQLite 建索引」，严格按工作目录匹配；目录归属不唯一时不输出项目正文。 |
| **进行中进展** | 进展结论、下一步、优先待办以及当前项目最近最多五个会话的交接报告，独立于长期偏好按需更新。 |
| **原始证据** | 按需搜索或回跳原会话查看细节；自动交接不塞入整段历史对话原文。 |

**把知识拖到该用它的项目。** 在「记忆 → 项目知识」展开一个项目，直接拖动整条规则。靠近目标项目时卡片会吸附高亮，松开即可移入。拖到边缘滚动，按 Esc 取消。拖到底部可删除或改成个人偏好。操作后可撤销一次。原始会话和配置文件保持不变。

<details>
<summary>查看项目背景、规则依据和拖动效果</summary>

<p align="center">
  <img src="docs/project-knowledge.png" width="45%" alt="项目目标、验收条件、进展和对应规则的会话依据" />
  <img src="docs/move-rule.png" width="45%" alt="规则吸附到移动相册，松开后完成移动" />
</p>

</details>

当前项目的本地推断无需逐条审核。模型根据验收、纠正、发布等线索在活动暂停后检查新增要求，普通工作则在空闲时处理。只有来自不同项目的证据才能支持自动提炼个人偏好。其他设备提出的共享建议仍需核对。

**一句“继续”背后发生了什么？** 首次交接提供当前项目的精简快照。之后，每次支持的客户端事件只检查本地变化。任务进展和长期规则分别计算版本，未变化时不追加记忆正文。钩子没有运行、上下文被压缩或需要查证时，助手仍可主动调用 MCP。

| 需要什么 | 助手可以调用 | 返回内容 |
| --- | --- | --- |
| 从当前目录接手 | `get_current_focus` | 个人偏好、匹配的项目知识、待办和最近交接 |
| 找到更早的工作 | `list_task_catalog` | 按最近进展列出会话，可按助手筛选，默认最多 50 条 |
| 记得几个关键词 | `search_memory` | 按命中情况排序的片段、来源和会话编号 |
| 核对具体说法 | `get_session_transcript` | 指定会话的最近问答和可用的本机文件路径 |

四个查询都可以带上相同的 `cwd`。原始文件可能包含未脱敏内容，只在确实需要并有权访问时打开。

**先复用，再补充。** 优先取人工确认的结论和已有摘要，再从当前轮回复本地提取。任务导图、交接查询和变化检查无需模型密钥。如果结论与最新回复的证据编号一致，主线整理就跳过该会话。还没收到回复时先等待。没有新内容时，手动同步也不会重算历史。偏好提炼和翻译按各自的触发条件运行。

### 桌面侧边栏交互与深浅主题

从话题「下一步」点 `＋` 加入优先待办，勾选完成时原话题同步更新；在「记忆」页查看个人偏好和项目知识，在「会话」页按关键词检索可直接定位原对话。

<p align="center">
  <img src="docs/demo-sidebar.gif" width="444" alt="在照片库项目中勾选混合检索任务，再切换到记忆和会话页搜索记录" />
</p>

<details>
<summary>展开查看深浅色毛玻璃浮窗实机对比</summary>

<img src="docs/ui-showcase.png" width="100%" alt="左侧浅色浮窗列出照片库的搜索进展和待办，右侧深色浮窗按用途列出不同助手记录的个人偏好" />

</details>

## 快速开始

### 从源码构建

在 Windows 上安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，然后在 PowerShell 中运行以下命令。

```powershell
git clone https://github.com/lyu-yx/WhatHaveIDone.git
cd WhatHaveIDone
.\build.ps1
.\release\WhatHaveIDone.exe
```

### 下载便携包（推荐）

前往 [GitHub Releases](https://github.com/lyu-yx/WhatHaveIDone/releases/latest) 下载 `WhatHaveIDone-Windows-latest.zip`，完整解压到固定位置，保留所有配套文件。

1. 确保 Windows 已安装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)。
2. 运行 `WhatHaveIDone.exe`。按 <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>D</kbd> 唤出或收起浮窗，拖动标题栏到屏幕左右边缘即可停靠。

**无需 API Key 即可立即体验：** 打开「会话」，输入项目名或一句对话里的关键词即可检索记录、查看任务导图、手动管理待办并回跳原助手。

## 可选自动整理（支持 Gemini 或 OpenAI 兼容接口）

自动聚类话题、生成中文摘要与 AI 展开导图均为**可选能力**；本机会话检索、任务交接、任务导图与跨助手偏好同步**无需任何 API Key** 即可完整使用。

配置读取优先级（修改 `.env` 后重启程序生效）：
1. Windows 用户 / 进程环境变量
2. `%LOCALAPPDATA%\WhatHaveIDone\.env`（推荐）
3. `WhatHaveIDone.exe` 同目录 `.env`

### 环境变量说明

| 变量名 | 别名 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `GEMINI_API_KEY` | — | — | 启用 Google Gemini（自动降级：`gemini-4-hydrogen` → `gemini-4-neon` → `gemini-3.5-flash-lite`） |
| `OPENAI_API_KEY` | `LLM_API_KEY` | — | OpenAI 兼容接口密钥（`localhost` / `127.0.0.1` 本地模型可留空） |
| `OPENAI_BASE_URL` | `LLM_BASE_URL` | `https://api.openai.com/v1` | 接口地址，未带 `/chat/completions` 时会自动补全 |
| `OPENAI_MODEL` | `LLM_MODEL` | `gpt-4o-mini` | 手动同步、整理与导图发散使用的主模型 |
| `OPENAI_BACKGROUND_MODEL` | `LLM_BACKGROUND_MODEL` | `OPENAI_MODEL` | 可选，为自动后台同步和偏好提炼指定更经济 / 更快的模型 |
| `LLM_PROVIDER` | — | `auto` | 同时配置了 Gemini 和 OpenAI 时，可填 `openai` 或 `gemini` 强制指定通道（`auto` 默认优先 Gemini，否则走 OpenAI 兼容） |

### 方案 A：Google Gemini

```env
GEMINI_API_KEY=你的密钥
```

### 方案 B：OpenAI 兼容接口（阿里云百炼 / MaaS、DeepSeek、OpenAI、OpenRouter、硅基流动等）

```env
LLM_PROVIDER=openai
OPENAI_BASE_URL=https://dashscope.aliyuncs.com/compatible-mode/v1
OPENAI_API_KEY=你的密钥
OPENAI_MODEL=qwen-plus
# 可选：为后台同步与偏好提炼指定更经济的模型
OPENAI_BACKGROUND_MODEL=qwen-turbo
```

> 支持任意标准 `/v1` 或 `/compatible-mode/v1` Chat Completions 地址。若上游接口不支持 `response_format: { "type": "json_object" }`，程序会自动回退为普通 JSON 输出重试，并自动剥离推理模型的 `<think>...</think>` 思考段。

### 方案 C：本地模型（Ollama / LM Studio，无需 API Key）

```env
OPENAI_BASE_URL=http://localhost:11434/v1
OPENAI_MODEL=qwen2.5:7b
```

> 后台整理会将选中的会话片段发给配置的模型。程序会尝试脱敏。处理敏感项目时，可关闭后台同步，并在手动同步前预览。兼容接口的费用使用统一估算，实际计费以服务商为准。

## 接入客户端

1. **一键接入 MCP** — 在浮窗右上角打开「设置」，点「一键接入 MCP」，自动写入 **Claude Code**、**Codex** 和 **Antigravity** 配置，按客户端提示重载或重启服务。
2. **按客户端事件检查增量** — 在已构建的仓库或便携包根目录用 PowerShell 7 运行以下命令。
   ```powershell
   pwsh -NoProfile -File ./scripts/Install-MemoryHooks.ps1
   ```
   默认接入 **Codex**、**Claude Code** 和 **Antigravity**（Codex 需在 `/hooks` 中审核信任）；**Gemini CLI** 与 **Cursor** 可单独启用。详见[安装、验证和停用步骤](docs/automatic-memory.md)。
3. **更多 MCP 客户端** — 通过 `scripts/Install-MemoryClients.ps1` 扩展支持 **VS Code Copilot**、**Windsurf** 与 **OpenCode**。
4. **查看回执与设备同步** — 打开「设置 → 记忆与同步」，或直接运行 `release\WhidMemoryHub.exe`，查看各客户端最近检查与实际交付时间，审批外部/跨设备偏好建议，也可通过私有同步目录在多台设备间交换待核对偏好。

<p align="center">
  <img src="docs/demo-hub.gif" width="88%" alt="记忆与同步管理面板演示：查看状态回执、人工审批待核对偏好与配置跨设备同步" />
</p>

<details>
<summary>展开查看实机客户端活动表截图</summary>

<img src="docs/memory-hub.png" width="100%" alt="客户端活动表示例，列出每个助手的同步状态、检查时间、上次同步和指纹" />

</details>

### 客户端自动发现与路径配置

标准安装下，**Claude Code、Codex、Antigravity 与 Cage 均自动发现**，无需手动填写路径。如果你把某个客户端安装或迁移到了自定义目录，可按需设置对应的 Windows 环境变量：

| 客户端 | 默认自动扫描位置 | 可选自定义路径环境变量 |
| --- | --- | --- |
| **Claude Code** | `~/.claude/projects`、`%APPDATA%\Claude\projects`、`%LOCALAPPDATA%\Claude\projects`；CLI 自动查 `~/.local/bin`、`%APPDATA%\npm` 与 `PATH` | `CLAUDE_CONFIG_DIR` |
| **Codex** | `~/.codex`（`sessions`、`archived_sessions`、`session_index.jsonl`）、`%APPDATA%\codex`、`%LOCALAPPDATA%\codex` | `CODEX_HOME` |
| **Antigravity** | `~/.gemini/antigravity/brain`、`%APPDATA%\antigravity\brain`、`%LOCALAPPDATA%\antigravity\brain`；程序自动查 `%LOCALAPPDATA%\Programs\antigravity`、`Program Files\Antigravity` 与 `PATH` | `ANTIGRAVITY_HOME` |
| **Cage（可选虚拟机）** | 自动读 `~/.claude-cage`（及其 `environment-storage.json`）；程序与 SSH 自动查 `PATH`、`%LOCALAPPDATA%\Programs\Cage`、`Program Files\Cage` 与系统 `OpenSSH` | `CAGE_HOME`（安装目录）、`CAGE_DATA_DIR`（数据根目录）、`CLAUDE_CAGE_CONFIG`（配置目录） |
| **Gemini CLI / Cursor / Copilot / Windsurf / OpenCode** | 通过 `scripts/Install-MemoryHooks.ps1` 与 `scripts/Install-MemoryClients.ps1` 自动定位用户目录下的标准配置 | — |

> **将共享偏好同步到 Cage 虚拟机（可选）：** 在 `%LOCALAPPDATA%\WhatHaveIDone\cage-memory-target.txt` 中写入目标 Cage 虚拟机目录名，重启桥接程序后生效；仅连接已在线的本机虚拟机，详见 [docs/automatic-memory.md](docs/automatic-memory.md)。

- 将鼠标停在面板客户端名称上可比对最近上报的构建版本。握手代表连接建立，交付回执表示程序已输出内容，模型是否采纳以会话实际表现为准。
- 自动钩子每会话首次提供 `snapshot`，后续无变化静默返回 `{}`，仅变动时下发 `delta`。
- 跨设备共享需手动指定私人同步目录，收到的建议在「待核对」中确认后生效。

深入文档：[更多客户端和设备同步](docs/memory-hub.md) · [记忆架构与协议](docs/memory-architecture.md) · [自动记忆钩子说明](docs/automatic-memory.md)

## 开发与目录

应用使用 **WPF** 和 **.NET 10**，无第三方 NuGet 运行时依赖。

| 目录 | 负责的部分 |
| --- | --- |
| [UI](UI/) · [Assets](Assets/) | 浮窗、方向工作台、同步面板、主题、动效与图标 |
| [Core](Core/) · [Services](Services/) | 话题、任务与思维导图、数据模型、会话扫描、跳转与模型调用 |
| [Memory](Memory/) · [Mcp](Mcp/) · [Sync](Sync/) | 本地 `MemoryV5` 记忆库、交接投影、增量读取、MCP 服务、钩子、预算与设备交换 |
| [Directions](Directions/) · [Dreaming](Dreaming/) · [Evidence](Evidence/) · [Context](Context/) | 项目归属、偏好提炼、证据索引与上下文脱敏 |
| [scripts](scripts/) · [docs](docs/) | 客户端与钩子接入脚本、使用与架构文档 |

## 许可与致谢

本项目采用 [MIT License](LICENSE) 开源。

客户端图标来自 [Lobe Icons](https://github.com/lobehub/lobe-icons)，仅用于标识兼容工具。品牌归各自权利人所有。见[素材来源与许可](Assets/Clients/NOTICE.txt)。
