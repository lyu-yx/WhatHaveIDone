using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Collections.Generic;

namespace WhatHaveIDone;

internal sealed record ReviewReceipt(int Version,DateTimeOffset At,int Scanned,int Sessions,int Turns,int Summarized,int Conclusions,int Topics);
internal sealed record LocalRecap(string Id,DateTimeOffset At,Digest Content);
internal sealed record ReviewPoint(Instruction Row,Digest Digest);

// Keep the original evidence as the only source. Digests attach to its existing IDs.
internal static class HistoryReview
{
    internal const int Version=2;
    internal static bool Allowed(Workspace w,Instruction row,string[] enabled) =>
        row.Sources.Length>0 && !row.Sources.Any(w.Forgotten.Contains)
        && enabled.Contains(row.Agent.Contains("Cage")?"Claude Code":row.Agent)
        && Milestone.Authored(row.Request);

    internal static Digest? Summarize(Instruction row,Instruction? parent)
    {
        var milestone=Milestone.Detect(row);
        if(milestone is {Role:"user",Kind:"返工" or "验收" or "撤回"})
            return new(milestone.Kind,Milestone.Brief(milestone.Basis,120),"","用户反馈");
        if(row.Outcome.Length==0 && milestone==null && row.Intent!="决定偏好")return null;
        if(Regex.IsMatch(row.Outcome,@"^(\s*<|\s*\{|\s*\x60\x60\x60|The following is the Codex agent history)"))return null;
        var digest=CoreDigest.Local(row,parent)??CoreDigest.Report(row);
        if(digest==null && row.Sources.Length>=2 && Regex.IsMatch(row.Outcome,@"^(已|完成|本次|已经|现已|我已)"))
        {
            var first=Regex.Split(row.Outcome,@"[。！\n]|\s[|#]")[0].Trim();
            if(first.Length is >=8 and <=125 && !first.Contains('…') && !first.Contains('[') && !first.Contains('|')
                && !first.Contains("://"))digest=new("会话进展",first,"","助手报告");
        }
        if(digest==null)return null;
        var text=Regex.Split(digest.Conclusion,@"\s*(?:\|[- :]+\||!\s*\||#{2,}\s)")[0].Trim();
        if(text.Length<4 || text.Contains("[已隐藏]") || text.Contains("codex://threads/"))return null;
        if(Milestone.Risk(row.Outcome) && !Milestone.Risk(text+" "+digest.Basis))
        {
            var risk=Regex.Split(row.Outcome,@"[。；\n]").FirstOrDefault(Milestone.Risk);
            return digest with {Conclusion=Milestone.Brief(text,105), Basis=Milestone.Brief(risk??"待核实",90), Origin="待核实"};
        }
        return digest with { Conclusion=Milestone.Brief(text,135) };
    }

    internal static Dictionary<string,Digest> Prepare(Workspace w,string[] enabled,bool rebuild=false)
    {
        var rows=w.Core.Where(r=>Allowed(w,r,enabled)).ToDictionary(r=>r.Id);
        var changes=new Dictionary<string,Digest>();
        foreach(var row in rows.Values)
        {
            if(w.Curated.ContainsKey(row.Id))continue;
            if(w.Summaries.TryGetValue(row.Id,out var existing) &&
                (!rebuild || existing.Origin=="同步归纳" || !w.LocalDigestIds.Contains(row.Id)))continue;
            var parent=row.Parent==null?null:rows.GetValueOrDefault(row.Parent);
            var digest=Summarize(row,parent?.Session==row.Session?parent:null);
            if(digest!=null && digest!=existing)changes[row.Id]=digest;
        }
        return changes;
    }

    internal static void Apply(MemoryDocument doc,Dictionary<string,Digest> changes,string[] enabled,int scanned,DateTimeOffset now)
    {
        var w=doc.Work;
        var rows=w.Core.Where(r=>Allowed(w,r,enabled)).ToArray();
        var summarized=new HashSet<string>();
        int count=0;
        foreach(var row in rows)
        {
            if(changes.TryGetValue(row.Id,out var digest) && !w.Curated.ContainsKey(row.Id)
                && (!w.Summaries.TryGetValue(row.Id,out var prior) || (w.LocalDigestIds.Contains(row.Id) && prior.Origin!="同步归纳")))
            {
                w.Summaries[row.Id]=digest;
                w.LocalDigestIds.Add(row.Id);
            }
            if(!w.Curated.ContainsKey(row.Id) && !w.Summaries.ContainsKey(row.Id))continue;
            count++;
            summarized.Add(row.Session);
        }
        w.LocalDigestIds.IntersectWith(w.Summaries.Keys);
        var extra=LocalOnly(w,enabled).Keys;
        summarized.UnionWith(extra);
        count+=extra.Count;
        w.HistoryReceipt=new(Version,now,scanned,rows.Select(r=>r.Session).Union(extra).Count(),rows.Length,
            summarized.Count,count,doc.Topics.Concat(doc.ArchivedTopics).Count(t=>t.SessionIds.Any(summarized.Contains)));
    }

    internal static Dictionary<string,LocalRecap> LocalOnly(Workspace w,string[] enabled) =>
        enabled.Contains("Codex") && w.Forgotten.Count==0 ? w.LocalRecaps : new();

    internal static ReviewPoint[] Points(Workspace work,IEnumerable<string> sessions,string[] enabled)
    {
        var ids=sessions.ToHashSet();
        var archived=LocalOnly(work,enabled).Where(kv=>ids.Contains(kv.Key))
            .Select(kv=>new ReviewPoint(new(kv.Value.Id,kv.Key,"Codex","",kv.Value.At,"","","","",[],null),kv.Value.Content));
        return work.Core.Where(r=>ids.Contains(r.Session) && Allowed(work,r,enabled))
            .OrderByDescending(r=>r.ReplyAt??r.When)
            .Select(r=>(r,d:work.Curated.GetValueOrDefault(r.Id)??work.Summaries.GetValueOrDefault(r.Id)))
            .Where(x=>x.d!=null)
            .Select(x=>new ReviewPoint(x.r,x.d!))
            .Concat(archived).OrderByDescending(x=>x.Row.ReplyAt??x.Row.When)
            .DistinctBy(x=>(x.Row.Session,x.Digest.Conclusion)).ToArray();
    }

    internal static string? Lead(ReviewPoint[] points)
    {
        var latest=points.FirstOrDefault(p=>p.Digest.Origin!="用户反馈" &&
            !Regex.IsMatch(p.Digest.Conclusion,"定时任务|提醒|已成功帮你发送|已安排|定好定时|通知已") && p.Digest.Conclusion.Length>=10 && !p.Digest.Conclusion.Contains('|'));
        if(latest==null)return null;
        var detail=latest.Digest.Conclusion;
        if(latest.Digest.Origin=="待核实" && !Milestone.Risk(detail))detail="待核实 · "+detail;
        return Milestone.Brief(detail,96);
    }
}
