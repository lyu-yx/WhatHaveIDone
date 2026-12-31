using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WhatHaveIDone;

// Codex desktop may retain turns in SQLite long after JSONL rollouts are compressed.
// Restored raw turns never enter the session feed, sync or model prompts.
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

    // Read finished turns only on a local rebuild. Ignore tool output, commentary
    // and threads without memory permission. The separate digest index stays off MCP.
    internal static Dictionary<string,LocalRecap>? Recaps(string folder,Workspace w)
    {
        string state=Path.Combine(folder,"state_5.sqlite"),history=Path.Combine(folder,"thread_history_1.sqlite");
        if(!File.Exists(state)||!File.Exists(history))return null;
        if(w.Forgotten.Count>0)return new();
        try
        {
            var known=w.Core.Where(r=>r.Agent=="Codex").Select(r=>r.Session).ToHashSet();
            var ids=new HashSet<string>();
            Query(state,"SELECT id FROM threads WHERE memory_mode='enabled' AND source NOT LIKE '%subagent%'",get=>{
                var uuid=get(0);
                if(Guid.TryParseExact(uuid,"D",out _) && !known.Contains(SessionReader.MakeStableId("codex",uuid)))ids.Add(uuid);
            });
            var result=new Dictionary<string,LocalRecap>();
            foreach(var group in ids.Chunk(150))
            {
                var values=string.Join(",",group.Select(id=>"'"+Guid.Parse(id).ToString("D")+"'"));
                var requests=new Dictionary<(string,string),string>();
                Query(history,"SELECT thread_id,turn_id,item_type,item_json,created_at_ms FROM thread_items WHERE thread_id IN ("+values+") "+
                    "AND (item_type='userMessage' OR (item_type='agentMessage' AND json_extract(item_json,'$.phase')='final_answer')) "+
                    "AND length(item_json)<=100000 ORDER BY thread_id,rollout_ordinal",get=>{
                    var key=(get(0),get(1));
                    if(get(2)=="userMessage")
                    {
                        requests[key]=CoreMemory.UserText(SessionReader.Clean(UserText(get(3))));
                        return;
                    }
                    if(!requests.Remove(key,out var request) || !Milestone.Authored(request) ||
                        System.Text.RegularExpressions.Regex.IsMatch(request,"不要记住|私密|不要记录|隐私|仅本次"))return;
                    using var json=JsonDocument.Parse(get(3));
                    if(!json.RootElement.TryGetProperty("text",out var text) || !long.TryParse(get(4),out var ms))return;
                    string session=SessionReader.MakeStableId("codex-idx",key.Item1);
                    string id=EvidenceIndex.Hash(session+":"+key.Item2);
                    var at=DateTimeOffset.FromUnixTimeMilliseconds(ms);
                    var answer=DisclosureFilter.Clean(text.GetString()??"");
                    var row=new Instruction(id,session,"Codex","",at,CoreMemory.Kind(request),DisclosureFilter.Clean(request),
                        answer,"助手报告",[id,id+"-reply"],null);
                    if(HistoryReview.Summarize(row,null) is {} digest && (!result.TryGetValue(session,out var old) || old.At<at))
                        result[session]=new(id,at,digest);
                });
            }
            return result;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException
            or JsonException or KeyNotFoundException or InvalidOperationException or BadImageFormatException or ArgumentOutOfRangeException)
        { return null; }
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
                string hash=EvidenceIndex.Hash("v2|"+dir+"|"+get(1)+"|"+get(2)+"|"+get(3));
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
