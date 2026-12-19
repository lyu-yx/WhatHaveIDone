using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    // 4-Tier Memory Pyramid inside the Sidebar's 「记忆」 Tab (Zero Popup Windows!):
    //   0 = L2 我的记忆（已确认个人记忆 & 同步归纳结论，高可信度）
    //   1 = L1 本地提取（0 Token 自动抽取的候选结论，可一键升格为 L2）
    //   2 = L3 方向共识（跨会话项目方向、锁定判断、Dreaming 待审建议与交接简报）
    //   3 = L4 跨端共享（本地 MCP 双向中枢 + 跨 Agent 原文指令秒搜）
    private int _coreSubTab;
    private string _coreSearch = "";
    private int _corePage;
    private bool _showRetiredInCore;
    private bool _addingPersonalMemory;
    private bool _addingDirection;
    private string? _editingMemoryId;
    private readonly HashSet<string> _expandedEvidenceIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expandedDirectionIds = new(StringComparer.OrdinalIgnoreCase);
    private const int CorePageSize = 8;

    private void RenderCoreMemoryView()
    {
        var work = _memory.Work;
        var enabled = EnabledSources();
        var allInstructions = work.Core
            .Where(x => enabled.Contains(x.Agent.Contains("Cage") ? "Claude Code" : x.Agent)
                        && !x.Sources.Any(work.Forgotten.Contains))
            .ToArray();

        var allCards = PersonalMemory.Load(DataDir, work).Concat(CoreDigest.Build(work, allInstructions)).ToList();

        // Strictly separate L2 (confirmed personal memories & synced conclusions) from L1 (raw local extractions)!
        var l2Cards = allCards.Where(c => c.Content.Origin is "我的记忆" or "同步归纳").ToList();
        var l1Cards = allCards.Where(c => c.Content.Origin is not ("我的记忆" or "同步归纳")).ToList();

        // 1. Sleek 4-Layer Pyramid Selector Bar (L2 | L1 | L3 | L4)
        var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };

        if (_coreSubTab == 0)
        {
            var addMemBtn = MakeSubtleActionPill(_addingPersonalMemory ? "收起" : "＋ 记一条", () =>
            {
                _addingPersonalMemory = !_addingPersonalMemory;
                RenderCurrentTab(animateFade: false);
            }, accent: !_addingPersonalMemory);
            DockPanel.SetDock(addMemBtn, Dock.Right);
            topBar.Children.Add(addMemBtn);
        }
        else if (_coreSubTab == 2)
        {
            var addDirBtn = MakeSubtleActionPill(_addingDirection ? "收起" : "＋ 新方向", () =>
            {
                _addingDirection = !_addingDirection;
                RenderCurrentTab(animateFade: false);
            }, accent: !_addingDirection);
            DockPanel.SetDock(addDirBtn, Dock.Right);
            topBar.Children.Add(addDirBtn);
        }

        var layerBar = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var pendingCount = work.Pending.Count;

        layerBar.Children.Add(MakeLayerPill("L2", $"我的记忆 {l2Cards.Count}", "AccentBrush", "AccentSoftBrush", _coreSubTab == 0,
            () => { _coreSubTab = 0; _corePage = 0; RenderCurrentTab(animateFade: false); }));

        layerBar.Children.Add(MakeLayerPill("L1", $"本地提取 {l1Cards.Count}", "CatEngBarBrush", "CatEngBgBrush", _coreSubTab == 1,
            () => { _coreSubTab = 1; _corePage = 0; RenderCurrentTab(animateFade: false); }));

        layerBar.Children.Add(MakeLayerPill("L3",
            pendingCount > 0 ? $"方向共识 · {pendingCount}待审" : $"方向共识 {work.Directions.Count}",
            "CatExploreBarBrush", "CatExploreBgBrush", _coreSubTab == 2,
            () => { _coreSubTab = 2; RenderCurrentTab(animateFade: false); }));

        layerBar.Children.Add(MakeLayerPill("L4", "跨端共享", "CatWorkBarBrush", "CatWorkBgBrush", _coreSubTab == 3,
            () => { _coreSubTab = 3; _corePage = 0; RenderCurrentTab(animateFade: false); }));

        topBar.Children.Add(layerBar);
        ContentHost.Children.Add(topBar);

        switch (_coreSubTab)
        {
            case 0:
                RenderL2CuratedMemories(l2Cards, work);
                break;
            case 1:
                RenderL1LocalExtractions(l1Cards, work);
                break;
            case 2:
                RenderL3DirectionsView(work, enabled);
                break;
            default:
                RenderL4SharedMcpAndSearch(allInstructions, work);
                break;
        }
    }

    // ==================== L2: 我的记忆 & 同步归纳（已确认高可信层） ====================

    private void RenderL2CuratedMemories(List<MemoryCard> l2Cards, Workspace work)
    {
        if (_addingPersonalMemory)
            ContentHost.Children.Add(MakeQuickAddPersonalMemoryCard());

        ContentHost.Children.Add(MakeCoreSearchBar("搜索 L2 已确认记忆与同步归纳…", () =>
        {
            _corePage = 0;
            RenderCurrentTab(animateFade: false);
        }));

        var filtered = string.IsNullOrWhiteSpace(_coreSearch)
            ? l2Cards
            : l2Cards.Where(c => CoreDigest.Matches(c, _coreSearch)).ToList();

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
            Text = $"L2 核心层 · {filtered.Count} 条已确认结论 · 第 {_corePage + 1}/{pages} 页",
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
                string.IsNullOrWhiteSpace(_coreSearch) ? "L2 暂无已确认记忆" : $"L2 未匹配到「{_coreSearch}」",
                "你可以点右上角「＋ 记一条」写下重要结论，或在「L1 本地提取」中挑选有价值的候选结论一键升格到 L2。",
                prominent: false));
            return;
        }

        foreach (var card in filtered.Skip(_corePage * CorePageSize).Take(CorePageSize))
            ContentHost.Children.Add(MakeInlineMemoryCard(card, work, isL2: true));

        if (pages > 1)
            ContentHost.Children.Add(MakeCorePagerBar(_corePage, pages));
    }

    // ==================== L1: 本地提取（零成本自动抽取候选层） ====================

    private void RenderL1LocalExtractions(List<MemoryCard> l1Cards, Workspace work)
    {
        ContentHost.Children.Add(MakeCoreSearchBar("搜索 L1 本地自动提取的候选结论…", () =>
        {
            _corePage = 0;
            RenderCurrentTab(animateFade: false);
        }));

        var filtered = string.IsNullOrWhiteSpace(_coreSearch)
            ? l1Cards
            : l1Cards.Where(c => CoreDigest.Matches(c, _coreSearch)).ToList();

        int pages = Math.Max(1, (filtered.Count + CorePageSize - 1) / CorePageSize);
        _corePage = Math.Clamp(_corePage, 0, pages - 1);

        ContentHost.Children.Add(new TextBlock
        {
            Text = $"L1 本地提取层 · {filtered.Count} 条自动候选 · 0 Token 抽取 · 点「↑ 升格 L2」可沉淀为长期记忆",
            FontSize = 10.8,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 2, 7)
        });

        if (filtered.Count == 0)
        {
            ContentHost.Children.Add(MakeGlassCard(
                "L1 暂无匹配的本地提取记录",
                "随着本机 Claude / Cage / Codex / Antigravity 会话积累，这里会自动呈现零成本提取的候选结论。",
                prominent: false));
            return;
        }

        foreach (var card in filtered.Skip(_corePage * CorePageSize).Take(CorePageSize))
            ContentHost.Children.Add(MakeInlineMemoryCard(card, work, isL2: false));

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
            Text = "✦ 新增 L2 · 我的记忆",
            FontSize = 11.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("AccentBrush"),
            Margin = new Thickness(0, 0, 0, 7)
        });

        var titleBox = MakeInlineInputBox("标题（如：Colab GPU 成本策略）", maxLen: 48);
        var concBox = MakeInlineInputBox("核心结论（简明直接，一句话说清）", maxLen: 160, multiline: true);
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
            FooterStatusText.Text = $"已保存 L2 记忆「{t}」";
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

    private Border MakeInlineMemoryCard(MemoryCard card, Workspace work, bool isL2)
    {
        var row = card.Row;
        var summary = card.Content;
        bool isEditing = string.Equals(_editingMemoryId, row.Id, StringComparison.OrdinalIgnoreCase);
        bool showEvidence = _expandedEvidenceIds.Contains(row.Id);

        // Visually unmistakable contrast between L2 (elevated teal/lavender solid accent) vs L1 (subtle muted slate)
        var (barKey, bgKey, fgKey, badgeText) = isL2
            ? (summary.Origin == "我的记忆"
                ? ("AccentBrush", "AccentSoftBrush", "AccentBrush", "L2 · 我的记忆")
                : ("CatExploreBarBrush", "CatExploreBgBrush", "CatExploreFgBrush", "L2 · 同步归纳"))
            : ("CatEngBarBrush", "CatEngBgBrush", "CatEngFgBrush", "L1 · 本地提取");

        var border = new Border
        {
            Background = ThemeManager.GetBrush(isL2 ? "CardBgBrush" : "SurfaceSubtleBrush"),
            BorderBrush = ThemeManager.GetBrush(isEditing ? "FocusCardBorderBrush" : (isL2 ? "CardBorderBrush" : "DividerBrush")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 8.5)
        };
        AttachHoverGlow(border, isProminent: false);

        var outer = new Grid();
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(isL2 ? 3.5 : 2.2) });
        outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var bar = new Border
        {
            CornerRadius = new CornerRadius(1.5),
            Margin = new Thickness(0, 2, 0, 2),
            Background = (Brush)FindResource(barKey),
            Opacity = isL2 ? 0.92 : 0.55
        };
        Grid.SetColumn(bar, 0);
        outer.Children.Add(bar);

        var stack = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        Grid.SetColumn(stack, 1);
        outer.Children.Add(stack);

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(rightBtns, Dock.Right);

        if (!isL2 && !isEditing)
        {
            rightBtns.Children.Add(MakeTinyCardAction("↑ 升格 L2", () =>
            {
                work.Curated[row.Id] = new Digest(
                    DisclosureFilter.Clean(summary.Title),
                    DisclosureFilter.Clean(summary.Conclusion),
                    DisclosureFilter.Clean(summary.Basis),
                    "我的记忆");
                SaveMemory();
                FooterStatusText.Text = $"已升格至 L2 我的记忆：「{summary.Title}」";
                RenderCurrentTab(animateFade: false);
            }, highlight: true));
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
                editBtns.Children.Add(MakeSubtleActionPill("退回 L1", () =>
                {
                    work.Curated.Remove(row.Id);
                    SaveMemory();
                    _editingMemoryId = null;
                    FooterStatusText.Text = "已恢复为 L1 自动提取";
                    RenderCurrentTab(animateFade: false);
                }));
            }
            editBtns.Children.Add(MakeSubtleActionPill("保存至 L2", () =>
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
                _coreSubTab = 0;
                FooterStatusText.Text = "已保存至 L2 我的记忆";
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
                FontSize = isL2 ? 13.7 : 12.9,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource(isL2 ? "TextPrimaryBrush" : "TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 3.5)
            });

            stack.Children.Add(new TextBlock
            {
                Text = summary.Conclusion,
                FontSize = isL2 ? 12.4 : 11.9,
                LineHeight = 19.4,
                Foreground = (Brush)FindResource(isL2 ? "TextSecondaryBrush" : "TextMutedBrush"),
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

    // ==================== L3: 方向共识 & Dreaming 审阅 ====================

    private void RenderL3DirectionsView(Workspace work, string[] enabled)
    {
        if (_addingDirection)
            ContentHost.Children.Add(MakeQuickCreateDirectionCard(work, enabled));

        ContentHost.Children.Add(new TextBlock
        {
            Text = $"L3 方向共识层 · 沉淀长期项目目标、锁定判断与跨 Agent 交接简报（{work.Directions.Count} 个方向 · {work.Pending.Count} 条待审）",
            FontSize = 10.8,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 2, 8)
        });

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
                Text = $"✦ Dreaming 待审整理建议 · {work.Pending.Count}",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("AccentBrush"),
                Margin = new Thickness(0, 0, 0, 7)
            });

            foreach (var prop in work.Pending.ToArray())
            {
                var captured = prop;
                var dirName = work.Directions.FirstOrDefault(d => d.Id == captured.DirectionId)?.Name ?? "方向";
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
                        FooterStatusText.Text = $"已采纳建议并写入 L3 方向「{dirName}」";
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
                "尚未建立 L3 方向共识档案",
                "点击右上角「＋ 新方向」可为一个长期项目建立目标、验收标准与锁定判断，并一键复制交接简报（同时自动同步到 L4 MCP 的 get_project_briefing 工具）。",
                prominent: false));
            return;
        }

        foreach (var dir in work.Directions.OrderByDescending(d => d.Progress))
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
            Text = "✦ 新建 L3 · 方向共识档案",
            FontSize = 11.8,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("CatExploreFgBrush"),
            Margin = new Thickness(0, 0, 0, 7)
        });

        var nameBox = MakeInlineInputBox("方向名称（如：量化因子引擎 v2）", maxLen: 40);
        var goalBox = MakeInlineInputBox("核心目标与当前关键问题", maxLen: 160, multiline: true);
        var accBox = MakeInlineInputBox("验收标准（可选）", maxLen: 120);

        stack.Children.Add(nameBox.Container);
        stack.Children.Add(goalBox.Container);
        stack.Children.Add(accBox.Container);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0) };
        btns.Children.Add(MakeSubtleActionPill("取消", () =>
        {
            _addingDirection = false;
            RenderCurrentTab(animateFade: false);
        }));
        btns.Children.Add(MakeSubtleActionPill("创建方向", () =>
        {
            var nm = nameBox.Box.Text.Trim();
            if (string.IsNullOrWhiteSpace(nm)) { FooterStatusText.Text = "请输入方向名称"; return; }
            var data = ProjectResolver.Resolve(work, EvidenceIndex.Snapshot(enabled));
            var defaultProj = data.FirstOrDefault()?.Project ?? nm;
            work.Directions.Add(new Direction
            {
                Name = DisclosureFilter.Clean(nm),
                Goal = DisclosureFilter.Clean(goalBox.Box.Text.Trim()),
                Acceptance = DisclosureFilter.Clean(accBox.Box.Text.Trim()),
                Projects = [defaultProj]
            });
            SaveMemory();
            _addingDirection = false;
            FooterStatusText.Text = $"已创建 L3 方向「{nm}」";
            RenderCurrentTab(animateFade: false);
        }, accent: true));

        stack.Children.Add(btns);
        border.Child = stack;
        return border;
    }

    private Border MakeInlineDirectionCard(Workspace work, Direction dir)
    {
        bool expanded = _expandedDirectionIds.Contains(dir.Id);
        var notes = work.Notes.Where(n => n.DirectionId == dir.Id && !n.Revoked).ToList();

        var border = new Border
        {
            Background = ThemeManager.GetBrush("CardBgBrush"),
            BorderBrush = ThemeManager.GetBrush("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 8.5)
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
            Opacity = 0.88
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
            var sb = new System.Text.StringBuilder();
            foreach (var p in dir.Projects)
            {
                var built = ContextBuilder.Build(work, dir, p);
                if (!string.IsNullOrWhiteSpace(built)) sb.AppendLine(built);
            }
            var output = sb.Length > 0 ? sb.ToString().Trim() : $"# {dir.Name}\n目标：{dir.Goal}\n验收：{dir.Acceptance}";
            try { Clipboard.SetText(output); FooterStatusText.Text = $"已复制 L3「{dir.Name}」跨 Agent 交接简报"; }
            catch { FooterStatusText.Text = "剪贴板暂不可用"; }
        }, highlight: true));

        actions.Children.Add(MakeTinyCardAction(expanded ? "收起" : $"共识 ({notes.Count})", () =>
        {
            if (!_expandedDirectionIds.Remove(dir.Id)) _expandedDirectionIds.Add(dir.Id);
            RenderCurrentTab(animateFade: false);
        }));
        head.Children.Add(actions);

        head.Children.Add(new TextBlock
        {
            Text = dir.Name,
            FontFamily = (FontFamily)FindResource("DisplayFont"),
            FontSize = 13.6,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        stack.Children.Add(head);

        if (!string.IsNullOrWhiteSpace(dir.Goal))
        {
            stack.Children.Add(new TextBlock
            {
                Text = dir.Goal,
                FontSize = 12.1,
                LineHeight = 19,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap
            });
        }

        if (expanded)
        {
            if (!string.IsNullOrWhiteSpace(dir.Acceptance))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "验收：" + dir.Acceptance,
                    FontSize = 11.3,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 4)
                });
            }
            if (notes.Count == 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "暂无沉淀共识笔记，Dreaming 整理采纳后会显示在此。",
                    FontSize = 11.2,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }
            else
            {
                foreach (var n in notes.OrderByDescending(x => x.Locked).Take(8))
                {
                    var captured = n;
                    var noteRow = new DockPanel { Margin = new Thickness(0, 4, 0, 2) };
                    var lockBtn = MakeTinyCardAction(captured.Locked ? "已锁" : "锁定", () =>
                    {
                        var idx = work.Notes.IndexOf(captured);
                        if (idx >= 0)
                        {
                            work.Notes[idx] = captured with { Locked = !captured.Locked };
                            SaveMemory();
                            RenderCurrentTab(animateFade: false);
                        }
                    });
                    DockPanel.SetDock(lockBtn, Dock.Right);
                    noteRow.Children.Add(lockBtn);
                    noteRow.Children.Add(new TextBlock
                    {
                        Text = $"[{captured.Kind}] {captured.Text}",
                        FontSize = 11.6,
                        Foreground = (Brush)FindResource("TextPrimaryBrush"),
                        TextWrapping = TextWrapping.Wrap
                    });
                    stack.Children.Add(noteRow);
                }
            }
        }

        border.Child = outer;
        return border;
    }

    // ==================== L4: 跨端共享（本地 MCP 双向中枢 + 原文指令秒搜） ====================

    private void RenderL4SharedMcpAndSearch(Instruction[] allInstructions, Workspace work)
    {
        // L4 MCP Hub Status & 1-Click Registration Card
        var mcpCard = new Border
        {
            Background = ThemeManager.GetBrush("CardBgBrush"),
            BorderBrush = ThemeManager.GetBrush("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 9)
        };
        var mOuter = new Grid();
        mOuter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3.5) });
        mOuter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var mBar = new Border
        {
            CornerRadius = new CornerRadius(1.5),
            Margin = new Thickness(0, 2, 0, 2),
            Background = (Brush)FindResource("CatWorkBarBrush"),
            Opacity = 0.90
        };
        Grid.SetColumn(mBar, 0);
        mOuter.Children.Add(mBar);

        var mStack = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        Grid.SetColumn(mStack, 1);
        mOuter.Children.Add(mStack);

        var mHead = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var installBtn = MakeSubtleActionPill("一键接入 MCP", () =>
        {
            var report = McpInstaller.InstallAll();
            FooterStatusText.Text = report.Summary;
            _statusUntil = DateTimeOffset.Now.AddSeconds(25);
        }, accent: true);
        DockPanel.SetDock(installBtn, Dock.Right);
        mHead.Children.Add(installBtn);

        mHead.Children.Add(new TextBlock
        {
            Text = "L4 · 本地 MCP 跨端共享中枢",
            FontFamily = (FontFamily)FindResource("DisplayFont"),
            FontSize = 13.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("CatWorkFgBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        mStack.Children.Add(mHead);

        mStack.Children.Add(new TextBlock
        {
            Text = "已向 Claude Code / Codex / Antigravity 开放 8 个本地工具（读主线、查交接、搜原文 + 双向勾选/新增待办），无需服务器、100% 本地运行。",
            FontSize = 11.6,
            LineHeight = 18.2,
            Foreground = (Brush)FindResource("TextSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        mcpCard.Child = mOuter;
        ContentHost.Children.Add(mcpCard);

        // Cross-Agent Raw Instruction Full-Text Search
        ContentHost.Children.Add(MakeCoreSearchBar("跨 Agent 原文指令秒搜（Claude / Cage / Codex / Antigravity）…", () =>
        {
            _corePage = 0;
            RenderCurrentTab(animateFade: false);
        }));

        var matched = CoreMemory.SearchCore(allInstructions, _coreSearch, true);
        int pages = Math.Max(1, (matched.Length + CorePageSize - 1) / CorePageSize);
        _corePage = Math.Clamp(_corePage, 0, pages - 1);

        ContentHost.Children.Add(new TextBlock
        {
            Text = $"{matched.Length} 条跨端原文指令 · 0 Token 瞬时检索 · 第 {_corePage + 1}/{pages} 页",
            FontSize = 10.8,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            Margin = new Thickness(2, 0, 0, 7)
        });

        if (matched.Length == 0)
        {
            ContentHost.Children.Add(MakeGlassCard("未匹配到历史指令", "尝试换一个关键词，或在设置中点击「重新扫描会话」。", prominent: false));
            return;
        }

        foreach (var item in matched.Skip(_corePage * CorePageSize).Take(CorePageSize))
        {
            var captured = item;
            var card = new Border
            {
                Background = ThemeManager.GetBrush("CardBgBrush"),
                BorderBrush = ThemeManager.GetBrush("CardBorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(11.5, 9, 11.5, 9),
                Margin = new Thickness(0, 0, 0, 7.5)
            };
            AttachHoverGlow(card, isProminent: false);

            var stack = new StackPanel();
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var saveBtn = MakeTinyCardAction("↑ 存为 L2", () =>
            {
                _editingMemoryId = captured.Id;
                _coreSubTab = 0;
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
            }, highlight: true);
            DockPanel.SetDock(saveBtn, Dock.Right);
            top.Children.Add(saveBtn);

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
            FontSize = 10.8,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal
        });

        var btn = new Button
        {
            Content = inner,
            Style = (Style)FindResource("SubtlePillButtonStyle"),
            Padding = new Thickness(7.5, 3.5, 8, 3.5),
            Margin = new Thickness(0, 0, 4.5, 4),
            Background = ThemeManager.GetBrush(active ? activeBgKey : "SurfaceSubtleBrush"),
            Foreground = (Brush)FindResource(active ? dotKey : "TextSecondaryBrush")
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
            Margin = new Thickness(4, 0, 0, 4)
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
                     where !d.Paused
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
