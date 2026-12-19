using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WhatHaveIDone;

public partial class MainWindow
{
    private readonly bool _liveSources;
    private DateTime _nextNativeCheck;
    private NativeScan? _nativePreview;
    private bool _scanningNative, _showStale, _showRetired;
    private string? _mergeFrom;
    private string? _movePreference;
    private string? _expandedPrefMenuId;
    private string? _expandedSceneManageId;
    private string? _distributionStatus;

    // Interactive state for the custom Morandi import panel (zero raw WPF ComboBox / CheckBox!)
    private NativeScan? _nativeStateScan;
    private bool _nativeImportShared;
    private string? _nativePickerOpenKey;
    private readonly Dictionary<string, bool> _nativePicked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _nativeTarget = new(StringComparer.Ordinal); // "" = unset, "L4" = L4, else DirectionId

    private Task<NativeScan> ReadNativeAsync()
    {
        var enabled = EnabledSources();
        return Task.Run(() => AgentMemoryImporter.Scan(Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile), CageVmSync.MirrorRoot, enabled));
    }

    private TextBlock MemoryLine(string text, bool muted = false) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = (Brush)FindResource(muted ? "TextMutedBrush" : "TextSecondaryBrush"),
        FontSize = muted ? 10.8 : 11.6,
        LineHeight = muted ? 16.5 : 18.0,
        Margin = new Thickness(0, 2, 0, 2)
    };

    private bool CommitChange(MemoryDocument next, string message, bool render = true)
    {
        if (!_store.Save(next))
        {
            ShowStorageNotice(_store.Warning ?? "保存失败");
            return false;
        }
        _memory = next;
        FooterStatusText.Text = message;
        _statusUntil = DateTimeOffset.Now.AddSeconds(15);
        if (render) RenderCurrentTab(false);
        return true;
    }

    private void CheckNativeChanges(NativeScan scan)
    {
        if (!_memory.Work.Preferences.Any(p => p.OriginKey != null)) return;
        var next = MemoryStore.Clone(_memory);
        bool changed = false;
        foreach (var p in next.Work.Preferences.Where(p => p.OriginKey != null))
        {
            var rule = scan.Rules.FirstOrDefault(r => r.Key == p.OriginKey);
            if (rule == null && !p.IgnoreMissing && scan.Missing(p))
                changed |= PreferenceService.SuggestExit(p, "来源已移除");
            if (rule != null && p.State == PreferenceState.Active && !p.Locked &&
                p.ReviewedHash != null && rule.Hash == p.OriginHash)
            { p.ReviewedHash = null; changed = true; }
            if (rule != null && rule.Hash != p.OriginHash && p.ReviewedHash != rule.Hash)
                changed |= PreferenceService.SuggestExit(p, "上游内容已变化，请重新导入或保留");
            if (rule != null && p.IgnoreMissing) { p.IgnoreMissing = false; changed = true; }
            if (rule != null && p.ReviewedHash != rule.Hash && p.ReviewReason.StartsWith("上游内容") && !p.Locked)
            {
                p.ReviewedHash = rule.Hash;
                changed = true;
            }
            if (rule != null && p.State == PreferenceState.ExitCandidate && p.ReviewReason == "来源已移除" && rule.Hash == p.OriginHash)
                changed |= PreferenceService.Keep(next.Work, p);
        }
        if (changed) CommitChange(next, "已更新来源状态", TabCoreMemory.IsChecked == true && _editingPrefId == null && _nativePreview == null);
    }

    private async Task ToggleNativeAsync()
    {
        if (_scanningNative || !_liveSources) return;
        if (_nativePreview != null)
        {
            _nativePreview = null;
            _nativeStateScan = null;
            _nativePickerOpenKey = null;
            RenderCurrentTab(false);
            return;
        }
        _scanningNative = true;
        try
        {
            FooterStatusText.Text = "正在扫描本机 Agent 记忆…";
            var scan = await ReadNativeAsync();
            if (_isExiting) return;
            _nativePreview = scan;
            _nativeStateScan = null;
            _nativePickerOpenKey = null;
            RenderCurrentTab(false);
            FooterStatusText.Text = "已列出可导入记忆，核对归属后一键确认";
        }
        catch (Exception ex) { App.LogCrash(ex); FooterStatusText.Text = "来源读取失败"; }
        finally { _scanningNative = false; }
    }

    // ==================== SLEEK MORANDI IMPORT PANEL (ZERO RAW COMBOBOX!) ====================

    private void EnsureNativePreviewState(Workspace w, NativeScan scan, List<NativeRule> candidates, List<Direction> options)
    {
        if (ReferenceEquals(_nativeStateScan, scan)) return;
        _nativeStateScan = scan;
        _nativePicked.Clear();
        _nativeTarget.Clear();
        _nativePickerOpenKey = null;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in candidates)
        {
            var old = w.Preferences.FirstOrDefault(p => p.OriginKey == r.Key);
            var fact = w.Facts.FirstOrDefault(f => f.OriginKey == r.Key);
            var match = options.FirstOrDefault(d => d.Id == fact?.DirectionId) ?? AgentMemoryImporter.Match(r, w, _sessions);
            bool conflict = old != null || fact != null || !seen.Add(r.Title) ||
                w.Preferences.Any(p => p.Title.Equals(r.Title, StringComparison.OrdinalIgnoreCase) || p.Rule == r.Text);

            string target = old != null || r.Global ? "L4" : (match?.Id ?? "");
            bool autoPick = !conflict && old?.Locked != true && !string.IsNullOrEmpty(target) && r.Type != "unknown";

            _nativeTarget[r.Key] = target;
            _nativePicked[r.Key] = autoPick;
        }
    }

    private void RenderNative(Workspace w, NativeScan scan)
    {
        var options = w.Directions.Where(d => !d.Dormant).ToList();
        var candidates = scan.Rules.Where(r => !AgentMemoryImporter.Unchanged(w, r)).ToList();
        EnsureNativePreviewState(w, scan, candidates, options);

        var outerCard = new Border
        {
            Background = ThemeManager.GetBrush("FocusCardBgBrush"),
            BorderBrush = ThemeManager.GetBrush("FocusCardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(11.5, 10, 11.5, 10),
            Margin = new Thickness(0, 0, 0, 10)
        };

        var panel = new StackPanel();

        // Header: title + batch select + close
        var topHead = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var headBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(headBtns, Dock.Right);

        if (candidates.Count > 0)
        {
            int readyCount = candidates.Count(r => !string.IsNullOrEmpty(_nativeTarget.GetValueOrDefault(r.Key)));
            int pickedCount = candidates.Count(r => _nativePicked.GetValueOrDefault(r.Key));
            bool allReadyPicked = readyCount > 0 && pickedCount >= readyCount;

            headBtns.Children.Add(MakeTinyCardAction(allReadyPicked ? "取消全选" : "全选已匹配", () =>
            {
                foreach (var r in candidates)
                {
                    var old = w.Preferences.FirstOrDefault(p => p.OriginKey == r.Key);
                    bool canPick = old?.Locked != true && !string.IsNullOrEmpty(_nativeTarget.GetValueOrDefault(r.Key));
                    _nativePicked[r.Key] = !allReadyPicked && canPick;
                }
                RenderCurrentTab(false);
            }));
        }

        headBtns.Children.Add(MakeTinyCardAction("关闭", () =>
        {
            _nativePreview = null;
            _nativeStateScan = null;
            _nativePickerOpenKey = null;
            RenderCurrentTab(false);
        }));
        topHead.Children.Add(headBtns);

        topHead.Children.Add(new TextBlock
        {
            Text = "导入本机 Agent 记忆",
            FontFamily = (FontFamily)FindResource("DisplayFont"),
            FontSize = 12.6,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        panel.Children.Add(topHead);

        // Source status strip with colored dots
        var statusStrip = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var kv in scan.Status)
        {
            var (label, dotKey) = kv.Key switch
            {
                "claude" => ("Claude 专题", kv.Value == ScanState.Complete ? "StatusOkBrush" : kv.Value == ScanState.Partial ? "StatusWarnBrush" : "StatusOffBrush"),
                "CLAUDE.md" => ("CLAUDE.md", kv.Value == ScanState.Complete ? "StatusOkBrush" : kv.Value == ScanState.Partial ? "StatusWarnBrush" : "StatusOffBrush"),
                "cage" => ("Cage", kv.Value == ScanState.Unavailable ? "StatusOffBrush" : "StatusWarnBrush"),
                "AGENTS.md" => ("Codex", kv.Value == ScanState.Complete ? "StatusOkBrush" : "StatusOffBrush"),
                "GEMINI.md" => ("Gemini", kv.Value == ScanState.Complete ? "StatusOkBrush" : "StatusOffBrush"),
                _ => (kv.Key, "StatusOffBrush")
            };
            statusStrip.Children.Add(MakeStatusDotChip(label, dotKey));
        }
        panel.Children.Add(statusStrip);

        if (candidates.Count == 0)
        {
            panel.Children.Add(new Border
            {
                Background = ThemeManager.GetBrush("CardBgBrush"),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 9, 10, 9),
                Child = MemoryLine("本机 Agent 记忆均已是最新，暂无新增或变更。", muted: true)
            });
            outerCard.Child = panel;
            ContentHost.Children.Add(outerCard);
            return;
        }

        // Scrollable list of sleek Morandi candidate mini-cards
        var list = new StackPanel();
        var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rule in candidates)
        {
            var r = rule;
            var old = w.Preferences.FirstOrDefault(p => p.OriginKey == r.Key);
            var fact = w.Facts.FirstOrDefault(f => f.OriginKey == r.Key);
            bool locked = old?.Locked == true;
            bool fixedTarget = old != null || fact != null;
            bool conflict = old != null || fact != null || !seenTitles.Add(r.Title) ||
                w.Preferences.Any(p => p.Title.Equals(r.Title, StringComparison.OrdinalIgnoreCase) || p.Rule == r.Text);

            bool picked = _nativePicked.GetValueOrDefault(r.Key);
            string targetId = _nativeTarget.GetValueOrDefault(r.Key) ?? "";
            bool pickerOpen = string.Equals(_nativePickerOpenKey, r.Key, StringComparison.Ordinal);

            var itemCard = new Border
            {
                Background = ThemeManager.GetBrush(picked ? "CardBgBrush" : "SurfaceSubtleBrush"),
                BorderBrush = ThemeManager.GetBrush(picked ? "CardHoverBorderBrush" : "DividerBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9.5, 8, 9.5, 8),
                Margin = new Thickness(0, 0, 2, 6.5),
                Opacity = locked ? 0.65 : 1.0
            };

            var itemStack = new StackPanel();

            // Row 1: custom Morandi checkbox + title + source & type pills
            var row1 = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };

            var rightBadges = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(rightBadges, Dock.Right);

            var (typeText, typeBg, typeFg) = r.Type switch
            {
                "user" or "global" => ("偏好", "CatWorkBgBrush", "CatWorkFgBrush"),
                "reference" => ("路径", "CatEngBgBrush", "CatEngFgBrush"),
                "project" => ("项目", "CatExploreBgBrush", "CatExploreFgBrush"),
                "feedback" => ("规范", "CatExploreBgBrush", "CatExploreFgBrush"),
                _ => ("待定", "SurfaceSubtleBrush", "TextMutedBrush")
            };
            rightBadges.Children.Add(MakeMicroBadge(typeText, typeBg, typeFg));
            rightBadges.Children.Add(MakeAgentTag(r.Source));
            row1.Children.Add(rightBadges);

            var checkBox = MakeMorandiCheckBox(picked, enabled: !locked, () =>
            {
                if (locked) return;
                bool nextVal = !picked;
                if (nextVal && string.IsNullOrEmpty(targetId))
                {
                    _nativePickerOpenKey = r.Key;
                }
                _nativePicked[r.Key] = nextVal;
                RenderCurrentTab(false);
            });
            DockPanel.SetDock(checkBox, Dock.Left);
            row1.Children.Add(checkBox);

            var titleBlock = new TextBlock
            {
                Text = (conflict && !locked ? "需核对 · " : locked ? "已锁 · " : "") + r.Title,
                FontFamily = (FontFamily)FindResource("DisplayFont"),
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(7, 0, 6, 0)
            };
            row1.Children.Add(titleBlock);
            itemStack.Children.Add(row1);

            // Row 2: concise content preview (and diff if updating)
            var original = old?.Rule ?? fact?.Text;
            if (original != null)
            {
                var origText = original.Length > 72 ? original[..72] + "…" : original;
                itemStack.Children.Add(new TextBlock
                {
                    Text = "原：" + origText,
                    FontSize = 10.6,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(23, 0, 0, 2)
                });
            }

            var previewText = r.Text.Replace("`", "").Trim();
            if (previewText.Length > 96) previewText = previewText[..96] + "…";
            itemStack.Children.Add(new TextBlock
            {
                Text = (original == null ? "" : "新：") + previewText,
                FontSize = 11.3,
                LineHeight = 17.2,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(23, 0, 0, 5),
                ToolTip = r.Text + "\n\n来源：" + r.File
            });

            if (r.Copy != null)
            {
                var pathBadge = new Border
                {
                    Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6.5, 2, 6.5, 2),
                    Margin = new Thickness(23, 0, 0, 5),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                pathBadge.Child = new TextBlock
                {
                    Text = "路径  " + r.Copy,
                    FontFamily = (FontFamily)FindResource("MonoFont"),
                    FontSize = 10.0,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                itemStack.Children.Add(pathBadge);
            }

            // Row 3: Sleek Morandi Destination Pill (replaces ugly native ComboBox!)
            var destRow = new DockPanel { Margin = new Thickness(23, 0, 0, 0) };
            var destLabel = new TextBlock
            {
                Text = "归属",
                FontSize = 10.3,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            DockPanel.SetDock(destLabel, Dock.Left);
            destRow.Children.Add(destLabel);

            string destDisplay;
            string destBgKey;
            string destFgKey;
            string destBorderKey;

            if (targetId == "L4")
            {
                destDisplay = "L4 · 个人偏好";
                destBgKey = "CatWorkBgBrush";
                destFgKey = "CatWorkFgBrush";
                destBorderKey = "CatWorkBarBrush";
            }
            else if (!string.IsNullOrEmpty(targetId))
            {
                var dirName = options.FirstOrDefault(d => d.Id == targetId)?.Name ?? "场景";
                destDisplay = "L3 · " + (dirName.Length > 18 ? dirName[..17] + "…" : dirName);
                destBgKey = "CatExploreBgBrush";
                destFgKey = "CatExploreFgBrush";
                destBorderKey = "CatExploreBarBrush";
            }
            else
            {
                destDisplay = "选择归属场景";
                destBgKey = "SurfaceSubtleBrush";
                destFgKey = "StatusWarnBrush";
                destBorderKey = "StatusWarnBrush";
            }

            var destPill = new Border
            {
                Background = ThemeManager.GetBrush(destBgKey),
                BorderBrush = (Brush)FindResource(destBorderKey),
                BorderThickness = new Thickness(0.9),
                CornerRadius = new CornerRadius(6.5),
                Padding = new Thickness(8, 2.5, 8, 2.5),
                HorizontalAlignment = HorizontalAlignment.Left,
                Cursor = fixedTarget ? Cursors.Arrow : Cursors.Hand,
                Opacity = fixedTarget ? 0.78 : 1.0
            };
            var destInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            destInner.Children.Add(new TextBlock
            {
                Text = destDisplay,
                FontSize = 10.6,
                FontWeight = FontWeights.Medium,
                Foreground = (Brush)FindResource(destFgKey)
            });
            if (!fixedTarget)
            {
                destInner.Children.Add(new TextBlock
                {
                    Text = pickerOpen ? "  ▴" : "  ▾",
                    FontSize = 9.5,
                    Foreground = (Brush)FindResource(destFgKey),
                    VerticalAlignment = VerticalAlignment.Center
                });
                destPill.MouseLeftButtonUp += (_, e) =>
                {
                    _nativePickerOpenKey = pickerOpen ? null : r.Key;
                    RenderCurrentTab(false);
                    e.Handled = true;
                };
            }
            destPill.Child = destInner;
            destRow.Children.Add(destPill);
            itemStack.Children.Add(destRow);

            // Inline Morandi Pill Picker (only expanded for the item currently being assigned!)
            if (pickerOpen && !fixedTarget)
            {
                var pickerBox = new Border
                {
                    Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
                    BorderBrush = ThemeManager.GetBrush("DividerBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(7, 6, 7, 3),
                    Margin = new Thickness(23, 6, 0, 0)
                };
                var choices = new WrapPanel();

                choices.Children.Add(MakeDestinationChoicePill(
                    "L4 · 个人偏好", "CatWorkBgBrush", "CatWorkFgBrush", targetId == "L4", () =>
                    {
                        _nativeTarget[r.Key] = "L4";
                        _nativePicked[r.Key] = true;
                        _nativePickerOpenKey = null;
                        RenderCurrentTab(false);
                    }));

                foreach (var dir in options)
                {
                    var capturedDir = dir;
                    var shortName = capturedDir.Name.Length > 14 ? capturedDir.Name[..13] + "…" : capturedDir.Name;
                    choices.Children.Add(MakeDestinationChoicePill(
                        "L3 · " + shortName, "CatExploreBgBrush", "CatExploreFgBrush", targetId == capturedDir.Id, () =>
                        {
                            _nativeTarget[r.Key] = capturedDir.Id;
                            _nativePicked[r.Key] = true;
                            _nativePickerOpenKey = null;
                            RenderCurrentTab(false);
                        }));
                }

                pickerBox.Child = choices;
                itemStack.Children.Add(pickerBox);
            }

            itemCard.Child = itemStack;
            list.Children.Add(itemCard);
        }

        panel.Children.Add(new ScrollViewer
        {
            Content = list,
            MaxHeight = 300,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, 0, 8)
        });

        // Clean Footer: custom sharing toggle pill + primary Confirm Import button
        int selectedCount = candidates.Count(r => _nativePicked.GetValueOrDefault(r.Key));
        var footer = new DockPanel();

        var shareToggle = new Border
        {
            Background = ThemeManager.GetBrush(_nativeImportShared ? "AccentSoftBrush" : "SurfaceSubtleBrush"),
            BorderBrush = ThemeManager.GetBrush(_nativeImportShared ? "FocusCardBorderBrush" : "DividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7.5),
            Padding = new Thickness(8, 4, 8, 4),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "默认仅本机保存；开启后允许通过 MCP 与受管块共享给各 Agent"
        };
        var shareInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        shareInner.Children.Add(new Ellipse
        {
            Width = 6.5,
            Height = 6.5,
            Fill = (Brush)FindResource(_nativeImportShared ? "AccentBrush" : "TextMutedBrush"),
            Margin = new Thickness(0, 0, 5.5, 0)
        });
        shareInner.Children.Add(new TextBlock
        {
            Text = _nativeImportShared ? "导入后共享" : "仅本机保存",
            FontSize = 10.8,
            FontWeight = _nativeImportShared ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = (Brush)FindResource(_nativeImportShared ? "AccentBrush" : "TextSecondaryBrush")
        });
        shareToggle.Child = shareInner;
        shareToggle.MouseLeftButtonUp += (_, e) =>
        {
            _nativeImportShared = !_nativeImportShared;
            RenderCurrentTab(false);
            e.Handled = true;
        };
        DockPanel.SetDock(shareToggle, Dock.Left);
        footer.Children.Add(shareToggle);

        var accept = new Button
        {
            Content = $"确认导入 · {selectedCount}/{candidates.Count}",
            Style = (Style)FindResource("PrimaryPillButtonStyle"),
            Padding = new Thickness(11, 4.5, 11, 4.5),
            FontSize = 11.2,
            IsEnabled = selectedCount > 0,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        accept.Click += async (_, _) =>
        {
            if (_scanningNative) return;
            var pickedRules = candidates.Where(r => _nativePicked.GetValueOrDefault(r.Key)).ToList();
            if (pickedRules.Count == 0 || pickedRules.Any(r => string.IsNullOrEmpty(_nativeTarget.GetValueOrDefault(r.Key))))
            {
                FooterStatusText.Text = "请先为勾选条目选择归属（L4 或对应 L3 场景）";
                return;
            }
            _scanningNative = true;
            accept.IsEnabled = false;
            try
            {
                var current = await ReadNativeAsync();
                if (_isExiting || _memory.Work != w || _nativePreview != scan || pickedRules.Any(r => !current.Rules.Contains(r)))
                {
                    FooterStatusText.Text = "来源或记忆已变更，请重新扫描";
                    return;
                }
                var next = MemoryStore.Clone(_memory);
                int count = 0;
                foreach (var r in pickedRules)
                {
                    var tgt = _nativeTarget.GetValueOrDefault(r.Key) ?? "";
                    string? sceneId = tgt == "L4" ? null : tgt;
                    if (AgentMemoryImporter.Apply(next.Work, r, sceneId, _nativeImportShared))
                        count++;
                }
                if (count == 0)
                {
                    FooterStatusText.Text = "未导入，请核对同名、锁定或重复条目";
                    return;
                }
                var result = $"已导入 {count} 条记忆" + (pickedRules.Count > count ? $"（跳过 {pickedRules.Count - count} 条冲突/重复）" : "");
                next.Work.Audit.Add($"{DateTime.Now:g} · {result}");
                if (CommitChange(next, result, false))
                {
                    _nativePreview = null;
                    _nativeStateScan = null;
                    _nativePickerOpenKey = null;
                    RenderCurrentTab(false);
                }
            }
            catch (Exception ex) { App.LogCrash(ex); FooterStatusText.Text = "导入未完成"; }
            finally { _scanningNative = false; accept.IsEnabled = true; }
        };
        DockPanel.SetDock(accept, Dock.Right);
        footer.Children.Add(accept);

        panel.Children.Add(footer);
        outerCard.Child = panel;
        ContentHost.Children.Add(outerCard);
    }

    private Border MakeMorandiCheckBox(bool isChecked, bool enabled, Action onToggle)
    {
        var box = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(4.5),
            Background = isChecked ? (Brush)FindResource("AccentBrush") : ThemeManager.GetBrush("SurfaceSubtleBrush"),
            BorderBrush = isChecked ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(1.2),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow,
            Child = isChecked
                ? new TextBlock
                {
                    Text = "✓",
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, -1, 0, 0)
                }
                : null
        };
        if (enabled)
            box.MouseLeftButtonUp += (_, e) => { onToggle(); e.Handled = true; };
        return box;
    }

    private Border MakeDestinationChoicePill(string text, string activeBgKey, string activeFgKey, bool selected, Action onClick)
    {
        var b = new Border
        {
            Background = ThemeManager.GetBrush(selected ? activeBgKey : "CardBgBrush"),
            BorderBrush = ThemeManager.GetBrush(selected ? activeFgKey : "DividerBrush"),
            BorderThickness = new Thickness(selected ? 1.1 : 0.8),
            CornerRadius = new CornerRadius(6.5),
            Padding = new Thickness(7.5, 3, 7.5, 3),
            Margin = new Thickness(0, 0, 4.5, 4),
            Cursor = Cursors.Hand
        };
        b.Child = new TextBlock
        {
            Text = text,
            FontSize = 10.4,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = (Brush)FindResource(selected ? activeFgKey : "TextSecondaryBrush")
        };
        b.MouseEnter += (_, _) => { if (!selected) b.Background = ThemeManager.GetBrush("SurfaceHoverBrush"); };
        b.MouseLeave += (_, _) => { if (!selected) b.Background = ThemeManager.GetBrush("CardBgBrush"); };
        b.MouseLeftButtonUp += (_, e) => { onClick(); e.Handled = true; };
        return b;
    }

    private Border MakeStatusDotChip(string label, string dotBrushKey)
    {
        var chip = new Border
        {
            Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
            CornerRadius = new CornerRadius(5.5),
            Padding = new Thickness(6, 2, 6.5, 2),
            Margin = new Thickness(0, 0, 4.5, 4)
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new Ellipse
        {
            Width = 5.5,
            Height = 5.5,
            Fill = (Brush)FindResource(dotBrushKey),
            Margin = new Thickness(0, 0, 4.5, 0)
        });
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 10.0,
            Foreground = (Brush)FindResource("TextSecondaryBrush")
        });
        chip.Child = row;
        return chip;
    }

    private Border MakeMicroBadge(string text, string bgKey, string fgKey) => new()
    {
        Background = ThemeManager.GetBrush(bgKey),
        CornerRadius = new CornerRadius(4.5),
        Padding = new Thickness(5.5, 1.5, 5.5, 1.5),
        Margin = new Thickness(0, 0, 4, 0),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 9.6,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource(fgKey)
        }
    };

    // ==================== L4 PREFERENCE CHANGE & CLEAN REVIEW BANNERS ====================

    private void ChangePreference(Workspace w, UserPreference p, Func<Workspace, UserPreference, bool> edit)
    {
        if (w != _memory.Work) return;
        var next = MemoryStore.Clone(_memory);
        var copy = next.Work.Preferences.Single(x => x.Id == p.Id);
        if (!edit(next.Work, copy)) { FooterStatusText.Text = "请先解锁或处理同名偏好"; return; }
        _movePreference = null;
        _editingPrefId = null;
        _expandedPrefMenuId = null;
        next.Work.Audit.Add($"{DateTime.Now:g} · 更新 L4 · {copy.Title} · {copy.State}");
        _distributionStatus = "偏好已更新 · 点击「分发到 Agent」同步";
        CommitChange(next, "已保存偏好");
    }

    private void RenderReview(Workspace w)
    {
        // 1. Cross-session Dreaming proposals in sleek Morandi card
        if (w.PreferenceIdeas.Count > 0)
        {
            var ideaCard = new Border
            {
                Background = ThemeManager.GetBrush("FocusCardBgBrush"),
                BorderBrush = ThemeManager.GetBrush("CatExploreBarBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(11.5, 9, 11.5, 9),
                Margin = new Thickness(0, 0, 0, 9)
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = $"✦ 跨会话整理建议 · {w.PreferenceIdeas.Count}",
                FontSize = 11.6,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("CatExploreFgBrush"),
                Margin = new Thickness(0, 0, 0, 6)
            });

            foreach (var idea in w.PreferenceIdeas.ToArray())
            {
                var captured = idea;
                var target = w.Preferences.FirstOrDefault(p => p.Id == captured.Target);
                var box = new Border
                {
                    Background = ThemeManager.GetBrush("CardBgBrush"),
                    CornerRadius = new CornerRadius(8.5),
                    Padding = new Thickness(9, 7, 9, 7),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var iStack = new StackPanel();
                var head = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };

                void Decide(bool accept)
                {
                    if (w != _memory.Work) return;
                    var next = MemoryStore.Clone(_memory);
                    var hits = EvidenceIndex.Snapshot(EnabledSources()).SelectMany(t => t.Rows
                        .Where(e => captured.Sources.Contains(e.Id)).Select(e => new Hit(t, e)));
                    if (!DreamEngine.Decide(next.Work, captured, hits, accept))
                    { FooterStatusText.Text = "证据、锁定或规则已变更，建议已失效"; return; }
                    if (accept) _distributionStatus = "偏好已更新 · 点击「分发到 Agent」同步";
                    CommitChange(next, accept ? "已采纳整理建议" : "已忽略建议");
                }

                var btns = new StackPanel { Orientation = Orientation.Horizontal };
                DockPanel.SetDock(btns, Dock.Right);
                btns.Children.Add(MakeTinyCardAction(captured.Target == null ? "✓ 收录 L4" : "确认退出", () => Decide(true), highlight: true));
                btns.Children.Add(MakeTinyCardAction("忽略", () => Decide(false)));
                head.Children.Add(btns);

                head.Children.Add(new TextBlock
                {
                    Text = captured.Target == null ? "建议升格 L4 · 默认仅本机" : $"建议退出 · {target?.Title}",
                    FontSize = 10.6,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource(captured.Target == null ? "CatExploreFgBrush" : "StatusWarnBrush")
                });
                iStack.Children.Add(head);

                iStack.Children.Add(new TextBlock
                {
                    Text = captured.Rule,
                    FontSize = 12.0,
                    Foreground = (Brush)FindResource("TextPrimaryBrush"),
                    TextWrapping = TextWrapping.Wrap
                });
                iStack.Children.Add(new TextBlock
                {
                    Text = $"{captured.Reason} · {captured.Sources.Length} 条依据",
                    FontSize = 10.5,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                box.Child = iStack;
                stack.Children.Add(box);
            }
            ideaCard.Child = stack;
            ContentHost.Children.Add(ideaCard);
        }

        // 2. Quiet 45-day stale banner (never intrusive!)
        var now = DateTimeOffset.Now;
        var stale = w.Preferences.Where(p => PreferenceService.Stale(p, now)).ToArray();
        if (stale.Length > 0)
        {
            var staleBanner = new Border
            {
                Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
                BorderBrush = ThemeManager.GetBrush("DividerBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var sStack = new StackPanel();
            var sHead = new DockPanel();
            var toggle = MakeTinyCardAction(_showStale ? "收起" : "点击盘点", () =>
            {
                _showStale = !_showStale;
                RenderCurrentTab(false);
            });
            DockPanel.SetDock(toggle, Dock.Right);
            sHead.Children.Add(toggle);
            sHead.Children.Add(new TextBlock
            {
                Text = $"{stale.Length} 条偏好超过 45 天未更新",
                FontSize = 11.2,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            });
            sStack.Children.Add(sHead);

            if (_showStale)
            {
                foreach (var p in stale)
                {
                    var captured = p;
                    var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
                    var rowBtns = new StackPanel { Orientation = Orientation.Horizontal };
                    DockPanel.SetDock(rowBtns, Dock.Right);
                    rowBtns.Children.Add(MakeTinyCardAction("继续保留", () => ChangePreference(w, captured, PreferenceService.Keep), highlight: true));
                    rowBtns.Children.Add(MakeTinyCardAction("退出", () => ChangePreference(w, captured, (work, copy) => PreferenceService.Retire(work, copy))));
                    row.Children.Add(rowBtns);
                    row.Children.Add(new TextBlock
                    {
                        Text = captured.Title,
                        FontSize = 11.6,
                        Foreground = (Brush)FindResource("TextPrimaryBrush"),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    sStack.Children.Add(row);
                }
            }
            staleBanner.Child = sStack;
            ContentHost.Children.Add(staleBanner);
        }
    }

    // ==================== CLEAN L4 INLINE ACTION DRAWER & EXIT REVIEW STRIP ====================

    private void RenderPreferenceActions(StackPanel stack, Workspace w, UserPreference p)
    {
        if (p.State == PreferenceState.ExitCandidate)
        {
            var reviewStrip = new Border
            {
                Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
                BorderBrush = (Brush)FindResource("StatusWarnBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8.5, 6, 8.5, 6),
                Margin = new Thickness(0, 6, 0, 0)
            };
            var rDock = new DockPanel();
            var rBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(rBtns, Dock.Right);
            rBtns.Children.Add(MakeTinyCardAction("保留", () => ChangePreference(w, p, (work, copy) =>
            {
                copy.IgnoreMissing = copy.ReviewReason == "来源已移除";
                return PreferenceService.Keep(work, copy);
            }), highlight: true));
            if (!p.Locked)
                rBtns.Children.Add(MakeTinyCardAction("退出", () => ChangePreference(w, p, (work, copy) => PreferenceService.Retire(work, copy))));
            rDock.Children.Add(rBtns);

            rDock.Children.Add(new TextBlock
            {
                Text = "待复核 · " + p.ReviewReason,
                FontSize = 10.8,
                Foreground = (Brush)FindResource("StatusWarnBrush"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            });
            reviewStrip.Child = rDock;
            stack.Children.Add(reviewStrip);
        }

        // Only expand extra actions when the user clicks 「⋯」 on this preference card!
        if (!string.Equals(_expandedPrefMenuId, p.Id, StringComparison.Ordinal)) return;

        var menuBox = new Border
        {
            Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 7, 0, 0)
        };
        var menuStack = new StackPanel();

        var actions = new WrapPanel();
        actions.Children.Add(MakeTinyCardAction("编辑内容", () =>
        {
            _editingPrefId = p.Id;
            _expandedPrefMenuId = null;
            RenderCurrentTab(false);
        }));

        if (!p.Locked)
        {
            actions.Children.Add(MakeTinyCardAction(_movePreference == p.Id ? "取消降级" : "↓ 降级到 L3 场景", () =>
            {
                _movePreference = _movePreference == p.Id ? null : p.Id;
                RenderCurrentTab(false);
            }));
            actions.Children.Add(MakeTinyCardAction("退出偏好", () =>
                ChangePreference(w, p, (work, copy) => PreferenceService.Retire(work, copy))));
        }
        else
        {
            actions.Children.Add(new TextBlock
            {
                Text = "已锁定 · 解锁后可降级或退出",
                FontSize = 10.3,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            });
        }
        menuStack.Children.Add(actions);

        if (_movePreference == p.Id && !p.Locked)
        {
            menuStack.Children.Add(new TextBlock
            {
                Text = "选择降级目标场景：",
                FontSize = 10.4,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                Margin = new Thickness(2, 6, 0, 4)
            });
            var scenePills = new WrapPanel();
            foreach (var d in w.Directions.Where(d => !d.Dormant))
            {
                var capturedDir = d;
                var shortName = capturedDir.Name.Length > 15 ? capturedDir.Name[..14] + "…" : capturedDir.Name;
                scenePills.Children.Add(MakeDestinationChoicePill("L3 · " + shortName, "CatExploreBgBrush", "CatExploreFgBrush", false, () =>
                    ChangePreference(w, p, (work, copy) => PreferenceService.Retire(work, copy, work.Directions.Single(x => x.Id == capturedDir.Id)))));
            }
            menuStack.Children.Add(scenePills);
        }

        menuBox.Child = menuStack;
        stack.Children.Add(menuBox);
    }

    // ==================== STRUCTURED 4-SECTION L3 SCENE VIEW ====================

    private void RenderSceneFacts(StackPanel stack, Workspace w, Direction d)
    {
        var linked = _memory.Topics.FirstOrDefault(t => t.TopicId == d.LinkedTopicId);
        var facts = w.Facts.Where(f => f.DirectionId == d.Id).ToList();
        var notes = w.Notes.Where(n => n.DirectionId == d.Id && !n.Revoked).OrderByDescending(n => n.Locked).ToList();
        var pathFacts = facts.Where(f => !string.IsNullOrWhiteSpace(f.Path)).ToList();

        // Section 1: 当前工作副本 (Current Working Copy)
        if (!string.IsNullOrWhiteSpace(d.CurrentCopy) || pathFacts.Count > 0)
        {
            var copyBox = new Border
            {
                Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(9, 7, 9, 7),
                Margin = new Thickness(0, 6, 0, 0)
            };
            var cStack = new StackPanel();
            cStack.Children.Add(MakeSceneSectionHeader("当前工作副本"));

            if (!string.IsNullOrWhiteSpace(d.CurrentCopy))
            {
                cStack.Children.Add(new TextBlock
                {
                    Text = d.CurrentCopy,
                    FontFamily = (FontFamily)FindResource("MonoFont"),
                    FontSize = 10.6,
                    Foreground = (Brush)FindResource("TextPrimaryBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 2)
                });
            }

            foreach (var pf in pathFacts.Where(f => f.Path != d.CurrentCopy))
            {
                var capturedFact = pf;
                var candRow = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
                var setBtn = MakeTinyCardAction("设为当前副本", () =>
                {
                    if (w != _memory.Work) return;
                    var next = MemoryStore.Clone(_memory);
                    var target = next.Work.Directions.Single(x => x.Id == d.Id);
                    target.CurrentCopy = capturedFact.Path;
                    target.Revision++;
                    CommitChange(next, "已设置当前工作副本");
                }, highlight: true);
                DockPanel.SetDock(setBtn, Dock.Right);
                candRow.Children.Add(setBtn);
                candRow.Children.Add(new TextBlock
                {
                    Text = capturedFact.Path!,
                    FontFamily = (FontFamily)FindResource("MonoFont"),
                    FontSize = 10.2,
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center
                });
                cStack.Children.Add(candRow);
            }

            copyBox.Child = cStack;
            stack.Children.Add(copyBox);
        }

        // Section 2: 长期约定 (Imported Facts + Decision Notes)
        var conventionNotes = notes.Where(n => n.Kind is not ("未决" or "待核实")).ToList();
        if (facts.Count > 0 || conventionNotes.Count > 0)
        {
            stack.Children.Add(MakeSceneSectionHeader("长期约定", topMargin: 8));
            foreach (var fact in facts)
            {
                var captured = fact;
                var row = new Border
                {
                    Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
                    CornerRadius = new CornerRadius(7.5),
                    Padding = new Thickness(8.5, 6, 8.5, 6),
                    Margin = new Thickness(0, 0, 0, 4.5)
                };
                var rStack = new StackPanel();
                var rHead = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
                var shareBtn = MakeTinyCardAction(captured.Shared ? "共享" : "仅本机", () =>
                {
                    if (w != _memory.Work) return;
                    var next = MemoryStore.Clone(_memory);
                    int index = next.Work.Facts.IndexOf(captured);
                    if (index < 0) return;
                    next.Work.Facts[index] = captured with { Shared = !captured.Shared };
                    next.Work.Directions.Single(x => x.Id == d.Id).Revision++;
                    CommitChange(next, captured.Shared ? "已设为仅本机" : "已允许在交接简报中共享");
                }, highlight: captured.Shared);
                DockPanel.SetDock(shareBtn, Dock.Right);
                rHead.Children.Add(shareBtn);

                var leftMeta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                leftMeta.Children.Add(MakeMicroBadge(captured.Kind, "CatExploreBgBrush", "CatExploreFgBrush"));
                leftMeta.Children.Add(new TextBlock
                {
                    Text = captured.Title,
                    FontSize = 11.6,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("TextPrimaryBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                });
                rHead.Children.Add(leftMeta);
                rStack.Children.Add(rHead);

                rStack.Children.Add(new TextBlock
                {
                    Text = captured.Text.Length > 140 ? captured.Text[..140] + "…" : captured.Text,
                    FontSize = 11.2,
                    LineHeight = 17.2,
                    Foreground = (Brush)FindResource("TextSecondaryBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    ToolTip = captured.Text
                });
                row.Child = rStack;
                stack.Children.Add(row);
            }

            foreach (var n in conventionNotes.Take(6))
            {
                var captured = n;
                var noteRow = new DockPanel { Margin = new Thickness(2, 2, 0, 3) };
                var lockBtn = MakeTinyCardAction(captured.Locked ? "🔒" : "锁定", () =>
                {
                    var idx = workNotesIndex(w, captured);
                    if (idx >= 0)
                    {
                        w.Notes[idx] = captured with { Locked = !captured.Locked };
                        SaveMemory();
                        RenderCurrentTab(false);
                    }
                }, highlight: captured.Locked);
                DockPanel.SetDock(lockBtn, Dock.Right);
                noteRow.Children.Add(lockBtn);
                noteRow.Children.Add(new TextBlock
                {
                    Text = $"· [{captured.Kind}] {captured.Text}",
                    FontSize = 11.5,
                    LineHeight = 17.5,
                    Foreground = (Brush)FindResource("TextPrimaryBrush"),
                    TextWrapping = TextWrapping.Wrap
                });
                stack.Children.Add(noteRow);
            }
        }

        // Section 3: 已验证结论 (Done items from linked Topic)
        if (linked != null && linked.DoneItems.Count > 0)
        {
            stack.Children.Add(MakeSceneSectionHeader("已验证结论", topMargin: 7));
            foreach (var done in linked.DoneItems.Take(4))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "✓  " + done,
                    FontSize = 11.4,
                    LineHeight = 17.5,
                    Foreground = (Brush)FindResource("TextSecondaryBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 1.5, 0, 1.5)
                });
            }
        }

        // Section 4: 待验证事项 (NextGoals + open Notes)
        var pendingNotes = notes.Where(n => n.Kind is "未决" or "待核实").ToList();
        if ((linked != null && linked.NextGoals.Count > 0) || pendingNotes.Count > 0)
        {
            stack.Children.Add(MakeSceneSectionHeader("待验证事项", topMargin: 7));
            if (linked != null)
            {
                foreach (var goal in linked.NextGoals.Take(3))
                {
                    stack.Children.Add(new TextBlock
                    {
                        Text = "○  " + goal,
                        FontSize = 11.4,
                        LineHeight = 17.5,
                        Foreground = (Brush)FindResource("TextPrimaryBrush"),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(2, 1.5, 0, 1.5)
                    });
                }
            }
            foreach (var pn in pendingNotes.Take(3))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "○  " + pn.Text,
                    FontSize = 11.4,
                    LineHeight = 17.5,
                    Foreground = (Brush)FindResource("TextPrimaryBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 1.5, 0, 1.5)
                });
            }
        }

        if (!string.IsNullOrWhiteSpace(d.Acceptance))
        {
            stack.Children.Add(new TextBlock
            {
                Text = "验收标准：" + d.Acceptance,
                FontSize = 11.0,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 6, 0, 2)
            });
        }

        if (linked == null && facts.Count == 0 && notes.Count == 0)
        {
            stack.Children.Add(MemoryLine("暂无沉淀约定，可在 L4 导入对应项目的 Claude 记忆，或采纳整理建议。", muted: true));
        }

        // Clean Scene Footer: 关联会话 N  |  subtle ⋯ 管理
        var footerBar = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        if (d.LinkedTopicId != null)
        {
            bool manageOpen = string.Equals(_expandedSceneManageId, d.Id, StringComparison.Ordinal);
            var manageBtn = MakeTinyCardAction(manageOpen ? "收起管理" : "⋯ 管理", () =>
            {
                _expandedSceneManageId = manageOpen ? null : d.Id;
                _mergeFrom = null;
                RenderCurrentTab(false);
            });
            DockPanel.SetDock(manageBtn, Dock.Right);
            footerBar.Children.Add(manageBtn);
        }
        footerBar.Children.Add(new TextBlock
        {
            Text = $"关联会话 {d.Sessions.Count}",
            FontSize = 10.6,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(footerBar);

        if (d.LinkedTopicId == null || !string.Equals(_expandedSceneManageId, d.Id, StringComparison.Ordinal)) return;

        var manageBox = new Border
        {
            Background = ThemeManager.GetBrush("SurfaceSubtleBrush"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 6, 0, 0)
        };
        var mStack = new StackPanel();
        if (w.Merges.Any(x => x.Target == d.Id))
        {
            mStack.Children.Add(MakeTinyCardAction("↩ 拆回原场景", () =>
            {
                if (w != _memory.Work) return;
                var next = MemoryStore.Clone(_memory);
                next.Work.Split(next.Work.Directions.Single(x => x.Id == d.Id));
                SceneSyncEngine.Sync(next);
                _expandedSceneManageId = null;
                CommitChange(next, "已拆回原场景");
            }));
        }
        else
        {
            var mRow = new WrapPanel();
            mRow.Children.Add(MakeTinyCardAction(_mergeFrom == d.Id ? "取消合并" : "合并到其他场景…", () =>
            {
                _mergeFrom = _mergeFrom == d.Id ? null : d.Id;
                RenderCurrentTab(false);
            }));
            mRow.Children.Add(MakeTinyCardAction("解绑主线", () =>
            {
                if (w != _memory.Work) return;
                var next = MemoryStore.Clone(_memory);
                var target = next.Work.Directions.Single(x => x.Id == d.Id);
                next.Work.DetachedTopics.Add(target.LinkedTopicId!);
                target.LinkedTopicId = null;
                target.Dormant = false;
                target.Paused = true;
                target.Revision++;
                _expandedSceneManageId = null;
                CommitChange(next, "已保留场景内容并停止自动同步");
            }));
            mStack.Children.Add(mRow);

            if (_mergeFrom == d.Id)
            {
                var targets = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
                foreach (var other in w.Directions.Where(x => x != d && !x.Dormant && x.LinkedTopicId != null && !w.Merges.Any(m => m.Target == x.Id)))
                {
                    var capturedOther = other;
                    var shortName = capturedOther.Name.Length > 15 ? capturedOther.Name[..14] + "…" : capturedOther.Name;
                    targets.Children.Add(MakeDestinationChoicePill("→ " + shortName, "CatExploreBgBrush", "CatExploreFgBrush", false, () =>
                    {
                        if (w != _memory.Work) return;
                        var next = MemoryStore.Clone(_memory);
                        try
                        {
                            next.Work.Join(next.Work.Directions.Single(x => x.Id == d.Id), next.Work.Directions.Single(x => x.Id == capturedOther.Id));
                            SceneSyncEngine.Sync(next);
                            _mergeFrom = null;
                            _expandedSceneManageId = null;
                            CommitChange(next, "已合并场景，展开目标场景可随时拆回");
                        }
                        catch (InvalidOperationException ex) { FooterStatusText.Text = ex.Message; }
                    }));
                }
                mStack.Children.Add(targets);
            }
        }
        manageBox.Child = mStack;
        stack.Children.Add(manageBox);
    }

    private static int workNotesIndex(Workspace w, Note n) => w.Notes.IndexOf(n);

    private TextBlock MakeSceneSectionHeader(string title, double topMargin = 0) => new()
    {
        Text = title,
        FontSize = 10.4,
        FontWeight = FontWeights.SemiBold,
        Foreground = (Brush)FindResource("CatExploreFgBrush"),
        Margin = new Thickness(0, topMargin, 0, 3.5)
    };

    private async Task OrganizePreferencesAsync()
    {
        if (_dreamRunning || _isUpdating || _store.ReadOnly || !_liveSources) return;
        if (!GeminiClient.HasApiKeyConfigured())
        { FooterStatusText.Text = "请先配置 Gemini，本地导入不需要密钥"; return; }
        var w = _memory.Work;
        _dreamRunning = true;
        RenderCurrentTab(false);
        try
        {
            var draft = DreamEngine.PreparePreferences(w, EvidenceIndex.Snapshot(EnabledSources()));
            if (draft == null) { FooterStatusText.Text = "近期没有可核实的跨会话纠偏记录"; return; }
            var batch = await GeminiClient.DreamAsync(draft.Prompt, false, _lifetime.Token, preferences: true);
            if (_isExiting || w != _memory.Work || _store.HasExternalChange())
            { FooterStatusText.Text = "记忆已变化，请重新整理"; return; }
            var next = MemoryStore.Clone(_memory);
            int count = DreamEngine.StagePreferences(next.Work, draft, batch);
            if (count != 0) CommitChange(next, $"发现 {count} 条跨会话偏好建议", false);
            else FooterStatusText.Text = "暂无新的跨会话偏好建议";
        }
        catch (Exception ex) { FooterStatusText.Text = "整理未完成 · " + DisclosureFilter.Clean(ex.Message); }
        finally
        {
            _dreamRunning = false;
            _statusUntil = DateTimeOffset.Now.AddSeconds(15);
            if (!_isExiting) RenderCurrentTab(false);
        }
    }
}
