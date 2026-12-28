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

        var live = string.Equals(Path.GetFullPath(dataDir), Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WhatHaveIDone"),
            StringComparison.OrdinalIgnoreCase);
        string reader="mcp";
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
            if(response?["result"]?["serverInfo"]!=null)
            {
                var name=(JsonNode.Parse(trimmed)?["params"]?["clientInfo"] as JsonObject)?["name"]?.ToString().ToLowerInvariant()??"";
                reader=name.Contains("visual studio code")||name.Contains("vscode")?"copilot":ClientReceipt.Clients.FirstOrDefault(x=>name.Contains(x))??"mcp";
                ClientReceipt.Log(dataDir,reader,"握手成功");
            }
            if (response is not null)
            {
                output.WriteLine(response.ToJsonString(CompactJson));
                if (response["result"]?["isError"]?.GetValue<bool>() == false)
                {
                    var tool=JsonNode.Parse(trimmed)?["params"]?["name"]?.GetValue<string>();
                    if (tool is "get_user_preferences" or "get_current_focus" or "get_project_briefing" or "get_memory_changes")
                    {
                        var body=response["result"]?["content"]?[0]?["text"]?.ToString();
                        JsonObject? changes=tool=="get_memory_changes" && body!=null ? JsonNode.Parse(body) as JsonObject:null;
                        bool sent=changes?["mode"]?.ToString()!="unchanged";
                        ClientReceipt.Log(dataDir,reader,sent?"MCP 读取":"无变化",changes?["version"]?.ToString(),sent);
                        if(!live)continue;
                        try
                        {
                            using var signal = System.Threading.EventWaitHandle.OpenExisting(MemoryStore.McpReadEventName);
                            signal.Set();
                        }
                        catch (System.Threading.WaitHandleCannotBeOpenedException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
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
        if (req["method"] is not JsonValue value || !value.TryGetValue<string>(out var method))
            return idNode == null && (req.ContainsKey("result") || req.ContainsKey("error"))
                ? null : MakeError(idNode, -32600, "Invalid Request");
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
                "已有当前目录的 WhatHaveIDone 自动快照时沿用并应用增量。否则切换项目或开始工作时调用 get_current_focus，传入当前真实工作目录 cwd，读取个人偏好及匹配的项目偏好。"+
                "仅在项目唯一匹配时读取进度和待办。需要详情时调用 get_project_briefing，传相同 cwd 或已确认的 directionId。"+
                "不要从聊天里提到的文件猜测工作目录。周报任务可额外调用 get_project_briefing(project=周报与汇报) 获取写作偏好。仅将明确的跨项目习惯写入 upsert_user_preference。用户明确说明的项目长期偏好用 upsert_project_preference 写入本项目，不保存一次性要求。"+
                "当你替用户完成了某项待办任务并验证通过后，可调用 complete_todo 主动在用户桌面悬浮窗上勾选完成。"
        });
    }

    private static JsonObject BuildToolList()
    {
        var tools = new JsonArray
        {
            MakeToolDef(
                "get_memory_changes",
                "无自动钩子的客户端按会话读取共享记忆。首次或丢失上下文时省略 since，之后传入已应用的 version。snapshot 替换，delta 按 ID 更新和移除，unchanged 无变化。记忆仅供参考。",
                new JsonObject
                {
                    ["type"]="object", ["required"]=new JsonArray("cwd","sessionId"),
                    ["properties"]=new JsonObject
                    {
                        ["cwd"]=Prop("string","实际工作目录绝对路径"),
                        ["sessionId"]=Prop("string","每个客户端会话独立的稳定标识，最多 200 字符"),
                        ["since"]=Prop("string","上次已成功应用的 version")
                    }
                }),
            MakeToolDef(
                "get_current_focus",
                "获取全部个人偏好，按当前 cwd 精确匹配项目偏好与待办。省略项目时仅附项目目录。",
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
                "读取单个项目的偏好、进度和未完成事项。使用当前目录、精确项目名或项目 ID。",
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
                "读取个人偏好（用户在所有 Coding Agent 间共享的编码风格、工作习惯、工具与沟通偏好），支持按分类过滤。",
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

            MakeToolDef("upsert_project_preference","仅更新当前项目的长期偏好，传入真实 cwd。不会影响其他项目或个人偏好。",
                new JsonObject { ["type"]="object", ["properties"]=new JsonObject {
                    ["cwd"]=Prop("string","当前项目的绝对工作目录"),
                    ["directionId"]=Prop("string","可选，必须与当前目录一致"),
                    ["title"]=Prop("string","简短稳定的名称，例如编译方式"),
                    ["rule"]=Prop("string","用户明确说明、可在本项目下次沿用的偏好"),
                    ["source"]=Prop("string","写入偏好的 Agent") },
                    ["required"]=new JsonArray("cwd","title","rule") }),
            MakeToolDef("retire_user_preference","提议复核已过时的共享偏好，不会直接退出",
                new JsonObject { ["type"]="object", ["properties"]=new JsonObject {
                    ["id"]=Prop("string","共享偏好 ID"),["reason"]=Prop("string","退出理由") },
                    ["required"]=new JsonArray("id","reason") }),
            MakeToolDef(
                "upsert_user_preference",
                "由 Agent 总结并回写/更新一条个人偏好（会同步到桌面悬浮窗并可供其他 Agent 读取；已被用户锁定的条目不会被覆盖）。",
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

        foreach (var tool in tools.OfType<JsonObject>())
        {
            var name=tool["name"]?.GetValue<string>();
            if(name=="upsert_user_preference")
                tool["inputSchema"]!["properties"]!["expectedRevision"]=Prop("string","更新已有偏好时传入上次读取的 revision，版本不符则拒绝覆盖。新建可传 new。");
            if(name is not ("get_current_focus" or "get_project_briefing" or "list_topics" or "search_memory" or "get_session_transcript"))continue;
            var props=tool["inputSchema"]!["properties"]!.AsObject();
            props["cwd"]=Prop("string","当前项目的绝对工作目录，建议传入");
            props["project"]=Prop("string","准确项目名称或目录");
            props["directionId"]=Prop("string","来自 get_current_focus 的项目 ID");
        }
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
            "get_current_focus" => ToolGetCurrentFocus(dataDir,args),
            "get_memory_changes" => ToolChanges(dataDir,args),
            "list_topics" => ToolListTopics(dataDir, args),
            "get_project_briefing" => ToolGetProjectBriefing(dataDir, args, sessionProvider),
            "search_memory" => ToolSearchMemory(dataDir, args, sessionProvider),
            "get_session_transcript" => ToolGetSessionTranscript(dataDir,args, sessionProvider),
            "complete_todo" => ToolCompleteTodo(dataDir, args),
            "reopen_todo" => ToolReopenTodo(dataDir, args),
            "add_todo" => ToolAddTodo(dataDir, args),
            "get_user_preferences" => ToolGetUserPreferences(dataDir, args),
            "retire_user_preference" => ToolRetire(dataDir,args),
            "upsert_project_preference" => ToolUpsertProject(dataDir,args),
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

    private static (string Text,bool IsError) ToolChanges(string dataDir,JsonObject args)
    {
        var cwd=ProjectScope.DirectoryKey(args["cwd"]?.GetValue<string>());
        var session=args["sessionId"]?.GetValue<string>()?.Trim();
        if(cwd==null || string.IsNullOrEmpty(session) || session.Length>200)
            return ("请提供真实工作目录和有效会话标识",true);
        string? result=null;
        var version=MemoryDelivery.Deliver(dataDir,new MemoryRequest("mcp",session,cwd,null,null),
            value=>result=value,requireAck:true,since:args["since"]?.GetValue<string>());
        if(version==null)return ("记忆不可用，请保留上次版本并稍后重试",true);
        return (result??JsonSerializer.Serialize(new {mode="unchanged",version}),false);
    }

    private static bool Scoped(JsonObject args) =>
        new[]{"cwd","project","directionId"}.Any(k=>!string.IsNullOrWhiteSpace(args[k]?.GetValue<string>()));

    private static string? ScopePath(JsonObject args) =>
        args["cwd"]?.GetValue<string>()?.Trim() ?? args["project"]?.GetValue<string>()?.Trim();

    private static Direction[] Resolve(MemoryDocument m,JsonObject args) =>
        ProjectScope.Resolve(m.Work,args["cwd"]?.GetValue<string>()?.Trim(),args["project"]?.GetValue<string>()?.Trim(),
            args["directionId"]?.GetValue<string>()?.Trim());

    private static (string Text, bool IsError) ToolGetCurrentFocus(string dataDir,JsonObject args)
    {
        var m=new MemoryStore(dataDir).ReloadLatest();
        if(m==null)return ("未找到可读的记忆快照",true);
        var focus=MemoryFocus.Read(m,args["cwd"]?.GetValue<string>()?.Trim(),
            args["project"]?.GetValue<string>()?.Trim(),args["directionId"]?.GetValue<string>()?.Trim());
        return (JsonSerializer.Serialize(focus,CompactJson),false);
    }

    private static (string Text, bool IsError) ToolListTopics(string dataDir, JsonObject args)
    {
        var store = new MemoryStore(dataDir);
        var m=store.ReloadLatest();
        if(m==null)return ("未找到可读的记忆快照",true);
        var scope=Resolve(m,args);
        var target=scope.Length==1 && ProjectGroups.CanIncludeTimeline(m.Work,scope[0],ScopePath(args))?scope[0]:null;

        var category = args["category"]?.GetValue<string>()?.Trim() ?? "";
        var query = args["query"]?.GetValue<string>()?.Trim() ?? "";
        var includeArchived = args["includeArchived"]?.GetValue<bool>() ?? false;

        IEnumerable<TopicThread> pool = includeArchived ? m.Topics.Concat(m.ArchivedTopics) : m.Topics;

        if(Scoped(args))pool=pool.Where(t=>t.TopicId==target?.LinkedTopicId);
        if (!string.IsNullOrWhiteSpace(category))
        {
            pool = pool.Where(t => string.Equals(t.Category, category, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            pool = pool.Where(t =>
                t.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || target!=null && (t.ContextSummary.Contains(query, StringComparison.OrdinalIgnoreCase)
                || t.DoneItems.Any(d => d.Contains(query, StringComparison.OrdinalIgnoreCase))
                || t.NextGoals.Any(g => g.Contains(query, StringComparison.OrdinalIgnoreCase))));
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
                contextSummary = target==null?null:DisclosureFilter.Clean(t.ContextSummary),
                doneItems = target==null?[]:t.DoneItems.Select(DisclosureFilter.Clean).ToArray(),
                nextGoals = target==null?[]:t.NextGoals.Select(DisclosureFilter.Clean).ToArray(),
                sources = t.Sources,
                sessionIds = target==null?[]:ProjectScope.UniqueSessions(m.Work,target).Take(8).ToArray()
            })
            .ToArray();

        return (JsonSerializer.Serialize(new { count = items.Length, topics = items }, PrettyJson), false);
    }

    private static (string Text, bool IsError) ToolGetProjectBriefing(
        string dataDir,
        JsonObject args,
        Func<IReadOnlyList<SessionRecord>>? sessionProvider)
    {
        var m=new MemoryStore(dataDir).ReloadLatest();
        if(m==null)return ("未找到可读的记忆快照",true);
        if(!Scoped(args))return ("请传入 cwd、project 或 directionId",true);
        var matches=Resolve(m,args);
        if(matches.Length>1)
            return (JsonSerializer.Serialize(matches.Select(d=>new {id=d.Id,name=DisclosureFilter.Clean(d.Name)}),CompactJson),false);
        if(matches.Length==0)return ("未能确定当前项目",true);
        return (SceneSyncEngine.Brief(m,matches[0],false,ScopePath(args)),false);
    }

    private static IReadOnlyList<SessionRecord> History(string dataDir,JsonObject args,
        Func<IReadOnlyList<SessionRecord>>? provider)
    {
        // Explicit history requests remain distinct from automatic project handoff.
        HashSet<string>? allowed=null;
        if(Scoped(args))
        {
            var doc=new MemoryStore(dataDir).ReloadLatest();
            if(doc==null)return [];
            var matches=Resolve(doc,args);
            if(matches.Length!=1)return [];
            allowed=ProjectScope.ScopedSessions(doc.Work,matches[0],ScopePath(args));
        }
        var rows=provider?.Invoke()??SessionReader.Scan().Sessions;
        return allowed==null?rows:rows.Where(s=>allowed.Contains(s.Id)).ToArray();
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

        var sessions = History(dataDir,args,sessionProvider);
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
        string dataDir,JsonObject args,
        Func<IReadOnlyList<SessionRecord>>? sessionProvider)
    {
        var sessionId = args["sessionId"]?.GetValue<string>()?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(sessionId))
            return ("Missing required parameter: sessionId", true);

        int maxTurns = Math.Clamp(args["maxTurns"]?.GetValue<int>() ?? 12, 1, 30);
        var sessions = History(dataDir,args,sessionProvider);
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
            .ThenByDescending(p => p.UpdatedAt).DistinctBy(p=>p.Rule.Trim()).ToArray();
        var items = filtered.Select(p => new
            {
                id = p.Id,
                category = string.IsNullOrWhiteSpace(p.Category) ? "工作习惯" : p.Category,
                title = SafeText(p.Title),
                rule = AutoMemory.SharedRule(p),
                revision = MemoryFocus.Revision(p),
                source = string.IsNullOrWhiteSpace(p.Source) ? "本人" : p.Source,
                enabled = p.Enabled,
                locked = p.Locked,
                updatedAt = p.UpdatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm")
            })
            .Where(p=>p.rule.Length>0).ToArray();

        var obj = new
        {
            layer = "个人偏好",
            count = items.Length,
            preferences = items
        };
        return (JsonSerializer.Serialize(obj, PrettyJson), false);
    }

    private static (string Text,bool IsError) ToolUpsertProject(string dataDir,JsonObject args)
    {
        var store=new MemoryStore(dataDir);
        var doc=store.ReloadLatest();
        if(doc==null || string.IsNullOrWhiteSpace(args["cwd"]?.GetValue<string>()))
            return ("缺少当前目录或记忆不可用",true);
        var targets=Resolve(doc,args);
        if(targets.Length!=1)return ("无法唯一识别项目，未写入偏好",true);
        var target=targets[0];
        var title=SafeText(args["title"]?.GetValue<string>());
        var rule=SafeText(args["rule"]?.GetValue<string>());
        if(title.Length is <2 or >60 || rule.Length is <4 or >2400 ||
            DisclosureFilter.Clean(title)!=title || DisclosureFilter.Clean(rule)!=rule ||
            (title+rule).Contains("[已脱敏]"))return ("请提供不含敏感信息或本地路径的偏好",true);
        var source=args["source"]?.GetValue<string>() switch
        {
            "Claude" or "Claude Code"=>"Claude Code", "Codex"=>"Codex", "Antigravity"=>"Antigravity", "Cursor"=>"Cursor", "Gemini CLI"=>"Gemini CLI", _=>"MCP"
        };
        var w=doc.Work;
        var copyRoot=ProjectGroups.RootFor(target,ScopePath(args));
        if(copyRoot==null)return ("当前目录不明确",true);
        var key="mcp:"+EvidenceIndex.Hash(target.Id+"/"+copyRoot.ToUpperInvariant()+"/"+title.ToUpperInvariant());
        var old=w.Facts.FirstOrDefault(f=>f.OriginKey==key);
        if(w.Facts.Any(f=>f.DirectionId==target.Id && f!=old && (f.CopyRoot==null || f.CopyRoot.Equals(copyRoot,StringComparison.OrdinalIgnoreCase)) && f.Title.Equals(title,StringComparison.OrdinalIgnoreCase)) ||
            old is { Locked:true } or { Shared:false } || w.RetiredFacts.Any(f=>f.Fact.OriginKey==key))
            return ("已有受保护或同名的偏好，未覆盖",true);
        if(old?.Text==rule)return ("项目偏好未变化",false);
        var fact=new SceneFact(key,EvidenceIndex.Hash(rule),target.Id,"项目偏好",title,rule,source,CopyRoot:copyRoot);
        if(old!=null)w.Facts[w.Facts.IndexOf(old)]=fact;
        else w.Facts.Add(fact);
        target.Revision++;
        w.Audit.Add($"{DateTime.Now:g} · MCP · 项目偏好 · {target.Id}");
        if(!store.Save(doc))return ("项目已变化，未保存",true);
        MemoryStore.NotifyExternalChange();
        return ("已保存到当前项目",false);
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

        var (action,existing)=PreferenceService.UpsertShared(m,title,rule,category,source,
            args["expectedRevision"]?.GetValue<string>());
        if(existing==null)return (action,true);

        if (!store.Save(m))
            return ($"保存失败：{store.Warning}", true);

        MemoryStore.NotifyExternalChange();
        return (JsonSerializer.Serialize(new
        {
            status = action,
            id = existing.Id,
            revision = MemoryFocus.Revision(existing),
            category = existing.Category,
            title = existing.Title,
            rule = existing.Rule,
            source = existing.Source,
            message = $"已{(action == "created" ? "收录" : "更新")}到个人偏好并实时同步至桌面悬浮窗。"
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
