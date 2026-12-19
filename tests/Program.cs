using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WhatHaveIDone;

internal static class Program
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
        if(args.FirstOrDefault()=="--native-check")
        {
            var snapshot=new MemoryStore(args[1]).ReloadLatest()??throw new InvalidDataException();
            var scan=AgentMemoryImporter.Scan(args[2],Path.Combine(args[1],"cage_mirror"),["Claude Code","Codex","Antigravity"]);
            SceneSyncEngine.Sync(snapshot);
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
            Source = new Uri("/WhatHaveIDone;component/Styles.xaml", UriKind.Relative)
        });
        ThemeManager.Apply(app.Resources, true, .8);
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
        var preview=AgentMemoryImporter.Scan(Path.Combine(dir,"test-profile"),null,["Claude Code"]);
        typeof(MainWindow).GetField("_nativePreview", BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(window,preview);
        typeof(MainWindow).GetField("_pyramidCollapsed", BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(window,true);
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
                if(tab==window.TabCoreMemory)
                {
                    var buttons=Children<Button>(window.ContentHost).Where(b=>b.Content is string label &&
                        (label.Contains("确认导入")||label.Contains("整理记忆")||label.Contains("已退出偏好"))).ToArray();
                    Check(buttons.Length==3&&buttons.All(b=>b.ActualWidth>0 &&
                        b.TranslatePoint(new Point(0,0),root).X+b.ActualWidth<=width+1),$"federation controls fit {width}");
                }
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
