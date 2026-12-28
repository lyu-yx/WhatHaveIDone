<div align="center">

<img src="docs/icon.png" alt="WhatHaveIDone Logo" width="88" height="88" />

# WhatHaveIDone

**Windows 桌面端多 Agent 长期工作记忆悬浮窗 & 跨客户端记忆中枢**

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D4?style=flat-square&logo=windows)](https://www.microsoft.com/windows)
[![Runtime](https://img.shields.io/badge/.NET-10.0%20WPF-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![Version](https://img.shields.io/badge/Version-v4.0.0--rc.6-0D9488?style=flat-square)](#)
[![Dependencies](https://img.shields.io/badge/NuGet%20Dependencies-0-15803D?style=flat-square)](#)
[![Tests](https://img.shields.io/badge/Offline%20Checks-397%20Passed-0F766E?style=flat-square)](#升级与离线回归验证)

把分散在 **Claude Code**（本机 + Cage 虚拟机）、**Codex**、**Antigravity**、**Gemini CLI**、**Cursor** 等多窗口的会话与偏好，<br/>
自动沉淀为清晰、可勾选、可跨端增量同步的长期工作记忆。

[记忆与同步面板](docs/memory-hub.md) · [跨客户端记忆架构](docs/memory-architecture.md) · [自动记忆钩子安装与停用](docs/automatic-memory.md)

<br/>

<img src="docs/ui-showcase.png" alt="WhatHaveIDone Dark & Light Glass Showcase" width="100%" />

</div>

---

## 核心特性

| 模块 | 能力说明 |
| :--- | :--- |
| **多 Agent 开箱自动发现与精准跳转** | 无需手动填路径，自动监听本机 **Claude Code**、**Claude · Cage**（支持在线 SSH 双向同步与关机离线 `qcow2/ext4` 直读）、**Codex**（实时会话 + 历史索引 + `codex://threads/` 深度链接，自动过滤 Guardian review 内部会话）与 **Antigravity**；点击卡片可 **一键激活** 对应项目窗口或终端目录。 |
| **MemoryV5 长期演进与项目分组** | 独立的 `MemoryV5` 存储（旧格式 v3/v4 首次启动自动导入，保留原目录快照）；支持单会话多话题拆分、显式语义合并、未分配会话冷却重试，以及 60 天分层抽样与跨周未完成事项保护。 |
| **L4–L1 分层记忆与偏好 Dreaming** | 支持从跨 Agent 历史会话提炼稳定个人偏好（如依赖审批、接口兼容、测试先行等长期规则），配合受控整理工作台与月度预算护栏（默认 \$8/月，后台上限 75%，导图与外部应用另计）。 |
| **五端每轮增量自动记忆钩子** | 原生适配 **Codex / Claude Code / Antigravity / Gemini CLI / Cursor**，通过零模型调用指纹比对实现「首轮完整快照、未变静默（0 注入）、变更仅推送 `delta` 增量」。 |
| **记忆与同步面板 (`WhidMemoryHub`)** | 独立管理面板（也可从主窗体设置一键打开），集中查看 10 类客户端活动回执、审批同名偏好冲突与外部建议、配置 **私人同步目录跨设备交换** 及 **Cage 双向回传**。 |
| **零依赖本地 MCP 与断线自愈桥接** | 内置标准 `stdio` MCP Server（`WhatHaveIDone.exe --mcp`）与守护桥接程序（`WhidMcpBridge.exe`），支持 **Claude Code / Codex / Antigravity / Copilot / Windsurf / OpenCode** 接入，读写记忆并双向勾选待办。 |
| **由你主导的待办与四分类莫兰迪玻璃** | 首页「优先待办」由你维护（支持手动添加、话题联动勾选、合并改写与历史恢复，自动同步不再塞入建议）；支持 **日常工作 / 前沿探索 / 工程开发 / 个人生活** 四分类、**10%–100%** Acrylic 通透度、深浅自适应、多屏磁吸贴边与内置贝塞尔思维导图。 |

---

## 记忆与同步管理面板（Memory Hub）

在桌面浮窗右上角「设置」中点击 **「记忆与同步」**，或直接运行 **`WhidMemoryHub.exe`**，即可打开全新的跨客户端记忆管理面板：

<div align="center">
  <img src="docs/memory-hub.png" alt="WhatHaveIDone Memory Hub Preview" width="88%" />
</div>

<br/>

- **客户端活动回执**：每 4 秒刷新一次本机各客户端（`codex`、`claude`、`antigravity`、`gemini`、`cursor`、`copilot`、`windsurf`、`opencode`、`cage`、`mcp`）的检查时间、上次输出时间与记忆指纹版本，不记录提示词或会话正文。
- **待核对审批中心**：同名偏好冲突并排展示、跨设备偏好建议、Cage 主动回传（`whid-share.json`）及历史索引提炼的技术决策，全部需人工确认后才生效，受保护或并发修改项不会被静默覆盖。
- **私人目录跨设备同步 & Cage 双向交换**：在两台设备指向同一受信任私人同步目录即可每分钟交换本机主动共享的个人偏好（原生规则、项目正文与聊天不导出）；支持一键同步本机在线 Cage 虚拟机。详见 [记忆与同步面板说明](docs/memory-hub.md)。

---

## 工作原理与省 Token 机制

<div align="center">
  <img src="docs/architecture.png" alt="WhatHaveIDone Architecture & Token Saving Pipeline" width="100%" />
</div>

<br/>

- **本地增量解析（0 Token 预处理）**：通过 `FileSystemWatcher` 与字节偏移增量读取各 Agent 的本地 `.jsonl` 会话文件；发送前自动剔除代码块、工具调用日志、报错堆栈与过渡旁白，并对密钥与长链接脱敏。
- **逐会话游标与指纹（未变不重发）**：每个会话维护已同步消息数、时间戳与内容指纹；未变化旧会话后续消耗 **0 Token**，有更新的会话也仅提取新增轮次。
- **首尾高价值摘要 + 结构化补丁**：仅抽取「首条原始诉求 + 最新进展 + 最终结论」，配合 **结构化 JSON 增量补丁（Patch）** 演进记忆图谱，实测可节省 **85%–92%** 的 Token 消耗。
- **每轮钩子 0 模型开销**：客户端钩子直接比对本地 `MemoryV5` 存储代次与排除记录，无变更时返回空对象 `{}`，不启动 MCP 也不调用 Gemini。

---

## 快速部署（2 分钟上手）

### 方式一：下载便携版直接运行（推荐）

1. 完整解压发布包（需要 Windows x64 与 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)）。
2. 配置 `GEMINI_API_KEY`（任选其一即可）：
   - **用户环境变量**（推荐）：
     ```powershell
     [Environment]::SetEnvironmentVariable("GEMINI_API_KEY", "你的_API_KEY", "User")
     ```
   - **同目录 `.env` 文件**：在 `WhatHaveIDone.exe` 同级目录新建 `.env`，写入：
     ```env
     GEMINI_API_KEY=你的_API_KEY
     ```
   > 密钥严格通过 HTTP 请求头 `x-goog-api-key` 传输，绝不拼接在 URL 中，也不会输出到任何日志。
3. 双击运行 **`WhatHaveIDone.exe`**，程序会自动扫描本机已安装的 Coding Agent 并开始同步。

### 方式二：从源码一键编译

**环境要求**：Windows 10 / 11 + [.NET 10 SDK](https://dotnet.microsoft.com/download)（零第三方 NuGet 依赖，可纯离线秒编）。

```powershell
git clone https://github.com/lyu-yx/WhatHaveIDone.git
cd WhatHaveIDone
.\build.ps1
```

编译完成后，可执行文件（`WhatHaveIDone.exe`、`WhidMcpBridge.exe`、`WhidMemoryHub.exe`）位于专用暂存目录 `release-stage-v4.0.0-rc.6\`。

---

## 跨客户端自动记忆接入（MCP + 增量钩子）

WhatHaveIDone 提供 **MCP 主动查询/回写** 与 **每轮自动增量钩子** 两种互补通道，均 100% 本地运行、不开端口、零外部依赖：

### 1. 一键接入本地 MCP 服务
- 在浮窗右上角「设置」中点击 **「一键接入 MCP」**，或执行 `.\WhatHaveIDone.exe --install-mcp`，自动写入 **Claude Code**（`~/.claude.json`）、**Codex**（`~/.codex/config.toml`）与 **Antigravity**（`~/.gemini/antigravity/mcp_config.json`，通过 `WhidMcpBridge.exe` 断线自愈），保留原有全部配置。
- 执行 `.\WhatHaveIDone.exe --enable-auto-memory` 可在三端全局规则中写入 `FOCUS` 标记块，引导 Agent 在切换目录或接手项目时自动调用 `get_current_focus`。
- **内置核心工具**：
  - **只读与增量回忆（自动密钥脱敏）**：`get_current_focus`、`get_memory_changes`、`list_topics`、`get_project_briefing`、`search_memory`、`get_session_transcript`、`get_user_preferences`
  - **双向回写（版本保护 + 跨进程锁 + 浮窗热刷新）**：`complete_todo`、`reopen_todo`、`add_todo`、`upsert_user_preference`

### 2. 安装五端每轮增量钩子（PowerShell 7）
默认支持 **Codex、Claude Code、Antigravity**，也可选装 **Gemini CLI、Cursor**：

```powershell
dotnet build WhatHaveIDone.csproj -c Release
pwsh -NoProfile -File ./Install-MemoryHooks.ps1
# 单独检查 / 安装 / 移除 Gemini CLI 与 Cursor 钩子
./Install-MemoryHooks.ps1 -Mode Check -Clients gemini,cursor
./Install-MemoryHooks.ps1 -Mode Install -Clients gemini,cursor
```

### 3. 扩展接入 Copilot / Windsurf / OpenCode
```powershell
./Install-MemoryClients.ps1 -Client copilot -Mode Check
./Install-MemoryClients.ps1 -Client windsurf -Mode Check
./Install-MemoryClients.ps1 -Client opencode -Mode Check
```

> 详细协议、Cage 虚拟机同步与停用步骤请参见 [安装、检查与停用指南](docs/automatic-memory.md) 与 [跨客户端记忆架构](docs/memory-architecture.md)。

---

## 自动与手动同步

- **自动后台同步**：本地扫描不调用 Gemini；后台仅在有待同步增量时请求模型，默认至少间隔 **10 分钟**（退出程序后可在 `settings.json` 修改 `AutoSyncIntervalMinutes`，范围 `1–1440`），受 `DailyCallLimit` 与月度预算控制（默认 \$8/月，后台最多使用 75%，次日本地零点重置日计数）。默认不启用后台 Dreaming。
- **手动同步**：点击「同步」会先扫描最新会话，不受自动开关、自动间隔或自动次数上限限制；无增量时会重新分析已有会话。
- **命令行演化**：`WhatHaveIDone.exe --evolve` 与桌面版共享单实例锁（退出码 `0` 成功/无待处理，`1` 失败，`2` 已有实例运行）；`--evolve --force` 只生成 `MemoryV5/review.json` 草案，不改写工作状态。

---

## 升级与离线回归验证

从托盘退出旧版后再运行新目录程序；若密钥保存在旧目录 `.env` 中，请将其复制到新目录。设置、记忆与思维导图沿用 `%LOCALAPPDATA%\WhatHaveIDone`（首次升级前建议备份该目录）：

- 每次写入均保留 `.bak` 原子备份，主文件 JSON 损坏时自动从备份恢复并留存损坏副本。
- 可在退出后编辑 `settings.json` 配置 `NoisyFolders`（忽略目录名）、`CageProfileDirectory`（自定义 Cage 路径）与 `CategoryHint`（额外分类偏好，请勿填写敏感信息）。

在源码根目录执行以下命令即可运行 **397 项离线回归测试**（全程使用临时数据与模拟子进程，无需 API 密钥或运行 Cage）：

```powershell
# 核心业务逻辑、UI 布局与双端同步回归测试（追加 -- --perf 可测 10 万条合成消息检索）
dotnet run --project tests/Regression.csproj -c Release

# 发布版六端钩子与 MCP 实际进程输出对比测试
dotnet publish WhatHaveIDone.csproj -c Release -o release-memory-adapters
python tests/memory_transport.py
python tests/cage_exchange.py
./tests/InstallHooks.Tests.ps1
```

---

## 快捷键与使用技巧

| 操作 | 说明 |
| :--- | :--- |
| **`Ctrl + Alt + D`** | 全局快捷键，在任意屏幕随时唤出 / 收起悬浮窗 |
| **拖动标题栏贴边** | 拖至当前显示器最左/最右边缘松手，自动磁吸为侧边栏；鼠标贴边自动滑出、移开完全隐藏 |
| **点击话题分类胶囊** | 在 `日常工作 → 前沿探索 → 工程开发 → 个人生活` 间循环切换并持久化 |
| **首页「优先待办」操作** | 点击「＋ 添加」或从话题目标点「＋」加入；点「合并」可归并同类事项；误删可从「历史」恢复 |
| **点击卡片「归档」** | 将已完成任务移入「已归档」列表；点击顶部「已归档」标签可随时 **↩ 恢复** |
| **点击「↗ 跳转」或 Agent 标签** | 精准激活或拉起对应 Claude / Cage / Codex / Antigravity 项目窗口与工作目录 |
| **设置抽屉（右上角滑块图标）** | 调整 10%–100% 通透度、深/浅/自动配色、贴边形态、一键接入 MCP 与打开「记忆与同步」面板 |

---

## 模型链路与数据存储

- **模型调用链**：默认按 `gemini-4-hydrogen` → `gemini-4-neon` → `gemini-3.5-flash-lite` 顺序调用，遇 `429 / 500 / 503` 自动降级切换。
- **本地数据目录**：`%LOCALAPPDATA%\WhatHaveIDone\`
  - `MemoryV5/`：V5 长期记忆库、跨端游标（`hook-cursors-v1`）与客户端活动回执（请勿将整个 `MemoryV5` 放入网盘多机同时写入）
  - `memory.json`：主线话题记忆、同步游标与归档数据
  - `settings.json`：外观、通透度、多屏停靠与同步偏好设置
  - `mindmaps.json`：自定义思维导图数据

---

## 项目结构

```text
WhatHaveIDone/
├── Assets/                     # 应用与托盘图标
├── docs/                       # README 展示图与架构/面板/自动记忆文档
├── Memory/                     # MemoryV5 存储、Focus 快照、增量分发、偏好服务与客户端回执
├── Directions/                 # 项目分组、工作区作用域与方向同步引擎
├── Dreaming/                   # 跨 Agent 偏好 Dreaming、历史提炼与变更校验
├── Mcp/                        # 本地 stdio MCP Server、断线自愈桥接、五端适配器与钩子入口
├── Sync/                       # 私人目录跨设备偏好交换与月度预算控制
├── Context/ & Evidence/        # 证据索引与上下文检索
├── MemoryHub.xaml(.cs)         # 「记忆与同步」独立管理面板
├── MainWindow.xaml(.cs)        # 主悬浮窗、毛玻璃主题与核心交互
├── MainWindow.*.cs             # 贴边、同步、话题卡片、项目分组、联邦记忆、会话与导图视图
├── DirectionWindow.xaml(.cs)   # 方向档案与思路梳理工作台
├── SessionReader.cs            # Claude / Codex / Antigravity 会话增量扫描与去噪
├── CageVmSync.cs               # Claude Cage 虚拟机在线 SSH 双向同步与离线 qcow2 直读
├── MemoryEngine.cs             # 60 天分层抽样、V5 多话题演进、语义合并与归档引擎
├── GeminiClient.cs             # Gemini API 客户端与自动降级链路
├── AgentLauncher.cs            # 精准窗口匹配、终端唤醒与 Codex 深度链接跳转
├── ThemeManager.cs & Styles.xaml # 深浅高对比毛玻璃与低饱和莫兰迪四色主题
├── Install-MemoryHooks.ps1     # 五端每轮增量钩子安装 / 检查 / 移除脚本
├── Install-MemoryClients.ps1   # Copilot / Windsurf / OpenCode MCP 接入脚本
├── build.ps1                   # 一键 Release 编译脚本
└── tests/                      # 397 项离线回归测试、六端传输测试与 Cage 交换测试
```
