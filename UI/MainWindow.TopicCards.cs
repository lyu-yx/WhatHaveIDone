using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using IOPath = System.IO.Path;
using WpfPath = System.Windows.Shapes.Path;

namespace WhatHaveIDone;

public partial class MainWindow
{
    // ==================== CARDS WITH DIRECT AGENT JUMP & EVOLUTION ANIMATIONS ====================

    private bool _allPriorities;
    private bool _priorityHistory;
    private PriorityStepLink? _mergeFirst;
    private bool _priorityEditor;
    private string _priorityDraft="";
    private string _priorityCategory="个人生活";

    private Button TodoButton(string caption,Action action)
    {
        var b=new Button{Content=caption,Style=(Style)FindResource("SubtlePillButtonStyle"),
            FontSize=12,Padding=new Thickness(7,4,7,4),Margin=new Thickness(4,0,0,0)};
        b.Click+=(_,_)=>action();
        return b;
    }
    private void SetActionIcon(Button button, string path, string description)
    {
        button.Content = new WpfPath
        {
            Data = Geometry.Parse(path), Stroke = Ink("TextSecondary"), StrokeThickness = 1.4,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round, Width = 15, Height = 15, Stretch = Stretch.Uniform
        };
        button.Background = Brushes.Transparent;
        button.ToolTip = description;
        button.Padding = new Thickness(6);
        System.Windows.Automation.AutomationProperties.SetName(button, description);
    }

    private void UpdateTodoBoard()
    {
        PriorityBoard.Update(_memory);
        SaveMemory();
        RenderCurrentTab(false);
    }
    private void TogglePriority(TopicThread topic,string text)
    {
        var existing=_memory.PriorityLinks.FirstOrDefault(p=>!p.IsCompleted && p.TopicId==topic.TopicId&&p.BoundGoalText==text);
        if(existing!=null)PriorityBoard.Remove(_memory,existing);
        else PriorityBoard.Add(_memory,text,topic.Category,topic.TopicId);
        UpdateTodoBoard();
    }
    private Border MakePriorityStepsCard(PriorityStepLink? arrivedTodoLink = null, PriorityStepLink? arrivedDoneLink = null)
    {
        var border = new Border
        {
            Tag = "__priority_card__",
            Background = ThemeManager.GetBrush("CardBgBrush"),
            BorderBrush = (Brush)FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12.5),
            Padding = new Thickness(13, 11, 13, 10),
            Margin = new Thickness(0, 0, 0, 10)
        };
        AttachHoverGlow(border, isProminent: false);

        var stack = new StackPanel();
        var pending=_memory.PriorityLinks.Where(p=>!p.IsCompleted&&p.UserSelected).ToList();
        var done=_memory.PriorityLinks.Where(p=>p.IsCompleted).ToList();
        var header=new DockPanel{Margin=new Thickness(0,0,0,6)};
        void HeaderButton(string title,Action action)
        {
            var b=TodoButton(title,action);
            DockPanel.SetDock(b,Dock.Right);
            header.Children.Add(b);
        }
        HeaderButton(_priorityEditor?"取消":"＋ 添加",()=>{_priorityEditor=!_priorityEditor;RenderCurrentTab(false);});
        if(_memory.PreviousPriorities.Count+done.Count>0)
            HeaderButton(_priorityHistory?"收起记录":"历史",()=>{_priorityHistory=!_priorityHistory;RenderCurrentTab(false);});
        header.Children.Add(new TextBlock{Text=$"优先待办   {pending.Count}",FontSize=15,
            VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.SemiBold,Foreground=(Brush)FindResource("TextPrimaryBrush")});
        stack.Children.Add(header);
        if(_mergeFirst!=null && !pending.Contains(_mergeFirst))_mergeFirst=null;
        if(_mergeFirst!=null)
        {
            stack.Children.Add(MakeSectionLabel("选择同类另一项，合并后成为独立待办"));
            stack.Children.Add(TodoButton("取消合并",()=>{_mergeFirst=null;RenderCurrentTab(false);}));
        }
        if(_priorityEditor)
        {
            var input=new TextBox{Text=_priorityDraft,TextWrapping=TextWrapping.Wrap,MaxLength=180,
                Padding=new Thickness(6),ToolTip="填写需要你实际办理的事，例如材料齐全后提交申请",
                Background=ThemeManager.GetBrush("SurfaceSubtleBrush"),Foreground=(Brush)FindResource("TextPrimaryBrush"),
                BorderBrush=(Brush)FindResource("DividerBrush"),CaretBrush=(Brush)FindResource("AccentBrush")};
            input.TextChanged+=(_,_)=>_priorityDraft=input.Text;
            var category=new ComboBox{ItemsSource=SessionReader.AllCategories,SelectedItem=_priorityCategory,Width=120};
            category.SelectionChanged+=(_,_)=>_priorityCategory=category.SelectedItem?.ToString()??"个人生活";
            void Submit()
            {
                if(!PriorityBoard.Add(_memory,input.Text,_priorityCategory))
                {FooterStatusText.Text="请填写待办，同类重复项不会再添加";return;}
                _priorityEditor=false;_priorityDraft="";UpdateTodoBoard();
            }
            input.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Submit();}};
            var line=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,5,0,8)};
            line.Children.Add(category);line.Children.Add(TodoButton("保存待办",Submit));
            stack.Children.Add(input);stack.Children.Add(line);
            input.Loaded+=(_,_)=>{input.Focus();input.CaretIndex=input.Text.Length;};
        }
        if(pending.Count==0&&!_priorityEditor)stack.Children.Add(MakeSectionLabel("添加需要办理的事，或从话题目标中点「＋」"));
        bool showGroups = pending.Select(p => PriorityBoard.Category(_memory, p)).Distinct().Skip(1).Any();
        foreach(var group in pending.Take(_allPriorities?int.MaxValue:3).GroupBy(p=>PriorityBoard.Category(_memory,p)))
        {
            if (showGroups) stack.Children.Add(MakeSectionLabel(group.Key));
            foreach(var link in group)
            {
                var line=new DockPanel();
                var remove=TodoButton("移出",()=>{PriorityBoard.Remove(_memory,link);UpdateTodoBoard();});
                SetActionIcon(remove, "M3,8 H13 M8,1 A7,7 0 1,1 7.99,1 Z", "移出优先待办，可从历史恢复");
                DockPanel.SetDock(remove,Dock.Right);
                line.Children.Add(remove);
                if(pending.Count(p=>PriorityBoard.Category(_memory,p)==group.Key)>1)
                {
                    var merge=TodoButton(_mergeFirst==null?"合并":"选取",()=>{
                        if(_mergeFirst==null){_mergeFirst=link;_allPriorities=true;RenderCurrentTab(false);return;}
                        var first=_mergeFirst;
                        var input=new TextBox{Text=first.Text+"，"+link.Text,MinHeight=80,TextWrapping=TextWrapping.Wrap,
                            Foreground=(Brush)FindResource("TextPrimaryBrush"),Background=ThemeManager.GetBrush("SurfaceSubtleBrush")};
                        var panel=new StackPanel{Margin=new Thickness(16)};
                        var dialog=new Window{Owner=this,Title="合并为一条独立待办",Width=370,SizeToContent=SizeToContent.Height,
                            WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=panel,Background=(Brush)FindResource("DialogBgBrush")};
                        panel.Children.Add(MakeSectionLabel("修改合并后的内容。原话题的目标不会被勾选。"));
                        panel.Children.Add(input);
                        panel.Children.Add(TodoButton("确认合并",()=>{if(!string.IsNullOrWhiteSpace(input.Text))dialog.DialogResult=true;}));
                        _isModalDialogOpen=true;
                        try
                        {
                            if(dialog.ShowDialog()==true)
                            {
                                _mergeFirst=null;
                                if(PriorityBoard.Merge(_memory,first,link,input.Text))UpdateTodoBoard();
                                else RenderCurrentTab(false);
                            }
                        }
                        finally{_isModalDialogOpen=false;}
                    });
                    if (_mergeFirst == null)
                        SetActionIcon(merge, "M2,14 V11 Q2,8 5,8 H11 Q14,8 14,11 V14 M8,8 V1 M4,5 L8,1 12,5", "与另一条同类待办合并");
                    merge.IsEnabled=_mergeFirst==null||(_mergeFirst!=link&&PriorityBoard.Category(_memory,_mergeFirst)==group.Key);
                    DockPanel.SetDock(merge,Dock.Right);
                    line.Children.Add(merge);
                }
                var row=MakeInteractiveCheckRow(link.Text,false,true,"完成这项待办",()=>CompletePriorityStepInPlace(border,link));
                if(link==arrivedTodoLink)AttachArrivalGlide(row,22,false);
                line.Children.Add(row);
                stack.Children.Add(line);
            }
        }
        if(pending.Count>3)
            stack.Children.Add(TodoButton(_allPriorities?"收起":$"查看其余 {pending.Count-3} 项",()=>{_allPriorities=!_allPriorities;RenderCurrentTab(false);}));
        if(_priorityHistory)
        {
            if(done.Count>0)stack.Children.Add(MakeSectionLabel("已完成 · 点击重新打开"));
            foreach(var link in done)
                stack.Children.Add(MakeInteractiveCheckRow(link.Text,true,true,"重新打开",()=>{
                    if(_memory.PriorityLinks.Any(p=>!p.IsCompleted && p.TopicId==link.TopicId &&
                        PriorityBoard.Category(_memory,p)==PriorityBoard.Category(_memory,link)&&PriorityBoard.Key(p.Text)==PriorityBoard.Key(link.Text)))
                    {RenderCurrentTab(false);return;}
                    link.UserSelected=true;
                    ReopenPriorityStepInPlace(border,link);
                }));
            foreach(var group in _memory.PreviousPriorities.GroupBy(p=>PriorityBoard.Category(_memory,p)))
            {
                stack.Children.Add(MakeSectionLabel("已移出 · "+group.Key));
                foreach(var p in group)
                {
                    var line=new DockPanel{Margin=new Thickness(0,3,0,3)};
                    var restore=TodoButton("加入",()=>{
                        bool linked=_memory.Topics.Any(t=>t.TopicId==p.TopicId&&t.NextGoals.Contains(p.Text));
                        PriorityBoard.Add(_memory,p.Text,PriorityBoard.Category(_memory,p),linked?p.TopicId:"");
                        _memory.PreviousPriorities.Remove(p);
                        UpdateTodoBoard();
                    });
                    DockPanel.SetDock(restore,Dock.Right);line.Children.Add(restore);
                    line.Children.Add(new TextBlock{Text=p.Text,TextWrapping=TextWrapping.Wrap,FontSize=12,
                        Foreground=(Brush)FindResource("TextSecondaryBrush")});
                    stack.Children.Add(line);
                }
            }
        }
        border.Child = stack;
        return border;
    }

    // Commit each click immediately. Only presentation waits for the outgoing row.
    private async void CompletePriorityStepInPlace(Border oldCard, PriorityStepLink link)
    {
        var affectedTopic = MemoryEngine.CompletePriorityLink(_memory, link);
        _memory.PriorityNextSteps = _memory.PriorityLinks.Where(p => !p.IsCompleted).Select(p => p.Text).ToList();
        SaveMemory();
        if (Motion.Enabled) await Task.Delay(Motion.ToggleMs);
        if (_isExiting || !ContentHost.Children.Contains(oldCard)) return;

        if (affectedTopic is not null)
        {
            RefreshTopicCardInPlaceIfVisible(affectedTopic, manualPromotedFirstDone: true);
            FooterStatusText.Text = $"已完成并联动更新「{affectedTopic.Title}」";
        }
        else
        {
            FooterStatusText.Text = "已标记完成";
        }

        ReplaceCardInContentHost(oldCard, MakePriorityStepsCard(arrivedDoneLink: link));
    }

    private async void ReopenPriorityStepInPlace(Border oldCard, PriorityStepLink link)
    {
        var affectedTopic = MemoryEngine.ReopenPriorityLink(_memory, link);
        _memory.PriorityNextSteps = _memory.PriorityLinks.Where(p => !p.IsCompleted).Select(p => p.Text).ToList();
        SaveMemory();
        if (Motion.Enabled) await Task.Delay(Motion.ToggleMs);
        if (_isExiting || !ContentHost.Children.Contains(oldCard)) return;

        if (affectedTopic is not null)
        {
            RefreshTopicCardInPlaceIfVisible(affectedTopic, manualReopenedFirstGoal: true);
            FooterStatusText.Text = $"已退回待办并联动更新「{affectedTopic.Title}」";
        }
        else
        {
            FooterStatusText.Text = "已退回待办下一步";
        }

        ReplaceCardInContentHost(oldCard, MakePriorityStepsCard(arrivedTodoLink: link));
    }

    private async void CompleteTopicGoalInPlace(Border oldTopicCard, TopicThread topic, string goalText)
    {
        bool touchedPriority = MemoryEngine.CompleteTopicGoal(_memory, topic, goalText);
        _memory.PriorityNextSteps = _memory.PriorityLinks.Where(p => !p.IsCompleted).Select(p => p.Text).ToList();
        SaveMemory();
        if (Motion.Enabled) await Task.Delay(Motion.ToggleMs);
        if (_isExiting || !ContentHost.Children.Contains(oldTopicCard)) return;

        if (touchedPriority)
        {
            var matchedLink = _memory.PriorityLinks.FirstOrDefault(l =>
                string.Equals(l.TopicId, topic.TopicId, StringComparison.OrdinalIgnoreCase)
                && (MemoryEngine.IsSameStepText(l.BoundGoalText, goalText) || MemoryEngine.IsSameStepText(l.Text, goalText)));
            RefreshPriorityCardInPlaceIfVisible(arrivedDoneLink: matchedLink);
            FooterStatusText.Text = "已完成并同步更新优先待办";
        }
        else
        {
            FooterStatusText.Text = "已完成并移至上方已完成区";
        }

        var plan = new TopicCardAnimPlan();
        plan.DoneSlots[0] = new DoneSlotAnim(DoneAnimKind.ManualCheckedArrive, null);
        ReplaceCardInContentHost(oldTopicCard, MakeTopicThreadCard(topic, plan));
    }

    private async void ReopenTopicDoneInPlace(Border oldTopicCard, TopicThread topic, string doneText)
    {
        bool touchedPriority = MemoryEngine.ReopenTopicDoneItem(_memory, topic, doneText);
        _memory.PriorityNextSteps = _memory.PriorityLinks.Where(p => !p.IsCompleted).Select(p => p.Text).ToList();
        SaveMemory();
        if (Motion.Enabled) await Task.Delay(Motion.ToggleMs);
        if (_isExiting || !ContentHost.Children.Contains(oldTopicCard)) return;

        if (touchedPriority)
        {
            var matchedLink = _memory.PriorityLinks.FirstOrDefault(l =>
                string.Equals(l.TopicId, topic.TopicId, StringComparison.OrdinalIgnoreCase)
                && (MemoryEngine.IsSameStepText(l.BoundGoalText, doneText) || MemoryEngine.IsSameStepText(l.Text, doneText)));
            RefreshPriorityCardInPlaceIfVisible(arrivedTodoLink: matchedLink);
            FooterStatusText.Text = "已退回待办并同步更新优先待办";
        }
        else
        {
            FooterStatusText.Text = "已取消完成，退回下一步目标";
        }

        var plan = new TopicCardAnimPlan();
        plan.ReopenedGoalIndices.Add(0);
        ReplaceCardInContentHost(oldTopicCard, MakeTopicThreadCard(topic, plan));
    }

    private void ReplaceCardInContentHost(Border oldCard, Border newCard)
    {
        int idx = ContentHost.Children.IndexOf(oldCard);
        if (idx >= 0)
        {
            ContentHost.Children.RemoveAt(idx);
            ContentHost.Children.Insert(idx, newCard);
        }
        else
        {
            RenderCurrentTab(animateFade: false);
        }
    }

    private void RefreshPriorityCardInPlaceIfVisible(PriorityStepLink? arrivedTodoLink = null, PriorityStepLink? arrivedDoneLink = null)
    {
        for (int i = 0; i < ContentHost.Children.Count; i++)
        {
            if (ContentHost.Children[i] is Border { Tag: "__priority_card__" })
            {
                ContentHost.Children.RemoveAt(i);
                ContentHost.Children.Insert(i, MakePriorityStepsCard(arrivedTodoLink, arrivedDoneLink));
                return;
            }
        }
    }

    private void RefreshTopicCardInPlaceIfVisible(TopicThread topic, bool manualPromotedFirstDone = false, bool manualReopenedFirstGoal = false)
    {
        var tagKey = "topic:" + topic.TopicId;
        for (int i = 0; i < ContentHost.Children.Count; i++)
        {
            if (ContentHost.Children[i] is Border b && b.Tag is string s && string.Equals(s, tagKey, StringComparison.OrdinalIgnoreCase))
            {
                var plan = new TopicCardAnimPlan();
                if (manualPromotedFirstDone) plan.DoneSlots[0] = new DoneSlotAnim(DoneAnimKind.ManualCheckedArrive, null);
                if (manualReopenedFirstGoal) plan.ReopenedGoalIndices.Add(0);
                ContentHost.Children.RemoveAt(i);
                ContentHost.Children.Insert(i, MakeTopicThreadCard(topic, plan));
                return;
            }
        }
    }

    private void RenderZeroTokenLocalFallback()
    {
        var liveSessions = _sessions.Where(s => !s.IsIndexOnly).Take(18).ToList();
        if (liveSessions.Count == 0) return;

        ContentHost.Children.Add(MakeSectionLabel("最近会话 · 点击查看任务导图"));
        var ids = liveSessions.Select(s => s.Id).ToHashSet();
        var reports = WorkHandoff.Latest(_memory.Work, _memory.Work.Core.Where(x => ids.Contains(x.Session)))
            .ToDictionary(x => x.SessionId);
        foreach (var session in liveSessions.Take(6))
        {
            var body = new StackPanel();
            body.Children.Add(ReadText(ShortLine(session.Title, 46), 14, "TextPrimary", true));
            if (reports.TryGetValue(session.Id, out var report))
                body.Children.Add(ReadText(report.Result, 13, "TextSecondary"));
            body.Children.Add(ReadText($"{session.Source}  ·  {FormatRelativeTime(session.LastActivity)}", 12, "TextMuted"));
            var open = ReadButton(body, () => OpenTaskMap(TaskMap.ForSession(_memory, session)), new Thickness(12));
            ContentHost.Children.Add(Sheet(open));
        }
    }

    private Border MakeTopicThreadCard(TopicThread topic, TopicCardAnimPlan? animPlan)
    {
        var isActive = topic.Status is "活跃中" or "进行中";
        var isFolded = _foldedTopicIds.Contains(topic.TopicId);

        var border = new Border
        {
            Tag = "topic:" + topic.TopicId,
            Background = ThemeManager.GetBrush("CardBgBrush"),
            BorderBrush = (Brush)FindResource(animPlan is not null ? "FocusCardBorderBrush" : (isActive ? "CardBorderBrush" : "DividerBrush")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(13, 11.5, 13, 12),
            Margin = new Thickness(0, 0, 0, 10)
        };
        AttachHoverGlow(border, isProminent: false);

        if (Motion.Enabled && animPlan is { IsBrandNewTopic: true })
        {
            var cardShift = new TranslateTransform(0, 12);
            border.RenderTransform = cardShift;
            border.Opacity = 0;
            border.Loaded += (_, _) =>
            {
                border.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
                cardShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            };
        }

        var statusColorKey = topic.Status == "活跃中" ? "AccentBrush"
            : topic.Status == "进行中" ? "StatusOkBrush"
            : topic.Status == "阻塞中" ? "StatusWarnBrush"
            : "StatusOffBrush";

        var category = ResolveTopicCategory(topic);
        var (catBgKey, catBarKey, catFgKey) = GetCategoryBrushKeys(category);

        var stack = new StackPanel();

        // Row 1: Title + Quick Jump to Agent Button + Status Pill + Fold Chevron
        var header = new Grid
        {
            Margin = new Thickness(0, 0, 0, 5),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var capturedId = topic.TopicId;
        header.MouseLeftButtonUp += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(capturedId)) return;
            if (!_foldedTopicIds.Remove(capturedId)) _foldedTopicIds.Add(capturedId);
            RenderCurrentTab(animateFade: false);
            e.Handled = true;
        };

        var titleBlock = new TextBlock
        {
            Text = topic.Title,
            FontFamily = (FontFamily)FindResource("DisplayFont"),
            FontSize = 15,
            LineHeight = 20.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(titleBlock, 0);
        header.Children.Add(titleBlock);

        var rightMeta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };

        // Direct 1-click Jump to Latest Agent Window / Project of this Topic!
        var jumpPill = new Border
        {
            Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6.5, 2, 6.5, 2),
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = "直接跳转到该话题对应的 Agent 窗口或项目"
        };
        jumpPill.Child = new TextBlock
        {
            Text = "↗ 跳转",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("AccentBrush")
        };
        jumpPill.MouseEnter += (_, _) => jumpPill.Background = (Brush)FindResource("SurfaceHoverBrush");
        jumpPill.MouseLeave += (_, _) => jumpPill.Background = ThemeManager.GetBrush("SurfaceSubtleBrush");
        jumpPill.MouseLeftButtonUp += (_, e) =>
        {
            FooterStatusText.Text = AgentLauncher.JumpToTopic(topic, _sessions);
            e.Handled = true;
        };
        rightMeta.Children.Add(jumpPill);

        var statusPill = new Border
        {
            Background = ThemeManager.GetBrush(isActive ? "AccentSoftBrush" : "SurfaceSubtleBrush"),
            CornerRadius = new CornerRadius(6.5),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center
        };
        var pillStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        pillStack.Children.Add(new Ellipse
        {
            Width = 5.5,
            Height = 5.5,
            Fill = (Brush)FindResource(statusColorKey),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4.5, 0)
        });
        pillStack.Children.Add(new TextBlock
        {
            Text = topic.Status,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource(isActive ? "AccentBrush" : "TextSecondaryBrush")
        });
        statusPill.Child = pillStack;


        rightMeta.Children.Add(new TextBlock
        {
            Text = isFolded ? "▸" : "▾",
            FontSize = 12,
            Foreground = ThemeManager.GetBrush("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        });

        if (!topic.TopicId.StartsWith("local-", StringComparison.OrdinalIgnoreCase))
        {
            var archiveBtn = new Border
            {
                Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6.5, 2, 6.5, 2),
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = "归档此任务（代表已完成，可在「已归档」中随时找回）"
            };
            var archiveTxt = new TextBlock
            {
                Text = "归档",
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            archiveBtn.Child = archiveTxt;
            archiveBtn.MouseEnter += (_, _) =>
            {
                archiveBtn.Background = (Brush)FindResource("DoneBadgeBgBrush");
                archiveTxt.Foreground = (Brush)FindResource("StatusOkBrush");
            };
            archiveBtn.MouseLeave += (_, _) =>
            {
                archiveBtn.Background = ThemeManager.GetBrush("SurfaceSubtleBrush");
                archiveTxt.Foreground = (Brush)FindResource("TextSecondaryBrush");
            };
            archiveBtn.MouseLeftButtonUp += async (_, e) =>
            {
                e.Handled = true;
                if (Motion.Enabled)
                {
                    var tt = new TranslateTransform();
                    border.RenderTransform = tt;
                    border.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(150)));
                    tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, 10, TimeSpan.FromMilliseconds(150))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
                    });
                }
                border.IsHitTestVisible = false;
                MemoryEngine.ArchiveTopic(_memory, topic);
                SaveMemory();
                if (Motion.Enabled) await Task.Delay(150);
                if (_isExiting || !ContentHost.Children.Contains(border)) return;
                FooterStatusText.Text = $"已归档「{topic.Title}」，可在「已归档」中找回";
                RenderCurrentTab(animateFade: false);
            };
            archiveBtn.Opacity = 0.82;
            border.MouseEnter += (_, _) => archiveBtn.Opacity = 1;
            border.MouseLeave += (_, _) => archiveBtn.Opacity = 0.82;
            rightMeta.Children.Add(archiveBtn);
        }

        Grid.SetColumn(rightMeta, 1);
        header.Children.Add(rightMeta);
        stack.Children.Add(header);

        // Row 2: Clickable Category Pill + Time + Clickable Agent Tags + Clickable Session Count
        var metaRow = new WrapPanel { Margin = new Thickness(0, 0, 0, isFolded ? 2 : 5) };

        var catPill = new Border
        {
            Background = (Brush)FindResource(catBgKey),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(0, 0, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = "点击切换分类（日常工作 / 前沿探索 / 工程开发 / 个人生活）"
        };
        var catInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        catInner.Children.Add(new Ellipse
        {
            Width = 5,
            Height = 5,
            Fill = (Brush)FindResource(catBarKey),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0)
        });
        catInner.Children.Add(new TextBlock
        {
            Text = category,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource(catFgKey)
        });
        catPill.Child = catInner;
        catPill.MouseLeftButtonUp += (_, e) =>
        {
            var nextCat = SessionReader.CycleCategory(ResolveTopicCategory(topic));
            topic.Category = nextCat;
            if (!string.IsNullOrWhiteSpace(topic.TopicId))
                _memory.ManualCategoryOverrides[topic.TopicId] = nextCat;
            SaveMemory();
            FooterStatusText.Text = $"「{topic.Title}」已归类至「{nextCat}」";
            RenderCurrentTab(animateFade: false);
            e.Handled = true;
        };
        statusPill.Margin = new Thickness(0, 0, 6, 2);
        metaRow.Children.Add(statusPill);
        metaRow.Children.Add(catPill);

        metaRow.Children.Add(new TextBlock
        {
            Text = FormatRelativeTime(topic.LastActivity),
            ToolTip = topic.LastActivity.LocalDateTime.ToString("yyyy-MM-dd HH:mm"),
            FontSize = 11.5,
            Foreground = ThemeManager.GetBrush("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 2)
        });

        // Ground displayed sources from actual linked sessions as well so Cage VM badge shows accurately
        var effectiveSources = topic.SessionIds
            .Select(id => _sessions.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase))?.Source)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!)
            .Concat(topic.Sources)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sources = new WrapPanel { Margin = new Thickness(0, 0, 0, 7) };
        foreach (var src in effectiveSources)
        {
            var capturedSrc = src;
            var tag = MakeAgentTag(src, clickable: true);
            tag.ToolTip = $"点击直接打开该话题在 {src} 中的窗口或项目";
            tag.MouseLeftButtonUp += (_, e) =>
            {
                FooterStatusText.Text = AgentLauncher.JumpToTopic(topic, _sessions, preferredSource: capturedSrc);
                e.Handled = true;
            };
            sources.Children.Add(tag);
        }

        if (topic.SessionCount > 0)
        {
            var sessLink = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(3, 1, 3, 1),
                Cursor = Cursors.Hand,
                ToolTip = "查看归属该话题的全部原始会话"
            };
            var sessTxt = new TextBlock
            {
                Text = $"{topic.SessionCount} 会话",
                FontSize = 11.5,
                Foreground = ThemeManager.GetBrush("TextMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            sessLink.Child = sessTxt;
            sessLink.MouseEnter += (_, _) => sessTxt.Foreground = (Brush)FindResource("AccentBrush");
            sessLink.MouseLeave += (_, _) => sessTxt.Foreground = ThemeManager.GetBrush("TextMutedBrush");
            sessLink.MouseLeftButtonUp += (_, e) =>
            {
                if (topic.SessionIds.Count > 0)
                {
                    _topicSessionFilterId = topic.TopicId;
                    TabSessions.IsChecked = true;
                }
                e.Handled = true;
            };
            sessLink.Margin = new Thickness(9, 0, 0, 2);
            metaRow.Children.Add(sessLink);
        }
        if (!topic.TopicId.StartsWith("local-", StringComparison.Ordinal))
        {
            var map = TodoButton("导图", () => OpenTaskMap("topic:" + topic.TopicId));
            map.Foreground = Ink("Accent");
            map.Background = Brushes.Transparent;
            map.ToolTip = "查看这个任务的指令与回复";
            metaRow.Children.Add(map);
        }
        stack.Children.Add(metaRow);
        if (sources.Children.Count > 0) stack.Children.Add(sources);

        // Row 3: Context Summary Lead
        if (!string.IsNullOrWhiteSpace(topic.ContextSummary))
        {
            var leadBorder = new Border
            {
                BorderBrush = (Brush)FindResource("DividerBrush"),
                BorderThickness = new Thickness(2, 0, 0, 0),
                Padding = new Thickness(8, 1, 0, 1),
                Margin = new Thickness(0, 0, 0, isFolded ? 2 : 9)
            };
            leadBorder.Child = new TextBlock
            {
                Text = topic.ContextSummary,
                FontSize = 13,
                LineHeight = 19,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap
            };
            stack.Children.Add(leadBorder);
        }

        if (!isFolded)
        {
            var reviewSessions=topic.SessionIds.Except(_memory.Topics.Concat(_memory.ArchivedTopics)
                .Where(other=>other.TopicId!=topic.TopicId).SelectMany(other=>other.SessionIds));
            AddReview(stack,"topic:"+topic.TopicId,reviewSessions,true);
            var doneItems = topic.DoneItems.Take(5).ToList();
            if (doneItems.Count > 0)
            {
                var doneBox = new Border
                {
                    BorderBrush = Ink("Divider"),
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(0, 9, 0, 0),
                    Margin = new Thickness(0, 0, 0, topic.NextGoals.Count > 0 ? 8 : 0)
                };
                var doneStack = new StackPanel();
                doneStack.Children.Add(new TextBlock
                {
                    Text = "已完成",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("StatusOkBrush"),
                    Margin = new Thickness(2, 0, 0, 4)
                });

                for (int i = 0; i < doneItems.Count; i++)
                {
                    var capturedDone = doneItems[i];
                    DoneSlotAnim? slotAnim = null;
                    animPlan?.DoneSlots.TryGetValue(i, out slotAnim);
                    doneStack.Children.Add(BuildAnimatedDoneRow(
                        capturedDone,
                        slotAnim,
                        staggerIndex: i,
                        onUncheckToTodo: () => ReopenTopicDoneInPlace(border, topic, capturedDone)));
                }

                doneBox.Child = doneStack;
                stack.Children.Add(doneBox);
            }

            var expanded = _expandedGoals.Contains(topic.TopicId);
            var nextGoals = expanded ? topic.NextGoals : topic.NextGoals.Take(4).ToList();
            if (nextGoals.Count > 0)
            {
                var goalBox = new Border
                {
                    BorderBrush = Ink("Divider"),
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Padding = new Thickness(0, 9, 0, 0)
                };
                var goalStack = new StackPanel();
                goalStack.Children.Add(new TextBlock
                {
                    Text = "下一步",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("AccentBrush"),
                    Margin = new Thickness(2, 0, 0, 4)
                });

                for (int g = 0; g < nextGoals.Count; g++)
                {
                    var capturedGoal = nextGoals[g];
                    var row = MakeInteractiveCheckRow(
                        text: capturedGoal,
                        isChecked: false,
                        strikeWhenChecked: false,
                        tooltip: "点击勾选完成，自动上移至已完成",
                        onToggle: () => CompleteTopicGoalInPlace(border, topic, capturedGoal));

                    if (animPlan is not null && animPlan.ReopenedGoalIndices.Contains(g))
                        AttachArrivalGlide(row, fromY: -26, emeraldGlow: false);
                    else if (animPlan is not null && animPlan.FreshGoalIndices.Contains(g))
                        AttachFreshSlideIn(row, delayMs: 40 + g * 35);

                    var goalLine=new DockPanel();
                    var selected=_memory.PriorityLinks.Any(p=>p.UserSelected&&!p.IsCompleted&&p.TopicId==topic.TopicId&&p.BoundGoalText==capturedGoal);
                    var pin=TodoButton(selected?"移出":"＋",()=>TogglePriority(topic,capturedGoal));
                    SetActionIcon(pin, selected ? "M3,8 H13 M8,1 A7,7 0 1,1 7.99,1 Z" : "M2,8 H14 M8,2 V14",
                        selected ? "从优先待办移出" : "加入优先待办");
                    DockPanel.SetDock(pin,Dock.Right);
                    goalLine.Children.Add(pin);
                    goalLine.Children.Add(row);
                    goalStack.Children.Add(goalLine);
                }

                if (topic.NextGoals.Count > 4)
                {
                    var more = new Button
                    {
                        Content = expanded ? "收起" : $"展开其余 {topic.NextGoals.Count - 4} 条",
                        Style = (Style)FindResource("SubtlePillButtonStyle"),
                        HorizontalAlignment = HorizontalAlignment.Left
                    };
                    more.Click += (_, _) =>
                    {
                        if (expanded) _expandedGoals.Remove(topic.TopicId);
                        else _expandedGoals.Add(topic.TopicId);
                        RefreshTopicCardInPlaceIfVisible(topic);
                    };
                    goalStack.Children.Add(more);
                }
                goalBox.Child = goalStack;
                stack.Children.Add(goalBox);
            }
        }

        border.Child = stack;
        return border;
    }

    private UIElement BuildAnimatedDoneRow(string finalDoneText, DoneSlotAnim? anim, int staggerIndex, Action onUncheckToTodo)
    {
        Border MakeInteractiveDone() => MakeInteractiveCheckRow(
            text: finalDoneText,
            isChecked: true,
            strikeWhenChecked: false,
            tooltip: "点击取消勾选，退回下一步目标",
            onToggle: onUncheckToTodo);

        if (!Motion.Enabled || anim is null || anim.Kind == DoneAnimKind.Static)
            return MakeInteractiveDone();

        if (anim.Kind is DoneAnimKind.ManualCheckedArrive or DoneAnimKind.PromotedFromGoal)
        {
            var arrived = MakeInteractiveDone();
            AttachArrivalGlide(arrived, fromY: 8, emeraldGlow: true);
            return arrived;
        }

        if (anim.Kind == DoneAnimKind.ReplacedOutdated && !string.IsNullOrWhiteSpace(anim.SourceOldText))
        {
            var hostGrid = new Grid();

            var oldWrapper = new Grid { Margin = new Thickness(0, 0, 0, 3), IsHitTestVisible = false };
            var oldTranslate = new TranslateTransform(0, 0);
            oldWrapper.RenderTransform = oldTranslate;

            var oldRow = MakeBadgeBulletRow("✓", anim.SourceOldText, isGoal: false);
            oldWrapper.Children.Add(oldRow);

            var strikeScale = new ScaleTransform(0.0, 1.0);
            var strikeLine = new Border
            {
                Height = 1.6,
                CornerRadius = new CornerRadius(0.8),
                Background = (Brush)FindResource("StatusWarnBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(24, 0, 6, 0),
                RenderTransformOrigin = new Point(0.0, 0.5),
                RenderTransform = strikeScale,
                IsHitTestVisible = false
            };
            oldWrapper.Children.Add(strikeLine);

            var newRow = MakeInteractiveDone();
            var newTranslate = new TranslateTransform(0, 10);
            newRow.RenderTransform = newTranslate;
            newRow.Opacity = 0.0;

            hostGrid.Children.Add(oldWrapper);
            hostGrid.Children.Add(newRow);

            hostGrid.Loaded += async (_, _) =>
            {
                int baseDelay = staggerIndex * 130;
                if (baseDelay > 0) await Task.Delay(baseDelay);

                strikeScale.BeginAnimation(ScaleTransform.ScaleXProperty,
                    new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
                oldRow.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(1.0, 0.42, TimeSpan.FromMilliseconds(190)));

                await Task.Delay(200);

                var fadeOut = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(165));
                fadeOut.Completed += (_, _) => oldWrapper.Visibility = Visibility.Collapsed;
                oldWrapper.BeginAnimation(OpacityProperty, fadeOut);
                oldTranslate.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(0, -8, TimeSpan.FromMilliseconds(165)));

                newRow.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(200)));
                newTranslate.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(190))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
            };

            return hostGrid;
        }

        var freshRow = MakeInteractiveDone();
        AttachFreshSlideIn(freshRow, delayMs: 40 + staggerIndex * 35);
        return freshRow;
    }

    private Border MakeInteractiveCheckRow(
        string text,
        bool isChecked,
        bool strikeWhenChecked,
        string tooltip,
        Action onToggle)
    {
        var rowShell = new Border
        {
            CornerRadius = new CornerRadius(6.5),
            Padding = new Thickness(4, 3, 5, 3),
            Margin = new Thickness(0, 0, 0, 2.5),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = tooltip
        };

        rowShell.Focusable = true;
        rowShell.GotKeyboardFocus += (_, _) => rowShell.Background = Ink("AccentSoft");
        rowShell.LostKeyboardFocus += (_, _) => rowShell.Background = Brushes.Transparent;
        System.Windows.Automation.AutomationProperties.SetName(rowShell, $"{tooltip} · {text}");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var boxScale = new ScaleTransform(1.0, 1.0);
        var checkBoxBorder = new Border
        {
            Width = 16.5,
            Height = 16.5,
            CornerRadius = new CornerRadius(5.2),
            BorderThickness = new Thickness(1.3),
            BorderBrush = (Brush)FindResource(isChecked ? "StatusOkBrush" : "GoalBoxBorderBrush"),
            Background = isChecked ? (Brush)FindResource("DoneBadgeBgBrush") : new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = boxScale
        };

        var checkGlyph = new TextBlock
        {
            Text = "✓",
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource(isChecked ? "StatusOkBrush" : "AccentBrush"),
            Opacity = isChecked ? 1.0 : 0.0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        checkBoxBorder.Child = checkGlyph;
        Grid.SetColumn(checkBoxBorder, 0);
        grid.Children.Add(checkBoxBorder);

        var textLayer = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        var body = new TextBlock
        {
            Text = text,
            FontSize = 13,
            LineHeight = 19.6,
            Foreground = ThemeManager.GetBrush(isChecked
                ? (strikeWhenChecked ? "TextMutedBrush" : "TextSecondaryBrush")
                : "TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap
        };
        if (isChecked && strikeWhenChecked)
            body.TextDecorations = TextDecorations.Strikethrough;

        var strikeScale = new ScaleTransform(0.0, 1.0);
        var animatedStrikeBar = new Border
        {
            Height = 1.5,
            CornerRadius = new CornerRadius(0.75),
            Background = (Brush)FindResource("StatusOkBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            RenderTransformOrigin = new Point(0.0, 0.5),
            RenderTransform = strikeScale,
            IsHitTestVisible = false
        };

        textLayer.Children.Add(body);
        textLayer.Children.Add(animatedStrikeBar);
        Grid.SetColumn(textLayer, 1);
        grid.Children.Add(textLayer);

        rowShell.Child = grid;

        bool isAnimating = false;
        rowShell.MouseEnter += (_, _) =>
        {
            if (isAnimating) return;
            rowShell.Background = ThemeManager.GetBrush("SurfaceSubtleBrush");
            if (!isChecked)
            {
                checkBoxBorder.BorderBrush = (Brush)FindResource("StatusOkBrush");
                checkGlyph.Foreground = (Brush)FindResource("StatusOkBrush");
                checkGlyph.Opacity = 0.42;
            }
            else
            {
                checkBoxBorder.BorderBrush = (Brush)FindResource("AccentBrush");
                checkGlyph.Opacity = 0.55;
            }
        };

        rowShell.MouseLeave += (_, _) =>
        {
            if (isAnimating) return;
            rowShell.Background = rowShell.IsKeyboardFocused ? Ink("AccentSoft") : Brushes.Transparent;
            checkBoxBorder.BorderBrush = (Brush)FindResource(isChecked ? "StatusOkBrush" : "GoalBoxBorderBrush");
            checkGlyph.Foreground = (Brush)FindResource(isChecked ? "StatusOkBrush" : "AccentBrush");
            checkGlyph.Opacity = isChecked ? 1.0 : 0.0;
        };

        rowShell.MouseLeftButtonUp += (_, e) => { e.Handled = true; Toggle(); };
        rowShell.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Space or Key.Enter)) return;
            e.Handled = true;
            if (!e.IsRepeat) Toggle();
        };
        void Toggle()
        {
            if (isAnimating) return;
            isAnimating = true;
            onToggle();
            if (!Motion.Enabled) return;

            var ink = (Brush)FindResource(isChecked ? "AccentBrush" : "StatusOkBrush");
            checkBoxBorder.BorderBrush = ink;
            checkBoxBorder.Background = (Brush)FindResource(isChecked ? "GoalBadgeBgBrush" : "DoneBadgeBgBrush");
            checkGlyph.Foreground = ink;
            checkGlyph.Opacity = isChecked ? 0 : 1;
            if (isChecked) body.TextDecorations = null;
            else strikeScale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
            var settle = new DoubleAnimation(.82, 1, TimeSpan.FromMilliseconds(130))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            };
            boxScale.BeginAnimation(ScaleTransform.ScaleXProperty, settle);
            boxScale.BeginAnimation(ScaleTransform.ScaleYProperty, settle);
            rowShell.BeginAnimation(OpacityProperty, new DoubleAnimation(1, .45, TimeSpan.FromMilliseconds(Motion.ToggleMs)));
        }

        return rowShell;
    }

    private static void AttachArrivalGlide(Border row, double fromY, bool emeraldGlow)
    {
        if (!Motion.Enabled) return;
        fromY = Math.Clamp(fromY, -8, 8);
        var tt = row.RenderTransform as TranslateTransform ?? new TranslateTransform();
        tt.Y = fromY;
        row.RenderTransform = tt;
        row.Opacity = 0.0;

        var startColor = emeraldGlow
            ? ThemeManager.Highlight(true, 46)
            : ThemeManager.Highlight(false, 44);
        var endColor = emeraldGlow
            ? ThemeManager.Highlight(true, 0)
            : ThemeManager.Highlight(false, 0);

        row.Loaded += (_, _) =>
        {
            row.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(165)));
            tt.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(fromY, 0.0, TimeSpan.FromMilliseconds(185))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });

            var shimmer = new SolidColorBrush(startColor);
            row.Background = shimmer;
            var fadeBg = new ColorAnimation(endColor, TimeSpan.FromMilliseconds(310));
            fadeBg.Completed += (_, _) => row.Background = Brushes.Transparent;
            shimmer.BeginAnimation(SolidColorBrush.ColorProperty, fadeBg);
        };
    }

    private static void AttachFreshSlideIn(UIElement element, int delayMs)
    {
        if (!Motion.Enabled) return;
        var tt = new TranslateTransform(0, 9);
        element.RenderTransform = tt;
        element.Opacity = 0.0;
        var begin = TimeSpan.FromMilliseconds(delayMs);

        if (element is FrameworkElement fe)
        {
            fe.Loaded += (_, _) =>
            {
                fe.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(167)) { BeginTime = begin });
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(9, 0, TimeSpan.FromMilliseconds(200))
                {
                    BeginTime = begin,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            };
        }
    }

    private Grid MakeBadgeBulletRow(string symbol, string text, bool isGoal)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var circle = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource(isGoal ? "GoalBadgeBgBrush" : "DoneBadgeBgBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0)
        };
        circle.Child = new TextBlock
        {
            Text = symbol,
            FontSize = 9.8,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource(isGoal ? "AccentBrush" : "StatusOkBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(circle, 0);
        grid.Children.Add(circle);

        var body = new TextBlock
        {
            Text = text,
            FontSize = 13,
            LineHeight = 19.8,
            Foreground = (Brush)FindResource(isGoal ? "TextPrimaryBrush" : "TextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetColumn(body, 1);
        grid.Children.Add(body);
        return grid;
    }

    private void AttachHoverGlow(Border card, bool isProminent)
    {
        var normalKey = isProminent ? "FocusCardBorderBrush" : "CardBorderBrush";
        card.MouseEnter += (_, _) => card.BorderBrush = (Brush)FindResource("CardHoverBorderBrush");
        card.MouseLeave += (_, _) => card.BorderBrush = (Brush)FindResource(normalKey);
    }
}
