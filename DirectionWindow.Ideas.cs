using System;
using System.Linq;
using System.Text;
using System.Windows;

namespace WhatHaveIDone;

internal partial class DirectionWindow
{
    // A reading view over evidence and draft suggestions. It never changes the stored record.
    private void Ideas(Direction d)
    {
        var text=new StringBuilder();
        var rows=IdeaOutline.Build(work,d,Project);
        Label(d.Name,true);
        var question=string.IsNullOrWhiteSpace(d.Goal)?"先在方向档案中写下你想弄清的问题。":d.Goal;
        Label(question);
        text.AppendLine($"# {d.Name}\n{question}");
        if(d.Acceptance.Length>0)Label("判断标准 · "+d.Acceptance);
        Actions(("整理新素材",()=>{tab=2;Draw();}),("挑选素材",()=>{tab=1;Draw();}),
            ("复制思路",()=>{Clipboard.SetText(DisclosureFilter.Clean(text.ToString()));Status.Text="已复制当前思路，草稿状态保留";}));
        if(rows.Length==0)
        {
            Label("从一个问题开始",true);
            Label("在「查找证据」中挑选相关消息，再预览和整理。也可以打开方向档案，先记录自己的想法。");
            return;
        }
        var index=Hits.ToLookup(h=>h.Entry.Id);
        foreach(var row in rows)
        {
            var status=row.Pending?"草稿 · 尚未确认":"已采纳";
            bool verified=row.Sources.All(id=>index[id].Any(h=>h.Verified()));
            if(!verified)status="来源需复核";
            Label(row.Title+"    ·    "+status,true);
            Label(row.Text);
            text.AppendLine($"\n## {row.Title}（{status}）\n{row.Text}");
            if(!string.IsNullOrWhiteSpace(row.Reason) && row.Reason!=row.Text)
            {
                Label("理由 · "+row.Reason);
                text.AppendLine("理由 · "+row.Reason);
            }
            if(row.Sources.Length==0)continue;
            Actions(($"核对 {row.Sources.Length} 条依据",()=>Sources(row.Sources)),
                (row.Pending?"审阅草稿":"管理记忆",()=>{tab=row.Pending?2:0;Draw();}));
        }
        Label("原文核对只检查来源是否仍可读取。结论和原文是否一致，需要你判断。");
    }
}

internal static class IdeaOutline
{
    internal sealed record Line(string Title,string Text,string? Reason,string[] Sources,bool Pending);
    internal static Line[] Build(Workspace work,Direction d,string project)
    {
        if(!d.Projects.Contains(project))return [];
        var notes=work.Notes.Where(n=>n.Project==project&&n.DirectionId==d.Id&&!n.Revoked).ToList();
        var proposals=work.Pending.Where(p=>p.Project==project&&p.DirectionId==d.Id&&p.Revision==d.Revision).ToList();
        static int Section(string k)=>k switch{"下一步"=>2,"未决" or "冲突" or "待核实"=>1,_=>0};
        string[] titles=["当前判断","还缺什么","下一步怎么验证"];
        var lines=new System.Collections.Generic.List<Line>();
        for(int i=0;i<3;i++)
        {
            var p=proposals.LastOrDefault(x=>Section(x.Kind)==i);
            var n=notes.LastOrDefault(x=>Section(x.Kind)==i&&!notes.Any(other=>other.Replaces==x.Id));
            if(p!=null)lines.Add(new(titles[i],p.Text,p.Reason,p.Sources,true));
            else if(n!=null)lines.Add(new(titles[i],n.Text,n.Reason,n.Sources,false));
            else if(i==2 && d.Items.FirstOrDefault(x=>x.Project==project&&x.State=="可以继续") is {} task)
                lines.Add(new(titles[i],task.Text,"来自方向档案",[],false));
        }
        return lines.ToArray();
    }
}
