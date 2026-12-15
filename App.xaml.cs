using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace WhatHaveIDone;

public partial class App : Application
{
    private const string MutexName = "WhatHaveIDone.SingleInstance.v2";
    private const string WakeEventName = "WhatHaveIDone.WakeUpEvent.v2";

    private Mutex? _mutex;
    private EventWaitHandle? _wakeEvent;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash(args.Exception);
            args.Handled = false;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) LogCrash(ex);
        };

        if (e.Args.Any(a => string.Equals(a, "--diag", StringComparison.OrdinalIgnoreCase)))
        {
            RunDiagnostics(e.Args);
            Shutdown(0);
            return;
        }

        if (e.Args.Any(a => string.Equals(a, "--evolve", StringComparison.OrdinalIgnoreCase)))
        {
            RunHeadlessEvolution(e.Args);
            Shutdown(0);
            return;
        }

        _mutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            try
            {
                using var existingWake = EventWaitHandle.OpenExisting(WakeEventName);
                existingWake.Set();
            }
            catch { }
            Shutdown();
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
            sb.AppendLine($"- {st.Name}: detected={st.IsDetected}, total={st.TotalSessions}, recent24h={st.Recent24hSessions}, path={st.DiscoveredPath} ({st.Detail})");

        sb.AppendLine("\nTop 10 recent sessions:");
        foreach (var s in scan.Sessions.Take(10))
            sb.AppendLine($"- [{s.Source}] ({s.ProjectName}) {s.Title} | msgs={s.MessageCount} (user={s.UserMessageCount}) | {s.LastActivity.LocalDateTime:yyyy-MM-dd HH:mm} | indexOnly={s.IsIndexOnly}");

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

    private static void RunHeadlessEvolution(string[] args)
    {
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WhatHaveIDone");
        Directory.CreateDirectory(dataDir);
        var memPath = Path.Combine(dataDir, "memory.json");
        var logPath = Path.Combine(dataDir, "evolve_test.txt");
        var sb = new StringBuilder();
        try
        {
            var sw = Stopwatch.StartNew();
            var scan = SessionReader.Scan();
            var memory = new MemoryDocument();
            if (File.Exists(memPath))
            {
                var loaded = System.Text.Json.JsonSerializer.Deserialize<MemoryDocument>(
                    File.ReadAllText(memPath),
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (loaded is not null && loaded.SchemaVersion >= 3) memory = loaded;
            }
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
                if (force) { memory.Topics.Clear(); memory.SyncedSessions.Clear(); }
                MemoryEngine.ApplyEvolutionPatch(memory, res.Patch, prepared.ProcessedItems, scan.Sessions, prepared.InputHash, res.ModelUsed);
                memory.ApiCallsDate = DateTime.Today.ToString("yyyy-MM-dd");
                memory.ApiCallsToday++;
                memory.EstimatedTokensToday += prepared.EstimatedTokens;
                memory.EstimatedTokensSavedToday += prepared.EstimatedTokensSaved;
                File.WriteAllText(memPath, System.Text.Json.JsonSerializer.Serialize(memory, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                sb.AppendLine($"SUCCESS via {res.ModelUsed} in {apiSw.ElapsedMilliseconds}ms! Topics={memory.Topics.Count}");
            }
            else
            {
                sb.AppendLine("No pending work.");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("ERROR: " + GeminiClient.RedactSecrets(ex.ToString()));
        }
        File.WriteAllText(logPath, sb.ToString(), Encoding.UTF8);
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WhatHaveIDone");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {GeminiClient.RedactSecrets(ex.ToString())}\n\n", Encoding.UTF8);
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _wakeEvent?.Dispose(); } catch { }
        try { _mutex?.ReleaseMutex(); } catch { }
        try { _mutex?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
