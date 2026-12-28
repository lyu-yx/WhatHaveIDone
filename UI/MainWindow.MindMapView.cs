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
    // ==================== INTERACTIVE IDEA MIND-MAP PAGE ====================

    private void RenderMindMapView(bool animateGraph = false)
    {
        var sheetBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };

        bool isAutoActive = _mindMaps.ActiveSheetId == MindMapStore.AutoWorkspaceSheetId
                            || !_mindMaps.Sheets.Any(s => s.Id == _mindMaps.ActiveSheetId);
        if (isAutoActive) _mindMaps.ActiveSheetId = MindMapStore.AutoWorkspaceSheetId;

        sheetBar.Children.Add(MakeSheetTabPill("全局脉络", MindMapStore.AutoWorkspaceSheetId, isAutoActive));

        foreach (var s in _mindMaps.Sheets.OrderByDescending(x => x.UpdatedAt))
        {
            sheetBar.Children.Add(MakeSheetTabPill(s.Title, s.Id, s.Id == _mindMaps.ActiveSheetId));
        }

        var newSheetBtn = new Button
        {
            Content = "+ 新导图",
            Style = (Style)FindResource("SubtlePillButtonStyle"),
            Padding = new Thickness(8, 3.5, 8, 3.5),
            FontSize = 11,
            Margin = new Thickness(0, 0, 5, 4)
        };
        newSheetBtn.Click += (_, _) =>
        {
            var created = new MindMapSheet
            {
                Title = "新思路",
                Root = new MindMapNode
                {
                    Label = "核心想法",
                    Children =
                    {
                        new MindMapNode { Label = "核心目标" },
                        new MindMapNode { Label = "实现路径" },
                        new MindMapNode { Label = "待验证点" }
                    }
                }
            };
            _mindMaps.Sheets.Insert(0, created);
            _mindMaps.ActiveSheetId = created.Id;
            _mindMapFocusEditNodeId = created.Root.Id;
            MindMapEngine.Save(DataDir, _mindMaps);
            RenderCurrentTab(animateFade: true);
        };
        sheetBar.Children.Add(newSheetBtn);

        if (!isAutoActive)
        {
            var delBtn = new Button
            {
                Content = "删除当前导图",
                Style = (Style)FindResource("SubtlePillButtonStyle"),
                Padding = new Thickness(8, 3.5, 8, 3.5),
                FontSize = 11,
                Foreground = ThemeManager.GetBrush("TextMutedBrush"),
                Margin = new Thickness(0, 0, 0, 4)
            };
            delBtn.Click += (_, _) =>
            {
                _cameras.Remove(_mindMaps.ActiveSheetId);
                _mindMaps.Sheets.RemoveAll(x => x.Id == _mindMaps.ActiveSheetId);
                _mindMaps.ActiveSheetId = MindMapStore.AutoWorkspaceSheetId;
                MindMapEngine.Save(DataDir, _mindMaps);
                RenderCurrentTab(animateFade: true);
            };
            sheetBar.Children.Add(delBtn);
        }

        ContentHost.Children.Add(sheetBar);

        var inputCard = new Border
        {
            Background = ThemeManager.GetBrush("CardBgBrush"),
            BorderBrush = (Brush)FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10.5),
            Padding = new Thickness(10, 6, 7, 6),
            Margin = new Thickness(0, 0, 0, 9)
        };

        var inputGrid = new Grid();
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var placeholder = new TextBlock
        {
            Text = "输入想法，按回车生成思维导图…",
            FontSize = 11.8,
            Foreground = ThemeManager.GetBrush("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = string.IsNullOrEmpty(_mindMapIdeaDraft) ? Visibility.Visible : Visibility.Collapsed
        };

        var ideaBox = new TextBox
        {
            Text = _mindMapIdeaDraft,
            Background = Brushes.Transparent,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            CaretBrush = (Brush)FindResource("AccentBrush"),
            BorderThickness = new Thickness(0),
            FontSize = 12.2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        ideaBox.TextChanged += (_, _) =>
        {
            _mindMapIdeaDraft = ideaBox.Text;
            placeholder.Visibility = string.IsNullOrEmpty(ideaBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        };

        var generateBtn = new Button
        {
            Content = _isGeneratingMindMap ? "梳理中…" : "✦ 梳理",
            Style = (Style)FindResource("PrimaryPillButtonStyle"),
            Padding = new Thickness(11, 4.5, 11, 4.5),
            FontSize = 11.5,
            IsEnabled = !_isGeneratingMindMap
        };

        async Task SubmitIdeaAsync()
        {
            var idea = ideaBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(idea) || _isGeneratingMindMap) return;
            await BuildAiMindMapFromInputAsync(idea);
        }

        generateBtn.Click += async (_, _) => await SubmitIdeaAsync();
        ideaBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                await SubmitIdeaAsync();
            }
        };

        Grid.SetColumn(placeholder, 0);
        Grid.SetColumn(ideaBox, 0);
        Grid.SetColumn(generateBtn, 1);
        inputGrid.Children.Add(placeholder);
        inputGrid.Children.Add(ideaBox);
        inputGrid.Children.Add(generateBtn);
        inputCard.Child = inputGrid;
        ContentHost.Children.Add(inputCard);

        var activeSheet = isAutoActive
            ? MindMapEngine.BuildAutoWorkspaceSheet(_memory, _sessions)
            : _mindMaps.Sheets.First(s => s.Id == _mindMaps.ActiveSheetId);

        string cameraKey = activeSheet.Id;
        if (isAutoActive)
        {
            activeSheet.Root.IsCollapsed = _autoFolded.Contains(activeSheet.Root.Id);
            foreach (var branch in activeSheet.Root.Children)
                branch.IsCollapsed = _autoFolded.Contains(branch.Id);
        }
        double canvasHeight = Math.Max(270, (ActualHeight > 0 ? ActualHeight : Height) - 302);
        var focusNodeId = _mindMapFocusEditNodeId;
        _mindMapFocusEditNodeId = null;

        var viewport = MindMapEngine.CreateInteractiveViewport(
            this,
            activeSheet,
            isReadOnlyAutoSheet: isAutoActive,
            autoFocusEditNodeId: focusNodeId,
            viewportHeight: canvasHeight,
            onAddChild: node =>
            {
                if (isAutoActive)
                {
                    var cloned = CloneAutoSheetAndFindNode(activeSheet, node, out var mapped);
                    node = mapped;
                    activeSheet = cloned;
                    isAutoActive = false;
                }
                node.IsCollapsed = false;
                var child = new MindMapNode { Label = "新分支思路" };
                node.Children.Add(child);
                activeSheet.UpdatedAt = DateTimeOffset.Now;
                _mindMapFocusEditNodeId = child.Id;
                MindMapEngine.Save(DataDir, _mindMaps);
                RenderCurrentTab(animateFade: false);
            },
            onAiExpandNode: async node =>
            {
                if (_isGeneratingMindMap) return;
                if (isAutoActive)
                {
                    var cloned = CloneAutoSheetAndFindNode(activeSheet, node, out var mapped);
                    node = mapped;
                    activeSheet = cloned;
                    isAutoActive = false;
                }
                await ExpandNodeWithAiAsync(activeSheet, node);
            },
            onRenameNode: (node, newText) =>
            {
                if (isAutoActive)
                {
                    var cloned = CloneAutoSheetAndFindNode(activeSheet, node, out var mapped);
                    node = mapped;
                    activeSheet = cloned;
                    isAutoActive = false;
                }
                node.Label = newText;
                if (node == activeSheet.Root)
                    activeSheet.Title = newText.Length <= 10 ? newText : newText[..10];
                activeSheet.UpdatedAt = DateTimeOffset.Now;
                MindMapEngine.Save(DataDir, _mindMaps);
                RenderCurrentTab(animateFade: false);
            },
            onToggleCheck: node =>
            {
                if (isAutoActive)
                {
                    var cloned = CloneAutoSheetAndFindNode(activeSheet, node, out var mapped);
                    node = mapped;
                    activeSheet = cloned;
                    isAutoActive = false;
                }
                node.IsChecked = !node.IsChecked;
                activeSheet.UpdatedAt = DateTimeOffset.Now;
                MindMapEngine.Save(DataDir, _mindMaps);
                RenderCurrentTab(animateFade: false);
            },
            onToggleFold: node =>
            {
                node.IsCollapsed = !node.IsCollapsed;
                if (!isAutoActive) MindMapEngine.Save(DataDir, _mindMaps);
                else if (node.IsCollapsed) _autoFolded.Add(node.Id);
                else _autoFolded.Remove(node.Id);
                RenderCurrentTab(animateFade: false);
            },
            onDeleteNode: (parent, node) =>
            {
                if (isAutoActive)
                {
                    var cloned = CloneAutoSheetAndFindPair(activeSheet, parent, node, out var mp, out var mn);
                    parent = mp;
                    node = mn;
                    activeSheet = cloned;
                    isAutoActive = false;
                }
                parent.Children.Remove(node);
                activeSheet.UpdatedAt = DateTimeOffset.Now;
                MindMapEngine.Save(DataDir, _mindMaps);
                RenderCurrentTab(animateFade: false);
            },
            animateEntrance: animateGraph,
            camera: _cameras.GetValueOrDefault(cameraKey),
            remember: camera => _cameras[cameraKey] = camera);

        ContentHost.Children.Add(viewport);
    }

    private Button MakeSheetTabPill(string title, string sheetId, bool active)
    {
        var btn = new Button
        {
            Content = title,
            Style = (Style)FindResource("SubtlePillButtonStyle"),
            Padding = new Thickness(9, 3.5, 9, 3.5),
            FontSize = 11.2,
            Margin = new Thickness(0, 0, 5, 4),
            Background = ThemeManager.GetBrush(active ? "AccentSoftBrush" : "SurfaceSubtleBrush"),
            Foreground = (Brush)FindResource(active ? "AccentBrush" : "TextPrimaryBrush")
        };
        btn.Click += (_, _) =>
        {
            _mindMaps.ActiveSheetId = sheetId;
            MindMapEngine.Save(DataDir, _mindMaps);
            RenderCurrentTab(animateFade: true);
        };
        return btn;
    }

    private MindMapSheet CloneAutoSheetAndFindNode(MindMapSheet autoSheet, MindMapNode target, out MindMapNode mappedTarget)
    {
        MindMapNode? found = null;
        MindMapNode CloneTrack(MindMapNode src)
        {
            var c = new MindMapNode
            {
                Label = src.Label,
                Note = src.Note,
                IsChecked = src.IsChecked,
                IsCollapsed = src.IsCollapsed
            };
            if (ReferenceEquals(src, target)) found = c;
            foreach (var ch in src.Children)
                c.Children.Add(CloneTrack(ch));
            return c;
        }

        var root = CloneTrack(autoSheet.Root);
        var sheet = new MindMapSheet { Title = "脉络梳理", UpdatedAt = DateTimeOffset.Now, Root = root };
        if (_cameras.TryGetValue(autoSheet.Id, out var view)) _cameras[sheet.Id] = view;
        _mindMaps.Sheets.Insert(0, sheet);
        _mindMaps.ActiveSheetId = sheet.Id;
        mappedTarget = found ?? root;
        return sheet;
    }

    private MindMapSheet CloneAutoSheetAndFindPair(
        MindMapSheet autoSheet,
        MindMapNode targetParent,
        MindMapNode targetChild,
        out MindMapNode mappedParent,
        out MindMapNode mappedChild)
    {
        MindMapNode? fp = null, fc = null;
        MindMapNode CloneTrack(MindMapNode src)
        {
            var c = new MindMapNode
            {
                Label = src.Label,
                Note = src.Note,
                IsChecked = src.IsChecked,
                IsCollapsed = src.IsCollapsed
            };
            if (ReferenceEquals(src, targetParent)) fp = c;
            if (ReferenceEquals(src, targetChild)) fc = c;
            foreach (var ch in src.Children)
                c.Children.Add(CloneTrack(ch));
            return c;
        }

        var root = CloneTrack(autoSheet.Root);
        var sheet = new MindMapSheet { Title = "脉络梳理", UpdatedAt = DateTimeOffset.Now, Root = root };
        if (_cameras.TryGetValue(autoSheet.Id, out var view)) _cameras[sheet.Id] = view;
        _mindMaps.Sheets.Insert(0, sheet);
        _mindMaps.ActiveSheetId = sheet.Id;
        mappedParent = fp ?? root;
        mappedChild = fc ?? root;
        return sheet;
    }

    private async Task BuildAiMindMapFromInputAsync(string idea)
    {
        _isGeneratingMindMap = true;
        FooterStatusText.Text = "正在梳理思路并构建思维导图…";
        RenderCurrentTab(animateFade: false);

        try
        {
            var contextHint = _memory.CurrentFocus;
            var aiTree = await GeminiClient.GenerateMindMapTreeAsync(
                idea,
                contextHint,
                isSubBranchExpansion: false,
                _lifetime.Token,
                canConsumeApiCall: () => CallsToday() < _settings.DailyCallLimit,
                recordApiSuccess: tok =>
                {
                    _memory.RefreshUsage(DateTime.Today);
                    _memory.ApiCallsToday++;
                    _memory.EstimatedTokensToday += tok;
                    SaveMemory();
                    Dispatcher.BeginInvoke(UpdateFooterBadges);
                });

            var rootNode = MindMapEngine.ConvertFromAi(aiTree);
            var shortTitle = rootNode.Label.Length <= 10 ? rootNode.Label : rootNode.Label[..10];
            var sheet = new MindMapSheet
            {
                Title = shortTitle,
                UpdatedAt = DateTimeOffset.Now,
                Root = rootNode
            };
            _mindMaps.Sheets.Insert(0, sheet);
            _mindMaps.ActiveSheetId = sheet.Id;
            _mindMapIdeaDraft = "";
            MindMapEngine.Save(DataDir, _mindMaps);

            FooterStatusText.Text = $"已生成思维导图：{rootNode.Label}";
            _isGeneratingMindMap = false;
            ContentHost.Children.Clear();
            RenderMindMapView(animateGraph: true);
        }
        catch (Exception ex)
        {
            _isGeneratingMindMap = false;
            FooterStatusText.Text = $"导图梳理未完成：{GeminiClient.RedactSecrets(ex.Message)}";
            RenderCurrentTab(animateFade: false);
        }
    }

    private async Task ExpandNodeWithAiAsync(MindMapSheet sheet, MindMapNode node)
    {
        _isGeneratingMindMap = true;
        FooterStatusText.Text = $"正在向下发散节点：{node.Label}…";
        RenderCurrentTab(animateFade: false);

        try
        {
            var contextHint = $"{sheet.Root.Label} -> {node.Label}";
            var aiSub = await GeminiClient.GenerateMindMapTreeAsync(
                node.Label,
                contextHint,
                isSubBranchExpansion: true,
                _lifetime.Token,
                canConsumeApiCall: () => CallsToday() < _settings.DailyCallLimit,
                recordApiSuccess: tok =>
                {
                    _memory.RefreshUsage(DateTime.Today);
                    _memory.ApiCallsToday++;
                    _memory.EstimatedTokensToday += tok;
                    SaveMemory();
                    Dispatcher.BeginInvoke(UpdateFooterBadges);
                });

            node.IsCollapsed = false;
            foreach (var ch in aiSub.Children.Where(c => !string.IsNullOrWhiteSpace(c.Label)))
                node.Children.Add(MindMapEngine.ConvertFromAi(ch));

            sheet.UpdatedAt = DateTimeOffset.Now;
            MindMapEngine.Save(DataDir, _mindMaps);
            FooterStatusText.Text = $"已为「{node.Label}」扩展 {aiSub.Children.Count} 个子思路";
            _isGeneratingMindMap = false;
            ContentHost.Children.Clear();
            RenderMindMapView(animateGraph: true);
        }
        catch (Exception ex)
        {
            _isGeneratingMindMap = false;
            FooterStatusText.Text = $"节点发散未完成：{GeminiClient.RedactSecrets(ex.Message)}";
            RenderCurrentTab(animateFade: false);
        }
    }
}
