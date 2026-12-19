using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WhatHaveIDone;

internal sealed record McpInstallReport(
    bool ClaudeUpdated,
    bool CodexUpdated,
    bool AntigravityUpdated,
    string Summary);

/// <summary>
/// One-click local MCP registration for Claude Code, Codex, and Antigravity.
/// Preserves all existing user MCP servers and settings cleanly.
/// </summary>
internal static class McpInstaller
{
    private const string ServerKey = "whathaveidone";

    private static readonly JsonSerializerOptions WriteIndentedJson = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static McpInstallReport InstallAll(string? exePathOverride = null)
    {
        var exePath = exePathOverride ?? Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
            exePath = Path.Combine(AppContext.BaseDirectory, "WhatHaveIDone.exe");

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var claudeConfig = Path.Combine(home, ".claude.json");
        var codexConfig = Path.Combine(home, ".codex", "config.toml");

        // Register in whichever Antigravity MCP config file exists (preferring ~/.gemini/antigravity/mcp_config.json)
        var agCandidates = new[]
        {
            Path.Combine(home, ".gemini", "antigravity", "mcp_config.json"),
            Path.Combine(home, ".gemini", "config", "mcp_config.json")
        };
        var agExisting = agCandidates.Where(File.Exists).ToList();
        if (agExisting.Count == 0 && Directory.Exists(Path.Combine(home, ".gemini", "antigravity")))
            agExisting.Add(agCandidates[0]);

        return InstallToPaths(exePath, claudeConfig, codexConfig, agExisting);
    }

    internal static McpInstallReport InstallToPaths(
        string exePath,
        string? claudeJsonPath,
        string? codexTomlPath,
        IEnumerable<string> antigravityJsonPaths)
    {
        var done = new List<string>();
        bool claudeOk = false, codexOk = false, agOk = false;

        if (!string.IsNullOrWhiteSpace(claudeJsonPath))
        {
            claudeOk = UpsertJsonMcpServer(claudeJsonPath, exePath, includeStdioType: true);
            if (claudeOk) done.Add("Claude Code");
        }

        if (!string.IsNullOrWhiteSpace(codexTomlPath))
        {
            codexOk = UpsertCodexTomlMcpServer(codexTomlPath, exePath);
            if (codexOk) done.Add("Codex");
        }

        foreach (var agPath in antigravityJsonPaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (UpsertJsonMcpServer(agPath, exePath, includeStdioType: false))
                agOk = true;
        }
        if (agOk) done.Add("Antigravity");

        var summary = done.Count > 0
            ? $"已自动接入 MCP：{string.Join(" / ", done)}（重启对应 Agent 生效）"
            : "未检测到可写入的 Agent 配置文件";
        return new McpInstallReport(claudeOk, codexOk, agOk, summary);
    }

    private static bool UpsertJsonMcpServer(string jsonPath, string exePath, bool includeStdioType)
    {
        try
        {
            var dir = Path.GetDirectoryName(jsonPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            JsonObject root;
            if (File.Exists(jsonPath))
            {
                var raw = File.ReadAllText(jsonPath, Encoding.UTF8);
                root = string.IsNullOrWhiteSpace(raw)
                    ? new JsonObject()
                    : (JsonNode.Parse(raw) as JsonObject ?? new JsonObject());
            }
            else
            {
                root = new JsonObject();
            }

            if (root["mcpServers"] is not JsonObject servers)
            {
                servers = new JsonObject();
                root["mcpServers"] = servers;
            }

            var entry = new JsonObject();
            if (includeStdioType) entry["type"] = "stdio";
            entry["command"] = exePath;
            entry["args"] = new JsonArray("--mcp");

            servers[ServerKey] = entry;

            var tmp = jsonPath + ".whid.tmp";
            File.WriteAllText(tmp, root.ToJsonString(WriteIndentedJson) + Environment.NewLine, new UTF8Encoding(false));
            if (File.Exists(jsonPath))
                File.Replace(tmp, jsonPath, jsonPath + ".whid.bak");
            else
                File.Move(tmp, jsonPath);

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool UpsertCodexTomlMcpServer(string tomlPath, string exePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(tomlPath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            var existing = File.Exists(tomlPath) ? File.ReadAllText(tomlPath, Encoding.UTF8) : "";
            var escapedExe = exePath.Replace("'", "''");
            var section = $"[mcp_servers.{ServerKey}]\ncommand = '{escapedExe}'\nargs = [\"--mcp\"]\n";

            // Replace existing [mcp_servers.whathaveidone] block cleanly if present
            var blockRx = new Regex(
                @"(?ms)^\[mcp_servers\.whathaveidone\]\r?\n.*?(?=^\[|\z)",
                RegexOptions.IgnoreCase);

            string updated;
            if (blockRx.IsMatch(existing))
            {
                updated = blockRx.Replace(existing, section + "\n");
            }
            else
            {
                var sep = string.IsNullOrWhiteSpace(existing)
                    ? ""
                    : existing.EndsWith("\n\n", StringComparison.Ordinal) ? ""
                    : existing.EndsWith('\n') ? "\n" : "\n\n";
                updated = existing + sep + section;
            }

            var tmp = tomlPath + ".whid.tmp";
            File.WriteAllText(tmp, updated, new UTF8Encoding(false));
            if (File.Exists(tomlPath))
                File.Replace(tmp, tomlPath, tomlPath + ".whid.bak");
            else
                File.Move(tmp, tomlPath);

            return true;
        }
        catch
        {
            return false;
        }
    }
}

internal sealed record PreferenceDistributeReport(
    bool ClaudeUpdated,
    bool CodexUpdated,
    bool AntigravityUpdated,
    int ActivePreferenceCount,
    string Summary);

/// <summary>
/// Safely distributes L4 cross-agent user preferences into Claude Code (~/.claude/CLAUDE.md),
/// Codex (~/.codex/AGENTS.md), and Antigravity (~/.gemini/GEMINI.md) using isolated marker comments
/// so existing user rules outside the managed block are never modified.
/// </summary>
internal static class PreferenceDistributor
{
    internal const string StartMarker = "<!-- WHATHAVEIDONE:L4-PREFERENCES:START -->";
    internal const string EndMarker = "<!-- WHATHAVEIDONE:L4-PREFERENCES:END -->";

    public static string BuildMarkdownBlock(IEnumerable<UserPreference> preferences)
    {
        var active = preferences
            .Where(p => p.Enabled && !string.IsNullOrWhiteSpace(p.Title) && !string.IsNullOrWhiteSpace(p.Rule))
            .OrderByDescending(p => p.Locked)
            .ThenBy(p => p.Category, StringComparer.Ordinal)
            .ThenByDescending(p => p.UpdatedAt)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine(StartMarker);
        sb.AppendLine("## L4 个人跨端偏好（由 WhatHaveIDone 同步，各 Agent 可通过 MCP 双向更新）");
        sb.AppendLine();
        if (active.Count == 0)
        {
            sb.AppendLine("- 暂未配置启用中的个人偏好。发现稳定跨项目偏好时，可调用 `upsert_user_preference` 回写。");
        }
        else
        {
            foreach (var grp in active.GroupBy(p => string.IsNullOrWhiteSpace(p.Category) ? "工作习惯" : p.Category))
            {
                sb.AppendLine($"### {grp.Key}");
                foreach (var p in grp)
                {
                    var title = GeminiClient.RedactSecrets(p.Title).Trim();
                    var rule = GeminiClient.RedactSecrets(p.Rule).Trim();
                    var src = string.IsNullOrWhiteSpace(p.Source) ? "本人" : p.Source.Trim();
                    sb.AppendLine($"- **{title}**：{rule} _(来源：{src})_");
                }
                sb.AppendLine();
            }
        }
        sb.AppendLine(EndMarker);
        return sb.ToString().TrimEnd();
    }

    public static PreferenceDistributeReport DistributeAll(IEnumerable<UserPreference> preferences)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var claudeMd = Path.Combine(home, ".claude", "CLAUDE.md");
        var codexMd = Path.Combine(home, ".codex", "AGENTS.md");
        var geminiMd = Path.Combine(home, ".gemini", "GEMINI.md");
        return DistributeToPaths(preferences, claudeMd, codexMd, geminiMd);
    }

    internal static PreferenceDistributeReport DistributeToPaths(
        IEnumerable<UserPreference> preferences,
        string? claudeMdPath,
        string? codexMdPath,
        string? antigravityMdPath)
    {
        var list = preferences.Where(p => p.Enabled && !string.IsNullOrWhiteSpace(p.Title) && !string.IsNullOrWhiteSpace(p.Rule)).ToList();
        var block = BuildMarkdownBlock(list);
        var done = new List<string>();

        bool claudeOk = !string.IsNullOrWhiteSpace(claudeMdPath) && UpsertMarkerBlock(claudeMdPath, block);
        if (claudeOk) done.Add("Claude Code");

        bool codexOk = !string.IsNullOrWhiteSpace(codexMdPath) && UpsertMarkerBlock(codexMdPath, block);
        if (codexOk) done.Add("Codex");

        bool agOk = !string.IsNullOrWhiteSpace(antigravityMdPath) && UpsertMarkerBlock(antigravityMdPath, block);
        if (agOk) done.Add("Antigravity");

        var summary = done.Count > 0
            ? $"已分发 {list.Count} 条 L4 个人偏好至：{string.Join(" / ", done)}"
            : "未找到可写入的 Agent 规则文件";
        return new PreferenceDistributeReport(claudeOk, codexOk, agOk, list.Count, summary);
    }

    private static bool UpsertMarkerBlock(string path, string block)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            var existing = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
            var rx = new Regex(
                Regex.Escape(StartMarker) + @"[\s\S]*?" + Regex.Escape(EndMarker),
                RegexOptions.CultureInvariant);

            string updated;
            if (rx.IsMatch(existing))
            {
                updated = rx.Replace(existing, block);
            }
            else
            {
                var sep = string.IsNullOrWhiteSpace(existing)
                    ? ""
                    : existing.EndsWith("\n\n", StringComparison.Ordinal) ? ""
                    : existing.EndsWith('\n') ? "\n" : "\n\n";
                updated = existing + sep + block + Environment.NewLine;
            }

            var tmp = path + ".whid.tmp";
            File.WriteAllText(tmp, updated, new UTF8Encoding(false));
            if (File.Exists(path))
                File.Replace(tmp, path, path + ".whid.bak");
            else
                File.Move(tmp, path);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
