using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WhatHaveIDone;

internal static partial class Program
{
    static int count;

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine($"PASS {++count} {label}");
    }

    [STAThread]
    static void Main(string[] args)
    {
        // Stand in for an SSH child, without a network connection.
        if (args.FirstOrDefault() == "-F")
        {
            if (args.Last() == "stall") Thread.Sleep(10000);
            Console.Error.Write(new string('x', 256 * 1024));
            Console.Write("ok");
            return;
        }
        if(args.FirstOrDefault()=="--history-check")
        {
            var m=new MemoryStore(args[1]).ReloadLatest()??throw new InvalidDataException();
            string[] enabled=["Codex","Antigravity","Claude Code"];
            var batch=CodexHistory.Read(args[2],m.Work.CodexHistory)??throw new InvalidDataException("history unavailable");
            HistoryPreferences.Sync(m,batch,enabled);
            Console.WriteLine($"threads {batch.Slices.Count}, messages {batch.MessagesRead}, signals {batch.Slices.Count(p=>p.Value.Signals.Count>0)}");
            foreach(var f in m.Work.Facts.Where(f=>f.OriginKey.StartsWith("history:")))
                Console.WriteLine(f.OriginKey+" "+f.Source);
            var again=CodexHistory.Read(args[2],m.Work.CodexHistory,batch.Stamp)!;
            Console.WriteLine($"new messages {again.MessagesRead}, changes {HistoryPreferences.Sync(m,again,enabled)}");
            return;
        }
        if(args.FirstOrDefault()=="--native-check")
        {
            var snapshot=new MemoryStore(args[1]).ReloadLatest()??throw new InvalidDataException();
            var scan=AgentMemoryImporter.Scan(args[2],Path.Combine(args[1],"cage_mirror"),["Claude Code","Codex","Antigravity"]);
            SceneSyncEngine.Sync(snapshot);
            var claude=new List<SessionRecord>();
            foreach(var file in Directory.EnumerateFiles(Path.Combine(args[2],".claude","projects"),"*.jsonl",SearchOption.AllDirectories))
            {
                if(file.Contains("subagents"))continue;
                var sid="claude-"+EvidenceIndex.Hash("claude:"+file.ToLowerInvariant())[..12].ToLowerInvariant();
                var uuid=Path.GetFileNameWithoutExtension(file);
                if(!snapshot.Work.Directions.Any(d=>d.Sessions.Contains(sid)) &&
                    !scan.Rules.Any(r=>r.Session==uuid))continue;
                string cwd="";
                foreach(var line in File.ReadLines(file).Take(50))
                {
                    if(!line.Contains("cwd"))continue;
                    try
                    {
                        using var obj=System.Text.Json.JsonDocument.Parse(line);
                        if(obj.RootElement.TryGetProperty("cwd",out var value))cwd=value.GetString()??"";
                        if(cwd!="")break;
                    }catch(System.Text.Json.JsonException){}
                }
                claude.Add(new(sid,uuid,"Claude Code","", "",cwd,file,default,default,1,1,false,"",[]));
            }
            ProjectScope.RefreshRoots(snapshot.Work,claude);
            var changes=AgentMemoryImporter.AutoSync(snapshot,scan,claude);
            foreach(var group in ProjectGroups.Build(snapshot.Work))
                Console.WriteLine($"group {group.Domain} members={group.Members.Length} facts={snapshot.Work.Facts.Count(f=>group.Contains(f.DirectionId))} roots={group.Members.Sum(d=>d.WorkspaceRoots.Count)}");
            Console.WriteLine($"new personal={changes.AddedL4}, visible={snapshot.Work.Preferences.Count(p=>p.Visible)}, project facts={changes.AddedL3}, native projects={changes.CreatedScenes}");
            Console.WriteLine($"second pass changed={AgentMemoryImporter.AutoSync(snapshot,scan,claude).AnyChange}");
            Console.WriteLine($"scenes={snapshot.Work.Directions.Count}, cards={CoreDigest.Build(snapshot.Work,snapshot.Work.Core).Count}");
            foreach(var g in scan.Rules.GroupBy(r=>r.Type)) Console.WriteLine($"{g.Key}={g.Count()}");
            foreach(var pair in scan.Status) Console.WriteLine($"{pair.Key}={pair.Value}");
            return;
        }
        if(args.FirstOrDefault()=="--budget-check")
        {
            RequestBudget.Folder=args[1];
            UserOptions.Current=AtomicJson.Load<AppSettings>(Path.Combine(args[1],"settings.json"))??new();
            Console.WriteLine(MemoryBudget.Label(true));
            Console.WriteLine("personal notes="+PersonalMemory.Load(args[1],new()).Count);
            return;
        }
        if(args.FirstOrDefault()=="--digest-check"){DigestTests.Inspect(args[1]);return;}
        if(args.FirstOrDefault()=="--inspect-session"){CoreTests.Inspect(args[1],args[2]);return;}
        if(args.FirstOrDefault()=="--coverage"){IdeaTests.Coverage(args[1]);IdeaTests.Coverage(args[1],true);return;}
        if(args.FirstOrDefault()=="--readback"){IdeaTests.Run(args[1]);return;}
        if(args.FirstOrDefault()=="--dream-replay"){DreamReplay.Run(args.Contains("--live"),int.Parse(args[1]),args[2],args.Contains("--long-only")?3:args.Contains("--skip-first")?1:0).GetAwaiter().GetResult();return;}
        if(args.Contains("--perf")){Perf.Run();return;}
        var dir = Directory.CreateTempSubdirectory("whid-");
        try
        {
            if (args is ["--showcase", var destination])
            {
                Showcase(dir.FullName, Directory.CreateDirectory(destination).FullName);
                return;
            }
            CostTests.Run(dir.FullName,Check);
            TodoTests.Run(Check);
            CoreTests.Run(Check);
            DigestTests.Run(Check);
            SyncLimits();
            Memory();
            Logs(dir.FullName);
            Responses();
            Cage();
            V4.CheckAll(dir.FullName,Check);
            ModelTests.Run(dir.FullName,Check);
            McpTests.Run(dir.FullName,Check);
            FederationTests.Run(dir.FullName,Check);
            GroupTests.Run(Check);
            HistoryTests.Run(Check);
            HubTests.Run(dir.FullName,Check);
            Layout(dir.FullName);
            Storage(dir.FullName);
            Console.WriteLine($"All {count} checks passed.");
        }
        finally { dir.Delete(true); }
    }

    static void SyncLimits()
    {
        var now = DateTimeOffset.Now;
        var settings = new AppSettings { DailyCallLimit = 150 };
        var memory = new MemoryDocument { ApiCallsToday = 150, ApiCallsDate = now.LocalDateTime.ToString("yyyy-MM-dd") };
        bool Allowed(bool automatic) => SyncPolicy.Allows(automatic, settings, memory, now, DateTimeOffset.MinValue);
        Check(!Allowed(true) && Allowed(false), "150/150 manual available");
        settings.AutoEvolve = false;
        Check(!Allowed(true) && Allowed(false), "manual with background disabled");
        memory.RecordSync(false, now.LocalDateTime);
        Check(memory.AutoSyncsToday == 150 && memory.ManualSyncsToday == 1 && memory.ApiCallsToday == 151, "manual counted independently");
        now = now.AddDays(1);
        settings.AutoEvolve = true;
        Check(Allowed(true) && memory.ApiCallsToday == 0 && memory.AutoSyncsToday == 0, "midnight reset");
        memory.LastCloudUpdate = now.AddMinutes(-9);
        Check(!Allowed(true) && Allowed(false), "cooldown persists across restart");
        memory.LastCloudUpdate = now.AddMinutes(-10);
        Check(Allowed(true), "ten minute background interval");
        Check(!SyncPolicy.Allows(true, settings, memory, now, now.AddSeconds(-40)), "no fast catch-up");
        memory.RecordSync(true, now.LocalDateTime);
        Check(memory.AutoSyncsToday == 1 && memory.ManualSyncsToday == 0, "background accounting");
    }

    static void Memory()
    {
        var topic = new TopicThread { TopicId = "dev", Title = "数据库迁移",
            NextGoals = ["检查索引", "备份数据", "迁移表结构", "验证回滚方案"] };
        var standalone = new PriorityStepLink { Text = "预约牙科复诊" };
        var m = new MemoryDocument { Topics = [topic], PriorityLinks = [standalone] };
        MemoryEngine.RebindPriorityLinks(m);
        Check(standalone.TopicId == "" && topic.NextGoals[^1] == "验证回滚方案", "unrelated priority remains independent");
        MemoryEngine.CompletePriorityLink(m, standalone);
        MemoryEngine.ReopenPriorityLink(m, standalone);
        Check(topic.NextGoals.Count == 4 && topic.DoneItems.Count == 0, "independent toggle");
        var fifth = new PriorityStepLink { TopicId = "dev", Text = "记录维护时间" };
        m.PriorityLinks.Add(fifth);
        MemoryEngine.RebindPriorityLinks(m);
        MemoryEngine.PrepareLoadedMemory(m);
        Check(topic.NextGoals.Count == 5 && topic.NextGoals[^1] == "验证回滚方案", "fifth goal after reload");
        MemoryEngine.CompletePriorityLink(m, fifth);
        Check(topic.DoneItems.Contains(fifth.Text) && topic.NextGoals.Count == 4, "complete bound goal");
        MemoryEngine.ReopenTopicDoneItem(m, topic, fifth.Text);
        Check(!fifth.IsCompleted && topic.NextGoals.Count == 5, "reverse link");
        foreach (bool explicitMerge in new[] { false, true })
        {
            var old = new TopicThread { TopicId = "old", Title = "数据迁移", SessionIds = ["s"],
                LastActivity = DateTimeOffset.Now.AddDays(-1) };
            var current = new TopicThread { TopicId = "new", Title = "数据迁移" };
            m = new() { Topics = [old, current], ManualCategoryOverrides = { {"old","工程开发"} },
                SyncedSessions = { {"s",new() { AssignedTopicId = "old" }} } };
            var patch = new MemoryEvolutionPatch { PriorityItems = [new() { TopicId = "old", Text = "补充检查日志" }] };
            if (explicitMerge) patch.MergeTopics.Add(new() { FromTopicId = "old", IntoTopicId = "new" });
            MemoryEngine.ApplyEvolutionPatch(m, patch, [], [], "test", "model");
            Check(m.Topics.Single().TopicId == "new" && m.SyncedSessions["s"].AssignedTopicId == "new"
                && m.ManualCategoryOverrides.Single().Key == "new" && m.PriorityLinks.First().TopicId == "new",
                $"merge references explicit={explicitMerge}");
            m.SyncedSessions["s"].AssignedTopicId = "gone";
            MemoryEngine.PrepareLoadedMemory(m);
            Check(m.SyncedSessions["s"].AssignedTopicId == "new", "legacy cursor repair");
        }
        Check(!MemoryEngine.IsSameStepText("提交申请", "确认是否需要提交申请") &&
            !MemoryEngine.IsMatchingAny("提交申请", ["暂时不提交申请"]) &&
            MemoryEngine.IsSameStepText("提交申请", "提交申请"), "short text");
        Check(MemoryEngine.PickRepresentativeTurns([new("assistant","第一轮完成接口设计", DateTimeOffset.Now),
            new("assistant","第二轮已完成测试", DateTimeOffset.Now)]).Count == 2, "assistant sampling");
        Check(AgentLauncher.ValidSessionId("test_F-123") && !AgentLauncher.ValidSessionId("invalid id"), "session ID");
        Check(AgentLauncher.JumpToTopic(topic, [], "Codex").Contains("暂无"), "missing linked session");
        Check(AgentLauncher.MatchCodexWindow([
            new(new IntPtr(1), "排查 Codex 历史 - Google Chrome", "chrome", false, 1000000),
            new(new IntPtr(2), "Codex", "Codex", false, 800000)
        ], "WhatIHaveDone")?.Hwnd == new IntPtr(2), "codex skips browser tab");
        Check(AgentLauncher.MatchCodexWindow([
            new(new IntPtr(1), "排查 Codex 历史 - Antigravity", "Antigravity", false, 1000000)
        ], "WhatIHaveDone") is null, "codex skips unrelated ide window");
        Check(AgentLauncher.MatchAntigravityWindow([
            new(new IntPtr(1), "Antigravity", "Antigravity", true, 500000),
            new(new IntPtr(2), "WhatIHaveDone - Antigravity", "Antigravity", false, 900000)
        ], "WhatIHaveDone", requireProjectMatch: true)?.Hwnd == new IntPtr(2), "antigravity matches project window");
        Check(AgentLauncher.TrimTrailingSlashForArg(@"D:\") == @"D:\." &&
            AgentLauncher.TrimTrailingSlashForArg(@"D:\Beihang Proj\WhatIHaveDone\") == @"D:\Beihang Proj\WhatIHaveDone", "trim trailing slash");
        Check(AgentLauncher.BuildTerminalLaunchArgs(@"D:\Beihang Proj", "\"C:\\Program Files\\claude.exe\" --resume abc", true)
            == "-d \"D:\\Beihang Proj\" cmd /k \"\"C:\\Program Files\\claude.exe\" --resume abc\"", "terminal quoting");
        Check(AgentLauncher.BuildCodexThreadUri("01a272e7-90a5-78d3-aa86-e11463645800")
            == "codex://threads/01a272e7-90a5-78d3-aa86-e11463645800"
            && AgentLauncher.BuildCodexThreadUri("bad id") is null, "codex thread deep link");
        var codexIdxSession = new SessionRecord(
            Id: SessionReader.MakeStableId("codex-idx", "01a272e7-90a5-78d3-aa86-e11463645800"),
            RawSessionId: "01a272e7-90a5-78d3-aa86-e11463645800",
            Source: "Codex", Title: "查找 Antigravity 2025 进展报告会话", ProjectName: "Codex 历史",
            WorkingDirectory: "", FilePath: "session_index.jsonl", Start: DateTimeOffset.Now, LastActivity: DateTimeOffset.Now,
            MessageCount: 1, UserMessageCount: 1, IsIndexOnly: true, RecentSnippet: "", Messages: []);
        var codexLiveId = SessionReader.MakeStableId("codex", "01a272e7-90a5-78d3-aa86-e11463645800");
        Check(AgentLauncher.BuildSessionMap([codexIdxSession]).ContainsKey(codexLiveId)
            && AgentLauncher.MatchesAnyTopicSessionId(codexIdxSession, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { codexLiveId }),
            "codex live ID maps to index-only session");

        // V5 multi-topic split, explicit semantic merge, and unassigned retry without permanent skip
        var now = DateTimeOffset.Now;
        var splitSession = new SessionRecord(
            Id: "s-split", RawSessionId: "s-split", Source: "Codex", Title: "准备亚马逊和 Manus 面试",
            ProjectName: "Intern", WorkingDirectory: "D:\\Intern", FilePath: "s-split.jsonl",
            Start: now.AddHours(-2), LastActivity: now.AddMinutes(-10), MessageCount: 4, UserMessageCount: 2,
            IsIndexOnly: false, RecentSnippet: "亚马逊和 Manus 面试",
            Messages: [
                new("user", "帮我准备亚马逊 Applied Scientist 面试", now.AddHours(-2)),
                new("assistant", "整理了亚马逊面经", now.AddHours(-1)),
                new("user", "顺便查一下 Manus 笔试和真人面试重点", now.AddMinutes(-20)),
                new("assistant", "整理了 Manus 面试重点", now.AddMinutes(-10))
            ]);
        var v5 = new MemoryDocument { SchemaVersion = 5 };
        var splitPatch = new MemoryEvolutionPatch
        {
            UpsertTopics = [
                new() { TopicId = "amazon-interview", Title = "亚马逊应用科学家面试准备", Category = "日常工作", LinkedSessionIds = ["s-split"] },
                new() { TopicId = "manus-prep", Title = "Manus 笔试与真人面试准备", Category = "日常工作", LinkedSessionIds = ["s-split"] }
            ]
        };
        var splitWork = new PendingSessionWork(splitSession, true, "", "日常工作", splitSession.Messages);
        MemoryEngine.ApplyEvolutionPatch(v5, splitPatch, [splitWork], [splitSession], "h1", "model");
        Check(v5.Topics.Count == 2, "v5 keeps split topics for shared session");
        Check(v5.SyncedSessions["s-split"].AssignedTopicIds.Count == 2, "v5 cursor records all split topics");

        // V5 explicit mergeTopics works (e.g. merging two stages of same project)
        v5.Topics.Add(new TopicThread { TopicId = "manus-written", Title = "Manus 笔试作答", SessionIds = ["s-written"], LastActivity = now.AddDays(-2) });
        v5.SyncedSessions["s-written"] = new SessionSyncCursor { SessionId = "s-written", AssignedTopicId = "manus-written", AssignedTopicIds = ["manus-written"] };
        var mergePatch = new MemoryEvolutionPatch { MergeTopics = [new() { FromTopicId = "manus-written", IntoTopicId = "manus-prep" }] };
        MemoryEngine.ApplyEvolutionPatch(v5, mergePatch, [], [splitSession], "h2", "model");
        Check(v5.Topics.Count == 2 && v5.Topics.Any(t => t.TopicId == "manus-prep" && t.SessionIds.Contains("s-written")), "v5 explicit mergeTopics");
        Check(v5.SyncedSessions["s-written"].AssignedTopicId == "manus-prep" && v5.SyncedSessions["s-written"].AssignedTopicIds.SequenceEqual(["manus-prep"]), "v5 merge updates cursor list");

        // Unassigned substantive session is NOT permanently skipped when unchanged, and respects retry limit/cooldown
        var orphanSession = new SessionRecord(
            Id: "s-orphan", RawSessionId: "s-orphan", Source: "Antigravity", Title: "Agent design 讨论与 Manus 笔试",
            ProjectName: "Antigravity", WorkingDirectory: "", FilePath: "s-orphan.pb",
            Start: now.AddDays(-5), LastActivity: now.AddDays(-5), MessageCount: 6, UserMessageCount: 3,
            IsIndexOnly: false, RecentSnippet: "Manus 笔试作答",
            Messages: [
                new("user", "讲讲 agent design", now.AddDays(-5)),
                new("assistant", "要点如下", now.AddDays(-5)),
                new("user", "帮我整理 Manus 笔试作答", now.AddDays(-5)),
                new("assistant", "已生成作答", now.AddDays(-5))
            ]);
        var orphanFp = MemoryEngine.ComputeSessionFingerprint(orphanSession);
        v5.SyncedSessions["s-orphan"] = new SessionSyncCursor
        {
            SessionId = "s-orphan", Source = "Antigravity", SyncedMessageCount = 6,
            LastSyncedActivity = orphanSession.LastActivity, ContentFingerprint = orphanFp, AssignedTopicId = ""
        };
        var pending1 = MemoryEngine.AnalyzePendingWork([orphanSession], v5);
        Check(pending1.Items.Any(i => i.Session.Id == "s-orphan"), "unassigned unchanged session is retried");
        v5.SyncedSessions["s-orphan"].LastAttemptedAt = now;
        v5.SyncedSessions["s-orphan"].UnassignedRetryCount = 1;
        var pendingCooldown = MemoryEngine.AnalyzePendingWork([orphanSession], v5);
        Check(!pendingCooldown.Items.Any(i => i.Session.Id == "s-orphan"), "unassigned retry respects cooldown");
        v5.SyncedSessions["s-orphan"].LastAttemptedAt = now.AddHours(-7);
        v5.SyncedSessions["s-orphan"].UnassignedRetryCount = MemoryEngine.MaxUnassignedRetries;
        var pendingExhausted = MemoryEngine.AnalyzePendingWork([orphanSession], v5);
        Check(!pendingExhausted.Items.Any(i => i.Session.Id == "s-orphan"), "unassigned retry stops at max retries");

        Check(SessionReader.IsCodexInternalReviewSession("Guardian review", []), "filters guardian review by title");
        Check(SessionReader.IsCodexInternalReviewSession("other", [new("user", "The following is the Codex agent history whose request action you are assessing", now)]), "filters guardian review by prompt");

        // Cross-agent preference bootstrap -> incremental lifecycle
        var prefWork = new Workspace();
        prefWork.Core.Add(new Instruction("i1", "s1", "Codex", "p1", now.AddDays(-3), "执行请求", "我希望界面保持简洁美观，不要频繁加新弹窗", "", "已有回复", ["e1"], null));
        prefWork.Core.Add(new Instruction("i2", "s2", "Antigravity", "p2", now.AddDays(-2), "执行请求", "以后输出尽量简洁直接，优先给结论", "", "已有回复", ["e2"], null));
        prefWork.Core.Add(new Instruction("i3", "s3", "Claude Code", "p3", now.AddDays(-1), "执行请求", "不要冗余解释，直接给修改方案", "", "已有回复", ["e3"], null));
        var bootDraft = DreamEngine.PrepareCrossAgentPreferences(prefWork, ["Codex", "Antigravity", "Claude Code"], now);
        Check(bootDraft is { IsBootstrap: true } && bootDraft.Rows.Length == 3, "cross-agent preference bootstrap prepares all agents");
        var bootBatch = new DreamEngine.Batch([
            new("沟通偏好", "回复简洁优先结论", "跨项目回复保持简洁直接，优先给出结论和方案，避免冗余解释。", ["2", "3"], null)
        ]);
        var bootAdded = DreamEngine.ApplyCrossAgentPreferences(prefWork, bootDraft!, bootBatch, now);
        Check(bootAdded == 1 && prefWork.Preferences.Count == 1 && prefWork.LastPreferenceDream == now, "bootstrap commits preference and sets cursor");
        Check(DreamEngine.PrepareCrossAgentPreferences(prefWork, ["Codex", "Antigravity", "Claude Code"], now.AddHours(1)) == null, "incremental respects 12h cooldown");
        Check(DreamEngine.PrepareCrossAgentPreferences(prefWork, ["Codex", "Antigravity", "Claude Code"], now.AddHours(13)) == null, "incremental skips when no new multi-session cues");
        prefWork.Core.Add(new Instruction("i4", "s4", "Codex", "p4", now.AddHours(13), "执行请求", "以后代码改动默认跑完回归测试再汇报", "", "已有回复", ["e4"], null));
        prefWork.Core.Add(new Instruction("i5", "s5", "Antigravity", "p5", now.AddHours(13.5), "执行请求", "每次修改完必须运行测试验证", "", "已有回复", ["e5"], null));
        var incDraft = DreamEngine.PrepareCrossAgentPreferences(prefWork, ["Codex", "Antigravity", "Claude Code"], now.AddHours(14));
        Check(incDraft is { IsBootstrap: false } && incDraft.Rows.Length == 2, "incremental only reads new instructions after cursor");
    }

    static void Logs(string dir)
    {
        foreach (var (source, line) in new[] {
            ("Codex", """{"type":"response_item","payload":{"type":"message","role":"user","content":"测试分段中文输入"}}"""),
            ("Claude", """{"type":"user","message":{"role":"user","content":"测试分段中文输入"}}"""),
            ("Antigravity", """{"type":"USER_INPUT","content":"测试分段中文输入"}""") })
        {
            var path = Path.Combine(Directory.CreateDirectory(Path.Combine(dir,source,"logs","data")).FullName, "log.jsonl");
            var method = typeof(SessionReader).GetMethod($"Parse{source}FileIncremental", BindingFlags.NonPublic|BindingFlags.Static)!;
            object Parse(object? prior)
            {
                object?[] args = source == "Claude" ? [new FileInfo(path), prior, false, null] : [new FileInfo(path), prior, null];
                method.Invoke(null,args);
                return args[^1]!;
            }
            int Count(object state) => (int)state.GetType().GetProperty("TotalMessageCount")!.GetValue(state)!;
            File.WriteAllText(path, "{\"type\":\"session_meta\"}\r\n");
            var cache = Parse(null);
            Check(cache != null && Count(cache) == 0, source + " empty cache");
            var bytes = Encoding.UTF8.GetBytes(line + "\r\n");
            int split = Array.FindIndex(bytes, b => b >= 128) + 1;
            File.AppendAllText(path, line + "\n");
            using (var output = File.Open(path, FileMode.Append)) output.Write(bytes,0,split);
            var partial = Parse(cache);
            Check(Count(partial) == 1, source + " split UTF-8");
            using (var output = File.Open(path, FileMode.Append)) output.Write(bytes,split,bytes.Length-split);
            var complete = Parse(partial);
            Check(Count(complete) == 2 && Count(Parse(null)) == 2, source + " incremental parity");
            File.AppendAllText(path, line);
            var tail = Parse(complete);
            File.AppendAllText(path, "\n");
            Check(Count(tail) == 3 && Count(Parse(tail)) == 3, source + " no final newline");
        }
    }

    static void Cage()
    {
        var vmType = typeof(CageVmSync).GetNestedType("CageVmEndpoint", BindingFlags.NonPublic)!;
        var vm = Activator.CreateInstance(vmType, ["test", "", "", "config", "local", "localhost", 22]);
        var run = typeof(CageVmSync).GetMethod("RunSshText", BindingFlags.Static|BindingFlags.NonPublic)!;
        string? Read(string cmd, int timeout) => (string?)run.Invoke(null,
            [Path.Combine(AppContext.BaseDirectory,"Regression.exe"),vm,cmd,timeout]);
        Check(Read("drain", 5000) == "ok", "drain large stderr");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Check(Read("stall", 350) == null && sw.ElapsedMilliseconds < 5000, "terminate stalled pipe");
        var inspector = typeof(CageVmSync).GetNestedType("Qcow2Ext4Inspector", BindingFlags.NonPublic)!;
        var size = inspector.GetMethod("InodeSize", BindingFlags.Static|BindingFlags.NonPublic)!;
        var inode = new byte[128];
        inode[1] = 0x80;
        inode[4] = 1;
        inode[108] = 1;
        Check((long)size.Invoke(null,[inode])! == (1L << 32) + 1, "64 bit inode size");
    }

    static void Responses()
    {
        var method = typeof(GeminiClient).GetMethod("ExtractModelJsonText", BindingFlags.NonPublic | BindingFlags.Static)!;
        string Parse(string input) => (((string,string))method.Invoke(null, [input])!).Item1;
        Check(Parse("{}") == "" && Parse("""{"candidates":[]}""") == "", "missing or empty candidates");
        Check(Parse("""{"candidates":[{"content":{"parts":[{"text":"first"},{"thought":true,"text":"skip"},{"text":"last"}]}}]}""") == "firstlast", "response parts");
    }

    static IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var item in Children<T>(child)) yield return item;
        }
    }

    static void Capture(FrameworkElement root, string name, int width)
    {
        if (Environment.GetEnvironmentVariable("WHID_LAYOUT_PREVIEW") != "1") return;
        var bmp = new RenderTargetBitmap(width, 784, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var file = File.Create($"{name}.png");
        encoder.Save(file);
    }

    // Run the real dispatcher for async animations, without invoking production startup.
    static void Layout(string dir)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/WhatHaveIDone;component/UI/Styles.xaml", UriKind.Relative)
        });
        ThemeManager.Apply(app.Resources, true, .8);
        var hub=new MemoryHub(dir,()=>new MemoryDocument(),()=>[],()=>"test",()=>Task.CompletedTask,_=>false);
        var page=(FrameworkElement)hub.Content;
        page.Measure(new Size(620,480));page.Arrange(new Rect(0,0,620,480));page.UpdateLayout();
        Check(Children<TabControl>(page).Single().Items.Count==3,"memory hub opens at minimum size");
        var log = Children<DataGrid>(page).Single();
        Check(log.Columns[^1].Visibility == Visibility.Collapsed, "compact receipts keep the version in a tooltip");
        foreach (bool dark in new[] {false, true})
        {
            ThemeManager.Apply(app.Resources, dark, .8);
            foreach (var name in ClientReceipt.Clients)
            {
                var icon = new ClientIcon { Client = name };
                Check(icon.Source is { Width: > 0, Height: > 0 }, $"client icon {name}, dark={dark}");
            }
        }
        Check(new ClientIcon { Client = "custom" }.Visibility == Visibility.Collapsed, "unknown client has no unrelated logo");
        page.Measure(new Size(780,640));page.Arrange(new Rect(0,0,780,640));page.UpdateLayout();
        Check(log.Columns[^1].Visibility == Visibility.Visible, "full receipts restore the version column");
        if(Environment.GetEnvironmentVariable("WHID_HUB_PREVIEW") is {Length:>0} output)
        {
            var items=ClientReceipt.Clients.Select((id,i)=>new{Name=id,DisplayName=MemoryHub.ClientName(id),Event=i>2?"暂无记录":i==1?"无变化":"完整快照",
                Checked=i>2?"—":"12-20 09:10:20",Delivered=i>2?"—":"12-20 09:08:10",Version=i>2?"—":"5DC3AF09622008E11B02"}).ToArray();
            Children<TextBlock>(page).First(x=>x.Text=="记忆与同步").Text="记忆与同步 · 示例数据";
            Children<DataGrid>(page).Single().ItemsSource=items;
            page.Measure(new Size(780,640));page.Arrange(new Rect(0,0,780,640));page.UpdateLayout();
            var bitmap=new RenderTargetBitmap(780,640,96,96,PixelFormats.Pbgra32);
            bitmap.Render(page);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create(output);
            png.Save(stream);
        }
        hub.Close();
        var original = (SolidColorBrush)ThemeManager.GetBrush("CardBgBrush");
        var oldAlpha = original.Color.A;
        ThemeManager.Apply(app.Resources, true, .55);
        Check(ReferenceEquals(original,ThemeManager.GetBrush("CardBgBrush")) && original.Color.A != oldAlpha, "live opacity");
        var data = new MemoryDocument { Topics = [new() { TopicId = "demo", Title = "示例项目", NextGoals =
            ["第一项目标","第二项目标","第三项目标","第四项目标","第五项目标"] }] };
        data.Work.Preferences.Add(new UserPreference {Title="简洁中文",Rule="优先说明结论，保留数字和证据。",State=PreferenceState.ExitCandidate,ReviewReason="来源已移除"});
        data.Work.Preferences.Add(new UserPreference {Title="历史条目",Rule="已过期的规则",State=PreferenceState.Retired});
        SceneSyncEngine.Sync(data);
        AtomicJson.Save(Path.Combine(dir, "memory.json"), data);
        var sample=new MemoryDocument{Work=DigestTests.Example()};
        var detail = new DirectionWindow(sample.Work,new(),["Codex"],()=>{});
        detail.ShowCore(sample);
        var content = (FrameworkElement)detail.Content;
        content.Measure(new Size(980,784));content.Arrange(new Rect(0,0,980,784));content.UpdateLayout();
        Capture(content,"CoreReading",980);
        Check(!Children<TextBlock>(content).Any(t=>t.Text.Contains("我查了很多")||t.Text.Contains("找到了 帮我存起来")),"no excerpts on reading page");
        Check(Children<TextBlock>(content).Any(t=>t.Text.Contains("普通版就足够")),"conclusion visible");
        content.Measure(new Size(900,620));
        content.Arrange(new Rect(0,0,900,620));
        var history=Children<Button>(content).First(x=>x.Content?.ToString()=="指令记录");
        history.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Children<TextBlock>(content).Any(x=>x.Text.Contains("我查了很多")),"history keeps original");
        var back=Children<Button>(content).First(x=>x.Content?.ToString()=="看结论");
        back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!Children<TextBlock>(content).Any(x=>x.Text.Contains("我查了很多")),"return to digest");
        Check(detail.Projects.Items.Count>0,"direction window loads evidence");
        var create = Children<Button>(content).Single(x=>x.Content?.ToString()=="＋ 新建方向");
        create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(detail.Directions.Items.Count==1,"direction create");
        foreach(var tab in Children<Button>(content).Where(x=>x.Tag is string).ToArray())
        {
            tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            content.Measure(new Size(720,500));content.Arrange(new Rect(0,0,720,500));
            Capture(content,"Direction"+tab.Tag,720);
            Check(detail.Body.Children.Count>0,$"panel {tab.Content}");
        }
        detail.Close();
        var window = new MainWindow(dir);
        typeof(MainWindow).GetField("_isLoaded", BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(window,true);
        var root = (FrameworkElement)window.Content;
        var actual=(MemoryDocument)typeof(MainWindow).GetField("_memory",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
        var live=actual.Work;
        live.Preferences=[
            new(){Category="沟通偏好",Title="回复风格",Source="Claude Code",Rule="回答先说结论，再解释关键依据。"},
            new(){Category="沟通偏好",Title="文字润色",Source="Codex",Rule="润色时保留原意和语气，尽量少改。"},
            new(){Category="编码风格",Title="回归测试",Source="Codex",Rule="修改代码后，运行相关测试并报告结果。"},
            new(){Category="工作习惯",Title="修改前先看草稿",Source="Claude Code",Rule="大幅修改文稿前先给出草稿，保留原文和关键数据，等我确认以后再替换原文件。"},
            new(){Category="工具与算力",Title="训练环境",Source="Antigravity",Rule="需要 GPU 训练时，优先考虑 Google Colab。"},
            new(){Category="工具与算力",Title="文件存储",Source="Antigravity",Rule="需要长期保留的文件，优先存到 Google Drive。"}];
        live.Directions=[
            new(){Id="empty",Name="待整理的项目",Progress=DateTimeOffset.Now.AddDays(1)},
            new(){Id="v",Name="博士论文 1010",NativeRoot=@"D:\work\thesis_1010",WorkspaceRoots=[@"D:\work\thesis_1010"],Progress=DateTime.Today.AddDays(-3)},
            new(){Id="p",Name="博士学位论文",LinkedTopicId="paper",WorkspaceRoots=[@"D:\work\thesis_1022"],Progress=DateTime.Today.AddHours(15).AddMinutes(20),CurrentCopy="_claude_1022"},
            new(){Id="q",Name="A 股多因子研究",Progress=DateTime.Today.AddDays(-1)},
            new(){Id="w",Name="桌面悬浮窗",Progress=DateTime.Today.AddDays(-2)}];
        live.Facts=[
            new("1","1","p","修改范围","修改范围","保留原来的引用编号和公式编号。","Claude"),
            new("2","2","p","编译方式","编译方式","用 XeLaTeX 编译主文件。","Codex"),
            new("5","5","v","场景规范","Writing style","Retain the original phrasing and avoid unnecessary edits.","Claude",CopyRoot:@"D:\work\thesis_1010"),
            new("6","6","v","场景规范","参考文献","保留原始出版信息。","Claude",CopyRoot:@"D:\work\thesis_1010"),
            new("7","7","p","路径参考","源码位置","章节源码","Claude",@"D:\work\thesis_1022\src"),
            new("3","3","q","交易成本","回测","回测时计入手续费和滑点。","Codex"),
            new("4","4","w","界面","宽度","优先适配 386 宽的窄窗口。","Antigravity")];
        live.ChineseSummaries[DreamEngine.SummaryKey("Writing style",live.Facts[2].Text,"5")]=new("写作风格","保留原有措辞，避免不必要的改写。");
        var originalTitle=window.HeaderSubtitle.Text;
        window.HeaderSubtitle.Text="已连接 3 个 Agent";
        window.TabCoreMemory.IsChecked=true;
        Check(window.WindowStyle==WindowStyle.None && Children<Button>(root).Count(b=>b.ToolTip as string=="收起到系统托盘")==1,
            "one tray action, no duplicate close or native caption");
        Check(Children<TextBlock>(window.ContentHost).Any(t=>t.Text=="等待 MCP 读取"),"MCP read not claimed on initial display");
        window.MarkMcpRead();
        void ShowMemoryPage(bool personal,int width,string mode)
        {
            var target=Children<Button>(window.ContentHost).Single(b=>b.Content as string==(personal?"个人偏好 · 6":"项目偏好 · 3"));
            target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            typeof(MainWindow).GetMethod("RenderCurrentTab",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,[false]);
            root.Measure(new Size(width,784));
            root.Arrange(new Rect(0,0,width,784));
            root.UpdateLayout();
            window.ContentHost.BeginAnimation(UIElement.OpacityProperty,null);
            var strings=Children<TextBlock>(window.ContentHost).Select(t=>t.Text).ToArray();
            string text=string.Join(" ",strings);
            Check(text.Contains("MCP 最近读取") && (personal?text.Contains("回复风格") && text.Contains("Claude"):
                text.Contains("5 条") && text.Contains("学术与论文") && text.Contains("写作风格")
                && !text.Contains("待整理的项目") && text.Contains("暂无偏好的项目 · 1")
                && text.Contains("参考文献")== (width>=720) && text.Contains("查看其余 2 条")== (width<720)),
                $"memory hierarchy {personal} {width} {mode}");
            Check(text.Contains(personal?"Colab":"XeLaTeX") && !text.Contains("共享") && !text.Contains("交接")
                && !text.Contains("项目约定") && !text.Contains("导入") && !text.Contains("L4"),$"memory content {personal} {width} {mode}");
            Check(Children<Button>(window.ContentHost).All(b=>b.ActualWidth>0 &&
                b.TranslatePoint(new Point(0,0),root).X+b.ActualWidth<=width+1),$"memory controls fit {width} {mode}");
            Capture(root,(personal?"Personal":"Project")+width+mode,width);
            if(!personal && width==386 && mode=="Dark")
            {
                void Click(string name)
                {
                    var b=Children<Button>(window.ContentHost).Single(b=>b.Content is string str && str.Contains(name));
                    b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    root.Measure(new Size(width,784));root.Arrange(new Rect(0,0,width,784));root.UpdateLayout();
                }
                Click("暂无偏好");
                Check(Children<TextBlock>(window.ContentHost).Any(t=>t.Text=="待整理的项目"),"expand empty project drawer");
                Click("暂无偏好");
                Click("查看其余");
                Check(Children<TextBlock>(window.ContentHost).Any(t=>t.Text=="参考文献"),"narrow shows all on request");
                Click("收起更多");
            }
        }
        foreach(var width in new[]{386,468,880})
        foreach(var dark in new[]{true,false})
        {
            ThemeManager.Apply(app.Resources,dark,.78);
            window.Width=width;
            typeof(MainWindow).GetMethod("UpdateHeaderLayout",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(window,null);
            ShowMemoryPage(false,width,dark?"Dark":"Light");
            ShowMemoryPage(true,width,dark?"Dark":"Light");
        }
        // A populated preview similar to a thesis with multiple local copies.
        var snapshot=MemoryStore.Clone(actual);
        var demo=snapshot.Work;
        demo.Facts.RemoveAll(f=>f.DirectionId=="q"||f.DirectionId=="w");
        demo.Directions.Add(new(){Id="s",Name="RareGen · 补充材料",Progress=DateTime.Today.AddDays(-1)});
        demo.Directions.Add(new(){Id="visa",Name="签证材料"});
        demo.Directions.Add(new(){Id="report",Name="重点基金进展报告"});
        demo.Facts.Add(new("r1","r1","s","场景规范","英文措辞","避免重复的模板句。","Claude"));
        demo.Facts.Add(new("r2","r2","s","编译方式","补充材料","独立编译补充材料。","Claude"));
        foreach(var label in new[]{"正文标点","实验对比","参考文献格式","章节小结","修改前审阅","附录排版","图表编号"})
            demo.Facts.Add(new(label,label,"v","场景规范",label,"修改"+label+"前先核对原稿。","Claude",CopyRoot:@"D:\work\thesis_1010"));
        typeof(MainWindow).GetField("_memory",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(window,snapshot);
        window.Width=386;
        ThemeManager.Apply(app.Resources,false,.78);
        typeof(MainWindow).GetMethod("UpdateHeaderLayout",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
        Children<Button>(window.ContentHost).Single(b=>b.Content as string=="项目偏好 · 3").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        root.Measure(new Size(386,784));root.Arrange(new Rect(0,0,386,784));root.UpdateLayout();
        var listText=Children<TextBlock>(window.ContentHost).Select(t=>t.Text).ToArray();
        Check(!listText.Contains("开发与工具") && listText.Contains("12 条") && listText.Contains("2 条") && listText.Contains("查看其余 9 条")
            && !listText.Contains("签证材料") && listText.Contains("›  暂无偏好的项目 · 5"),"12 thesis facts plus separate paper and five hidden cards");
        Check(Children<Border>(window.ContentHost).Any(b=>b.ContextMenu?.Items.OfType<MenuItem>().Any(i=>i.Header?.ToString()=="拆分项目")==true),"context menu exposes reversible split");
        Capture(root,"Thesis386Light",386);
        typeof(MainWindow).GetField("_memory",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(window,actual);
        window.TabFocus.IsChecked=true;
        window.TabCoreMemory.IsChecked=true;
        window.Width=386;
        var originalRule=live.Preferences[0].Rule;
        live.Preferences[0].Rule=string.Concat(Enumerable.Repeat("重要条件需要保留完整内容。",20))+"例外规则";
        ShowMemoryPage(true,386,"Long");
        var expand=Children<Button>(window.ContentHost).First(b=>Children<TextBlock>(b).Any(t=>t.Text.EndsWith("例外规则")) && Children<TextBlock>(b).Any(t=>t.Text=="展开全文" && t.Visibility==Visibility.Visible));
        expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        root.Measure(new Size(386,784));
        root.Arrange(new Rect(0,0,386,784));
        root.UpdateLayout();
        Check(Children<TextBlock>(window.ContentHost).Any(t=>t.Text=="收起") &&
            Children<TextBlock>(window.ContentHost).Any(t=>t.Text.EndsWith("例外规则") && double.IsInfinity(t.MaxHeight)),"long preference expands fully");
        live.Preferences[0].Rule=originalRule;
        window.HeaderSubtitle.Text=originalTitle;
        window.TabFocus.IsChecked=true;
        foreach (var width in new[] { 386, 468, 880 })
        {
            ThemeManager.Apply(app.Resources, width != 468, .78);
            window.Width = width;
            typeof(MainWindow).GetMethod("UpdateHeaderLayout", BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
            foreach (var tab in new[] {window.TabSessions,window.TabMindMap,window.TabCoreMemory,window.TabFocus})
            {
                tab.IsChecked = true;
                root.Measure(new Size(width,784));
                root.Arrange(new Rect(0,0,width,784));
                root.UpdateLayout();
                window.ContentHost.BeginAnimation(UIElement.OpacityProperty, null);
                Capture(root, tab.Name + width, width);
                Check(window.ContentHost.Children.Count > 0, $"layout {width} {tab.Name}");
            }
        }
        var more = Children<Button>(window.ContentHost).Single(b => b.Content?.ToString() == "展开其余 1 条");
        more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Children<Button>(window.ContentHost).Any(b => b.Content?.ToString() == "收起"), "show all goals");
        var todo = Children<Border>(window.ContentHost).First(b => b.ToolTip?.ToString() == "点击勾选完成，自动上移至已完成");
        todo.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0,
            System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        Check(new MemoryStore(dir).Open().Topics.Single().DoneItems.Count == 1,
            "persist click before animation ends");
        window.TabMindMap.IsChecked = true;
        var canvas = Children<Canvas>(window.ContentHost).First(c => c.RenderTransform is TransformGroup);
        var transforms = (TransformGroup)canvas.RenderTransform;
        ((TranslateTransform)transforms.Children[1]).X = 93;
        ((ScaleTransform)transforms.Children[0]).ScaleX = 1.2;
        var fold = Children<Border>(canvas).First(b => b.Child is TextBlock { Text: "收起" });
        fold.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0,
            System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        var rebuilt = Children<Canvas>(window.ContentHost).First(c => c.RenderTransform is TransformGroup);
        Check(Children<Border>(rebuilt).Any(b => b.Child is TextBlock { Text: "展开" }), "auto branch fold");
        var restored = (TransformGroup)rebuilt.RenderTransform;
        Check(((TranslateTransform)restored.Children[1]).X == 93 &&
            ((ScaleTransform)restored.Children[0]).ScaleX == 1.2, "restore pan and zoom");
        window.TabFocus.IsChecked = true;
        var card = window.ContentHost.Children[0];
        window.OpacitySlider.Value = .4;
        Check(ReferenceEquals(card,window.ContentHost.Children[0]), "slider keeps cards");
        window.ContentHost.BeginAnimation(UIElement.OpacityProperty, null);
        ThemeManager.Apply(app.Resources, true, .85);
        window.SettingsDrawer.Visibility = Visibility.Visible;
        root.Measure(new Size(468,784));
        root.Arrange(new Rect(0,0,468,784));
        Capture(root, "Settings", 468);
        root.Measure(new Size(386,480));
        root.Arrange(new Rect(0,0,386,480));
        root.UpdateLayout();
        Check(Children<ScrollViewer>(window.SettingsDrawer).Any(v=>v.ScrollableHeight > 0)
            && window.MainScroll.ActualHeight > 0, "minimum window can scroll settings and content");
        Check(window.TabFocus.ActualWidth >= 60 && window.SyncButton.TranslatePoint(new Point(window.SyncButton.ActualWidth,0),root).X <= 386,
            "minimum width keeps navigation and sync in view");
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        Check(window.TabFocus.IsChecked == true && window.ContentHost.Children.Count > 0, "animation after tab switch");
        Check(window.AutoEvolveCheck.Template != null && window.OpacitySlider.Template != null,"settings templates");
    }

    static void Storage(string dir)
    {
        var path = Path.Combine(dir,"test.json");
        Check(AtomicJson.Save(path,new AppSettings { GlassOpacity=.55 }) &&
            AtomicJson.Save(path,new AppSettings { GlassOpacity=.88 }), "atomic replace");
        File.WriteAllText(path, "{");
        Check(AtomicJson.Load<AppSettings>(path)?.GlassOpacity == .55,"backup recovery");
        Check(AtomicJson.Save(path,new AppSettings()) && Directory.GetFiles(dir,"*.corrupt-*").Length == 1
            && AtomicJson.Load<AppSettings>(path+".bak")?.GlassOpacity == .55,"preserve damaged file and good backup");
    }
}
