using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WhatHaveIDone;

/// <summary>
/// Zero-dependency local stdio MCP (Model Context Protocol, JSON-RPC 2.0) server.
/// Allows Claude Code, Codex, and Antigravity to query cross-agent working memory,
/// search local session transcripts, get project handoff briefings, and safely check off / reopen / add todos.
/// Launched via: WhatHaveIDone.exe --mcp
/// </summary>
internal static class McpServer
{
    private const string ServerName = "whathaveidone";
    private const string ServerVersion = "4.0.0-rc.7";

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static int RunStdio(string dataDir)
    {
        using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };

        IReadOnlyList<SessionRecord>? cachedSessions = null;
        DateTime cachedAt = DateTime.MinValue;

        IReadOnlyList<SessionRecord> GetSessions()
        {
            if (cachedSessions is null || (DateTime.UtcNow - cachedAt).TotalSeconds >= 15)
            {
                cachedSessions = SessionReader.Scan().Sessions;
                cachedAt = DateTime.UtcNow;
            }
            return cachedSessions;
        }

        string? line;
        while ((line = input.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;

            // Handle optional Content-Length framing gracefully if a client sends LSP-style headers
            if (trimmed.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(trimmed["Content-Length:".Length..].Trim(), out int len) && len > 0)
                {
                    while (true)
                    {
                        var hdr = input.ReadLine();
                        if (hdr is null || hdr.Length == 0) break;
                    }
                    var buf = new char[len];
                    int read = 0;
                    while (read < len)
                    {
                        int n = input.Read(buf, read, len - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    trimmed = new string(buf, 0, read).Trim();
                    if (trimmed.Length == 0) continue;
                }
                else continue;
            }

            var response = HandleRequestJson(trimmed, dataDir, GetSessions);
            if (response is not null)
            {
                output.WriteLine(response.ToJsonString(CompactJson));
            }
        }
        return 0;
    }

    internal static JsonObject? HandleRequestJson(
        string json,
        string dataDir,
        Func<IReadOnlyList<SessionRecord>>? sessionProvider = null)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (Exception ex)
        {
            return MakeError(null, -32700, "Parse error: " + ex.Message);
        }

        if (root is not JsonObject req)
            return MakeError(null, -32600, "Invalid Request");

        var idNode = req["id"]?.DeepClone();
        var method = req["method"]?.GetValue<string>() ?? "";
        var @params = req["params"] as JsonObject;

        // Notifications have no "id" and must not produce a JSON-RPC response
        if (idNode is null && method.StartsWith("notifications/", StringComparison.Ordinal))
            return null;

        try
        {
            return method switch
            {
                "initialize" => HandleInitialize(idNode, @params),
                "ping" => MakeResult(idNode, new JsonObject()),
                "tools/list" => MakeResult(idNode, BuildToolList()),
                "tools/call" => HandleToolCall(idNode, @params, dataDir, sessionProvider),
                "resources/list" => MakeResult(idNode, new JsonObject { ["resources"] = new JsonArray() }),
                "prompts/list" => MakeResult(idNode, new JsonObject { ["prompts"] = new JsonArray() }),
                _ => idNode is null ? null : MakeError(idNode, -32601, $"Method not found: {method}")
            };
        }
        catch (Exception ex)
        {
            return idNode is null ? null : MakeError(idNode, -32603, GeminiClient.RedactSecrets(ex.Message));
        }
    }

    private static JsonObject HandleInitialize(JsonNode? id, JsonObject? @params)
    {
        var clientVer = @params?["protocolVersion"]?.GetValue<string>();
        var proto = clientVer is "2025-03-26" or "2024-11-05" ? clientVer : "2024-11-05";

        return MakeResult(id, new JsonObject
        {
            ["protocolVersion"] = proto,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false }
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = ServerName,
                ["version"] = ServerVersion
            },
            ["instructions"] =
                "WhatHaveIDone 是用户本机的四层跨 Agent 工作记忆与待办中枢（L4 个人偏好 → L3 场景共识 → L2 任务记忆 → L1 原始会话，聚合 Claude Code、Cage、Codex、Antigravity）。" +
                "开始新任务或需要承接其他 Agent 上下文时，可调用 get_user_preferences / get_current_focus / get_project_briefing / search_memory；" +
                "当你从对话中总结出用户稳定、跨项目的个人偏好或习惯时，可调用 upsert_user_preference 同步更新到 L4 个人偏好层；" +
                "当你替用户完成了某项待办任务并验证通过后，可调用 complete_todo 主动在用户桌面悬浮窗上勾选完成。"
        });
    }

    private static JsonObject BuildToolList()
    {
        var tools = new JsonArray
        {
            MakeToolDef(
                "get_current_focus",
                "获取用户当前的跨窗口核心主线、今日/近期脉络、优先下一步待办与活跃话题目录（轻量低 Token，适合新会话快速对齐全局进度）。",
                new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() }),

            MakeToolDef(
                "list_topics",
                "按分类、关键词或归档状态列出话题的详细背景、已完成事项与下一步目标。",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["category"] = Prop("string", "可选分类过滤：日常工作 | 前沿探索 | 工程开发 | 个人生活"),
                        ["query"] = Prop("string", "可选关键词过滤（匹配标题、摘要、已完成或待办）"),
                        ["includeArchived"] = Prop("boolean", "是否包含已归档话题，默认 false")
                    }
                }),

            MakeToolDef(
                "get_project_briefing",
                "按项目名称或工作目录生成跨 Agent 交接简报（汇总该项目在 Claude / Codex / Antigravity 中的方向目标、锁定决策、已完成成果与未完待办）。",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["project"] = Prop("string", "项目名、话题关键词或工作区目录路径"),
                        ["directionId"] = Prop("string","get_current_focus 返回的场景 ID，与 project 二选一")
                    }
                }),

            MakeToolDef(
                "search_memory",
                "在本机所有 Coding Agent（Claude Code、Cage、Codex、Antigravity）的历史会话中执行零成本全文检索，返回脱敏后的匹配片段与 sessionId。",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["query"] = Prop("string", "检索关键词"),
                        ["agent"] = Prop("string", "可选来源过滤：Claude Code | Claude · Cage | Codex | Antigravity"),
                        ["days"] = Prop("integer", "可选回溯天数，默认 60"),
                        ["limit"] = Prop("integer", "最多返回条数（1-30），默认 10")
                    },
                    ["required"] = new JsonArray("query")
                }),

            MakeToolDef(
                "get_session_transcript",
                "按 sessionId 读取指定历史会话的去噪对话轮次（自动脱敏），用于跨模型无缝接力开发。",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["sessionId"] = Prop("string", "来自 search_memory 或 list_topics 的 sessionId"),
                        ["maxTurns"] = Prop("integer", "最多返回轮次数（1-30），默认 12")
                    },
                    ["required"] = new JsonArray("sessionId")
                }),

            MakeToolDef(
                "complete_todo",
                "回写勾选：将用户桌面悬浮窗中匹配的待办事项（话题下一步目标与/或优先下一步）标记为已完成并实时刷新界面。",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["text"] = Prop("string", "要勾选完成的待办文字（建议来自 get_current_focus 或 list_topics 返回的原文）"),
                        ["topicId"] = Prop("string", "可选：限定在指定 topicId 下匹配，防止误勾其他话题")
                    },
                    ["required"] = new JsonArray("text")
                }),

            MakeToolDef(
                "reopen_todo",
                "取消勾选：将已完成事项退回待办下一步并实时刷新用户桌面悬浮窗。",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["text"] = Prop("string", "要退回待办的已完成事项文字"),
                        ["topicId"] = Prop("string", "可选：限定在指定 topicId 下匹配")
                    },
                    ["required"] = new JsonArray("text")
                }),

            MakeToolDef(
                "add_todo",
                "新增一条待办到指定话题（或优先下一步看板）并实时刷新用户桌面悬浮窗。",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["text"] = Prop("string", "新增的清晰待办内容"),
                        ["topicId"] = Prop("string", "可选：归属的话题 topicId；不填且 pinToPriority=true 时加入优先下一步看板"),
                        ["category"] = Prop("string", "可选分类：日常工作 | 前沿探索 | 工程开发 | 个人生活"),
                        ["pinToPriority"] = Prop("boolean", "是否同时置顶到「优先下一步」看板，默认 false")
                    },
                    ["required"] = new JsonArray("text")
                }),

            MakeToolDef(
                "get_user_preferences",
                "读取 L4 跨端个人偏好（用户在所有 Coding Agent 间共享的编码风格、工作习惯、工具与沟通偏好），支持按分类过滤。",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["category"] = Prop("string", "可选分类过滤：工作习惯 | 编码风格 | 工具与算力 | 沟通偏好"),
                        ["id"] = Prop("string","仅返回指定的共享偏好"),
                        ["includeDisabled"] = Prop("boolean", "兼容参数，仅返回生效共享项")
                    }
                }),

            MakeToolDef("retire_user_preference","提议复核已过时的共享偏好，不会直接退出",
                new JsonObject { ["type"]="object", ["properties"]=new JsonObject {
                    ["id"]=Prop("string","共享偏好 ID"),["reason"]=Prop("string","退出理由") },
                    ["required"]=new JsonArray("id","reason") }),
            MakeToolDef(
                "upsert_user_preference",
                "由 Agent 总结并回写/更新一条 L4 跨端个人偏好（会同步到桌面悬浮窗并可供其他 Agent 读取；已被用户锁定的条目不会被覆盖）。",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["title"] = Prop("string", "简明偏好标题（如：回复风格、GPU 算力默认策略）"),
                        ["rule"] = Prop("string", "具体可执行的偏好规则说明"),
                        ["category"] = Prop("string", "分类：工作习惯 | 编码风格 | 工具与算力 | 沟通偏好，默认 工作习惯"),
                        ["source"] = Prop("string", "总结来源 Agent 名称（如：Claude Code / Codex / Antigravity）")
                    },
                    ["required"] = new JsonArray("title", "rule")
                })
        };

        return new JsonObject { ["tools"] = tools };
    }

    private static JsonObject HandleToolCall(
        JsonNode? id,
        JsonObject? @params,
        string dataDir,
        Func<IReadOnlyList<SessionRecord>>? sessionProvider)
    {
        var name = @params?["name"]?.GetValue<string>() ?? "";
        var args = @params?["arguments"] as JsonObject ?? new JsonObject();

        var (text, isError) = name switch
        {
            "get_current_focus" => ToolGetCurrentFocus(dataDir),
            "list_topics" => ToolListTopics(dataDir, args),
            "get_project_briefing" => ToolGetProjectBriefing(dataDir, args, sessionProvider),
            "search_memory" => ToolSearchMemory(dataDir, args, sessionProvider),
            "get_session_transcript" => ToolGetSessionTranscript(args, sessionProvider),
            "complete_todo" => ToolCompleteTodo(dataDir, args),
            "reopen_todo" => ToolReopenTodo(dataDir, args),
            "add_todo" => ToolAddTodo(dataDir, args),
            "get_user_preferences" => ToolGetUserPreferences(dataDir, args),
            "retire_user_preference" => ToolRetire(dataDir,args),
            "upsert_user_preference" => ToolUpsertUserPreference(dataDir, args),
            _ => ($"Unknown tool: {name}", true)
        };

        return MakeResult(id, new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = text
                }
            },
            ["isError"] = isError
        });
    }

    // ==================== READ / RECALL TOOLS ====================

    private static (string Text, bool IsError) ToolGetCurrentFocus(string dataDir)
    {
        var store = new MemoryStore(dataDir);
        var m = store.ReloadLatest();
        if(m==null)return ("未找到可读的 MemoryV5 快照，请先打开桌面应用", true);
        static string Short(string? value,int max=90)
        {
            var text=DisclosureFilter.Clean(value);
            return text.Length>max?text[..max]+"…":text;
        }
        var shared=m.Work.Preferences.Where(p=>p.Visible).OrderByDescending(p=>p.Locked)
            .ThenByDescending(p=>p.UpdatedAt).ToList();
        var scenes=m.Work.Directions.Where(d=>!d.Dormant).OrderByDescending(d=>d.Progress).ToList();
        var obj = new
        {
            updatedAt = m.UpdatedAt == DateTimeOffset.MinValue ? null : m.UpdatedAt.ToString("yyyy-MM-dd HH:mm"),
            currentFocus = Short(m.CurrentFocus,180),
            priorityTodos = m.PriorityLinks.Where(p=>!p.IsCompleted).Take(8)
                .Select(p=>new { text=Short(p.Text),topicId=p.TopicId,category=PriorityBoard.Category(m,p),userSelected=p.UserSelected }),
            activeTopics = m.Topics.OrderByDescending(t=>t.LastActivity).Take(8)
                .Select(t=>new { topicId=t.TopicId,title=Short(t.Title,48),status=t.Status }),
            scenes = scenes.Take(10).Select(d=>new { id=d.Id,name=Short(d.Name,48),
                summary=Short(m.Topics.FirstOrDefault(t=>t.TopicId==d.LinkedTopicId)?.ContextSummary??d.Goal,60),
                lockedCount=m.Work.Notes.Count(n=>n.DirectionId==d.Id&&n.Locked&&!n.Revoked) }),
            userPreferences=shared.Take(10).Select(p=>new {id=p.Id,title=Short(p.Title,42),category=p.Category,
                rule=p.Rule.Length<=80?Short(p.Rule):null,locked=p.Locked}),
            preferenceCount=shared.Count,sceneCount=scenes.Count,
            truncated=shared.Count>10 || scenes.Count>10 || m.Topics.Count>8 || m.PriorityLinks.Count(p=>!p.IsCompleted)>8,
            details="get_user_preferences(id) / get_project_briefing(directionId) / list_topics",
            archivedCount = m.ArchivedTopics.Count
        };

        return (JsonSerializer.Serialize(obj, CompactJson), false);
    }

    private static (string Text, bool IsError) ToolListTopics(string dataDir, JsonObject args)
    {
        var store = new MemoryStore(dataDir);
        var m = store.Open();
        MemoryEngine.PrepareLoadedMemory(m);

        var category = args["category"]?.GetValue<string>()?.Trim() ?? "";
        var query = args["query"]?.GetValue<string>()?.Trim() ?? "";
        var includeArchived = args["includeArchived"]?.GetValue<bool>() ?? false;

        IEnumerable<TopicThread> pool = includeArchived ? m.Topics.Concat(m.ArchivedTopics) : m.Topics;

        if (!string.IsNullOrWhiteSpace(category))
        {
            pool = pool.Where(t => string.Equals(t.Category, category, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            pool = pool.Where(t =>
                t.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || t.ContextSummary.Contains(query, StringComparison.OrdinalIgnoreCase)
                || t.DoneItems.Any(d => d.Contains(query, StringComparison.OrdinalIgnoreCase))
                || t.NextGoals.Any(g => g.Contains(query, StringComparison.OrdinalIgnoreCase)));
        }

        var items = pool
            .OrderByDescending(t => t.LastActivity)
            .Select(t => new
            {
                topicId = t.TopicId,
                title = SafeText(t.Title),
                category = string.IsNullOrWhiteSpace(t.Category) ? "工程开发" : t.Category,
                status = t.Status,
                archived = t.ArchivedAt.HasValue,
                lastActivity = t.LastActivity.LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
                contextSummary = SafeText(t.ContextSummary),
                doneItems = t.DoneItems.Select(SafeText).ToArray(),
                nextGoals = t.NextGoals.Select(SafeText).ToArray(),
                sources = t.Sources,
                sessionIds = t.SessionIds.Take(8).ToArray()
            })
            .ToArray();

        return (JsonSerializer.Serialize(new { count = items.Length, topics = items }, PrettyJson), false);
    }

    private static (string Text, bool IsError) ToolGetProjectBriefing(
        string dataDir,
        JsonObject args,
        Func<IReadOnlyList<SessionRecord>>? sessionProvider)
    {
        var project = args["project"]?.GetValue<string>()?.Trim() ?? "";
        var directionId=args["directionId"]?.GetValue<string>()?.Trim();
        var m=new MemoryStore(dataDir).ReloadLatest();
        if(m==null)return ("未找到可读的记忆快照",true);
        if(!string.IsNullOrEmpty(directionId))
        {
            var target=m.Work.Directions.FirstOrDefault(d=>d.Id==directionId);
            return target==null?("没有此场景",true):(SceneSyncEngine.Brief(m,target,false),false);
        }
        if (string.IsNullOrWhiteSpace(project))return ("请提供 project 或 directionId", true);
        var sb = new StringBuilder($"# 跨 Agent 项目交接简报：{SafeText(project)}\n");
        var matchedDirs=m.Work.Directions.Where(d=>!d.Dormant &&
            (d.Name.Contains(project,StringComparison.OrdinalIgnoreCase) ||
             d.Goal.Contains(project,StringComparison.OrdinalIgnoreCase) || d.Projects.Contains(project) ||
             (d.CurrentCopy!=null && d.CurrentCopy.Equals(project,StringComparison.OrdinalIgnoreCase) &&
                m.Work.Facts.Any(f=>f.DirectionId==d.Id && f.Path==d.CurrentCopy && f.Shared)))).ToList();
        if(matchedDirs.Count>1)
            return ("请用 directionId 选择场景\n"+string.Join("\n",matchedDirs.Select(d=>d.Id+" "+DisclosureFilter.Clean(d.Name))),false);
        foreach(var d in matchedDirs)sb.AppendLine(SceneSyncEngine.Brief(m,d,false));

        // 2. Match TopicThreads by title/context/goals or linked session WorkingDirectory/ProjectName
        var sessions = sessionProvider is not null ? sessionProvider() : SessionReader.Scan().Sessions;
        var projectSessionIds = new HashSet<string>(
            sessions.Where(s =>
                    s.ProjectName.Contains(project, StringComparison.OrdinalIgnoreCase)
                    || s.WorkingDirectory.Contains(project, StringComparison.OrdinalIgnoreCase)
                    || s.Title.Contains(project, StringComparison.OrdinalIgnoreCase))
                .Select(s => s.Id),
            StringComparer.OrdinalIgnoreCase);

        var matchedTopics = m.Topics
            .Where(t =>
                t.Title.Contains(project, StringComparison.OrdinalIgnoreCase)
                || t.ContextSummary.Contains(project, StringComparison.OrdinalIgnoreCase)
                || t.SessionIds.Any(projectSessionIds.Contains))
            .OrderByDescending(t => t.LastActivity)
            .Take(5)
            .ToList();

        if (matchedTopics.Count > 0)
        {
            sb.AppendLine("\n## 关联主线话题");
            foreach (var t in matchedTopics)
            {
                sb.AppendLine($"\n### [{t.Category}] {SafeText(t.Title)} (`{t.TopicId}` · {t.Status} · {t.LastActivity.LocalDateTime:MM-dd HH:mm})");
                if (!string.IsNullOrWhiteSpace(t.ContextSummary))
                    sb.AppendLine("背景：" + SafeText(t.ContextSummary));
                if (t.DoneItems.Count > 0)
                {
                    sb.AppendLine("已完成：");
                    foreach (var d in t.DoneItems) sb.AppendLine($"- ✓ {SafeText(d)}");
                }
                if (t.NextGoals.Count > 0)
                {
                    sb.AppendLine("待推进下一步：");
                    foreach (var g in t.NextGoals) sb.AppendLine($"- [ ] {SafeText(g)}");
                }
            }
        }

        // 3. Recent sessions touching this project across all agents
        var recentSessions = sessions
            .Where(s => projectSessionIds.Contains(s.Id))
            .OrderByDescending(s => s.LastActivity)
            .Take(6)
            .ToList();

        if (recentSessions.Count > 0)
        {
            sb.AppendLine("\n## 近期关联会话（可用 get_session_transcript 读取详情）");
            foreach (var s in recentSessions)
            {
                sb.AppendLine($"- `{s.Id}` | {s.Source} | {s.LastActivity.LocalDateTime:MM-dd HH:mm} | {SafeText(s.Title)}");
            }
        }

        if (matchedDirs.Count == 0 && matchedTopics.Count == 0 && recentSessions.Count == 0)
        {
            sb.AppendLine("\n未找到与该项目直接匹配的记录。建议先调用 get_current_focus 或 search_memory 查看可用话题与会话。");
        }

        return (sb.ToString().Trim(), false);
    }

    private static (string Text, bool IsError) ToolSearchMemory(
        string dataDir,
        JsonObject args,
        Func<IReadOnlyList<SessionRecord>>? sessionProvider)
    {
        var query = args["query"]?.GetValue<string>()?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(query))
            return ("Missing required parameter: query", true);

        var agentFilter = args["agent"]?.GetValue<string>()?.Trim() ?? "";
        int days = Math.Clamp(args["days"]?.GetValue<int>() ?? 60, 1, 365);
        int limit = Math.Clamp(args["limit"]?.GetValue<int>() ?? 10, 1, 30);
        var cutoff = DateTimeOffset.Now.AddDays(-days);

        var sessions = sessionProvider is not null ? sessionProvider() : SessionReader.Scan().Sessions;
        var hits = new List<object>();

        foreach (var s in sessions.OrderByDescending(x => x.LastActivity))
        {
            if (s.LastActivity < cutoff) continue;
            if (!string.IsNullOrWhiteSpace(agentFilter)
                && !s.Source.Contains(agentFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            var matchedMsg = s.Messages
                .LastOrDefault(msg => msg.Text.Contains(query, StringComparison.OrdinalIgnoreCase));
            bool metaHit = s.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                           || s.ProjectName.Contains(query, StringComparison.OrdinalIgnoreCase)
                           || s.RecentSnippet.Contains(query, StringComparison.OrdinalIgnoreCase);

            if (matchedMsg is null && !metaHit) continue;

            var excerpt = matchedMsg is not null
                ? ExtractWindow(matchedMsg.Text, query, 260)
                : s.RecentSnippet;

            hits.Add(new
            {
                sessionId = s.Id,
                source = s.Source,
                project = SafeText(s.ProjectName),
                title = SafeText(s.Title),
                when = (matchedMsg?.When ?? s.LastActivity).LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
                role = matchedMsg?.Role ?? "summary",
                excerpt = DisclosureFilter.Clean(excerpt)
            });

            if (hits.Count >= limit) break;
        }

        return (JsonSerializer.Serialize(new { query, count = hits.Count, hits }, PrettyJson), false);
    }

    private static (string Text, bool IsError) ToolGetSessionTranscript(
        JsonObject args,
        Func<IReadOnlyList<SessionRecord>>? sessionProvider)
    {
        var sessionId = args["sessionId"]?.GetValue<string>()?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(sessionId))
            return ("Missing required parameter: sessionId", true);

        int maxTurns = Math.Clamp(args["maxTurns"]?.GetValue<int>() ?? 12, 1, 30);
        var sessions = sessionProvider is not null ? sessionProvider() : SessionReader.Scan().Sessions;
        var session = sessions.FirstOrDefault(s =>
            string.Equals(s.Id, sessionId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.RawSessionId, sessionId, StringComparison.OrdinalIgnoreCase));

        if (session is null)
            return ($"Session not found: {sessionId}", true);

        var selected = session.Messages.TakeLast(maxTurns).Select(m => new
        {
            role = m.Role,
            when = m.When.LocalDateTime.ToString("MM-dd HH:mm"),
            text = DisclosureFilter.Clean(m.Text.Length > 900 ? m.Text[..899] + "…" : m.Text)
        }).ToArray();

        var result = new
        {
            sessionId = session.Id,
            source = session.Source,
            project = SafeText(session.ProjectName),
            title = SafeText(session.Title),
            lastActivity = session.LastActivity.LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
            totalMessages = session.MessageCount,
            turns = selected
        };

        return (JsonSerializer.Serialize(result, PrettyJson), false);
    }

    // ==================== SAFE WRITE-BACK TOOLS ====================

    private static (string Text, bool IsError) ToolCompleteTodo(string dataDir, JsonObject args)
    {
        var text = args["text"]?.GetValue<string>()?.Trim() ?? "";
        var topicId = args["topicId"]?.GetValue<string>()?.Trim() ?? "";
        if (text.Length < 2)
            return ("待办描述过短，请提供更具体的待办文字。", true);

        var store = new MemoryStore(dataDir);
        var m = store.Open();
        if (store.ReadOnly)
            return ($"本地记忆当前处于只读保护模式，无法写入：{store.Warning}", true);

        MemoryEngine.PrepareLoadedMemory(m);

        var affectedTopics = new List<string>();
        bool changed = false;

        // 1. Match inside Topics.NextGoals
        IEnumerable<TopicThread> candidateTopics = string.IsNullOrWhiteSpace(topicId)
            ? m.Topics
            : m.Topics.Where(t => string.Equals(t.TopicId, topicId, StringComparison.OrdinalIgnoreCase));

        foreach (var topic in candidateTopics)
        {
            var matchedGoal = FindBestPendingMatch(topic.NextGoals, text);
            if (matchedGoal is not null)
            {
                MemoryEngine.CompleteTopicGoal(m, topic, matchedGoal);
                affectedTopics.Add($"{topic.Title}: {matchedGoal}");
                changed = true;
                if (!string.IsNullOrWhiteSpace(topicId)) break;
            }
        }

        // 2. Match standalone / user-selected PriorityLinks
        var matchedLink = m.PriorityLinks.FirstOrDefault(p =>
            !p.IsCompleted
            && (string.IsNullOrWhiteSpace(topicId) || string.Equals(p.TopicId, topicId, StringComparison.OrdinalIgnoreCase))
            && (MemoryEngine.IsSameStepText(p.Text, text) || p.Text.Contains(text, StringComparison.OrdinalIgnoreCase)));

        if (matchedLink is not null)
        {
            var linkedTopic = MemoryEngine.CompletePriorityLink(m, matchedLink);
            if (linkedTopic is not null && !affectedTopics.Any(a => a.StartsWith(linkedTopic.Title + ":", StringComparison.Ordinal)))
                affectedTopics.Add($"{linkedTopic.Title}: {matchedLink.Text}");
            else if (linkedTopic is null)
                affectedTopics.Add($"优先下一步: {matchedLink.Text}");
            changed = true;
        }

        if (!changed)
        {
            return ($"未在当前未完成待办中找到与「{text}」匹配的条目。请先调用 get_current_focus 或 list_topics 核对精确待办文字。", true);
        }

        PriorityBoard.Update(m);
        m.Work.Audit.Add($"{DateTime.Now:g} · MCP 勾选完成：{SafeText(text)}");
        m.UpdatedAt = DateTimeOffset.Now;

        if (!store.Save(m))
            return ($"保存失败：{store.Warning}", true);

        MemoryStore.NotifyExternalChange();
        return (JsonSerializer.Serialize(new
        {
            status = "completed",
            matched = affectedTopics,
            message = "已成功勾选完成并同步至 WhatHaveIDone 桌面悬浮窗。"
        }, PrettyJson), false);
    }

    private static (string Text, bool IsError) ToolReopenTodo(string dataDir, JsonObject args)
    {
        var text = args["text"]?.GetValue<string>()?.Trim() ?? "";
        var topicId = args["topicId"]?.GetValue<string>()?.Trim() ?? "";
        if (text.Length < 2)
            return ("请提供要退回待办的事项文字。", true);

        var store = new MemoryStore(dataDir);
        var m = store.Open();
        if (store.ReadOnly)
            return ($"本地记忆当前处于只读保护模式，无法写入：{store.Warning}", true);

        MemoryEngine.PrepareLoadedMemory(m);

        var reopened = new List<string>();
        bool changed = false;

        IEnumerable<TopicThread> candidateTopics = string.IsNullOrWhiteSpace(topicId)
            ? m.Topics
            : m.Topics.Where(t => string.Equals(t.TopicId, topicId, StringComparison.OrdinalIgnoreCase));

        foreach (var topic in candidateTopics)
        {
            var matchedDone = FindBestPendingMatch(topic.DoneItems, text);
            if (matchedDone is not null)
            {
                MemoryEngine.ReopenTopicDoneItem(m, topic, matchedDone);
                reopened.Add($"{topic.Title}: {matchedDone}");
                changed = true;
                if (!string.IsNullOrWhiteSpace(topicId)) break;
            }
        }

        var matchedLink = m.PriorityLinks.FirstOrDefault(p =>
            p.IsCompleted
            && (string.IsNullOrWhiteSpace(topicId) || string.Equals(p.TopicId, topicId, StringComparison.OrdinalIgnoreCase))
            && (MemoryEngine.IsSameStepText(p.Text, text) || p.Text.Contains(text, StringComparison.OrdinalIgnoreCase)));

        if (matchedLink is not null)
        {
            MemoryEngine.ReopenPriorityLink(m, matchedLink);
            if (reopened.Count == 0) reopened.Add($"优先下一步: {matchedLink.Text}");
            changed = true;
        }

        if (!changed)
            return ($"未在已完成列表中找到与「{text}」匹配的条目。", true);

        PriorityBoard.Update(m);
        m.Work.Audit.Add($"{DateTime.Now:g} · MCP 退回待办：{SafeText(text)}");
        m.UpdatedAt = DateTimeOffset.Now;

        if (!store.Save(m))
            return ($"保存失败：{store.Warning}", true);

        MemoryStore.NotifyExternalChange();
        return (JsonSerializer.Serialize(new
        {
            status = "reopened",
            reopened,
            message = "已取消完成并退回待办，已同步至 WhatHaveIDone 桌面悬浮窗。"
        }, PrettyJson), false);
    }

    private static (string Text, bool IsError) ToolAddTodo(string dataDir, JsonObject args)
    {
        var text = args["text"]?.GetValue<string>()?.Trim() ?? "";
        var topicId = args["topicId"]?.GetValue<string>()?.Trim() ?? "";
        var category = args["category"]?.GetValue<string>()?.Trim() ?? "";
        bool pinToPriority = args["pinToPriority"]?.GetValue<bool>() ?? false;

        if (text.Length < 3)
            return ("待办内容过短，请至少提供 3 个字符的清晰任务描述。", true);

        var store = new MemoryStore(dataDir);
        var m = store.Open();
        if (store.ReadOnly)
            return ($"本地记忆当前处于只读保护模式，无法写入：{store.Warning}", true);

        MemoryEngine.PrepareLoadedMemory(m);

        TopicThread? targetTopic = null;
        if (!string.IsNullOrWhiteSpace(topicId))
        {
            targetTopic = m.Topics.FirstOrDefault(t => string.Equals(t.TopicId, topicId, StringComparison.OrdinalIgnoreCase));
            if (targetTopic is null)
                return ($"未找到指定 topicId：{topicId}", true);
        }

        string effectiveCategory = !string.IsNullOrWhiteSpace(category)
            ? SessionReader.NormalizeCategory(category, text)
            : (targetTopic?.Category is { Length: > 0 } tc ? tc : SessionReader.InferCategory(text));

        if (targetTopic is not null)
        {
            if (!targetTopic.NextGoals.Any(g => MemoryEngine.IsSameStepText(g, text)))
                targetTopic.NextGoals.Insert(0, text);
            if (targetTopic.Status == "已告一段落")
                targetTopic.Status = "进行中";
            targetTopic.LastActivity = DateTimeOffset.Now;
        }
        else
        {
            pinToPriority = true;
        }

        if (pinToPriority)
        {
            PriorityBoard.Add(m, text, effectiveCategory, targetTopic?.TopicId ?? "");
        }
        else
        {
            PriorityBoard.Update(m);
        }

        m.Work.Audit.Add($"{DateTime.Now:g} · MCP 新增待办：{SafeText(text)}");
        m.UpdatedAt = DateTimeOffset.Now;

        if (!store.Save(m))
            return ($"保存失败：{store.Warning}", true);

        MemoryStore.NotifyExternalChange();
        return (JsonSerializer.Serialize(new
        {
            status = "added",
            text,
            topicId = targetTopic?.TopicId ?? "",
            topicTitle = targetTopic?.Title ?? "",
            category = effectiveCategory,
            pinnedToPriority = pinToPriority,
            message = "已成功添加待办并同步至 WhatHaveIDone 桌面悬浮窗。"
        }, PrettyJson), false);
    }

    // ==================== L4 CROSS-AGENT PREFERENCE TOOLS ====================

    private static (string Text, bool IsError) ToolGetUserPreferences(string dataDir, JsonObject args)
    {
        var category = args["category"]?.GetValue<string>()?.Trim() ?? "";
        string? id = args["id"]?.GetValue<string>();

        var store = new MemoryStore(dataDir);
        var m = store.ReloadLatest();
        if(m==null)return ("未找到可读的记忆快照",true);
        var filtered = m.Work.Preferences
            .Where(p => p.Visible && (string.IsNullOrEmpty(id)||id==p.Id)
                        && !string.IsNullOrWhiteSpace(p.Title)
                        && !string.IsNullOrWhiteSpace(p.Rule))
            .Where(p => string.IsNullOrWhiteSpace(category)
                        || string.Equals(p.Category, category, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.Locked)
            .ThenByDescending(p => p.UpdatedAt).ToArray();
        var items = filtered.Select(p => new
            {
                id = p.Id,
                category = string.IsNullOrWhiteSpace(p.Category) ? "工作习惯" : p.Category,
                title = SafeText(p.Title),
                rule = SafeText(p.Rule),
                source = string.IsNullOrWhiteSpace(p.Source) ? "本人" : p.Source,
                enabled = p.Enabled,
                locked = p.Locked,
                updatedAt = p.UpdatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm")
            })
            .ToArray();

        var obj = new
        {
            layer = "L4 · 个人偏好",
            count = items.Length,
            preferences = items,
            markdown = PreferenceDistributor.BuildMarkdownBlock(filtered)
        };
        return (JsonSerializer.Serialize(obj, PrettyJson), false);
    }

    private static (string Text,bool IsError) ToolRetire(string dataDir,JsonObject args)
    {
        var store=new MemoryStore(dataDir);
        var doc=store.ReloadLatest();
        var id=args["id"]?.GetValue<string>();
        var reason=DisclosureFilter.Clean(args["reason"]?.GetValue<string>()).Trim();
        var p=doc?.Work.Preferences.FirstOrDefault(x=>x.Id==id && x.Visible);
        if(doc==null || p==null || reason.Length is <2 or >250 || p.Locked)return ("找不到可复核偏好、已锁定或理由无效",true);
        if(PreferenceService.SuggestExit(p,reason))
        {
            if(!store.Save(doc))return ("未保存，请重试",true);
            MemoryStore.NotifyExternalChange();
        }
        return ("已提交退出复核，用户确认前仍生效",false);
    }

    private static (string Text, bool IsError) ToolUpsertUserPreference(string dataDir, JsonObject args)
    {
        var title = SafeText(args["title"]?.GetValue<string>());
        var rule = SafeText(args["rule"]?.GetValue<string>());
        var rawCat = args["category"]?.GetValue<string>()?.Trim() ?? "";
        var rawSource = SafeText(args["source"]?.GetValue<string>());

        if (title.Length < 2 || rule.Length < 4)
            return ("请提供清晰的偏好标题（≥2字）与具体规则内容（≥4字）。", true);

        string category = rawCat is "工作习惯" or "编码风格" or "工具与算力" or "沟通偏好"
            ? rawCat
            : "工作习惯";
        string source = string.IsNullOrWhiteSpace(rawSource) ? "Agent 总结" : rawSource;

        var store = new MemoryStore(dataDir);
        var m = store.Open();
        if (store.ReadOnly)
            return ($"本地记忆当前处于只读保护模式，无法写入：{store.Warning}", true);

        var existing = m.Work.Preferences.FirstOrDefault(p =>
            string.Equals(p.Title.Trim(), title, StringComparison.OrdinalIgnoreCase));

        string action;
        if (existing is not null)
        {
            if (!existing.Visible || existing.OriginKey!=null || existing.State!=PreferenceState.Active ||
                m.Work.Preferences.Count(p=>string.Equals(p.Title.Trim(),title,StringComparison.OrdinalIgnoreCase))!=1)
                return ("请在桌面端核对偏好状态与来源",true);
            if (existing.Locked)
                return ($"L4 偏好「{existing.Title}」已被用户锁定，无法被 Agent 覆盖。", true);
            existing.Rule = rule;
            existing.Category = category;
            existing.Source = source;
            existing.Enabled = true;
            existing.UpdatedAt = DateTimeOffset.Now;
            action = "updated";
        }
        else
        {
            existing = new UserPreference
            {
                Category = category,
                Title = title,
                Rule = rule,
                Source = source,
                Enabled = true,
                Locked = false,
                UpdatedAt = DateTimeOffset.Now
            };
            m.Work.Preferences.Insert(0, existing);
            action = "created";
        }

        m.Work.Audit.Add($"{DateTime.Now:g} · MCP({source}) {(action == "created" ? "新增" : "更新")} L4 偏好：{title}");
        m.UpdatedAt = DateTimeOffset.Now;

        if (!store.Save(m))
            return ($"保存失败：{store.Warning}", true);

        MemoryStore.NotifyExternalChange();
        return (JsonSerializer.Serialize(new
        {
            status = action,
            id = existing.Id,
            category = existing.Category,
            title = existing.Title,
            rule = existing.Rule,
            source = existing.Source,
            message = $"已{(action == "created" ? "收录" : "更新")}到 L4 个人偏好层并实时同步至桌面悬浮窗。"
        }, PrettyJson), false);
    }

    // ==================== HELPERS ====================

    private static string? FindBestPendingMatch(IReadOnlyList<string> list, string query)
    {
        if (list.Count == 0) return null;
        // 1. Exact match (case-insensitive)
        var exact = list.FirstOrDefault(x => string.Equals(x.Trim(), query.Trim(), StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        // 2. Semantic / normalized key match
        var same = list.FirstOrDefault(x => MemoryEngine.IsSameStepText(x, query));
        if (same is not null) return same;
        // 3. Unique substring containment when query is specific enough (>= 5 chars)
        if (query.Length >= 5)
        {
            var subs = list.Where(x => x.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
            if (subs.Count == 1) return subs[0];
        }
        return null;
    }

    private static string ExtractWindow(string text, string query, int maxChars)
    {
        if (text.Length <= maxChars) return text;
        int idx = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return text[..(maxChars - 1)] + "…";
        int start = Math.Max(0, idx - maxChars / 3);
        int len = Math.Min(maxChars, text.Length - start);
        var slice = text.Substring(start, len).Trim();
        return (start > 0 ? "…" : "") + slice + (start + len < text.Length ? "…" : "");
    }

    private static string SafeText(string? value) => GeminiClient.RedactSecrets(value ?? "").Trim();

    private static JsonObject MakeToolDef(string name, string description, JsonObject inputSchema) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = inputSchema
    };

    private static JsonObject Prop(string type, string description) => new()
    {
        ["type"] = type,
        ["description"] = description
    };

    private static JsonObject MakeResult(JsonNode? id, JsonNode result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["result"] = result
    };

    private static JsonObject MakeError(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message
        }
    };
}
