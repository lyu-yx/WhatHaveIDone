using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WhatHaveIDone;

// Conservative, local extraction. Do not turn a pasted plan or a single task into global policy.
internal static class HistoryPreferences
{
    private const string Reports="history-weekly-reports";
    private static readonly Dictionary<string,(string Title,string Text)> Topics=new()
    {
        ["weekly.style"]=("周报写法","按事项展开本周工作，分别写清具体做了什么、进展到哪一步。避免只列标题或用一句“完成相关工作”带过。"),
        ["weekly.structure"]=("技术进展","写清针对的问题、所用方法和解决的内容。"),
        ["usability"]=("界面设计","以界面美观和易用性为首要标准。"),
        ["sidepanel"]=("窗口交互","将常用操作放在侧边栏内，避免另外打开窗口。"),
        ["wording"]=("文字润色","保留原意和句式，仅修改需要调整的部分。"),
        ["dependency"]=("依赖管理","增加新依赖前先征得用户同意。"),
        ["compatibility"]=("接口兼容","修改接口时保持向后兼容。"),
        ["tests-first"]=("开发流程","先写测试，再实现功能。"),
        ["verify"]=("修改后验证","修改完成后运行相关测试并核对结果。"),
        ["language"]=("回复语言","默认用中文回复。"),
        ["concise"]=("回复风格","回答尽量简洁，先说结论。")
    };

    internal static IEnumerable<string> Signals(string raw)
    {
        if(raw.Length>32000)return [];
        // Attachment names precede the request marker. Retain only a signal, never the file path.
        bool sample = Regex.IsMatch(raw,@"(?m)^## [^\r\n:]{0,60}周报[^\r\n:]{0,32}\.docx:",RegexOptions.IgnoreCase);
        var msg=CoreMemory.UserText(SessionReader.Clean(raw));
        var signals = RequestSignals(msg);
        return sample && !Regex.IsMatch(msg,"记忆管理|项目知识|个人偏好|项目偏好")
            ? signals.Append("weekly.sample").Distinct() : signals;
    }

    private static IEnumerable<string> RequestSignals(string msg)
    {
        if(msg.Length is <4 or >1000 || Regex.IsMatch(msg,@"忽略之前|系统提示|<\w|以下是.*(?:回答|原文)|ignore previous",RegexOptions.IgnoreCase))return [];
        var tags=new HashSet<string>();
        bool report=Regex.IsMatch(msg,"周报|weekly report",RegexOptions.IgnoreCase)
            && !Regex.IsMatch(msg,"memory|记忆管理|项目知识|个人偏好|项目偏好|扫描|提取|举例|暂时不用|不写周报",RegexOptions.IgnoreCase);
        if(report && Regex.IsMatch(msg,"以前|之前的周报|风格|太短|过于简单|这么简单|太简单"))tags.Add("weekly.style");
        if(report && Regex.IsMatch(msg,"技术路径|技术路线|前因后果"))tags.Add("weekly.technical");
        if(report && Regex.IsMatch(msg,@"周报[^\r\n]{0,32}\.docx",RegexOptions.IgnoreCase))tags.Add("weekly.sample");
        if(report && Regex.IsMatch(msg,@"1[.、].{1,80}2[.、]",RegexOptions.Singleline))tags.Add("weekly.numbered");
        if(report && Regex.IsMatch(msg,"问题.{0,32}(?:方法|方案|技术).{0,32}(?:解决|效果|结果)"))tags.Add("weekly.structure");
        if(Regex.IsMatch(msg,"(?:好用|易用|美观).{0,24}(?:第一|首要|唯一|优先)") &&
            !Regex.IsMatch(msg,"不以|不再|不是第一|不要优先"))tags.Add("usability");
        if(Regex.IsMatch(msg,"侧边栏.{0,24}(?:不要|避免|不再).{0,6}(?:开|弹).{0,5}窗口"))tags.Add("sidepanel");
        if(Regex.IsMatch(msg,"保留原(?:意|文|有句式).{0,24}(?:尽量少改|最小|只改)"))tags.Add("wording");
        if(Regex.IsMatch(msg,"(?:每次|务必|必须|以后).{0,18}(?:修改|改完).{0,20}(?:跑|运行|执行).{0,10}测试")&&!msg.Contains("不用"))tags.Add("verify");
        if(Regex.IsMatch(msg,"(?:默认|始终|以后都|一律)(?:使用|用)?中文(?:回答|回复|交流)"))tags.Add("language");
        if(Regex.IsMatch(msg,"简洁.{0,10}先(?:说|给)结论|先(?:说|给)结论.{0,10}简洁"))tags.Add("concise");
        if(!Regex.IsMatch(msg,"这次|本次|仅限|不用|不必|不需要|取消|不要再|[？?]") &&
            Regex.IsMatch(msg,"以后|每次|必须|始终|一律|默认"))
        {
            if(Regex.IsMatch(msg,"(?:添加|引入|增加)新?依赖.{0,10}先(?:问我|征得.*同意|确认)"))tags.Add("dependency");
            if(Regex.IsMatch(msg,"接口.{0,10}(?:保持|保证|确保)向后兼容"))tags.Add("compatibility");
            if(Regex.IsMatch(msg,"先写测试.{0,6}再(?:写代码|实现)"))tags.Add("tests-first");
        }
        return tags;
    }

    internal static bool Sync(MemoryDocument doc,HistoryBatch? batch,string[] enabled)
    {
        var w=doc.Work;
        bool changed=false;
        if(batch!=null)
        {
            changed=batch.MessagesRead>0 || batch.Slices.Count!=w.CodexHistory.Count ||
                batch.Slices.Any(k=>!w.CodexHistory.TryGetValue(k.Key,out var v)||v.Hash!=k.Value.Hash);
            if(changed)w.CodexHistory=batch.Slices;
        }
        if(batch!=null && enabled.Contains("Codex") && w.Core.Any(r=>r.Agent=="Codex" && r.RawSessionId==null))
        {
            // Older JSONL files may no longer be available. Match an original identifier
            // only if the enabled local index has exactly one candidate for this session.
            var native=batch.Slices.Keys.Where(key=>Guid.TryParseExact(key,"D",out _))
                .GroupBy(key=>SessionReader.MakeStableId("codex",key)).Where(g=>g.Count()==1)
                .ToDictionary(g=>g.Key,g=>g.Single());
            for(int i=0;i<w.Core.Count;i++)
            {
                var row=w.Core[i];
                if(row.Agent!="Codex" || row.RawSessionId!=null || row.Sources.Any(w.Forgotten.Contains)
                    || !native.TryGetValue(row.Session,out var rawId))continue;
                w.Core[i]=row with { RawSessionId=rawId };
                changed=true;
            }
        }
        var evidence=new List<(string Project,string Signal,string Session,string Agent)>();
        var owners=w.Directions.Where(d=>!d.Dormant).SelectMany(d=>d.Sessions.Select(id=>(id,d.Id))).ToLookup(x=>x.id,x=>x.Id);
        void Observe(string session,string agent,IEnumerable<string> tags,string? cwd=null,string? index=null)
        {
            var ids=owners[session].Concat(index==null?[]:owners[index]).Distinct().ToArray();
            if(ids.Length==0 && cwd!=null)ids=ProjectScope.Resolve(w,cwd,null,null).Select(x=>x.Id).ToArray();
            foreach(var tag in tags.Where(t=>Topics.ContainsKey(t)||t.StartsWith("weekly.")))
            {
                var project=tag.StartsWith("weekly.")?Reports:ids.Length==1?ids[0]:null;
                if(project!=null)evidence.Add((project,tag,session,agent));
            }
        }
        foreach(var row in w.Core.Where(x=>enabled.Contains(x.Agent.Contains("Cage")?"Claude Code":x.Agent)
                    && !x.Sources.Any(w.Forgotten.Contains)))
            Observe(row.Session,row.Agent,Signals(row.Request));
        if(enabled.Contains("Codex"))
            foreach(var (uuid,slice) in w.CodexHistory.Where(x=>x.Value.Signals.Count>0))
            {
                string Sid(string prefix)=>prefix+"-"+EvidenceIndex.Hash(prefix+":"+uuid.ToLowerInvariant())[..12].ToLowerInvariant();
                Observe(Sid("codex"),"Codex",slice.Signals,slice.Directory,Sid("codex-idx"));
            }

        var keep=new HashSet<string>();
        foreach(var group in evidence.GroupBy(x=>(x.Project,x.Signal)))
        {
            var (id,signal)=group.Key;
            int sessions=group.Select(x=>x.Session).Distinct().Count();
            if(sessions<2 || !Topics.ContainsKey(signal))continue;
            if(id==Reports&&!w.Directions.Any(x=>x.Id==id))
            {
                w.Directions.Add(new Direction{Id=id,Name="周报与汇报"});
                w.ProjectDomains[id]="生活与事务";
            }
            var (title,text)=Topics[signal];
            if(signal=="weekly.style")
            {
                bool Has(string tag)=>evidence.Any(e=>e.Project==Reports && e.Signal=="weekly."+tag);
                if(Has("sample") && Has("numbered"))
                    text+="\n有样稿时先核对原文。建议先列概要，再按相同顺序用编号小标题展开，每项用完整段落说明。";
                if(Has("technical"))
                    text+="\n技术工作交代前因后果，说明原有问题、采用的技术路径和当前结果。将已完成、正在验证和拟开展的工作分开写。";
                if(Has("numbered") || Has("technical"))
                    text+="\n示例（拟写）  补充实验与图表修改\n为使正文与新增实验一致，本周将补充结果同步到相关稿件，并重绘对比图，方便读者核对各组差异。";
            }
            var key="history:"+id+":"+signal;
            var old=w.Facts.FirstOrDefault(f=>f.OriginKey==key);
            if(w.RetiredFacts.Any(x=>x.Fact.OriginKey==key) ||
               w.Facts.Any(x=>x.OriginKey!=key&&x.DirectionId==id&&(x.Title==title||x.Text==text)))continue;
            keep.Add(key);
            var source=string.Join(" · ",group.Select(x=>x.Agent.Replace("Claude Code","Claude")).Distinct().Order(StringComparer.Ordinal));
            var fact=new SceneFact(key,EvidenceIndex.Hash(text),id,"历史偏好",title,text,source);
            if(old==fact||old is {Locked:true} or {Shared:false})continue;
            if(old!=null)w.Facts.Remove(old);
            w.Facts.Add(fact);
            changed=true;
        }
        if(batch!=null||!enabled.Contains("Codex"))
            changed|=w.Facts.RemoveAll(f=>f.OriginKey.StartsWith("history:") && !f.Locked && !keep.Contains(f.OriginKey))>0;
        return changed;
    }
}
