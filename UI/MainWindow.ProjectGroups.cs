using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.IO;

namespace WhatHaveIDone;

public partial class MainWindow
{
    private bool _showBareProjects, _showOlderProjects;
    private readonly HashSet<string> _allRows=[];

    private static Border ProjectIcon(string domain)
    {
        var (shape,color,bg)=domain switch
        {
            "量化与金融"=>("M2,2 V18 H19 M5,13 10,7 13,10 19,3 M14,3 H19 V8","CatEngFg","CatEngBg"),
            "开发与工具"=>("M1,2 H19 V15 H1 Z M14,2 V15 M7,18 H13 M10,15 V18","CatExploreFg","CatExploreBg"),
            "生活与事务"=>("M2,6 H18 V18 H2 Z M7,6 V3 H13 V6 M2,11 H18 M10,10 V13","CatWorkFg","CatWorkBg"),
            _=>("M4,2 H17 V18 H5 Q2,18 2,15 V4 Q2,12 5,12 H17 M6,6 H13 M6,9 H11","Accent","AccentSoft")
        };
        return new Border { Background=Ink(bg), CornerRadius=new CornerRadius(9),Width=32,Height=32,Child=Glyph(shape,color,17),
            Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center };
    }

    private void ChangeGrouping(Workspace original,Action<Workspace> edit,string selection,string status)
    {
        if(_store.ReadOnly || original!=_memory.Work || _store.HasExternalChange())
        {
            FooterStatusText.Text="记忆已更新，请重新打开菜单";
            return;
        }
        var next=MemoryStore.Clone(_memory);
        edit(next.Work);
        if(!_store.Save(next)){ShowStorageNotice(_store.Warning??"未保存项目变更");return;}
        _memory=next;
        _selectedScene=selection;
        FooterStatusText.Text=status;
        _statusUntil=DateTimeOffset.Now.AddSeconds(10);
        RenderCurrentTab(false);
    }

    private ContextMenu GroupMenu(ProjectView view,ProjectView[] choices)
    {
        var group=view.Group;
        var id=group.Main.Id;
        var original=_memory.Work;
        var menu=new ContextMenu();
        MenuItem ActionItem(string text,Action action)
        {
            var item=new MenuItem{Header=text.Replace("_","__")};
            item.Click+=(_,_)=>action();
            return item;
        }
        var targets=new MenuItem {Header="合并到其他项目"};
        foreach(var other in choices.Where(x=>x!=view))
        {
            var dest=other.Project.Id;
            var item=ActionItem(other.Group.Name,()=>ChangeGrouping(original,
                w=>ProjectGroups.Merge(w,id,dest),dest,"已合并 · 右键可拆分"));
            item.ToolTip=other.Project.NativeRoot??other.Project.WorkspaceRoots.FirstOrDefault()??other.Group.Name;
            targets.Items.Add(item);
        }
        if(targets.Items.Count>0)menu.Items.Add(targets);
        if(group.Members.Length>1)
        {
            var split=new MenuItem{Header="拆分项目"};
            foreach(var part in group.Members.Where(x=>x.Id!=id))
                split.Items.Add(ActionItem(part.Name,()=>ChangeGrouping(original,
                    w=>ProjectGroups.Split(w,id,part.Id),part.Id,"已拆出 · 后续扫描将保持独立")));
            menu.Items.Add(split);
        }
        var category=new MenuItem{Header="纠正分类"};
        foreach(var name in ProjectGroups.Domains)
        {
            var item=ActionItem(name,()=>ChangeGrouping(original,w=>w.ProjectDomains[id]=name,id,"已更新分类"));
            item.IsChecked=group.Domain==name;
            category.Items.Add(item);
        }
        category.Items.Add(ActionItem("恢复自动分类",()=>ChangeGrouping(original,w=>w.ProjectDomains.Remove(id),id,"已恢复自动分类")));
        menu.Items.Add(category);
        return menu;
    }

    private void RenderProjects(ProjectView[] projects,bool wide)
    {
        if(projects.Length==0)
        {
            ContentHost.Children.Add(MakeGlassCard("还没有项目知识","识别出项目和相关偏好后，会自动显示在这里。",false));
            return;
        }
        bool dragging = _drag != null;
        var older=projects.Count(x=>x.HasContent && x.Older);
        var active=projects.Where(x=>dragging || x.HasContent && (!x.Older || _showOlderProjects)).ToArray();
        if (dragging)
        {
            var title = ReadText("拖到目标项目，松开移入",14,"TextPrimary",true);
            title.Margin = new Thickness(4,0,0,8);
            ContentHost.Children.Add(title);
        }
        var bare=projects.Where(x=>!x.HasContent).OrderByDescending(x=>x.Group.Latest).ToArray();
        if(!dragging && (_selectedScene==null || (wide||_selectedScene.Length>0)&&active.All(x=>x.Project.Id!=_selectedScene)))
            _selectedScene=active.FirstOrDefault()?.Project.Id;
        var rail=new StackPanel();
        var details=new StackPanel();
        if(wide&&active.Length>0)
        {
            var grid=new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(36,GridUnitType.Star)});
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(64,GridUnitType.Star)});
            rail.Margin=new Thickness(0,0,14,0);
            Grid.SetColumn(details,1);
            grid.Children.Add(rail);
            grid.Children.Add(details);
            ContentHost.Children.Add(grid);
        }
        else ContentHost.Children.Add(rail);
        foreach(var domain in active.GroupBy(p=>!dragging && p.Older ? "较早项目" : p.Group.Domain))
        {
            var headRow=new DockPanel {Margin=new Thickness(4,wide&&rail.Children.Count>0?14:3,4,7)};
            var domainCount=ReadText(domain.Count().ToString(),11.5,"TextSecondary",true);
            DockPanel.SetDock(domainCount,Dock.Right);
            headRow.Children.Add(domainCount);
            var heading=ReadText(domain.Key,12,"TextSecondary",true);
            headRow.Children.Add(heading);
            rail.Children.Add(headRow);
            foreach(var view in domain)
            {
                var group=view.Group;
                var d=group.Main;
                bool open=!dragging && d.Id==_selectedScene;
                var when=view.Latest.LocalDateTime.ToString(view.Latest.LocalDateTime.Date==DateTime.Today?"今天 HH:mm":"MM-dd HH:mm");
                var sources=string.Join("、",view.Facts.Select(f=>f.Source.Replace("Claude Code","Claude")).Distinct().Take(3));
                var first=view.Facts.FirstOrDefault();
                var headline=first==null?view.Notes.FirstOrDefault()?.Text ?? view.Reports.FirstOrDefault()?.Result ?? d.Goal ?? "项目进展":
                    _memory.Work.ChineseSummaries.GetValueOrDefault(DreamEngine.SummaryKey(first.Title,first.Text,first.Hash))?.Summary
                    ?? Plain(first.Text);
                var subtitle=group.Members.Length>1?$"{group.Members.Length} 个来源项目 · {when}":
                    open||wide?(sources.Length>0?sources+" · ":"")+when:ShortLine(headline,24);
                FrameworkElement Header(bool side)
                {
                    var head=new DockPanel();
                    head.Children.Add(ProjectIcon(domain.Key));
                    if(!wide)
                    {
                        var arrow=Glyph(open?"M1,7 L6,2 11,7":"M1,2 L6,7 11,2","TextSecondary",12);
                        arrow.Margin=new Thickness(8,0,0,0);
                        DockPanel.SetDock(arrow,Dock.Right);
                        head.Children.Add(arrow);
                    }
                    var count=Badge(ReadText(view.Count==0 ? (view.HasContent?"进展":"空") : $"{view.Count} 条",11.5,"Accent",true),true);
                    DockPanel.SetDock(count,Dock.Right);
                    head.Children.Add(count);
                    var text=new StackPanel();
                    var name=ReadText(group.Name,14,side&&open?"Accent":"TextPrimary",true);
                    name.TextTrimming=TextTrimming.CharacterEllipsis;
                    name.MaxHeight=name.LineHeight*2;
                    name.ToolTip=group.Name;
                    text.Children.Add(name);
                    var detail=ReadText(subtitle,11.7,"TextSecondary");
                    detail.TextWrapping=TextWrapping.NoWrap;
                    detail.TextTrimming=TextTrimming.CharacterEllipsis;
                    text.Children.Add(detail);
                    head.Children.Add(text);
                    if(wide&&!side)return new Border{Child=head,Padding=new Thickness(16,13,16,13)};
                    var button=ReadButton(head,()=>{
                        _selectedScene=open&&!wide?"":d.Id;
                        RenderCurrentTab(false);
                    },new Thickness(12,11,12,11));
                    System.Windows.Automation.AutomationProperties.SetName(button,group.Name);
                    if(side&&open)button.Background=Ink("AccentSoft");
                    if(side)button.ContextMenu=GroupMenu(view,projects);
                    return button;
                }
                if (dragging)
                {
                    foreach (var member in group.Members.Where(m => !m.Dormant))
                    {
                        bool same = member.Id == _drag!.Owner;
                        bool multiple = member.WorkspaceRoots.Count > 1;
                        var title = new StackPanel();
                        title.Children.Add(ReadText(ShortLine(member.Name,38),13.5,"TextPrimary",true));
                        string hint = same ? "当前归属" : multiple ? "包含多个工作目录" :
                            member.WorkspaceRoots.FirstOrDefault() is string path ? Path.GetFileName(path) : domain.Key;
                        title.Children.Add(ReadText(ShortLine(hint,36),11.5,"TextMuted"));
                        var body = new DockPanel { Margin = new Thickness(12,9,12,9) };
                        body.Children.Add(ProjectIcon(domain.Key));
                        body.Children.Add(title);
                        var box = Sheet(body);
                        box.Margin = new Thickness(4,0,4,8);
                        if (same || multiple) box.Opacity = .5;
                        else _sites.Add(new DropSite(box,member.Id,member.Name));
                        rail.Children.Add(box);
                    }
                    continue;
                }
                if(wide)rail.Children.Add(Header(true));
                if(wide&&!open)continue;
                var content=new StackPanel();
                content.Children.Add(Header(false));
                if(open)content.Children.Add(ProjectDetail(view,wide));
                var card=Sheet(content,open);
                card.ContextMenu=GroupMenu(view,projects);
                (wide?details:rail).Children.Add(card);
                if (open && _revealMoved)
                {
                    _revealMoved = false;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        card.BringIntoView(new Rect(0,0,card.ActualWidth,Math.Min(140,card.ActualHeight)));
                        Motion.Reveal(card);
                    }));
                }
            }
        }
        if(!dragging && older>0)
        {
            rail.Children.Add(ReadButton(_showOlderProjects?"收起较早项目":$"查看 30 天未更新的项目 · {older}",()=>{
                _showOlderProjects=!_showOlderProjects;
                RenderCurrentTab(false);
            },new Thickness(11,7,11,7)));
        }
        if(dragging || bare.Length==0)return;
        var footer=ReadButton((_showBareProjects?"⌄  ":"›  ")+$"暂无偏好的项目 · {bare.Length}",()=>{
            _showBareProjects=!_showBareProjects;
            RenderCurrentTab(false);
        },new Thickness(11,7,11,7));
        footer.FontSize=12;
        footer.Foreground=Ink("MemoryMuted");
        footer.HorizontalContentAlignment=HorizontalAlignment.Left;
        var footerBox=new Border
        {
            Background=Ink("MemoryTag"), BorderBrush=Ink("MemoryLine"),
            BorderThickness=new Thickness(1), CornerRadius=new CornerRadius(10),
            Margin=new Thickness(0,4,0,6), Child=footer
        };
        rail.Children.Add(footerBox);
        if(_showBareProjects)
            foreach(var empty in bare)
            {
                var name=ReadText(empty.Group.Name,12.5,"TextSecondary");
                name.Margin=new Thickness(14,4,0,5);
                name.ContextMenu=GroupMenu(empty,projects);
                rail.Children.Add(name);
            }
    }

    private bool _revealMoved;
    private readonly HashSet<string> _expandedBriefs=[];

    private void AddProjectContext(StackPanel rows, ProjectView view)
    {
        var project = view.Project;
        var topic = _memory.Topics.FirstOrDefault(t => t.TopicId == project.LinkedTopicId);
        var text = new StackPanel();
        void Line(string label, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var line = ReadText(label + "  " + value,12.5,"TextSecondary");
            line.ToolTip = value;
            line.Margin = new Thickness(0,2,0,2);
            text.Children.Add(line);
        }
        var expanded=_expandedBriefs.Contains(project.Id);
        var sessions=ProjectScope.UniqueSessions(_memory.Work,project);
        var enabled=EnabledSources();
        var issue=Milestone.Outstanding(_memory.Work.Core.Where(r=>sessions.Contains(r.Session)
            && r.Sources.Length>0 && !_memory.Work.Curated.ContainsKey(r.Id) && !r.Sources.Any(_memory.Work.Forgotten.Contains)
            && enabled.Contains(r.Agent.Contains("Cage")?"Claude Code":r.Agent)));
        var latest=view.Reports.FirstOrDefault();
        var summary=topic?.ContextSummary;
        if(string.IsNullOrWhiteSpace(summary))summary=latest?.Result ?? project.Goal;
        if(!string.IsNullOrWhiteSpace(summary)) Line("",expanded?summary:Milestone.Brief(summary));
        if(issue!=null)
        {
            if(summary==issue.Basis || latest?.State=="待复验" && latest.Result==summary)text.Children.Clear();
            Line($"待复验 · {issue.At.LocalDateTime:MM-dd}",expanded?issue.Basis:Milestone.Brief(issue.Basis,75));
        }
        else if(!expanded)
        {
            var next=topic?.NextGoals.FirstOrDefault() ?? (latest?.State=="待核实" ? latest.Result : project.Acceptance);
            if(!string.IsNullOrWhiteSpace(next) && next!=summary) Line("下一步",Milestone.Brief(next,70));
        }
        AddReview(text,"project:"+project.Id,sessions,false);
        if(expanded)
        {
            Line("目标",project.Goal);
            Line("验收",project.Acceptance);
            if (topic != null)
            {
                Line("已完成", string.Join("\n", topic.DoneItems));
                Line("下一步", string.Join("\n", topic.NextGoals));
            }
            foreach (var report in view.Reports)
                Line($"{report.At.LocalDateTime:MM-dd} · {report.Agent} · {report.State}",report.Result);
        }
        if (text.Children.Count == 0 && topic?.DoneItems.Count>0)Line("已完成",topic.DoneItems[0]);
        if (text.Children.Count == 0) return;
        var heading = ReadText("项目简报",12,"Accent",true);
        var more=ReadButton(expanded?"收起详情":"查看详情与会话",()=>{
            if(!_expandedBriefs.Add(project.Id))_expandedBriefs.Remove(project.Id);
            RenderCurrentTab(false);
        },new Thickness(2,5,2,3));
        more.HorizontalAlignment=HorizontalAlignment.Left;
        more.Foreground=Ink("Accent");
        text.Children.Add(more);
        heading.Margin = new Thickness(0,0,0,4);
        text.Children.Insert(0,heading);
        rows.Children.Add(new Border { Background=Ink("SurfaceSubtle"), CornerRadius=new CornerRadius(9),
            Child=text, Padding=new Thickness(11,9,11,9), Margin=new Thickness(0,10,0,0) });
    }

    private UIElement ProjectDetail(ProjectView view,bool wide)
    {
        var rows=new StackPanel();
        var id=view.Project.Id;
        AddProjectContext(rows,view);
        var ordered=view.Facts.OrderBy(f=>f.Kind is "路径参考" or "项目状态" or "文件位置" or "当前版本" or "项目说明"?2:
            ProjectGroups.Portable(f)?0:1).ToArray();
        const int previewCount = 6;
        int shown=wide||_allRows.Contains(id)?view.Count:previewCount;
        foreach(var f in ordered.Take(shown))
        {
            var source=f.Source;
            if(f.Kind!="历史偏好" && !ProjectGroups.Portable(f) && (view.Group.Members.Length>1 || view.Project.WorkspaceRoots.Count>1))
            {
                var owner=view.Group.Members.First(d=>d.Id==f.DirectionId);
                var copy=Path.GetFileName(f.CopyRoot??owner.CurrentCopy??owner.NativeRoot??"");
                if(copy.Length>0)source=copy.Length>13?"…"+copy[^12..]:copy;
            }
            rows.Children.Add(RuleRow(new(RuleKind.Fact,f.OriginKey),f.DirectionId,f.Locked,f.Shared && f.Path==null,
                f.Title,f.Text,source,rows.Children.Count>0,f.Hash,f.EvidenceIds));
        }
        foreach(var n in view.Notes.Take(Math.Max(0,shown-ordered.Length)))
            rows.Children.Add(RuleRow(new(RuleKind.Note,n.Id),n.DirectionId,n.Locked,true,
                n.Kind,n.Text,"",rows.Children.Count>0,evidence:n.Sources));
        if(!wide&&view.Count>previewCount)
        {
            var more=ReadButton(_allRows.Contains(id)?"收起更多":$"查看其余 {view.Count-previewCount} 条",()=>{
                if(!_allRows.Add(id))_allRows.Remove(id);
                RenderCurrentTab(false);
            },new Thickness(3,8,3,5));
            more.Foreground=Ink("Accent");
            more.FontSize=12;
            rows.Children.Add(more);
        }
        var paths=view.Group.Members.Select(d=>d.CurrentCopy).Concat(ordered.Take(shown).Select(f=>f.Path))
            .OfType<string>().Where(p=>p.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if(paths.Count>0)
        {
            var info=new StackPanel();
            foreach(var path in paths)
            {
                var rowLine=new DockPanel {Margin=new Thickness(0,1.5,0,1.5)};
                var icon=Glyph("M1,3 H7 L9,5 H17 V14 H1 Z","MemoryMuted",12);
                icon.Margin=new Thickness(0,0,7,0);
                icon.VerticalAlignment=VerticalAlignment.Center;
                rowLine.Children.Add(icon);
                var tagLabel=ReadText(paths.Count>1?"副本":"位置",11.5,"TextSecondary",true);
                tagLabel.Margin=new Thickness(0,0,7,0);
                rowLine.Children.Add(tagLabel);
                var line=ReadText(path,11.8,"TextSecondary");
                line.ToolTip=path;
                line.TextTrimming=TextTrimming.CharacterEllipsis;
                line.MaxHeight=line.LineHeight*2;
                rowLine.Children.Add(line);
                info.Children.Add(rowLine);
            }
            rows.Children.Add(new Border{Child=info,Background=Ink("MemoryTag"),BorderBrush=Ink("MemoryLine"),
                BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8),
                Margin=new Thickness(0,11,0,2),Padding=new Thickness(10,6,10,6)});
        }
        return new Border{Child=rows,BorderBrush=Ink("MemoryLine"),BorderThickness=new Thickness(0,1,0,0),
            Margin=new Thickness(14,0,14,0),Padding=new Thickness(0,0,0,11)};
    }
}
