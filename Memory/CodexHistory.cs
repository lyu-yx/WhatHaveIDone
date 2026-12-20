using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WhatHaveIDone;

// Codex desktop may retain turns in SQLite long after JSONL rollouts are compressed.
// No restored turns enter the UI, session sync, or remote calls through this reader.
internal static class CodexHistory
{
    private const string Lib="winsqlite3.dll";
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)]string file,out IntPtr db,int flags,IntPtr vfs);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr db,[MarshalAs(UnmanagedType.LPUTF8Str)]string sql,int length,out IntPtr stmt,IntPtr tail);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_text(IntPtr stmt,int index);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] private static extern int sqlite3_close(IntPtr db);

    private static void Query(string path,string sql,Action<Func<int,string>> consume)
    {
        int code=sqlite3_open_v2(path,out var db,1,IntPtr.Zero); // SQLITE_OPEN_READONLY
        try
        {
            if(code!=0 || sqlite3_prepare_v2(db,sql,-1,out var stmt,IntPtr.Zero)!=0)
                throw new IOException("Codex 历史库不可读或版本不兼容");
            try
            {
                string Get(int col)=>Marshal.PtrToStringUTF8(sqlite3_column_text(stmt,col))??"";
                while((code=sqlite3_step(stmt))==100)consume(Get);
                if(code!=101)throw new IOException("历史读取未完成");
            }
            finally {sqlite3_finalize(stmt);}
        }
        finally {if(db!=IntPtr.Zero)sqlite3_close(db);}
    }

    internal static string UserText(string json)
    {
        using var doc=JsonDocument.Parse(json);
        var root=doc.RootElement;
        if(root.GetProperty("type").GetString()!="userMessage")return "";
        return string.Join(" ",root.GetProperty("content").EnumerateArray()
            .Where(x=>x.TryGetProperty("type",out var t)&&t.GetString()=="text")
            .Select(x=>x.GetProperty("text").GetString()));
    }

    private static string Stamp(string folder)
    {
        return string.Join("|",new[]{"thread_history_1.sqlite","thread_history_1.sqlite-wal","state_5.sqlite","state_5.sqlite-wal"}.Select(name=>{
            var f=new FileInfo(Path.Combine(folder,name));
            return f.Exists?$"{f.Length}:{f.LastWriteTimeUtc.Ticks}":"-";
        }));
    }

    internal static HistoryBatch? Read(string folder,Dictionary<string,HistorySlice> prior,string? priorStamp=null)
    {
        string state=Path.Combine(folder,"state_5.sqlite"),history=Path.Combine(folder,"thread_history_1.sqlite");
        if(!File.Exists(state)||!File.Exists(history))return null;
        try
        {
            var stamp=Stamp(folder);
            if(priorStamp==stamp)return new HistoryBatch{Slices=prior,Stamp=stamp};
            var dirs=new Dictionary<string,string>();
            Query(state,"SELECT id,cwd FROM threads WHERE memory_mode='enabled' AND source NOT LIKE '%subagent%'",
                get=>dirs[get(0)]=get(1));
            var result=new HistoryBatch();
            var pending=new Dictionary<string,List<string>>();
            Query(history,"SELECT thread_id,count(*),max(updated_at_ordinal),max(rollout_ordinal) FROM thread_items WHERE item_type='userMessage' GROUP BY thread_id",get=>{
                string id=get(0);
                if(!dirs.TryGetValue(id,out var dir)||!Guid.TryParseExact(id,"D",out _))return;
                string hash=EvidenceIndex.Hash("v1|"+dir+"|"+get(1)+"|"+get(2)+"|"+get(3));
                if(prior.TryGetValue(id,out var old)&&old.Hash==hash)result.Slices[id]=old;
                else
                {
                    var keys=new List<string>();
                    pending[id]=keys;
                    result.Slices[id]=new(hash,dir,keys);
                }
            });
            // Only validated UUIDs enter the IN list. Never select agent, reasoning or tool items.
            foreach(var ids in pending.Keys.Chunk(250))
            {
                string values=string.Join(",",ids.Select(id=>"'"+Guid.Parse(id).ToString("D")+"'"));
                Query(history,"SELECT thread_id,item_json FROM thread_items WHERE item_type='userMessage' AND length(item_json)<=100000 AND thread_id IN ("+values+")",get=>{
                    var keys=pending[get(0)];
                    foreach(var key in HistoryPreferences.Signals(UserText(get(1))))
                        if(!keys.Contains(key))keys.Add(key);
                    result.MessagesRead++;
                });
            }
            if(Stamp(folder)==stamp)result.Stamp=stamp;
            return result;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException
            or JsonException or KeyNotFoundException or InvalidOperationException or BadImageFormatException)
        { return null; }
    }
}
internal sealed record HistorySlice(string Hash,string Directory,List<string> Signals);
internal sealed class HistoryBatch
{
    public Dictionary<string,HistorySlice> Slices {get;init;}=new();
    public string? Stamp {get;set;}
    public int MessagesRead {get;set;}
}
