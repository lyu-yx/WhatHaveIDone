using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace WhatHaveIDone;

public partial class MainWindow
{
    private readonly HashSet<string> _openReview=[];
    private readonly Dictionary<string,int> _reviewLimits=new();

    private bool _showAllReview;
    private FrameworkElement ReviewBar(ReviewReceipt receipt)
    {
        var bar=new DockPanel {Margin=new Thickness(3,0,3,8)};
        var action=ReadButton("重新扫描",async()=>await RebuildHistoryAsync(),new Thickness(7,4,7,4));
        action.IsEnabled=!_store.ReadOnly;
        action.ToolTip="重新读取已启用的本地会话并提取有依据的结论，保留手动记忆。";
        DockPanel.SetDock(action,Dock.Right);
        bar.Children.Add(action);
        var info=ReadText($"历史回顾 · {receipt.Summarized} 个会话 · {receipt.Conclusions} 条结论",11.5,"TextSecondary");
        info.VerticalAlignment=VerticalAlignment.Center;
        info.ToolTip=$"{receipt.At.LocalDateTime:MM-dd HH:mm} · 客户端索引 {receipt.Scanned} 个会话，含可读历史的会话 {receipt.Sessions} 个，筛查 {receipt.Turns} 轮，覆盖 {receipt.Topics} 个话题。";
        var toggle=ReadButton(info,()=>{
            _showAllReview=!_showAllReview;
            RenderCurrentTab(false);
        },new Thickness(1,3,1,3));
        info.Text+=_showAllReview?"  ▴":"  ▾";
        toggle.ToolTip=info.ToolTip;
        bar.Children.Add(toggle);
        if(!_showAllReview)return bar;
        var panel=new StackPanel { Margin=new Thickness(9,6,9,9) };
        panel.Children.Add(bar);
        const string key="history:all";
        _openReview.Add(key);
        AddReview(panel,key,_memory.Work.Core.Select(r=>r.Session).Concat(_memory.Work.LocalRecaps.Keys),false);
        return Sheet(panel);
    }

    private void AddReview(StackPanel panel,string key,IEnumerable<string> sessions, bool showLead)
    {
        if(_memory.Work.HistoryReceipt==null)return;
        var points=HistoryReview.Points(_memory.Work,sessions,EnabledSources());
        if(points.Length==0)return;
        var open=_openReview.Contains(key);
        var distinct=points.DistinctBy(p=>p.Row.Session).ToArray();
        if(showLead && !open && HistoryReview.Lead(points) is {} lead)
        {
            var line=ReadText("最近记录  "+lead,12.5,"TextSecondary");
            line.Margin=new Thickness(2,0,0,4);
            panel.Children.Add(line);
        }
        var toggle=ReadButton(open?"收起历史回顾":$"历史回顾 · {distinct.Length} 个会话 / {points.Length} 条结论",()=>{
            if(!_openReview.Add(key)){_openReview.Remove(key);_reviewLimits.Remove(key);}
            RenderCurrentTab(false);
        },new Thickness(2,4,2,5));
        toggle.HorizontalAlignment=HorizontalAlignment.Left;
        toggle.Foreground=Ink("Accent");
        if(key!="history:all")panel.Children.Add(toggle);
        if(!open)return;
        int limit=_reviewLimits.GetValueOrDefault(key,5);
        foreach(var point in distinct.Concat(points.Except(distinct)).Take(limit))
        {
            var row=point.Row;
            var d=point.Digest;
            var stamp=ReadText($"{row.When.LocalDateTime:MM-dd} · {row.Agent} · {d.Origin}",11.5,"TextMuted");
            stamp.Margin=new Thickness(2,5,0,1);
            stamp.ToolTip=row.RawSessionId??row.Session;
            panel.Children.Add(stamp);
            var line=ReadText((key=="history:all"?Milestone.Brief(d.Title,28)+" · ":"")+d.Conclusion+(string.IsNullOrWhiteSpace(d.Basis)?"":" · "+d.Basis),12.5,"TextSecondary");
            line.ToolTip=DisclosureFilter.Clean(row.Request);
            panel.Children.Add(line);
        }
        if(points.Length>limit)panel.Children.Add(ReadButton("再看 10 条",()=>{
            _reviewLimits[key]=limit+10;
            RenderCurrentTab(false);
        },new Thickness(3,5,3,5)));
    }
}
