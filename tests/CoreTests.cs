using System.IO;
using System.Text.Json;
using System.Reflection;
using WhatHaveIDone;

internal static class CoreTests
{
    public static void Inspect(string input,string snapshot)
    {
        object?[] args=[new FileInfo(input),null,null];
        var method=typeof(SessionReader).GetMethod("ParseCodexFileIncremental",BindingFlags.NonPublic|BindingFlags.Static)!;
        method.Invoke(null,args);
        var parsed=args[2]!;
        var session=(SessionRecord)parsed.GetType().GetProperty("Session")!.GetValue(parsed)!;
        var events=(List<Evidence>)parsed.GetType().GetField("Batch")!.GetValue(parsed)!;
        var src=new Transcript(input,"demo",session.Id,"Codex","test",events.ToArray());
        var m=JsonSerializer.Deserialize<MemoryDocument>(File.ReadAllBytes(snapshot))!;
        var linked=m.Topics.Where(t=>t.SessionIds.Contains(session.Id)).ToArray();
        void Show() => Console.WriteLine($"topics={linked.Length}, next={linked.Sum(t=>t.NextGoals.Count)}, priority={m.PriorityLinks.Count(l=>linked.Any(t=>t.TopicId==l.TopicId))}, mixed={linked.Sum(t=>t.DoneItems.Count(x=>x.Contains("Manus")))}");
        Show();
        var rows=CoreMemory.Parse(src);
        foreach(var x in rows)Console.WriteLine($"{x.When.LocalDateTime:t} {x.Intent} {x.State} parent={x.Parent!=null} verified={x.Sources.All(id=>new Hit(src,events.Single(e=>e.Id==id)).Verified())}");
        CoreMemory.Refresh(m,[src]);Show();
        var result=CoreMemory.SearchCore(rows,"榜单",false);
        Console.WriteLine("conclusions="+CoreMemory.SearchCore(rows,"",false).Length+" top="+result.FirstOrDefault()?.State);
        Console.WriteLine($"retired={m.Work.Retired.Count}, repeated={CoreMemory.Refresh(m,[src])}");
    }
    internal static void Run(Action<bool,string> check)
    {
        const string goal="确认是否还需补充网盘缓存排查，若无遗漏即可归档";
        const string other="把图片发给评审";
        Transcript Make(params string[] texts)=>new("demo","P","S","Codex","",texts.Select((text,i)=>
            new Evidence(i.ToString(),0,0,"",i%2==0?"user":"assistant",DateTimeOffset.UnixEpoch.AddMinutes(i),text)).ToArray());
        var t=Make("你帮我找一下前年资料 我记得有一张竞赛榜单截图","建议查看网盘历史缓存","不记得了，但存过","原图仍未找到，网盘可能有缓存。",
            "# Files mentioned by the user:\n## My request:\n&#x20;找到了 帮我存起来 <image name=\"demo\"> </image>","已经保存原图。","帮我对比 Alpha 和 Beta 的价格","这里是价格对比。");
        var item=new TopicThread{TopicId="topic",SessionIds=["S"],Title="竞赛榜单截图",NextGoals=[goal,other],DoneItems=["保存竞赛榜单截图，并完成 Alpha 和 Beta 比较"]};
        var m=new MemoryDocument { SchemaVersion=5,Topics=[item],PriorityLinks=[new(){TopicId="topic",Text=goal}] };
        check(CoreMemory.Refresh(m,[t])&&m.Work.Core.Count==4,"local core without AI");
        check(CoreMemory.SearchCore(m.Work.Core,"竞赛榜单",false).First().Intent=="找到并保存","lookup joins original query and closure");
        check(CoreMemory.SearchCore(m.Work.Core,"",false).Length==2,"two independent conclusions");
        check(CoreMemory.SearchCore(m.Work.Core,"竞赛排行榜",false).First().Intent=="找到并保存","rank term alias");
        check(m.Work.Core[0].Intent=="问答研究" && m.Work.Core[0].Parent==null,"question independent");
        check(m.Work.Core[1].State=="已回复保存"&&m.Work.Core[3].State=="检索已结束","closure and attachment");
        check(item.NextGoals.SequenceEqual([other]) && m.PriorityLinks.Count==0 && m.Work.Retired.Count==1,"drop only stale lead");
        check(!CoreMemory.Refresh(m,[t]),"rescan idempotent");
        item.NextGoals.Add(goal);
        check(CoreMemory.Reconcile(m,m.Work.Core)&&!item.NextGoals.Contains(goal),"resurfaced lead suppressed");
        CoreMemory.Restore(m,m.Work.Retired.Single());
        check(!CoreMemory.Reconcile(m,m.Work.Core)&&item.NextGoals.Contains(goal)&&m.PriorityLinks.Count==1,"restore wins");
        check(CoreMemory.Parse(Make("找到了吗？","没有找到")).Single().State!="用户确认已找到","question not closure");
        check(CoreMemory.Parse(Make("找到了，帮我保存","保存失败")).Single().State=="待核实保存","failed save");
        check(CoreMemory.Parse(Make("帮我找一下资料","暂未找到","找到了，但请继续查别的版本","正在查找")).First().State!="检索已结束","continue search");
        check(CoreMemory.UserText("<environment_context>test</environment_context>")=="","ignore environment");
    }
}
