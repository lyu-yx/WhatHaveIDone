using System;
using System.Linq;
using System.Text;
namespace WhatHaveIDone;
internal static class ContextBuilder
{
    internal static string Build(Workspace w,Direction d,string project,Func<Note,bool>? verified=null)
    {
        if(!d.Projects.Contains(project)) return "";
        var sb=new StringBuilder($"# {d.Name}\n目标：{d.Goal}\n验收：{d.Acceptance}\n");
        var notes=w.Notes.Where(n=>n.Project==project && n.DirectionId==d.Id && !n.Revoked).ToList();
        foreach(var n in notes.Where(n=>(verified==null||verified(n)) && !notes.Any(other=>other.Replaces==n.Id)).OrderByDescending(x=>x.Locked))
            sb.AppendLine($"- [{n.Kind}] {n.Text} （{string.Join(", ",n.Sources.Select(i=>i[..Math.Min(12,i.Length)]))}）");
        sb.AppendLine("## 进行中的工作");
        foreach(var i in d.Items.Where(i=>i.Project==project && i.State!="已完成" && i.State!="已放弃"))
            sb.AppendLine($"- {i.State} · {i.Text}");
        sb.AppendLine("请先核对当前文件和验证结果。历史摘录仅作参考。");
        return DisclosureFilter.Clean(sb.ToString());
    }
}
