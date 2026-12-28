<div align="center">

<img src="docs/icon.png" alt="WhatHaveIDone Logo" width="84" height="84" />

# WhatHaveIDone

**跨 Coding Agent 的本地长期记忆中枢与桌面悬浮工作台**

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D4?style=flat-square&logo=windows)](https://www.microsoft.com/windows)
[![Runtime](https://img.shields.io/badge/.NET-10.0%20WPF-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![Dependencies](https://img.shields.io/badge/NuGet%20Dependencies-0-15803D?style=flat-square)](#)
[![Privacy](https://img.shields.io/badge/Storage-100%25%20Local-0D9488?style=flat-square)](#)

把分散在 **Claude Code**、**Codex**、**Antigravity**、**Cursor**、**Gemini CLI** 等工具里的记忆收归统一平台，<br/>
让你**自主管理**偏好、项目主线与待办，并在所有 Agent 和设备之间**自动增量同步**。

[为什么做这个](#为什么需要-whathaveidone) · [记忆如何设计](#记忆是如何设计的) · [如何更新与同步](#记忆是如何更新与同步的) · [快速开始](#快速开始) · [详细文档](docs/memory-architecture.md)

<br/>

<img src="docs/ui-showcase.png" alt="WhatHaveIDone Dark & Light Glass Showcase" width="100%" />

</div>

---

## 为什么需要 WhatHaveIDone？

当你同时使用多个 AI 编程工具（本机或虚拟机里的 Claude Code、Codex、Antigravity、Cursor、Gemini CLI 等），一个很现实的问题很快就会出现：

> **每个 Agent 的记忆都锁死在自己内部，彼此互不相通。**

在 A 里反复强调过的编码规范、在 B 里排查完的技术决策、在 C 里推进到一半的项目进度，换一个工具就全部清零——你只能一遍遍重新交代背景、重复贴上下文，既打断思路又白白消耗 Token。

**WhatHaveIDone 的目标很简单**：做一个 **100% 本地运行的统一记忆平台**，把各个 Agent 的记忆从黑盒里解放出来——**统一沉淀、由你自主增删审批、并自动同步回所有 Agent**。

<div align="center">
  <img src="docs/why-whid.png" alt="从记忆孤岛到统一记忆中枢" width="100%" />
</div>

---

## 记忆是如何设计的？

我们不把海量聊天记录一锅端塞进上下文，而是将工作记忆拆分为 **L4 → L1 四层结构**。上层足够精炼、长期演进；下层保留原文锚点、随时可溯源，并按项目工作目录精准隔离。

<div align="center">
  <img src="docs/memory-design.png" alt="L4 到 L1 四层记忆设计" width="100%" />
</div>

---

## 记忆是如何更新与同步的？

整个记忆闭环围绕两个原则设计：**只在有变化时更新**（省 Token），**只在有变化时同步**（不打扰上下文），且任何跨端外部修改都必须经过你确认。

<div align="center">
  <img src="docs/memory-sync-flow.png" alt="记忆增量更新与跨端同步闭环" width="100%" />
</div>

### 记忆与同步管理面板

在悬浮窗右上角「设置」中点击 **「记忆与同步」**（或直接运行 `WhidMemoryHub.exe`），即可在一个界面里掌控所有同步状态：查看各客户端的最近同步回执、审批同名偏好冲突与外部建议、配置跨设备私人同步目录或一键同步本机 Cage 虚拟机。

<div align="center">
  <img src="docs/memory-hub.png" alt="WhatHaveIDone 记忆与同步管理面板" width="88%" />
</div>

---

## 核心能力

- **统一记忆，自主可控**：可视化查看、编辑、分类、归档或锁定每一条偏好与主线；首页「优先待办」完全由你主导，自动同步绝不强行塞入垃圾建议。
- **跨 Agent 实时互通**：一处沉淀的偏好与项目上下文，自动同步给 Claude Code（含 Cage 虚拟机）、Codex、Antigravity、Cursor、Gemini CLI 等工具；Agent 完成任务后还可反向勾选你的待办。
- **极低 Token 消耗**：本地增量读取会话，自动剔除大段代码、堆栈与过渡旁白并脱敏密钥；未变化的会话后续消耗 **0 Token**，实测平均节省 **85%–92%** Token，并内置月度预算上限。
- **跨设备与虚拟机同步**：支持通过本机 SSH 与 Cage 虚拟机双向交换偏好，也支持通过你信任的私人同步目录（OneDrive / iCloud / Syncthing 等）在多台电脑间同步偏好，所有外部条目均需人工审批后生效。
- **为桌面多屏打磨的悬浮体验**：原生 Win11 Acrylic 毛玻璃、10%–100% 通透度调节、深浅自适应、多显示器磁吸贴边隐藏、`Ctrl + Alt + D` 全局唤出、一键跳转原 Agent 项目窗口，以及内置贝塞尔思维导图。
- **100% 本地与零依赖**：纯 .NET 10 WPF 编写，零第三方 NuGet 依赖，不架设云端服务、不开本地网络端口，所有数据留在 `%LOCALAPPDATA%\WhatHaveIDone`。

---

## 快速开始

### 1. 运行程序

**方式 A：下载便携版（推荐）**
1. 解压发布包（需要 Windows 10/11 x64 与 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)）。
2. 配置 `GEMINI_API_KEY`（二选一）：
   ```powershell
   # 推荐：写入当前用户环境变量
   [Environment]::SetEnvironmentVariable("GEMINI_API_KEY", "你的_API_KEY", "User")
   ```
   或在 `WhatHaveIDone.exe` 同级目录新建 `.env` 文件，写入 `GEMINI_API_KEY=你的_API_KEY`。
   > 密钥仅通过 HTTP 请求头 `x-goog-api-key` 传输，绝不写入 URL 或任何日志。
3. 双击运行 **`WhatHaveIDone.exe`**，程序会自动发现本机已安装的 Coding Agent 并开始增量同步。

**方式 B：从源码编译**（需要 [.NET 10 SDK](https://dotnet.microsoft.com/download)）
```powershell
git clone https://github.com/lyu-yx/WhatHaveIDone.git
cd WhatHaveIDone
.\build.ps1
```

---

### 2. 让你的 AI 工具自动用上这份记忆

| 使用场景 | 操作方式 | 说明 |
| :--- | :--- | :--- |
| **让 Claude Code / Codex / Antigravity 读写记忆** | 浮窗右上角「设置」→ 点击 **「一键接入 MCP」** | 自动写入三端本地配置（保留原有配置），支持查询项目主线、检索历史与回写勾选待办。 |
| **让新会话自动按项目加载上下文** | 运行 `.\WhatHaveIDone.exe --enable-auto-memory` | 在三端全局规则中写入轻量引导块，切换项目目录时自动读取对应上下文。 |
| **开启对话前自动增量同步** | 运行 `pwsh -File ./Install-MemoryHooks.ps1` | 每次发消息前本地毫秒级比对记忆指纹：无变化不打扰，有变化仅同步增量。支持追加 `-Clients gemini,cursor` 扩展到 Gemini CLI 与 Cursor。 |
| **接入 Copilot / Windsurf / OpenCode** | 运行 `./Install-MemoryClients.ps1 -Client copilot -Mode Install` | `-Client` 可选 `copilot` / `windsurf` / `opencode`，`-Mode` 支持 `Check` / `Install` / `Remove`。 |
| **多台电脑 / Cage 虚拟机同步** | 打开 **「记忆与同步」** 面板 →「设备同步」 | 选择受信任的私人同步目录，或点击「同步本机 Cage」，收到的偏好在「待核对」中审批后生效。 |

> 需要查看接入细节、停用步骤或协议说明？请阅读：[自动记忆配置与停用](docs/automatic-memory.md) · [记忆与同步面板说明](docs/memory-hub.md) · [跨客户端记忆架构](docs/memory-architecture.md)

---

## 日常使用与快捷键

| 操作 | 效果 |
| :--- | :--- |
| **`Ctrl + Alt + D`** | 任意屏幕全局唤出 / 收起悬浮窗 |
| **拖动标题栏至屏幕边缘** | 自动磁吸为侧边栏，鼠标贴边滑出、移开完全隐藏 |
| **点击「↗ 跳转」或 Agent 标签** | 直接激活对应的 Claude / Cage / Codex / Antigravity 项目窗口或终端目录 |
| **点击话题分类胶囊** | 在 `日常工作 / 前沿探索 / 工程开发 / 个人生活` 间切换并持久化 |
| **优先待办操作** | 支持手动「＋ 添加」、话题联动勾选、「合并」同类事项及从「历史」恢复 |

---

<details>
<summary><b>进阶说明：同步策略、模型链路、离线测试与项目结构</b></summary>

### 同步策略与模型链路
- **自动与手动同步**：本地扫描不消耗配额；后台仅在存在新增会话时调用模型（默认间隔 10 分钟，可在 `settings.json` 调整 `AutoSyncIntervalMinutes`），受每日次数与月度预算控制（默认 \$8/月，后台上限 75%）。手动点击「同步」不受自动间隔限制。
- **自动降级模型链**：默认按 `gemini-4-hydrogen` → `gemini-4-neon` → `gemini-3.5-flash-lite` 顺序调用，遇 `429 / 500 / 503` 自动切换。
- **数据安全与备份**：数据保存在 `%LOCALAPPDATA%\WhatHaveIDone\`（含 `MemoryV5/`、`memory.json`、`settings.json`、`mindmaps.json`），每次写入自动保留 `.bak` 原子备份。请勿将整个 `MemoryV5` 目录直接放入网盘多机并发写入。

### 离线回归测试（无需 API Key）
```powershell
# 运行 397 项核心逻辑、UI 布局与同步回归测试（加 -- --perf 可测 10 万条检索性能）
dotnet run --project tests/Regression.csproj -c Release

# 验证发布版多端传输与 Cage 交换协议
dotnet publish WhatHaveIDone.csproj -c Release -o release-memory-adapters
python tests/memory_transport.py
python tests/cage_exchange.py
./tests/InstallHooks.Tests.ps1
```

### 项目结构
```text
WhatHaveIDone/
├── Assets/                     # 应用与托盘图标
├── docs/                       # README 示意图与架构/同步文档
├── Memory/                     # 记忆存储、Focus 快照、增量分发、偏好服务与回执
├── Directions/                 # 项目分组、工作区隔离与方向同步
├── Dreaming/                   # 跨 Agent 偏好提炼与变更校验
├── Mcp/                        # 本地 stdio MCP 服务、断线自愈桥接与多端适配器
├── Sync/                       # 跨设备私人目录交换与预算控制
├── Context/ & Evidence/        # 证据索引与上下文检索
├── MemoryHub.xaml(.cs)         # 「记忆与同步」独立管理面板
├── MainWindow.xaml(.cs)        # 主悬浮窗、毛玻璃主题与交互入口
├── MainWindow.*.cs             # 贴边、同步、话题卡片、项目分组、会话与导图视图
├── DirectionWindow.xaml(.cs)   # 方向档案与思路梳理工作台
├── SessionReader.cs            # 多 Agent 会话增量扫描与去噪
├── CageVmSync.cs               # Cage 虚拟机在线双向同步与离线 qcow2 直读
├── MemoryEngine.cs             # 长期主线演进、拆分合并与归档引擎
├── AgentLauncher.cs            # 精准窗口匹配与深度链接跳转
├── Install-MemoryHooks.ps1     # 对话前自动增量同步安装脚本
├── Install-MemoryClients.ps1   # Copilot / Windsurf / OpenCode 接入脚本
└── tests/                      # 397 项离线回归与传输协议测试
```

</details>
