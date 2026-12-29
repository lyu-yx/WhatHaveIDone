# 自动读取共享记忆

执行 `WhatHaveIDone.exe --enable-auto-memory` 可在当前 Windows 用户的 Codex、Claude Code 和 Antigravity 规则文件中写入 FOCUS 标记块。先通过「一键接入 MCP」注册服务。命令不会把个人偏好正文放进这三个规则文件。保留标记外的手写内容，遇到损坏的标记则跳过该文件并返回失败。

新会话开始项目任务、切换目录或接手工作时，规则要求 Agent 用真实工作目录调用 `get_current_focus`。同一任务不反复读取。项目匹配不唯一时只参考个人偏好。能否自动执行取决于客户端是否加载全局规则、是否允许调用工具，以及模型是否遵循规则。规则不授权后台写入。

如需关闭，删除对应文件中从 `<!-- WHATHAVEIDONE:FOCUS:START -->` 到 `<!-- WHATHAVEIDONE:FOCUS:END -->` 的整段。原有 L4 分发标记独立维护。

## Antigravity 连接恢复

发布目录需要同时保留 `WhidMcpBridge.exe`、`WhatHaveIDone.exe` 和配套的 DLL、运行时配置。Antigravity 使用 `WhidMcpBridge.exe --mcp-bridge`，其他本机客户端继续使用 `WhatHaveIDone.exe --mcp`。修改配置后在 Plugins → Installed → MCP Servers 中重启 whathaveidone。

桥接程序管理标准输入输出连接，首次调用工具时启动工作进程。工作进程退出后，下次调用会重新启动。中途中断的只读查询最多重试一次，写入状态不明时先核对记录。客户端若关闭桥接程序本身，仍需由客户端重新连接。验证时实际调用工具，不能只看 Ready 标识。

## Cage 内的 Claude Code

新版支持显式回传，详见[记忆与同步](memory-hub.md)。

在 Windows 的 `%LOCALAPPDATA%\WhatHaveIDone\cage-memory-target.txt` 中指定一个本机 Cage 虚拟机目录名，重启桥接程序后生效。桥接程序运行时每分钟检查一次，仅连接已在线的指定本机虚拟机，不主动开机。需要 Cage 的本机 SSH 配置和虚拟机内的 Python 3。

仅向虚拟机用户现有的 `~/.claude` 及 `~/.local/share/{workbench,cage}/claude-accounts/*/config` 中的 CLAUDE.md 写入共享个人偏好。该虚拟机的各个现有账号使用同一份经过过滤的偏好。项目进度、会话正文和 MCP 写入工具不随此通道同步。离线期间保留上次同步的内容，恢复后更新。新会话读取更新后的规则。

删除目标文件可停止后续同步。要清除虚拟机里已有的副本，还需在相应 CLAUDE.md 中移除 WHATHAVEIDONE:L4-PREFERENCES 标记块。

## 每轮增量检查

在仓库根目录或解压后的便携包根目录使用 PowerShell 7。源码版先执行 `.\build.ps1`。脚本优先取根目录的程序，其次查找 `release` 和 `bin/Release/net10.0-windows`。可用 `-Build` 指定目录。目标用户目录含空格或不支持的字符时，脚本会在修改前停止。

```powershell
pwsh -NoProfile -File ./scripts/Install-MemoryHooks.ps1
```

* Codex 使用 ~/.codex/hooks.json 的 UserPromptSubmit。新定义须由用户在 Codex CLI 的 /hooks 中审核并信任。
* 本机 Claude Code 使用 ~/.claude/settings.json 的 UserPromptSubmit。
* Antigravity 使用 ~/.gemini/config/hooks.json 的 PreInvocation。同一回合多次调用模型时也会检查，未变时输出空对象。
* Cage 独立运行。上述 Windows 命令不会在虚拟机中注册钩子，Cage 仍使用上面的个人偏好同步。

安装后在新会话中验证。如果客户端提示审核配置，请先核对命令指向当前用户的 PromptHook/WhidMemoryHook.exe。要停用，移除对应 JSON 里的这一条命令或 whathaveidone-memory 块，保留其他工具。全局规则中的 MCP 读取仍可独立使用。

每次消息到达时，程序读取客户端传入的会话标识与 cwd。第一轮发送 snapshot，后续检查 current.json 及排除记录变化。仅在存储变化时重新计算可见记录摘要。内容未变时只返回 {}，变化时发出 delta，upsert 包含新增及更新记录，remove 包含停止生效的记录 ID。版本是可见内容的指纹，不代表修改次数。版本检查不需要启动 MCP，也不调用模型。缓存位于 MemoryV5/hook-cursors-v1，包含散列和记录 ID，不存储用户消息及记忆正文。

切换目录重发快照。同目录的多个项目仅在当前会话能唯一定位时使用项目进度，否则只带个人偏好。没有可靠 cwd 或会话标识时跳过注入。已发到对话中的旧内容不能撤回，remove 仅通知模型不再采用该项。上下文压缩丢失早先快照时，可以用 get_current_focus 重新获取。

## 五端适配版本

用 PowerShell 7 在源码目录构建后执行。独立压缩包可直接将 -Build 指向解压后的程序目录。默认选择 codex、claude、antigravity。下面的命令演示如何单独管理新增的两个客户端。

```powershell
./scripts/Install-MemoryHooks.ps1 -Mode Check -Clients gemini,cursor
./scripts/Install-MemoryHooks.ps1 -Mode Install -Clients gemini,cursor -Build ./release
./scripts/Install-MemoryHooks.ps1 -Mode Remove -Clients gemini,cursor
```

Check 列出待改配置路径及程序是否存在，不检查客户端是否信任或实际触发。Install 更新共用的钩子程序，仅合并所选客户端的事件配置。Remove 移除该程序的对应命令，保留其他事件、共享程序、既有全局规则和记忆库。安装前预检格式，逐文件写入并备份原文件为 .whid-hooks.bak。修改多文件时若中途失败，可复查并重试。该脚本不改 MCP 注册。使用新工具 get_memory_changes 需让客户端指向本版程序并重启对应 MCP 服务。旧版 MCP 可与新版钩子共存。

完整的[开发阶段与客户端协议](memory-architecture.md)包含 Gemini CLI 当轮上下文的限制、Cursor 的工具事件和版本冲突处理。
