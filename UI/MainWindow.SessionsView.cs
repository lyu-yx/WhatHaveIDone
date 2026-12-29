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
    // ==================== TIMELINE & RAW SESSIONS VIEWS ====================

    private void RenderTimelineView()
    {
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var scope in new[] { "近3小时", "今日", "近7天" })
        {
            var btn = new Button
            {
                Content = scope,
                Style = (Style)FindResource("SubtlePillButtonStyle"),
                Margin = new Thickness(0, 0, 5, 0),
                Background = _timelineScope == scope
                    ? (Brush)FindResource("AccentSoftBrush")
                    : ThemeManager.GetBrush("SurfaceSubtleBrush"),
                Foreground = _timelineScope == scope
                    ? (Brush)FindResource("AccentBrush")
                    : (Brush)FindResource("TextPrimaryBrush")
            };
            var captured = scope;
            btn.Click += (_, _) => { _timelineScope = captured; RenderCurrentTab(animateFade: true); };
            left.Children.Add(btn);
        }

        var runScopeBtn = new Button
        {
            Content = $"同步{_timelineScope}",
            Style = (Style)FindResource("SubtlePillButtonStyle"),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        runScopeBtn.Click += async (_, _) =>
        {
            var span = _timelineScope switch
            {
                "近3小时" => TimeSpan.FromHours(3),
                "今日" => TimeSpan.FromHours(24),
                _ => TimeSpan.FromDays(7)
            };
            await RunUnifiedSyncAsync(automatic: false, scopeLabel: $"{_timelineScope}时间复盘", scopeWindow: span);
        };

        DockPanel.SetDock(runScopeBtn, Dock.Right);
        bar.Children.Add(runScopeBtn);
        bar.Children.Add(left);
        ContentHost.Children.Add(bar);

        ContentHost.Children.Add(MakeGlassCard(
            "小时级近期进展",
            string.IsNullOrWhiteSpace(_memory.HourlySummary) ? "随着会话推进将自动生成小时级进展复盘。" : _memory.HourlySummary,
            prominent: true));

        ContentHost.Children.Add(MakeGlassCard(
            "今日与近期整体脉络",
            string.IsNullOrWhiteSpace(_memory.DailySummary) ? "随着会话推进将自动生成天级整体脉络。" : _memory.DailySummary,
            prominent: false));

        var window = _timelineScope switch
        {
            "近3小时" => TimeSpan.FromHours(3),
            "今日" => TimeSpan.FromHours(24),
            _ => TimeSpan.FromDays(7)
        };
        var windowTopics = _memory.Topics
            .Where(t => (DateTimeOffset.Now - t.LastActivity) <= window)
            .OrderByDescending(t => t.LastActivity)
            .ToList();

        ContentHost.Children.Add(MakeSectionLabel($"{_timelineScope}活跃话题 · {windowTopics.Count}"));
        if (windowTopics.Count == 0)
        {
            ContentHost.Children.Add(MakeGlassCard("该时段暂无活跃话题", "可切换至近7天查看更早工作记录。", false));
        }
        else
        {
            foreach (var t in windowTopics)
                ContentHost.Children.Add(MakeTopicThreadCard(t, animPlan: null));
        }
    }

    private void RenderSessionsView()
    {
        var filterRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        var filterSources = _sessions.Any(s => s.Source == "Claude · Cage")
            ? new[] { "全部", "Claude Code", "Claude · Cage", "Codex", "Antigravity" }
            : new[] { "全部", "Claude Code", "Codex", "Antigravity" };

        foreach (var name in filterSources)
        {
            var count = name == "全部" ? _sessions.Count : _sessions.Count(s => s.Source == name);
            var shortLabel = name switch
            {
                "Claude Code" => "Claude",
                "Claude · Cage" => "Cage",
                _ => name
            };
            bool selected = _topicSessionFilterId is null && _sessionFilter == name;
            var chip = new Button
            {
                Content = $"{shortLabel} · {count}",
                Style = (Style)FindResource("SubtlePillButtonStyle"),
                Margin = new Thickness(0, 0, 5, 5),
                Background = selected
                    ? (Brush)FindResource("AccentSoftBrush")
                    : ThemeManager.GetBrush("SurfaceSubtleBrush"),
                Foreground = selected
                    ? (Brush)FindResource("AccentBrush")
                    : (Brush)FindResource("TextPrimaryBrush")
            };
            var captured = name;
            chip.Click += (_, _) =>
            {
                _topicSessionFilterId = null;
                _sessionFilter = captured;
                RenderCurrentTab(animateFade: false);
            };
            filterRow.Children.Add(chip);
        }

        if (!string.IsNullOrWhiteSpace(_topicSessionFilterId))
        {
            var clearTopicChip = new Button
            {
                Content = "× 清除话题筛选",
                Style = (Style)FindResource("SubtlePillButtonStyle"),
                Margin = new Thickness(0, 0, 5, 5),
                Background = (Brush)FindResource("AccentSoftBrush"),
                Foreground = (Brush)FindResource("AccentBrush")
            };
            clearTopicChip.Click += (_, _) =>
            {
                _topicSessionFilterId = null;
                RenderCurrentTab(animateFade: false);
            };
            filterRow.Children.Add(clearTopicChip);
        }

        ContentHost.Children.Add(filterRow);

        var searchBorder = new Border
        {
            Background = ThemeManager.GetBrush("CardBgBrush"),
            BorderBrush = (Brush)FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 0, 0, 9)
        };
        var searchBox = new TextBox
        {
            Text = _sessionSearch,
            Background = Brushes.Transparent,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            CaretBrush = (Brush)FindResource("AccentBrush"),
            BorderThickness = new Thickness(0),
            FontSize = 13,
            ToolTip = "搜索会话标题、项目或内容"
        };
        var searchGrid = new Grid();
        var hint = new TextBlock
        {
            Text = "搜索标题、项目或对话片段…", VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeManager.GetBrush("TextMutedBrush"), FontSize = 12,
            Margin = new Thickness(23, 0, 22, 0), IsHitTestVisible = false
        };
        var clear = new Button
        {
            Style = (Style)FindResource("HeaderIconButtonStyle"), Content = "×", FontSize = 16,
            HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "清空搜索", Width = 22, Height = 22
        };
        clear.Click += (_, _) => { searchBox.Clear(); searchBox.Focus(); };
        searchBox.Margin = new Thickness(21, 0, 24, 0);
        searchBox.VerticalContentAlignment = VerticalAlignment.Center;
        searchGrid.Children.Add(new TextBlock
        {
            FontFamily = new FontFamily("Segoe MDL2 Assets"), Text = "\uE721",
            Foreground = ThemeManager.GetBrush("TextMutedBrush"), VerticalAlignment = VerticalAlignment.Center
        });
        searchGrid.Children.Add(searchBox);
        searchGrid.Children.Add(hint);
        searchGrid.Children.Add(clear);
        void RefreshSearch()
        {
            hint.Visibility = searchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            clear.Visibility = searchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        RefreshSearch();
        searchBox.TextChanged += (_, _) =>
        {
            RefreshSearch();
            _sessionSearch = searchBox.Text;
            RenderSessionListItems();
        };
        searchBorder.Child = searchGrid;
        ContentHost.Children.Add(searchBorder);

        var listHost = new StackPanel { Name = "SessionListHost" };
        ContentHost.Children.Add(listHost);
        PopulateSessionList(listHost);
    }

    private void RenderSessionListItems()
    {
        foreach (var child in ContentHost.Children)
        {
            if (child is StackPanel sp && sp.Name == "SessionListHost")
            {
                PopulateSessionList(sp);
                return;
            }
        }
    }

    private void PopulateSessionList(StackPanel host)
    {
        host.Children.Clear();
        IEnumerable<SessionRecord> query = _sessions;

        if (!string.IsNullOrWhiteSpace(_topicSessionFilterId))
        {
            var matchedTopic = _memory.Topics.FirstOrDefault(t => string.Equals(t.TopicId, _topicSessionFilterId, StringComparison.OrdinalIgnoreCase));
            if (matchedTopic is not null)
            {
                var idSet = new HashSet<string>(matchedTopic.SessionIds, StringComparer.OrdinalIgnoreCase);
                query = query.Where(s => AgentLauncher.MatchesAnyTopicSessionId(s, idSet));
            }
        }
        else if (_sessionFilter != "全部")
        {
            query = query.Where(s => s.Source == _sessionFilter);
        }

        if (!string.IsNullOrWhiteSpace(_sessionSearch))
        {
            var q = _sessionSearch.Trim();
            query = query.Where(s =>
                s.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.ProjectName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.RecentSnippet.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var items = query.Take(50).ToList();
        if (items.Count == 0)
        {
            host.Children.Add(string.IsNullOrWhiteSpace(_sessionSearch)
                ? MakeGlassCard("还没有会话", "检查上方的来源是否启用，或在设置中重新扫描。", false)
                : MakeGlassCard("没有搜索结果", "试试更短的关键词，或切换到全部来源。", false));
            return;
        }

        var ids = items.Select(s => s.Id).ToHashSet();
        var reports = WorkHandoff.Latest(_memory.Work, _memory.Work.Core.Where(r => ids.Contains(r.Session)))
            .ToDictionary(r => r.SessionId);
        foreach (var session in items)
            host.Children.Add(MakeRawSessionCard(session, reports.GetValueOrDefault(session.Id)));
    }

    private UIElement MakeSectionLabel(string text) =>
        new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeManager.GetBrush("TextMutedBrush"),
            Margin = new Thickness(3, 4, 0, 7)
        };

    private Border MakeGlassCard(string heading, string body, bool prominent, string? footerMeta = null)
    {
        var border = new Border
        {
            Background = ThemeManager.GetBrush(prominent ? "FocusCardBgBrush" : "CardBgBrush"),
            BorderBrush = (Brush)FindResource(prominent ? "FocusCardBorderBrush" : "CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12.5),
            Padding = new Thickness(13, 11, 13, 11),
            Margin = new Thickness(0, 0, 0, 9)
        };
        AttachHoverGlow(border, prominent);

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = heading,
            FontFamily = (FontFamily)FindResource("DisplayFont"),
            FontSize = prominent ? 12.6 : 11.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("AccentBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 5)
        });

        stack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(body) ? "暂无内容" : body,
            FontSize = prominent ? 13.1 : 12.4,
            LineHeight = prominent ? 21 : 19.8,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap
        });

        if (!string.IsNullOrWhiteSpace(footerMeta))
        {
            stack.Children.Add(new TextBlock
            {
                Text = footerMeta,
                FontSize = 11.5,
                Foreground = ThemeManager.GetBrush("TextMutedBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            });
        }

        border.Child = stack;
        return border;
    }

    private Border MakeRawSessionCard(SessionRecord session, WorkHandoff? report)
    {
        var border = new Border
        {
            Background = ThemeManager.GetBrush("CardBgBrush"),
            BorderBrush = (Brush)FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(11.5, 9.5, 11.5, 9.5),
            Margin = new Thickness(0, 0, 0, 7.5),
            Cursor = Cursors.Hand,
            ToolTip = $"点击直接跳转至 {session.Source} 窗口或恢复会话\n工作区：{session.ProjectName}"
        };
        AttachHoverGlow(border, isProminent: false);

        // Primary card click -> Jump directly to the corresponding Coding Agent / Session!
        border.MouseLeftButtonUp += (_, _) =>
        {
            FooterStatusText.Text = AgentLauncher.JumpToSession(session);
        };

        var stack = new StackPanel();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };

        var rightControls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(rightControls, Dock.Right);

        if (!string.IsNullOrWhiteSpace(session.WorkingDirectory) && Directory.Exists(session.WorkingDirectory))
        {
            var folderBtn = new Border
            {
                Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
                CornerRadius = new CornerRadius(4.5),
                Padding = new Thickness(5.5, 1, 5.5, 1),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand,
                ToolTip = $"在资源管理器中打开目录\n{session.WorkingDirectory}"
            };
            folderBtn.Child = new TextBlock
            {
                Text = "目录",
                FontSize = 12,
                Foreground = (Brush)FindResource("TextSecondaryBrush")
            };
            folderBtn.MouseEnter += (_, _) => folderBtn.Background = (Brush)FindResource("SurfaceHoverBrush");
            folderBtn.MouseLeave += (_, _) => folderBtn.Background = ThemeManager.GetBrush("SurfaceSubtleBrush");
            folderBtn.MouseLeftButtonUp += (_, e) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{session.WorkingDirectory}\"") { UseShellExecute = true });
                    FooterStatusText.Text = $"已打开目录：{session.ProjectName}";
                }
                catch { }
                e.Handled = true;
            };
            rightControls.Children.Add(folderBtn);
        }

        if (!session.IsIndexOnly)
        {
            var map = TodoButton("导图", () => OpenTaskMap(TaskMap.ForSession(_memory, session)));
            map.Margin = new Thickness(0, 0, 6, 0);
            rightControls.Children.Add(map);
        }

        rightControls.Children.Add(new TextBlock
        {
            Text = $"↗ {FormatRelativeTime(session.LastActivity)}",
            FontSize = 11.5,
            Foreground = (Brush)FindResource("AccentBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        top.Children.Add(rightControls);

        var leftTags = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        leftTags.Children.Add(MakeAgentTag(session.Source));

        if (!string.IsNullOrWhiteSpace(session.ProjectName)
            && !session.ProjectName.Equals(session.Source, StringComparison.OrdinalIgnoreCase)
            && !SessionReader.IsNoisyFolderName(session.ProjectName))
        {
            var projPill = new Border
            {
                Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
                CornerRadius = new CornerRadius(4.5),
                Padding = new Thickness(5.5, 1, 5.5, 1),
                Margin = new Thickness(0, 0, 5, 2)
            };
            projPill.Child = new TextBlock
            {
                Text = session.ProjectName,
                FontSize = 11.5,
                Foreground = (Brush)FindResource("TextSecondaryBrush")
            };
            leftTags.Children.Add(projPill);
        }

        var matchedTopics = _memory.Topics
            .Where(t => t.SessionIds.Contains(session.Id, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (_memory.SyncedSessions.TryGetValue(session.Id, out var cur))
        {
            foreach (var tid in MemoryEngine.GetCursorTopicIds(cur))
            {
                var t = _memory.Topics.FirstOrDefault(x => string.Equals(x.TopicId, tid, StringComparison.OrdinalIgnoreCase));
                if (t is not null && !matchedTopics.Contains(t))
                    matchedTopics.Add(t);
            }
        }
        foreach (var matchedTopic in matchedTopics.Take(3))
        {
            var topicPill = new Border
            {
                Background = (Brush)FindResource("AccentSoftBrush"),
                CornerRadius = new CornerRadius(4.5),
                Padding = new Thickness(5.5, 1, 5.5, 1),
                Margin = new Thickness(0, 0, 5, 2)
            };
            topicPill.Child = new TextBlock
            {
                Text = matchedTopic.Title,
                FontSize = 11.5,
                Foreground = (Brush)FindResource("AccentBrush")
            };
            leftTags.Children.Add(topicPill);
        }
        top.Children.Add(leftTags);
        stack.Children.Add(top);

        stack.Children.Add(new TextBlock
        {
            Text = session.Title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 3)
        });

        if (report != null)
        {
            var summary = ReadText(ShortLine(report.Result, 78), 12.5, "TextSecondary");
            summary.ToolTip = report.Line;
            summary.Margin = new Thickness(0, 2, 0, 6);
            stack.Children.Add(summary);
        }
        var footer = session.IsIndexOnly
            ? $"归档索引 · {session.LastActivity.LocalDateTime:yyyy-MM-dd HH:mm}"
            : $"{session.UserMessageCount} 轮交互 · {session.LastActivity.LocalDateTime:MM-dd HH:mm}";
        stack.Children.Add(new TextBlock
        {
            Text = footer,
            FontSize = 11.5,
            Foreground = ThemeManager.GetBrush("TextMutedBrush")
        });

        border.Child = stack;
        return border;
    }

    private static Border MakeAgentTag(string source, bool clickable = false)
    {
        var label = source.Replace("Claude Code", "Claude").Replace("Claude · Cage", "Cage");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new ClientIcon { Client = source, Margin = new Thickness(0, 0, 5, 0) });
        row.Children.Add(new TextBlock
        {
            Text = clickable ? $"{label} ↗" : label, FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 98,
            VerticalAlignment = VerticalAlignment.Center, Foreground = Ink("TextSecondary")
        });
        var tag = new Border
        {
            Background = Ink("SurfaceSubtle"), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(0, 0, 5, 2),
            VerticalAlignment = VerticalAlignment.Center, Child = row, ToolTip = source
        };
        if (clickable)
        {
            tag.Cursor = Cursors.Hand;
            tag.MouseEnter += (_, _) => tag.Background = Ink("SurfaceHover");
            tag.MouseLeave += (_, _) => tag.Background = Ink("SurfaceSubtle");
        }
        return tag;
    }

    private static string FormatRelativeTime(DateTimeOffset when)
    {
        if (when == DateTimeOffset.MinValue) return "刚刚";
        var span = DateTimeOffset.Now - when;
        if (span.TotalMinutes < 2) return "刚刚";
        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} 分钟前";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours} 小时前";
        if (span.TotalDays < 2) return "昨天";
        if (span.TotalDays < 7) return $"{(int)span.TotalDays} 天前";
        return when.LocalDateTime.ToString("MM-dd");
    }

    private static string FormatCompactNumber(int n) =>
        n >= 1000 ? $"{n / 1000.0:0.0}k" : n.ToString();
}
