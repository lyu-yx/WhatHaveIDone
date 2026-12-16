using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace WhatHaveIDone;

internal partial class DirectionWindow : Window
{
    private readonly Workspace work;
    private readonly Action commit;
    private readonly AppSettings settings;
    private readonly string[] enabled;
    private readonly CancellationTokenSource stop=new();
    private CancellationTokenSource? filling;
    private Transcript[] data=[];
    private int tab=6;
    private bool busy;
    private string query="";
    private int page;
    private string agent="";
    private int days;
    private Direction? D=>Directions.SelectedItem as Direction;
    private string Project=>(Projects.SelectedItem as ComboBoxItem)?.Tag as string??"";
    private IEnumerable<Hit> Hits=>MemorySearch.Find(data,Project,"");

    internal DirectionWindow(Workspace w,AppSettings config,string[] sources,Action save)
    {
        work=w;commit=save;settings=config;enabled=sources;
        InitializeComponent();
        Closed+=(_,_)=>stop.Cancel();
        LoadProjects();
    }

    public void Select(Direction d)
    {
        var target=Projects.Items.OfType<ComboBoxItem>().FirstOrDefault(x=>d.Projects.Contains((string)x.Tag));
        if(target!=null){Projects.SelectedItem=target;Directions.SelectedItem=d;}
    }
    private void LoadProjects()
    {
        cachedCards=null;
        data=ProjectResolver.Resolve(work,EvidenceIndex.Snapshot(enabled));
        string old=Project;
        Projects.Items.Clear();
        foreach(var group in data.GroupBy(t=>t.Project).OrderByDescending(g=>g.Max(t=>t.Rows.LastOrDefault()?.Time)))
        {
            var item=new ComboBoxItem{Content=$"{group.First().Title} · {group.Key[..Math.Min(7,group.Key.Length)]} · {group.Count()} 会话",Tag=group.Key,
                ToolTip=group.First().File};
            Projects.Items.Add(item);
            if(group.Key==old)item.IsSelected=true;
        }
        foreach(var id in work.Directions.SelectMany(d=>d.Projects).Distinct().Where(id=>!data.Any(t=>t.Project==id)))
            Projects.Items.Add(new ComboBoxItem{Content=$"已保存 · {id[..Math.Min(7,id.Length)]}",Tag=id});
        if(Projects.SelectedIndex<0)Projects.SelectedIndex=0;
        Status.Text=$"本地索引 · {data.Length} 份记录 · {data.Sum(t=>t.Rows.Length)} 条消息。未载入的历史可手动回填。";
        RefreshDirections();
    }
    private void ProjectChanged(object s,SelectionChangedEventArgs e){query="";agent="";page=0;corePage=0;RefreshDirections();}
    private void RefreshDirections()
    {
        Directions.ItemsSource=work.Directions.Where(d=>d.Projects.Contains(Project)).ToArray();
        Directions.SelectedIndex=0;Draw();
    }
    private void DirectionChanged(object s,SelectionChangedEventArgs e)=>Draw();
    private void Navigate(object s,RoutedEventArgs e){tab=int.Parse((string)((Button)s).Tag);Draw();}
    private void Create(object s,RoutedEventArgs e)
    {
        if(Project==""){Status.Text="请先选择项目，或回填历史。";return;}
        tab=0;
        var d=new Direction{Name="新方向",Projects=[Project]};
        work.Directions.Add(d);commit();RefreshDirections();Directions.SelectedItem=d;
    }
    private async void Backfill(object s,RoutedEventArgs e)
    {
        if(filling!=null){filling.Cancel();return;}
        if(MessageBox.Show(this,"将读取已启用来源的历史，在 MemoryV5/evidence 保存本地脱敏消息索引和来源路径。不会请求 Gemini。是否继续？",
            "回填历史",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
        filling=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        Fill.Content="取消回填";
        Status.Text="正在本地读取历史，不调用模型…";
        try{await Task.Run(()=>SessionReader.Backfill(enabled,filling.Token));if(!stop.IsCancellationRequested)
            {
                if(document!=null&&CoreMemory.Refresh(document,EvidenceIndex.Snapshot(enabled)))commit();
                LoadProjects();
            }}
        catch(OperationCanceledException){Status.Text="回填已取消"; }
        catch(Exception ex){Status.Text=ex.GetType().Name;}
        finally{filling.Dispose();filling=null;Fill.Content="回填本地历史";}
    }
    private void Label(string text,bool heading=false)=>Body.Children.Add(new TextBlock {
        Text=text,TextWrapping=TextWrapping.Wrap,FontSize=heading?16:13,
        Foreground=(Brush)FindResource(heading?"AccentBrush":"TextPrimaryBrush"),
        FontWeight=heading?FontWeights.SemiBold:FontWeights.Normal,Margin=new Thickness(0,heading?11:4,0,7)});
    private TextBox Edit(string value,int height=0)
    {
        var t=new TextBox{Text=value,AcceptsReturn=height>0,TextWrapping=TextWrapping.Wrap,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        if(height>0)t.Height=height;
        Body.Children.Add(t);return t;
    }
    private void Actions(params (string label,Action act)[] actions)
    {
        var row=new WrapPanel{Margin=new Thickness(0,3,0,6)};
        foreach(var (label,act) in actions)
        {
            var b=new Button{Content=label};
            b.Click+=(_,_)=>{try{act();}catch(Exception ex){Status.Text=ex.Message;}};
            row.Children.Add(b);
        }
        Body.Children.Add(row);
    }
    private void Save(string text){cachedCards=null;commit();Status.Text=text;Draw();}
    private void Draw()
    {
        Body.Children.Clear();Scroll.ScrollToTop();
        ScopePanel.Visibility=tab==7&&!coreProject?Visibility.Collapsed:Visibility.Visible;
        foreach(var child in Navigation.Children.OfType<Button>())
            child.Style=(Style)FindResource((string)child.Tag==tab.ToString()?"PrimaryPillButtonStyle":"SubtlePillButtonStyle");
        if(tab==7){CoreView();return;}
        if(tab==4){Settings();return;}
        if(tab==5){Links();return;}
        if(tab==1){Search();return;}
        if(D is not {} d){Label("先选一件想理清的事",true);Label("回看已有结论，点「用于梳理」带入问题与材料。也可在上方新建方向。");
            Actions(("查看核心记忆",()=>{tab=7;coreProject=false;allInstructions=false;showRetired=false;Draw();}));return;}
        if(tab==6){Ideas(d);return;}
        if(tab==2){Dreams(d);return;}
        if(tab==3){Export(d);return;}
        Label("方向名称",true);var name=Edit(d.Name);
        Label("目标或研究假设");var goal=Edit(d.Goal,60);
        Label("验收条件或下一项验证");var test=Edit(d.Acceptance,55);
        Actions(("保存档案",()=>{
            if(string.IsNullOrWhiteSpace(name.Text))return;
            d.Name=DisclosureFilter.Clean(name.Text.Trim());d.Goal=DisclosureFilter.Clean(goal.Text.Trim());d.Acceptance=DisclosureFilter.Clean(test.Text.Trim());d.Revision++;
            Directions.Items.Refresh();Save("方向已保存");
        }),(d.Paused?"恢复":"暂停",()=>{d.Paused=!d.Paused;Save("状态已更新");}));
        if(DirectionEngine.Review(d,Hits,DateTimeOffset.Now))
        {
            Label("最近有相关活动，但七天没有记录实质推进。是否继续原路线？");
            Actions(("继续，七天后复查",()=>{d.Snooze=DateTimeOffset.Now.AddDays(7);Save("已延后");}));
        }
        Label("行动与待决策事项",true);
        Label("事项内容、截止日期（可空）、解除阻塞数");
        var item=Edit("");Label("截止日期（YYYY-MM-DD，可空）");var due=Edit("");due.ToolTip="可选截止日，例如 2026-12-31";
        Label("可解除的阻塞数");var blocks=Edit("0");blocks.ToolTip="可解除的阻塞数";
        void Add(string state)
        {
            if(string.IsNullOrWhiteSpace(item.Text))return;
            DateTime? date=string.IsNullOrWhiteSpace(due.Text)?null:DateTime.Parse(due.Text);
            d.Items.Add(new(){Text=item.Text.Trim(),State=state,Project=Project,Due=date,Unblocks=Math.Max(0,int.Parse(blocks.Text))});
            Save("已记录行动");
        }
        Actions(("＋ 可以继续",()=>Add("可以继续")),("＋ 等我决定",()=>Add("等我决定")),("＋ 需要核实",()=>Add("需要核实")));
        foreach(var i in d.Items.Where(i=>i.Project==Project).OrderBy(i=>i.State=="已完成"))
        {
            Label($"{i.State} · {i.Text}   {i.Due:yyyy-MM-dd}");
            Actions((i.State=="已完成"?"重新打开":"完成",()=>{i.State=i.State=="已完成"?"可以继续":"已完成";d.Progress=DateTimeOffset.Now;Save("已更新");}),
              (i.Pinned?"取消置顶":"置顶",()=>{i.Pinned=!i.Pinned;Save("已更新");}),
              ("延后一天",()=>{i.Snooze=DateTimeOffset.Now.AddDays(1);Save("已延后");}),
              ("放弃",()=>{i.State="已放弃";Save("已放弃");}));
        }
        Label("已采纳的记忆",true);
        foreach(var n in work.Notes.Where(n=>n.DirectionId==d.Id && n.Project==Project && !n.Revoked).Reverse())
        {
            bool old=work.Notes.Any(k=>k.Replaces==n.Id&&!k.Revoked);
            Label($"{(old?"历史 · ":"")}{n.Kind}  {n.Created:MM-dd}  {n.Text}");
            Actions(("查看依据",()=>Sources(n.Sources)),(n.Locked?"解锁":"锁定",()=>{
                work.Notes[work.Notes.IndexOf(n)]=n with {Locked=!n.Locked};d.Revision++;Save("锁定状态已更新");}),
                ("排除来源",()=>{
                    if(MessageBox.Show(this,"移除方向记忆及共用该依据的笔记和待审建议，并停止在方向检索中显示相应消息。原始会话、普通摘要、旧备份和已导出文件不受影响。","确认排除",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
                    work.Forget(n);commit();EvidenceIndex.ScopeExclusions(work.Forgotten);EvidenceIndex.ClearShards();LoadProjects();
                }),
                ("撤销采纳",()=>{if(ChangeValidator.Undo(work,n))Save("已撤销");else Status.Text="请先解锁或撤销后续修订";}));
        }
    }
    private void Sources(string[] ids)
    {
        Body.Children.Clear();Scroll.ScrollToTop();Actions(("返回",Draw));
        foreach(var id in ids)
        {
            var h=Hits.FirstOrDefault(x=>x.Entry.Id==id);
            Label(h!=null&&h.Verified()?$"{h.Source.Agent} · {h.Entry.Time:g} · {h.Entry.Role}\n{h.Entry.Text}":"来源不可用或已变化");
        }
    }
    private void Search()
    {
        Label("本项目历史消息",true);
        var box=Edit(query);
        void Find(){query=box.Text.Trim();page=0;Draw();}
        box.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter)Find();};
        var filters=new WrapPanel();
        foreach(string source in data.Where(x=>x.Project==Project).Select(x=>x.Agent).Distinct().Prepend(""))
        {
            var b=new Button{Content=(source==agent?"✓ ":"")+(source==""?"全部来源":source)};
            b.Click+=(_,_)=>{agent=source;Find();};filters.Children.Add(b);
        }
        Body.Children.Add(filters);
        Actions(("全部时间",()=>{days=0;Find();}),("近 7 天",()=>{days=7;Find();}),("近 30 天",()=>{days=30;Find();}));
        var found=MemorySearch.Find(data,Project,query,agent,days==0?null:DateTimeOffset.Now.AddDays(-days)).Skip(page*20).Take(21).ToArray();
        Actions(("检索",Find),("上一页",()=>{if(page>0)page--;Draw();}),("下一页",()=>{if(found.Length>20)page++;Draw();}));
        Label($"第 {page+1} 页 · 选中方向：{D?.Name??"未选择"}");
        foreach(var h in found.Take(20))
        {
            var entry=h.Entry;
            Label($"{h.Source.Agent} · {entry.Time:g} · {entry.Role}",true);
            int offset=Math.Max(0,entry.Text.IndexOf(query,StringComparison.OrdinalIgnoreCase)-48);
            Label(h.Verified()?entry.Text.Substring(offset,Math.Min(240,entry.Text.Length-offset)):"来源已变化，请重新扫描");
            Actions(("核对全文",()=>Sources([entry.Id])),(D?.Materials.Contains(entry.Id)==true?"移出素材":"加入素材",()=>{
                if(D is not {} selected){Status.Text="请先选择一个方向";return;}
                if(!selected.Materials.Remove(entry.Id))selected.Materials.Add(entry.Id);
                selected.Revision++;
                Save($"已选 {selected.Materials.Count} 条素材，旧提案需重新核实");
            }),("记为依据",()=>{
                if(D is not {} d ||!h.Verified()){Status.Text="请选中方向并确认来源可用";return;}
                var note=Edit(entry.Text[..Math.Min(entry.Text.Length,800)],100);
                Actions(("保存已确认笔记",()=>{
                    var p=new Proposal(h.Source.Project,d.Id,d.Revision,"人工笔记",note.Text,[entry.Id],"人工选取");
                    ChangeValidator.Apply(work,p,[h]);Save("已记入方向档案");}),("取消",Draw));
                Scroll.ScrollToEnd();
            }));
        }
    }
    private void Export(Direction d)
    {
        Label("交接预览 · 仅当前项目和方向",true);
        Label("可直接修改下方内容。确认无敏感信息后再复制或保存。");
        var scope=Hits.ToLookup(x=>x.Entry.Id);
        var box=Edit(ContextBuilder.Build(work,d,Project,n=>n.Sources.All(id=>scope[id].Any(h=>h.Verified()))),280);
        var info=new TextBlock();Body.Children.Add(info);
        void Count()=>info.Text=$"约 {Math.Ceiling(box.Text.Length/2.0)} Tokens（估算）"+(box.Text.Length>1600?" · 建议精简":"");
        box.TextChanged+=(_,_)=>Count();Count();
        string Text(){var t=DisclosureFilter.Clean(box.Text);if(t!=box.Text){box.Text=t;throw new InvalidOperationException("已重新脱敏，请复核后再试");}return t;}
        Actions(("复制交接单",()=>{Clipboard.SetText(Text());Status.Text="已复制";}),("另存 Markdown",()=>{
            var dialog=new SaveFileDialog{Filter="Markdown|*.md",FileName="PROJECT_MEMORY.md"};
            if(dialog.ShowDialog(this)==true)File.WriteAllText(dialog.FileName,Text());
        }));
    }
    private void Dreams(Direction d)
    {
        Label("Dreaming · 整理与审阅",true);
        Label(d.Materials.Count>0?$"仅整理已选择的 {d.Materials.Count} 条素材中的新内容。":
            work.Directions.Count(x=>x.Projects.Contains(Project))>1?"同一项目有多个方向。请在「查找证据」中给本方向添加素材。":
            "本方向未指定素材，将选取当前项目的新片段。也可以在「查找证据」里指定素材。");
        Label("把本方向的资料交给 Gemini，生成当前判断、缺口和下一步。先预览，确认后消耗额度。草稿可直接读，采纳后才进入交接单。");
        Actions(("预览本轮请求",()=>{
            var draft=DreamEngine.Prepare(work,d,Project,Hits);
            if(draft==null){Status.Text="暂无可验证的新片段，或目标与笔记过长";return;}
            Body.Children.Clear();Label($"本轮 {draft.Hits.Length} 条 · {draft.Prompt.Length} 字符 · 单次请求 · 最多 2,000 输出 Token",true);
            Edit(draft.Prompt,280).IsReadOnly=true;
            Actions(("确认发送",()=>Run(draft)),("取消",Draw));
        }));
        Label("等待审阅",true);
        Label("核对原文是否支持判断。引用存在不代表判断正确。");
        foreach(var p in work.Pending.Where(x=>x.DirectionId==d.Id&&x.Project==Project).ToArray())
        {
            if(p.Revision!=d.Revision)
            {
                Label("已过期 · "+p.Text);
                Actions(("退回重新整理",()=>{
                    work.Pending.Remove(p);
                    foreach(var id in p.Sources)work.Reviewed.Remove(d.Id+id);
                    Save("已退回，再次预览时会优先核对当前范围");
                }));
                continue;
            }
            if(p.Replaces!=null)Label("旧记录 · "+work.Notes.FirstOrDefault(n=>n.Id==p.Replaces)?.Text);
            Label($"{p.Kind} · {p.Text}\n理由 · {p.Reason}");
            foreach(var h in Hits.Where(h=>p.Sources.Contains(h.Entry.Id)))
                Label(h.Verified()?$"原文 · {h.Entry.Text[..Math.Min(135,h.Entry.Text.Length)]}":"原文已变化");
            Actions(("查看依据",()=>Sources(p.Sources)),("采纳",()=>{
                ChangeValidator.Apply(work,p,Hits);Save("已采纳，方向档案中可以撤销");}),
                ("拒绝",()=>{work.Pending.Remove(p);work.Dismissed.Add(p.Key);Save("已拒绝");}));
        }
    }
    private async void Run(DreamEngine.Draft draft)
    {
        if(busy)return;
        busy=true;Status.Text="正在整理…";
        try
        {
            var result=await GeminiClient.DreamAsync(draft.Prompt,false,stop.Token);
            if(!stop.IsCancellationRequested)
            {
                int count=DreamEngine.Stage(work,draft,result);
                if(D?.Id==draft.DirectionId && Project==draft.Project && count>0)tab=6;
                Save($"新增 {count} 条待审思路，尚未采纳");
            }
        }
        catch(Exception e){Status.Text=GeminiClient.RedactSecrets(e.Message);}
        finally{busy=false;}
    }
    private void Links()
    {
        if(D is {} current)
        {
            Label("合并方向 · 保留当前方向的目标与验收条件",true);
            if(work.Merges.Any(x=>x.Target==current.Id))
                Actions(("撤销方向合并",()=>{work.Split(current);commit();RefreshDirections();}));
            else foreach(var candidate in work.Directions.Where(x=>x.Id!=current.Id&&x.Projects.Contains(Project)))
            {
                Label(candidate.Name+" · "+candidate.Goal);
                Actions(("合并到当前方向",()=>{
                    if(MessageBox.Show(this,"迁入该方向的工作项和记忆？可从此页撤销。","确认合并",MessageBoxButton.OKCancel)==MessageBoxResult.OK)
                    {work.Join(candidate,current);commit();RefreshDirections();Directions.SelectedItem=current;}
                }));
            }
        }
        Label("将不同工具的记录归入本项目",true);
        if(Project==""){Label("暂无项目");return;}
        Label("仅可绑定没有独立方向的来源。绑定后，该来源可以用于当前项目的整理与交接。");
        foreach(var group in EvidenceIndex.Snapshot(enabled).GroupBy(t=>t.Project))
        {
            string id=group.Key;
            bool linked=work.ProjectAliases.GetValueOrDefault(id)==Project;
            if(!linked && (id==Project||work.ProjectAliases.ContainsKey(id)||work.Directions.Any(d=>d.Projects.Contains(id))))continue;
            Label($"{group.First().Title} · {group.First().Agent} · {id[..Math.Min(7,id.Length)]} · {group.Count()} 会话");
            Label(group.First().File);
            Actions((linked?"解除绑定":"绑定此来源",()=>{
                if(MessageBox.Show(this,"确认更改项目范围？请先核对路径。解除后已采纳笔记仍保留，但对应来源将不可复核。","项目范围",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
                if(linked)work.ProjectAliases.Remove(id);
                else ProjectResolver.Link(work,id,Project);
                commit();LoadProjects();
            }));
        }
    }
    private void Settings()
    {
        Label("记忆费用 · 美元",true);
        Label(MemoryBudget.Label(true));
        Label("每月 5–10 美元，后台最多用 75%，按剩余天数分配。手动同步可用全部剩余额度。");
        var monthly=Edit(settings.MemoryMonthlyUsd.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Actions(("保存月预算",()=>{
            if(!decimal.TryParse(monthly.Text,System.Globalization.NumberStyles.AllowDecimalPoint,System.Globalization.CultureInfo.InvariantCulture,out decimal amount)
                ||amount<5 || amount>10){Status.Text="请填写 5 到 10 之间的美元金额";return;}
            settings.MemoryMonthlyUsd=decimal.Round(amount,2);Save("月预算已更新");
        }));
        Label("后台整理",true);
        Label("需同时打开普通自动同步。电脑空闲 15 分钟、同一项目有至少 5 条新证据后运行。每天至多一轮，只产生建议。");
        Label("后台每日估算预算（保守按输入字符数加最大输出 Token 计，0 时不启用自动整理）");
        var quota=Edit(settings.BackgroundEstimatedTokenBudget.ToString());
        Actions((settings.EnableAutoDream?"关闭自动整理":"启用自动整理",()=>{
            if(!settings.EnableAutoDream){if(!int.TryParse(quota.Text,out int n)||n<=0){Status.Text="请设置正整数预算";return;}settings.BackgroundEstimatedTokenBudget=n;}
            settings.EnableAutoDream=!settings.EnableAutoDream;Save("设置已保存");
        }));
        Actions(("清除磁盘历史索引",()=>{EvidenceIndex.ClearShards();Status.Text="已清除磁盘索引，当前运行内存暂存至退出";}));
        Label("最近记录",true);
        Label($"本轮已选 {work.LastSelection.Count} 条 · 已采纳依据 {work.Committed.Count} 条 · 已排除 {work.Forgotten.Count} 条");
        foreach(var line in work.Audit.TakeLast(30).Reverse())Label(line);
    }
}
