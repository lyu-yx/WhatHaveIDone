using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace WhatHaveIDone;

internal sealed record Evidence(string Id,long Start,int Length,string Digest,string Role,DateTimeOffset Time,string Text);
internal sealed record Transcript(string File,string Project,string Session,string Agent,string Title,Evidence[] Rows);
internal sealed record Hit(Transcript Source,Evidence Entry)
{
    public bool Verified()
    {
        try
        {
            using var file=new FileStream(Source.File,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            file.Position=Entry.Start;
            var bytes=new byte[Entry.Length];
            file.ReadExactly(bytes);
            return EvidenceIndex.Hash(Encoding.UTF8.GetString(bytes))==Entry.Digest;
        }
        catch(Exception){return false;}
    }
}

internal static class EvidenceIndex
{
    private static readonly object Gate=new();
    private static readonly Dictionary<string,Transcript> Data=new(StringComparer.OrdinalIgnoreCase);
    private static string? folder;
    public static void ScopeExclusions(IEnumerable<string> items)
    {
        lock(Gate) excluded=items.ToHashSet();
    }
    private static HashSet<string> excluded=new();
    public static void Configure(string root) => folder=Path.Combine(root,"evidence");
    private sealed record Shard(long Length,long WriteTicks,Transcript Data);
    private static string Key(string path)=>Path.Combine(folder!,Hash(path)+".json");
    public static bool TryRestore(FileInfo file)
    {
        if(folder==null)return false;
        var path=Key(file.FullName);
        if(!File.Exists(path))return false;
        try
        {
            var shard=System.Text.Json.JsonSerializer.Deserialize<Shard>(File.ReadAllBytes(path));
            if(shard==null||shard.Length!=file.Length||shard.WriteTicks!=file.LastWriteTimeUtc.Ticks||
               shard.Data.File!=file.FullName||shard.Data.Rows==null)return false;
            lock(Gate)Data[file.FullName]=shard.Data;
            return true;
        }
        catch(Exception){return false;}
    }
    public static void Persist(FileInfo file)
    {
        if(folder==null)return;
        Transcript? t;
        lock(Gate)
        {
            Data.TryGetValue(file.FullName,out t);
            if(t!=null && excluded.Count>0)t=t with { Rows=t.Rows.Where(row=>!excluded.Contains(row.Id)).ToArray() };
        }
        if(t==null)return;
        Directory.CreateDirectory(folder);
        var path=Key(file.FullName);
        var temp=path+".tmp";
        File.WriteAllBytes(temp,System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new Shard(file.Length,file.LastWriteTimeUtc.Ticks,t)));
        File.Move(temp,path,true);
    }
    public static void ClearShards()
    {
        if(folder==null||!Directory.Exists(folder))return;
        foreach(var path in Directory.EnumerateFiles(folder,"*.json"))
        {
            string key=Path.GetFileNameWithoutExtension(path);
            if(key.Length==64 && key.All(Uri.IsHexDigit))File.Delete(path);
        }
    }
    public static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static string DirectoryHash(string path, string? suffix = null) =>
        Hash("dir:" + path.TrimEnd('/', '\\').ToUpperInvariant() + suffix);

    public static string Project(SessionRecord session) => !string.IsNullOrWhiteSpace(session.WorkingDirectory)
        ? DirectoryHash(session.WorkingDirectory, session.Source.Contains("Cage") ? Path.GetDirectoryName(session.FilePath) : null)
        : Hash("file:"+session.FilePath);

    public static void Update(string file,SessionRecord? session,List<Evidence> delta,bool append)
    {
        lock(Gate)
        {
            if(session==null) {Data.Remove(file);return;}
            if(append && Data.TryGetValue(file,out var old)) delta.InsertRange(0,old.Rows);
            Data[file]=new(file,Project(session),session.Id,session.Source,session.ProjectName,delta.ToArray());
        }
    }
    public static Transcript[] Snapshot(IEnumerable<string> enabled)
    {
        lock(Gate) return Data.Values.Where(x=>enabled.Contains(x.Agent.Contains("Cage")?"Claude Code":x.Agent)).ToArray();
    }
}
