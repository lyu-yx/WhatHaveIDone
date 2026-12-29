using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace WhatHaveIDone;

internal static class MemoryDelivery
{
    // No prompts, memory bodies, working directories or raw session identifiers on disk.
    private sealed record Cursor(string Generation,string Scope,string Version,Dictionary<string,string> Digests);
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static readonly JsonSerializerOptions Compact = new()
    {
        Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static bool IsGlobalRuleOrigin(string? originKey) =>
        !string.IsNullOrEmpty(originKey) && (
            originKey.StartsWith("GEMINI.md:",StringComparison.OrdinalIgnoreCase) ||
            originKey.StartsWith("GEMINI-config:",StringComparison.OrdinalIgnoreCase) ||
            originKey.StartsWith("CLAUDE.md:",StringComparison.OrdinalIgnoreCase) ||
            originKey.StartsWith("AGENTS.md:",StringComparison.OrdinalIgnoreCase));

    internal static bool IsNativeGlobalRuleForClient(string? originKey,string client)
    {
        if(string.IsNullOrEmpty(originKey) || string.IsNullOrEmpty(client))return false;
        return client.ToLowerInvariant() switch
        {
            "antigravity" or "gemini" =>
                originKey.StartsWith("GEMINI.md:",StringComparison.OrdinalIgnoreCase) ||
                originKey.StartsWith("GEMINI-config:",StringComparison.OrdinalIgnoreCase),
            "claude" => originKey.StartsWith("CLAUDE.md:",StringComparison.OrdinalIgnoreCase),
            "codex" => originKey.StartsWith("AGENTS.md:",StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    internal static string CompactGlobalRuleForHook(string rule)
    {
        var lines=DisclosureFilter.Clean(rule)
            .Replace("\r\n","\n")
            .Split('\n',StringSplitOptions.RemoveEmptyEntries)
            .Select(l=>System.Text.RegularExpressions.Regex.Replace(l.Trim(),@"^(?:[-*+•]\s+|\d+[.)]\s+)",""))
            .Select(l=>l.Replace("**","").Replace("`","").Trim())
            .Select(l=>System.Text.RegularExpressions.Regex.Replace(l,@"\([^)]*\[本地路径\][^)]*\)?","").Trim())
            .Select(l=>System.Text.RegularExpressions.Regex.Replace(l,@"\s*[:：]\s*\[本地路径\]$","").Trim())
            .Select(l=>System.Text.RegularExpressions.Regex.Replace(l,@"\s+"," ").Trim(' ','；',';','·'))
            .Where(l=>l.Length>=4 && !l.Equals("[本地路径]",StringComparison.Ordinal))
            .ToList();
        var merged=string.Join("；",lines);
        if(merged.Length<=180)return merged;
        int cut=merged.LastIndexOfAny(['；','。','，',' '],179);
        if(cut<100)cut=179;
        return merged[..cut].TrimEnd('；','，',' ')+"…";
    }

    internal static Dictionary<string,string> VisibleRows(FocusSnapshot focus,string client="")
    {
        var rows=new Dictionary<string,string>();
        // Bound each layer independently. Explicit MCP reads still return full rules.
        int remaining = 1800;
        foreach(var p in focus.UserPreferences)
        {
            if(IsNativeGlobalRuleForClient(p.OriginKey,client))continue;
            var key="p"+Hash(p.Id)[..16];
            var body=IsGlobalRuleOrigin(p.OriginKey) && (p.Rule.Length>180 || p.Rule.Contains('\n'))
                ? CompactGlobalRuleForHook(p.Rule)
                : DisclosureFilter.Clean(p.Rule);
            if(string.IsNullOrWhiteSpace(body))continue;
            string rule = DisclosureFilter.Clean(p.Title)+" · "+body;
            if (rule.Length > remaining) continue;
            remaining -= rule.Length;
            rows[key] = rule;
        }
        if(focus.Match!="matched")return rows;
        foreach (var item in focus.RecentWork)
            rows["h"+Hash(item.SessionId)[..16]] = item.Line;
        int facts = 1600, progress = 1800;
        foreach(var line in (focus.ScopedProjectMemory??"").Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith('['))
            {
                if (line.Length > facts) continue;
                facts -= line.Length;
                rows["f"+Hash(line)[..16]] = line;
            }
            else
            {
                if (line.Length > progress) continue;
                progress -= line.Length;
                rows["m"+Hash(line)[..16]] = line;
            }
        }
        foreach(var todo in focus.PriorityTodos.Take(6))
        {
            var text="待办 · "+todo.Text;
            rows["t"+Hash(text)[..16]]=text;
        }
        return rows;
    }

    internal static string? Deliver(string root,MemoryRequest request,Action<string> emit,
        bool requireAck=false,string? since=null)
    {
        var cwd=request.Cwd;
        var key=Hash(JsonSerializer.Serialize(new[]{request.Client,request.Session,request.Agent}));
        var scope=Hash(cwd.ToUpperInvariant());
        var dir=Path.Combine(root,"MemoryV5");
        var cache=Path.Combine(dir,"hook-cursors-v1");
        var file=Path.Combine(cache,key+".json");
        using var mutex=new Mutex(false,@"Local\WhatHaveIDone.Hook."+key);
        try { if(!mutex.WaitOne(1500))return null; } catch(AbandonedMutexException) { }
        try
        {
            Cursor? old=null;
            if(File.Exists(file) && File.GetLastWriteTimeUtc(file)>DateTime.UtcNow.AddDays(-30))
                try { old=JsonSerializer.Deserialize<Cursor>(File.ReadAllBytes(file)); }
                catch(JsonException) { }
            var pointer=Path.Combine(dir,"current.json");
            if(!File.Exists(pointer))return null;
            var excluded=Path.Combine(dir,"excluded.json");
            string Generation()=>Hash("6|"+request.IndexedSession+"|"+File.ReadAllText(pointer)+"|"+File.GetLastWriteTimeUtc(excluded).Ticks);
            string generation=Generation();
            if(old?.Digests==null)old=null;
            // If the caller lost a response, resending a snapshot is safer than
            // silently using a cursor the caller never applied.
            bool reset=old?.Scope!=scope || (requireAck && since!=old.Version);
            if(!reset && old!.Generation==generation)return old.Version;
            var store=new MemoryStore(root){LockTimeout=TimeSpan.FromMilliseconds(900)};
            var doc=store.ReloadLatest();
            if(doc==null)return null;
            var focus=MemoryFocus.Read(doc,cwd,indexedSession:request.IndexedSession);
            var rows=VisibleRows(focus,request.Client);
            var digests=rows.ToDictionary(x=>x.Key,x=>Hash(x.Value));
            string Layer(bool durable) => Hash(string.Join("|", digests
                .Where(x => (x.Key[0] is 'p' or 'f') == durable)
                .OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + x.Value)))[..20];
            var longTerm = Layer(true);
            var working = Layer(false);
            var version = Hash(scope+"|"+focus.Match+"|"+longTerm+"|"+working)[..20];
            if(reset || old!.Version!=version)
            {
                var changed=rows.Where(x=>reset || old!.Digests.GetValueOrDefault(x.Key)!=digests[x.Key])
                    .ToDictionary(x=>x.Key,x=>x.Value);
                var removed=reset ? Array.Empty<string>() : old!.Digests.Keys.Except(rows.Keys).ToArray();
                var payload=JsonSerializer.Serialize(new {version,longTerm,working,mode=reset?"snapshot":"delta",match=focus.Match,upsert=changed,remove=removed},Compact);
                emit(payload);
            }
            // A concurrent save may have changed the pointer during the read.
            // Never record a later generation as delivered.
            if(Generation()!=generation)generation="";
            Directory.CreateDirectory(cache);
            if(old==null)Prune(cache,DateTime.UtcNow);
            var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(new Cursor(generation,scope,version,digests)));
                File.Move(temp,file,true);
            }
            finally { if(File.Exists(temp))File.Delete(temp); }
            return version;
        }
        finally { mutex.ReleaseMutex(); }
    }


    // Evict only our own expired delivery cursors. The next visit receives a full snapshot.
    internal static void Prune(string cache,DateTime now)
    {
        try
        {
            foreach(var file in Directory.EnumerateFiles(cache,"*.json"))
            {
                var id=Path.GetFileNameWithoutExtension(file);
                if(id.Length!=64 || !id.All(Uri.IsHexDigit))continue;
                if(File.GetLastWriteTimeUtc(file)<now.AddDays(-30))File.Delete(file);
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
    }
}
