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

    internal static Dictionary<string,string> VisibleRows(FocusSnapshot focus)
    {
        var rows = new Dictionary<string,string>();
        // A file origin is not proof the host actually loaded it. Never drop a long rule.
        foreach (var p in focus.UserPreferences)
            rows["p" + Hash(p.Id)[..16]] = p.Title + " · " + p.Rule;

        if (focus.Match != "matched") return rows;
        foreach (var (id, text) in focus.ProjectKnowledge)
            rows["f" + id] = text;
        foreach (var item in focus.RecentWork)
            rows["h" + Hash(item.SessionId)[..16]] = item.Line;

        if(focus.PendingVerification is { } pending && !focus.RecentWork.Contains(pending))
            rows["hPending"]=pending.Line;

        int remaining = 1800;
        foreach (var line in (focus.ScopedProjectMemory ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > remaining) continue;
            remaining -= line.Length;
            rows["m" + Hash(line)[..16]] = line;
        }
        foreach (var todo in focus.PriorityTodos.Take(6))
            rows["t" + Hash(todo.Text)[..16]] = "待办 · " + todo.Text;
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
            string Generation()=>Hash("8|"+request.IndexedSession+"|"+File.ReadAllText(pointer)+"|"+File.GetLastWriteTimeUtc(excluded).Ticks);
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
            var rows=VisibleRows(focus);
            var digests=rows.ToDictionary(x=>x.Key,x=>Hash(x.Value));
            string Layer(string keys) => Hash(string.Join("|", digests
                .Where(x => keys.Contains(x.Key[0]))
                .OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + x.Value)))[..20];
            var personal = Layer("p");
            var project = Layer("f");
            var working = Layer("hmt");
            var longTerm = Hash(personal + project)[..20];
            var version = Hash(scope+"|"+focus.Match+"|"+longTerm+"|"+working)[..20];
            if(reset || old!.Version!=version)
            {
                var changed=rows.Where(x=>reset || old!.Digests.GetValueOrDefault(x.Key)!=digests[x.Key])
                    .ToDictionary(x=>x.Key,x=>x.Value);
                var removed=reset ? Array.Empty<string>() : old!.Digests.Keys.Except(rows.Keys).ToArray();
                var payload=JsonSerializer.Serialize(new {version,personal,project,longTerm,working,mode=reset?"snapshot":"delta",match=focus.Match,upsert=changed,remove=removed},Compact);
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
