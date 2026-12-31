using System;
using System.Linq;
using System.Windows.Media.Animation;
using System.Collections.Generic;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WhatHaveIDone;

public partial class MainWindow
{
    private Func<Workspace,bool>? _undoRule;


    private bool EditRule(Workspace original, RuleRef? rule, string? target)
    {
        void Status(string message)
        {
            FooterStatusText.Text = message;
            _statusUntil = DateTimeOffset.Now.AddSeconds(8);
        }
        if (_store.ReadOnly || _memory.Work != original || _store.HasExternalChange())
        {
            Status("记忆已经更新，请重新选择");
            return false;
        }
        var next = MemoryStore.Clone(_memory);
        var undo = rule == null ? null : RuleEditor.Apply(next.Work, rule, target);
        if (rule == null ? _undoRule?.Invoke(next.Work) != true : undo == null)
        {
            Status(rule == null ? "规则已更新，无法安全撤销" : "同名、受保护或归属不明确，未移动");
            return false;
        }
        if (!_store.Save(next)) { ShowStorageNotice(_store.Warning ?? "保存失败"); return false; }
        _memory = next;
        _undoRule = undo;
        if (rule != null && target != null)
        {
            _personalPage = target == RuleEditor.Personal;
            _revealMoved = !_personalPage;
            if (!_personalPage) _selectedScene = ProjectGroups.Build(next.Work).FirstOrDefault(g=>g.Contains(target))?.Main.Id;
        }
        Status(rule == null ? "已撤销" : target == null ? "已从共享记忆移除" : "已移动规则");
        RenderCurrentTab(false);
        return true;
    }

    private sealed record DropSite(Border Card, string? Id, string Name);
    private sealed record DragState(Workspace Original, RuleRef Key, string Owner,
        string Title, double Offset, Point Start);

    private readonly List<DropSite> _sites = new();
    private DragState? _drag;
    private DropSite? _snap;
    private readonly DispatcherTimer _dragScroll = new() { Interval = TimeSpan.FromMilliseconds(24) };
    private double _scrollStep;

    private void MakeDraggable(Border row, RuleRef rule, string owner, bool locked, bool global, string title)
    {
        if (locked) { row.ToolTip = "已锁定"; return; }
        row.Cursor = Cursors.Hand;
        row.Focusable = true;
        row.ToolTip = "拖到另一项目 · Delete 删除 · Esc 取消";
        row.Background = Brushes.Transparent;
        Point? start = null;
        row.PreviewMouseLeftButtonDown += (_,e) =>
        {
            start = e.GetPosition(DragLayer);
            row.Focus();
        };
        row.PreviewMouseLeftButtonUp += (_,_) => start = null;
        row.PreviewKeyDown += (_,e) =>
        {
            if (e.Key != Key.Delete || e.IsRepeat || _drag != null) return;
            e.Handled = true;
            EditRule(_memory.Work,rule,null);
        };
        row.PreviewMouseMove += (_,e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed) { start = null; return; }
            var point = e.GetPosition(DragLayer);
            if (start is not Point down || _drag != null || (point-down).Length < 6) return;
            start = null;
            e.Handled = true;
            if (!MainScroll.CaptureMouse()) return;
            MainScroll.Focus();
            BeginRuleDrag(rule,owner,global,title,down);
            TrackRule(point);
        };
    }

    private void BeginRuleDrag(RuleRef key,string owner,bool global,string title,Point down)
    {
        _drag = new(_memory.Work,key,owner,title,MainScroll.VerticalOffset,down);
        _sites.Clear();
        DragActions.Visibility = Visibility.Visible;
        UndoRuleButton.Visibility = Visibility.Collapsed;
        GlobalDrop.Visibility = global && owner != RuleEditor.Personal ? Visibility.Visible : Visibility.Collapsed;
        if (GlobalDrop.Visibility == Visibility.Visible) _sites.Add(new(GlobalDrop,RuleEditor.Personal,"个人偏好"));
        _sites.Add(new(DeleteDrop,null,"删除"));
        DragLabel.Text = ShortLine(title,24);
        DragGhost.Visibility = Visibility.Visible;
        ContentHost.Children.Clear();
        RenderProjects(ProjectRows(_memory.Work),false);
        MainScroll.UpdateLayout();
        MainScroll.ScrollToVerticalOffset(_personalPage ? 0 : _drag.Offset);
        ExpandedMainGrid.UpdateLayout();
        _dragScroll.Tick += DragScrollTick;
        _dragScroll.Start();
    }

    private void DragScrollTick(object? sender,EventArgs e)
    {
        if (_drag == null) return;
        if (Mouse.LeftButton != MouseButtonState.Pressed) { EndRuleDrag(false); return; }
        if (_scrollStep == 0) return;
        MainScroll.ScrollToVerticalOffset(MainScroll.VerticalOffset + _scrollStep);
        MainScroll.UpdateLayout();
        TrackRule(Mouse.GetPosition(DragLayer));
    }

    private static void Highlight(DropSite site, bool active)
    {
        var box = site.Card;
        box.BorderBrush = Ink(active ? site.Id == null ? "Danger" : "Accent" : "MemoryLine");
        box.Background = Ink(active ? site.Id == null ? "DangerSoft" : "AccentSoft" : "MemoryPaper");
        box.RenderTransformOrigin = new Point(.5,.5);
        double scale = active ? 1.018 : 1;
        var zoom = new ScaleTransform(scale,scale);
        box.RenderTransform = zoom;
        if (!Motion.Enabled) return;
        var pop = new DoubleAnimation(active ? 1 : 1.018, scale, TimeSpan.FromMilliseconds(145))
        {
            EasingFunction = new CubicEase { EasingMode=EasingMode.EaseOut }, FillBehavior=FillBehavior.Stop
        };
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty,pop);
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty,pop);
    }

    private void TrackRule(Point point)
    {
        if (_drag == null) return;
        double h = MainScroll.ActualHeight;
        bool within = point.X>=0 && point.X<DragLayer.ActualWidth && point.Y>=0 && point.Y<h;
        _scrollStep = !within ? 0 : point.Y<26 ? -10 : point.Y>h-26 ? 10 : 0;
        DropSite? next = null;
        var anchor = point;
        double nearest = double.PositiveInfinity;
        if ((point-_drag.Start).Length > 12)
        foreach (var site in _sites)
        {
            var card = site.Card;
            var bounds = new Rect(card.TranslatePoint(new Point(),DragLayer),card.RenderSize);
            bool action = card == GlobalDrop || card == DeleteDrop;
            if (!action)
            {
                if (!within) continue;
                bounds.Intersect(new Rect(0,0,DragLayer.ActualWidth,h));
                if (bounds.IsEmpty || bounds.Height<18) continue;
            }
            var center = new Point(bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2);
            double distance = Math.Abs(point.Y-center.Y);
            if (!action) bounds.Inflate(3,7);
            if (!bounds.Contains(point) || distance >= nearest) continue;
            nearest = distance;
            next = site;
            anchor = new Point(bounds.Right - DragGhost.ActualWidth/2 - 9,center.Y);
        }
        var changed = next != _snap;
        if (changed)
        {
            if (_snap != null) Highlight(_snap,false);
            _snap = next;
            if (next != null) Highlight(next,true);
            DragLabel.Text = next == null ? ShortLine(_drag.Title,22) :
                next.Id == null ? "松开删除" : "移入 " + ShortLine(next.Name,15);
        }
        var move = (TranslateTransform)DragGhost.RenderTransform;
        void Shift(DependencyProperty axis, double to)
        {
            var from = (double)move.GetValue(axis);
            move.SetValue(axis,to);
            if (changed && Motion.Enabled)
                move.BeginAnimation(axis,new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(145))
                {
                    EasingFunction=new CubicEase { EasingMode=EasingMode.EaseOut }, FillBehavior=FillBehavior.Stop
                });
        }
        Shift(TranslateTransform.XProperty,Math.Clamp(anchor.X-DragGhost.ActualWidth/2,0,Math.Max(0,DragLayer.ActualWidth-DragGhost.ActualWidth)));
        Shift(TranslateTransform.YProperty,Math.Max(0,anchor.Y-DragGhost.ActualHeight/2));
    }

    private void EndRuleDrag(bool commit)
    {
        if (_drag is not { } state) return;
        var site = _snap;
        _drag = null;
        _dragScroll.Stop();
        _dragScroll.Tick -= DragScrollTick;
        _scrollStep = 0;
        if (MainScroll.IsMouseCaptured) MainScroll.ReleaseMouseCapture();
        if (site != null) Highlight(site,false);
        _snap = null;
        _sites.Clear();
        DragGhost.Visibility = DragActions.Visibility = Visibility.Collapsed;
        if (commit && site != null && EditRule(state.Original,state.Key,site.Id)) return;
        RenderCurrentTab(false);
        MainScroll.ScrollToVerticalOffset(state.Offset);
    }

    private void UndoRuleEdit(object sender, RoutedEventArgs e) => EditRule(_memory.Work,null,null);
}
