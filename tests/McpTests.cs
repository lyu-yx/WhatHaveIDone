using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using WhatHaveIDone;

internal static class McpTests
{
    public static void Run(string tempRoot, Action<bool, string> check)
    {
        var dataDir = Path.Combine(tempRoot, "mcp-data");
        Directory.CreateDirectory(dataDir);

        // Seed MemoryStore v5 with topics, priority todos, and mock sessions
        var guiStore = new MemoryStore(dataDir);
        var doc = guiStore.Open();
        doc.CurrentFocus = "推进量化多因子回测与 WhatHaveIDone 本地 MCP 记忆中枢";
        doc.Topics.Add(new TopicThread
        {
            TopicId = "topic-quant",
            Title = "量化多因子回测框架",
            Category = "前沿探索",
            Status = "进行中",
            ContextSummary = "使用 Colab GPU 计算因子 ICIR 与回测收益",
            DoneItems = ["打通 Google Drive 数据同步"],
            NextGoals = ["完成 ICIR 交叉验证脚本", "整理因子相关性热力图"],
            Sources = ["Claude Code", "Antigravity"],
            SessionIds = ["sess-quant-1"],
            LastActivity = DateTimeOffset.Now
        });
        PriorityBoard.Add(doc, "完成 ICIR 交叉验证脚本", "前沿探索", "topic-quant");
        SceneSyncEngine.Sync(doc);
        doc.Work.Directions.Single().WorkspaceRoots.Add(@"D:\QuantLab");
        check(guiStore.Save(doc), "mcp seed store save");

        SessionRecord[] fakeSessions =
        [
            new SessionRecord(
                Id: "sess-quant-1",
                RawSessionId: "raw-q1",
                Source: "Claude Code",
                Title: "量化因子 ICIR 回测调试",
                ProjectName: "QuantLab",
                WorkingDirectory: @"D:\QuantLab",
                FilePath: Path.Combine(tempRoot, "q1.jsonl"),
                Start: DateTimeOffset.Now.AddHours(-2),
                LastActivity: DateTimeOffset.Now.AddMinutes(-10),
                MessageCount: 2,
                UserMessageCount: 1,
                IsIndexOnly: false,
                RecentSnippet: "帮我检查 ICIR 交叉验证并测试 sk-secret1234567890abcdef",
                Messages:
                [
                    new SessionMessage("user", "帮我检查 ICIR 交叉验证，测试密钥 sk-secret1234567890abcdef", DateTimeOffset.Now.AddMinutes(-20)),
                    new SessionMessage("assistant", "已完成滚动窗口 ICIR 检查，下一步补充样本外检验。", DateTimeOffset.Now.AddMinutes(-10))
                ])
        ];

        JsonObject Call(string payload) => McpServer.HandleRequestJson(payload, dataDir, () => fakeSessions)!;

        // 1. initialize + notification + tools/list
        var initResp = Call("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26"}}""");
        check(initResp["result"]?["serverInfo"]?["name"]?.GetValue<string>() == "whathaveidone", "mcp initialize");
        check(McpServer.HandleRequestJson("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", dataDir) is null, "mcp notification silent");

        var listResp = Call("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        var tools = listResp["result"]?["tools"]?.AsArray();
        check(tools is not null && tools.Count == 13, "mcp lists all 13 tools");
        JsonObject Poll(string? since=null,string cwd="D:/QuantLab")
        {
            var result=Call(JsonSerializer.Serialize(new {id=41,method="tools/call",
                @params=new {name="get_memory_changes",arguments=new {sessionId="portable",cwd,since}}}));
            return JsonNode.Parse(result["result"]!["content"]![0]!["text"]!.ToString())!.AsObject();
        }
        var snapshot=Poll();
        var token=snapshot["version"]!.ToString();
        check(snapshot["mode"]!.ToString()=="snapshot" && Poll(token)["mode"]!.ToString()=="unchanged",
            "MCP version acknowledgement avoids reloading");

        // 2. get_current_focus & list_topics
        var focusResp = Call("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_current_focus","arguments":{}}}""");
        var focusText = focusResp["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        check(focusText.Contains("量化多因子回测框架") && !focusText.Contains("完成 ICIR 交叉验证脚本"), "unscoped focus has directory only");
        var scoped=Call("""{"jsonrpc":"2.0","id":31,"method":"tools/call","params":{"name":"get_current_focus","arguments":{"cwd":"D:/QuantLab/reports"}}}""");
        check(scoped["result"]?["content"]?[0]?["text"]?.GetValue<string>().Contains("完成 ICIR 交叉验证脚本")==true,"scoped focus includes current todo");
        TestMemoryHook(Path.Combine(tempRoot,"hooks"),doc,check);

        var topicsResp = Call("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"list_topics","arguments":{"category":"前沿探索","cwd":"D:/QuantLab"}}}""");
        var topicsText = topicsResp["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        check(topicsText.Contains("topic-quant") && topicsText.Contains("整理因子相关性热力图"), "mcp list_topics filter");

        // 3. get_project_briefing & search_memory (verify secret redaction!) & get_session_transcript
        var briefResp = Call("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"get_project_briefing","arguments":{"project":"量化多因子回测框架"}}}""");
        var briefText = briefResp["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        check(briefText.Contains("量化多因子回测框架") && briefText.Contains("sess-quant-1"), "mcp get_project_briefing");

        var searchResp = Call("""{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"search_memory","arguments":{"query":"ICIR"}}}""");
        var searchText = searchResp["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        check(searchText.Contains("sess-quant-1") && !searchText.Contains("sk-secret1234567890abcdef"), "mcp search_memory redacts secrets");

        var transResp = Call("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"get_session_transcript","arguments":{"sessionId":"sess-quant-1","maxTurns":5}}}""");
        var transText = transResp["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        check(transText.Contains("滚动窗口 ICIR") && !transText.Contains("sk-secret1234567890abcdef"), "mcp get_session_transcript");

        // 4. Write-back: complete_todo -> GUI store detects external change & hot-reloads cleanly!
        var doneResp = Call("""{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"complete_todo","arguments":{"text":"完成 ICIR 交叉验证脚本","topicId":"topic-quant"}}}""");
        check(doneResp["result"]?["isError"]?.GetValue<bool>() == false, "mcp complete_todo succeeds");
        check(guiStore.HasExternalChange(), "gui store detects external mcp write");
        var reloaded = guiStore.ReloadLatest();
        check(reloaded is not null
              && reloaded.Topics.Single().DoneItems.Contains("完成 ICIR 交叉验证脚本")
              && !reloaded.Topics.Single().NextGoals.Contains("完成 ICIR 交叉验证脚本")
              && reloaded.PriorityLinks.All(p => p.IsCompleted),
              "mcp complete_todo linked both topic and priority board");

        // Verify GUI can still save cleanly after ReloadLatest (no version conflict!)
        check(guiStore.Save(reloaded!), "gui store saves cleanly after mcp hot-reload");

        // 5. Write-back: reopen_todo
        var reopenResp = Call("""{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"reopen_todo","arguments":{"text":"完成 ICIR 交叉验证脚本","topicId":"topic-quant"}}}""");
        check(reopenResp["result"]?["isError"]?.GetValue<bool>() == false, "mcp reopen_todo succeeds");
        var reloaded2 = guiStore.ReloadLatest();
        check(reloaded2 is not null && reloaded2.Topics.Single().NextGoals.Contains("完成 ICIR 交叉验证脚本"), "mcp reopen_todo restored goal");

        // 6. Write-back: add_todo with pinToPriority
        var addResp = Call("""{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"add_todo","arguments":{"text":"补充样本外回测稳定性报告","topicId":"topic-quant","pinToPriority":true}}}""");
        check(addResp["result"]?["isError"]?.GetValue<bool>() == false, "mcp add_todo succeeds");
        var reloaded3 = guiStore.ReloadLatest();
        check(reloaded3 is not null
              && reloaded3.Topics.Single().NextGoals.Contains("补充样本外回测稳定性报告")
              && reloaded3.PriorityLinks.Any(p => !p.IsCompleted && p.Text == "补充样本外回测稳定性报告"),
              "mcp add_todo persisted to topic and priority");

        // 7. McpInstaller config generation (preserves existing keys in JSON & TOML, idempotent re-run)
        var cfgDir = Path.Combine(tempRoot, "mcp-cfg");
        Directory.CreateDirectory(cfgDir);
        var claudeJson = Path.Combine(cfgDir, ".claude.json");
        var codexToml = Path.Combine(cfgDir, "config.toml");
        var agJson = Path.Combine(cfgDir, "mcp_config.json");

        File.WriteAllText(claudeJson, """{"mcpServers":{"existing":{"command":"foo"}},"numStartups":5}""");
        File.WriteAllText(codexToml, "model = \"gpt-5\"\n\n[mcp_servers.other]\ncommand = \"bar\"\n");
        File.WriteAllText(agJson, """{"mcpServers":{"colab-mcp":{"command":"colab"}}}""");

        var exe = @"D:\Tools\WhatHaveIDone.exe";
        var rep1 = McpInstaller.InstallToPaths(exe, claudeJson, codexToml, [agJson]);
        var rep2 = McpInstaller.InstallToPaths(exe, claudeJson, codexToml, [agJson]); // idempotent check
        check(rep1.ClaudeUpdated && rep1.CodexUpdated && rep1.AntigravityUpdated && rep2.CodexUpdated, "mcp installer reports all 3");

        var claudeParsed = JsonNode.Parse(File.ReadAllText(claudeJson))!.AsObject();
        check(claudeParsed["numStartups"]?.GetValue<int>() == 5
              && claudeParsed["mcpServers"]?["existing"]?["command"]?.GetValue<string>() == "foo"
              && claudeParsed["mcpServers"]?["whathaveidone"]?["command"]?.GetValue<string>() == exe,
              "mcp installer preserves claude.json");

        var codexRaw = File.ReadAllText(codexToml);
        check(codexRaw.Contains("model = \"gpt-5\"")
              && codexRaw.Contains("[mcp_servers.other]")
              && codexRaw.Split("[mcp_servers.whathaveidone]").Length == 2,
              "mcp installer preserves codex config.toml idempotently");

        var agParsed = JsonNode.Parse(File.ReadAllText(agJson))!.AsObject();
        check(agParsed["mcpServers"]?["colab-mcp"]?["command"]?.GetValue<string>() == "colab"
              && agParsed["mcpServers"]?["whathaveidone"]?["command"]?.GetValue<string>() == exe,
              "mcp installer preserves antigravity mcp_config.json");

        // 8. L4 Cross-Agent Personal Preferences: agent write-back, read, lock protection, and safe Markdown distribution
        var todoDelta=Poll(token);
        check(todoDelta["mode"]!.ToString()=="delta" &&
            todoDelta["upsert"]!.AsObject().Any(x=>x.Value!.ToString().Contains("补充样本外回测稳定性报告")),
            "MCP delivery includes intervening todo changes");
        token=todoDelta["version"]!.ToString();
        var prefUpsert = Call("""{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"upsert_user_preference","arguments":{"title":"回复风格与语言","rule":"默认使用简洁中文回答，代码路径提供可点击链接","category":"沟通偏好","source":"Claude Code"}}}""");
        check(prefUpsert["result"]?["isError"]?.GetValue<bool>() == false, "mcp upsert_user_preference creates L4 preference");
        var delta=Poll(token);
        check(delta["mode"]!.ToString()=="delta" && delta["upsert"]!.AsObject().Count==1 &&
            Poll(token)["mode"]!.ToString()=="snapshot" &&
            Poll(delta["version"]!.ToString(),"D:/Other")["match"]!.ToString()=="unmatched",
            "MCP delivers one change, recovers a lost response and isolates other directories");

        var prefGet = Call("""{"jsonrpc":"2.0","id":12,"method":"tools/call","params":{"name":"get_user_preferences","arguments":{"category":"沟通偏好"}}}""");
        var prefText = prefGet["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        check(prefText.Contains("回复风格与语言") && prefText.Contains("Claude Code"), "mcp get_user_preferences returns L4 preference");
        var revision=JsonNode.Parse(prefText)!["preferences"]![0]!["revision"]!.ToString();
        JsonObject Update(string rule,string expected) => Call(JsonSerializer.Serialize(new
        {
            jsonrpc="2.0",id=123,method="tools/call",
            @params=new {name="upsert_user_preference",arguments=new {title="回复风格与语言",rule,expectedRevision=expected}}
        }));
        check(Update("默认使用简洁中文回答，代码路径提供可点击链接。",revision)["result"]!["isError"]!.GetValue<bool>()==false &&
            Update("过时写入应该失败",revision)["result"]!["isError"]!.GetValue<bool>() &&
            Update("不允许新建同名", "new")["result"]!["isError"]!.GetValue<bool>(),
            "reject stale cross-client preference updates and create collisions");

        var focusWithPref = Call("""{"jsonrpc":"2.0","id":13,"method":"tools/call","params":{"name":"get_current_focus","arguments":{}}}""");
        var focusPrefText = focusWithPref["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        check(focusPrefText.Contains("回复风格与语言"), "mcp get_current_focus includes L4 userPreferences");

        // Lock the preference from GUI side -> agent overwrite must be rejected!
        var reloaded4 = guiStore.ReloadLatest()!;
        reloaded4.Work.Preferences.Single(p => p.Title == "回复风格与语言").Locked = true;
        check(guiStore.Save(reloaded4), "gui store saves locked L4 preference");
        var lockedAttempt = Call("""{"jsonrpc":"2.0","id":14,"method":"tools/call","params":{"name":"upsert_user_preference","arguments":{"title":"回复风格与语言","rule":"强制覆盖为英文","source":"Codex"}}}""");
        check(lockedAttempt["result"]?["isError"]?.GetValue<bool>() == true, "mcp respects locked L4 preference");

        // Safe marker-scoped distribution to Claude / Codex / Antigravity instruction files
        var claudeMd = Path.Combine(cfgDir, "CLAUDE.md");
        var codexMd = Path.Combine(cfgDir, "AGENTS.md");
        var agMd = Path.Combine(cfgDir, "GEMINI.md");
        File.WriteAllText(claudeMd, "# My Own Custom Rules\nKeep this untouched.\n");
        var dist1 = PreferenceDistributor.DistributeToPaths(reloaded4.Work.Preferences, claudeMd, codexMd, agMd);
        var dist2 = PreferenceDistributor.DistributeToPaths(reloaded4.Work.Preferences, claudeMd, codexMd, agMd); // idempotent!
        var claudeMdText = File.ReadAllText(claudeMd);
        check(dist1.ClaudeUpdated && dist1.CodexUpdated && dist1.AntigravityUpdated && dist2.ClaudeUpdated
              && claudeMdText.Contains("# My Own Custom Rules")
              && claudeMdText.Contains("回复风格与语言")
              && claudeMdText.Split(PreferenceDistributor.StartMarker).Length == 2,
              "l4 preference distributor preserves existing rules idempotently");
        check(PreferenceDistributor.EnableFocus(claudeMd) && PreferenceDistributor.EnableFocus(claudeMd),
            "automatic focus installs idempotently");
        PreferenceDistributor.DistributeToPaths([],claudeMd,null,null);
        var rules=File.ReadAllText(claudeMd);
        check(rules.Split("get_current_focus").Length==2 && !rules.Contains("回复风格与语言") &&
            PreferenceDistributor.TryStrip(rules,out var native) && native.Contains("My Own Custom Rules") &&
            !native.Contains("get_current_focus"),"focus survives redistribution without being imported");
        File.WriteAllText(agMd,PreferenceDistributor.FocusStart+"unfinished");
        check(!PreferenceDistributor.EnableFocus(agMd) && File.ReadAllText(agMd).EndsWith("unfinished"),
            "broken focus marker preserved");
        var ws=new Workspace();
        ws.Preferences.Add(new(){Title="Shared",Rule="short answers password=abcdef"});
        ws.Preferences.Add(new(){Title="Private",Rule="never export",Shared=false});
        var cageSnapshot=AutoMemory.CageSnapshot(ws);
        check(cageSnapshot.Contains("short answers")&&!cageSnapshot.Contains("abcdef")&&!cageSnapshot.Contains("never export"),
            "Cage only receives sanitized shared preferences");
        File.WriteAllText(Path.Combine(cfgDir,"WhidMcpBridge.exe"),"");
        McpInstaller.InstallToPaths(Path.Combine(cfgDir,"WhatHaveIDone.exe"),claudeJson,null,[agJson]);
        check(File.ReadAllText(agJson).Contains("--mcp-bridge") && !File.ReadAllText(claudeJson).Contains("--mcp-bridge"),
            "bridge registration limited to Antigravity");
        check(McpBridge.CanRetry("get_user_preferences") && !McpBridge.CanRetry("add_todo") &&
            !McpBridge.CanRetry("upsert_user_preference") && !McpBridge.CanRetry("future_tool"),
            "bridge never replays writes or unknown tools");
        using var bridge=new McpBridge(Path.Combine(cfgDir,"missing.exe"),dataDir);
        check(bridge.Dispatch("""{"id":1,"method":"tools/call","params":{"name":"add_todo"}}""")!.Contains("-32603") &&
            bridge.Dispatch("""{"id":2,"method":"ping"}""")!.Contains("result") &&
            bridge.Dispatch("""{"id":3,"method":42}""")!.Contains("-32600"),"bridge survives unavailable worker and malformed method");
    }
    private static void TestMemoryHook(string root,MemoryDocument doc,Action<bool,string> check)
    {
        var db=new MemoryStore(root);
        db.Open();
        var copy=JsonSerializer.Deserialize<MemoryDocument>(JsonSerializer.Serialize(doc))!;
        var pref=new UserPreference{Title="test",Rule="write short answers"};
        var routing=PreferenceDistributor.FocusStart+"internal auto focus"+PreferenceDistributor.FocusEnd;
        check(AutoMemory.SharedRule(new(){Rule="original "+routing})=="original" &&
              AutoMemory.SharedRule(new(){Rule=routing})=="","filter legacy routing blocks without losing manual text");
        copy.Work.Preferences.Add(pref);
        copy.Work.Preferences.Add(new(){Title="secret",Rule="invisible rule",Shared=false});
        check(db.Save(copy),"hook fixture saved");
        string Read(string client="codex",string session="a",string cwd="D:/QuantLab")
        {
            string result="";
            var data=client=="antigravity" ?
                new JsonObject {["conversationId"]=session,["hookEventName"]="PreInvocation"} :
                new JsonObject {["session_id"]=session,["hook_event_name"]="UserPromptSubmit"};
            data["cwd"]=cwd;
            if(client=="gemini")data["hook_event_name"]="BeforeAgent";
            if(client=="cursor")
                data=new JsonObject {["conversation_id"]=session,["workspace_roots"]=new JsonArray(cwd),
                    ["hook_event_name"]="postToolUse"};
            data["prompt"]="private prompt";
            MemoryHook.Submit(root,client,data,s=>result=s);
            if(result=="")return result;
            var json=JsonNode.Parse(result)!;
            if(client=="cursor")return json["additional_context"]!.ToString();
            return client=="antigravity" ? json["injectSteps"]![0]!["systemMessage"]!["systemMessage"]!.ToString()
                : json["hookSpecificOutput"]!["additionalContext"]!.ToString();
        }
        var first=Read();
        check(Read("gemini")==first && Read("cursor")==first,"all adapters share identical memory payloads");
        var cursor=MemoryAdapter.Find("cursor")!;
        var start=new JsonObject {["session_id"]="a",["hook_event_name"]="sessionStart",
            ["workspace_roots"]=new JsonArray("D:/QuantLab")};
        check(cursor.Decode(start)?.Session=="a","cursor sessionStart recognizes the workspace");
        start["workspace_roots"]=new JsonArray("D:/QuantLab","D:/Other");
        check(cursor.Decode(start)==null && MemoryAdapter.Find("unknown")==null &&
            MemoryAdapter.Find("gemini")!.Decode(start)==null,"reject multi-root and unsupported client events");
        check(first.Contains("snapshot") && first.Contains(pref.Rule) && first.Contains("完成 ICIR") &&
            !first.Contains("invisible rule") && !first.Contains("private prompt"),"hook filters initial memory");
        check(Read()=="" && Read("claude").Contains("snapshot") && Read("antigravity").Contains("snapshot") &&
            Read(session:"b").Contains("snapshot"),"hook cursors isolated per client and session");
        copy.Work.Audit.Add("unrelated save");
        check(db.Save(copy) && Read()=="","no injection on unrelated changes");
        pref.Rule="use concise bullets";
        check(db.Save(copy),"hook preference update");
        foreach(var client in new[]{"codex","claude","antigravity","gemini","cursor"})
        {
            var change=Read(client);
            check(change.Contains("delta") && change.Contains(pref.Rule) && !change.Contains("完成 ICIR") &&
                !change.Contains("write short") && Read(client)=="","only changed preference sent to "+client);
        }
        pref.Shared=false;
        check(db.Save(copy) && Read().Contains("\"remove\":[\"p"),"unsharing invalidates previous preference");
        var switched=Read(cwd:"D:/Unrelated");
        check(switched.Contains("snapshot") && !switched.Contains("完成 ICIR") && Read().Contains("完成 ICIR"),
            "switching projects resets scope both ways");
        check(Read(cwd:"relative")=="" && Read(session:"")=="","hook ignores missing session or invalid directory");
        var owner=copy.Work.Directions.Single();
        var sessionKey=SessionReader.MakeStableId("codex","a");
        owner.Sessions.Add(sessionKey);
        var other=new Direction{Name="other project",WorkspaceRoots={@"D:\QuantLab"}};
        copy.Work.Directions.Add(other);
        check(db.Save(copy) && Read(session:"unknown").Contains("ambiguous") &&
            Read(session:"a")=="" && Read("antigravity","a").Contains("ambiguous"),
            "only uniquely linked sessions resolve an ambiguous directory");
        other.Sessions.Add(sessionKey);
        check(db.Save(copy) && Read().Contains("ambiguous"),"shared session cannot disambiguate projects");
        var cache=Path.Combine(root,"MemoryV5","hook-cursors-v1");
        var expired=Path.Combine(cache,new string('f',64)+".json");
        var unrelated=Path.Combine(cache,"manual.json");
        foreach(var path in new[]{expired,unrelated})
        {
            File.WriteAllText(path,"{}");
            File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-31));
        }
        MemoryDelivery.Prune(cache,DateTime.UtcNow);
        check(!File.Exists(expired) && File.Exists(unrelated) && Read()=="","prune only old hook cursors");
        try
        {
            MemoryHook.Submit(root,"gemini",new JsonObject {["session_id"]="lost",["hook_event_name"]="BeforeAgent",
                ["cwd"]="D:/QuantLab"},_=>throw new IOException());
        }
        catch(IOException) { }
        check(Read("gemini","lost").Contains("snapshot"),"failed delivery does not advance cursor");
        check(Directory.GetFiles(Path.Combine(root,"MemoryV5","hook-cursors-v1")).All(p=>
            !File.ReadAllText(p).Contains("private prompt") && !File.ReadAllText(p).Contains("concise bullets")),
            "no prompt or preference text in cursor");

        // Verify native global-rule dedup (same client skips) and cross-client single-line compaction
        var longGeminiRule = "- **Account**: `[邮箱]` (5 TB Drive)\n- Store datasets in Google Drive (e.g., `[本地路径]`\n- Use `gdrive` CLI for headless sync without browser popups\n" + new string('a', 180);
        var geminiPref = new UserPreference
        {
            Title = "1. Google Drive Storage",
            Rule = longGeminiRule,
            OriginKey = "GEMINI.md:DEADBEF1"
        };
        var claudePref = new UserPreference
        {
            Title = "Claude Global Style",
            Rule = "Always run tests before finish",
            OriginKey = "CLAUDE.md:DEADBEF2"
        };
        var codexPref = new UserPreference
        {
            Title = "Codex Global Style",
            Rule = "Prefer small atomic commits",
            OriginKey = "AGENTS.md:DEADBEF3"
        };
        copy.Work.Preferences.AddRange([geminiPref, claudePref, codexPref]);
        check(db.Save(copy), "save global-rule dedup fixture");

        var agOut = Read("antigravity", "dedup-ag");
        var codexOut = Read("codex", "dedup-codex");
        var claudeOut = Read("claude", "dedup-claude");
        check(!agOut.Contains("Google Drive Storage") && agOut.Contains("Claude Global Style") && agOut.Contains("Codex Global Style"),
            "antigravity skips GEMINI.md global rule while receiving other agents");
        check(codexOut.Contains("Google Drive Storage") && !codexOut.Contains("Codex Global Style") &&
            !codexOut.Contains("\\n") && !codexOut.Contains("[本地路径]"),
            "codex skips AGENTS.md and receives compacted single-line GEMINI.md rule");
        check(!claudeOut.Contains("Claude Global Style") && claudeOut.Contains("Google Drive Storage"),
            "claude skips CLAUDE.md and receives compacted GEMINI.md rule");
    }
}
