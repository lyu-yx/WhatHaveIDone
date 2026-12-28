<div align="center">

<img src="docs/icon.png" alt="WhatHaveIDone Logo" width="88" height="88" />

# WhatHaveIDone

**跨 Coding Agent 的本地统一记忆中枢**

[![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4?style=flat-square&logo=windows)](https://www.microsoft.com/windows)
[![.NET](https://img.shields.io/badge/.NET-10.0%20WPF-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![Zero Deps](https://img.shields.io/badge/NuGet%20Deps-0-15803D?style=flat-square)](#)
[![Local](https://img.shields.io/badge/Storage-100%25%20Local-0D9488?style=flat-square)](#)

把分散在 **Claude Code**、**Codex**、**Antigravity** 等工具里的记忆收归统一平台，<br/>
让你**自主管理**记忆，并在所有 AI 工具之间**自动同步**。

[为什么做这个](#为什么做这个) · [核心机制](#核心机制) · [使用演示](#使用演示) · [实机界面](#实机界面) · [快速开始](#快速开始)

<br/>

<img src="docs/why-whid.png" alt="当所有 AI 工具共享同一份记忆" width="100%" />

</div>

---

## 为什么做这个？

如今每个 AI 编程工具的记忆都锁在各自内部、互不相通。你在 Claude Code 定下的偏好、在 Antigravity 敲定的接口、在 Codex 推进的项目进度，换一个工具就全部清零。

**WhatHaveIDone 是一个 100% 本地运行的开源记忆平台**：统一收集并沉淀你的偏好与项目上下文，提供可视化桌面界面让你随时编辑、锁定与审批，并自动增量同步回所有 Agent。

---

## 核心机制

不搞复杂黑盒分层，记忆核心只保留清晰的两部分：**个人偏好**（跨项目全局共享）与 **项目偏好**（按目录精准隔离，绝不串项目）。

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
在 Claude Code 聊完的习惯与方案自动沉淀，切到 Codex 或 Antigravity 新对话直接命中本地记忆，完成后还可反向勾选待办。

<div align="center">
  <img src="docs/demo-sync.gif" alt="跨 Agent 记忆同步接力演示" width="90%" />
</div>

### 3. 记忆与同步管理面板 · 状态回执与人工审批
实时查看各端同步状态胶囊；跨设备与外部偏好建议统一进入「待核对」，人工确认后才生效，所有数据 100% 留在你自己的电脑上。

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
- **开启对话前自动增量同步**（可选）：运行 `pwsh -File ./Install-MemoryHooks.ps1`。
- **管理同步与跨设备交换**：在设置中打开 **「记忆与同步」** 面板（或直接运行 `WhidMemoryHub.exe`）。

> 详细说明：[记忆与同步面板](docs/memory-hub.md) · [跨客户端架构](docs/memory-architecture.md) · [自动同步配置与停用](docs/automatic-memory.md)

---

<details>
<summary><b>更多信息：快捷键、扩展客户端与离线测试</b></summary>

- **快捷键**：`Ctrl + Alt + D` 全局唤出/收起；拖动标题栏至屏幕边缘自动磁吸隐藏；点击卡片「↗ 跳转」直达原 Agent 窗口。
- **扩展支持**：支持 `./Install-MemoryHooks.ps1 -Clients gemini,cursor` 与 `./Install-MemoryClients.ps1 -Client copilot|windsurf|opencode -Mode Install`，以及本机虚拟机和私人同步目录跨电脑交换。
- **模型与数据**：默认调用链 `gemini-4-hydrogen` → `gemini-4-neon` → `gemini-3.5-flash-lite`（遇限流自动降级）；数据保存在 `%LOCALAPPDATA%\WhatHaveIDone\` 并自动保留 `.bak` 备份。
- **离线回归测试**（397 项，无需 API Key）：
  ```powershell
  dotnet run --project tests/Regression.csproj -c Release
  ```

</details>
