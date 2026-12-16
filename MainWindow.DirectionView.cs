using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
namespace WhatHaveIDone;
public partial class MainWindow
{
    private bool _dreamRunning;
    private DateTimeOffset _nextDreamCheck;
    private void OpenDirections(object sender,RoutedEventArgs args)
    {
        if(_isUpdating||_manualPending||_dreamRunning||_store.ReadOnly||_isModalDialogOpen)
        {
            FooterStatusText.Text="请等待同步完成或检查数据状态";
            return;
        }
        _isModalDialogOpen=true;
        try
        {
            var window=new DirectionWindow(_memory.Work,_settings,EnabledSources(),()=>{
                SaveSettings();
                if(!SaveMemory())throw new InvalidOperationException("保存失败，变更仅在内存中");
            }) {Owner=this};
            window.BindMemory(_memory);
            if(sender is Button {Tag:Direction selected})window.Select(selected);
            if(sender is Button {Tag:"core"})window.ShowCore(_memory);
            window.ShowDialog();
        }
        finally{_isModalDialogOpen=false;UpdateFooterBadges();UpdateApiStatusVisual();RenderCurrentTab(false);}
    }
    private void DirectionBar()
    {
        var button=new Button{Style=(Style)FindResource("SubtlePillButtonStyle"),
            Content=$"思路与记忆   ·   {_memory.Work.Directions.Count} 个方向   ·   {_memory.Work.Pending.Count} 条待审    ↗",
            HorizontalAlignment=HorizontalAlignment.Left, Margin=new Thickness(0,0,0,8)};
        button.Click+=OpenDirections;
        var links=new WrapPanel();
        var core=new Button{Style=(Style)FindResource("SubtlePillButtonStyle"),
            Content="核心记忆",Tag="core",Margin=new Thickness(0,0,6,8)};
        core.Click+=OpenDirections;
        links.Children.Add(core);
        button.Content=_memory.Work.Pending.Count>0?$"思路梳理 · {_memory.Work.Pending.Count} 待审":"思路梳理";
        links.Children.Add(button);
        ContentHost.Children.Add(links);
    }
    private async Task TryDreamAsync()
    {
        var now=DateTimeOffset.Now;
        var w=_memory.Work;
        if(_isUpdating||_isExiting||_isModalDialogOpen||_manualPending||_dreamRunning||_store.ReadOnly||
            !_settings.EnableAutoDream||now<_nextDreamCheck||!DreamScheduler.Eligible(_settings,w,now,DreamScheduler.Idle())
            || !GeminiClient.HasApiKeyConfigured())return;
        _nextDreamCheck=now.AddMinutes(10);
        var data=ProjectResolver.Resolve(w,EvidenceIndex.Snapshot(EnabledSources()));
        var drafts=from d in w.Directions where !d.Paused
                   from project in d.Projects
                   select DreamEngine.Prepare(w,d,project,MemorySearch.Find(data,project,""));
        var draft=drafts.FirstOrDefault(x=>x!=null&&x.Hits.Length>=5);
        if(draft==null)return;
        w.LastDream=now;
        if(!SaveMemory())return;
        _dreamRunning=true;
        try
        {
            var result=await GeminiClient.DreamAsync(draft.Prompt,true,_lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            if(_memory.Work!=w)return;
            DreamEngine.Stage(w,draft,result);
            SaveMemory();
            if(TabFocus.IsChecked==true)RenderCurrentTab(false);
        }
        catch(Exception e){FooterStatusText.Text="后台整理未完成 · "+GeminiClient.RedactSecrets(e.Message);}
        finally{_dreamRunning=false;}
    }
}
