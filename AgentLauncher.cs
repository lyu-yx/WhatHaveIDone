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
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    private const int SW_RESTORE = 9;
    private const int SW_SHOW = 5;

    private sealed record TopWindowInfo(IntPtr Hwnd, string Title, string ProcessName);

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

    public static string JumpToTopic(TopicThread topic, IReadOnlyList<SessionRecord> allSessions, string? preferredSource = null)
    {
        var sessionMap = allSessions
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var linked = topic.SessionIds
            .Where(id => sessionMap.ContainsKey(id))
            .Select(id => sessionMap[id])
            .OrderByDescending(s => s.LastActivity)
            .ToList();

        SessionRecord? target = null;
        if (!string.IsNullOrWhiteSpace(preferredSource))
        {
            target = linked.FirstOrDefault(s => string.Equals(s.Source, preferredSource, StringComparison.OrdinalIgnoreCase));
            if (target is null) return $"该话题暂无 {preferredSource} 的可用会话";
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

    private static string JumpToAntigravity(SessionRecord s)
    {
        var windows = GetVisibleTopWindows();
        var agWindows = windows.Where(w =>
            w.ProcessName.Equals("Antigravity", StringComparison.OrdinalIgnoreCase)
            || w.Title.EndsWith("- Antigravity", StringComparison.OrdinalIgnoreCase)
            || w.Title.Equals("Antigravity", StringComparison.OrdinalIgnoreCase)).ToList();

        // 1. Exact workspace/project window match
        if (!string.IsNullOrWhiteSpace(s.ProjectName) && !s.ProjectName.Equals("Antigravity", StringComparison.OrdinalIgnoreCase))
        {
            var exact = agWindows.FirstOrDefault(w => w.Title.Contains(s.ProjectName, StringComparison.OrdinalIgnoreCase));
            if (exact is not null && ActivateWindow(exact.Hwnd))
                return $"已切回 Antigravity · {s.ProjectName}";
        }

        // 2. Open real project workspace directory directly in Antigravity if available
        var agExe = FindAntigravityExe();
        bool hasRealProjectDir = !string.IsNullOrWhiteSpace(s.WorkingDirectory)
                                 && Directory.Exists(s.WorkingDirectory)
                                 && !s.WorkingDirectory.Contains("\\.gemini\\antigravity\\brain", StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(agExe) && hasRealProjectDir)
        {
            StartDetached(agExe, $"\"{s.WorkingDirectory}\"");
            return $"已在 Antigravity 打开 {s.ProjectName}";
        }

        // 3. Bring any open Antigravity window forward
        if (agWindows.Count > 0 && ActivateWindow(agWindows[0].Hwnd))
            return "已切回 Antigravity 窗口";

        if (!string.IsNullOrWhiteSpace(agExe))
        {
            StartDetached(agExe, "");
            return "已启动 Antigravity";
        }

        return OpenDirectoryFallback(s);
    }

    private static string JumpToCage(SessionRecord s)
    {
        var windows = GetVisibleTopWindows();
        var cageWin = windows.FirstOrDefault(w =>
            w.ProcessName.Equals("Cage", StringComparison.OrdinalIgnoreCase)
            || w.Title.Contains("Claude Cage", StringComparison.OrdinalIgnoreCase)
            || w.Title.Equals("Cage", StringComparison.OrdinalIgnoreCase));

        if (cageWin is not null && ActivateWindow(cageWin.Hwnd))
            return $"已切回 Claude Cage · {s.ProjectName}";

        var cageCli = FindCageCliExe();
        if (!string.IsNullOrWhiteSpace(cageCli))
        {
            StartDetached(cageCli, "up", hideWindow: true);
            return "已唤起 Claude Cage 工作台";
        }

        var cageGui = FindCageGuiExe();
        if (!string.IsNullOrWhiteSpace(cageGui))
        {
            StartDetached(cageGui, "");
            return "已启动 Claude Cage";
        }

        return "未找到 Cage 启动程序";
    }

    private static string JumpToClaudeHost(SessionRecord s)
    {
        var windows = GetVisibleTopWindows();

        // 1. Check for an active terminal / IDE window running Claude in this project
        if (!string.IsNullOrWhiteSpace(s.ProjectName))
        {
            var termMatch = windows.FirstOrDefault(w =>
                IsTerminalOrEditorProcess(w.ProcessName)
                && w.Title.Contains(s.ProjectName, StringComparison.OrdinalIgnoreCase)
                && w.Title.Contains("claude", StringComparison.OrdinalIgnoreCase));
            if (termMatch is not null && ActivateWindow(termMatch.Hwnd))
                return $"已切回 Claude 会话窗口 · {s.ProjectName}";
        }

        // 2. If standalone `claude` CLI is installed and we have session UUID + folder, resume directly in Windows Terminal
        var claudeCli = FindClaudeCliExe();
        var cwd = !string.IsNullOrWhiteSpace(s.WorkingDirectory) && Directory.Exists(s.WorkingDirectory)
            ? s.WorkingDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (!string.IsNullOrWhiteSpace(claudeCli) && ValidSessionId(s.RawSessionId))
        {
            LaunchInTerminal(cwd, $"\"{claudeCli}\" --resume {s.RawSessionId}");
            return $"已在终端恢复 Claude 会话 · {s.ProjectName}";
        }

        // 3. Otherwise focus or launch Claude Desktop App (claude-desktop.exe)
        var claudeAppWin = windows.FirstOrDefault(w =>
            w.ProcessName.Contains("claude", StringComparison.OrdinalIgnoreCase)
            && !w.ProcessName.Equals("Cage", StringComparison.OrdinalIgnoreCase));
        if (claudeAppWin is not null && ActivateWindow(claudeAppWin.Hwnd))
            return "已切回 Claude 桌面端";

        var claudeDesktopExe = FindClaudeDesktopExe();
        if (!string.IsNullOrWhiteSpace(claudeDesktopExe))
        {
            StartDetached(claudeDesktopExe, "");
            return "已启动 Claude 桌面端";
        }

        return OpenDirectoryFallback(s);
    }

    private static string JumpToCodex(SessionRecord s)
    {
        var windows = GetVisibleTopWindows();

        // 1. Focus active Codex Desktop App or terminal running Codex
        var codexWin = windows.FirstOrDefault(w =>
            w.ProcessName.Contains("codex", StringComparison.OrdinalIgnoreCase)
            || w.ProcessName.Equals("chatgpt-desktop", StringComparison.OrdinalIgnoreCase)
            || w.Title.Contains("Codex", StringComparison.OrdinalIgnoreCase));

        if (codexWin is not null && ActivateWindow(codexWin.Hwnd))
            return $"已切回 Codex · {s.ProjectName}";

        // 2. Launch Codex Windows Store / Desktop App if installed
        var codexAppAlias = FindCodexDesktopAppLaunchTarget();
        if (!string.IsNullOrWhiteSpace(codexAppAlias))
        {
            StartDetached("explorer.exe", codexAppAlias);
            return "已启动 Codex 桌面端";
        }

        // 3. Fallback to `codex resume <id>` in terminal if CLI is installed
        var codexCli = FindCodexCliExe();
        var cwd = !string.IsNullOrWhiteSpace(s.WorkingDirectory) && Directory.Exists(s.WorkingDirectory)
            ? s.WorkingDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(codexCli))
        {
            var args = ValidSessionId(s.RawSessionId) ? $"\"{codexCli}\" resume {s.RawSessionId}" : $"\"{codexCli}\"";
            LaunchInTerminal(cwd, args);
            return $"已在终端打开 Codex · {s.ProjectName}";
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
        if (!string.IsNullOrWhiteSpace(s.WorkingDirectory) && Directory.Exists(s.WorkingDirectory))
        {
            StartDetached("explorer.exe", $"\"{s.WorkingDirectory}\"");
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
        var candidates = new[]
        {
            @"D:\Cage\resources\cage.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Cage", "resources", "cage.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Cage", "resources", "cage.exe")
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? FindCageGuiExe()
    {
        var candidates = new[]
        {
            @"D:\Cage\Cage.exe",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Cage", "Cage.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Cage", "Cage.exe")
        };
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
                var pkgDir = Directory.EnumerateDirectories(winApps, "OpenAI.Codex_*").FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(pkgDir))
                {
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

    private static void LaunchInTerminal(string cwd, string command)
    {
        var wt = FindOnPath("wt.exe")
                 ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
        if (File.Exists(wt))
        {
            StartDetached(wt, $"-d \"{cwd}\" cmd /k {command}");
        }
        else
        {
            StartDetached("cmd.exe", $"/k cd /d \"{cwd}\" && {command}");
        }
    }

    private static void StartDetached(string fileName, string arguments, bool hideWindow = false)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = !hideWindow,
                CreateNoWindow = hideWindow
            });
        }
        catch { }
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
            int len = GetWindowTextLength(hwnd);
            if (len <= 0) return true;

            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0 || pid == selfPid) return true;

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

            list.Add(new TopWindowInfo(hwnd, title, pName));
            return true;
        }, IntPtr.Zero);

        return list;
    }

    private static bool ActivateWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            if (IsIconic(hwnd))
                ShowWindow(hwnd, SW_RESTORE);
            else
                ShowWindow(hwnd, SW_SHOW);

            var fg = GetForegroundWindow();
            uint curThread = GetCurrentThreadId();
            uint fgThread = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;

            if (fgThread != 0 && fgThread != curThread)
            {
                AttachThreadInput(curThread, fgThread, true);
                SetForegroundWindow(hwnd);
                AttachThreadInput(curThread, fgThread, false);
            }
            else
            {
                SetForegroundWindow(hwnd);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}
