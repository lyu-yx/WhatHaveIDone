using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WhatHaveIDone;

// Derived from the original turn, including old snapshots. No new copy of a transcript.
internal sealed record Milestone(string Kind, string State, string Basis, string Role, DateTimeOffset At)
{
    private static readonly Regex Reopen = new(
        @"(?:仍然?|还是|依然|一直|好像|又|怎么.{0,15}?|并|就)(?:都|还)?\s*(?:没(?:有)?\s*(?:work|解决|修好|生效|搞定|起作用|变化|改善|恢复|修复|看到)|不(?:能用|行|对|生效|变化|工作|正确|起作用|显示|通过))|失效了|验收(?:未|不)通过|需要返工|问题(?:仍|还)在|复现了|still (?:broken|fails|doesn['’]t work|not working)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Uncertain = new(
        @"尚未|还没|没能|未能|无法|未经|未验证|未通过|待验证|未实测|待实测|待核实|未确认|失败|阻塞|不通过|未完成|未解决|未发布|未合并|not (?:yet|verified|tested)|blocked|failed",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Hypothetical = new(
        @"^(?:若|假如|假设|例如|比如|如果|示例|测试用例|当.{0,12}时)|是否|是不是|有没有|能否|请问|会不会|吗[?？。]?$|[“”「」]|(?:不要|无需|不必|暂不)(?:再)?(?:回滚|返工|发布|采用)|(?:没有|未)验收通过");
    private static readonly Regex Decision = new(
        @"决定采用|确认采用|就按(?:这个|照|该|方案)|按照这个(?:方案|计划)来做|改用.{1,24}方案|进入(?:测试|实施|实现|验收|写作)阶段");
    private static readonly Regex Accepted = new(@"验收通过|已确认修复|已验证通过|实测(?:通过|正常)|问题已解决|确认已解决|验证没问题");
    private static readonly Regex Delivery = new(@"已(?:经)?(?:发布|推送|合并|回滚|部署|定稿)|实验(?:已)?完成|回归检查全部通过|测试全部通过|\breleased\b|\brolled back\b", RegexOptions.IgnoreCase);
    internal static bool Risk(string text) => Uncertain.IsMatch(text);

    internal static bool Authored(string q) => !string.IsNullOrWhiteSpace(q) &&
        !Regex.IsMatch(q,@"^\s*(?:<|# |###|The following is the Codex agent history|\[\{""question|\[本地路径\])|WHATHAVEIDONE:FOCUS|<send_user_message",RegexOptions.IgnoreCase);

    internal static Milestone? Detect(Instruction row)
    {
        var q = CoreMemory.UserText(row.Request);
        if(!Authored(q))return null;
        var parts = Regex.Split(q, @"[。！？；!?\r\n]+").Select(s=>s.Trim()).Where(s=>s.Length>0 && !Hypothetical.IsMatch(s)).ToArray();
        Milestone User(string kind,string state,string text) => new(kind,state,DisclosureFilter.Clean(text),"user",row.When);
        var failure = parts.FirstOrDefault(s=>Reopen.IsMatch(s) && !s.Contains("不再失效")
            && !Regex.IsMatch(s,"没有变化的|无变化时|没有变化时|不变化时|故意|无需变化|就是不变|测试失效模式"));
        if (failure!=null) return User("返工","待复验",failure);
        if (parts.Length>0 && !q.EndsWith('?') && !q.EndsWith('？'))
        {
            foreach (var s in parts)
            {
                if (Regex.IsMatch(s,@"请回滚|撤回这个方案|放弃该方案|撤销这条")) return User("撤回","待处理",s);
                if (Accepted.IsMatch(s) && !Risk(q)) return User("验收","用户确认",s);
                if (Decision.IsMatch(s)) return User("决策","已选定",s);
                if (Delivery.IsMatch(s) && !Risk(s)) return User("交付","用户报告",s);
            }
            if(row.Intent=="纠正" && !q.Contains("如果") && !q.EndsWith("…") && Regex.IsMatch(q,"改成|改为|纠正|找错|不应该|不是这个"))return User("纠正","待核对",q);
        }

        // A report can justify a review, never user acceptance.
        var answer=row.Outcome;
        if(Risk(answer))return null;
        string? kind = Delivery.IsMatch(answer) ? "交付报告" :
            Regex.IsMatch(answer,"已定位根因|已查明原因|确认根因|找到根因") ? "技术发现" :
            Regex.IsMatch(answer,"阻塞已解除|依赖已恢复") ? "解除阻塞" : null;
        if(kind==null || Regex.IsMatch(answer,@"计划|如果|是否|预计|准备|尚无|未曾|还没有|并未|not released|[？?]",RegexOptions.IgnoreCase))return null;
        return new(kind,"助手报告",DisclosureFilter.Clean(answer),"assistant",row.ReplyAt??row.When);
    }

    // Only clear a complaint with evidence explicitly addressing the same issue.
    internal static Milestone? Outstanding(IEnumerable<Instruction> rows)
    {
        var resolved = new List<string>();
        foreach(var row in rows.OrderByDescending(r=>r.When))
        {
            var e=Detect(row);
            if(e?.Kind=="验收")resolved.Add(e.Basis);
            if(e?.Kind=="返工" && !resolved.Any(x=>SameIssue(x,e.Basis)))return e;
        }
        return null;
    }

    private static bool SameIssue(string confirmation,string complaint)
    {
        static HashSet<string> Terms(string text)
        {
            var terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(Match m in Regex.Matches(text,@"[a-zA-Z][a-zA-Z0-9_-]{2,}|[\u4e00-\u9fff]{2,}"))
            {
                if (m.Value[0]<128) { if (!m.Value.Equals("work",StringComparison.OrdinalIgnoreCase))terms.Add(m.Value); }
                else for(int i=0;i<m.Length-1;i++)terms.Add(m.Value.Substring(i,2));
            }
            return terms;
        }
        var common=Terms(confirmation);
        common.IntersectWith(Terms(complaint));
        common.ExceptWith(["问题","这个","那个","测试","已经","验证","通过","功能","现在","修改","修复","之前","解决","确认","还是","没有"]);
        return common.Count>=2 || common.Any(x=>x.Length>=4);
    }

    internal static string Brief(string raw,int limit=96)
    {
        var text=Regex.Replace(DisclosureFilter.Clean(raw),@"\s+"," ").Trim();
        if(text.Length<=limit)return text;
        var clauses=Regex.Split(text,@"(?<=[。！？；])|(?<=\.)\s+");
        var key=clauses.FirstOrDefault(s=>Risk(s)||Regex.IsMatch(s,"例外|除非|仅在|但需|except|不得|不要|禁止|仅限"));
        if(key!=null && key.Length<limit && key!=clauses[0])
        {
            var n=Math.Min(clauses[0].Length,limit-key.Length-1);
            if(n>0 && char.IsHighSurrogate(clauses[0][n-1]))n--;
            return clauses[0][..n]+"…"+key.Trim();
        }
        var length=char.IsHighSurrogate(text[limit-1])?limit-1:limit;
        return (Risk(text)?"待核实 · ":"")+text[..length]+"…";
    }
}
