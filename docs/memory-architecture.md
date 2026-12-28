# 跨客户端记忆管理开发计划

当前进度与实际限制见[管理面板与设备交换说明](memory-hub.md)。

## 使用场景与边界

用户在一个客户端修改工作习惯，下一次在另一客户端处理同一项目时能看到最新偏好。正在进行的对话只接收变化项，切换目录时替换原来的项目上下文。数据以本机 MemoryV5 为准。自动读取不授予执行命令、修改文件或替用户作决定的权限。

当前版本覆盖同一 Windows 用户下的多个客户端。客户端原生历史需经过已有导入、归属和共享筛选后才进入共享层。切换模型是否保留上下文取决于客户端。虚拟机、另一台电脑、另一个用户账户都有独立的数据边界。

## 交付顺序与验收

| 阶段 | 实现 | 验收条件 | 状态 |
|---|---|---|---|
| 1 统一读取 | MemoryFocus 按目录、会话归属和可见性生成 FocusSnapshot | 同一库、同一范围返回相同共享数据。未匹配或歧义时不输出项目正文 | 已实现 |
| 2 增量计算 | MemoryDelivery 比较存储代次、作用域和逐条摘要 | 首次快照、无变化静默、撤销共享带删除 ID、丢失响应可恢复 | 已实现 |
| 3 客户端适配 | MemoryAdapter 解析五种客户端输入，按协议包装核心返回值 | 五端与 MCP 对同一次变更给出相同的版本和内容 | 已通过程序级测试 |
| 4 写入与退出 | PreferenceService 检查个人偏好版本、重复标题、锁定及人工维护状态 | 旧版本写入被拒绝，退出需复核，用户保留决定权 | 已实现，旧调用可不传版本 |
| 5 客户端实机验证 | 在用户选择的客户端启用钩子，检查权限、缓存、重新打开会话及上下文压缩 | 普通提示无需提及 MCP。前后两次普通输入只在有变化时带入记忆 | 待逐端验收 |
| 6 Cage 和跨设备 | Cage 显式回传和私人目录交换，人工采纳外部偏好 | 没有明确授权时不跨设备复制。两端离线修改同一记录后先显示差异 | 已通过隔离测试，待实机验收 |

## 数据路径

```text
客户端事件 → MemoryAdapter → MemoryRequest ─┐
通用 MCP get_memory_changes ────────────────┴→ MemoryDelivery → MemoryFocus → MemoryV5
MCP get_current_focus ───────────────────────────────────────→ MemoryFocus
MCP upsert_user_preference → PreferenceService → MemoryStore.Save → 通知桌面
```

1. 适配器只读事件名、会话、目录、子代理和索引定位信息。Cursor 多根工作区直接跳过。客户端给出的提示正文、工具结果不进入游标。
2. 先匹配最长目录根。只有该范围内已有会话索引能唯一指向一个项目时才消除歧义。个人偏好按共享、启用和退出状态过滤，项目内容继续遵循副本与分组规则。
3. 对话首次接收 snapshot。之后只有存储指针或排除记录发生变化才重算内容。个人偏好按稳定 ID 更新，项目简报和待办按内容分行，改写时表现为删除旧行并加入新行。无关保存不产生新上下文。
4. 消息写入标准输出后更新游标。原生钩子无法确认客户端最终采纳了输出。若上下文被清空，可通过 get_current_focus 重读，或在通用接口中省略 since。过期游标在新会话建立时清理，期限 30 天。清理不触碰用户记忆。
5. 个人偏好使用 revision 检查单条写入，整个文件由存储层检查保存代次。需要保留冲突内容时先重读并向用户说明差异。旧客户端省略 expectedRevision 时不会获得单条版本保护。
6. 45 天未更新的主动偏好满足现有过期候选条件之一。锁定项不参与。提出退出后仍可读取，用户确认退出才停止后续共享。原对话中已收到的文字无法撤回。

## 客户端能力

| 客户端 | 事件 | 结果字段与局限 |
|---|---|---|
| [Codex](https://developers.openai.com/codex/hooks/) | UserPromptSubmit | hookSpecificOutput.additionalContext。需要审核信任 |
| [Claude Code](https://code.claude.com/docs/en/hooks) | UserPromptSubmit | hookSpecificOutput.additionalContext。本机规则与 Cage 分离 |
| [Antigravity](https://antigravity.google/docs/hooks/) | PreInvocation | injectSteps。一个用户回合可能检查多次 |
| [Gemini CLI](https://geminicli.com/docs/hooks/reference/) | BeforeAgent | hookSpecificOutput.additionalContext。当轮有效，不承诺客户端在以后各轮保留初始快照 |
| [Cursor](https://cursor.com/docs/agent/hooks) | sessionStart、postToolUse | additional_context。没有工具调用的连续对话可能延迟到下一次工具完成 |
| 其他 MCP 客户端 | get_memory_changes | 客户端自行触发，并按会话维护上次已应用的版本 |

新增适配器需实现 Decode 和 Encode，注册到 MemoryAdapter，增加安装描述和协议测试。支持已有输入格式的客户端可复用 Prompt 适配器。只支持 MCP 的客户端可以直接按下节协议读取。

## 通用接口

调用 get_memory_changes 的工具参数示例

```json
{"cwd":"D:/Work/Example","sessionId":"editor-a/session-42"}
```

首次调用不传 since，收到 snapshot 后用 upsert 替换当前工作集。保存响应中的 version。后续把它作为 since 原样传回。收到 delta 时先移除 remove 中的 ID，再合入 upsert。收到 unchanged 不修改工作集。只有应用成功才保存新版本。不同会话使用独立 ID，不能将对话正文当作 ID。工作目录变化、游标丢失或版本不一致时自动重发快照。

get_user_preferences 与 get_current_focus 返回的个人偏好包含 revision。更新同名偏好时将该值传给 upsert_user_preference 的 expectedRevision，仅新建时传 new。这个值和会话 version 用途不同。当前冲突检查不覆盖所有项目事实或原生文件编辑。

## 开发与回归

在仓库根目录使用 PowerShell 7，.NET 10 Windows Desktop 和 Python 3。

```powershell
dotnet run --project tests/Regression.csproj -c Release
dotnet publish WhatHaveIDone.csproj -c Release -o release-memory-adapters
python tests/memory_transport.py
./tests/InstallHooks.Tests.ps1
```

测试分别覆盖业务逻辑、发布版标准输入输出和临时用户配置。安装测试需使用不含空格及 shell 特殊字符的临时目录。安装与停用见[操作说明](automatic-memory.md)。
