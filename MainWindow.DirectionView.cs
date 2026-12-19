using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using IOPath = System.IO.Path;

namespace WhatHaveIDone;

public partial class MainWindow
{
    private bool _dreamRunning;
    private DateTimeOffset _nextDreamCheck;

    // 4-Tier Memory Pyramid inside the Sidebar's 「记忆」 Tab (Top-Down L4 -> L3 -> L2 -> L1):
    //   0 = L4 个人偏好（最精简 · 跨端个人习惯与规则 · 可分发到各 Agent 并由各 Agent 总结回写）
    //   1 = L3 场景共识（跨任务 · 长期方向档案、跨任务锁定约定、Dreaming 待审建议与交接简报）
    //   2 = L2 任务记忆（单任务 · 任务级已确认结论与自动提炼要点，支持一键升格为 L4）
    //   3 = L1 原始会话（最全量 · 各 Agent 原始对话记录与 0 Token 原文秒搜，支持提炼至 L2/L4）
    private int _coreSubTab;
    private bool _pyramidCollapsed;
    private string _coreSearch = "";
    private int _corePage;
    private int _l2FilterMode; // 0 = 全部, 1 = 已确认, 2 = 自动提炼
    private bool _showHistory;
    private bool _showRetiredInCore;
    private bool _addingPreference;
    private bool _addingPersonalMemory;
    private bool _addingDirection;
    private string? _editingPrefId;
    private string? _editingMemoryId;
    private string _newPrefCategory = "工作习惯";
    private readonly HashSet<string> _expandedEvidenceIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expandedDirectionIds = new(StringComparer.OrdinalIgnoreCase);
    private const int CorePageSize = 8;

    private static readonly string[] PreferenceCategories = ["工作习惯", "编码风格", "工具与算力", "沟通偏好"];

    private void RenderCoreMemoryView()
    {
        var work = _memory.Work;
        var enabled = EnabledSources();
        var allInstructions = work.Core
            .Where(x => enabled.Contains(x.Agent.Contains("Cage") ? "Claude Code" : x.Agent)
                        && !x.Sources.Any(work.Forgotten.Contains))
            .ToArray();

        var l2AllCards = PersonalMemory.Load(DataDir, work)
            .Concat(CoreDigest.Build(work, allInstructions))
            .ToList();

        int l4ActiveCount = work.Preferences.Count(p => p.Enabled && p.State!=PreferenceState.Retired && !string.IsNullOrWhiteSpace(p.Title));
        int l3SceneCount = work.Directions.Count(d=>!d.Dormant);
        int l3NoteCount = work.Notes.Count(n => !n.Revoked) + work.Facts.Count;
        int l3PendingCount = work.Pending.Count;
        int l2Count = l2AllCards.Count;
        int l1SessionCount = _sessions.Count;
        int l1RawCount = allInstructions.Length;

        // 1. Visual 4-Layer Tapering Pyramid (L4 -> L3 -> L2 -> L1)
        ContentHost.Children.Add(MakeMemoryPyramidCard(
            l4ActiveCount, l3SceneCount, l3NoteCount, l3PendingCount,
            l2Count, l1SessionCount, l1RawCount));

        // 2. Render Selected Layer Content (Top-Down: L4 -> L3 -> L2 -> L1)
        switch (_coreSubTab)
        {
            case 0:
                RenderL4PersonalPreferences(work, l2AllCards);
                break;
            case 1:
                RenderL3SceneConsensus(work, enabled);
                break;
            case 2:
                RenderL2TaskMemory(l2AllCards, work);
                break;
            default:
                RenderL1RawSessions(allInstructions, work);
                break;
        }
    }

    // ==================== VISUAL 4-LAYER MEMORY PYRAMID (L4 -> L3 -> L2 -> L1) ====================

    private Border MakeMemoryPyramidCard(
        int l4Count, int l3Scenes, int l3Notes, int l3Pending,
        int l2Count, int l1Sessions, int l1Raw)
    {
        var card = new Border
        {
            Background = ThemeManager.GetBrush("CardBgBrush"),
            BorderBrush = ThemeManager.GetBrush("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = new Thickness(0, 0, 0, 9)
        };

        var root = new StackPanel();

        // Compact header with collapse/expand visual toggle
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, _pyramidCollapsed ? 6 : 8) };
        var toggleBtn = MakeTinyCardAction(_pyramidCollapsed ? "展开金字塔" : "收起图示", () =>
        {
            _pyramidCollapsed = !_pyramidCollapsed;
            RenderCurrentTab(animateFade: false);
        });
        DockPanel.SetDock(toggleBtn, Dock.Right);
        head.Children.Add(toggleBtn);

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = "记忆分层",
            FontFamily = (FontFamily)FindResource("DisplayFont"),
            FontSize = 12.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = "  逐层浓缩 · 顶层跨端分发",
            FontSize = 10.2,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        head.Children.Add(titleStack);
        root.Children.Add(head);

        if (_pyramidCollapsed)
        {
            // Ultra-compact 1-row L4 -> L3 -> L2 -> L1 switcher when visual is collapsed
            var row = new WrapPanel();
            row.Children.Add(MakeLayerPill("L4", $"个人偏好 {l4Count}", "CatWorkBarBrush", "CatWorkBgBrush", _coreSubTab == 0,
                () => SwitchMemoryLayer(0)));
            row.Children.Add(MakeLayerPill("L3", l3Pending > 0 ? $"场景共识·{l3Pending}待审" : $"场景共识 {l3Scenes}",
                "CatExploreBarBrush", "CatExploreBgBrush", _coreSubTab == 1, () => SwitchMemoryLayer(1)));
            row.Children.Add(MakeLayerPill("L2", $"任务记忆 {l2Count}", "AccentBrush", "AccentSoftBrush", _coreSubTab == 2,
                () => SwitchMemoryLayer(2)));
            row.Children.Add(MakeLayerPill("L1", $"原始会话 {l1Raw}", "CatEngBarBrush", "CatEngBgBrush", _coreSubTab == 3,
                () => SwitchMemoryLayer(3)));
            root.Children.Add(row);
            card.Child = root;
            return card;
        }

        // 4 Centered Tapering Pyramid Tiers (Apex L4 = 66% -> L3 = 77% -> L2 = 88% -> Base L1 = 100%)
        var pyramidStack = new StackPanel();

        pyramidStack.Children.Add(MakePyramidTierRow(
            widthRatio: 0.66,
            tierCode: "L4",
            name: "个人偏好",
            metric: $"{l4Count} 条 · ⇄",
            tooltip: "L4 个人偏好（最精简 · 跨端分发 & AI 共建）：跨所有 Agent 生效的习惯、风格与默认规则",
            barBrushKey: "CatWorkBarBrush",
            softBgKey: "CatWorkBgBrush",
            fgKey: "CatWorkFgBrush",
            active: _coreSubTab == 0,
            onClick: () => SwitchMemoryLayer(0)));

        pyramidStack.Children.Add(MakePyramidTierRow(
            widthRatio: 0.77,
            tierCode: "L3",
            name: "场景共识",
            metric: l3Pending > 0 ? $"{l3Scenes} 场景 · {l3Pending} 待审" : $"{l3Scenes} 场景 · {l3Notes} 共识",
            tooltip: "L3 场景共识（跨任务沉淀）：长期项目方向、跨任务约定与交接简报",
            barBrushKey: "CatExploreBarBrush",
            softBgKey: "CatExploreBgBrush",
            fgKey: "CatExploreFgBrush",
            active: _coreSubTab == 1,
            onClick: () => SwitchMemoryLayer(1)));

        pyramidStack.Children.Add(MakePyramidTierRow(
            widthRatio: 0.88,
            tierCode: "L2",
            name: "任务记忆",
            metric: $"{l2Count} 条结论",
            tooltip: "L2 任务记忆（单任务结论）：具体任务下的关键结论、确认要点与本地提炼卡片",
            barBrushKey: "AccentBrush",
            softBgKey: "AccentSoftBrush",
            fgKey: "AccentBrush",
            active: _coreSubTab == 2,
            onClick: () => SwitchMemoryLayer(2)));

        pyramidStack.Children.Add(MakePyramidTierRow(
            widthRatio: 1.00,
            tierCode: "L1",
            name: "原始会话",
            metric: $"{l1Sessions} 会话 · {l1Raw} 句",
            tooltip: "L1 原始会话（全量底层记录）：Claude Code / Cage / Codex / Antigravity 原始对话与 0 Token 原文秒搜",
            barBrushKey: "CatEngBarBrush",
            softBgKey: "CatEngBgBrush",
            fgKey: "CatEngFgBrush",
            active: _coreSubTab == 3,
            onClick: () => SwitchMemoryLayer(3)));

        root.Children.Add(pyramidStack);

        // Distillation ratio footer visually reinforcing 逐层递减
        var ratioBar = new Border
        {
            Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(0, 6, 0, 0)
        };
        ratioBar.Child = new TextBlock
        {
            Text = $"浓缩路径  L1 {l1Raw} 句 → L2 {l2Count} 条 → L3 {l3Scenes} 场景 → L4 {l4Count} 条偏好",
            FontSize = 10.1,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        root.Children.Add(ratioBar);

        card.Child = root;
        return card;
    }

    private Grid MakePyramidTierRow(
        double widthRatio,
        string tierCode,
        string name,
        string metric,
        string tooltip,
        string barBrushKey,
        string softBgKey,
        string fgKey,
        bool active,
        Action onClick)
    {
        double side = Math.Max(0, (1.0 - widthRatio) / 2.0);

        var rowGrid = new Grid { Margin = new Thickness(0, 0, 0, 4.5) };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(side, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widthRatio, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(side, GridUnitType.Star) });

        var tierBorder = new Border
        {
            Background = ThemeManager.GetBrush(active ? softBgKey : "SurfaceSubtleBrush"),
            BorderBrush = (Brush)FindResource(active ? barBrushKey : "DividerBrush"),
            BorderThickness = new Thickness(active ? 1.4 : 1),
            CornerRadius = new CornerRadius(8.5),
            Padding = new Thickness(8.5, 5.5, 8.5, 5.5),
            Cursor = Cursors.Hand,
            ToolTip = tooltip
        };

        var inner = new DockPanel { LastChildFill = true };

        var metricText = new TextBlock
        {
            Text = metric,
            FontSize = 10.3,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = (Brush)FindResource(active ? fgKey : "TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        };
        DockPanel.SetDock(metricText, Dock.Right);
        inner.Children.Add(metricText);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        var badge = new Border
        {
            Background = (Brush)FindResource(barBrushKey),
            CornerRadius = new CornerRadius(4.5),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(0, 0, 6, 0),
            Opacity = active ? 0.96 : 0.72
        };
        badge.Child = new TextBlock
        {
            Text = tierCode,
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White
        };
        left.Children.Add(badge);

        left.Children.Add(new TextBlock
        {
            Text = name,
            FontFamily = (FontFamily)FindResource("DisplayFont"),
            FontSize = 11.7,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium,
            Foreground = (Brush)FindResource(active ? "TextPrimaryBrush" : "TextSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        inner.Children.Add(left);
        tierBorder.Child = inner;

        tierBorder.MouseEnter += (_, _) =>
        {
            if (!active) tierBorder.Background = ThemeManager.GetBrush("SurfaceHoverBrush");
        };
        tierBorder.MouseLeave += (_, _) =>
        {
            if (!active) tierBorder.Background = ThemeManager.GetBrush("SurfaceSubtleBrush");
        };
        tierBorder.MouseLeftButtonUp += (_, e) =>
        {
            onClick();
            e.Handled = true;
        };

        Grid.SetColumn(tierBorder, 1);
        rowGrid.Children.Add(tierBorder);
        return rowGrid;
    }

    private void SwitchMemoryLayer(int tabIndex)
    {
        if (_coreSubTab == tabIndex) return;
        _coreSubTab = tabIndex;
        _corePage = 0;
        RenderCurrentTab(animateFade: false);
    }

    // ==================== L4: 个人偏好（跨端分发 · AI 共建） ====================

    private void RenderL4PersonalPreferences(Workspace work, List<MemoryCard> l2AllCards)
    {
        // 1. Sleek 2-Row L4 Control Hub (Zero Button Wall!)
        var hubCard = new Border
        {
            Background = ThemeManager.GetBrush("CardBgBrush"),
            BorderBrush = ThemeManager.GetBrush("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(11.5, 9.5, 11.5, 9),
            Margin = new Thickness(0, 0, 0, 9)
        };
        var hOuter = new Grid();
        hOuter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3.5) });
        hOuter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var hBar = new Border
        {
            CornerRadius = new CornerRadius(1.5),
            Margin = new Thickness(0, 2, 0, 2),
            Background = (Brush)FindResource("CatWorkBarBrush"),
            Opacity = 0.90
        };
        Grid.SetColumn(hBar, 0);
        hOuter.Children.Add(hBar);

        var hStack = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        Grid.SetColumn(hStack, 1);
        hOuter.Children.Add(hStack);

        var titleDock = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var addQuickBtn = MakeSubtleActionPill(_addingPreference ? "收起" : "＋ 新增", () =>
        {
            _addingPreference = !_addingPreference;
            RenderCurrentTab(animateFade: false);
        }, accent: !_addingPreference);
        addQuickBtn.Margin = new Thickness(4, 0, 0, 0);
        DockPanel.SetDock(addQuickBtn, Dock.Right);
        titleDock.Children.Add(addQuickBtn);

        var titleBlock = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleBlock.Children.Add(new TextBlock
        {
            Text = "L4 · 个人偏好",
            FontFamily = (FontFamily)FindResource("DisplayFont"),
            FontSize = 13.0,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("CatWorkFgBrush")
        });
        titleBlock.Children.Add(new TextBlock
        {
            Text = "跨所有 Agent 通用的个人习惯 · 可分发也可由 Agent 回写",
            FontSize = 10.6,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        titleDock.Children.Add(titleBlock);
        hStack.Children.Add(titleDock);

        _distributionStatus ??= work.DistributionStatus;

        // Primary row: Import & Distribute
        var primaryRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 3) };
        primaryRow.Children.Add(MakeSubtleActionPill(_nativePreview == null ? "导入 Agent 记忆" : "收起导入", () => _ = ToggleNativeAsync()));
        primaryRow.Children.Add(MakeSubtleActionPill(_distributionStatus?.Contains("失败") == true ? "重试分发" : "分发到各 Agent", () =>
        {
            if (work != _memory.Work || !_liveSources || _store.HasExternalChange())
            { FooterStatusText.Text = "记忆已变化，请刷新"; return; }
            var report = PreferenceDistributor.DistributeAll(work.Preferences);
            _distributionStatus = $"Claude {(report.ClaudeUpdated ? "已同步" : "失败")} · Codex {(report.CodexUpdated ? "已同步" : "失败")} · Gemini {(report.AntigravityUpdated ? "已同步" : "失败")}";
            work.Audit.Add($"{DateTime.Now:g} · {report.Summary}");
            work.DistributionStatus = _distributionStatus;
            work.DistributionHash = PreferenceDistributor.Signature(work.Preferences);
            SaveMemory();
            RenderCurrentTab(false);
            FooterStatusText.Text = report.Summary;
            _statusUntil = DateTimeOffset.Now.AddSeconds(20);
        }));
        hStack.Children.Add(primaryRow);

        // Quiet secondary utility strip — unified crisp pill metrics
        var utilRow = new WrapPanel { Margin = new Thickness(0, 1, 0, 1) };
        Button MakeQuietUtilBtn(string label, Action onClick, string? tip = null)
        {
            var b = new Button
            {
                Content = label,
                Style = (Style)FindResource("SubtlePillButtonStyle"),
                Padding = new Thickness(8, 2.5, 8, 2.5),
                FontSize = 10.4,
                Margin = new Thickness(0, 0, 5, 3),
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                ToolTip = tip
            };
            b.Click += (_, _) => onClick();
            return b;
        }

        utilRow.Children.Add(MakeQuietUtilBtn(
            _dreamRunning ? "整理记忆中…" : "✦ 整理记忆",
            () => _ = OrganizePreferencesAsync(),
            "发送已启用会话中的近期纠偏片段与共享偏好摘要到 Gemini，按月度预算计费，只生成建议"));

        utilRow.Children.Add(MakeQuietUtilBtn("接入 MCP", () =>
        {
            var report = McpInstaller.InstallAll();
            FooterStatusText.Text = report.Summary;
            _statusUntil = DateTimeOffset.Now.AddSeconds(20);
        }, "一键注册本地 MCP 到 Claude Code / Codex / Antigravity"));

        utilRow.Children.Add(MakeQuietUtilBtn("复制规则", () =>
        {
            try
            {
                Clipboard.SetText(PreferenceDistributor.BuildMarkdownBlock(work.Preferences));
                FooterStatusText.Text = "已复制 L4 个人偏好规则（Markdown）";
                _statusUntil = DateTimeOffset.Now.AddSeconds(12);
            }
            catch { FooterStatusText.Text = "剪贴板暂不可用"; }
        }, "复制当前共享中的 L4 个人偏好 Markdown 块"));
        hStack.Children.Add(utilRow);

        if (work.DistributionHash != null)
            _distributionStatus = work.DistributionHash == PreferenceDistributor.Signature(work.Preferences)
                ? work.DistributionStatus : "有变更待分发 · 原手写规则不受影响";

        if (!string.IsNullOrWhiteSpace(_distributionStatus))
        {
            bool dirty = _distributionStatus.Contains("待分发") || _distributionStatus.Contains("已更新") || _distributionStatus.Contains("失败");
            var distChip = MakeStatusDotChip(_distributionStatus, dirty ? "StatusWarnBrush" : "StatusOkBrush");
            distChip.Margin = new Thickness(0, 3, 0, 0);
            distChip.HorizontalAlignment = HorizontalAlignment.Left;
            hStack.Children.Add(distChip);
        }

        hubCard.Child = hOuter;
        ContentHost.Children.Add(hubCard);

        if (_nativePreview != null) RenderNative(work, _nativePreview);
        RenderReview(work);

        // 2. Inline Composer for adding a new L4 Preference
        if (_addingPreference)
            ContentHost.Children.Add(MakeQuickAddPreferenceCard(work));

        // 3. Auto-detected candidate preferences from sessions (0-token local detection)
        var existingTitles = work.Preferences
            .Select(p => p.Title.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidates = l2AllCards
            .Where(c => c.Content.Origin == "本人表述" && c.Row.Intent == "决定偏好"
                        && !string.IsNullOrWhiteSpace(c.Content.Conclusion)
                        && !work.DismissedPreferences.Contains(c.Row.Id)
                        && !existingTitles.Contains(c.Content.Conclusion.Trim())
                        && !work.Preferences.Any(p => p.Rule.Contains(c.Content.Conclusion.Trim(), StringComparison.OrdinalIgnoreCase)))
            .Take(3)
            .ToList();

        if (candidates.Count > 0)
            ContentHost.Children.Add(MakePreferenceCandidateCard(work, candidates));

        // 4. Category-Grouped Active L4 Preferences List
        var activePrefs = work.Preferences
            .Where(p => p.State != PreferenceState.Retired)
            .OrderByDescending(p => p.State == PreferenceState.ExitCandidate)
            .ThenByDescending(p => p.Locked)
            .ThenByDescending(p => p.Shared && p.Enabled)
            .ThenByDescending(p => p.UpdatedAt)
            .ToList();

        if (activePrefs.Count == 0)
        {
            ContentHost.Children.Add(MakeGlassCard(
                "尚未建立 L4 个人偏好",
                "点击上方「导入 Agent 记忆」一键吸收 Claude Code / 全局规则，或点击「＋ 新增」记录你的跨端习惯。",
                prominent: false));
        }
        else
        {
            var catOrder = new[] { "沟通偏好", "编码风格", "工作习惯", "工具与算力" };
            var grouped = activePrefs
                .GroupBy(p => string.IsNullOrWhiteSpace(p.Category) ? "工作习惯" : p.Category)
                .OrderBy(g =>
                {
                    int idx = Array.IndexOf(catOrder, g.Key);
                    return idx < 0 ? 99 : idx;
                });

            foreach (var grp in grouped)
            {
                ContentHost.Children.Add(new TextBlock
                {
                    Text = $"{grp.Key} · {grp.Count()}",
                    FontSize = 10.6,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    Margin = new Thickness(4, 4, 0, 5)
                });
                foreach (var pref in grp)
                    ContentHost.Children.Add(MakePreferenceCard(work, pref));
            }
        }

        // 5. Sleek Collapsible Retired Preferences Drawer
        var retired = work.Preferences.Where(p => p.State == PreferenceState.Retired).ToArray();
        if (retired.Length > 0)
        {
            var retiredBtn = new Button
            {
                Content = $"已退出偏好 ({retired.Length})  {(_showRetired ? "▾" : "▸")}",
                Style = (Style)FindResource("SubtlePillButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(11, 6, 11, 6),
                FontSize = 11.0,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                Margin = new Thickness(0, 4, 0, _showRetired ? 6 : 4)
            };
            retiredBtn.Click += (_, _) => { _showRetired = !_showRetired; RenderCurrentTab(false); };
            ContentHost.Children.Add(retiredBtn);

            if (_showRetired)
            {
                var drawerCard = new Border
                {
                    Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
                    BorderBrush = ThemeManager.GetBrush("DividerBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(11, 8, 11, 8),
                    Margin = new Thickness(0, 0, 0, 8)
                };
                var dStack = new StackPanel();
                foreach (var p in retired)
                {
                    var captured = p;
                    var row = new DockPanel { Margin = new Thickness(0, 3, 0, 4) };
                    var restoreBtn = MakeTinyCardAction("↩ 恢复", () => ChangePreference(work, captured, PreferenceService.Keep), highlight: true);
                    DockPanel.SetDock(restoreBtn, Dock.Right);
                    row.Children.Add(restoreBtn);

                    var info = new StackPanel();
                    info.Children.Add(new TextBlock
                    {
                        Text = captured.Title,
                        FontSize = 11.8,
                        FontWeight = FontWeights.Medium,
                        Foreground = (Brush)FindResource("TextSecondaryBrush"),
                        TextWrapping = TextWrapping.Wrap
                    });
                    if (!string.IsNullOrWhiteSpace(captured.ReviewReason))
                    {
                        info.Children.Add(new TextBlock
                        {
                            Text = captured.ReviewReason,
                            FontSize = 10.4,
                            Foreground = (Brush)FindResource("TextMutedBrush"),
                            TextWrapping = TextWrapping.Wrap
                        });
                    }
                    row.Children.Add(info);
                    dStack.Children.Add(row);
                }
                drawerCard.Child = dStack;
                ContentHost.Children.Add(drawerCard);
            }
        }
    }

    private Border MakeQuickAddPreferenceCard(Workspace work)
    {
        var border = new Border
        {
            Background = ThemeManager.GetBrush("CardBgBrush"),
            BorderBrush = ThemeManager.GetBrush("FocusCardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 9)
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "✦ 新增 L4 · 个人偏好",
            FontSize = 11.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("CatWorkFgBrush"),
            Margin = new Thickness(0, 0, 0, 6)
        });

        var catRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var cat in PreferenceCategories)
        {
            var capturedCat = cat;
            bool selected = _newPrefCategory == capturedCat;
            var pill = new Button
            {
                Content = capturedCat,
                Style = (Style)FindResource("SubtlePillButtonStyle"),
                Padding = new Thickness(8, 2.5, 8, 2.5),
                FontSize = 10.6,
                Margin = new Thickness(0, 0, 4.5, 4),
                Background = ThemeManager.GetBrush(selected ? "CatWorkBgBrush" : "SurfaceSubtleBrush"),
                Foreground = (Brush)FindResource(selected ? "CatWorkFgBrush" : "TextSecondaryBrush"),
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal
            };
            pill.Click += (_, _) =>
            {
                _newPrefCategory = capturedCat;
                RenderCurrentTab(animateFade: false);
            };
            catRow.Children.Add(pill);
        }
        stack.Children.Add(catRow);

        var titleBox = MakeInlineInputBox("偏好标题（如：回复风格、Colab GPU 释放习惯）", maxLen: 42);
        var ruleBox = MakeInlineInputBox("具体规则（各 Agent 读取后直接遵循）", maxLen: 220, multiline: true);
        stack.Children.Add(titleBox.Container);
        stack.Children.Add(ruleBox.Container);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
        btns.Children.Add(MakeSubtleActionPill("取消", () =>
        {
            _addingPreference = false;
            RenderCurrentTab(animateFade: false);
        }));
        btns.Children.Add(MakeSubtleActionPill("保存到 L4", () =>
        {
            var t = titleBox.Box.Text.Trim();
            var r = ruleBox.Box.Text.Trim();
            if (t.Length < 2 || r.Length < 4)
            {
                FooterStatusText.Text = "请填写清晰的偏好标题与规则内容";
                return;
            }
            if(!UpsertPreferenceLocal(work, _newPrefCategory, t, r, "本人", locked: false))return;
            _addingPreference = false;
            FooterStatusText.Text = $"已保存到 L4 个人偏好：「{t}」";
            RenderCurrentTab(animateFade: false);
        }, accent: true));

        stack.Children.Add(btns);
        border.Child = stack;
        return border;
    }

    private Border MakePreferenceCandidateCard(Workspace work, List<MemoryCard> candidates)
    {
        var card = new Border
        {
            Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
            BorderBrush = ThemeManager.GetBrush("DividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = new Thickness(0, 0, 0, 9)
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = $"✦ 从会话中发现 {candidates.Count} 条潜在偏好（0 Token 识别）",
            FontSize = 11.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("CatWorkFgBrush"),
            Margin = new Thickness(0, 0, 0, 6)
        });

        foreach (var cand in candidates)
        {
            var captured = cand;
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(btns, Dock.Right);
            btns.Children.Add(MakeTinyCardAction("✓ 收录 L4", () =>
            {
                var conc = DisclosureFilter.Clean(captured.Content.Conclusion);
                var title = conc.Length <= 18 ? conc : conc[..17] + "…";
                if(!UpsertPreferenceLocal(work, "工作习惯", title, conc, $"{captured.Row.Agent} 提炼", locked: false))return;
                _memory.Work.DismissedPreferences.Add(captured.Row.Id);
                SaveMemory();
                FooterStatusText.Text = $"已收录至 L4 个人偏好：「{title}」";
                RenderCurrentTab(animateFade: false);
            }, highlight: true));
            btns.Children.Add(MakeTinyCardAction("忽略", () =>
            {
                work.DismissedPreferences.Add(captured.Row.Id);
                SaveMemory();
                RenderCurrentTab(animateFade: false);
            }));
            row.Children.Add(btns);

            row.Children.Add(new TextBlock
            {
                Text = captured.Content.Conclusion,
                FontSize = 11.6,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            });
            stack.Children.Add(row);
        }

        card.Child = stack;
        return card;
    }

    private Border MakePreferenceCard(Workspace work, UserPreference pref)
    {
        bool isEditing = string.Equals(_editingPrefId, pref.Id, StringComparison.OrdinalIgnoreCase);
        bool menuOpen = string.Equals(_expandedPrefMenuId, pref.Id, StringComparison.OrdinalIgnoreCase);
        bool sharedActive = pref.Enabled && pref.Shared;

        var border = new Border
        {
            Background = ThemeManager.GetBrush(pref.Enabled ? "CardBgBrush" : "SurfaceSubtleBrush"),
            BorderBrush = ThemeManager.GetBrush(isEditing ? "FocusCardBorderBrush" : (pref.State == PreferenceState.ExitCandidate ? "StatusWarnBrush" : "CardBorderBrush")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11.5),
            Padding = new Thickness(11.5, 9, 11.5, 9),
            Margin = new Thickness(0, 0, 0, 7.5),
            Opacity = pref.Enabled ? 1.0 : 0.76
        };
        AttachHoverGlow(border, isProminent: false);

        var outer = new Grid();
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var bar = new Border
        {
            CornerRadius = new CornerRadius(1.5),
            Margin = new Thickness(0, 2, 0, 2),
            Background = (Brush)FindResource(sharedActive ? "CatWorkBarBrush" : "DividerBrush"),
            Opacity = sharedActive ? 0.90 : 0.75
        };
        Grid.SetColumn(bar, 0);
        outer.Children.Add(bar);

        var stack = new StackPanel { Margin = new Thickness(9.5, 0, 0, 0) };
        Grid.SetColumn(stack, 1);
        outer.Children.Add(stack);

        // Clean single-row header: Dot + Title  |  共享/仅本机 + 🔒 + ⋯
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(rightBtns, Dock.Right);

        var shareBtn = MakeTinyCardAction(sharedActive ? "共享" : "仅本机", () =>
        {
            ChangePreference(work, pref, (_, p) =>
            {
                p.Shared = !(p.Enabled && p.Shared);
                p.Enabled = true;
                return true;
            });
        }, highlight: sharedActive);
        shareBtn.ToolTip = sharedActive ? "已允许通过 MCP 与分发共享给各 Agent，点击切换为仅本机" : "仅在本机悬浮窗保留，点击开启跨 Agent 共享";
        rightBtns.Children.Add(shareBtn);

        var lockBtn = MakeTinyCardAction(pref.Locked ? "🔒 已锁" : "锁定", () =>
        {
            ChangePreference(work, pref, (w, p) =>
            {
                p.Locked = !p.Locked;
                return !p.Locked || PreferenceService.Keep(w, p);
            });
        }, highlight: pref.Locked);
        lockBtn.ToolTip = pref.Locked ? "已锁定：禁止自动修改或退出，点击解锁" : "点击锁定：永久保留且不被覆盖";
        rightBtns.Children.Add(lockBtn);

        var moreBtn = MakeTinyCardAction(isEditing ? "取消" : (menuOpen ? "▴" : "⋯"), () =>
        {
            if (isEditing)
            {
                _editingPrefId = null;
            }
            else
            {
                _expandedPrefMenuId = menuOpen ? null : pref.Id;
                _movePreference = null;
            }
            RenderCurrentTab(animateFade: false);
        });
        moreBtn.ToolTip = isEditing ? "取消编辑" : "更多操作（编辑 / 降级到 L3 / 退出）";
        rightBtns.Children.Add(moreBtn);
        head.Children.Add(rightBtns);

        var leftTitle = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftTitle.Children.Add(new Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Fill = (Brush)FindResource(sharedActive ? "AccentBrush" : "TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6.5, 0)
        });
        leftTitle.Children.Add(new TextBlock
        {
            Text = pref.Title,
            FontFamily = (FontFamily)FindResource("DisplayFont"),
            FontSize = 13.0,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        });
        head.Children.Add(leftTitle);
        stack.Children.Add(head);

        if (isEditing)
        {
            var titleBox = MakeInlineInputBox("偏好标题", pref.Title, Math.Max(42, pref.Title.Length));
            var ruleBox = MakeInlineInputBox("具体规则", pref.Rule, Math.Max(220, pref.Rule.Length), multiline: true);
            stack.Children.Add(titleBox.Container);
            stack.Children.Add(ruleBox.Container);

            var editBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
            editBtns.Children.Add(MakeSubtleActionPill("保存", () =>
            {
                var t = titleBox.Box.Text.Trim();
                var r = ruleBox.Box.Text.Trim();
                if (t.Length < 2 || r.Length < 4) return;
                ChangePreference(work, pref, (w, p) =>
                {
                    if (p.Locked) return false;
                    p.Title = DisclosureFilter.Clean(t);
                    p.Rule = DisclosureFilter.Clean(r);
                    return PreferenceService.Keep(w, p);
                });
            }, accent: true));
            stack.Children.Add(editBtns);
        }
        else
        {
            stack.Children.Add(new TextBlock
            {
                Text = pref.Rule,
                FontSize = 11.9,
                LineHeight = 18.6,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(13, 0, 0, 2)
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"{(string.IsNullOrWhiteSpace(pref.Source) ? "本人" : pref.Source)} · {FormatRelativeTime(pref.UpdatedAt)}",
                FontSize = 10.0,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                Margin = new Thickness(13, 1, 0, 0)
            });
        }

        if (!isEditing) RenderPreferenceActions(stack, work, pref);
        border.Child = outer;
        return border;
    }

    private bool UpsertPreferenceLocal(Workspace work, string category, string title, string rule, string source, bool locked)
    {
        if (work!=_memory.Work) return false;
        var next=MemoryStore.Clone(_memory);
        work=next.Work;
        var cleanTitle = DisclosureFilter.Clean(title).Trim();
        var cleanRule = DisclosureFilter.Clean(rule).Trim();
        var existing = work.Preferences.FirstOrDefault(p =>
            string.Equals(p.Title.Trim(), cleanTitle, StringComparison.OrdinalIgnoreCase));
        if(existing!=null && (existing.Locked || !existing.Visible || existing.OriginKey!=null || existing.State!=PreferenceState.Active))
        { FooterStatusText.Text="同名偏好已存在，请在原卡片上处理";return false; }
        if (existing is not null)
        {
            existing.Category = category;
            existing.Rule = cleanRule;
            existing.Source = source;
            existing.Enabled = true;
            existing.UpdatedAt = DateTimeOffset.Now;
        }
        else
        {
            work.Preferences.Insert(0, new UserPreference
            {
                Category = category,
                Title = cleanTitle,
                Rule = cleanRule,
                Source = source,
                Enabled = true,
                Locked = locked,
                UpdatedAt = DateTimeOffset.Now
            });
        }
        return CommitChange(next,"已保存偏好",false);
    }

    // ==================== L3: 场景共识（跨任务 · 长期方向与交接简报） ====================

    private void RenderL3SceneConsensus(Workspace work, string[] enabled)
    {
        var headerBar = new DockPanel { Margin = new Thickness(2, 0, 2, 8) };
        var addDirBtn = MakeSubtleActionPill(_addingDirection ? "收起" : "＋ 新场景", () =>
        {
            _addingDirection = !_addingDirection;
            RenderCurrentTab(animateFade: false);
        }, accent: !_addingDirection);
        DockPanel.SetDock(addDirBtn, Dock.Right);
        headerBar.Children.Add(addDirBtn);

        headerBar.Children.Add(new TextBlock
        {
            Text = $"L3 场景共识 · 跨任务沉淀的长期方向与锁定约定（{work.Directions.Count} 个场景 · {work.Pending.Count} 待审）",
            FontSize = 10.8,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        });
        ContentHost.Children.Add(headerBar);

        if (_addingDirection)
            ContentHost.Children.Add(MakeQuickCreateDirectionCard(work, enabled));

        if (work.Pending.Count > 0)
        {
            var data = ProjectResolver.Resolve(work, EvidenceIndex.Snapshot(enabled));
            var reviewCard = new Border
            {
                Background = ThemeManager.GetBrush("FocusCardBgBrush"),
                BorderBrush = ThemeManager.GetBrush("FocusCardBorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 9)
            };
            var rStack = new StackPanel();
            rStack.Children.Add(new TextBlock
            {
                Text = $"✦ 跨任务待审共识建议 · {work.Pending.Count}",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("CatExploreFgBrush"),
                Margin = new Thickness(0, 0, 0, 7)
            });

            foreach (var prop in work.Pending.ToArray())
            {
                var captured = prop;
                var dirName = work.Directions.FirstOrDefault(d => d.Id == captured.DirectionId)?.Name ?? "场景";
                var itemBox = new Border
                {
                    Background = ThemeManager.GetBrush("CardBgBrush"),
                    CornerRadius = new CornerRadius(8.5),
                    Padding = new Thickness(9, 7, 9, 7),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var iStack = new StackPanel();
                var iHead = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                var actBtns = new StackPanel { Orientation = Orientation.Horizontal };
                DockPanel.SetDock(actBtns, Dock.Right);
                actBtns.Children.Add(MakeTinyCardAction("✓ 采纳", () =>
                {
                    try
                    {
                        var hits = MemorySearch.Find(data, captured.Project, "").ToArray();
                        ChangeValidator.Apply(work, captured, hits);
                        SaveMemory();
                        FooterStatusText.Text = $"已采纳共识并写入 L3 场景「{dirName}」";
                        RenderCurrentTab(animateFade: false);
                    }
                    catch (Exception ex) { FooterStatusText.Text = ex.Message; }
                }, highlight: true));
                actBtns.Children.Add(MakeTinyCardAction("忽略", () =>
                {
                    work.Dismissed.Add(captured.Key);
                    work.Pending.Remove(captured);
                    SaveMemory();
                    RenderCurrentTab(animateFade: false);
                }));
                iHead.Children.Add(actBtns);
                iHead.Children.Add(new TextBlock
                {
                    Text = $"[{captured.Kind}] {dirName}",
                    FontSize = 10.8,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("CatExploreFgBrush")
                });
                iStack.Children.Add(iHead);
                iStack.Children.Add(new TextBlock
                {
                    Text = captured.Text,
                    FontSize = 12.1,
                    Foreground = (Brush)FindResource("TextPrimaryBrush"),
                    TextWrapping = TextWrapping.Wrap
                });
                if (!string.IsNullOrWhiteSpace(captured.Reason))
                {
                    iStack.Children.Add(new TextBlock
                    {
                        Text = captured.Reason,
                        FontSize = 10.8,
                        Foreground = (Brush)FindResource("TextMutedBrush"),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 2, 0, 0)
                    });
                }
                itemBox.Child = iStack;
                rStack.Children.Add(itemBox);
            }

            reviewCard.Child = rStack;
            ContentHost.Children.Add(reviewCard);
        }

        if (work.Directions.Count == 0)
        {
            ContentHost.Children.Add(MakeGlassCard(
                "尚未建立 L3 场景共识",
                "点击右上角「＋ 新场景」为一个长期项目或领域沉淀跨任务的目标、验收标准与锁定决策，并一键复制交接简报供新窗口接力。",
                prominent: false));
            return;
        }

        foreach (var dir in work.Directions.OrderBy(d=>d.Dormant).ThenByDescending(d => d.Progress))
            ContentHost.Children.Add(MakeInlineDirectionCard(work, dir));
    }

    private Border MakeQuickCreateDirectionCard(Workspace work, string[] enabled)
    {
        var border = new Border
        {
            Background = ThemeManager.GetBrush("FocusCardBgBrush"),
            BorderBrush = ThemeManager.GetBrush("FocusCardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 9)
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "✦ 新建 L3 · 场景共识",
            FontSize = 11.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("CatExploreFgBrush"),
            Margin = new Thickness(0, 0, 0, 7)
        });

        var nameBox = MakeInlineInputBox("场景名称（如：量化多因子研究、桌面悬浮窗架构）", maxLen: 40);
        var goalBox = MakeInlineInputBox("跨任务核心目标与关键约定", maxLen: 160, multiline: true);
        var accBox = MakeInlineInputBox("验收标准或边界条件（可选）", maxLen: 120);

        stack.Children.Add(nameBox.Container);
        stack.Children.Add(goalBox.Container);
        stack.Children.Add(accBox.Container);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
        btns.Children.Add(MakeSubtleActionPill("取消", () =>
        {
            _addingDirection = false;
            RenderCurrentTab(animateFade: false);
        }));
        btns.Children.Add(MakeSubtleActionPill("创建场景", () =>
        {
            var nm = nameBox.Box.Text.Trim();
            if (string.IsNullOrWhiteSpace(nm)) { FooterStatusText.Text = "请输入场景名称"; return; }

            work.Directions.Add(new Direction
            {
                Name = DisclosureFilter.Clean(nm),
                Goal = DisclosureFilter.Clean(goalBox.Box.Text.Trim()),
                Acceptance = DisclosureFilter.Clean(accBox.Box.Text.Trim()),
                Projects = []
            });
            SaveMemory();
            _addingDirection = false;
            FooterStatusText.Text = $"已创建 L3 场景「{nm}」";
            RenderCurrentTab(animateFade: false);
        }, accent: true));

        stack.Children.Add(btns);
        border.Child = stack;
        return border;
    }

    private Border MakeInlineDirectionCard(Workspace work, Direction dir)
    {
        bool expanded = _expandedDirectionIds.Contains(dir.Id);
        int noteCount = work.Notes.Count(n => n.DirectionId == dir.Id && !n.Revoked);
        int factCount = work.Facts.Count(f => f.DirectionId == dir.Id);
        var linked = _memory.Topics.FirstOrDefault(t => t.TopicId == dir.LinkedTopicId);

        var border = new Border
        {
            Background = ThemeManager.GetBrush(dir.Dormant ? "SurfaceSubtleBrush" : "CardBgBrush"),
            BorderBrush = ThemeManager.GetBrush("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 8.5),
            Opacity = dir.Dormant ? 0.78 : 1.0
        };
        AttachHoverGlow(border, isProminent: false);

        var outer = new Grid();
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3.5) });
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leftBar = new Border
        {
            CornerRadius = new CornerRadius(1.5),
            Margin = new Thickness(0, 2, 0, 2),
            Background = (Brush)FindResource("CatExploreBarBrush"),
            Opacity = dir.Dormant ? 0.45 : 0.88
        };
        Grid.SetColumn(leftBar, 0);
        outer.Children.Add(leftBar);

        var stack = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        Grid.SetColumn(stack, 1);
        outer.Children.Add(stack);

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(actions, Dock.Right);

        actions.Children.Add(MakeTinyCardAction("复制交接", () =>
        {
            var output = SceneSyncEngine.Brief(_memory, dir, true);
            try { Clipboard.SetText(output); FooterStatusText.Text = $"已复制 L3 场景「{dir.Name}」跨 Agent 交接简报"; }
            catch { FooterStatusText.Text = "剪贴板暂不可用"; }
        }, highlight: true));

        actions.Children.Add(MakeTinyCardAction(expanded ? "收起" : "详情 ▾", () =>
        {
            if (!_expandedDirectionIds.Remove(dir.Id)) _expandedDirectionIds.Add(dir.Id);
            RenderCurrentTab(animateFade: false);
        }));
        head.Children.Add(actions);

        var titleWrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        if (dir.Dormant)
            titleWrap.Children.Add(MakeMicroBadge("休眠", "SurfaceSubtleBrush", "TextMutedBrush"));
        titleWrap.Children.Add(new TextBlock
        {
            Text = dir.Name,
            FontFamily = (FontFamily)FindResource("DisplayFont"),
            FontSize = 13.4,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        head.Children.Add(titleWrap);
        stack.Children.Add(head);

        // Concise summary line visible even when collapsed
        var previewText = !string.IsNullOrWhiteSpace(dir.Goal) ? dir.Goal : (linked?.ContextSummary ?? "");
        if (!string.IsNullOrWhiteSpace(previewText))
        {
            stack.Children.Add(new TextBlock
            {
                Text = previewText,
                FontSize = 11.7,
                LineHeight = 18.2,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap
            });
        }

        if (!expanded)
        {
            if (!string.IsNullOrWhiteSpace(dir.CurrentCopy))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "副本  " + dir.CurrentCopy,
                    FontFamily = (FontFamily)FindResource("MonoFont"),
                    FontSize = 10.1,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }
            var metaParts = new List<string> { $"关联会话 {dir.Sessions.Count}" };
            if (factCount + noteCount > 0) metaParts.Add($"长期约定 {factCount + noteCount}");
            if (linked != null && linked.DoneItems.Count > 0) metaParts.Add($"已验证 {linked.DoneItems.Count}");
            if (linked != null && linked.NextGoals.Count > 0) metaParts.Add($"待推进 {linked.NextGoals.Count}");
            stack.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", metaParts),
                FontSize = 10.3,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                Margin = new Thickness(0, 4, 0, 0)
            });
        }
        else
        {
            RenderSceneFacts(stack, work, dir);
        }

        border.Child = outer;
        return border;
    }

    // ==================== L2: 任务记忆（单任务级别 · 结论与提炼要点） ====================

    private void RenderL2TaskMemory(List<MemoryCard> allL2Cards, Workspace work)
    {
        var now = DateTimeOffset.Now;
        var history = allL2Cards.Where(x => SceneSyncEngine.Historical(_memory, x.Row.Session, now)).ToHashSet();
        var visibleCards = _showHistory ? allL2Cards : allL2Cards.Where(x => !history.Contains(x)).ToList();
        var confirmedCount = visibleCards.Count(c => c.Content.Origin is "我的记忆" or "同步归纳");
        var extractedCount = visibleCards.Count - confirmedCount;

        var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        var addBtn = MakeSubtleActionPill(_addingPersonalMemory ? "收起" : "＋ 记一条", () =>
        {
            _addingPersonalMemory = !_addingPersonalMemory;
            RenderCurrentTab(animateFade: false);
        }, accent: !_addingPersonalMemory);
        DockPanel.SetDock(addBtn, Dock.Right);
        topBar.Children.Add(addBtn);

        var filterRow = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        filterRow.Children.Add(MakeTinyFilterPill($"全部 {visibleCards.Count}", _l2FilterMode == 0,
            () => { _l2FilterMode = 0; _corePage = 0; RenderCurrentTab(animateFade: false); }));
        filterRow.Children.Add(MakeTinyFilterPill($"已确认 {confirmedCount}", _l2FilterMode == 1,
            () => { _l2FilterMode = 1; _corePage = 0; RenderCurrentTab(animateFade: false); }));
        filterRow.Children.Add(MakeTinyFilterPill($"自动提炼 {extractedCount}", _l2FilterMode == 2,
            () => { _l2FilterMode = 2; _corePage = 0; RenderCurrentTab(animateFade: false); }));
        if (history.Count > 0)
        {
            filterRow.Children.Add(MakeTinyFilterPill(_showHistory ? $"含历史 {history.Count}" : $"＋历史 {history.Count}", _showHistory,
                () => { _showHistory = !_showHistory; _corePage = 0; RenderCurrentTab(animateFade: false); }));
        }
        topBar.Children.Add(filterRow);
        ContentHost.Children.Add(topBar);
        allL2Cards = visibleCards;

        if (_addingPersonalMemory)
            ContentHost.Children.Add(MakeQuickAddPersonalMemoryCard());

        ContentHost.Children.Add(MakeCoreSearchBar("搜索 L2 任务级结论与要点…", () =>
        {
            _corePage = 0;
            RenderCurrentTab(animateFade: false);
        }));

        IEnumerable<MemoryCard> scoped = _l2FilterMode switch
        {
            1 => allL2Cards.Where(c => c.Content.Origin is "我的记忆" or "同步归纳"),
            2 => allL2Cards.Where(c => c.Content.Origin is not ("我的记忆" or "同步归纳")),
            _ => allL2Cards
        };

        var filtered = string.IsNullOrWhiteSpace(_coreSearch)
            ? scoped.ToList()
            : scoped.Where(c => CoreDigest.Matches(c, _coreSearch)).ToList();

        int pages = Math.Max(1, (filtered.Count + CorePageSize - 1) / CorePageSize);
        _corePage = Math.Clamp(_corePage, 0, pages - 1);

        var metaRow = new DockPanel { Margin = new Thickness(2, 0, 2, 7) };
        if (work.Retired.Count > 0)
        {
            var retiredBtn = MakeTinyCardAction(_showRetiredInCore ? "隐藏已移出待办" : $"已移出待办 {work.Retired.Count}", () =>
            {
                _showRetiredInCore = !_showRetiredInCore;
                RenderCurrentTab(animateFade: false);
            });
            DockPanel.SetDock(retiredBtn, Dock.Right);
            metaRow.Children.Add(retiredBtn);
        }

        metaRow.Children.Add(new TextBlock
        {
            Text = $"L2 任务记忆 · {filtered.Count} 条 · 第 {_corePage + 1}/{pages} 页",
            FontSize = 10.8,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        ContentHost.Children.Add(metaRow);

        if (_showRetiredInCore && work.Retired.Count > 0)
            ContentHost.Children.Add(MakeRetiredGoalsCard(work));

        if (filtered.Count == 0)
        {
            ContentHost.Children.Add(MakeGlassCard(
                string.IsNullOrWhiteSpace(_coreSearch) ? "L2 暂无匹配的任务记忆" : $"未匹配到「{_coreSearch}」",
                "点击右上角「＋ 记一条」可手动补充单任务结论，或前往「L1 原始会话」将关键对话提炼到 L2。",
                prominent: false));
            return;
        }

        foreach (var card in filtered.Skip(_corePage * CorePageSize).Take(CorePageSize))
        {
            bool confirmed = card.Content.Origin is "我的记忆" or "同步归纳";
            ContentHost.Children.Add(MakeInlineTaskMemoryCard(card, work, confirmed));
        }

        if (pages > 1)
            ContentHost.Children.Add(MakeCorePagerBar(_corePage, pages));
    }

    private Border MakeQuickAddPersonalMemoryCard()
    {
        var border = new Border
        {
            Background = ThemeManager.GetBrush("FocusCardBgBrush"),
            BorderBrush = ThemeManager.GetBrush("FocusCardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 9)
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "✦ 新增 L2 · 任务记忆",
            FontSize = 11.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("AccentBrush"),
            Margin = new Thickness(0, 0, 0, 7)
        });

        var titleBox = MakeInlineInputBox("任务主题（如：多屏亮度取色修复）", maxLen: 48);
        var concBox = MakeInlineInputBox("任务核心结论（一句话说清）", maxLen: 160, multiline: true);
        var basisBox = MakeInlineInputBox("依据或适用条件（可选）", maxLen: 120);

        stack.Children.Add(titleBox.Container);
        stack.Children.Add(concBox.Container);
        stack.Children.Add(basisBox.Container);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
        btns.Children.Add(MakeSubtleActionPill("取消", () =>
        {
            _addingPersonalMemory = false;
            RenderCurrentTab(animateFade: false);
        }));
        btns.Children.Add(MakeSubtleActionPill("保存至 L2", () =>
        {
            var t = titleBox.Box.Text.Trim();
            var c = concBox.Box.Text.Trim();
            var b = basisBox.Box.Text.Trim();
            if (string.IsNullOrWhiteSpace(t) || string.IsNullOrWhiteSpace(c))
            {
                FooterStatusText.Text = "请填写标题和核心结论";
                return;
            }
            SavePersonalDigest(new Digest(DisclosureFilter.Clean(t), DisclosureFilter.Clean(c), DisclosureFilter.Clean(b), "我的记忆"));
            _addingPersonalMemory = false;
            FooterStatusText.Text = $"已保存 L2 任务记忆「{t}」";
            RenderCurrentTab(animateFade: false);
        }, accent: true));

        stack.Children.Add(btns);
        border.Child = stack;
        return border;
    }

    private void SavePersonalDigest(Digest digest)
    {
        try
        {
            var folder = IOPath.Combine(DataDir, "Personal");
            Directory.CreateDirectory(folder);
            var file = IOPath.Combine(folder, "manual-notes.json");
            var list = new List<Digest>();
            if (File.Exists(file))
            {
                try
                {
                    var existing = JsonSerializer.Deserialize<List<Digest>>(File.ReadAllBytes(file));
                    if (existing is not null) list.AddRange(existing);
                }
                catch { }
            }
            list.RemoveAll(x => string.Equals(x.Title, digest.Title, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, digest);
            AtomicJson.Save(file, list);
        }
        catch { }
    }

    private Border MakeInlineTaskMemoryCard(MemoryCard card, Workspace work, bool confirmed)
    {
        var row = card.Row;
        var summary = card.Content;
        bool isEditing = string.Equals(_editingMemoryId, row.Id, StringComparison.OrdinalIgnoreCase);
        bool showEvidence = _expandedEvidenceIds.Contains(row.Id);

        var (barKey, bgKey, fgKey, badgeText) = confirmed
            ? ("AccentBrush", "AccentSoftBrush", "AccentBrush", summary.Origin == "我的记忆" ? "已确认" : "同步归纳")
            : ("CatEngBarBrush", "CatEngBgBrush", "CatEngFgBrush", "自动提炼");

        var border = new Border
        {
            Background = ThemeManager.GetBrush(confirmed ? "CardBgBrush" : "SurfaceSubtleBrush"),
            BorderBrush = ThemeManager.GetBrush(isEditing ? "FocusCardBorderBrush" : (confirmed ? "CardBorderBrush" : "DividerBrush")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 8.5)
        };
        AttachHoverGlow(border, isProminent: false);

        var outer = new Grid();
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(confirmed ? 3.5 : 2.2) });
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var bar = new Border
        {
            CornerRadius = new CornerRadius(1.5),
            Margin = new Thickness(0, 2, 0, 2),
            Background = (Brush)FindResource(barKey),
            Opacity = confirmed ? 0.92 : 0.55
        };
        Grid.SetColumn(bar, 0);
        outer.Children.Add(bar);

        var stack = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        Grid.SetColumn(stack, 1);
        outer.Children.Add(stack);

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(rightBtns, Dock.Right);

        if (!isEditing)
        {
            if (!confirmed)
            {
                rightBtns.Children.Add(MakeTinyCardAction("✓ 确认", () =>
                {
                    work.Curated[row.Id] = new Digest(
                        DisclosureFilter.Clean(summary.Title),
                        DisclosureFilter.Clean(summary.Conclusion),
                        DisclosureFilter.Clean(summary.Basis),
                        "我的记忆");
                    SaveMemory();
                    FooterStatusText.Text = $"已确认为 L2 核心任务记忆：「{summary.Title}」";
                    RenderCurrentTab(animateFade: false);
                }, highlight: true));
            }

            rightBtns.Children.Add(MakeTinyCardAction("↑ 升格 L4", () =>
            {
                if(!UpsertPreferenceLocal(work, "工作习惯", summary.Title, summary.Conclusion, "从 L2 升格", locked: false))return;
                FooterStatusText.Text = $"已升格至 L4 个人偏好：「{summary.Title}」";
                _coreSubTab = 0;
                RenderCurrentTab(animateFade: false);
            }));
        }

        if (row.Agent != "本人")
        {
            rightBtns.Children.Add(MakeTinyCardAction(showEvidence ? "收起依据" : "依据", () =>
            {
                if (!_expandedEvidenceIds.Remove(row.Id)) _expandedEvidenceIds.Add(row.Id);
                RenderCurrentTab(animateFade: false);
            }));
        }
        rightBtns.Children.Add(MakeTinyCardAction(isEditing ? "取消" : "编辑", () =>
        {
            _editingMemoryId = isEditing ? null : row.Id;
            RenderCurrentTab(animateFade: false);
        }));
        header.Children.Add(rightBtns);

        var leftMeta = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var originPill = new Border
        {
            Background = ThemeManager.GetBrush(bgKey),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(0, 0, 6, 0)
        };
        originPill.Child = new TextBlock
        {
            Text = badgeText,
            FontSize = 9.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource(fgKey)
        };
        leftMeta.Children.Add(originPill);

        leftMeta.Children.Add(new TextBlock
        {
            Text = $"{row.Agent} · {FormatRelativeTime(row.When)}",
            FontSize = 10.4,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(leftMeta);
        stack.Children.Add(header);

        if (isEditing)
        {
            var titleBox = MakeInlineInputBox("主题", summary.Title, 48);
            var concBox = MakeInlineInputBox("结论", summary.Conclusion, 160, multiline: true);
            var basisBox = MakeInlineInputBox("理由或适用条件（可选）", summary.Basis, 120);

            stack.Children.Add(titleBox.Container);
            stack.Children.Add(concBox.Container);
            stack.Children.Add(basisBox.Container);

            var editBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
            if (work.Curated.ContainsKey(row.Id))
            {
                editBtns.Children.Add(MakeSubtleActionPill("恢复自动", () =>
                {
                    work.Curated.Remove(row.Id);
                    SaveMemory();
                    _editingMemoryId = null;
                    FooterStatusText.Text = "已恢复为自动提炼";
                    RenderCurrentTab(animateFade: false);
                }));
            }
            editBtns.Children.Add(MakeSubtleActionPill("保存", () =>
            {
                var t = titleBox.Box.Text.Trim();
                var c = concBox.Box.Text.Trim();
                if (string.IsNullOrWhiteSpace(t) || string.IsNullOrWhiteSpace(c)) return;
                work.Curated[row.Id] = new Digest(
                    DisclosureFilter.Clean(t),
                    DisclosureFilter.Clean(c),
                    DisclosureFilter.Clean(basisBox.Box.Text.Trim()),
                    "我的记忆");
                SaveMemory();
                _editingMemoryId = null;
                FooterStatusText.Text = "已保存至 L2 任务记忆";
                RenderCurrentTab(animateFade: false);
            }, accent: true));
            stack.Children.Add(editBtns);
        }
        else
        {
            stack.Children.Add(new TextBlock
            {
                Text = summary.Title,
                FontFamily = (FontFamily)FindResource("DisplayFont"),
                FontSize = confirmed ? 13.5 : 12.9,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource(confirmed ? "TextPrimaryBrush" : "TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 3.5)
            });

            stack.Children.Add(new TextBlock
            {
                Text = summary.Conclusion,
                FontSize = confirmed ? 12.3 : 11.9,
                LineHeight = 19.2,
                Foreground = (Brush)FindResource(confirmed ? "TextSecondaryBrush" : "TextMutedBrush"),
                TextWrapping = TextWrapping.Wrap
            });

            if (!string.IsNullOrWhiteSpace(summary.Basis))
            {
                var basisBorder = new Border
                {
                    BorderBrush = (Brush)FindResource("DividerBrush"),
                    BorderThickness = new Thickness(2, 0, 0, 0),
                    Padding = new Thickness(8, 1, 0, 1),
                    Margin = new Thickness(0, 5, 0, 0)
                };
                basisBorder.Child = new TextBlock
                {
                    Text = summary.Basis,
                    FontSize = 11.3,
                    LineHeight = 17.5,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    TextWrapping = TextWrapping.Wrap
                };
                stack.Children.Add(basisBorder);
            }

            if (showEvidence)
            {
                var evBox = new Border
                {
                    Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(9, 7, 9, 7),
                    Margin = new Thickness(0, 7, 0, 0)
                };
                var evStack = new StackPanel();
                if (card.Parent is not null)
                {
                    evStack.Children.Add(new TextBlock
                    {
                        Text = "原始问题：" + card.Parent.Request,
                        FontSize = 11.1,
                        Foreground = (Brush)FindResource("TextSecondaryBrush"),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 0, 4)
                    });
                }
                evStack.Children.Add(new TextBlock
                {
                    Text = "触发指令：" + row.Request,
                    FontSize = 11.1,
                    Foreground = (Brush)FindResource("TextSecondaryBrush"),
                    TextWrapping = TextWrapping.Wrap
                });
                if (!string.IsNullOrWhiteSpace(row.Outcome))
                {
                    evStack.Children.Add(new TextBlock
                    {
                        Text = "回复摘录：" + row.Outcome,
                        FontSize = 11.1,
                        Foreground = (Brush)FindResource("TextMutedBrush"),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 4, 0, 0)
                    });
                }
                evBox.Child = evStack;
                stack.Children.Add(evBox);
            }
        }

        border.Child = outer;
        return border;
    }

    private Border MakeRetiredGoalsCard(Workspace work)
    {
        var border = new Border
        {
            Background = ThemeManager.GetBrush("CardBgBrush"),
            BorderBrush = ThemeManager.GetBrush("DividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(11, 9, 11, 9),
            Margin = new Thickness(0, 0, 0, 9)
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "已自动移出的旧线索",
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            Margin = new Thickness(0, 0, 0, 6)
        });

        foreach (var item in work.Retired.AsEnumerable().Reverse().Take(8))
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            if (_memory.Topics.Any(t => t.TopicId == item.TopicId))
            {
                var captured = item;
                var restore = MakeTinyCardAction("↩ 恢复", () =>
                {
                    CoreMemory.Restore(_memory, captured);
                    SaveMemory();
                    FooterStatusText.Text = "已恢复该条待办";
                    RenderCurrentTab(animateFade: false);
                });
                DockPanel.SetDock(restore, Dock.Right);
                row.Children.Add(restore);
            }
            var info = new StackPanel();
            info.Children.Add(new TextBlock
            {
                Text = item.Text,
                FontSize = 11.8,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrWhiteSpace(item.Reason))
            {
                info.Children.Add(new TextBlock
                {
                    Text = item.Reason,
                    FontSize = 10.6,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            row.Children.Add(info);
            stack.Children.Add(row);
        }

        border.Child = stack;
        return border;
    }

    // ==================== L1: 原始会话（全量底层记录 · 0 Token 原文秒搜） ====================

    private void RenderL1RawSessions(Instruction[] allInstructions, Workspace work)
    {
        ContentHost.Children.Add(MakeCoreSearchBar("0 Token 秒搜全量原始对话（Claude / Cage / Codex / Antigravity）…", () =>
        {
            _corePage = 0;
            RenderCurrentTab(animateFade: false);
        }));

        var matched = CoreMemory.SearchCore(allInstructions, _coreSearch, true);
        int pages = Math.Max(1, (matched.Length + CorePageSize - 1) / CorePageSize);
        _corePage = Math.Clamp(_corePage, 0, pages - 1);

        ContentHost.Children.Add(new TextBlock
        {
            Text = $"L1 原始会话层 · {_sessions.Count} 个本机会话 · {matched.Length} 条原始对话 · 第 {_corePage + 1}/{pages} 页",
            FontSize = 10.8,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            Margin = new Thickness(2, 0, 0, 7)
        });

        if (matched.Length == 0)
        {
            ContentHost.Children.Add(MakeGlassCard("未匹配到原始对话记录", "尝试换一个关键词，或在设置中点击「重新扫描会话」。", prominent: false));
            return;
        }

        foreach (var item in matched.Skip(_corePage * CorePageSize).Take(CorePageSize))
        {
            var captured = item;
            var card = new Border
            {
                Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
                BorderBrush = ThemeManager.GetBrush("DividerBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(11.5, 9, 11.5, 9),
                Margin = new Thickness(0, 0, 0, 7.5)
            };
            AttachHoverGlow(card, isProminent: false);

            var stack = new StackPanel();
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(rightBtns, Dock.Right);

            rightBtns.Children.Add(MakeTinyCardAction("↑ 提炼 L2", () =>
            {
                _editingMemoryId = captured.Id;
                _coreSubTab = 2;
                _coreSearch = "";
                _corePage = 0;
                if (!work.Curated.ContainsKey(captured.Id))
                {
                    work.Curated[captured.Id] = new Digest(
                        DisclosureFilter.Clean(captured.Request.Length <= 32 ? captured.Request : captured.Request[..31] + "…"),
                        DisclosureFilter.Clean(string.IsNullOrWhiteSpace(captured.Outcome) ? captured.Request : captured.Outcome),
                        "",
                        "我的记忆");
                }
                RenderCurrentTab(animateFade: false);
            }, highlight: true));

            rightBtns.Children.Add(MakeTinyCardAction("↑ 升格 L4", () =>
            {
                var req = DisclosureFilter.Clean(captured.Request);
                var title = req.Length <= 20 ? req : req[..19] + "…";
                if(!UpsertPreferenceLocal(work, "工作习惯", title, req, $"{captured.Agent} 提炼", locked: false))return;
                FooterStatusText.Text = $"已升格至 L4 个人偏好：「{title}」";
                _coreSubTab = 0;
                RenderCurrentTab(animateFade: false);
            }));

            top.Children.Add(rightBtns);

            var meta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            meta.Children.Add(MakeAgentTag(captured.Agent));
            meta.Children.Add(new TextBlock
            {
                Text = $"{captured.When.LocalDateTime:MM-dd HH:mm} · {captured.Intent}",
                FontSize = 10.4,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center
            });
            top.Children.Add(meta);
            stack.Children.Add(top);

            stack.Children.Add(new TextBlock
            {
                Text = captured.Request,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrWhiteSpace(captured.Outcome))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = captured.Outcome,
                    FontSize = 11.3,
                    Foreground = (Brush)FindResource("TextSecondaryBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }

            card.Child = stack;
            ContentHost.Children.Add(card);
        }

        if (pages > 1)
            ContentHost.Children.Add(MakeCorePagerBar(_corePage, pages));
    }

    // ==================== SHARED COMPACT UI HELPERS ====================

    private Button MakeLayerPill(string tierCode, string label, string dotKey, string activeBgKey, bool active, Action onClick)
    {
        var inner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        inner.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = (Brush)FindResource(dotKey),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4.5, 0)
        });
        inner.Children.Add(new TextBlock
        {
            Text = $"{tierCode} {label}",
            FontSize = 10.6,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal
        });

        var btn = new Button
        {
            Content = inner,
            Style = (Style)FindResource("SubtlePillButtonStyle"),
            Padding = new Thickness(7, 3, 7.5, 3),
            Margin = new Thickness(0, 0, 4.5, 4),
            Background = ThemeManager.GetBrush(active ? activeBgKey : "SurfaceSubtleBrush"),
            Foreground = (Brush)FindResource(active ? dotKey : "TextSecondaryBrush")
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private Button MakeTinyFilterPill(string label, bool active, Action onClick)
    {
        var btn = new Button
        {
            Content = label,
            Style = (Style)FindResource("SubtlePillButtonStyle"),
            Padding = new Thickness(7.5, 2.5, 7.5, 2.5),
            FontSize = 10.6,
            Margin = new Thickness(0, 0, 4.5, 3),
            Background = ThemeManager.GetBrush(active ? "AccentSoftBrush" : "SurfaceSubtleBrush"),
            Foreground = (Brush)FindResource(active ? "AccentBrush" : "TextSecondaryBrush"),
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private Button MakeSubtleActionPill(string label, Action onClick, bool accent = false)
    {
        var btn = new Button
        {
            Content = label,
            Style = (Style)FindResource(accent ? "PrimaryPillButtonStyle" : "SubtlePillButtonStyle"),
            Padding = new Thickness(9, 3.5, 9, 3.5),
            FontSize = 11,
            Margin = new Thickness(0, 0, 5, 4)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private Border MakeTinyCardAction(string text, Action onClick, bool highlight = false)
    {
        var b = new Border
        {
            Background = ThemeManager.GetBrush(highlight ? "AccentSoftBrush" : "SurfaceSubtleBrush"),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(4, 0, 0, 0),
            Cursor = Cursors.Hand
        };
        b.Child = new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontWeight = highlight ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = (Brush)FindResource(highlight ? "AccentBrush" : "TextSecondaryBrush")
        };
        b.MouseEnter += (_, _) => b.Background = ThemeManager.GetBrush("SurfaceHoverBrush");
        b.MouseLeave += (_, _) => b.Background = ThemeManager.GetBrush(highlight ? "AccentSoftBrush" : "SurfaceSubtleBrush");
        b.MouseLeftButtonUp += (_, e) => { onClick(); e.Handled = true; };
        return b;
    }

    private Border MakeCoreSearchBar(string placeholderText, Action onSubmit)
    {
        var searchBorder = new Border
        {
            Background = ThemeManager.GetBrush("CardBgBrush"),
            BorderBrush = ThemeManager.GetBrush("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9.5),
            Padding = new Thickness(10, 5.5, 8, 5.5),
            Margin = new Thickness(0, 0, 0, 8)
        };
        var grid = new Grid();
        var placeholder = new TextBlock
        {
            Text = placeholderText,
            FontSize = 11.6,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = string.IsNullOrEmpty(_coreSearch) ? Visibility.Visible : Visibility.Collapsed
        };
        var box = new TextBox
        {
            Text = _coreSearch,
            Background = Brushes.Transparent,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            CaretBrush = (Brush)FindResource("AccentBrush"),
            BorderThickness = new Thickness(0),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        box.TextChanged += (_, _) =>
        {
            _coreSearch = box.Text.Trim();
            placeholder.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; onSubmit(); }
        };
        grid.Children.Add(placeholder);
        grid.Children.Add(box);
        searchBorder.Child = grid;
        return searchBorder;
    }

    private (Border Container, TextBox Box) MakeInlineInputBox(string placeholderText, string initial = "", int maxLen = 160, bool multiline = false)
    {
        var container = new Border
        {
            Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
            BorderBrush = ThemeManager.GetBrush("DividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 0, 0, 6)
        };
        var grid = new Grid();
        var hint = new TextBlock
        {
            Text = placeholderText,
            FontSize = 11.3,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            IsHitTestVisible = false,
            VerticalAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            Visibility = string.IsNullOrEmpty(initial) ? Visibility.Visible : Visibility.Collapsed
        };
        var box = new TextBox
        {
            Text = initial,
            MaxLength = maxLen,
            AcceptsReturn = multiline,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = multiline ? 46 : 20,
            Background = Brushes.Transparent,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            CaretBrush = (Brush)FindResource("AccentBrush"),
            BorderThickness = new Thickness(0),
            FontSize = 11.8
        };
        box.TextChanged += (_, _) => hint.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
        grid.Children.Add(hint);
        grid.Children.Add(box);
        container.Child = grid;
        return (container, box);
    }

    private DockPanel MakeCorePagerBar(int currentPage, int totalPages)
    {
        var pager = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
        var prev = MakeSubtleActionPill("← 上一页", () => { if (_corePage > 0) { _corePage--; RenderCurrentTab(animateFade: false); } });
        prev.IsEnabled = currentPage > 0;
        var next = MakeSubtleActionPill("下一页 →", () => { if (_corePage + 1 < totalPages) { _corePage++; RenderCurrentTab(animateFade: false); } });
        next.IsEnabled = currentPage + 1 < totalPages;
        DockPanel.SetDock(prev, Dock.Left);
        DockPanel.SetDock(next, Dock.Right);
        pager.Children.Add(prev);
        pager.Children.Add(next);
        pager.Children.Add(new TextBlock
        {
            Text = $"{currentPage + 1} / {totalPages}",
            FontSize = 11,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        return pager;
    }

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
