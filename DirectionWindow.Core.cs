using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WhatHaveIDone;

internal partial class DirectionWindow
{
    private MemoryDocument? document;
    private string coreQuery="";
    private int corePage;
    private bool coreProject;
    private bool allInstructions;
    private bool showRetired;
    private const int PageSize=10;
    private List<MemoryCard>? cachedCards;
    internal void BindMemory(MemoryDocument m)=>document=m;
    internal void ShowCore(MemoryDocument m){document=m;tab=7;Draw();}
    private TextBlock Caption(string text,string key="TextMutedBrush",double size=12,bool strong=false)
        =>new(){Text=text,FontSize=size,Foreground=(Brush)FindResource(key),
            TextWrapping=TextWrapping.Wrap,FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,
            Margin=new Thickness(0,2,0,4)};
    private Button SmallButton(string text,Action act,bool active=false)
    {
        var button=new Button { Content=text, Style=(Style)FindResource(active?"PrimaryPillButtonStyle":"SubtlePillButtonStyle"),
            Margin=new Thickness(0,2,6,2),Padding=new Thickness(9,4,9,4) };
        button.Click+=(_,_)=>{try{act();}catch(Exception e){Status.Text=e.Message;}};
        return button;
    }

    private void CoreView()
    {
        var all=work.Core.Where(x=>enabled.Contains(x.Agent.Contains("Cage")?"Claude Code":x.Agent)
            && !x.Sources.Any(work.Forgotten.Contains)).ToArray();
        bool InScope(Instruction x)=>!coreProject||work.ProjectAliases.GetValueOrDefault(x.Project,x.Project)==Project;
        cachedCards??=PersonalMemory.Load(RequestBudget.Folder,work).Concat(CoreDigest.Build(work,all)).ToList();
        var header=new WrapPanel{Margin=new Thickness(0,0,0,7)};
        void Switch(int view){allInstructions=view==1;showRetired=view==2;corePage=0;Draw();}
        header.Children.Add(SmallButton("看结论",()=>Switch(0),!allInstructions&&!showRetired));
        header.Children.Add(SmallButton("指令记录",()=>Switch(1),allInstructions));
        header.Children.Add(SmallButton($"移出待办  {work.Retired.Count}",()=>Switch(2),showRetired));
        Body.Children.Add(header);
        if(showRetired)
        {
            Label("已移出的查找线索",true);
            if(work.Retired.Count==0)Label("暂无记录");
            foreach(var item in work.Retired.AsEnumerable().Reverse())
            {
                Label(item.Text,true);Label(item.Reason);
                if(document!=null&&document.Topics.Any(t=>t.TopicId==item.TopicId))
                    Actions(("恢复这条待办",()=>{CoreMemory.Restore(document,item);Save("已恢复");}));
            }
            return;
        }

        Body.Children.Add(Caption(allInstructions?"按时间回看请求与回复摘录。你可以从任意记录写一条记忆。":
            "从本地记录提取，普通同步时可补充归纳。修改只影响记忆，不改动原文。"));
        var search=new DockPanel{Margin=new Thickness(0,2,0,4)};
        var box=new TextBox{Text=coreQuery,VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(0,2,7,2)};
        void Find(){coreQuery=box.Text.Trim();corePage=0;Draw();}
        box.KeyDown+=(_,e)=>{if(e.Key==Key.Enter)Find();};
        var scope=SmallButton(coreProject?"查看全部项目":"仅看当前项目",()=>{coreProject=!coreProject;Find();},coreProject);
        DockPanel.SetDock(scope,Dock.Right);search.Children.Add(scope);
        var go=SmallButton("搜索",Find);
        DockPanel.SetDock(go,Dock.Right);search.Children.Add(go);
        var input=new Grid();input.Children.Add(box);
        var hint=Caption("搜索主题、结果或关键词…");
        hint.Margin=new Thickness(11,0,0,0);hint.VerticalAlignment=VerticalAlignment.Center;hint.IsHitTestVisible=false;
        hint.Visibility=box.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        box.TextChanged+=(_,_)=>hint.Visibility=box.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        input.Children.Add(hint);search.Children.Add(input);Body.Children.Add(search);
        var cards=allInstructions?Array.Empty<MemoryCard>():cachedCards.Where(c=>InScope(c.Row)&&CoreDigest.Matches(c,coreQuery)).ToArray();
        var rows=allInstructions?CoreMemory.SearchCore(all.Where(InScope),coreQuery,true):Array.Empty<Instruction>();
        int count=rows.Length+cards.Length;
        int pages=Math.Max(1,(count+PageSize-1)/PageSize);
        corePage=Math.Min(corePage,pages-1);
        Body.Children.Add(Caption($"{(coreProject?"当前项目":"全部已启用来源")}   ·   {count} 条{(allInstructions?"指令":"结论")}   ·   {corePage+1} / {pages} 页"));
        if(count==0)
        {
            Label(allInstructions?"未找到匹配记录。可回填本地历史。":"这里还没有匹配的明确结论。",true);
            if(!allInstructions)Actions(("在指令记录里找",()=>Switch(1)));
        }
        foreach(var card in cards.Skip(corePage*PageSize).Take(PageSize))ShowCard(card);
        foreach(var x in rows.Skip(corePage*PageSize).Take(PageSize))
        {
            Label($"{x.Intent} · {x.State}    {x.When.LocalDateTime:MM-dd HH:mm}   {x.Agent}",true);
            Label(x.Request);
            if(x.Outcome.Length>0)Label("回复摘录 · "+x.Outcome);
            Actions(("核对原消息",()=>EvidenceFor(x,null)),("写成记忆",()=>EditCard(x,work.Curated.GetValueOrDefault(x.Id))));
        }
        if(pages>1)Actions(("上一页",()=>{if(corePage>0)corePage--;Draw();}),("下一页",()=>{if(corePage+1<pages)corePage++;Draw();}));
    }
    private void ShowCard(MemoryCard card)
    {
        var x=card.Row;var summary=card.Content;
        var panel=new StackPanel();
        var top=new DockPanel();
        var meta=Caption($"{x.Agent}   ·   {x.When.LocalDateTime:MM-dd HH:mm}",size:11);
        DockPanel.SetDock(meta,Dock.Right);top.Children.Add(meta);
        top.Children.Add(Caption((summary.Origin is "同步归纳" or "我的记忆"?summary.Origin:"本地 · "+summary.Origin),"AccentBrush",11.5,true));
        panel.Children.Add(top);
        panel.Children.Add(Caption(summary.Title,"TextPrimaryBrush",16,true));
        panel.Children.Add(Caption(summary.Conclusion,"TextPrimaryBrush",14));
        if(summary.Basis.Length>0)panel.Children.Add(Caption(summary.Basis,"TextSecondaryBrush",12.5));
        var tools=new WrapPanel{Margin=new Thickness(0,5,0,0)};
        if(x.Agent!="本人")tools.Children.Add(SmallButton("查看依据",()=>EvidenceFor(x,card.Parent)));
        tools.Children.Add(SmallButton("修改",()=>EditCard(x,summary)));
        if(x.Agent!="本人")tools.Children.Add(SmallButton("用于梳理",()=>UseCard(card)));
        panel.Children.Add(tools);
        Body.Children.Add(new Border{Child=panel,CornerRadius=new CornerRadius(10),
            Background=(Brush)FindResource("DialogBgBrush"),BorderBrush=(Brush)FindResource("DividerBrush"),
            BorderThickness=new Thickness(1),Padding=new Thickness(15,10,15,11),Margin=new Thickness(0,5,0,6)});
    }
    private void EvidenceFor(Instruction x,Instruction? parent)
    {
        Body.Children.Clear();Scroll.ScrollToTop();Actions(("返回",Draw));
        Label("来源记录 · "+x.Agent,true);
        if(parent!=null)Label("原始目标 · "+parent.Request);
        Label("指令 · "+x.Request);
        if(x.Outcome.Length>0)Label("回复摘录 · "+x.Outcome);
        Label("核对本机消息",true);
        var source=data.FirstOrDefault(t=>t.Session==x.Session&&t.Rows.Any(r=>r.Id==x.Id));
        foreach(var id in x.Sources)
        {
            var row=source?.Rows.FirstOrDefault(r=>r.Id==id);
            Label(row!=null&&new Hit(source!,row).Verified()?row.Text:"来源已变化或未载入，当前仅有缓存摘录。");
        }
    }
    private void EditCard(Instruction x,Digest? content)
    {
        Body.Children.Clear();Scroll.ScrollToTop();
        Label("编辑这条记忆",true);
        Label("主题");var title=Edit(content?.Title??"");title.MaxLength=48;
        Label("值得记住的结论");var result=Edit(content?.Conclusion??"",74);result.MaxLength=160;
        Label("理由或适用条件（可选）");var basis=Edit(content?.Basis??"",60);basis.MaxLength=120;
        void SaveChanges(Digest? value)
        {
            var previous=work.Curated.GetValueOrDefault(x.Id);
            if(value==null)work.Curated.Remove(x.Id);else work.Curated[x.Id]=value;
            try{commit();}catch{if(previous==null)work.Curated.Remove(x.Id);else work.Curated[x.Id]=previous;throw;}
            cachedCards=null;allInstructions=false;coreQuery="";corePage=0;Draw();
            Status.Text="已保存，原始会话保持不变。";
        }
        Actions(("保存",()=>{
            if(string.IsNullOrWhiteSpace(title.Text)||string.IsNullOrWhiteSpace(result.Text)){Status.Text="请填写主题和结论";return;}
            SaveChanges(new(DisclosureFilter.Clean(title.Text.Trim()),DisclosureFilter.Clean(result.Text.Trim()),
                DisclosureFilter.Clean(basis.Text.Trim()),"我的记忆"));
        }),("取消",Draw));
        if(work.Curated.ContainsKey(x.Id))Actions(("恢复自动提取",()=>SaveChanges(null)));
        Label("原始请求",true);Label(x.Request);Label(x.Outcome);
    }
    private void UseCard(MemoryCard card)
    {
        var x=card.Row;
        var project=work.ProjectAliases.GetValueOrDefault(x.Project,x.Project);
        var match=data.FirstOrDefault(t=>t.Project==project&&t.Session==x.Session&&t.Rows.Any(r=>r.Id==x.Id));
        if(match==null){Status.Text="请先回填历史，确认原始消息可用。";return;}
        var ids=x.Sources.Concat(card.Parent?.Sources.Take(1)??[]).Distinct().ToArray();
        if(ids.Any(id=>!match.Rows.Any(r=>r.Id==id&&new Hit(match,r).Verified())))
        {Status.Text="原始消息已变化，未添加素材";return;}
        Body.Children.Clear();Scroll.ScrollToTop();
        Label("用这条记忆梳理思路",true);Label(card.Content.Title);Label(card.Content.Conclusion);
        Label("在本机建立新方向，选入该条记忆的原始材料。若已开启后台整理，后续可能自动处理。");
        var question=Edit("围绕「"+card.Content.Title+"」，目前的判断是“"+card.Content.Conclusion+"”。哪些依据支持它，还缺什么？",65);
        Label("问题可以修改。确认后，问题与选中的依据会加入新方向。");
        Actions(("建立方向并选择整理",()=>{
            if(string.IsNullOrWhiteSpace(question.Text))return;
            var d=new Direction{Name=card.Content.Title,Goal=DisclosureFilter.Clean(question.Text.Trim()),Projects=[project],Materials=ids.ToHashSet()};
            work.Directions.Add(d);
            try{commit();}catch{work.Directions.Remove(d);throw;}
            tab=2;LoadProjects();Select(d);Draw();
        }),("取消",Draw));
    }
}
