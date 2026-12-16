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
    private int _shownTopics=16;
    private void RenderTopicsView(Dictionary<string, TopicCardAnimPlan>? animPlans)
    {
        DirectionBar();
        if (_memory.Topics.Count == 0 && _memory.ArchivedTopics.Count == 0)
        {
            ContentHost.Children.Add(MakePriorityStepsCard());
            var loadingText = _isUpdating
                ? "正在自动汇总并收敛最近的跨窗口对话，提炼关键进展与下一步目标…"
                : GeminiClient.HasApiKeyConfigured()
                    ? "点击右上角「同步」可立即生成主线记忆。"
                    : "尚未检测到 GEMINI_API_KEY。下方已展示本地最近活跃会话归类：";
            ContentHost.Children.Add(MakeHeroFocusCard("长期主线记忆", loadingText, Array.Empty<string>()));

            if (_sessions.Count > 0)
                RenderZeroTokenLocalFallback();
            return;
        }

        var metaPills = new List<string>
        {
            $"同步 #{_memory.EvolutionCount}",
            FormatRelativeTime(_memory.UpdatedAt)
        };
        if (_memory.EstimatedTokensSavedToday > 0)
            metaPills.Add($"已省 {FormatCompactNumber(_memory.EstimatedTokensSavedToday)} tok");

        ContentHost.Children.Add(MakeHeroFocusCard(
            "当前核心主线",
            string.IsNullOrWhiteSpace(_memory.CurrentFocus) ? "正在持续追踪你在多个窗口中的推进重心。" : _memory.CurrentFocus,
            metaPills));

        if (_topicCategoryFilter != "已归档")
        {
            ContentHost.Children.Add(MakePriorityStepsCard());
        }

        // Category Filter Bar (全部 | 日常工作 | 前沿探索 | 工程开发 | 个人生活 | 已归档)
        ContentHost.Children.Add(MakeTopicCategoryFilterBar());

        if (_topicCategoryFilter == "已归档")
        {
            var archived = _memory.ArchivedTopics
                .OrderByDescending(t => t.ArchivedAt ?? t.LastActivity)
                .ToList();
            if (archived.Count == 0)
            {
                ContentHost.Children.Add(MakeGlassCard(
                    "暂无已归档任务",
                    "点击任意话题卡片右上角的「归档」即可将已彻底完成的任务移入此处，随时可一键找回恢复。",
                    prominent: false));
                return;
            }

            ContentHost.Children.Add(MakeSectionLabel($"已归档任务 · {archived.Count}"));
            foreach (var item in archived)
                ContentHost.Children.Add(MakeArchivedTopicCard(item));
            return;
        }

        var sortedTopics = _memory.Topics
            .Where(t => _topicCategoryFilter == "全部"
                        || string.Equals(ResolveTopicCategory(t), _topicCategoryFilter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(t => t.LastActivity)
            .ToList();

        if (sortedTopics.Count == 0)
        {
            ContentHost.Children.Add(MakeGlassCard(
                $"「{_topicCategoryFilter}」暂无话题",
                "可点击其他分类标签查看，或在话题卡片上点击分类胶囊随时调整归类。",
                prominent: false));
            return;
        }

        if(sortedTopics.Count>16)
        {
            var more=new Button{Content=_shownTopics>=sortedTopics.Count?"只显示最近 16 项":$"更多话题 · 共 {sortedTopics.Count} 项",
                Style=(Style)FindResource("SubtlePillButtonStyle")};
            int total=sortedTopics.Count;
            more.Click+=(_,_)=>{_shownTopics=_shownTopics>=total?16:_shownTopics+16;RenderCurrentTab(false);};
            ContentHost.Children.Add(more);
            sortedTopics=sortedTopics.Take(_shownTopics).ToList();
        }
        var today = DateTime.Today;
        string? currentBucket = null;

        foreach (var topic in sortedTopics)
        {
            var localDate = topic.LastActivity.LocalDateTime.Date;
            var bucket = localDate >= today
                ? "今日核心话题"
                : localDate == today.AddDays(-1)
                    ? "昨日推进话题"
                    : "近期沉淀话题";

            if (bucket != currentBucket)
            {
                currentBucket = bucket;
                var bucketCount = sortedTopics.Count(t =>
                {
                    var d = t.LastActivity.LocalDateTime.Date;
                    return bucket switch
                    {
                        "今日核心话题" => d >= today,
                        "昨日推进话题" => d == today.AddDays(-1),
                        _ => d < today.AddDays(-1)
                    };
                });
                ContentHost.Children.Add(MakeSectionLabel($"{bucket} · {bucketCount}"));
            }

            TopicCardAnimPlan? plan = null;
            animPlans?.TryGetValue(topic.TopicId, out plan);
            ContentHost.Children.Add(MakeTopicThreadCard(topic, plan));
        }
    }

    private static (string BgKey, string BarKey, string FgKey) GetCategoryBrushKeys(string? category) =>
        category switch
        {
            "日常工作" => ("CatWorkBgBrush", "CatWorkBarBrush", "CatWorkFgBrush"),
            "前沿探索" => ("CatExploreBgBrush", "CatExploreBarBrush", "CatExploreFgBrush"),
            "个人生活" => ("CatLifeBgBrush", "CatLifeBarBrush", "CatLifeFgBrush"),
            _ => ("CatEngBgBrush", "CatEngBarBrush", "CatEngFgBrush")
        };

    private string ResolveTopicCategory(TopicThread topic)
    {
        if (_memory.ManualCategoryOverrides.TryGetValue(topic.TopicId, out var manual) && !string.IsNullOrWhiteSpace(manual))
            return SessionReader.NormalizeCategory(manual, topic.Title, topic.ContextSummary);
        if (!string.IsNullOrWhiteSpace(topic.Category) && Array.IndexOf(SessionReader.AllCategories, topic.Category) >= 0)
            return topic.Category;
        topic.Category = SessionReader.InferCategory(topic.Title, topic.ContextSummary, string.Join(" ", topic.NextGoals));
        return topic.Category;
    }

    private WrapPanel MakeTopicCategoryFilterBar()
    {
        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var options = new[] { "全部", "日常工作", "前沿探索", "工程开发", "个人生活", "已归档" };
        foreach (var opt in options)
        {
            int count = opt switch
            {
                "全部" => _memory.Topics.Count,
                "已归档" => _memory.ArchivedTopics.Count,
                _ => _memory.Topics.Count(t => string.Equals(ResolveTopicCategory(t), opt, StringComparison.OrdinalIgnoreCase))
            };
            bool active = _topicCategoryFilter == opt;

            var inner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (opt is not ("全部" or "已归档"))
            {
                var (_, barKey, _) = GetCategoryBrushKeys(opt);
                inner.Children.Add(new Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Fill = (Brush)FindResource(barKey),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 5, 0)
                });
            }
            inner.Children.Add(new TextBlock
            {
                Text = count > 0 ? $"{opt} {count}" : opt,
                FontSize = 11,
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal
            });

            Brush bg, fg;
            if (active && opt is not ("全部" or "已归档"))
            {
                var (bgKey, _, fgKey) = GetCategoryBrushKeys(opt);
                bg = (Brush)FindResource(bgKey);
                fg = (Brush)FindResource(fgKey);
            }
            else if (opt == "已归档" && !active)
            {
                bg = ThemeManager.GetBrush("SurfaceSubtleBrush");
                fg = ThemeManager.GetBrush("TextMutedBrush");
            }
            else
            {
                bg = ThemeManager.GetBrush(active ? "AccentSoftBrush" : "SurfaceSubtleBrush");
                fg = (Brush)FindResource(active ? "AccentBrush" : "TextSecondaryBrush");
            }

            var btn = new Button
            {
                Content = inner,
                Style = (Style)FindResource("SubtlePillButtonStyle"),
                Padding = new Thickness(8, 3.5, 8, 3.5),
                Margin = new Thickness(0, 0, 5, 4),
                Background = bg,
                Foreground = fg
            };
            var captured = opt;
            btn.Click += (_, _) =>
            {
                _topicCategoryFilter = captured;
                RenderCurrentTab(animateFade: false);
            };
            bar.Children.Add(btn);
        }
        return bar;
    }

    private Border MakeArchivedTopicCard(TopicThread topic)
    {
        var category = ResolveTopicCategory(topic);
        var (catBgKey, catBarKey, catFgKey) = GetCategoryBrushKeys(category);

        var border = new Border
        {
            Background = ThemeManager.GetBrush("CardBgBrush"),
            BorderBrush = (Brush)FindResource("DividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12.5),
            Padding = new Thickness(13, 11, 13, 11),
            Margin = new Thickness(0, 0, 0, 9),
            Opacity = 0.90
        };
        AttachHoverGlow(border, isProminent: false);

        var outerGrid = new Grid();
        outerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3.5) });
        outerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftBar = new Border
        {
            CornerRadius = new CornerRadius(2),
            Margin = new Thickness(0, 2, 0, 2),
            Background = (Brush)FindResource(catBarKey),
            Opacity = 0.45
        };
        Grid.SetColumn(leftBar, 0);
        outerGrid.Children.Add(leftBar);

        var stack = new StackPanel { Margin = new Thickness(11, 0, 0, 0) };
        Grid.SetColumn(stack, 1);
        outerGrid.Children.Add(stack);

        var header = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleBlock = new TextBlock
        {
            Text = topic.Title,
            FontFamily = (FontFamily)FindResource("DisplayFont"),
            FontSize = 13.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(titleBlock, 0);
        header.Children.Add(titleBlock);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };

        var restoreBtn = new Border
        {
            Background = (Brush)FindResource("AccentSoftBrush"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(7.5, 2.5, 7.5, 2.5),
            Margin = new Thickness(0, 0, 5, 0),
            Cursor = Cursors.Hand,
            ToolTip = "恢复到活跃主线话题"
        };
        restoreBtn.Child = new TextBlock
        {
            Text = "↩ 恢复",
            FontSize = 10.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("AccentBrush")
        };
        restoreBtn.MouseLeftButtonUp += (_, e) =>
        {
            MemoryEngine.RestoreArchivedTopic(_memory, topic);
            SaveMemory();
            FooterStatusText.Text = $"已恢复话题「{topic.Title}」到主线列表";
            if (_memory.ArchivedTopics.Count == 0)
                _topicCategoryFilter = "全部";
            RenderCurrentTab(animateFade: true);
            e.Handled = true;
        };
        actions.Children.Add(restoreBtn);

        var delBtn = new Border
        {
            Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6.5, 2.5, 6.5, 2.5),
            Cursor = Cursors.Hand,
            ToolTip = "从归档中永久删除"
        };
        delBtn.Child = new TextBlock
        {
            Text = "删除",
            FontSize = 10.2,
            Foreground = ThemeManager.GetBrush("TextMutedBrush")
        };
        delBtn.MouseLeftButtonUp += (_, e) =>
        {
            MemoryEngine.DeleteArchivedTopicPermanently(_memory, topic);
            SaveMemory();
            FooterStatusText.Text = $"已永久删除归档「{topic.Title}」";
            RenderCurrentTab(animateFade: false);
            e.Handled = true;
        };
        actions.Children.Add(delBtn);

        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        stack.Children.Add(header);

        var meta = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var catPill = new Border
        {
            Background = (Brush)FindResource(catBgKey),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(0, 0, 6, 2)
        };
        catPill.Child = new TextBlock
        {
            Text = category,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource(catFgKey)
        };
        meta.Children.Add(catPill);

        var archivedTime = topic.ArchivedAt ?? topic.LastActivity;
        meta.Children.Add(new TextBlock
        {
            Text = $"归档于 {archivedTime.LocalDateTime:MM-dd HH:mm}",
            FontSize = 10.5,
            Foreground = ThemeManager.GetBrush("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(meta);

        if (!string.IsNullOrWhiteSpace(topic.ContextSummary))
        {
            stack.Children.Add(new TextBlock
            {
                Text = topic.ContextSummary,
                FontSize = 12,
                LineHeight = 18.5,
                Foreground = ThemeManager.GetBrush("TextMutedBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, topic.DoneItems.Count > 0 ? 6 : 0)
            });
        }

        if (topic.DoneItems.Count > 0)
        {
            foreach (var done in topic.DoneItems.Take(3))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = $"✓  {done}",
                    FontSize = 11.6,
                    LineHeight = 18,
                    Foreground = ThemeManager.GetBrush("TextMutedBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 0, 0, 2.5)
                });
            }
        }

        border.Child = outerGrid;
        return border;
    }
}
