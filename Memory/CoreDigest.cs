using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace WhatHaveIDone;

internal sealed record Digest(string Title,string Conclusion,string Basis,string Origin);
internal sealed record MemoryCard(Instruction Row,Instruction? Parent,Digest Content);
internal static class CoreDigest
{
    private static readonly Regex FileName=new(@"\[([^\[\]\r\n]{2,106}\.(?:png|jpg|jpeg|webp|pdf|docx?|xlsx?|pptx?|zip|csv|md|txt|mp4|html))\]",RegexOptions.IgnoreCase);
    private static readonly Regex Formatting=new(@"https?://\S+|[A-Za-z]:[\\/]\S*|<[^>]{0,1000}>|\[[^\]]{0,200}\]\([^)]{0,300}\)?|[\x60#*_~>]|(?:\[本地路径\])",RegexOptions.IgnoreCase);
    private static readonly Regex Preamble=new(@"^(?:好的[，。！ ]*|我(?:已经|已|会|先|刚刚|可以|查了|检查了|重新看了|来|又|看了)|让我|下面|首先|接下来|收到|没问题|给你|根据你的|你说得|你觉得|如果你|需要我|明白|当然可以|感谢|建议你再|现在我|可以的|稍等|一[、.])");
    private static readonly Regex HollowConclusion=new(@"^(?:(?:分[两三多几]层看|分情况看|主要分为|看[两三]个层面|原因很明确|原因如下|具体如下|如下所述|核心原因如下)[，,：:\s]*){1,3}$|^(?:之前我只|我之前只|确实存在|确实是|是的[，,]|没错[，,]|我按你的)|复述一遍|有没有理解偏差");
    private static readonly Regex DanglingTitle=new(@"^(?:它|这[个里种样]|上述|上面|刚才|目前所有|Codex\s*我)");
    private static readonly Regex Signal=new(@"建议|原因|导致|优先|更适合|足够|就够|不需要|尚未|不能|无法|没有|已完成|已解决|已通过|已修复|不建议|决定|取消|保留|改为|更换|失败|未通过|不支持|已生成|已更新|成功|已保存|上限|区别|更高|更低|[\d.]+%|已验证|已找到|取决于|相比|采用|结论|适用于|位列|全球第一|排名|已改|已发布|恢复|修复了|可以用|仅支持|只需要|即可|必须|应当|应优先|风险|限制|由.+引起|跑通|生效|修改完毕|修好|重启|部署|已推送|重构|补齐|push|commit|requires|failed|resolved|completed|fixed|recommend",RegexOptions.IgnoreCase);
    private static readonly Regex Noise=new(@"^\s*(?:继续|好[的吧]?|行|明白|没问题|对|开始|执行|是的|同意|确认|可以|试试|再试一次|重试|收到|谢谢|ok|yes|go on|continue|done|[0-9a-z])[\s。!！.]*$",RegexOptions.IgnoreCase);
    private static readonly Regex Technical=new(@"^\s*(?:\{|<|#\s*(?:Files|AGENTS|Instructions)|\[(?:image|tool)|(?:System|User|Developer)[:：]|(?:using|import|return|const|function|var)\s|(?i:PS [A-Z]:)|/[\w-]+/|[A-Za-z]:[\\/])");
    private static readonly Regex Prefix=new(@"^(?:(?:麻烦|请|你|能不能|能否|可否|帮我|给我|帮忙|能帮我|我想知道|我需要|我希望|能|可以|顺便|现在|一下|看一下|查一下|分析一下|看下|对比一下|整理一下|找一下|查一查|调研一下|找找|看看|解释一下|把|将|请问|想问一下)\s*){1,8}");
    private static string Clean(string value)=>Regex.Replace(Formatting.Replace(DisclosureFilter.Clean(value)," "),@"\s+"," ").Trim(' ','。','，','：',':','-','；','、','?','？');
    private static string Short(string s,int length)
    {
        if(s.Length<=length)return s;
        int cut=s.LastIndexOfAny(['，','。',' ','；','、'],length-1);
        if(cut<length*0.6)cut=length;
        if(char.IsHighSurrogate(s[cut-1]))cut--;
        return s[..cut].TrimEnd()+"…";
    }
    private static string Subject(string request)
    {
        string s=Prefix.Replace(Clean(request),"");
        s=Regex.Split(s,@"[？?。！!\n]|，(?:我|请|你|然后)|\s+(?:我记得|什么情况下|帮我|我觉得|你觉得|目前|能否)")[0];
        s=Regex.Replace(s,@"(?:怎么做|怎么弄|到底有什么区别|是否合理|是什么|有什么区别|怎么样|如何解决|是怎么回事|怎么办|的对比)$",m=>m.Value=="的对比"?"对比":"");
        s=Regex.Replace(s,@"^对比(.+?)的区别$","$1怎么选");
        s=Regex.Replace(s,@"^(?:如何|怎么|为什么|目前|本机中|关于)\s*","");
        return Short(s.Trim(' ','，','。','：'),31);
    }
    private static IEnumerable<string> Statements(string value)
    {
        value=Regex.Replace(value,@"\[[^\]]{1,140}\]\(\[本地路径\]\)?"," ");
        string plain=Regex.Split(value,@"\s##|\s\||\n\|")[0];
        foreach(string part in Regex.Split(plain,@"[。！；\n]|(?<=[a-zA-Z])\.\s+"))
        {
            if(part.Contains('？')||part.Contains('?')||part.Contains('…')||part.Contains('|')||Technical.IsMatch(part))continue;
            string s=Clean(part);
            s=Regex.Replace(s,@"^(?:我的判断是|我的建议是|我的结论是|结论|建议如下|简而言之|简单来说|核心结论|一句话|实际结果|结果|答案|简短回答|当前判断|总结|核心问题|重点|主要原因|原因|最终结果|根据现有信息|从截图来看|截图中|图中显示)[，：: ]+","");
            if(s.Length<5||s.Length>155||Preamble.IsMatch(s)||HollowConclusion.IsMatch(s)||s.Contains("[本地路径]")||s.Contains('[')||s.Contains(']'))continue;
            yield return s;
        }
    }
    internal static Digest? Local(Instruction x,Instruction? parent)
    {
        var query=x.Request.Trim();
        if(Noise.IsMatch(query)||Technical.IsMatch(query)||x.Intent is "补充条件" or "背景说明"||x.State=="检索已结束")return null;
        var title=Subject(parent?.Request??query);
        var sentences=Statements(x.Outcome).ToList();
        var file=FileName.Match(x.Outcome);
        if(x.State=="已回复保存" && !Regex.IsMatch(x.Outcome,"尚未保存|无法保存|保存失败|没有保存|未能保存|未保存|校验失败|完整性验证失败"))
        {
            var name=file.Success?file.Groups[1].Value:"";
            if(name!="")title=Short(Regex.Replace(name[..name.LastIndexOf('.')],@"[_-]+"," "),38);
            var extra=sentences.FirstOrDefault(s=>Regex.IsMatch(s,@"[0-9]|排名|位列")&&!s.Contains("保存"));
            var verified=(x.Outcome.Contains("完整性已验证")||x.Outcome.Contains("校验通过"))
                && !Regex.IsMatch(x.Outcome,"未校验|未通过|不代表|尚未验证|没有验证");
            var result=(x.Intent=="找到并保存"?"已找到并保存":"已保存")+(Regex.IsMatch(name,@"(?i)\.(png|jpe?g|webp)$")||x.Outcome.Contains("原图")?"原图":"文件")+(verified?"，文件校验通过":"");
            return new(title.Length>1?title:"文件保存",result,extra??"","交付记录");
        }
        if(x.Intent=="已找到")return new(title.Length>1?title:"查找结果","已找到目标，检索结束","","本人确认");
        if(x.Intent=="决定偏好" && Regex.IsMatch(query,"以后|今后|每次|始终|默认|一律|不要再|请记住|我的偏好|我决定|一直|优先|必须")
            && !Regex.IsMatch(query,@"[?？]|考虑|也许|可能|暂时|是否|建议"))
        {
            var decision=Regex.Replace(Clean(query),@"^(我决定|请记住|我的偏好是|我希望)[：， ]*","");
            if(decision.Length is >=4 and <=76)return new(query.Contains("决定")?"已作选择":"使用偏好",decision,"","本人表述");
        }
        if(title.Length<3 || Noise.IsMatch(title) || string.IsNullOrWhiteSpace(x.Outcome))return null;
        if(x.Intent=="取消或收口" && query.Length<=45 && Regex.IsMatch(query,@"^(取消|不用再|停止|先别)"))
            return new("已调整范围",Clean(query),"","本人表述");
        // A one-off edit is useful later only if there is a concrete result to recover.
        bool transient=x.Intent is "执行请求" or "决定偏好" &&
            Regex.IsMatch(query,@"我希望|改几个字|改一下|增加.{0,10}按钮|备份一下|^P\d+");
        var answer=sentences.FirstOrDefault(s=>Signal.IsMatch(s)&&(!transient||
            Regex.IsMatch(s,@"原因|导致|校验|验证|测试|回归|通过|失败|归档|已保存|已发布|已生成|已修复|无法|[\d.]+%")));
        if(Regex.IsMatch(x.Outcome,"保存失败|无法保存|未能保存|校验失败|尚未保存"))
        {
            answer=sentences.FirstOrDefault(s=>Regex.IsMatch(s,"保存失败|无法保存|未能保存|校验失败|尚未保存"));
            return answer==null?null:new(title,answer,"","待核实");
        }
        if(answer==null || answer.Length>140 || answer==title)return null;
        if(x.State=="待核实保存"&&!Regex.IsMatch(answer,"失败|无法|未能|没有|未保存"))return null;
        if(x.State=="待核实" && !Regex.IsMatch(answer,"失败|无法|未能|尚未|(?<!有)没有|(?<!有)没|暂时"))return null;
        var why=sentences.SkipWhile(s=>s!=answer).Skip(1).FirstOrDefault(s=>s.Length<=58 &&
            Regex.IsMatch(s,@"^(因为|原因|由于|依据|目前仍|前提|但|限制|只有|尤其|尚未|仍需|仅当|如果|只有在|不过|风险|这意味着)") && !s.Contains("如果你"));
        return new(title,Short(answer,110),why??"",x.Intent=="问答研究"?"问答结论":x.State.Contains("核实")?"待核实":"执行结果");
    }

    // A report is useful even if the prompt was just “continue”. Preserve uncertainty.
    internal static Digest? Report(Instruction row)
    {
        if (row.Sources.Length < 2 || row.State == "检索已结束") return null;
        var text = Clean(row.Outcome);
        var match = Regex.Match(text,
            @"^(?:总结|结果|完成情况|交接|工作摘要|summary|result|handoff)\s*[:：]\s*(.+)$",
            RegexOptions.IgnoreCase);
        if (!match.Success && !Regex.IsMatch(text,
            @"^(已经?(?:完成|修复|修改|更新|提交|实现|整理|生成|验证|通过|推送|部署|发布|重构|补充|全部|彻底)|全链路|完整计划已|未完成|尚未|失败|阻塞|implemented\b|fixed\b|completed\b|blocked\b)",
            RegexOptions.IgnoreCase)) return null;

        var body = match.Success ? match.Groups[1].Value : text;
        if (body.Length < 5 || Noise.IsMatch(body) || Technical.IsMatch(body)) return null;
        var title = Noise.IsMatch(row.Request) ? "会话进展" : Subject(row.Request);
        return new(title, Short(body, 160), "", "助手报告");
    }

    internal static List<MemoryCard> Build(Workspace work,IEnumerable<Instruction> source)
    {
        var input=source.ToArray();
        var parents=input.ToDictionary(x=>x.Id);
        var seen=new HashSet<(string,string,string)>();
        var results=new List<MemoryCard>();
        foreach(var x in input)
        {
            if(x.Sources.Any(work.Forgotten.Contains))continue;
            var parent=x.Parent==null?null:parents.GetValueOrDefault(x.Parent);
            if(parent!=null&&parent.Sources.Any(work.Forgotten.Contains))parent=null;
            var card=work.Curated.GetValueOrDefault(x.Id);
            if(card==null && x.State!="检索已结束")
                card=work.Summaries.GetValueOrDefault(x.Id)??Local(x,parent);
            if(card==null||string.IsNullOrWhiteSpace(card.Conclusion)||!seen.Add((x.Project,card.Title,card.Conclusion)))continue;
            results.Add(new(x,parent,card));
        }
        return results;
    }

    internal static List<MemoryCard> SelectForBrief(Workspace work,IEnumerable<Instruction> source,int limit=3)
    {
        static int Tier(MemoryCard c) => c.Content.Origin switch
        {
            "我的记忆" => 4,
            "同步归纳" or "待核实" => 3,
            "本人表述" or "本人确认" or "交付记录" => 2,
            "执行结果" => 1,
            _ => 0
        };

        var ranked=Build(work,source)
            .Where(c=>Tier(c)>=1 || (!c.Content.Title.EndsWith('…') && c.Content.Conclusion.Length>=12))
            .OrderByDescending(Tier)
            .ThenByDescending(c=>c.Row.When)
            .ToList();

        var chosen=new List<MemoryCard>(limit);
        var perSession=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach(var card in ranked)
        {
            if(chosen.Count>=limit)break;
            int count=perSession.GetValueOrDefault(card.Row.Session);
            if(count>=2)continue;
            perSession[card.Row.Session]=count+1;
            chosen.Add(card);
        }
        return chosen;
    }

    internal static string FormatBriefLine(MemoryCard card)
    {
        var tag=card.Content.Origin=="待核实"?"未决":"结论";
        var title=card.Content.Title.Trim();
        var conclusion=card.Content.Conclusion.Trim();
        bool noisyTitle=title.Length==0 || (title.EndsWith('…') && (DanglingTitle.IsMatch(title) || title.Length>=24));
        return noisyTitle
            ? $"{tag} · {conclusion} ({card.Row.Session})"
            : $"{tag} · {title} · {conclusion} ({card.Row.Session})";
    }
    // Model summaries are accepted only for an actual user/reply pair included
    // in this request. Missing, malformed and unrelated suggestions have no effect.
    internal static void Record(Workspace w,IReadOnlyList<SessionMessage> sent,System.Text.Json.JsonElement suggestions)
    {
        if(suggestions.ValueKind!=System.Text.Json.JsonValueKind.Array)return;
        var byId=w.Core.ToDictionary(x=>x.Id);
        foreach(var item in suggestions.EnumerateArray().Take(3))
        {
            if(item.ValueKind!=System.Text.Json.JsonValueKind.Object
                || !item.TryGetProperty("request",out var index)||index.ValueKind!=System.Text.Json.JsonValueKind.Number
                || !index.TryGetInt32(out var number)||number<1||number>=sent.Count)continue;
            var question=sent[number-1];
            var answer=sent[number];
            if(question.Role!="user"||answer.Role!="assistant"||question.EvidenceId==null||answer.EvidenceId==null
                || !byId.TryGetValue(question.EvidenceId,out var x)||x.Sources.Length!=2||x.Sources[1]!=answer.EvidenceId
                || x.Sources.Any(w.Forgotten.Contains)||x.State!="已有回复" || Noise.IsMatch(x.Request)
                || x.Intent is "决定偏好" or "取消或收口" or "保存交付" or "找到并保存" or "明确计划")continue;
            string Field(string key)=>item.TryGetProperty(key,out var v)&&v.ValueKind==System.Text.Json.JsonValueKind.String
                ?Clean(v.GetString()??""):"";
            string title=Field("title"),conclusion=Field("result"),basis=Field("why");
            if(title.Length is <2 or >32 || conclusion.Length is <4 or >78 || basis.Length>58 ||
                conclusion==Clean(x.Request)||Preamble.IsMatch(conclusion)||conclusion.Contains("…"))continue;
            var combined=title+conclusion+basis;
            if(Regex.IsMatch(combined,@"\[|\]|[\r\n]|\|") || x.Outcome.Contains("未通过")&&conclusion.Contains("已通过"))continue;
            if(Regex.Matches(combined,@"\d+(?:\.\d+)?%?").Any(n=>!(x.Request+x.Outcome).Contains(n.Value)))continue;
            w.Summaries[x.Id]=new(title,conclusion,basis,"同步归纳");
        }
    }
    internal static bool Matches(MemoryCard card,string query)
    {
        if(query.Length==0)return true;
        static string Normalize(string s)=>Regex.Replace(Regex.Replace(s,@"排行榜|榜单|排名榜|排名","榜"),@"\s+","");
        var value=Normalize($"{card.Content.Title} {card.Content.Conclusion} {card.Content.Basis} {card.Content.Origin} {card.Row.Request} {card.Parent?.Request} {card.Row.Outcome}");
        var terms=Regex.Split(query.Trim(),@"\s+");
        return terms.All(t=>value.Contains(Normalize(t),StringComparison.OrdinalIgnoreCase) ||
            (t.Length>=3 && Normalize(t).EndsWith("榜") && value.Contains("榜") && value.Contains(Normalize(t)[..^1],StringComparison.OrdinalIgnoreCase)));
    }
}
