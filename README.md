<div align="center">

<img src="docs/icon.png" width="72" height="72" alt="" />

# WhatHaveIDone

**换个编程助手，接着上次的工作。**

在 Windows 桌面查看 Claude Code、Codex 和 Antigravity 的项目进展，<br/>
勾选下一步，把偏好带到新的会话。

[快速开始](#快速开始)　·　[操作演示](#操作演示)　·　[接入客户端](#接入客户端)　·　[开发与测试](#开发与测试)

<img src="docs/ui-showcase.png" width="100%" alt="左侧浅色浮窗列出照片库的搜索进展和待办，右侧深色浮窗按用途列出不同助手记录的个人偏好" />

<sub>主线与个人偏好 · 使用示例数据渲染的 WPF 界面</sub>

</div>

## 快速开始

在 Windows 上安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，用 PowerShell 运行以下命令。

```powershell
git clone https://github.com/lyu-yx/WhatHaveIDone.git
cd WhatHaveIDone
.\build.ps1
.\release\WhatHaveIDone.exe
```

已有便携包时，保留解压后的目录结构，安装 **.NET 10 Desktop Runtime** 后运行 `WhatHaveIDone.exe`。按 <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>D</kbd> 唤出或收起浮窗。拖动标题栏到屏幕边缘即可停靠。

**先试试会话搜索。** 打开「会话」，输入项目名或一句对话里的关键词。找到记录后，点击卡片尝试回到原来的编程助手。浏览本地记录、手动添加待办和运行离线测试都不需要 API Key。

**需要自动整理时**，设置用户环境变量 `GEMINI_API_KEY`，或在 `%LOCALAPPDATA%\WhatHaveIDone\.env` 中写入 `GEMINI_API_KEY=你的密钥`，重新启动程序。生成摘要、整理主线等功能会将所需片段发送给 Gemini，并消耗模型配额。可在「设置」中关闭后台同步，或打开「手动同步前显示发送摘要预览」。

## 操作演示

假设你用 Claude Code 为照片库建好索引，接下来想用 Codex 验证中英文混合搜索。

| 在哪里 | 可以做什么 |
| --- | --- |
| **主线** | 从话题的「下一步」点 ＋ 加入优先待办。完成后勾选一次，原话题也会更新。 |
| **记忆** | 把“技术说明先给示例”保存在个人偏好中。把“使用 SQLite 建索引”留在照片库项目里。 |
| **导图** | 展开项目和任务分支，滚轮缩放，拖动画布。也可以新建一张独立导图。 |
| **会话** | 按来源或关键词查找建索引时的对话，回看当时的取舍。 |

<details>
<summary><b>观看 9 秒演示</b>　勾选待办、查看偏好、搜索会话</summary>

<p align="center">
  <img src="docs/demo-sidebar.gif" width="444" alt="在照片库项目中勾选混合检索任务，再切换到记忆和会话页搜索记录" />
</p>

</details>

## 接入客户端

1. 在浮窗右上角打开「设置」，点「一键接入 MCP」。这会写入 Claude Code、Codex 和 Antigravity 的客户端配置。按客户端提示重载或重启服务。
2. 如果希望每轮对话自动检查记忆，在仓库根目录用 PowerShell 7 运行 `pwsh -NoProfile -File ./scripts/Install-MemoryHooks.ps1`。Codex 还需要在 `/hooks` 中审核。详见[安装、验证和停用步骤](docs/automatic-memory.md)。
3. 打开「设置 → 记忆与同步」，或运行 `release\WhidMemoryHub.exe`。查看最近一次检查和实际交付的时间。回执表明程序已输出内容，客户端对内容的使用情况需要在会话中确认。

<img src="docs/memory-hub.png" width="100%" alt="客户端活动表示例，列出每个助手的同步状态、检查时间、上次同步和指纹" />

个人偏好可以跨项目使用。项目偏好按工作目录匹配，找不到唯一项目时不提供项目正文。自动读取首次提供快照，后续只交付变化项。跨设备共享需要手动选择私人同步目录，收到的建议在「待核对」中确认后生效。

[更多客户端和设备同步](docs/memory-hub.md) · [记忆架构与验证范围](docs/memory-architecture.md) · [跨助手接力示意](docs/demo-sync.gif)

## 开发与测试

应用使用 WPF 和 .NET 10，无第三方 NuGet 运行时依赖。在仓库根目录执行以下命令。

```powershell
# 离线回归，包括主题、窄窗布局、图标与待办联动
dotnet run --project tests/Regression.csproj -c Release

# 使用虚构记录渲染产品截图，输出到忽略目录
dotnet run --project tests/Regression.csproj -c Release -- --showcase ./release-preview
```

| 目录 | 负责的部分 |
| --- | --- |
| [UI](UI/) · [Assets](Assets/) | 浮窗、方向工作台、同步面板、主题、动效与图标 |
| [Core](Core/) · [Services](Services/) | 话题、导图、数据模型、会话扫描、跳转与模型调用 |
| [Memory](Memory/) · [Mcp](Mcp/) · [Sync](Sync/) | 本地记忆库、增量读取、客户端适配与设备交换 |
| [Directions](Directions/) · [Dreaming](Dreaming/) · [Evidence](Evidence/) · [Context](Context/) | 项目归属、偏好提炼、证据索引与上下文 |
| [scripts](scripts/) · [tests](tests/) · [docs](docs/) | 接入脚本、回归测试与使用说明 |

客户端图标来自 [Lobe Icons](https://github.com/lobehub/lobe-icons)，仅用于标识兼容工具。品牌归各自权利人所有。见[素材来源与许可](Assets/Clients/NOTICE.txt)。
