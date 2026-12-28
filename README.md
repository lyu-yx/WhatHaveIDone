<div align="center">

<img src="docs/icon.png" alt="WhatHaveIDone Logo" width="88" height="88" />

# WhatHaveIDone

**跨 Coding Agent 的统一记忆中枢与桌面悬浮工作台**

[![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4?style=flat-square&logo=windows)](https://www.microsoft.com/windows)
[![.NET](https://img.shields.io/badge/.NET-10.0%20WPF-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![Zero Deps](https://img.shields.io/badge/NuGet%20Deps-0-15803D?style=flat-square)](#)

把分散在 **Claude Code**、**Codex**、**Antigravity** 等工具里的记忆收归统一平台，<br/>
让你**自主管理**偏好、主线与待办，并在所有 AI 工具之间**自动同步**。

[为什么做这个](#为什么做这个) · [核心机制](#核心机制) · [使用演示](#使用演示) · [实机界面](#实机界面) · [快速开始](#快速开始)

<br/>

<img src="docs/why-whid.png" alt="当所有 AI 工具共享同一份记忆" width="100%" />

</div>

---

## 为什么做这个？

如今每个 AI 编程工具的记忆都锁在各自内部、互不相通。你在 Claude Code 定下的偏好、在 Antigravity 敲定的接口、在 Codex 推进的项目进度，换一个工具就全部清零。

**WhatHaveIDone 用一个开源桌面平台打通各端记忆**：统一收集并沉淀长期主线与工作偏好，提供可视化界面让你随时编辑、锁定与审批，并自动增量同步回所有 Agent。

---

## 核心机制

记忆核心只保留清晰的两部分：**个人偏好**（跨项目全局共享）与 **项目偏好**（按目录精准隔离，绝不串项目）；对话前本地校验指纹，无变化跳过、有变化仅同步增量。

<div align="center">
  <img src="docs/memory-architecture.png" alt="自动汇聚 · 两类记忆 · 变更才同步" width="100%" />
</div>

---

## 使用演示

### 1. 贴边毛玻璃浮窗 · 待办联动与双轨记忆
鼠标贴边或按 `Ctrl + Alt + D` 随叫随到；勾选首页「优先待办」与下方话题卡片实时联动，一键切换管理「个人偏好 / 项目偏好」。

<div align="center">
  <img src="docs/demo-sidebar.gif" alt="桌面贴边悬浮窗交互演示" width="90%" />
</div>

### 2. 跨 Agent 无缝接力 · 偏好与项目进度自动同步
在 Claude Code 聊完的习惯与方案自动沉淀，切到 Codex 或 Antigravity 新对话直接命中记忆，完成后还可反向勾选待办。

<div align="center">
  <img src="docs/demo-sync.gif" alt="跨 Agent 记忆同步接力演示" width="90%" />
</div>

### 3. 记忆与同步管理面板 · 状态回执与人工审批
实时查看各端同步状态胶囊；同名冲突、跨设备与外部偏好建议统一进入「待核对」，由你确认后才生效。

<div align="center">
  <img src="docs/demo-hub.gif" alt="记忆与同步面板审批演示" width="90%" />
</div>

---

## 实机界面

<div align="center">
  <img src="docs/ui-showcase.png" alt="WhatHaveIDone 深浅毛玻璃悬浮窗实机展示" width="100%" />
</div>

<br/>

<div align="center">
  <img src="docs/memory-hub.png" alt="记忆与同步面板实机截图" width="84%" />
</div>

---

## 快速开始

### 1. 运行程序
- **便携版**：解压后配置 `GEMINI_API_KEY`（用户环境变量或同目录 `.env`），双击 `WhatHaveIDone.exe` 即可自动发现本机 Agent。
- **源码编译**（需要 [.NET 10 SDK](https://dotnet.microsoft.com/download)，零第三方 NuGet 依赖）：
  ```powershell
  git clone https://github.com/lyu-yx/WhatHaveIDone.git
  cd WhatHaveIDone
  .\build.ps1
  ```

### 2. 接入你的 AI 工具
- **Claude Code / Codex / Antigravity**：浮窗右上角「设置」→ 点击 **「一键接入 MCP」**。
- **开启对话前自动增量同步**（可选）：运行 `pwsh -File ./scripts/Install-MemoryHooks.ps1`。
- **管理同步与跨设备交换**：在设置中打开 **「记忆与同步」** 面板（或直接运行 `WhidMemoryHub.exe`）。

> 详细说明：[记忆与同步面板](docs/memory-hub.md) · [跨客户端架构](docs/memory-architecture.md) · [自动同步配置与停用](docs/automatic-memory.md)

---

<details>
<summary><b>更多信息：快捷键、扩展客户端、目录结构与离线测试</b></summary>

- **快捷键**：`Ctrl + Alt + D` 全局唤出/收起；拖动标题栏至屏幕边缘自动磁吸隐藏；点击卡片「↗ 跳转」直达原 Agent 窗口。
- **扩展支持**：支持 `./scripts/Install-MemoryHooks.ps1 -Clients gemini,cursor` 与 `./scripts/Install-MemoryClients.ps1 -Client copilot|windsurf|opencode -Mode Install`，以及本机虚拟机和私人同步目录跨电脑交换。
- **模型与数据**：默认调用链 `gemini-4-hydrogen` → `gemini-4-neon` → `gemini-3.5-flash-lite`（遇限流自动降级）；数据保存在 `%LOCALAPPDATA%\WhatHaveIDone\` 并自动保留 `.bak` 备份。
- **离线回归测试**（397 项，无需 API Key）：
  ```powershell
  dotnet run --project tests/Regression.csproj -c Release
  ```
- **项目目录**：
  ```text
  WhatHaveIDone/
  ├── UI/          # 主悬浮窗、记忆与同步面板、方向工作台、主题与样式
  ├── Core/        # 长期主线演进引擎、数据模型、导图引擎与原子持久化
  ├── Services/    # 多 Agent 会话扫描、窗口跳转、Gemini 客户端与虚拟机同步
  ├── Memory/      # 记忆库、Focus 快照、增量分发、偏好服务与客户端回执
  ├── Mcp/         # 本地 stdio MCP 服务、断线自愈桥接与多端适配器
  ├── Directions/  # 项目分组、工作区隔离与方向同步
  ├── Dreaming/    # 跨 Agent 偏好提炼与变更校验
  ├── Sync/        # 跨设备私人目录交换与预算控制
  ├── scripts/     # 多端同步与客户端一键接入脚本
  ├── docs/        # README 视觉图、演示 GIF 与架构文档
  └── tests/       # 397 项离线回归测试与传输协议验证
  ```

</details>
