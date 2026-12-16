using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Security.Cryptography;

namespace WhatHaveIDone;

internal sealed class MemoryStore(string root)
{
    internal string Folder => Path.Combine(root,"MemoryV5");
    private string Pointer => Path.Combine(Folder,"current.json");
    private string Generations => Path.Combine(Folder,"generations");
    private sealed record Manifest(string File,string Hash,long Version);
    private long version;
    public bool ReadOnly { get; private set; }
    public string? Warning { get; private set; }

    private static T? Read<T>(string path) where T:class
    {
        bool found=false;
        foreach(var p in new[]{path,path+".bak"})
        {
            try
            {
                var bytes=File.ReadAllBytes(p);
                found=true;
                var value=JsonSerializer.Deserialize<T>(bytes);
                if(value!=null) return value;
            }
            catch(FileNotFoundException){}
            catch(DirectoryNotFoundException){}
            catch(JsonException){}
        }
        if(found) throw new InvalidDataException("主文件和备份无法解析");
        return null;
    }
    public MemoryDocument Open()
    {
        try
        {
            Directory.CreateDirectory(Generations);
            foreach(var path in new[]{Pointer,Pointer+".bak"})
            {
                if(!File.Exists(path)) continue;
                try
                {
                    var m=JsonSerializer.Deserialize<Manifest>(File.ReadAllBytes(path))!;
                    if(m.File!=Path.GetFileName(m.File)) throw new InvalidDataException();
                    var bytes=File.ReadAllBytes(Path.Combine(Generations,m.File));
                    if(Convert.ToHexString(SHA256.HashData(bytes))!=m.Hash) throw new InvalidDataException();
                    var loaded=JsonSerializer.Deserialize<MemoryDocument>(bytes)!;
                    if(loaded.SchemaVersion!=5) throw new NotSupportedException();
                    LegacyImporter.Validate(loaded);
                    var excluded=Read<string[]>(Path.Combine(Folder,"excluded.json"))??[];
                    loaded.Work.Forgotten.UnionWith(excluded);
                    loaded.Work.Notes.RemoveAll(n=>n.Sources.Any(loaded.Work.Forgotten.Contains));
                    loaded.Work.Pending.RemoveAll(n=>n.Sources.Any(loaded.Work.Forgotten.Contains));
                    version=m.Version;
                    if(path!=Pointer){ ReadOnly=true; Warning="已恢复上一代，只读。请检查当前代文件。"; }
                    return loaded;
                }
                catch(NotSupportedException){throw;}
                catch(Exception) when(path==Pointer){ }
            }
            if(File.Exists(Pointer) || File.Exists(Pointer+".bak")) throw new InvalidDataException();
            if(Directory.EnumerateFiles(Generations,"*.json").Any() && File.Exists(Path.Combine(Folder,"initialized")))
                throw new InvalidDataException("当前代清单已丢失");
            var old=Read<MemoryDocument>(Path.Combine(root,"memory.json")) ?? new();
            if(old.SchemaVersion is not (3 or 4)) throw new NotSupportedException();
            LegacyImporter.Validate(old);
            Copy<AppSettings>("settings.json");
            Copy<MindMapStore>("mindmaps.json");
            old.SchemaVersion=5;
            var ids=old.Topics.Concat(old.ArchivedTopics).GroupBy(t=>t.TopicId).Where(g=>g.Count()==1).Select(g=>g.Key).ToHashSet();
            foreach(var cursor in old.SyncedSessions.Values)
            {
                if(ids.Contains(cursor.AssignedTopicId))continue;
                var match=old.Topics.Where(t=>t.SessionIds.Contains(cursor.SessionId)).Take(2).ToArray();
                if(match.Length==1)cursor.AssignedTopicId=match[0].TopicId;
            }
            old.Work.Audit.Add($"旧版摘要 · 话题 {old.Topics.Count} / 归档 {old.ArchivedTopics.Count} / 优先 {old.PriorityLinks.Count}");
            if(!AtomicJson.Save(Path.Combine(Folder,"migration.json"),new {
                Topics=old.Topics.Select(t=>t.TopicId), Archived=old.ArchivedTopics.Select(t=>t.TopicId),
                Priority=old.PriorityLinks.Count,Sessions=old.SyncedSessions.Count,
                Overrides=old.ManualCategoryOverrides.Count,old.ApiCallsToday
            }) || !Save(old)) throw new IOException();
            File.WriteAllText(Path.Combine(Folder,"initialized"),"5");
            return old;
        }
        catch(Exception e)
        {
            ReadOnly=true;
            Warning="无法安全加载记忆，已停止写入。请检查数据与备份。"+e.GetType().Name;
            return new();
        }
    }
    private void Copy<T>(string file) where T:class
    {
        var value=Read<T>(Path.Combine(root,file));
        if(value!=null && !AtomicJson.Save(Path.Combine(Folder,file),value)) throw new IOException();
    }
    public static MemoryDocument Clone(MemoryDocument m) =>
        JsonSerializer.Deserialize<MemoryDocument>(JsonSerializer.SerializeToUtf8Bytes(m))!;
    public bool Save(MemoryDocument m)
    {
        if(ReadOnly) return false;
        try
        {
            LegacyImporter.Validate(m);
            if((Read<Manifest>(Pointer)?.Version??0)!=version) throw new InvalidDataException("版本冲突");
            if(m.Work.Forgotten.Count>0 && !AtomicJson.Save(Path.Combine(Folder,"excluded.json"),m.Work.Forgotten))
                throw new IOException("排除记录写入失败");
            var file=$"{version+1:D12}-{Guid.NewGuid():N}.json";
            var path=Path.Combine(Generations,file);
            m.SchemaVersion=5;
            var bytes=JsonSerializer.SerializeToUtf8Bytes(m);
            using(var stream=File.Create(path)){ stream.Write(bytes);stream.Flush(true); }
            var hash=Convert.ToHexString(SHA256.HashData(bytes));
            if(!File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes) ||
               !AtomicJson.Save(Pointer,new Manifest(file,hash,version+1))) throw new IOException();
            version++;
            try
            {
                var prior=Read<Manifest>(Pointer+".bak")?.File;
                foreach(var p in Directory.EnumerateFiles(Generations,"*.json"))
                    if(Path.GetFileName(p)!=prior && p!=path && Guid.TryParseExact(Path.GetFileNameWithoutExtension(p).Split('-').Last(),"N",out _))
                        File.Delete(p);
            }
            catch(Exception){ /* Old generations may be in use. */ }
            return true;
        }
        catch(Exception e){ Warning="记忆保存失败，请检查磁盘和版本。"+e.GetType().Name;return false; }
    }
}
