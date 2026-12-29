using System;
using System.IO;
using System.Text.Json;

namespace WhatHaveIDone;

internal sealed record ClientReceipt(DateTimeOffset Checked,DateTimeOffset? Delivered,string? Version,string Status,string? Build = null)
{
    // ProductVersion may be shared by two different builds. The MVID identifies the loaded module.
    internal static readonly string CurrentBuild = typeof(ClientReceipt).Module.ModuleVersionId.ToString("N");
    internal string BuildLabel => Build == null ? "旧回执，未报告版本"
        : Build == CurrentBuild ? "与当前面板版本一致" : "与当前面板版本不同，请核对接入路径";
    internal static readonly string[] Clients=["codex","claude","antigravity","gemini","cursor","copilot","windsurf","opencode","cage","mcp"];
    internal static string Configuration(string id)
    {
        if(id=="cage")return File.Exists(AutoMemory.CageTarget)?"指定了目标":"暂无记录";
        var relative=id switch
        {
            "codex"=>".codex/hooks.json","claude"=>".claude/settings.json",
            "gemini"=>".gemini/settings.json","antigravity"=>".gemini/config/hooks.json",
            "cursor"=>".cursor/hooks.json","copilot"=>"AppData/Roaming/Code/User/mcp.json",
            "opencode"=>".config/opencode/opencode.json","windsurf"=>".codeium/windsurf/mcp_config.json",
            _=>null
        };
        if(relative==null)return "暂无记录";
        try
        {
            string path=Path.Combine(AutoMemory.Home,relative);
            if(!File.Exists(path))return "未检测到";
            var text=File.ReadAllText(path);
            return text.Contains("--memory-hook "+id)||text.Contains("whathaveidone")?"仅见配置":"未检测到";
        }
        catch(Exception){return "配置不可读";}
    }
    internal static ClientReceipt? Read(string folder,string client)
    {
        try { return JsonSerializer.Deserialize<ClientReceipt>(File.ReadAllBytes(Path.Combine(folder,"receipts",client+".json"))); }
        catch(Exception) { return null; }
    }
    internal static void Log(string root,string client,string status,string? version=null,bool delivered=false)
    {
        if(Array.IndexOf(Clients,client)<0)return;
        try
        {
            string folder=Path.Combine(root,"MemoryV5");
            string path=Path.Combine(folder,"receipts",client+".json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var gate=new System.Threading.Mutex(false,@"Local\whid.receipt."+client);
            try { if(!gate.WaitOne(300))return; } catch(System.Threading.AbandonedMutexException){}
            try
            {
                var last=Read(folder,client);
                var now=DateTimeOffset.Now;
                var next=new ClientReceipt(now,delivered?now:last?.Delivered,version??last?.Version,status,CurrentBuild);
                var tmp=path+".tmp";
                File.WriteAllBytes(tmp,JsonSerializer.SerializeToUtf8Bytes(next));
                File.Move(tmp,path,true);
            }
            finally { gate.ReleaseMutex(); }
        }
        catch(Exception) { /* Telemetry never blocks memory delivery. */ }
    }
}
