using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using IOPath = System.IO.Path;
using WpfPath = System.Windows.Shapes.Path;

namespace WhatHaveIDone;

internal sealed class MindMapAiNode
{
    public string Label { get; set; } = "";
    public string Note { get; set; } = "";
    public List<MindMapAiNode> Children { get; set; } = new();
}

internal sealed class MindMapNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Label { get; set; } = "";
    public string Note { get; set; } = "";
    public bool IsChecked { get; set; }
    public bool IsCollapsed { get; set; }
    public List<MindMapNode> Children { get; set; } = new();
}

internal sealed class MindMapSheet
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Title { get; set; } = "新思路";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    public MindMapNode Root { get; set; } = new() { Label = "核心想法" };
}

internal sealed class MindMapStore
{
    public const string AutoWorkspaceSheetId = "__auto_workspace__";
    public string ActiveSheetId { get; set; } = AutoWorkspaceSheetId;
    public List<MindMapSheet> Sheets { get; set; } = new();
}

internal static class MindMapEngine
{
    internal sealed record Camera(double Scale, double X, double Y);

    private static readonly Color[] BranchColorsDark =
    [
        Color.FromRgb(152, 184, 216), Color.FromRgb(150, 198, 175),
        Color.FromRgb(187, 170, 209), Color.FromRgb(212, 163, 137), Color.FromRgb(125, 196, 196)
    ];

    private static readonly Color[] BranchColorsLight =
    [
        Color.FromRgb(72, 103, 139), Color.FromRgb(63, 112, 91),
        Color.FromRgb(111, 87, 141), Color.FromRgb(150, 85, 60), Color.FromRgb(45, 110, 112)
    ];

    public static MindMapStore Load(string dataDir) =>
        AtomicJson.Load<MindMapStore>(IOPath.Combine(dataDir, "mindmaps.json")) ?? new();

    public static void Save(string dataDir, MindMapStore store) =>
        AtomicJson.Save(IOPath.Combine(dataDir, "mindmaps.json"), store);

    public static MindMapNode ConvertFromAi(MindMapAiNode ai)
    {
        var node = new MindMapNode
        {
            Label = string.IsNullOrWhiteSpace(ai.Label) ? "未命名节点" : ai.Label.Trim(),
            Note = ai.Note?.Trim() ?? ""
        };
        if (ai.Children is { Count: > 0 })
        {
            foreach (var child in ai.Children.Where(c => !string.IsNullOrWhiteSpace(c.Label)))
                node.Children.Add(ConvertFromAi(child));
        }
        return node;
    }

    public static MindMapNode CloneNode(MindMapNode src)
    {
        var copy = new MindMapNode
        {
            Label = src.Label,
            Note = src.Note,
            IsChecked = src.IsChecked,
            IsCollapsed = src.IsCollapsed
        };
        foreach (var ch in src.Children)
            copy.Children.Add(CloneNode(ch));
        return copy;
    }

    /// <summary>
    /// Zero-token automatic Mind-Map projection of the user's living topics & next steps.
    /// </summary>
    public static MindMapSheet BuildAutoWorkspaceSheet(MemoryDocument memory, IReadOnlyList<SessionRecord> sessions)
    {
        var root = new MindMapNode
        {
            Id = "root-auto",
            Label = "当前工作全局脉络",
            Note = memory.CurrentFocus
        };

        foreach(var direction in memory.Work.Directions.Where(d=>!d.Paused).Take(5))
        {
            var node=new MindMapNode{Id="dir-"+direction.Id,Label=direction.Name,Note=direction.Goal};
            foreach(var item in direction.Items.Where(i=>i.State!="已放弃").Take(4))
                node.Children.Add(new MindMapNode{Id=item.Id,Label=item.Text,Note=item.State,IsChecked=item.State=="已完成"});
            foreach(var n in memory.Work.Notes.Where(n=>n.DirectionId==direction.Id&&!n.Revoked &&
                !memory.Work.Notes.Any(x=>x.Replaces==n.Id&&!x.Revoked)).TakeLast(2))
                node.Children.Add(new MindMapNode{Id=n.Id,Label=n.Kind+" · "+n.Text,Note="依据 "+n.Sources.Length+" 条"});
            root.Children.Add(node);
        }
        if (memory.Topics.Count > 0)
        {
            foreach (var t in memory.Topics.OrderByDescending(x => x.LastActivity).Take(5))
            {
                var branch = new MindMapNode
                {
                    Id = "t-" + t.TopicId,
                    Label = t.Title,
                    Note = t.ContextSummary,
                    IsChecked = t.Status == "已告一段落"
                };
                foreach (var goal in t.NextGoals.Take(2))
                {
                    branch.Children.Add(new MindMapNode
                    {
                        Label = goal,
                        IsChecked = false
                    });
                }
                foreach (var done in t.DoneItems.Take(2))
                {
                    branch.Children.Add(new MindMapNode
                    {
                        Label = done,
                        IsChecked = true
                    });
                }
                root.Children.Add(branch);
            }
        }
        else if(root.Children.Count>0) return new MindMapSheet{Id=MindMapStore.AutoWorkspaceSheetId,Title="全局脉络",Root=root};
        else if (sessions.Count > 0)
        {
            foreach (var g in sessions.Where(s => !s.IsIndexOnly)
                         .GroupBy(s => !SessionReader.IsNoisyFolderName(s.ProjectName) ? s.ProjectName : s.Source)
                         .Take(4))
            {
                var branch = new MindMapNode { Id = "group-" + g.Key, Label = g.Key };
                foreach (var s in g.Take(2))
                    branch.Children.Add(new MindMapNode { Label = s.Title });
                root.Children.Add(branch);
            }
        }
        else
        {
            root.Children.Add(new MindMapNode
            {
                Id = "empty-auto", Label = "在上方输入任意想法",
                Children = { new MindMapNode { Label = "回车即可自动拆解为结构化思维导图" } }
            });
        }

        return new MindMapSheet
        {
            Id = MindMapStore.AutoWorkspaceSheetId,
            Title = "全局脉络",
            Root = root
        };
    }

    // ==================== INTERACTIVE BEZIER MIND-MAP CANVAS ====================

    private sealed class LayoutItem
    {
        public required MindMapNode Node { get; init; }
        public required MindMapNode? Parent { get; init; }
        public required int Depth { get; init; }
        public required int BranchIndex { get; init; }
        public required Border Visual { get; init; }
        public Size MeasuredSize { get; set; }
        public double SubtreeHeight { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public List<LayoutItem> Children { get; } = new();
    }

    public static Border CreateInteractiveViewport(
        FrameworkElement resourceHost,
        MindMapSheet sheet,
        bool isReadOnlyAutoSheet,
        string? autoFocusEditNodeId,
        double viewportHeight,
        Action<MindMapNode> onAddChild,
        Action<MindMapNode> onAiExpandNode,
        Action<MindMapNode, string> onRenameNode,
        Action<MindMapNode> onToggleCheck,
        Action<MindMapNode> onToggleFold,
        Action<MindMapNode, MindMapNode> onDeleteNode,
        bool animateEntrance,
        Camera? camera,
        Action<Camera> remember)
    {
        var outerFrame = new Border
        {
            Background = ThemeManager.GetBrush("CardBgBrush"),
            BorderBrush = (Brush)resourceHost.FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            Height = Math.Max(270, viewportHeight),
            ClipToBounds = true
        };

        var rootGrid = new Grid { Background = Brushes.Transparent, ClipToBounds = true };

        var drawingCanvas = new Canvas
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };

        var scaleTransform = new ScaleTransform(1.0, 1.0);
        var translateTransform = new TranslateTransform(18, 22);
        var transformGroup = new TransformGroup();
        transformGroup.Children.Add(scaleTransform);
        transformGroup.Children.Add(translateTransform);
        drawingCanvas.RenderTransform = transformGroup;

        // 1. Build layout tree & measure WPF cards
        var rootItem = BuildLayoutTree(
            resourceHost, sheet.Root, parent: null, depth: 0, branchIdx: 0,
            autoFocusEditNodeId, onAddChild, onAiExpandNode, onRenameNode, onToggleCheck, onToggleFold, onDeleteNode);

        ComputeSubtreeHeights(rootItem);
        AssignCoordinates(rootItem, x: 10, topY: 10);

        double maxRight = GetMaxRight(rootItem) + 40;
        double totalHeight = Math.Max(320, rootItem.SubtreeHeight + 30);
        drawingCanvas.Width = maxRight;
        drawingCanvas.Height = totalHeight;

        // 2. Render glowing Cubic Bezier curves first (behind nodes), then node cards
        DrawTreeRecursive(drawingCanvas, rootItem, animateEntrance && Motion.Enabled);

        // Auto-center vertically inside viewport on initial render
        double available = resourceHost.ActualWidth > 0 ? resourceHost.ActualWidth : resourceHost.Width;
        double initScale = Math.Clamp((double.IsFinite(available) ? available - 80 : 390) / maxRight, 0.56, 1.0);
        scaleTransform.ScaleX = initScale;
        scaleTransform.ScaleY = initScale;
        translateTransform.X = 16;
        translateTransform.Y = Math.Max(14, (outerFrame.Height - totalHeight * initScale) * 0.5);

        if (camera is not null)
        {
            scaleTransform.ScaleX = scaleTransform.ScaleY = camera.Scale;
            translateTransform.X = camera.X;
            translateTransform.Y = camera.Y;
        }
        transformGroup.Changed += (_, _) =>
            remember(new Camera(scaleTransform.ScaleX, translateTransform.X, translateTransform.Y));
        rootGrid.Children.Add(drawingCanvas);

        // 3. Smooth 2D Panning & Ctrl/Wheel Zooming
        bool isPanning = false;
        Point panStart = default;
        Point originStart = default;

        rootGrid.MouseLeftButtonDown += (s, e) =>
        {
            if (e.OriginalSource != rootGrid && e.OriginalSource != drawingCanvas) return;
            isPanning = true;
            panStart = e.GetPosition(rootGrid);
            originStart = new Point(translateTransform.X, translateTransform.Y);
            rootGrid.Cursor = Cursors.SizeAll;
            rootGrid.CaptureMouse();
            e.Handled = true;
        };

        rootGrid.MouseMove += (_, e) =>
        {
            if (!isPanning) return;
            var cur = e.GetPosition(rootGrid);
            translateTransform.X = originStart.X + (cur.X - panStart.X);
            translateTransform.Y = originStart.Y + (cur.Y - panStart.Y);
        };

        rootGrid.MouseLeftButtonUp += (_, _) =>
        {
            if (!isPanning) return;
            isPanning = false;
            rootGrid.Cursor = Cursors.Arrow;
            rootGrid.ReleaseMouseCapture();
        };

        var zoomBadgeText = new TextBlock
        {
            Text = $"{Math.Round(scaleTransform.ScaleX * 100):0}%",
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(5, 0, 5, 0),
            Foreground = (Brush)resourceHost.FindResource("TextSecondaryBrush")
        };

        void ApplyZoom(double factor, Point? pivot = null)
        {
            double oldScale = scaleTransform.ScaleX;
            double newScale = Math.Clamp(oldScale * factor, 0.52, 1.55);
            if (Math.Abs(newScale - oldScale) < 0.005) return;

            var center = pivot ?? new Point(outerFrame.ActualWidth > 0 ? outerFrame.ActualWidth * 0.5 : 200, outerFrame.Height * 0.5);
            translateTransform.X = center.X - (center.X - translateTransform.X) * (newScale / oldScale);
            translateTransform.Y = center.Y - (center.Y - translateTransform.Y) * (newScale / oldScale);
            scaleTransform.ScaleX = newScale;
            scaleTransform.ScaleY = newScale;
            zoomBadgeText.Text = $"{Math.Round(newScale * 100):0}%";
        }

        rootGrid.PreviewMouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                ApplyZoom(e.Delta > 0 ? 1.12 : 0.89, e.GetPosition(rootGrid));
                e.Handled = true;
            }
            else if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                translateTransform.X += e.Delta * 0.35;
                e.Handled = true;
            }
            else
            {
                // If mind-map fits vertically, zoom gently; otherwise pan vertically inside canvas
                if (totalHeight * scaleTransform.ScaleY > outerFrame.Height - 20)
                {
                    translateTransform.Y += e.Delta * 0.35;
                    e.Handled = true;
                }
                else
                {
                    ApplyZoom(e.Delta > 0 ? 1.09 : 0.92, e.GetPosition(rootGrid));
                    e.Handled = true;
                }
            }
        };

        // 4. Floating Mini Glass Viewport Controls (Bottom-Right)
        var hud = new Border
        {
            Background = ThemeManager.GetBrush("ShellBgBrush"),
            BorderBrush = (Brush)resourceHost.FindResource("DividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8.5),
            Padding = new Thickness(4, 2.5, 4, 2.5),
            Margin = new Thickness(0, 0, 10, 10),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom
        };

        var hudRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var zoomOutBtn = MakeMiniHudButton(resourceHost, "−", "缩小视图");
        zoomOutBtn.Click += (_, _) => ApplyZoom(0.88);
        var zoomInBtn = MakeMiniHudButton(resourceHost, "+", "放大视图");
        zoomInBtn.Click += (_, _) => ApplyZoom(1.14);
        var fitBtn = MakeMiniHudButton(resourceHost, "居中", "自适应居中");
        fitBtn.Click += (_, _) =>
        {
            double vw = outerFrame.ActualWidth > 40 ? outerFrame.ActualWidth - 32 : 390;
            double fit = Math.Clamp(Math.Min(vw / Math.Max(180, maxRight), (outerFrame.Height - 28) / Math.Max(160, totalHeight)), 0.56, 1.15);
            scaleTransform.ScaleX = fit;
            scaleTransform.ScaleY = fit;
            translateTransform.X = 16;
            translateTransform.Y = Math.Max(14, (outerFrame.Height - totalHeight * fit) * 0.5);
            zoomBadgeText.Text = $"{Math.Round(fit * 100):0}%";
        };

        hudRow.Children.Add(zoomOutBtn);
        hudRow.Children.Add(zoomBadgeText);
        hudRow.Children.Add(zoomInBtn);
        hudRow.Children.Add(fitBtn);
        hud.Child = hudRow;
        rootGrid.Children.Add(hud);

        // Top-left subtle interaction hint
        var hint = new TextBlock
        {
            Text = isReadOnlyAutoSheet ? "拖拽平移 · 滚轮缩放 · 编辑节点将自动保存为新导图" : "拖拽空白平移 · 双击文字编辑 · 悬停节点可新增或 AI 发散",
            FontSize = 10.2,
            Foreground = ThemeManager.GetBrush("TextMutedBrush"),
            Margin = new Thickness(12, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false
        };
        rootGrid.Children.Add(hint);

        outerFrame.Child = rootGrid;
        return outerFrame;
    }

    private static Button MakeMiniHudButton(FrameworkElement host, string label, string tooltip) =>
        new()
        {
            Content = label,
            ToolTip = tooltip,
            Style = (Style)host.FindResource("SubtlePillButtonStyle"),
            Padding = new Thickness(6.5, 2, 6.5, 2),
            FontSize = 10.8,
            Margin = new Thickness(1.5, 0, 1.5, 0)
        };

    private static LayoutItem BuildLayoutTree(
        FrameworkElement host,
        MindMapNode node,
        MindMapNode? parent,
        int depth,
        int branchIdx,
        string? autoFocusEditNodeId,
        Action<MindMapNode> onAddChild,
        Action<MindMapNode> onAiExpandNode,
        Action<MindMapNode, string> onRenameNode,
        Action<MindMapNode> onToggleCheck,
        Action<MindMapNode> onToggleFold,
        Action<MindMapNode, MindMapNode> onDeleteNode)
    {
        var palette = ThemeManager.IsDark ? BranchColorsDark : BranchColorsLight;
        var accentColor = palette[Math.Abs(branchIdx) % palette.Length];

        var visual = BuildNodeCard(
            host, node, parent, depth, accentColor,
            autoFocusEdit: !string.IsNullOrWhiteSpace(autoFocusEditNodeId) && node.Id == autoFocusEditNodeId,
            onAddChild, onAiExpandNode, onRenameNode, onToggleCheck, onToggleFold, onDeleteNode);

        double maxCardW = depth == 0 ? 185 : depth == 1 ? 195 : 225;
        visual.Measure(new Size(maxCardW, double.PositiveInfinity));
        var desired = visual.DesiredSize;
        if (desired.Width < 70)
        {
            visual.MinWidth = 84;
            visual.MinHeight = 32;
            visual.Measure(new Size(maxCardW, double.PositiveInfinity));
            desired = visual.DesiredSize;
        }

        var item = new LayoutItem
        {
            Node = node,
            Parent = parent,
            Depth = depth,
            BranchIndex = branchIdx,
            Visual = visual,
            MeasuredSize = desired
        };

        if (!node.IsCollapsed && node.Children.Count > 0)
        {
            for (int i = 0; i < node.Children.Count; i++)
            {
                int childBranch = depth == 0 ? i : branchIdx;
                item.Children.Add(BuildLayoutTree(
                    host, node.Children[i], node, depth + 1, childBranch,
                    autoFocusEditNodeId, onAddChild, onAiExpandNode, onRenameNode, onToggleCheck, onToggleFold, onDeleteNode));
            }
        }

        return item;
    }

    private static Border BuildNodeCard(
        FrameworkElement host,
        MindMapNode node,
        MindMapNode? parent,
        int depth,
        Color branchAccent,
        bool autoFocusEdit,
        Action<MindMapNode> onAddChild,
        Action<MindMapNode> onAiExpandNode,
        Action<MindMapNode, string> onRenameNode,
        Action<MindMapNode> onToggleCheck,
        Action<MindMapNode> onToggleFold,
        Action<MindMapNode, MindMapNode> onDeleteNode)
    {
        var accentBrush = new SolidColorBrush(branchAccent);
        accentBrush.Freeze();
        var softBgBrush = new SolidColorBrush(Color.FromArgb(ThemeManager.IsDark ? (byte)42 : (byte)28, branchAccent.R, branchAccent.G, branchAccent.B));
        softBgBrush.Freeze();
        var softBorderBrush = new SolidColorBrush(Color.FromArgb(ThemeManager.IsDark ? (byte)135 : (byte)115, branchAccent.R, branchAccent.G, branchAccent.B));
        softBorderBrush.Freeze();

        var card = new Border
        {
            MaxWidth = depth == 0 ? 185 : depth == 1 ? 195 : 225,
            CornerRadius = new CornerRadius(depth == 0 ? 12 : 9.5),
            Padding = depth == 0 ? new Thickness(12, 8.5, 11, 8.5) : new Thickness(9.5, 6.5, 8.5, 6.5),
            BorderThickness = new Thickness(depth == 0 ? 1.3 : 1.0),
            Background = depth == 0
                ? ThemeManager.GetBrush("FocusCardBgBrush")
                : depth == 1
                    ? softBgBrush
                    : ThemeManager.GetBrush("ShellBgBrush"),
            BorderBrush = depth == 0
                ? (Brush)host.FindResource("FocusCardBorderBrush")
                : softBorderBrush,
            Cursor = Cursors.Hand
        };

        var outerStack = new StackPanel();
        var mainRow = new Grid();
        mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Left check circle on non-root nodes
        if (depth > 0)
        {
            var checkCircle = new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1.2),
                BorderBrush = node.IsChecked ? (Brush)host.FindResource("StatusOkBrush") : accentBrush,
                Background = node.IsChecked ? (Brush)host.FindResource("DoneBadgeBgBrush") : Brushes.Transparent,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2.5, 6, 0),
                ToolTip = "标记已采纳或已完成"
            };
            if (node.IsChecked)
            {
                checkCircle.Child = new TextBlock
                {
                    Text = "✓",
                    FontSize = 8.8,
                    FontWeight = FontWeights.Bold,
                    Foreground = (Brush)host.FindResource("StatusOkBrush"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
            checkCircle.MouseLeftButtonUp += (_, e) =>
            {
                onToggleCheck(node);
                e.Handled = true;
            };
            Grid.SetColumn(checkCircle, 0);
            mainRow.Children.Add(checkCircle);
        }

        // Center label + inline rename TextBox
        var labelContainer = new Grid();
        var labelText = new TextBlock
        {
            Text = node.Label,
            FontFamily = (FontFamily)host.FindResource(depth <= 1 ? "DisplayFont" : "BodyFont"),
            FontSize = depth == 0 ? 13.2 : depth == 1 ? 12.3 : 11.8,
            LineHeight = 17.5,
            FontWeight = depth <= 1 ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = ThemeManager.GetBrush(node.IsChecked ? "TextMutedBrush" : "TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = string.IsNullOrWhiteSpace(node.Note) ? "双击修改文字" : $"{node.Note}\n\n双击修改文字"
        };
        if (node.IsChecked)
            labelText.TextDecorations = TextDecorations.Strikethrough;

        var editBox = new TextBox
        {
            Text = node.Label,
            FontSize = 12,
            Background = (Brush)host.FindResource("DialogFieldBgBrush"),
            Foreground = (Brush)host.FindResource("TextPrimaryBrush"),
            CaretBrush = accentBrush,
            BorderBrush = accentBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4, 2, 4, 2),
            MinWidth = 95,
            Visibility = autoFocusEdit ? Visibility.Visible : Visibility.Collapsed
        };
        if (autoFocusEdit)
        {
            labelText.Visibility = Visibility.Collapsed;
            editBox.Loaded += (_, _) =>
            {
                editBox.Focus();
                editBox.SelectAll();
            };
        }

        bool committed = false;
        void CommitEdit()
        {
            if (committed) return;
            committed = true;
            var val = editBox.Text.Trim();
            editBox.Visibility = Visibility.Collapsed;
            labelText.Visibility = Visibility.Visible;
            if (!string.IsNullOrWhiteSpace(val) && val != node.Label)
                onRenameNode(node, val);
        }

        editBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitEdit();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                committed = true;
                editBox.Visibility = Visibility.Collapsed;
                labelText.Visibility = Visibility.Visible;
                e.Handled = true;
            }
        };
        editBox.LostFocus += (_, _) => CommitEdit();

        card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                committed = false;
                editBox.Text = node.Label;
                labelText.Visibility = Visibility.Collapsed;
                editBox.Visibility = Visibility.Visible;
                editBox.Focus();
                editBox.SelectAll();
                e.Handled = true;
            }
        };

        labelContainer.Children.Add(labelText);
        labelContainer.Children.Add(editBox);
        Grid.SetColumn(labelContainer, 1);
        mainRow.Children.Add(labelContainer);

        // Fold indicator badge if collapsed with children
        if (node.Children.Count > 0 && node.IsCollapsed)
        {
            var foldBadge = new Border
            {
                Background = softBgBrush,
                BorderBrush = softBorderBrush,
                BorderThickness = new Thickness(0.8),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(4.5, 1, 4.5, 1),
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "展开子分支"
            };
            foldBadge.Child = new TextBlock
            {
                Text = $"+{node.Children.Count}",
                FontSize = 9.8,
                FontWeight = FontWeights.Bold,
                Foreground = accentBrush
            };
            foldBadge.MouseLeftButtonUp += (_, e) =>
            {
                onToggleFold(node);
                e.Handled = true;
            };
            Grid.SetColumn(foldBadge, 2);
            mainRow.Children.Add(foldBadge);
        }

        outerStack.Children.Add(mainRow);

        // Hover quick-action strip (compact icon pills: + 子节点 | ✦ AI 发散 | 折叠 | 删除)
        var actionBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(4, 2, 0, 2)
        };

        actionBar.Children.Add(MakeNodeMicroButton(host, "+ 分支", "添加子思路", () => onAddChild(node)));
        actionBar.Children.Add(MakeNodeMicroButton(host, "✦ 发散", "用 AI 向下拆解细化该节点", () => onAiExpandNode(node)));
        if (node.Children.Count > 0)
        {
            actionBar.Children.Add(MakeNodeMicroButton(
                host,
                node.IsCollapsed ? "展开" : "收起",
                "展开或折叠子节点",
                () => onToggleFold(node)));
        }
        if (parent is not null)
        {
            actionBar.Children.Add(MakeNodeMicroButton(host, "×", "删除该分支", () => onDeleteNode(parent, node)));
        }

        // A canvas leaves the node's measured size unchanged. Keep the toolbar
        // touching the card so moving the pointer to an action preserves hover.
        var overlay = new Canvas();
        var toolbar = new Border
        {
            Child = actionBar, Visibility = Visibility.Collapsed,
            Background = (Brush)host.FindResource("DialogBgBrush"),
            BorderBrush = softBorderBrush, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        overlay.Children.Add(toolbar);
        var content = new Grid();
        content.Children.Add(outerStack);
        content.Children.Add(overlay);
        card.Child = content;
        card.MouseEnter += (_, _) =>
        {
            toolbar.Visibility = Visibility.Visible;
            toolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetBottom(toolbar, overlay.ActualHeight + card.Padding.Top - 1);
            double left = -card.Padding.Left;
            if (card.Parent is Canvas canvas && canvas.Parent is Grid viewport)
            {
                var origin = card.TranslatePoint(new Point(), viewport);
                double scale = Math.Max(.1, card.TranslatePoint(new Point(1, 0), viewport).X - origin.X);
                left += Math.Max(-origin.X / scale, Math.Min(0, (viewport.ActualWidth - origin.X) / scale - toolbar.DesiredSize.Width));
                if (origin.Y < toolbar.DesiredSize.Height * scale)
                {
                    Canvas.SetBottom(toolbar, double.NaN);
                    Canvas.SetTop(toolbar, overlay.ActualHeight + card.Padding.Bottom - 1);
                }
                else Canvas.SetTop(toolbar, double.NaN);
            }
            Canvas.SetLeft(toolbar, left);
            Panel.SetZIndex(card, 10);
        };
        card.MouseLeave += (_, _) =>
        {
            toolbar.Visibility = Visibility.Collapsed;
            Panel.SetZIndex(card, 0);
        };
        return card;
    }

    private static Border MakeNodeMicroButton(FrameworkElement host, string text, string tip, Action onClick)
    {
        var b = new Border
        {
            Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(5, 1.5, 5, 1.5),
            Margin = new Thickness(0, 0, 4, 0),
            ToolTip = tip,
            Cursor = Cursors.Hand
        };
        b.Child = new TextBlock
        {
            Text = text,
            FontSize = 9.8,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)host.FindResource(text.StartsWith('✦') ? "AccentBrush" : "TextSecondaryBrush")
        };
        b.MouseEnter += (_, _) => b.Background = (Brush)host.FindResource("SurfaceHoverBrush");
        b.MouseLeave += (_, _) => b.Background = ThemeManager.GetBrush("SurfaceSubtleBrush");
        b.MouseLeftButtonUp += (_, e) =>
        {
            onClick();
            e.Handled = true;
        };
        return b;
    }

    private static double ComputeSubtreeHeights(LayoutItem item)
    {
        if (item.Children.Count == 0)
        {
            item.SubtreeHeight = item.MeasuredSize.Height;
            return item.SubtreeHeight;
        }

        double gap = item.Depth == 0 ? 33.0 : 28.0;
        double childrenTotal = 0;
        for (int i = 0; i < item.Children.Count; i++)
        {
            if (i > 0) childrenTotal += gap;
            childrenTotal += ComputeSubtreeHeights(item.Children[i]);
        }

        item.SubtreeHeight = Math.Max(item.MeasuredSize.Height, childrenTotal);
        return item.SubtreeHeight;
    }

    private static void AssignCoordinates(LayoutItem item, double x, double topY)
    {
        item.X = x;
        item.Y = topY + (item.SubtreeHeight - item.MeasuredSize.Height) * 0.5;

        if (item.Children.Count == 0) return;

        double gap = item.Depth == 0 ? 33.0 : 28.0;
        double childrenBlockHeight = item.Children.Sum(c => c.SubtreeHeight) + gap * (item.Children.Count - 1);
        double curY = topY + (item.SubtreeHeight - childrenBlockHeight) * 0.5;
        double childX = x + item.MeasuredSize.Width + (item.Depth == 0 ? 32.0 : 27.0);

        foreach (var child in item.Children)
        {
            AssignCoordinates(child, childX, curY);
            curY += child.SubtreeHeight + gap;
        }
    }

    private static double GetMaxRight(LayoutItem item)
    {
        double right = item.X + item.MeasuredSize.Width;
        foreach (var ch in item.Children)
            right = Math.Max(right, GetMaxRight(ch));
        return right;
    }

    private static void DrawTreeRecursive(Canvas canvas, LayoutItem item, bool animate)
    {
        var palette = ThemeManager.IsDark ? BranchColorsDark : BranchColorsLight;

        foreach (var child in item.Children)
        {
            var color = palette[Math.Abs(child.BranchIndex) % palette.Length];
            var stroke = new SolidColorBrush(Color.FromArgb(ThemeManager.IsDark ? (byte)165 : (byte)150, color.R, color.G, color.B));
            stroke.Freeze();

            double startX = item.X + item.MeasuredSize.Width;
            double startY = item.Y + item.MeasuredSize.Height * 0.5;
            double endX = child.X;
            double endY = child.Y + child.MeasuredSize.Height * 0.5;
            double ctrlOffset = Math.Max(16, (endX - startX) * 0.52);

            var fig = new PathFigure { StartPoint = new Point(startX, startY), IsClosed = false, IsFilled = false };
            fig.Segments.Add(new BezierSegment(
                new Point(startX + ctrlOffset, startY),
                new Point(endX - ctrlOffset, endY),
                new Point(endX, endY),
                isStroked: true));

            var geom = new PathGeometry();
            geom.Figures.Add(fig);

            var curve = new WpfPath
            {
                Data = geom,
                Stroke = stroke,
                StrokeThickness = item.Depth == 0 ? 2.1 : 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            };

            if (animate)
            {
                curve.Opacity = 0;
                var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240))
                {
                    BeginTime = TimeSpan.FromMilliseconds(child.Depth * 32)
                };
                curve.BeginAnimation(UIElement.OpacityProperty, fade);
            }

            canvas.Children.Add(curve);
        }

        Canvas.SetLeft(item.Visual, item.X);
        Canvas.SetTop(item.Visual, item.Y);

        if (animate && item.Depth > 0)
        {
            var tt = new TranslateTransform(-7, 0);
            item.Visual.RenderTransform = tt;
            item.Visual.Opacity = 0;

            var delay = TimeSpan.FromMilliseconds(item.Depth * 32);
            var opAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { BeginTime = delay };
            var xAnim = new DoubleAnimation(-7, 0, TimeSpan.FromMilliseconds(240))
            {
                BeginTime = delay,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            item.Visual.BeginAnimation(UIElement.OpacityProperty, opAnim);
            tt.BeginAnimation(TranslateTransform.XProperty, xAnim);
        }

        canvas.Children.Add(item.Visual);

        foreach (var child in item.Children)
            DrawTreeRecursive(canvas, child, animate);
    }
}
