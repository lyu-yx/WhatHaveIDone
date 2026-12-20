using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace WhatHaveIDone;

internal sealed record ProjectGroup(Direction Main,Direction[] Members,string Domain)
{
    public DateTimeOffset Latest => Members.Max(x=>x.Progress);
    public bool Contains(string id)=>Members.Any(d=>d.Id==id);
    public string Name => Main.Name.Equals("supplementary",StringComparison.OrdinalIgnoreCase)
        && Main.NativeRoot is string path && Path.GetDirectoryName(path) is string parent
        ? Path.GetFileName(parent).Replace('_',' ')+" · 补充材料" : Main.Name;
}

internal static class ProjectGroups
{
    internal static readonly string[] Domains=["学术与论文","量化与金融","开发与工具","生活与事务"];
    internal static string Classify(string name)
    {
        if(Regex.IsMatch(name,@"论文|答辩|目标感知|补充材料|科研|基金委|重点基金|自然科学基金|supplementary|thesis|cvpr",RegexOptions.IgnoreCase))return Domains[0];
        if(Regex.IsMatch(name,@"量化|因子|回测|金融|股票|证券|投资|交易|A\s*股|ETF|quant",RegexOptions.IgnoreCase))return Domains[1];
        if(Regex.IsMatch(name,@"签证|出行|旅行|生活|租房|护照|预约|报销|visa",RegexOptions.IgnoreCase))return Domains[3];
        if(Regex.IsMatch(name,@"研究|学术|基金|实验|投稿|期刊|课题|paper",RegexOptions.IgnoreCase))return Domains[0];
        return Domains[2];
    }

    // Date-stamped copies only. Both parent path and full stem must agree.
    private static readonly Regex Version=new(
        @"^(?<stem>.+?)[ _-](?:(?:claude|copy|v|final|学位会)[ _-]?)?(?<date>\d{4})(?:[ _-](?:final|compress|draft))*$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    internal static string? FamilyKey(string root)
    {
        var path=ProjectScope.DirectoryKey(root);
        if(path==null || Path.GetDirectoryName(path) is not string parent)return null;
        var match=Version.Match(Path.GetFileName(path));
        var stem=match.Groups["stem"].Value;
        if(!match.Success || stem.Length<3 || Regex.IsMatch(stem,@"^(?:data|project|test|draft|backup|copy|temp|工作区)$",RegexOptions.IgnoreCase))return null;
        int date=int.Parse(match.Groups["date"].Value);
        if(date/100 is <1 or >12 || date%100<1 || date%100>DateTime.DaysInMonth(2000,date/100))return null;
        return Path.Combine(parent,stem).ToUpperInvariant();
    }

    internal static ProjectGroup[] Build(Workspace w)
    {
        var active=w.Directions.Where(d=>!d.Dormant).ToDictionary(d=>d.Id);
        var owner=active.Values.ToDictionary(d=>d.Id,d=>d);
        var excluded=w.SeparateProjects.Concat(w.ProjectParents.Keys).Concat(w.ProjectParents.Values).ToHashSet();
        var copies=active.Values.Where(d=>!excluded.Contains(d.Id))
            .Select(d=>(d,keys:d.WorkspaceRoots.Select(FamilyKey).OfType<string>().Distinct().ToArray()))
            .Where(x=>x.keys.Length==1).GroupBy(x=>x.keys[0]);
        foreach(var cluster in copies)
        {
            var members=cluster.Select(x=>x.d).OrderByDescending(d=>d.LinkedTopicId!=null)
                .ThenByDescending(d=>d.WorkspaceRoots.Count).ThenBy(d=>d.Id,StringComparer.Ordinal).ToArray();
            if(members.Length<2)continue;
            if(members.SelectMany(d=>d.WorkspaceRoots).Where(r=>FamilyKey(r)==cluster.Key)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count()<2)continue;
            foreach(var d in members)owner[d.Id]=members[0];
        }
        foreach(var (from,to) in w.ProjectParents)
            if(active.ContainsKey(from)&&active.TryGetValue(to,out var target))owner[from]=target;
        return active.Values.GroupBy(d=>owner[d.Id]).Select(g=>new ProjectGroup(g.Key,
            g.OrderByDescending(d=>d==g.Key).ToArray(),
            w.ProjectDomains.GetValueOrDefault(g.Key.Id)??Classify(g.Key.Name))).ToArray();
    }

    internal static void Merge(Workspace w,string source,string destination)
    {
        var groups=Build(w);
        var from=groups.Single(g=>g.Main.Id==source);
        var to=groups.Single(g=>g.Main.Id==destination);
        if(from==to)return;
        foreach(var d in to.Members.Concat(from.Members))
        {
            w.SeparateProjects.Remove(d.Id);
            if(d!=to.Main)w.ProjectParents[d.Id]=to.Main.Id;
        }
        w.Audit.Add($"{DateTime.Now:g} · 合并项目显示 · {source} → {destination}");
    }

    internal static void Split(Workspace w,string main,string member)
    {
        var group=Build(w).Single(g=>g.Main.Id==main);
        if(main==member || !group.Contains(member))return;
        foreach(var d in group.Members.Where(x=>x.Id!=main && x.Id!=member))
            w.ProjectParents[d.Id]=main;
        w.ProjectParents.Remove(member);
        w.SeparateProjects.Add(member);
        w.Audit.Add($"{DateTime.Now:g} · 拆出项目 · {member}");
    }

    // A sibling may contribute only explicit writing style. Never pass operational instructions.
    internal static bool Portable(SceneFact fact)
    {
        if(!fact.Shared || fact.Path!=null || fact.Kind is not ("场景规范" or "项目偏好" or "写作风格"))return false;
        var content=fact.Title+" "+fact.Text;
        return Regex.IsMatch(content,@"写作|语气|措辞|润色|标点|改写|writing.style|wording|phrasing|punctuation|prose|style.guide",RegexOptions.IgnoreCase)
            && !Regex.IsMatch(content,@"编译|命令|文件|终端|脚本|路径|代码|版本|同步|副本|目录|构建|执行|运行|[\\/\x60]|\d{4}|\.tex|build|compile|command|latex|script|folder|shell|path|(?:^|\s)(?:run|git|python|make)\b",RegexOptions.IgnoreCase);
    }

    internal static bool CanIncludeTimeline(Workspace w,Direction d,string? cwd)
    {
        if(d.WorkspaceRoots.Count>1)return false;
        if(RootFor(d,cwd)!=null)return true;
        return !Build(w).Any(g=>g.Members.Length>1 && g.Contains(d.Id));
    }

    internal static string? RootFor(Direction d,string? path)
    {
        var cwd=ProjectScope.DirectoryKey(path);
        if(cwd==null)return null;
        return d.WorkspaceRoots.Where(r=>cwd.Equals(r,StringComparison.OrdinalIgnoreCase)||
            cwd.StartsWith(r+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r=>r.Length).FirstOrDefault();
    }
}
