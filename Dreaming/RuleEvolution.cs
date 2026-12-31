using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;

namespace WhatHaveIDone;

internal sealed record RuleVersion(string Text,string[] Sources,DateTimeOffset ReplacedAt);

// Keep revisions on their original rule. They never become separate active facts or MCP rows.
internal static class RuleEvolution
{
    internal static bool Managed(SceneFact f)=>f.OriginKey.StartsWith("dream:",StringComparison.Ordinal)
        && f.Shared && !f.Locked && f.Path==null && f.CopyRoot==null && f.EvidenceIds is {Length:>0};
    internal static bool Managed(UserPreference p)=>p.Visible && !p.Locked && p.State==PreferenceState.Active
        && p.OriginKey==null && p.EvidenceIds.Length>0 &&
        (p.Source.StartsWith("自动归纳 · ") || p.Source.StartsWith("增量归纳 · "));

    internal const string Guidance="已有规则只作对照，不当作新证据。相同含义不新建。若新证据补充了适用条件、动作或例外，保留仍有效部分，返回完整新正文，Text 沿用原标题，Replaces 填该规则的 id。矛盾不明时跳过。示例标明来源或拟写。";
    internal static string Context(IEnumerable<(string Id,string Title,string Text)> rules,IEnumerable<string> requests)
    {
        var terms=string.Join("\n",requests);
        int Score(string t)=>Enumerable.Range(0,Math.Max(0,t.Length-1))
            .Count(i=>terms.Contains(t.Substring(i,2),StringComparison.OrdinalIgnoreCase));
        var lines=new List<string>();
        foreach(var (id,title,text) in rules.OrderByDescending(x=>Score(x.Title)*3+Score(x.Text)).ThenBy(x=>x.Id,StringComparer.Ordinal).Take(8))
        {
            if(DisclosureFilter.Clean(text)!=text || DisclosureFilter.Clean(title)!=title)continue;
            var line=JsonSerializer.Serialize(new {id,title,text},new JsonSerializerOptions
                { Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            if(lines.Sum(s=>s.Length)+line.Length<=1450)lines.Add(line);
        }
        return lines.Count==0?"":Guidance+"\n"+string.Join("\n",lines)+"\n";
    }

    internal static bool Independent(IEnumerable<Instruction> rows)
    {
        // Mirrored turns and serial restatements by another assistant count only once.
        var distinct=rows.DistinctBy(r=>System.Text.RegularExpressions.Regex.Replace(
            r.Request.ToLowerInvariant(),@"[^\p{L}\p{N}]","")).ToArray();
        return distinct.Select(r=>r.Session).Distinct().Count()>=2
            && distinct.Select(r=>r.Sources[0]).Distinct().Count()>=2;
    }

    internal static RuleVersion[] Append(RuleVersion[]? history,string text,string[] sources,DateTimeOffset now)
        => (history??[]).Append(new(text,sources,now)).TakeLast(10).ToArray();

    internal static bool Restore(Workspace w,RuleRef rule,RuleVersion version)
    {
        if(version.Sources.Any(w.Forgotten.Contains))return false;
        if(rule.Kind==RuleKind.Personal)
        {
            var p=w.Preferences.FirstOrDefault(x=>x.Id==rule.Id);
            if(p==null || !p.Visible || p.Locked || p.State!=PreferenceState.Active || p.OriginKey!=null || p.Versions.LastOrDefault()?.ReplacedAt!=version.ReplacedAt)return false;
            p.Rule=version.Text;
            p.EvidenceIds=version.Sources;
            p.Versions=p.Versions[..^1];
            p.UpdatedAt=DateTimeOffset.Now;
            return true;
        }
        if(rule.Kind!=RuleKind.Fact)return false;
        int index=w.Facts.FindIndex(x=>x.OriginKey==rule.Id);
        if(index<0)return false;
        var f=w.Facts[index];
        if(!f.Shared || f.Locked || (!Managed(f) && !f.OriginKey.StartsWith("mcp:")) || f.Versions?.LastOrDefault()?.ReplacedAt!=version.ReplacedAt)return false;
        w.Facts[index]=f with { Text=version.Text, Hash=EvidenceIndex.Hash(version.Text),
            EvidenceIds=version.Sources, Versions=f.Versions![..^1] };
        return true;
    }
}
