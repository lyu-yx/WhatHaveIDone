using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace WhatHaveIDone;

internal static class EntryPoint
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Prompt checks run on every turn. Do not load WPF themes or initialize a desktop window.
        if (args is ["--memory-hook", var client]) return MemoryHook.Run(client,AutoMemory.Root);
        if (args is ["--memory-hook", var adapter, "--data-dir", var root] && Path.IsPathFullyQualified(root))
            return MemoryHook.Run(adapter,Path.GetFullPath(root));
        if (args.Contains("--memory-hook")) return 2;
        App.Main();
        return Environment.ExitCode;
    }
}

public partial class App : Application
{
    private const string MutexName = "WhatHaveIDone.SingleInstance.v2";
    private const string WakeEventName = "WhatHaveIDone.WakeUpEvent.v2";

    private Mutex? _mutex;
    private EventWaitHandle? _wakeEvent;
    private EventWaitHandle? _mcpReadEvent;
    private EventWaitHandle? _memoryChangedEvent;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        CrashLog.Rotate(CrashPath);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogCrash(args.Exception);
            args.SetObserved();
        };

        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash(args.Exception);
            args.Handled = false;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) LogCrash(ex);
        };

        // Native local stdio MCP Server mode: runs cleanly without creating any WPF window or touching GUI mutex
        var bridge = e.Args.Contains("--mcp-bridge", StringComparer.OrdinalIgnoreCase);
        if (bridge || e.Args.Contains("--mcp", StringComparer.OrdinalIgnoreCase))
        {
            var dataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WhatHaveIDone");
            var idx = Array.FindIndex(e.Args, a => string.Equals(a, "--data-dir", StringComparison.OrdinalIgnoreCase));
            if (idx >= 0 && idx + 1 < e.Args.Length && !string.IsNullOrWhiteSpace(e.Args[idx + 1]))
                dataDir = e.Args[idx + 1];
            Shutdown(bridge ? McpBridge.Run(dataDir) : McpServer.RunStdio(dataDir));
            return;
        }

        if (e.Args is ["--memory-hub"] || (e.Args.Length==0 &&
            string.Equals(Path.GetFileName(Environment.ProcessPath),"WhidMemoryHub.exe",StringComparison.OrdinalIgnoreCase)))
        {
            MemoryHub.ShowStandalone();
            Shutdown();
            return;
        }
        if (e.Args.Contains("--enable-auto-memory", StringComparer.OrdinalIgnoreCase))
        {
            Shutdown(AutoMemory.Enable(AutoMemory.Home) ? 0 : 1);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--install-mcp", StringComparison.OrdinalIgnoreCase)))
        {
            var report = McpInstaller.InstallAll();
            try { Console.WriteLine(report.Summary); } catch { }
            Shutdown(report.ClaudeUpdated || report.CodexUpdated || report.AntigravityUpdated ? 0 : 1);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--diag", StringComparison.OrdinalIgnoreCase)))
        {
            RunDiagnostics(e.Args);
            Shutdown(0);
            return;
        }

        bool headless = e.Args.Any(a => string.Equals(a, "--evolve", StringComparison.OrdinalIgnoreCase));
        _mutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            if (headless) { Shutdown(2); return; }
            try
            {
                using var existingWake = EventWaitHandle.OpenExisting(WakeEventName);
                existingWake.Set();
            }
            catch { }
            Shutdown();
            return;
        }

        if (headless)
        {
            UserOptions.Current = AtomicJson.Load<AppSettings>(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WhatHaveIDone", "settings.json")) ?? new();
            Shutdown(RunHeadlessEvolution(e.Args));
            return;
        }

        _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        var wakeThread = new Thread(() =>
        {
            try
            {
                while (_wakeEvent.WaitOne())
                {
                    Dispatcher.BeginInvoke(() => _mainWindow?.RestoreAndActivate());
                }
            }
            catch { }
        })
        { IsBackground = true, Name = "WhatHaveIDone.WakeListener" };
        wakeThread.Start();

        _memoryChangedEvent = new EventWaitHandle(false, EventResetMode.AutoReset, MemoryStore.MemoryChangedEventName);
        _mcpReadEvent = new EventWaitHandle(false, EventResetMode.AutoReset, MemoryStore.McpReadEventName);
        WaitHandle[] notifications = [_memoryChangedEvent, _mcpReadEvent];
        var memThread = new Thread(() =>
        {
            try
            {
                while (true)
                {
                    if (WaitHandle.WaitAny(notifications) == 0)
                        Dispatcher.BeginInvoke(() => _mainWindow?.ReloadFromExternalChange());
                    else
                        Dispatcher.BeginInvoke(() => _mainWindow?.MarkMcpRead());
                }
            }
            catch { }
        })
        { IsBackground = true, Name = "WhatHaveIDone.MemoryChangeListener" };
        memThread.Start();

        _mainWindow = new MainWindow();
        MainWindow = _mainWindow;
        _mainWindow.Show();
    }

    private static void RunDiagnostics(string[] args)
    {
        var sw = Stopwatch.StartNew();
        var scan = SessionReader.Scan();
        sw.Stop();

        var sb = new StringBuilder();
        sb.AppendLine($"WhatHaveIDone Diagnostics ({DateTime.Now:yyyy-MM-dd HH:mm:ss})");
        sb.AppendLine($"Scan time: {sw.ElapsedMilliseconds} ms");
        sb.AppendLine($"Total sessions parsed: {scan.Sessions.Count} (live={scan.Sessions.Count(s => !s.IsIndexOnly)}, indexOnly={scan.Sessions.Count(s => s.IsIndexOnly)})");
        sb.AppendLine($"GEMINI_API_KEY configured: {GeminiClient.HasApiKeyConfigured()}");
        sb.AppendLine("\nAgents:");
        foreach (var st in scan.AgentStatuses)
            sb.AppendLine($"- {st.Name}: detected={st.IsDetected}, total={st.TotalSessions}, recent24h={st.Recent24hSessions}");

        var outIdx = Array.FindIndex(args, a => string.Equals(a, "--out", StringComparison.OrdinalIgnoreCase));
        if (outIdx >= 0 && outIdx + 1 < args.Length)
        {
            File.WriteAllText(args[outIdx + 1], sb.ToString(), Encoding.UTF8);
        }
        else
        {
            var defaultOut = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WhatHaveIDone",
                "diag.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(defaultOut)!);
            File.WriteAllText(defaultOut, sb.ToString(), Encoding.UTF8);
        }
    }

    private static int RunHeadlessEvolution(string[] args)
    {
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WhatHaveIDone");
        Directory.CreateDirectory(dataDir);
        int exit = 0;
        var logPath = Path.Combine(dataDir, "evolve_test.txt");
        var sb = new StringBuilder();
        try
        {
            var sw = Stopwatch.StartNew();
            var store = new MemoryStore(dataDir);
            var memory = store.Open();
            RequestBudget.Folder=store.Folder;
            if (store.ReadOnly) throw new InvalidDataException(store.Warning);
            UserOptions.Current = AtomicJson.Load<AppSettings>(Path.Combine(store.Folder,"settings.json")) ?? new();
            var scan = SessionReader.Scan();
            string[] enabled = ["Claude Code","Antigravity","Codex"];
            CoreMemory.Refresh(memory,EvidenceIndex.Snapshot(enabled));
            var force = args.Any(a => string.Equals(a, "--force", StringComparison.OrdinalIgnoreCase));
            var work = MemoryEngine.AnalyzePendingWork(scan.Sessions, memory, forceReanalyze: force);
            sb.AppendLine($"Scanned {scan.Sessions.Count} sessions in {sw.ElapsedMilliseconds}ms; pending={work.UnsyncedSessionCount} (score={work.ActivityScore:0.0})");
            if (work.Items.Count > 0)
            {
                var prepared = GeminiClient.PrepareEvolution(work, memory, force ? "全量主题重聚类" : "自动构建长期主题记忆");
                sb.AppendLine($"Prepared prompt: {prepared.CharacterCount} chars (~{prepared.EstimatedTokens} tokens, saved ~{prepared.EstimatedTokensSaved} tokens), {prepared.SessionCount} sessions, {prepared.MessageCount} msgs");
                var apiSw = Stopwatch.StartNew();
                var res = Task.Run(() => GeminiClient.EvolveMemoryAsync(prepared)).GetAwaiter().GetResult();
                apiSw.Stop();
                if (force) return AtomicJson.Save(Path.Combine(store.Folder,"review.json"),res.Patch)?0:1;
                CoverageLedger.Record(memory,prepared);
                CoreDigest.Record(memory.Work,prepared.ProcessedItems.SelectMany(i=>i.DeltaMessages).ToArray(),res.Patch.Digests);
                MemoryEngine.ApplyEvolutionPatch(memory, res.Patch, prepared.ProcessedItems, scan.Sessions, prepared.InputHash, res.ModelUsed);
                memory.RecordSync(false, DateTime.Today);
                memory.EstimatedTokensToday += prepared.EstimatedTokens;
                memory.EstimatedTokensSavedToday += prepared.EstimatedTokensSaved;
                if (!store.Save(memory)) throw new IOException(AtomicJson.Warning);
                sb.AppendLine($"SUCCESS via {res.ModelUsed} in {apiSw.ElapsedMilliseconds}ms! Topics={memory.Topics.Count}");
            }
            else
            {
                sb.AppendLine("No pending work.");
            }
        }
        catch (Exception ex)
        {
            exit = 1;
            sb.AppendLine("ERROR: " + GeminiClient.RedactSecrets(ex.ToString()));
        }
        File.WriteAllText(logPath, sb.ToString(), Encoding.UTF8);
        return exit;
    }

    private static string CrashPath => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "WhatHaveIDone", "crash.log");

    internal static void LogCrash(Exception ex) => CrashLog.Write(CrashPath, ex);

    protected override void OnExit(ExitEventArgs e)
    {
        try { _wakeEvent?.Dispose(); } catch { }
        try { _mcpReadEvent?.Dispose(); } catch { }
        try { _memoryChangedEvent?.Dispose(); } catch { }
        try { _mutex?.ReleaseMutex(); } catch { }
        try { _mutex?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
