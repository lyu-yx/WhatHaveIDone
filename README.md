# 4.0.0-rc.6 试用须知

候选版。使用 build.ps1 构建到专用暂存目录。以下历史截图仅供参考。

- 首页「优先待办」由你维护。点击「＋ 添加」或从话题目标点「＋」。同一来源、同类同文自动去重。点「合并」可选择同类事项并改写成独立待办，旧建议和移出的事项可从「历史」恢复。自动同步不再往首页添加建议。
- 记忆与 Dreaming 按本地自然月控制费用，默认每月 8 美元。后台最多使用 75%，导图和外部应用另计。按公开价格估算，不代表实际账单。
- 主线页进入思路梳理，关联来源、查看证据、记录行动、预览整理和导出交接。默认不启用后台 Dreaming。
- MemoryV5 单独保存数据。旧格式 3 和 4 只在首次启动导入。跨版本回滚不合并新数据。保留完整用户目录副本。
- 执行 dotnet run --project tests/Regression.csproj -c Release 运行离线检查，加 -- --perf 测 10 万条合成消息的内存检索。
- 原有主线摘要仍是独立工作流。受控整理和确认记忆适用于方向工作台。不能将证据检索覆盖率解读为模型已理解全部历史。
- 命令行 --evolve --force 只生成 MemoryV5/review.json 草案，不改写工作状态。

---

<div align="center">

<img src="docs/icon.png" alt="WhatHaveIDone Logo" width="88" height="88" />

# WhatHaveIDone

**Windows 桌面端多 Agent 长期工作记忆悬浮窗**

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D4?style=flat-square&logo=windows)](https://www.microsoft.com/windows)
[![Runtime](https://img.shields.io/badge/.NET-10.0%20WPF-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![Version](https://img.shields.io/badge/Version-v4.0.0-rc.6-0D9488?style=flat-square)](#)
[![Dependencies](https://img.shields.io/badge/NuGet%20Dependencies-0-15803D?style=flat-square)](#)

把分散在 **Claude Code**（本机 + Cage 虚拟机）、**Codex**、**Antigravity** 中的多窗口会话，<br/>
自动聚类为清晰、可勾选、可归档的长期主线记忆。

<br/>

<img src="docs/ui-showcase.png" alt="WhatHaveIDone Dark & Light Glass Showcase" width="100%" />

</div>

---

## 工作原理与省 Token 机制

<div align="center">
  <img src="docs/architecture.png" alt="WhatHaveIDone Architecture & Token Saving Pipeline" width="100%" />
</div>

<br/>

- **本地增量解析（0 Token 预处理）**：通过 `FileSystemWatcher` 与字节偏移增量读取各 Agent 的本地 `.jsonl` 会话文件；在发送前自动剔除代码块、工具调用日志、报错堆栈与过渡旁白，并对密钥与长链接脱敏。
- **逐会话游标与指纹（未变不重发）**：每个会话在 `memory.json` 中维护已同步消息数、时间戳与内容指纹；未发生变化的旧会话后续消耗 **0 Token**，有更新的会话也仅提取新增轮次。
- **首尾高价值摘要 + 分层抽样**：新会话只抽取「首条原始诉求 + 最新进展 + 最终结论」的首尾核心片段，并按四分类与项目限额做 60 天分层抽样，配合 **结构化 JSON 增量补丁（Patch）** 演进记忆图谱，实测可节省 **85%–92%** 的 Token 消耗。

---

## 核心特性

| 模块 | 能力说明 |
| :--- | :--- |
| **多 Agent 开箱自动发现** | 无需手动填路径，自动监听本机 **Claude Code**、**Claude · Cage**（支持在线 SSH 与关机离线 `qcow2/ext4` 直读）、**Codex**（实时会话 + 历史索引）与 **Antigravity**，并支持点击卡片 **一键跳转** 对应窗口或项目目录。 |
| **60 天长期演进记忆** | 按分类、项目与 Agent 分层抽样近 60 天会话，自动合并同项目碎条目并保护未完成跨周事项；增量游标 + 首尾高价值摘要大幅压缩 Token 消耗。 |
| **四分类低饱和莫兰迪视图** | 自动归类为 **日常工作 / 前沿探索 / 工程开发 / 个人生活**，支持顶部一键筛选及点击胶囊手动改类；提供 **归档** 与 **已归档找回 / 恢复** 完整闭环。 |
| **双向联动勾选与动画** | 从话题选入的待办可联动勾选，直接添加及合并的待办独立保存。 |
| **多屏贴边与自适应毛玻璃** | 原生 Win11 Acrylic 毛玻璃，支持 **10%–100%** 通透度、**自动 / 深色 / 浅色** 高对比配色、`PerMonitorV2` 多显示器无缝磁吸贴边、移开完全隐藏（无任务栏占位）与 `Ctrl+Alt+D` 全局跨屏唤出。 |
| **内置本地 MCP 双向记忆中枢** | 内置零依赖标准 `stdio` MCP Server（`WhatHaveIDone.exe --mcp`），支持 **Claude Code / Codex / Antigravity** 一键接入：反向查询当前主线、跨 Agent 项目交接简报与全文检索历史会话，并支持 **Agent 完成后主动回写勾选 / 新增 / 退回待办**（悬浮窗毫秒级热刷新）。 |
| **内置思路导图页** | 支持将当前主线自动映射为可交互贝塞尔思维导图，或输入零散想法让 Gemini 一键拆解发散。 |

---

## 快速部署（2 分钟上手）

### 方式一：下载便携版直接运行（推荐）

1. 完整解压 `WhatHaveIDone-Windows-v4.0.0-rc.6.zip`。运行需要 Windows x64 和 .NET 10 Desktop Runtime。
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

编译完成后，可执行文件位于 `release-stage-v4.0.0-rc.6\WhatHaveIDone.exe`。

---

## 自动与手动同步

本地扫描不调用 Gemini。后台仅在有待同步内容时请求模型，默认至少间隔 10 分钟。退出程序后可在 settings.json 修改 AutoSyncIntervalMinutes（1–1440 分钟）。DailyCallLimit 约束自动同步的每日成功次数。旧版当日未分类的成功次数沿用到自动计数，次日本地零点重置。导图保留原有总次数检查。

手动同步会先扫描最新会话，不受自动开关、自动间隔或自动次数上限限制。没有增量时会重新分析已有会话。每次手动同步仍可能消耗 Gemini 配额或产生费用。后台正在调用时，请等待本次调用完成。

## 升级和验证

从托盘退出旧版后，再运行新目录中的程序。若密钥保存在旧程序同目录的 .env 中，需要把它复制到新目录。原有设置、记忆和思维导图沿用 %LOCALAPPDATA%\WhatHaveIDone。首次使用新版前可复制该目录留存快照。

- 文件保存会保留一个 .bak 备份。主文件 JSON 损坏时优先从备份加载，下次写入会把损坏文件单独留存。若无法读取文件，请按界面提示检查权限并重新启动。
- 命令行 --evolve 与桌面版共享单实例锁。退出码 0 表示成功或没有待处理内容，1 表示执行失败，2 表示已有实例运行。
- 在程序退出后可编辑 settings.json。NoisyFolders 是忽略的项目文件夹名数组，CageProfileDirectory 指向包含 state/lima 的自定义配置目录，CategoryHint 为额外分类偏好。分类偏好会加入发送给模型的提示，请勿填写敏感信息。旧机器路径仅作兼容回退。
- 话题卡片默认展示四条待办，可展开其余目标。合并话题时若双方均有手动分类，以保留话题的分类为准。导图视角和全局脉络的折叠状态在本次运行期间保留。

在源码目录执行以下命令运行回归检查。测试使用临时数据和模拟子进程，无需提供 API 密钥或运行 Cage。

~~~powershell
dotnet run --project tests/Regression.csproj -c Release
~~~

## 本地 MCP 双向记忆中枢（无需额外服务器）

`WhatHaveIDone.exe --mcp` 内置标准本地 `stdio` MCP Server（JSON-RPC 2.0，零外部依赖、不开端口、100% 本地运行），支持 **Claude Code、Codex、Antigravity** 直接反向查询记忆并主动回写勾选待办：

- **一键接入**：在桌面浮窗右上角「设置」中点击 **「一键接入 MCP」**，或执行 `.\WhatHaveIDone.exe --install-mcp`，自动将 `whathaveidone` 写入本机 Claude Code（`~/.claude.json`）、Codex（`~/.codex/config.toml`）与 Antigravity（`~/.gemini/antigravity/mcp_config.json`），保留你原有全部配置。
- **内置 8 个工具**：
  - **只读回忆（自动密钥脱敏）**：`get_current_focus`、`list_topics`、`get_project_briefing`、`search_memory`、`get_session_transcript`
  - **双向回写（跨进程锁 + 浮窗实时热刷新）**：`complete_todo`、`reopen_todo`、`add_todo`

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
├── MainWindow.xaml(.cs)       # 主窗体、主题和事件入口
├── MainWindow.*.cs            # 贴边、同步、话题、卡片、会话、导图及持久化
├── AtomicJson.cs              # 同目录替换、备份恢复与错误提示
├── tests/Regression.csproj    # 无需联网的回归检查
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
