using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace WhatHaveIDone;

internal sealed record Instruction(string Id,string Session,string Agent,string Project,DateTimeOffset When,
    string Intent,string Request,string Outcome,string State,string[] Sources,string? Parent)
{
    public DateTimeOffset? ReplyAt { get; init; }
    public string? RawSessionId { get; init; }
    public string? PreferenceExcerpt { get; init; }
}
internal sealed record RetiredGoal(string TopicId,string Text,string Reason,bool Priority);

internal static class CoreMemory
{
    private static readonly Regex Found=new(@"^(?:我|已经|已|我已经|我已|终于|自己|我自己|刚刚|刚才|刚|后来|现在|图片|原图|文件|截图|那张图|\s|[，。！,])*找到了(?![吗么没？?])",RegexOptions.Compiled);
    private static readonly Regex SaveRequest=new("存起来|保存|存下来|归档|留存|备份|收好|存一下|存好|下载下来",RegexOptions.Compiled);
    private static readonly Regex Search=new("找一下|找一找|查找|寻找|帮我找|搜一下|检索|排查|在哪|搜寻|找出|定位|找到|查询",RegexOptions.Compiled);
    private static readonly Regex ConfirmSave=new(@"(?:已(?:经)?|成功)(?:帮你|为你|将.{0,50}?)?(?:保存|存好|存入|备份|归档|存放)|保存(?:好了|成功|完成)|存好了",RegexOptions.Compiled);
    private static readonly Regex ContinueSearch=new(@"(?:继续|仍需|还要|还需|重新|还是要|再|还得).{0,10}(找|查|搜|定位)|没找对|找错了|不是这|还没找到|没有找到",RegexOptions.Compiled);
    private static readonly Regex Choice=new(@"^(确认是否|是否还|如有需要|若有需要|询问是否|如需|若需|可考虑|考虑是否|确认还需不需要|评估是否还需)|(?:如无|若无).{0,10}归档",RegexOptions.Compiled);
    private static readonly Regex Noise=new(@"^<(environment_context|system-reminder|permissions instructions|turn_aborted|collaboration_mode|user_instructions|app-context|skill|local-command|codex_apps_client_time_context)\b|^# AGENTS\.md instructions",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    internal static string UserText(string raw)
    {
        int marker=raw.LastIndexOf("## My request:",StringComparison.OrdinalIgnoreCase);
        if(marker>=0)raw=raw[(marker+"## My request:".Length)..];
        raw=System.Net.WebUtility.HtmlDecode(raw).Trim();
        if(Noise.IsMatch(raw))return "";
        raw=Regex.Replace(raw,@"<image\b[^>]*>.*?</image>|<image\b[^>]*>|</image>|<environment_context>.*?</environment_context>"," ",RegexOptions.Singleline|RegexOptions.IgnoreCase);
        return Regex.Replace(raw,@"\s+"," ").Trim();
    }
    private static string Clip(string text,int length)
    {
        var value=Regex.Replace(DisclosureFilter.Clean(text),@"\s+"," ").Trim().Replace("**","");
        return value.Length<=length?value:value[..length]+"…";
    }
    internal static string Kind(string q)
    {
        if(Regex.IsMatch(q,"不用再|不必再|取消|停止|先别|暂不|无需再"))return "取消或收口";
        if(Found.IsMatch(q)&&!ContinueSearch.IsMatch(q))return SaveRequest.IsMatch(q)?"找到并保存":"已找到";
        if(Regex.IsMatch(q,"不是这个|改成|改为|纠正|找错|不应该|不需要"))return "纠正";
        if(Regex.IsMatch(q,"^(?:请|你|麻烦|能否|可以|帮我|再|帮忙|给我){0,5}找(一下|一找|出|到|找)"))return "检索";
        if(Regex.IsMatch(q,"对比|区别|什么情况下|为什么|怎么理解|有什么|比较|是否合理|请解释|分析一下|怎么看"))return "问答研究";
        if(!Search.IsMatch(q)&&Regex.IsMatch(q,"^(我)?(不记得|记不清|我记得|记得|之前存|那时候|当时是)"))return "补充条件";
        if(Search.IsMatch(q))return "检索";
        if(Regex.IsMatch(q,"以后都|我决定|我希望|我的偏好|请记住"))return "决定偏好";
        if(SaveRequest.IsMatch(q))return "保存交付";
        if(Regex.IsMatch(q,"提醒我|列为待办|稍后|明天|下周|还需要做"))return "明确计划";
        if(q.EndsWith('?')||q.EndsWith('？'))return "问答研究";
        return "执行请求";
    }
    public static List<Instruction> Parse(Transcript t)
    {
        var list=new List<Instruction>();
        string? search=null;
        var rows=t.Rows;
        for(int i=0;i<rows.Length;i++)
        {
            var row=rows[i];
            if(row.Role!="user")continue;
            string q=UserText(row.Text);
            if(q.Length==0)continue;
            int end=i+1;
            while(end<rows.Length && rows[end].Role!="user")end++;
            Evidence? reply=end>i+1?rows[end-1]:null;
            string a=reply?.Text??"";
            var kind=Kind(q);
            if(kind=="补充条件" && search==null)kind="背景说明";
            if(kind=="检索")search=row.Id;
            string? parent=kind is "已找到" or "找到并保存" or "补充条件" or "取消或收口" or "纠正"? search:null;
            if(kind is not ("检索" or "补充条件"))search=null;
            bool saved=ConfirmSave.IsMatch(a)&&!Regex.IsMatch(a,"保存失败|没能保存|未能保存|无法保存|还没有保存|尚未保存|没有保存");
            string status=kind switch
            {
                "已找到"=>"用户确认已找到",
                "找到并保存" or "保存交付"=>saved?"已回复保存":"待核实保存",
                "明确计划"=>"用户计划",
                "取消或收口"=>"用户收口",
                "补充条件"=>"背景信息",
                "决定偏好"=>"用户表述",
                "问答研究"=>a.Length>0?"已有回复":"待回答",
                _=>a.Length==0?"等待结果":Regex.IsMatch(a,"没找到|未找到|还没找到|未完成|失败|尚未")?"待核实":"已有回复"
            };
            list.Add(new(row.Id,t.Session,t.Agent,t.Project,row.Time,kind,Clip(q,180),Clip(a,225),status,
                reply==null?[row.Id]:[row.Id,reply.Id],parent)
            {
                ReplyAt = reply?.Time,
                PreferenceExcerpt = q.Length > 180 ? DreamEngine.ExtractPreferenceExcerpt(q) : null
            });
            if(parent!=null && kind is "已找到" or "找到并保存" or "取消或收口")
            {
                int k=list.FindIndex(x=>x.Id==parent);
                if(k>=0)list[k]=list[k] with {State="检索已结束"};
            }
        }
        return list;
    }
    internal static Instruction[] SearchCore(IEnumerable<Instruction> source,string query,bool all)
    {
        var list=source.ToArray();
        var lookup=list.ToDictionary(x=>x.Id);
        var closed=list.Where(x=>x.Parent!=null&&x.Intent is "找到并保存" or "已找到" or "取消或收口")
            .Select(x=>x.Parent!).ToHashSet();
        static string Key(string value)=>Regex.Replace(Regex.Replace(value,@"排行榜|榜单|排名榜|排名","榜"),@"[？?。！! ]","");
        var q=Key(query);
        int Score(Instruction x)
        {
            if(q.Length==0)return 1;
            var context=x.Parent!=null && lookup.TryGetValue(x.Parent,out var root)?root.Request:"";
            string value=Key(x.Request+" "+x.Outcome+" "+context+" "+x.Intent+" "+x.State);
            if(value.Contains(q,StringComparison.OrdinalIgnoreCase))return 100;
            if(q.Length<3)return 0;
            int score=Common(q,value);
            return score>=Math.Max(1,Math.Min(4,q.Length/5))?score:0;
        }
        return list.Where(x=>all || (!closed.Contains(x.Id)&&x.Intent!="补充条件"))
            .Select(x=>(row:x,score:Score(x))).Where(p=>p.score>0)
            .OrderByDescending(p=>p.score).ThenByDescending(p=>p.row.When).Select(p=>p.row).ToArray();
    }
    public static bool Refresh(MemoryDocument m,Transcript[] transcripts) => Merge(m,transcripts.SelectMany(Parse));
    internal static bool Merge(MemoryDocument m,IEnumerable<Instruction> extracted)
    {
        var w=m.Work;
        var rows=w.Core.ToDictionary(x=>x.Id);
        bool changed=false;
        {
            foreach(var item in extracted)
            {
                if(item.Sources.Any(w.Forgotten.Contains))continue;
                if(rows.TryGetValue(item.Id,out var old)&&old.State==item.State&&old.Outcome==item.Outcome
                    &&old.Request==item.Request
                    &&old.Intent==item.Intent&&old.Sources.SequenceEqual(item.Sources))
                {
                    if ((item.RawSessionId==null || item.RawSessionId==old.RawSessionId) && old.ReplyAt == item.ReplyAt && old.PreferenceExcerpt == item.PreferenceExcerpt) continue;
                }
                else w.Summaries.Remove(item.Id);
                rows[item.Id]=item.RawSessionId==null && old?.Session==item.Session ? item with { RawSessionId=old.RawSessionId } : item;
                changed=true;
            }
        }
        if(changed)w.Core=rows.Values.OrderByDescending(x=>x.When).ToList();
        return Reconcile(m,w.Core)||changed;
    }
    public static void Restore(MemoryDocument m,RetiredGoal goal)
    {
        var topic=m.Topics.FirstOrDefault(x=>x.TopicId==goal.TopicId);
        if(topic==null)return;
        if(!topic.NextGoals.Contains(goal.Text))topic.NextGoals.Insert(0,goal.Text);
        topic.Status="进行中";
        m.Work.RestoredGoals.Add(goal.TopicId+"\n"+goal.Text);
        if(goal.Priority&&!m.PriorityLinks.Any(x=>x.TopicId==goal.TopicId&&x.Text==goal.Text))
            m.PriorityLinks.Add(new(){UserSelected=true,TopicId=goal.TopicId,Text=goal.Text,BoundGoalText=goal.Text});
        m.PriorityNextSteps=m.PriorityLinks.Where(x=>!x.IsCompleted).Select(x=>x.Text).ToList();
        m.Work.Retired.Remove(goal);
    }

    internal static bool Optional(string text)=>Choice.IsMatch(text.Trim());
    private static int Common(string a,string b)
    {
        var x=Regex.Replace(a.ToLowerInvariant(),@"[^\p{L}\p{N}]","");
        var y=Regex.Replace(b.ToLowerInvariant(),@"[^\p{L}\p{N}]","");
        return Enumerable.Range(0,Math.Max(0,x.Length-1)).Select(i=>x.Substring(i,2)).Distinct()
            .Count(z=>y.Contains(z,StringComparison.Ordinal));
    }
    private static bool IsProtected(MemoryDocument m,TopicThread topic,string goal)
        =>m.ManuallyReopenedTodos.Contains(goal)||m.Work.RestoredGoals.Contains(topic.TopicId+"\n"+goal);
    public static bool Reconcile(MemoryDocument m,IReadOnlyList<Instruction> items)
    {
        bool changed=false;
        var bySession=items.ToLookup(x=>x.Session);
        foreach(var topic in m.Topics)
        {
            var rows=topic.SessionIds.SelectMany(id=>bySession[id]).OrderBy(x=>x.When).ToList();
            var closing=rows.LastOrDefault(x=>x.Parent!=null && x.Intent is "已找到" or "找到并保存");
            if(closing==null)continue;
            var start=rows.FirstOrDefault(x=>x.Id==closing.Parent);
            if(start==null||Common(start.Request,topic.Title+" "+topic.ContextSummary)<2)continue;
            var later=rows.Where(x=>x.When>closing.When).ToArray();
            if(later.Any(x=>ContinueSearch.IsMatch(x.Request)||x.Intent=="检索"))continue;
            if(ContinueSearch.IsMatch(closing.Request))continue;
            var leads=string.Join(" ",rows.Where(x=>x.When>=start.When&&x.When<closing.When).Select(x=>x.Outcome));
            var goals=topic.NextGoals.Concat(m.PriorityLinks.Where(p=>p.TopicId==topic.TopicId&&!p.IsCompleted).Select(p=>p.Text)).Distinct().ToList();
            foreach(string goal in goals)
            {
                if(IsProtected(m,topic,goal)||later.Any(x=>Common(x.Request,goal)>=2))continue;
                bool lead=Regex.IsMatch(goal,"查找|搜索|排查|检索|缓存|聊天记录|再找|寻找|继续找") &&
                    (Common(leads,goal)>0||Common(start.Request,goal)>1);
                if(!lead || (!Optional(goal)&&!Regex.IsMatch(goal,"继续|补充|排查|再找|进一步|尝试")))continue;
                if(Regex.IsMatch(goal,"发给|分享给|交给|提交给|上传至|备份至|删除|清理"))continue;
                bool priority=m.PriorityLinks.Any(p=>p.TopicId==topic.TopicId&&!p.IsCompleted&&(p.Text==goal||p.BoundGoalText==goal));
                if(!m.Work.Retired.Any(r=>r.TopicId==topic.TopicId&&r.Text==goal))
                    m.Work.Retired.Add(new(topic.TopicId,goal,"用户已找到目标，旧检索线索不再是待办",priority));
                topic.NextGoals.RemoveAll(g=>g==goal);
                m.PriorityLinks.RemoveAll(p=>!p.UserSelected&&p.TopicId==topic.TopicId&&!p.IsCompleted&&(p.Text==goal||p.BoundGoalText==goal));
                changed=true;
            }
            if(closing.State=="已回复保存" && topic.SessionIds.Count==1 && topic.NextGoals.Count==0
                && m.Work.Retired.Any(r=>r.TopicId==topic.TopicId))
            {
                if(topic.Status!="已告一段落"){topic.Status="已告一段落";changed=true;}
                var summary=Regex.Replace(topic.ContextSummary,@"[，。 ]*待确认是否归档[。 ]*$","。");
                if(topic.ContextSummary!=summary){topic.ContextSummary=summary;changed=true;}
                foreach(var follow in later.Where(x=>x.Intent=="问答研究"))
                foreach(Match token in Regex.Matches(follow.Request,@"[A-Za-z]{4,}"))
                {
                    if(topic.Title.Contains(token.Value,StringComparison.OrdinalIgnoreCase)||start.Request.Contains(token.Value,StringComparison.OrdinalIgnoreCase))continue;
                    for(int i=0;i<topic.DoneItems.Count;i++)
                    {
                        var line=topic.DoneItems[i];
                        var revised=Regex.Replace(line,@"[，,。；]\s*(并)?(完成|开展|进行了)?\s*"+Regex.Escape(token.Value)+@"\b.*$","",RegexOptions.IgnoreCase);
                        if(revised.Length>5&&line!=revised)
                        {
                            m.Work.Audit.Add($"旧版混合摘要 · {topic.TopicId} · {line}");
                            topic.DoneItems[i]=revised;changed=true;
                        }
                    }
                }
            }
        }
        if(changed)m.PriorityNextSteps=m.PriorityLinks.Where(x=>!x.IsCompleted).Select(x=>x.Text).ToList();
        return changed;
    }
}
