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
