using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace WhatHaveIDone;

/// <summary>
/// Locates and activates the exact running Coding Agent window (across all monitors) or resumes/opens
/// the corresponding project/session in Antigravity, Claude Code, Claude Cage VM, or Codex.
/// </summary>
internal static class AgentLauncher
{
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    private const int SW_RESTORE = 9;
    private const int SW_SHOW = 5;
    private const uint GW_OWNER = 4;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const int DWMWA_CLOAKED = 14;
    private const int ASFW_ANY = -1;

    private static long GetExStyle(IntPtr hWnd) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, GWL_EXSTYLE).ToInt64() : GetWindowLong32(hWnd, GWL_EXSTYLE);

    internal sealed record TopWindowInfo(IntPtr Hwnd, string Title, string ProcessName, bool IsMinimized = false, long Area = 0);

    public static string JumpToSession(SessionRecord session)
    {
        return session.Source switch
        {
            "Antigravity" => JumpToAntigravity(session),
            "Claude · Cage" => JumpToCage(session),
            "Claude Code" => JumpToClaudeHost(session),
            "Codex" => JumpToCodex(session),
            _ => OpenDirectoryFallback(session)
        };
    }

    internal static string? BuildCodexThreadUri(string? rawSessionId) =>
        ValidSessionId(rawSessionId) ? $"codex://threads/{rawSessionId}" : null;

    internal static bool MatchesAnyTopicSessionId(SessionRecord s, HashSet<string> idSet)
    {
        if (idSet.Contains(s.Id)) return true;
        if (string.Equals(s.Source, "Codex", StringComparison.OrdinalIgnoreCase) && ValidSessionId(s.RawSessionId))
        {
            if (idSet.Contains(SessionReader.MakeStableId("codex", s.RawSessionId))
                || idSet.Contains(SessionReader.MakeStableId("codex-idx", s.RawSessionId)))
                return true;
        }
        return false;
    }

    internal static Dictionary<string, SessionRecord> BuildSessionMap(IReadOnlyList<SessionRecord> allSessions)
    {
        var map = new Dictionary<string, SessionRecord>(StringComparer.OrdinalIgnoreCase);
        // Prefer live (non-index-only) sessions over index-only fallbacks when both exist
        foreach (var s in allSessions.OrderBy(x => x.IsIndexOnly).ThenByDescending(x => x.LastActivity))
        {
            map.TryAdd(s.Id, s);
            if (string.Equals(s.Source, "Codex", StringComparison.OrdinalIgnoreCase) && ValidSessionId(s.RawSessionId))
            {
                map.TryAdd(SessionReader.MakeStableId("codex", s.RawSessionId), s);
                map.TryAdd(SessionReader.MakeStableId("codex-idx", s.RawSessionId), s);
            }
        }
        return map;
    }

    public static string JumpToTopic(TopicThread topic, IReadOnlyList<SessionRecord> allSessions, string? preferredSource = null)
    {
        var sessionMap = BuildSessionMap(allSessions);

        var linked = topic.SessionIds
            .Where(id => sessionMap.ContainsKey(id))
            .Select(id => sessionMap[id])
            .DistinctBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(s => s.LastActivity)
            .ToList();

        SessionRecord? target = null;
        if (!string.IsNullOrWhiteSpace(preferredSource))
        {
            target = linked.FirstOrDefault(s => string.Equals(s.Source, preferredSource, StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                // If the topic badge explicitly lists this source, still activate/launch that agent instead of dead-ending
                if (topic.Sources.Any(src => string.Equals(src, preferredSource, StringComparison.OrdinalIgnoreCase)))
                    return LaunchAgentRoot(preferredSource);
                return $"该话题暂无 {preferredSource} 的可用会话";
            }
        }
        else
        {
            target = linked.FirstOrDefault();
        }

        if (target is not null)
            return JumpToSession(target);

        // Fallback if no session record is currently cached: launch by preferredSource or top topic source
        var src = preferredSource ?? topic.Sources.FirstOrDefault() ?? "";
        return LaunchAgentRoot(src);
    }

    internal static TopWindowInfo? MatchAntigravityWindow(IReadOnlyList<TopWindowInfo> windows, string? projectName, bool requireProjectMatch, string? sessionTitle = null)
    {
        var agWindows = windows.Where(w =>
            w.ProcessName.Equals("Antigravity", StringComparison.OrdinalIgnoreCase)
            || w.Title.EndsWith("- Antigravity", StringComparison.OrdinalIgnoreCase)
            || w.Title.Equals("Antigravity", StringComparison.OrdinalIgnoreCase))
            .OrderBy(w => w.IsMinimized)
            .ThenByDescending(w => w.ProcessName.Equals("Antigravity", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(w => w.Area)
            .ToList();

        if (!string.IsNullOrWhiteSpace(sessionTitle) && sessionTitle.Length >= 4)
        {
            var titlePrefix = sessionTitle.Length > 14 ? sessionTitle[..14] : sessionTitle;
            var byTitle = agWindows.FirstOrDefault(w => w.Title.Contains(titlePrefix, StringComparison.OrdinalIgnoreCase));
            if (byTitle is not null) return byTitle;
        }

        if (!string.IsNullOrWhiteSpace(projectName) && !projectName.Equals("Antigravity", StringComparison.OrdinalIgnoreCase))
        {
            var exact = agWindows.FirstOrDefault(w => w.Title.Contains(projectName, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;
        }

        return requireProjectMatch ? null : agWindows.FirstOrDefault();
    }

    private static string ShortLabel(SessionRecord s)
    {
        var raw = !string.IsNullOrWhiteSpace(s.Title) ? s.Title.Trim() : s.ProjectName.Trim();
        return raw.Length > 18 ? raw[..18] + "…" : raw;
    }

    private static string JumpToAntigravity(SessionRecord s)
    {
        var windows = GetVisibleTopWindows();

        // 1. Exact conversation title or workspace/project window match
        var exact = MatchAntigravityWindow(windows, s.ProjectName, requireProjectMatch: true, sessionTitle: s.Title);
        if (exact is not null && ActivateWindow(exact.Hwnd))
            return $"已切回 Antigravity · {ShortLabel(s)}";

        // 2. If Antigravity Desktop is already running, focus it directly rather than passing a folder arg
        //    (Antigravity Hub's second-instance handler ignores directory paths and currently has no URI route for existing conversations).
        var existingWin = MatchAntigravityWindow(windows, s.ProjectName, requireProjectMatch: false);
        if (existingWin is not null && ActivateWindow(existingWin.Hwnd))
        {
            var label = ShortLabel(s);
            return string.IsNullOrWhiteSpace(label)
                ? "已切回 Antigravity 窗口"
                : $"已切回 Antigravity（该端暂不支持直达旧会话，请在左侧找「{label}」）";
        }

        // 3. Not running yet: launch Antigravity Desktop
        var agExe = FindAntigravityExe();
        if (!string.IsNullOrWhiteSpace(agExe) && StartDetached(agExe, ""))
            return "已启动 Antigravity";

        return OpenDirectoryFallback(s);
    }

    private static string JumpToCage(SessionRecord s)
    {
        var windows = GetVisibleTopWindows();
        var cageWin = windows.Where(w =>
            w.ProcessName.Equals("Cage", StringComparison.OrdinalIgnoreCase)
            || w.Title.Contains("Claude Cage", StringComparison.OrdinalIgnoreCase)
            || w.Title.Equals("Cage", StringComparison.OrdinalIgnoreCase))
            .OrderBy(w => w.IsMinimized)
            .ThenByDescending(w => w.Area)
            .FirstOrDefault();

        if (cageWin is not null && ActivateWindow(cageWin.Hwnd))
            return $"已切回 Claude Cage · {s.ProjectName}";

        var cageCli = FindCageCliExe();
        if (!string.IsNullOrWhiteSpace(cageCli) && StartDetached(cageCli, "up", hideWindow: true))
            return "已唤起 Claude Cage 工作台";

        var cageGui = FindCageGuiExe();
        if (!string.IsNullOrWhiteSpace(cageGui) && StartDetached(cageGui, ""))
            return "已启动 Claude Cage";

        return "未找到 Cage 启动程序";
    }

    private static string JumpToClaudeHost(SessionRecord s)
    {
        var windows = GetVisibleTopWindows();

        // 1. Check for an active terminal / IDE window running Claude in this project
        if (!string.IsNullOrWhiteSpace(s.ProjectName))
        {
            var termMatch = windows.Where(w =>
                IsTerminalOrEditorProcess(w.ProcessName)
                && w.Title.Contains(s.ProjectName, StringComparison.OrdinalIgnoreCase)
                && w.Title.Contains("claude", StringComparison.OrdinalIgnoreCase))
                .OrderBy(w => w.IsMinimized)
                .ThenByDescending(w => w.Area)
                .FirstOrDefault();
            if (termMatch is not null && ActivateWindow(termMatch.Hwnd))
                return $"已切回 Claude 会话窗口 · {s.ProjectName}";
        }

        // 2. If standalone `claude` CLI is installed and we have session UUID + folder, resume directly in Windows Terminal
        var claudeCli = FindClaudeCliExe();
        var cwd = !string.IsNullOrWhiteSpace(s.WorkingDirectory) && Directory.Exists(s.WorkingDirectory)
            ? s.WorkingDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (!string.IsNullOrWhiteSpace(claudeCli) && ValidSessionId(s.RawSessionId)
            && LaunchInTerminal(cwd, $"\"{claudeCli}\" --resume {s.RawSessionId}"))
        {
            return $"已在终端恢复 Claude 会话 · {s.ProjectName}";
        }

        // 3. Fallback to any active terminal running Claude
        var anyClaudeTerm = windows.Where(w =>
            IsTerminalOrEditorProcess(w.ProcessName)
            && w.Title.Contains("claude", StringComparison.OrdinalIgnoreCase))
            .OrderBy(w => w.IsMinimized)
            .ThenByDescending(w => w.Area)
            .FirstOrDefault();
        if (anyClaudeTerm is not null && ActivateWindow(anyClaudeTerm.Hwnd))
            return "已切回 Claude 终端窗口";

        // 4. Otherwise focus or launch Claude Desktop App (claude-desktop.exe / Claude.exe)
        var claudeAppWin = windows.Where(w =>
            w.ProcessName.Equals("Claude", StringComparison.OrdinalIgnoreCase)
            || w.ProcessName.Equals("claude-desktop", StringComparison.OrdinalIgnoreCase))
            .OrderBy(w => w.IsMinimized)
            .ThenByDescending(w => w.Area)
            .FirstOrDefault();
        if (claudeAppWin is not null && ActivateWindow(claudeAppWin.Hwnd))
            return "已切回 Claude 桌面端";

        var claudeDesktopExe = FindClaudeDesktopExe();
        if (!string.IsNullOrWhiteSpace(claudeDesktopExe) && StartDetached(claudeDesktopExe, ""))
            return "已启动 Claude 桌面端";

        return OpenDirectoryFallback(s);
    }

    internal static TopWindowInfo? MatchCodexWindow(IReadOnlyList<TopWindowInfo> windows, string? projectName)
    {
        bool HasProject(TopWindowInfo w) =>
            !string.IsNullOrWhiteSpace(projectName)
            && !projectName.Equals("Codex", StringComparison.OrdinalIgnoreCase)
            && !projectName.Equals("Codex 历史", StringComparison.OrdinalIgnoreCase)
            && w.Title.Contains(projectName, StringComparison.OrdinalIgnoreCase);

        // 1. Dedicated Codex / ChatGPT Desktop app windows (never match random browser/IDE tabs)
        var appWindows = windows.Where(w =>
            w.ProcessName.Contains("codex", StringComparison.OrdinalIgnoreCase)
            || w.ProcessName.Equals("chatgpt-desktop", StringComparison.OrdinalIgnoreCase)
            || w.ProcessName.Equals("chatgpt", StringComparison.OrdinalIgnoreCase)
            || (w.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)
                && (w.Title.Equals("Codex", StringComparison.OrdinalIgnoreCase)
                    || w.Title.EndsWith("- Codex", StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(HasProject)
            .ThenBy(w => w.IsMinimized)
            .ThenByDescending(w => w.Area)
            .ToList();
        if (appWindows.Count > 0) return appWindows[0];

        // 2. Active terminal/editor running Codex
        return windows.Where(w =>
            IsTerminalOrEditorProcess(w.ProcessName)
            && w.Title.Contains("codex", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(HasProject)
            .ThenBy(w => w.IsMinimized)
            .ThenByDescending(w => w.Area)
            .FirstOrDefault();
    }

    private static string JumpToCodex(SessionRecord s)
    {
        var windows = GetVisibleTopWindows();
        var codexWin = MatchCodexWindow(windows, s.ProjectName);
        var codexAppAlias = FindCodexDesktopAppLaunchTarget();
        var threadUri = BuildCodexThreadUri(s.RawSessionId);

        // 1. Deep-link directly to the exact Codex Desktop thread (`codex://threads/<id>`) whenever Codex Desktop is installed/open
        if (!string.IsNullOrWhiteSpace(threadUri) && (!string.IsNullOrWhiteSpace(codexAppAlias) || codexWin is not null))
        {
            if (StartDetached(threadUri, ""))
            {
                if (codexWin is not null) ActivateWindow(codexWin.Hwnd);
                var label = ShortLabel(s);
                return string.IsNullOrWhiteSpace(label) ? "已在 Codex 打开目标会话" : $"已在 Codex 打开 · {label}";
            }
        }

        // 2. Focus active Codex Desktop App or terminal running Codex
        if (codexWin is not null && ActivateWindow(codexWin.Hwnd))
            return $"已切回 Codex · {ShortLabel(s)}";

        // 3. Launch Codex Windows Store / Desktop App if installed
        if (!string.IsNullOrWhiteSpace(codexAppAlias))
        {
            bool launched = codexAppAlias.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)
                ? StartDetached("explorer.exe", codexAppAlias)
                : StartDetached(codexAppAlias, "");
            if (launched) return "已启动 Codex 桌面端";
        }

        // 4. Fallback to `codex resume <id>` in terminal if CLI is installed
        var codexCli = FindCodexCliExe();
        var cwd = !string.IsNullOrWhiteSpace(s.WorkingDirectory) && Directory.Exists(s.WorkingDirectory)
            ? s.WorkingDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(codexCli))
        {
            var args = ValidSessionId(s.RawSessionId) ? $"\"{codexCli}\" resume {s.RawSessionId}" : $"\"{codexCli}\"";
            if (LaunchInTerminal(cwd, args))
                return $"已在终端打开 Codex · {ShortLabel(s)}";
        }

        return OpenDirectoryFallback(s);
    }

    private static string LaunchAgentRoot(string source)
    {
        var dummy = new SessionRecord("", "", source, "", "", "", "", DateTimeOffset.Now, DateTimeOffset.Now, 0, 0, false, "", Array.Empty<SessionMessage>());
        return JumpToSession(dummy);
    }

    private static string OpenDirectoryFallback(SessionRecord s)
    {
        if (!string.IsNullOrWhiteSpace(s.WorkingDirectory) && Directory.Exists(s.WorkingDirectory)
            && StartDetached("explorer.exe", $"\"{TrimTrailingSlashForArg(s.WorkingDirectory)}\""))
        {
            return $"已打开工作目录：{s.ProjectName}";
        }
        return "未找到对应 Agent 窗口或本地目录";
    }

    // ==================== EXECUTABLE DISCOVERY ====================

    private static string? FindAntigravityExe()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "antigravity", "Antigravity.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Antigravity", "Antigravity.exe")
        };
        return candidates.FirstOrDefault(File.Exists) ?? FindOnPath("Antigravity.exe", "agy.cmd", "antigravity.cmd");
    }

    private static string? FindCageCliExe()
    {
        var fromPath = FindOnPath("cage.exe");
        if (!string.IsNullOrWhiteSpace(fromPath)) return fromPath;
        var cageHome = Environment.GetEnvironmentVariable("CAGE_HOME");
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(cageHome))
        {
            candidates.Add(Path.Combine(cageHome.Trim(), "resources", "cage.exe"));
            candidates.Add(Path.Combine(cageHome.Trim(), "cage.exe"));
        }
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Cage", "resources", "cage.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Cage", "resources", "cage.exe"));
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? FindCageGuiExe()
    {
        var candidates = new List<string>();
        var cageHome = Environment.GetEnvironmentVariable("CAGE_HOME");
        if (!string.IsNullOrWhiteSpace(cageHome))
            candidates.Add(Path.Combine(cageHome.Trim(), "Cage.exe"));
        var cli = FindOnPath("cage.exe");
        if (!string.IsNullOrWhiteSpace(cli))
        {
            var cliDir = Path.GetDirectoryName(cli);
            if (!string.IsNullOrWhiteSpace(cliDir))
            {
                candidates.Add(Path.Combine(cliDir, "Cage.exe"));
                var parent = Path.GetDirectoryName(cliDir);
                if (!string.IsNullOrWhiteSpace(parent))
                    candidates.Add(Path.Combine(parent, "Cage.exe"));
            }
        }
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Cage", "Cage.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Cage", "Cage.exe"));
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? FindClaudeCliExe()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
        var candidates = new[]
        {
            Path.Combine(home, ".local", "bin", "claude.exe"),
            Path.Combine(home, ".claude", "local", "claude.exe"),
            Path.Combine(npm, "claude.cmd")
        };
        return candidates.FirstOrDefault(File.Exists) ?? FindOnPath("claude.exe", "claude.cmd");
    }

    private static string? FindClaudeDesktopExe()
    {
        var winApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "claude-desktop.exe");
        if (File.Exists(winApps)) return winApps;
        var squirrel = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnthropicClaude", "claude.exe");
        if (File.Exists(squirrel)) return squirrel;
        return FindOnPath("claude-desktop.exe");
    }

    private static string? FindCodexDesktopAppLaunchTarget()
    {
        try
        {
            var winApps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps");
            if (Directory.Exists(winApps))
            {
                var directAlias = Path.Combine(winApps, "codex.exe");
                if (File.Exists(directAlias)) return directAlias;

                var pkgDir = Directory.EnumerateDirectories(winApps, "OpenAI.Codex_*").FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(pkgDir))
                {
                    var pkgExe = Directory.EnumerateFiles(pkgDir, "*.exe").FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(pkgExe)) return pkgExe;
                    var pkgFamily = Path.GetFileName(pkgDir);
                    return $"shell:AppsFolder\\{pkgFamily}!App";
                }
            }
        }
        catch { }
        return null;
    }

    private static string? FindCodexCliExe()
    {
        var npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "codex.cmd");
        if (File.Exists(npm)) return npm;
        return FindOnPath("codex.exe", "codex.cmd");
    }

    private static string? FindOnPath(params string[] names)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                try
                {
                    var full = Path.Combine(dir.Trim(), name);
                    if (File.Exists(full)) return full;
                }
                catch { }
            }
        }
        return null;
    }

    private static bool IsTerminalOrEditorProcess(string procName) =>
        procName.Equals("WindowsTerminal", StringComparison.OrdinalIgnoreCase)
        || procName.Equals("pwsh", StringComparison.OrdinalIgnoreCase)
        || procName.Equals("powershell", StringComparison.OrdinalIgnoreCase)
        || procName.Equals("cmd", StringComparison.OrdinalIgnoreCase)
        || procName.Equals("Code", StringComparison.OrdinalIgnoreCase)
        || procName.Equals("Cursor", StringComparison.OrdinalIgnoreCase);

    internal static bool ValidSessionId(string? id) =>
        id is { Length: > 0 and <= 256 } && char.IsAsciiLetterOrDigit(id[0])
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal static string TrimTrailingSlashForArg(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        var trimmed = path.Trim();
        // Drive root like "D:\" would escape the closing quote in argv (`"D:\"`). Use "D:\."
        if (trimmed.Length == 3 && trimmed[1] == ':' && trimmed[2] is '\\' or '/')
            return trimmed + ".";
        return trimmed.TrimEnd('\\', '/');
    }

    internal static string BuildTerminalLaunchArgs(string cwd, string command, bool useWindowsTerminal)
    {
        var safeCwd = TrimTrailingSlashForArg(cwd);
        // Double-wrap for cmd.exe /k so quoted executable paths with spaces are never stripped.
        return useWindowsTerminal
            ? $"-d \"{safeCwd}\" cmd /k \"{command}\""
            : $"/k \"cd /d \"{safeCwd}\" && {command}\"";
    }

    private static bool LaunchInTerminal(string cwd, string command)
    {
        var wt = FindOnPath("wt.exe")
                 ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
        if (File.Exists(wt))
        {
            return StartDetached(wt, BuildTerminalLaunchArgs(cwd, command, useWindowsTerminal: true));
        }
        return StartDetached("cmd.exe", BuildTerminalLaunchArgs(cwd, command, useWindowsTerminal: false));
    }

    private static bool StartDetached(string fileName, string arguments, bool hideWindow = false)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = !hideWindow,
                CreateNoWindow = hideWindow
            });
            return !hideWindow || proc is not null;
        }
        catch
        {
            return false;
        }
    }

    // ==================== WIN32 CROSS-MONITOR WINDOW ACTIVATION ====================

    private static List<TopWindowInfo> GetVisibleTopWindows()
    {
        var list = new List<TopWindowInfo>();
        var selfPid = (uint)Environment.ProcessId;
        var procNameCache = new Dictionary<uint, string>();

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            // Skip owned popups/overlays and WS_EX_TOOLWINDOW helpers
            if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return true;
            if ((GetExStyle(hwnd) & WS_EX_TOOLWINDOW) != 0) return true;
            // Skip DWM-cloaked UWP/virtual-desktop/hidden Electron frames
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            int len = GetWindowTextLength(hwnd);
            if (len <= 0) return true;

            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0 || pid == selfPid) return true;

            bool isMinimized = IsIconic(hwnd);
            long area = 0;
            if (!isMinimized && GetWindowRect(hwnd, out var rect))
            {
                long w = Math.Max(0, rect.Right - rect.Left);
                long h = Math.Max(0, rect.Bottom - rect.Top);
                if (w < 80 || h < 40) return true; // Skip tiny/zero-size helper windows
                area = w * h;
            }

            var sb = new StringBuilder(len + 2);
            GetWindowText(hwnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (title.Length == 0) return true;

            if (!procNameCache.TryGetValue(pid, out var pName))
            {
                try { pName = Process.GetProcessById((int)pid).ProcessName; }
                catch { pName = ""; }
                procNameCache[pid] = pName;
            }

            list.Add(new TopWindowInfo(hwnd, title, pName, isMinimized, area));
            return true;
        }, IntPtr.Zero);

        return list;
    }

    private static bool ActivateWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;
        try
        {
            if (IsIconic(hwnd))
                ShowWindow(hwnd, SW_RESTORE);
            else
                ShowWindow(hwnd, SW_SHOW);

            AllowSetForegroundWindow(ASFW_ANY);

            var fg = GetForegroundWindow();
            uint curThread = GetCurrentThreadId();
            uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
            uint targetThread = GetWindowThreadProcessId(hwnd, out _);

            bool attachedFg = fgThread != 0 && fgThread != curThread && AttachThreadInput(curThread, fgThread, true);
            bool attachedTarget = targetThread != 0 && targetThread != curThread && targetThread != fgThread
                                  && AttachThreadInput(curThread, targetThread, true);
            try
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attachedTarget) AttachThreadInput(curThread, targetThread, false);
                if (attachedFg) AttachThreadInput(curThread, fgThread, false);
            }

            if (GetForegroundWindow() != hwnd)
            {
                SwitchToThisWindow(hwnd, true);
            }

            return GetForegroundWindow() == hwnd || (IsWindowVisible(hwnd) && !IsIconic(hwnd));
        }
        catch
        {
            return false;
        }
    }
}
