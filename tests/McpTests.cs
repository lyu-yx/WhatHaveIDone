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
        check(tools is not null && tools.Count == 12, "mcp lists all 12 tools");

        // 2. get_current_focus & list_topics
        var focusResp = Call("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_current_focus","arguments":{}}}""");
        var focusText = focusResp["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        check(focusText.Contains("量化多因子回测框架") && !focusText.Contains("完成 ICIR 交叉验证脚本"), "unscoped focus has directory only");
        var scoped=Call("""{"jsonrpc":"2.0","id":31,"method":"tools/call","params":{"name":"get_current_focus","arguments":{"cwd":"D:/QuantLab/reports"}}}""");
        check(scoped["result"]?["content"]?[0]?["text"]?.GetValue<string>().Contains("完成 ICIR 交叉验证脚本")==true,"scoped focus includes current todo");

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
        var prefUpsert = Call("""{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"upsert_user_preference","arguments":{"title":"回复风格与语言","rule":"默认使用简洁中文回答，代码路径提供可点击链接","category":"沟通偏好","source":"Claude Code"}}}""");
        check(prefUpsert["result"]?["isError"]?.GetValue<bool>() == false, "mcp upsert_user_preference creates L4 preference");

        var prefGet = Call("""{"jsonrpc":"2.0","id":12,"method":"tools/call","params":{"name":"get_user_preferences","arguments":{"category":"沟通偏好"}}}""");
        var prefText = prefGet["result"]?["content"]?[0]?["text"]?.GetValue<string>() ?? "";
        check(prefText.Contains("回复风格与语言") && prefText.Contains("Claude Code"), "mcp get_user_preferences returns L4 preference");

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
    }
}
