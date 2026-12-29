using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace WhatHaveIDone;

// Antigravity keeps the stdio connection open across conversations. Keep that
// endpoint independent of the desktop process and replace a dead worker on demand.
internal sealed class McpBridge(string executable, string dataDir) : IDisposable
{
    private Process? worker;
    private static readonly UTF8Encoding Utf8 = new(false);

    private Process Start()
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8,
            ArgumentList = { "--mcp", "--data-dir", dataDir }
        };
        return Process.Start(info) ?? throw new IOException();
    }

    public void Dispose()
    {
        var old = worker;
        worker = null;
        if (old == null) return;
        try { old.StandardInput.Close(); } catch (IOException) { }
        old.Dispose(); // EOF also shuts down the worker if the bridge is terminated.
    }

    internal static bool CanRetry(string? tool) => tool is "get_current_focus" or "get_memory_changes" or
        "get_project_briefing" or "list_task_catalog" or "get_user_preferences" or "list_topics" or
        "search_memory" or "get_session_transcript";

    internal string? Dispatch(string line)
    {
        JsonObject? request;
        try { request = JsonNode.Parse(line) as JsonObject; }
        catch (System.Text.Json.JsonException) { request = null; }
        // The bundled worker is stateless. Handle the handshake and discovery
        // here so a worker restart never needs to renegotiate the client session.
        if(request?["method"]?.ToString()=="initialize")ClientReceipt.Log(dataDir,"antigravity","桥接握手");
        if (request == null || request["method"]?.ToString() != "tools/call" || request["id"] == null)
            return McpServer.HandleRequestJson(line, dataDir)?.ToJsonString();

        var tool = (request["params"] as JsonObject)?["name"]?.ToString();
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (worker is { HasExited: true }) Dispose();
                worker ??= Start();
                worker.StandardInput.WriteLine(line);
                worker.StandardInput.Flush();
                var response=worker.StandardOutput.ReadLine() ?? throw new EndOfStreamException();
                if(CanRetry(tool) && JsonNode.Parse(response)?["result"]?["isError"]?.GetValue<bool>()==false)
                {
                    var body=tool=="get_memory_changes" ? JsonNode.Parse(JsonNode.Parse(response)!["result"]!["content"]![0]!["text"]!.ToString()):null;
                    bool sent=body?["mode"]?.ToString()!="unchanged";
                    ClientReceipt.Log(dataDir,"antigravity",sent?"桥接读取":"无变化",body?["version"]?.ToString(),sent);
                }
                return response;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Dispose();
                if (attempt == 0 && CanRetry(tool)) continue;
                return new JsonObject {
                    ["jsonrpc"]="2.0", ["id"]=request["id"]!.DeepClone(),
                    ["error"]=new JsonObject { ["code"]=-32603, ["message"]=CanRetry(tool)
                        ? "MCP 工作进程不可用，请稍后重试。"
                        : "MCP 连接中断，写入结果未知。请先核对记录，勿重复提交。" }
                }.ToJsonString();
            }
        }
    }

    public static int Run(string dataDir)
    {
        using var bridge = new McpBridge(Path.Combine(AppContext.BaseDirectory,"WhatHaveIDone.exe"), dataDir);
        using var refresh = dataDir == AutoMemory.Root && File.Exists(AutoMemory.CageTarget)
            ? new System.Threading.Timer(AutoMemory.RefreshCage,null,3000,60000) : null;
        using var input = new StreamReader(Console.OpenStandardInput(), Utf8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true };
        while (input.ReadLine() is { } line)
            if (!string.IsNullOrWhiteSpace(line) && bridge.Dispatch(line) is { } response)
                output.WriteLine(response);
        return 0;
    }
}
