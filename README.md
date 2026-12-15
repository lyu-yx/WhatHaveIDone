<div align="center">

<img src="docs/icon.png" alt="WhatHaveIDone Logo" width="88" height="88" />

# WhatHaveIDone

**Windows 桌面端多 Agent 长期工作记忆悬浮窗**

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D4?style=flat-square&logo=windows)](https://www.microsoft.com/windows)
[![Runtime](https://img.shields.io/badge/.NET-10.0%20WPF-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![Version](https://img.shields.io/badge/Version-v3.1.0-0D9488?style=flat-square)](#)
[![Dependencies](https://img.shields.io/badge/NuGet%20Dependencies-0-15803D?style=flat-square)](#)

把分散在 **Claude Code**（本机 + Cage 虚拟机）、**Codex**、**Antigravity** 中的多窗口会话，<br/>
自动聚类为清晰、可勾选、可归档的长期主线记忆。

<br/>

<img src="docs/ui-showcase.png" alt="WhatHaveIDone Dark & Light Glass Showcase" width="100%" />

</div>

---

## 工作原理

```mermaid
flowchart LR
    subgraph Agents["多 Agent 本地会话源（自动发现）"]
        A1["Claude Code\n本机 + Cage 虚拟机"]
        A2["Codex\n实时会话 + 历史索引"]
        A3["Antigravity\nBrain Transcripts"]
    end

    subgraph Engine["本地零开销预处理引擎"]
        B1["60天分层抽样\n& 增量游标"]
        B2["去噪压缩\n首尾高价值摘要"]
    end

    subgraph Cloud["Gemini API 自动降级链路"]
        C1["gemini-4-hydrogen\n→ gemini-4-neon\n→ gemini-3.5-flash-lite"]
    end

    subgraph Dock["WhatHaveIDone 桌面悬浮窗"]
        D1["四分类莫兰迪主线\n双向勾选 · 归档恢复"]
        D2["思路导图 · 时间复盘\n一键跳转原 Agent"]
    end

    Agents --> B1 --> B2 --> C1 --> D1
    C1 --> D2
```

---

## 核心特性

| 模块 | 能力说明 |
| :--- | :--- |
| **多 Agent 开箱自动发现** | 无需手动填路径，自动监听本机 **Claude Code**、**Claude · Cage**（支持在线 SSH 与关机离线 `qcow2/ext4` 直读）、**Codex**（实时会话 + 历史索引）与 **Antigravity**，并支持点击卡片 **一键跳转** 对应窗口或项目目录。 |
| **60 天长期演进记忆** | 按分类、项目与 Agent 分层抽样近 60 天会话，自动合并同项目碎条目并保护未完成跨周事项；增量游标 + 首尾高价值摘要大幅压缩 Token 消耗。 |
| **四分类低饱和莫兰迪视图** | 自动归类为 **日常工作 / 前沿探索 / 工程开发 / 个人生活**，支持顶部一键筛选及点击胶囊手动改类；提供 **归档** 与 **已归档找回 / 恢复** 完整闭环。 |
| **双向联动勾选与动画** | 顶部「优先下一步」与下方话题卡片严格双向联动，勾选/退回待办自动同步更新并播放丝滑位移动画。 |
| **多屏贴边与自适应毛玻璃** | 原生 Win11 Acrylic 毛玻璃，支持 **10%–100%** 通透度、**自动 / 深色 / 浅色** 高对比配色、`PerMonitorV2` 多显示器无缝磁吸贴边、移开完全隐藏（无任务栏占位）与 `Ctrl+Alt+D` 全局跨屏唤出。 |
| **内置思路导图页** | 支持将当前主线自动映射为可交互贝塞尔思维导图，或输入零散想法让 Gemini 一键拆解发散。 |

---

## 快速部署（2 分钟上手）

### 方式一：下载便携版直接运行（推荐）

1. 下载最新 Release 中的 `WhatHaveIDone-Windows-v3.1.zip` 并解压。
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

---

### 方式二：从源码一键编译

**环境要求**：Windows 10 / 11 + [.NET 10 SDK](https://dotnet.microsoft.com/download)（零第三方 NuGet 依赖，可纯离线秒编）。

```powershell
git clone https://github.com/lyu-yx/WhatHaveIDone.git
cd WhatHaveIDone
.\build.ps1
```

编译完成后，可执行文件位于 `publish\WhatHaveIDone.exe`。

---

## 快捷键与使用技巧

| 操作 | 说明 |
| :--- | :--- |
| **`Ctrl + Alt + D`** | 全局快捷键，在任意屏幕随时唤出 / 收起悬浮窗 |
| **拖动标题栏贴边** | 拖至当前显示器最左/最右边缘松手，自动磁吸为侧边栏；鼠标贴边自动滑出、移开自动隐藏 |
| **点击话题分类胶囊** | 在 `日常工作 → 前沿探索 → 工程开发 → 个人生活` 间循环切换并持久化 |
| **点击卡片「归档」** | 将已完成任务移入「已归档」列表；点击顶部「已归档」筛选标签可随时 **↩ 恢复** |
| **点击「↗ 跳转」或 Agent 标签** | 直接激活或拉起对应 Claude / Cage / Codex / Antigravity 窗口与工作目录 |
| **设置抽屉（右上角滑块图标）** | 调整 10%–100% 通透度、深/浅/自动配色、贴边形态（完全隐藏 / 极细光丝）与开机自启 |

---

## 模型链路与数据存储

- **模型调用链**：默认按 `gemini-4-hydrogen` → `gemini-4-neon` → `gemini-3.5-flash-lite` 顺序调用，遇 `429 / 500 / 503` 自动降级切换。
- **本地数据目录**：`%LOCALAPPDATA%\WhatHaveIDone\`
  - `memory.json`：长期话题记忆、同步游标与归档数据
  - `settings.json`：外观、通透度、多屏停靠与偏好设置
  - `mindmaps.json`：自定义思维导图数据

---

## 项目结构

```text
WhatHaveIDone/
├── Assets/WhatHaveIDone.ico   # 应用与托盘图标
├── docs/                      # README 图标与界面可视化展示图
├── WhatHaveIDone.csproj       # .NET 10 WPF 项目配置（零外部依赖）
├── build.ps1                  # 一键 Release 编译脚本
├── App.xaml / App.xaml.cs     # 应用入口、单实例保护与全局样式
├── MainWindow.xaml(.cs)       # 主悬浮窗、多屏贴边、卡片交互与归档视图
├── PreviewDialog.xaml(.cs)    # 可选同步前 Token 摘要预览弹窗
├── SessionReader.cs           # Claude / Codex / Antigravity 会话扫描与去噪
├── CageVmSync.cs              # Claude Cage 虚拟机在线 SSH 与离线 qcow2/ext4 同步
├── MemoryModels.cs            # 记忆图谱、分类与归档数据模型
├── MemoryEngine.cs            # 60 天分层抽样、话题演进、双向联动与归档引擎
├── GeminiClient.cs            # Gemini API 客户端与自动降级链路
├── MindMapEngine.cs           # 交互式贝塞尔思维导图布局与渲染引擎
├── AgentLauncher.cs           # 一键跳转对应 Coding Agent 窗口/目录
├── ThemeManager.cs            # 深浅高对比毛玻璃与低饱和莫兰迪四色主题
├── WindowBackdropHelper.cs    # Win32 Acrylic、PerMonitorV2 多屏与热键封装
└── TrayService.cs             # 系统托盘图标与快捷菜单
```
