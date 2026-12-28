using System.IO;
using System.Text.Json;
using System.Diagnostics;
using WhatHaveIDone;
internal static class DigestTests
{
    internal static void Inspect(string path)
    {
        var w=JsonSerializer.Deserialize<MemoryDocument>(File.ReadAllBytes(path))!.Work;
        var time=Stopwatch.StartNew();
        var cards=CoreDigest.Build(w,w.Core);
        Console.WriteLine($"rows={w.Core.Count} cards={cards.Count} ms={time.ElapsedMilliseconds} raw={cards.Count(c=>c.Content.Conclusion==c.Row.Outcome)}");
        Console.WriteLine(string.Join(", ",cards.GroupBy(c=>c.Content.Origin).Select(g=>g.Key+" "+g.Count())));
        foreach(var c in cards.Where(c=>c.Row.Session=="codex-15a4aff64ac1"))Console.WriteLine(c.Content);
        Console.WriteLine("markup "+cards.Count(c=>c.Content.Conclusion.IndexOfAny(['[',']','|','#','…'])>=0));
    }
    static Instruction Row(string id,string intent,string q,string a,string state="已有回复",string? parent=null)
        => new(id,"session","Codex","demo",new DateTimeOffset(2026,12,15,16,10,0,TimeSpan.FromHours(8)).AddHours(-(int.TryParse(id,out var n)?n:7)),intent,q,a,state,[id],parent);
    public static Workspace Example()
    {
        var w=new Workspace();
        w.Core.AddRange([
            Row("1","找到并保存","找到了 帮我存起来","已保存原图，画质无损，文件完整性已验证。 [竞赛_模型评测_图像生成第一.png]([本地路径] 截图中 模型 A 排名第一，得分 1338。","已回复保存","parent"),
            Row("parent","检索","你帮我找一下之前的竞赛评测截图","还没找到截图，建议看看网盘。","检索已结束"),
            Row("2","问答研究","帮我对比普通版和专业版的区别？需要额外付费吗？","我查了很多资料。 我的判断是，日常文档整理用普通版就足够了。只有在批量处理视频时才需要专业版。 ## 三种版本 | 价格 | 对比 |"),
            Row("3","决定偏好","以后都把运行包和源代码放到同一项目目录。","好的","用户表述"),
            Row("4","执行请求","继续","我先看看代码。"),
            Row("5","执行请求","帮我改一下","正在处理。"),
            Row("6","执行请求","调整示例","这里是长表格 | 任务 | 路径 |")
        ]);
        return w;
    }
    public static void Run(Action<bool,string> check)
    {
        var w=Example();
        var cards=CoreDigest.Build(w,w.Core);
        check(cards.Count==3,"digest removes process chatter");
        check(cards[0].Content.Conclusion.Contains("原图")&&!cards[0].Content.Title.Contains(".png"),"artifact summary");
        check(cards[1].Content.Conclusion.StartsWith("日常")&&cards[1].Content.Basis.Contains("批量"),"decision and boundary");
        check(CoreDigest.Matches(cards[0],"竞赛")&&!CoreDigest.Matches(cards[1],"竞赛"),"parent search");
        check(cards.All(c=>!c.Content.Conclusion.Contains("本地路径")&&!c.Content.Conclusion.Contains("我查了")),"no path or preamble");
        var source=w.Core[2] with {Sources=["2","a"]};
        w.Core[2]=source;
        SessionMessage[] sent=[new("user",source.Request,source.When,"2"),new("assistant",source.Outcome,source.When,"a")];
        var patch=System.Text.Json.JsonSerializer.Deserialize<MemoryEvolutionPatch>(
            """{"Digests":[{"request":1,"title":"版本选择","result":"普通版足够日常文档整理","why":"视频批处理需要专业版"}]}""")!;
        CoreDigest.Record(w,sent.Reverse().ToArray(),patch.Digests);
        check(w.Summaries.Count==0,"reject mismatched evidence pair");
        CoreDigest.Record(w,sent,patch.Digests);
        check(CoreDigest.Build(w,w.Core)[1].Content.Origin=="同步归纳","summary grounded to both sent IDs");
        w.Curated["2"]=new("手工标题","我的结论","","我的记忆");
        var invalid=System.Text.Json.JsonSerializer.Deserialize<MemoryEvolutionPatch>(
            """{"Digests":[{"request":1,"title":"版本选择","result":"每周可节省 997 元","why":"未确认"}]}""")!;
        CoreDigest.Record(w,sent,invalid.Digests);
        check(!w.Summaries["2"].Conclusion.Contains("997"),"summary rejects invented number");
        check(CoreDigest.Build(w,w.Core)[1].Content.Origin=="我的记忆","manual update outranks model");
        var broken=Row("8","保存交付","保存会议记录","刚才已保存，但是校验失败。","已回复保存");
        check(CoreDigest.Local(broken,null)?.Origin=="待核实","verification error not presented as successful");
        check(CoreDigest.Build(w,[w.Core[0],w.Core[0] with {Id="again"}]).Count==1,"same result grouped per project");
        check(CoreDigest.Build(w,[w.Core[0],w.Core[0] with {Id="again",Project="other"}]).Count==2,"distinct projects stay separate");
        var reload=MemoryStore.Clone(new(){Work=w}).Work;
        check(CoreDigest.Build(reload,reload.Core)[1].Content.Title=="手工标题","saved override");
        check(CoreDigest.Local(Row("bad","保存交付","保存资料","暂时无法保存，因为权限不足。","待核实保存"),null)?.Conclusion.Contains("无法保存")==true,"failure intact");

        // Hollow preamble/meta statements should be skipped in favor of substantive conclusions
        check(CoreDigest.Local(Row("h1","问答研究","项目与偏好的整体记忆也是实时读取热更新的吗？","分两层看，原因很明确。"),null)==null,
            "skip hollow transitional sentence");
        check(CoreDigest.Local(Row("h2","问答研究","Codex 我检查了本机的几个来源： - AGENTS.md","之前我只检查了 Codex 的原生记忆文件，没有覆盖它的完整本地历史数据库。"),null)==null,
            "skip intermediate self-narrative");
        check(CoreDigest.Local(Row("h3","问答研究","目前所有的项目偏好都是claude拿过来的","确实存在采集不完整的问题，目前的联邦记忆还没有真正做到多 Agent 自动汇总。"),null)==null,
            "skip stale problem echo");
        var noisyCard = new MemoryCard(
            Row("h4","执行请求","它既不在活跃也不在归档的原因是空绑定与永久跳过","已完成全部机制改造并通过全量回归测试（376 / 376 项全部通过）。"),
            null,
            new("它既不在活跃也不在归档的原因是空绑定…","已完成全部机制改造并通过全量回归测试（376 / 376 项全部通过）","","执行结果"));
        var formatted = CoreDigest.FormatBriefLine(noisyCard);
        check(formatted.StartsWith("结论 · 已完成全部机制改造") && !formatted.Contains("它既不在活跃"),
            "strip noisy truncated dangling title in brief");
        var pendingCard = noisyCard with { Content = new("同步异常","未能保存本地快照","","待核实") };
        check(CoreDigest.FormatBriefLine(pendingCard).StartsWith("未决 · 同步异常 · 未能保存本地快照"),
            "tag unresolved card as pending");
    }
}
