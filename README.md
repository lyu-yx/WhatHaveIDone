<div align="center">

<img src="docs/icon.png" alt="WhatHaveIDone Logo" width="88" height="88" />

# WhatHaveIDone

**跨 Coding Agent 的本地统一记忆中枢**

[![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4?style=flat-square&logo=windows)](https://www.microsoft.com/windows)
[![.NET](https://img.shields.io/badge/.NET-10.0%20WPF-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![Zero Deps](https://img.shields.io/badge/NuGet%20Deps-0-15803D?style=flat-square)](#)
[![Local](https://img.shields.io/badge/Storage-100%25%20Local-0D9488?style=flat-square)](#)

把分散在 **Claude Code**、**Codex**、**Antigravity** 等工具里的记忆收归统一平台，<br/>
让你**自己管理**记忆，并在所有 Agent 之间**自动同步**。

[为什么做这个](#为什么做这个) · [如何工作](#记忆如何设计与同步) · [界面预览](#界面预览) · [快速开始](#快速开始)

</div>

---

## 为什么做这个？

现在每个 AI 编程工具的记忆都锁在各自内部、互不相通。换一个 Agent，之前定好的偏好和项目上下文就得从头再讲一遍。

**WhatHaveIDone 把记忆收归你的本地桌面中枢**：统一沉淀、自主编辑审批、并自动同步给所有工具。

<div align="center">
  <img src="docs/why-whid.png" alt="从记忆孤岛到统一中枢" width="100%" />
</div>

---

## 记忆如何设计与同步？

记忆核心只保留清晰的两部分：**个人偏好**（全局共享）与 **项目偏好**（按目录隔离，绝不串项目）。日常对话自动提炼，记忆变化时增量同步给各端。

<div align="center">
  <img src="docs/memory-architecture.png" alt="双轨记忆与自动同步" width="100%" />
</div>

---

## 界面预览

### 桌面悬浮窗（深浅毛玻璃自适应 · 多屏贴边隐藏）
<div align="center">
  <img src="docs/ui-showcase.png" alt="WhatHaveIDone 悬浮窗展示" width="100%" />
</div>

### 记忆与同步面板（客户端回执 · 冲突审批 · 跨设备同步）
<div align="center">
  <img src="docs/memory-hub.png" alt="记忆与同步管理面板" width="88%" />
</div>

---

## 核心特性

- **自主掌控**：可视化编辑、锁定、分类与归档所有记忆；首页「优先待办」完全由你维护。
- **全端互通**：开箱支持 Claude Code、Codex、Antigravity，并可扩展至 Cursor、Gemini CLI、Copilot、Windsurf、OpenCode 与多设备同步。
- **极省 Token**：本地去噪与密钥脱敏，未变化会话 0 消耗，实测节省 85%–92% Token，内置月度预算上限。
- **顺手的桌面体验**：`Ctrl + Alt + D` 全局唤出、屏幕边缘磁吸隐藏、一键跳转原 Agent 窗口与内置思维导图。

---

## 快速开始

### 1. 运行程序
- **便携版**：解压后配置 `GEMINI_API_KEY`（环境变量或同目录 `.env`），双击 `WhatHaveIDone.exe` 即可自动发现本机 Agent。
- **源码编译**（需 .NET 10 SDK，零第三方依赖）：
  ```powershell
  git clone https://github.com/lyu-yx/WhatHaveIDone.git
  cd WhatHaveIDone
  .\build.ps1
  ```

### 2. 接入你的 AI 工具
- **一键读写记忆（Claude Code / Codex / Antigravity）**：浮窗右上角「设置」→ 点 **「一键接入 MCP」**。
- **开启对话前自动增量同步**（可选）：运行 `pwsh -File ./Install-MemoryHooks.ps1`。
- **接入更多工具与跨设备同步**（可选）：在设置中打开 **「记忆与同步」** 面板，或参考下方详细文档。

> 详细文档：[记忆与同步面板](docs/memory-hub.md) · [跨客户端架构](docs/memory-architecture.md) · [自动同步配置与停用](docs/automatic-memory.md)

---

<details>
<summary><b>更多信息：快捷键、扩展工具与离线测试</b></summary>

- **快捷键**：`Ctrl + Alt + D` 全局唤出/收起；拖动标题栏至屏幕边缘自动贴边隐藏；点击卡片「↗ 跳转」直达原 Agent 窗口。
- **扩展客户端**：支持 `./Install-MemoryHooks.ps1 -Clients gemini,cursor` 与 `./Install-MemoryClients.ps1 -Client copilot|windsurf|opencode -Mode Install`，以及本机 Cage 虚拟机和私人同步目录交换。
- **模型与数据**：默认调用链 `gemini-4-hydrogen` → `gemini-4-neon` → `gemini-3.5-flash-lite`（遇限流自动降级）；数据保存在 `%LOCALAPPDATA%\WhatHaveIDone\` 并保留 `.bak` 备份。
- **离线回归测试**（397 项，无需 API Key）：
  ```powershell
  dotnet run --project tests/Regression.csproj -c Release
  ```

</details>
