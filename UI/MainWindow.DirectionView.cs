using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WhatHaveIDone;

public partial class MainWindow
{
    private bool _dreamRunning;
    private DateTimeOffset _nextDreamCheck;
    private bool _personalPage;
    private bool _handoffPage;
    private string? _selectedScene;
    private readonly HashSet<string> _evidenceOpen = [];
    private readonly HashSet<string> _fullRules = [];

    private static Brush Ink(string key) => ThemeManager.GetBrush(key+"Brush");

    private TextBlock ReadText(string text,double size=13,string color="TextPrimary",bool strong=false) => new()
    {
        Text=text, TextWrapping=TextWrapping.Wrap, FontFamily=(FontFamily)FindResource("BodyFont"),
        Foreground=Ink(color=="TextSecondary"?"MemoryMuted":color), FontWeight=strong ? FontWeights.SemiBold : FontWeights.Normal,
        FontSize=size, LineHeight=Math.Ceiling(size*1.58), VerticalAlignment=VerticalAlignment.Center
    };

    private Button ReadButton(object content,Action click,Thickness padding)
    {
        var button=new Button { Style=(Style)FindResource("MemoryReadButton"), Content=content, Padding=padding };
        button.Click+=(_,_)=>click();
        return button;
    }

    private static Border Sheet(UIElement content,bool selected=false) => new()
    {
        Background=Ink("MemoryPaper"), BorderBrush=Ink(selected?"MemoryEdge":"MemoryLine"),
        BorderThickness=new Thickness(1), CornerRadius=new CornerRadius(12),
        Child=content, Margin=new Thickness(0,0,0,12)
    };

    private static string Plain(string text) => Regex.Replace(text.Replace("**","").Replace("# ","").Replace("\u0060",""),@"\s+"," ").Trim();
    private static string ShortLine(string text,int size)
    {
        var line=Plain(text);
        if(line.Length<=size)return line;
        var end=line.IndexOfAny(['。','；','！']);
        if(end>3&&end<size)return line[..(end+1)];
        return line[..(char.IsHighSurrogate(line[size-1])?size-1:size)]+"…";
    }

    private DateTime? _lastMcpRead;
    private TextBlock? _readLabel;

    internal void MarkMcpRead()
    {
        _lastMcpRead=DateTime.Now;
        if(_readLabel!=null)_readLabel.Text=ReadStatus();
    }

    private string ReadStatus() => _lastMcpRead is DateTime time
        ? $"MCP 最近读取 {time:HH:mm}" : "等待 MCP 读取";

    private static Border Badge(TextBlock label,bool active=false)
    {
        label.TextWrapping=TextWrapping.NoWrap;
        label.TextTrimming=TextTrimming.CharacterEllipsis;
        label.MaxWidth=92;
        return new Border {Background=Ink(active?"AccentSoft":"MemoryTag"),CornerRadius=new CornerRadius(6),
            Padding=new Thickness(7,1.5,7,1.5),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(7,0,0,0),Child=label};
    }

    private UIElement RuleRow(RuleRef rule, string owner, bool locked, bool allowGlobal,
        string title,string body,string source,bool divider,string? hash=null,string[]? evidence=null)
    {
        var panel=new StackPanel();
        var head=new DockPanel();
        var id=rule.Id;
        var grip = ReadText(locked ? "锁" : "⠿", 14, "TextMuted");
        grip.Margin = new Thickness(0,0,7,0);
        head.Children.Add(grip);
        var summary=_memory.Work.ChineseSummaries.GetValueOrDefault(DreamEngine.SummaryKey(title,body,hash));
        var display=summary?.Title??DreamEngine.LocalLabel(title,body);
        var label=ReadText(Plain(display),13.8,"TextPrimary",true);
        label.TextWrapping=TextWrapping.NoWrap;
        label.TextTrimming=TextTrimming.CharacterEllipsis;
        label.ToolTip=title;
        if(!string.IsNullOrWhiteSpace(source))
        {
            var tag=MakeAgentTag(source);
            tag.Margin=new Thickness(7,0,0,0);
            DockPanel.SetDock(tag,Dock.Right);
            head.Children.Add(tag);
        }
        head.Children.Add(label);
        panel.Children.Add(head);
        var plain=Regex.IsMatch(body,@"[\u4e00-\u9fff]") && body.Length<=500
            ? body.Trim() : summary?.Summary??DreamEngine.OfflineDescription(title,body)??Plain(body);
        var original=plain;
        plain=Milestone.Brief(Regex.Split(plain,@"(?:^|\n)(?:示例|参考示例|例子)")[0].Trim(),100);
        if(plain.Length==0)plain=Milestone.Brief(original);
        var content=ReadText(plain,13,"TextSecondary");
        content.Margin=new Thickness(0,3,0,0);
        content.TextTrimming=TextTrimming.CharacterEllipsis;
        content.MaxHeight=content.LineHeight*3;
        var more=ReadText("展开全文",11.5,"Accent");
        more.Visibility=Visibility.Collapsed;
        var row=new StackPanel();
        row.Children.Add(content);
        row.Children.Add(more);
        var toggle=ReadButton(row,()=>{
            if(!_fullRules.Add(id))_fullRules.Remove(id);
            RenderCurrentTab(false);
        },new Thickness(0));
        toggle.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        if(_fullRules.Contains(id))
        {
            label.TextWrapping=TextWrapping.Wrap;
            content.MaxHeight=double.PositiveInfinity;
            content.Text=display==title?body:title+"\n"+body;
            more.Text="收起";
            more.Visibility=Visibility.Visible;
        }
        else
        {
            void MeasurePreview()
            {
                if(content.ActualWidth<=0 || label.ActualWidth<=0)return;
                var test=ReadText(plain,13,"TextSecondary");
                test.Measure(new Size(content.ActualWidth,double.PositiveInfinity));
                var titleTest=ReadText(label.Text,13.8,"TextPrimary",true);
                titleTest.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                var overflow=summary!=null || original!=plain || plain!=Plain(body) || test.DesiredSize.Height>content.MaxHeight+.5 || titleTest.DesiredSize.Width>label.ActualWidth+1;
                more.Visibility=overflow?Visibility.Visible:Visibility.Collapsed;
                toggle.IsHitTestVisible=toggle.Focusable=overflow;
            }
            content.SizeChanged+=(_,_)=>MeasurePreview();
            label.SizeChanged+=(_,_)=>MeasurePreview();
        }
        panel.Children.Add(toggle);
        if (evidence is { Length: > 0 })
        {
            var ids = evidence.ToHashSet();
            var matches = _memory.Work.Core.Where(x => x.Sources.Any(ids.Contains)
                && !x.Sources.Any(_memory.Work.Forgotten.Contains))
                .OrderByDescending(x => x.When).DistinctBy(x => x.Session).ToArray();
            if (matches.Length > 0)
            {
                bool expanded = _evidenceOpen.Contains(id);
                var link = ReadButton((expanded ? "收起依据" : "查看依据") + $" · {matches.Length} 个会话", () =>
                {
                    if (!_evidenceOpen.Add(id)) _evidenceOpen.Remove(id);
                    RenderCurrentTab(false);
                }, new Thickness(3,4,3,4));
                link.Foreground = Ink("Accent");
                link.FontSize = 11.5;
                link.HorizontalAlignment = HorizontalAlignment.Left;
                panel.Children.Add(link);
                if (expanded)
                    foreach (var item in matches.Take(5))
                    {
                        var quote = ReadText($"{item.Agent}  ·  {item.When.LocalDateTime:MM-dd}    {DisclosureFilter.Clean(item.PreferenceExcerpt ?? item.Request)}",12,"TextSecondary");
                        quote.ToolTip=item.Session;
                        quote.Margin=new Thickness(8,3,0,4);
                        panel.Children.Add(quote);
                    }
            }
        }
        var versions=rule.Kind==RuleKind.Personal
            ? _memory.Work.Preferences.FirstOrDefault(x=>x.Id==id)?.Versions
            : _memory.Work.Facts.FirstOrDefault(x=>x.OriginKey==id)?.Versions;
        if(versions is {Length:>0})
        {
            var last=versions[^1];
            var originalWork=_memory.Work;
            var historyKey="revision:"+id;
            bool open=_evidenceOpen.Contains(historyKey);
            panel.Children.Add(ReadButton(open?"收起修订记录":$"修订记录 · {versions.Length}",()=>{
                if(!_evidenceOpen.Add(historyKey))_evidenceOpen.Remove(historyKey);
                RenderCurrentTab(false);
            },new Thickness(3,3,3,3)));
            if(open)
            {
                foreach(var prior in versions.Reverse())
                    panel.Children.Add(ReadText($"{prior.ReplacedAt.LocalDateTime:MM-dd HH:mm} 更新前  {prior.Text}",12,"TextSecondary"));
                if(!locked)panel.Children.Add(ReadButton("恢复上一版",()=>{
                    if(_store.ReadOnly || originalWork!=_memory.Work || _store.HasExternalChange())return;
                    var next=MemoryStore.Clone(_memory);
                    if(!RuleEvolution.Restore(next.Work,rule,last) || !_store.Save(next))
                    { FooterStatusText.Text="规则已变更或受保护，未恢复";return; }
                    _memory=next;
                    RenderCurrentTab(false);
                },new Thickness(5,3,5,3)));
            }
        }
        var shell = new Border {Child=panel,BorderBrush=Ink("MemoryLine"),BorderThickness=new Thickness(0,divider?1:0,0,0),
            Margin=new Thickness(0,divider?10:0,0,0),Padding=new Thickness(0,10,0,0)};
        MakeDraggable(shell,rule,owner,locked,allowGlobal,title);
        return shell;
    }

    private sealed record ProjectView(ProjectGroup Group, SceneFact[] Facts, Note[] Notes)
    {
        public Direction Project=>Group.Main;
        public int Count=>Facts.Length+Notes.Length;
        public WorkHandoff[] Reports { get; init; } = [];
        public bool HasContext { get; init; }
        public bool HasContent => Count>0 || HasContext || Reports.Length>0;
        public DateTimeOffset Latest => Reports.FirstOrDefault() is { } r && r.At>Group.Latest ? r.At : Group.Latest;
        public bool Older => Latest!=default && Latest<DateTimeOffset.Now.AddDays(-30);
    }

    private ProjectView[] ProjectRows(Workspace w)
    {
        var enabled = EnabledSources();
        var reports = WorkHandoff.Latest(w,w.Core.Where(r=>enabled.Contains(
            r.Agent.Contains("Cage") ? "Claude Code" : r.Agent))).ToDictionary(r=>r.SessionId,StringComparer.OrdinalIgnoreCase);
        return ProjectGroups.Build(w)
        .Select(g=>new ProjectView(g,
            w.Facts.Where(f=>g.Contains(f.DirectionId)).DistinctBy(f=>(f.Text,f.Path,
                Scope:f.CopyRoot??f.DirectionId)).ToArray(),
            w.Notes.Where(n=>g.Contains(n.DirectionId)&&!n.Revoked&&!n.Sources.Any(w.Forgotten.Contains)
                && !w.Notes.Any(o=>!o.Revoked&&o.Replaces==n.Id)).ToArray())
        {
            HasContext = !string.IsNullOrWhiteSpace(g.Main.Goal) || !string.IsNullOrWhiteSpace(g.Main.Acceptance)
                || _memory.Topics.Any(t=>t.TopicId==g.Main.LinkedTopicId && (!string.IsNullOrWhiteSpace(t.ContextSummary)
                    || t.DoneItems.Any() || t.NextGoals.Any())),
            Reports = g.Members.SelectMany(d=>d.Sessions).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(reports.ContainsKey).Select(id=>reports[id]).OrderByDescending(r=>r.At).Take(3).ToArray()
        })
        .OrderByDescending(p=>p.Latest).ToArray();
    }

    private void RenderCoreMemoryView()
    {
        var w=_memory.Work;
        var wide=(IsVisible&&ActualWidth>0?ActualWidth:Width)>=720;
        var personalRows=w.Preferences.Where(p=>p.Enabled&&p.State!=PreferenceState.Retired&&!string.IsNullOrWhiteSpace(p.Rule))
            .OrderByDescending(p=>p.Visible).ThenByDescending(p=>p.Locked).ThenByDescending(p=>p.UpdatedAt)
            .DistinctBy(p=>p.Rule.Trim()).ToArray();
        var projects=ProjectRows(w);
        var projectCount=projects.Count(p=>p.HasContent);
        var tabs=new StackPanel { Orientation=Orientation.Horizontal };
        foreach(bool personal in new[]{true,false})
        {
            var item=ReadButton(personal?$"个人偏好 · {personalRows.Length}":$"项目知识 · {projectCount}",()=>{
                if(!_handoffPage && _personalPage==personal)return;
                _handoffPage=false;
                _personalPage=personal;
                MainScroll.ScrollToTop();
                RenderCurrentTab();
            },new Thickness(9,7,9,7));
            if(!_handoffPage && personal==_personalPage)
            {
                item.Background=Ink("AccentSoft");
                item.BorderBrush=Ink("MemoryEdge");
                item.BorderThickness=new Thickness(1);
                item.Foreground=Ink("Accent");
                item.FontWeight=FontWeights.SemiBold;
            }
            tabs.Children.Add(item);
        }
        var handoff = ReadButton("任务接力", () =>
        {
            _handoffPage = true;
            MainScroll.ScrollToTop();
            RenderCurrentTab();
        }, new Thickness(9,7,9,7));
        if (_handoffPage)
        {
            handoff.Background = Ink("AccentSoft");
            handoff.Foreground = Ink("Accent");
            handoff.FontWeight = FontWeights.SemiBold;
        }
        tabs.Children.Add(handoff);
        ContentHost.Children.Add(new Border { Child=tabs,Background=Ink("SurfaceSubtle"), CornerRadius=new CornerRadius(11),
            Padding=new Thickness(3),HorizontalAlignment=HorizontalAlignment.Left, Margin=new Thickness(0,3,0,0) });
        if (_handoffPage)
        {
            RenderHandoffs();
            return;
        }
        var status=new StackPanel {Orientation=Orientation.Horizontal,Margin=new Thickness(3,10,0,12)};
        bool available=_personalPage?personalRows.Any(p=>p.Visible):projects.Any(p=>p.Facts.Any(f=>f.Shared)||p.Notes.Length>0);
        status.Children.Add(new Ellipse {Width=6,Height=6,Fill=Ink(available?"StatusOk":"StatusOff"),Margin=new Thickness(0,0,7,0)});
        status.Children.Add(ReadText(available?(_personalPage?"全局偏好已启用":"按项目自动匹配"):"暂无可用偏好",12,"TextSecondary"));
        status.Children.Add(ReadText("  ·",12,"TextSecondary"));
        _readLabel=ReadText(ReadStatus(),12,"TextSecondary");
        _readLabel.Margin=new Thickness(8,0,0,0);
        status.Children.Add(_readLabel);
        status.ToolTip = _personalPage
            ? $"个人偏好最近归纳：{(w.LastPreferenceDream==default?"暂无":w.LastPreferenceDream.LocalDateTime.ToString("MM-dd HH:mm"))}。增量归纳至少间隔 12 小时，需要两个独立项目的证据。"
            : $"模型归纳 {w.Facts.Count(f=>f.OriginKey.StartsWith("dream:"))} 条项目偏好。需要同一项目至少两个会话的依据。\n{_historyStatus ?? w.LastReviewSummary ?? "暂无整理结果"}";
        ContentHost.Children.Add(status);
        if(w.HistoryReceipt is {} receipt)ContentHost.Children.Add(ReviewBar(receipt));
        if (available)
        {
            var tip=ReadText("拖动整条规则到其他项目 · 拖到底部删除",11.5,"TextMuted");
            tip.Margin = new Thickness(3,-6,0,10);
            ContentHost.Children.Add(tip);
        }
        MemoryStamp.Text=_lastNativeScan==null?"":$"扫描于 {_lastNativeScan:HH:mm}";
        if(_personalPage)RenderPersonal(personalRows,wide);
        else RenderProjects(projects,wide);
    }

    private void RenderHandoffs()
    {
        MemoryStamp.Text = _lastLocalScan == null ? "" : $"扫描 {_lastLocalScan:HH:mm}";
        var work = _memory.Work;
        var tasks = TaskMap.Choices(_memory, _sessions);
        var enabled = EnabledSources();
        var reports = WorkHandoff.Latest(work, work.Core.Where(r => enabled.Contains(
            r.Agent.Contains("Cage") ? "Claude Code" : r.Agent))).ToDictionary(r => r.SessionId);
        string Stamp(DateTimeOffset time) => time == default ? "暂无" : time.LocalDateTime.ToString("MM-dd HH:mm");
        var freshness = ReadText($"主线整理  {Stamp(_memory.LastCloudUpdate)}    ·    偏好提炼  {Stamp(work.LastPreferenceDream)}", 11.5, "TextMuted");
        freshness.Margin = new Thickness(3, 10, 0, 10);
        ContentHost.Children.Add(freshness);
        int shown = 0;
        foreach (var task in tasks)
        {
            var items = task.Sessions.Select(id => reports.GetValueOrDefault(id)).OfType<WorkHandoff>()
                .OrderByDescending(x => x.At).Take(3).ToArray();
            if (items.Length == 0) continue;
            var body = new StackPanel { Margin = new Thickness(13,10,13,10) };
            body.Children.Add(ReadButton(ReadText(ShortLine(task.Title,42)+"  ›", 14, "Accent", true),
                () => OpenTaskMap(task.Id), new Thickness(0,4,0,4)));
            foreach (var item in items)
            {
                var header = new DockPanel { Margin = new Thickness(0,6,0,3) };
                header.Children.Add(MakeAgentTag(item.Agent));
                header.Children.Add(ReadText($"{item.State}   ·   {item.At.LocalDateTime:MM-dd HH:mm}", 11.5, "TextMuted"));
                body.Children.Add(header);
                var detail = ReadText(item.Result, 13);
                detail.ToolTip = item.Title + " · " + item.SessionId;
                body.Children.Add(detail);
            }
            ContentHost.Children.Add(Sheet(body));
            if (++shown == 12) break;
        }
        if (shown == 0) ContentHost.Children.Add(MakeGlassCard("暂无交接记录", "有明确结论的会话会出现在这里。进行中的指令可在任务导图查看。",false));
    }

    private void RenderPersonal(UserPreference[] preferences,bool wide)
    {
        var categories=preferences.GroupBy(p=>p.Category).OrderBy(g=>g.Key switch {"沟通偏好"=>0,"工作习惯"=>1,"编码风格"=>2,_=>3}).ToArray();
        if(categories.Length==0)
        {
            ContentHost.Children.Add(MakeGlassCard("还没有个人偏好","发现跨项目的习惯后，会自动显示在这里。",false));
            return;
        }
        var cols=new Grid();
        var columns=Enumerable.Range(0,wide?2:1).Select(i=>{
            cols.ColumnDefinitions.Add(new ColumnDefinition());
            var stack=new StackPanel {Margin=new Thickness(i==0?0:6,0,wide&&i==0?6:0,0)};
            Grid.SetColumn(stack,i);
            cols.Children.Add(stack);
            return stack;
        }).ToArray();
        for(int i=0;i<categories.Length;i++)
        {
            var group=categories[i];
            var panel=new StackPanel {Margin=new Thickness(15,13,15,13)};
            var header=new DockPanel {Margin=new Thickness(0,0,0,2)};
            var (fg,bg,path)=group.Key switch
            {
                "工具与算力"=>("CatEngFg","CatEngBg","M4,16 C0,15 0,9 4,8 C6,1 16,2 16,9 C21,9 21,16 16,16 Z"),
                "编码风格"=>("CatExploreFg","CatExploreBg","M6,4 L1,10 6,16 M14,4 L19,10 14,16 M12,1 L8,19"),
                "工作习惯"=>("CatWorkFg","CatWorkBg","M3,2 H17 V18 H3 Z M6,10 L9,13 14,7"),
                _=>("Accent","AccentSoft","M2,18 L3,13 14,2 18,6 7,17 Z M11,5 15,9")
            };
            var iconChip=new Border
            {
                Background=Ink(bg), CornerRadius=new CornerRadius(7),
                Width=26, Height=26, VerticalAlignment=VerticalAlignment.Center,
                Child=Glyph(path,fg,14)
            };
            header.Children.Add(iconChip);
            var cnt=group.Count();
            var countPill=Badge(ReadText(cnt.ToString(),11,"TextSecondary"));
            DockPanel.SetDock(countPill,Dock.Right);
            header.Children.Add(countPill);
            var name=ReadText(group.Key=="沟通偏好"?"沟通与写作":group.Key,13.2,fg,true);
            name.Margin=new Thickness(9,0,0,0);
            header.Children.Add(name);
            panel.Children.Add(header);
            bool first=true;
            foreach(var pref in group)
            {
                var source=string.IsNullOrWhiteSpace(pref.Source)?"本人":pref.Source;
                if(!pref.Visible)source="本机 · "+source;
                panel.Children.Add(RuleRow(new(RuleKind.Personal,pref.Id), RuleEditor.Personal,pref.Locked,false,
                    pref.Title,pref.Rule,source,!first,pref.OriginHash,pref.EvidenceIds));
                first=false;
            }
            columns[i%columns.Length].Children.Add(Sheet(panel));
        }
        ContentHost.Children.Add(cols);
    }

    private static Path Glyph(string data,string color,double size) => new()
    {
        Data=Geometry.Parse(data),Stroke=Ink(color),StrokeThickness=1.5,Stretch=Stretch.Uniform,
        StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
        Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center
    };

    // ==================== BACKGROUND DREAMING SCHEDULER ====================

    private async Task TryDreamAsync()
    {
        var now = DateTimeOffset.Now;
        var w = _memory.Work;
        if (_isUpdating || _isExiting || _isModalDialogOpen || _manualPending || _dreamRunning || _store.ReadOnly
            || !_settings.EnableAutoDream || now < _nextDreamCheck
            || !DreamScheduler.Eligible(_settings, w, now, DreamScheduler.Idle())
            || !GeminiClient.HasApiKeyConfigured())
            return;

        _nextDreamCheck = now.AddMinutes(10);
        var data = ProjectResolver.Resolve(w, EvidenceIndex.Snapshot(EnabledSources()));
        var drafts = from d in w.Directions
                     where !d.Paused && !d.Dormant && d.LinkedTopicId==null
                     from project in d.Projects
                     select DreamEngine.Prepare(w, d, project, MemorySearch.Find(data, project, ""));
        var draft = drafts.FirstOrDefault(x => x != null && x.Hits.Length >= 5);
        if (draft == null) return;

        w.LastDream = now;
        if (!SaveMemory()) return;
        _dreamRunning = true;
        try
        {
            var result = await GeminiClient.DreamAsync(draft.Prompt, true, _lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            if (_memory.Work != w) return;
            DreamEngine.Stage(w, draft, result);
            SaveMemory();
            if (TabCoreMemory.IsChecked == true) RenderCurrentTab(false);
        }
        catch (Exception e) { FooterStatusText.Text = "后台整理未完成 · " + GeminiClient.RedactSecrets(e.Message); }
        finally { _dreamRunning = false; }
    }
}
