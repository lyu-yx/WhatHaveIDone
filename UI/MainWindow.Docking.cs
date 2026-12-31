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
    // ==================== MULTI-MONITOR PHYSICAL-PIXEL DRAG, SNAP & SEAMLESS HIDE ====================

    private bool IsCompletelyHiddenStyle =>
        !string.Equals(_settings.CollapsedStyle, "Hairline", StringComparison.OrdinalIgnoreCase);

    private (int WidthPx, int HeightPx) GetTargetExpandedSizePx(PhysicalMonitorInfo mon)
    {
        int wPx = Math.Clamp((int)Math.Round(_expandedWidthDip * mon.Scale), (int)Math.Round(386 * mon.Scale), Math.Max(400, mon.WorkAreaPx.Width - 24));
        int hPx = Math.Clamp((int)Math.Round(_expandedHeightDip * mon.Scale), (int)Math.Round(460 * mon.Scale), Math.Max(460, mon.WorkAreaPx.Height - 20));
        return (wPx, hPx);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (e.OriginalSource is DependencyObject dep && FindAncestorButton(dep) is not null)
            return;

        _slideAnimTimer.Stop();
        _slideGeneration++;
        HideHairlineWindow();
        WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: false);
        _shellSlideTransform.X = 0;
        RootShell.Opacity = 1.0;
        if (_isDockCollapsed || ExpandedMainGrid.Visibility != Visibility.Visible)
        {
            _isDockCollapsed = false;
            RestoreExpandedShellVisuals();
        }

        if (!WindowBackdropHelper.TryGetCursorPhysical(out var curPx)
            || !WindowBackdropHelper.TryGetWindowRectPhysical(this, out var rectPx))
            return;

        _isDraggingHeader = true;
        _dragStartCursorPx = curPx;
        _dragStartRectPx = rectPx;
        _dragCandidateDock = _settings.DockSide;
        _dragCandidateMonitorDevice = _settings.DockedMonitorDevice;
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void Header_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingHeader) return;
        if (!WindowBackdropHelper.TryGetCursorPhysical(out var curPx)) return;

        int dxPx = curPx.X - _dragStartCursorPx.X;
        int dyPx = curPx.Y - _dragStartCursorPx.Y;
        if (Math.Abs(dxPx) < 3 && Math.Abs(dyPx) < 3) return;

        // Track whichever monitor the mouse cursor is currently on!
        var mon = WindowBackdropHelper.GetMonitorForCursorPhysical();
        var wa = mon.WorkAreaPx;
        var (targetW, targetH) = GetTargetExpandedSizePx(mon);
        int snapThresholdPx = (int)Math.Round(SnapEdgeThresholdDip * mon.Scale);

        // Anchor cursor relative ratio smoothly even when crossing between 150% and 100% DPI monitors!
        double anchorRatioX = _dragStartRectPx.Width > 0
            ? Math.Clamp((double)(_dragStartCursorPx.X - _dragStartRectPx.Left) / _dragStartRectPx.Width, 0.1, 0.9)
            : 0.5;
        int anchorOffsetY = Math.Clamp(_dragStartCursorPx.Y - _dragStartRectPx.Top, 8, 56);

        int rawLeftPx = curPx.X - (int)Math.Round(targetW * anchorRatioX);
        int clampedTopPx = Math.Clamp(curPx.Y - anchorOffsetY, wa.Top, Math.Max(wa.Top, wa.Bottom - Math.Min(targetH, 120)));

        if (curPx.X <= wa.Left + snapThresholdPx || (rawLeftPx <= wa.Left + snapThresholdPx && curPx.X <= wa.Left + targetW / 2))
        {
            _dragCandidateDock = "Left";
            _dragCandidateMonitorDevice = mon.DeviceName;
            rawLeftPx = wa.Left;
            SnapPreviewText.Text = "⇤ 松手吸附至当前屏幕左侧边栏";
            SnapPreviewBanner.Visibility = Visibility.Visible;
        }
        else if (curPx.X >= wa.Right - snapThresholdPx || (rawLeftPx + targetW >= wa.Right - snapThresholdPx && curPx.X >= wa.Right - targetW / 2))
        {
            _dragCandidateDock = "Right";
            _dragCandidateMonitorDevice = mon.DeviceName;
            rawLeftPx = wa.Right - targetW;
            SnapPreviewText.Text = "⇥ 松手吸附至当前屏幕右侧边栏";
            SnapPreviewBanner.Visibility = Visibility.Visible;
        }
        else
        {
            _dragCandidateDock = "None";
            _dragCandidateMonitorDevice = mon.DeviceName;
            SnapPreviewBanner.Visibility = Visibility.Collapsed;
        }

        WindowBackdropHelper.SetWindowBoundsPhysical(this, rawLeftPx, clampedTopPx, targetW, targetH);
    }

    private void Header_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingHeader) return;
        _isDraggingHeader = false;
        ((UIElement)sender).ReleaseMouseCapture();
        SnapPreviewBanner.Visibility = Visibility.Collapsed;

        if (_dragCandidateDock is "Left" or "Right")
        {
            _settings.DockSide = _dragCandidateDock;
            _settings.DockedMonitorDevice = _dragCandidateMonitorDevice;
            SnapToEdge(_dragCandidateDock, _dragCandidateMonitorDevice, collapseImmediately: false, animate: false);
            FooterStatusText.Text = _dragCandidateDock == "Right" ? "已吸附当前屏幕右侧边栏" : "已吸附当前屏幕左侧边栏";
        }
        else
        {
            if (_settings.DockSide != "None")
            {
                _settings.DockSide = "None";
                FooterStatusText.Text = "已恢复自由悬浮";
            }
            _settings.DockedMonitorDevice = _dragCandidateMonitorDevice;
            UpdateDockVisuals();
            UpdateTaskbarVisibility();
        }

        _mouseOutsideSince = null;
        SaveWindowGeometry();
        SaveSettings();
        if (_settings.ThemeMode == "Auto") ApplyAdaptiveTheme(false);
    }

    private void CollapsedHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!WindowBackdropHelper.TryGetCursorPhysical(out var curPx)
            || !WindowBackdropHelper.TryGetWindowRectPhysical(this, out var rectPx))
            return;

        _isDraggingCollapsedHandle = true;
        _collapsedDragMoved = false;
        _dragStartCursorPx = curPx;
        _dragStartRectPx = rectPx;
        CollapsedHairlineStrip.CaptureMouse();
        e.Handled = true;
    }

    private void CollapsedHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingCollapsedHandle) return;
        if (!WindowBackdropHelper.TryGetCursorPhysical(out var curPx)) return;

        int dx = curPx.X - _dragStartCursorPx.X;
        int dy = curPx.Y - _dragStartCursorPx.Y;
        if (Math.Abs(dy) > 5 || Math.Abs(dx) > 5)
            _collapsedDragMoved = true;

        var mon = WindowBackdropHelper.GetMonitorForWindowPhysical(this, _settings.DockedMonitorDevice);
        var wa = mon.WorkAreaPx;
        int newTop = Math.Clamp(_dragStartRectPx.Top + dy, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - 160));
        WindowBackdropHelper.MoveWindowPhysical(this, _dragStartRectPx.Left, newTop);
    }

    private void CollapsedHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingCollapsedHandle) return;
        _isDraggingCollapsedHandle = false;
        CollapsedHairlineStrip.ReleaseMouseCapture();

        if (!_collapsedDragMoved)
            ExpandDockedSidebar(animate: true);
        else
        {
            SaveWindowGeometry();
            SaveSettings();
        }
    }

    private void ToggleSidebarDockMode()
    {
        var mon = WindowBackdropHelper.GetMonitorForWindowPhysical(this, _settings.DockedMonitorDevice);
        var wa = mon.WorkAreaPx;
        var (wPx, hPx) = GetTargetExpandedSizePx(mon);

        if (_settings.DockSide is "Left" or "Right")
        {
            if (_isDockCollapsed)
                ExpandDockedSidebar(animate: false);

            var prevSide = _settings.DockSide;
            _settings.DockSide = "None";
            WindowBackdropHelper.TryGetWindowRectPhysical(this, out var curRect);
            int topPx = Math.Clamp(curRect.Top, wa.Top + 12, Math.Max(wa.Top + 12, wa.Bottom - hPx - 12));
            int padPx = (int)Math.Round(28 * mon.Scale);
            int newLeftPx = prevSide == "Right" ? Math.Max(wa.Left + 20, wa.Right - wPx - padPx) : wa.Left + padPx;

            WindowBackdropHelper.SetWindowBoundsPhysical(this, newLeftPx, topPx, wPx, hPx);
            UpdateDockVisuals();
            UpdateTaskbarVisibility();
            FooterStatusText.Text = "已切换为自由悬浮";
        }
        else
        {
            WindowBackdropHelper.TryGetWindowRectPhysical(this, out var curRect);
            int distLeft = Math.Abs(curRect.Left - wa.Left);
            int distRight = Math.Abs(wa.Right - curRect.Right);
            var side = distLeft < distRight ? "Left" : "Right";
            _settings.DockSide = side;
            _settings.DockedMonitorDevice = mon.DeviceName;
            _settings.AutoHideWhenDocked = true;
            AutoHideDockCheck.IsChecked = true;
            SnapToEdge(side, mon.DeviceName, collapseImmediately: false, animate: true);
            FooterStatusText.Text = side == "Right" ? "已吸附当前屏幕右侧边栏" : "已吸附当前屏幕左侧边栏";
        }

        SaveWindowGeometry();
        SaveSettings();
    }

    private void SnapToEdge(string side, string? monitorDevice, bool collapseImmediately, bool animate)
    {
        animate &= Motion.Enabled;
        _slideAnimTimer.Stop();
        _slideGeneration++;
        var mon = WindowBackdropHelper.GetMonitorForWindowPhysical(this, monitorDevice);
        _settings.DockedMonitorDevice = mon.DeviceName;
        var wa = mon.WorkAreaPx;
        var (wPx, hPx) = GetTargetExpandedSizePx(mon);

        WindowBackdropHelper.TryGetWindowRectPhysical(this, out var curRect);
        int topPx = curRect.Height > 0
            ? Math.Clamp(curRect.Top, wa.Top + 10, Math.Max(wa.Top + 10, wa.Bottom - hPx - 10))
            : wa.Top + Math.Max(16, (wa.Height - hPx) / 5);

        if (collapseImmediately)
        {
            WindowBackdropHelper.SetWindowBoundsPhysical(this, side == "Right" ? wa.Right - wPx : wa.Left, topPx, wPx, hPx);
            CollapseDockedSidebar(animate);
        }
        else
        {
            _isDockCollapsed = false;
            HideHairlineWindow();
            WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: false);
            _shellSlideTransform.X = 0;
            RestoreExpandedShellVisuals();

            int targetX = side == "Right" ? wa.Right - wPx : wa.Left;
            WindowBackdropHelper.SetWindowBoundsPhysical(this, animate ? curRect.Left : targetX, topPx, wPx, hPx);
            if (animate && curRect.Width > 0)
            {
                StartPhysicalSlide(curRect.Left, targetX, topPx, RootShell.Opacity, 1.0, onDone: null);
            }
            else
            {
                RootShell.Opacity = 1.0;
            }
            UpdateTaskbarVisibility();
        }

        UpdateDockVisuals();
    }

    private void ExpandDockedSidebar(bool animate = true)
    {
        animate &= Motion.Enabled;
        if (_settings.DockSide is not ("Left" or "Right")) return;
        if (!_isDockCollapsed && !_slideAnimTimer.IsEnabled && ExpandedMainGrid.Visibility == Visibility.Visible) return;

        _slideAnimTimer.Stop();
        int gen = ++_slideGeneration;
        _mouseOutsideSince = null;
        _mouseHoverEdgeSince = null;

        var mon = WindowBackdropHelper.GetMonitorForWindowPhysical(this, _settings.DockedMonitorDevice);
        var wa = mon.WorkAreaPx;
        var (wPx, hPx) = GetTargetExpandedSizePx(mon);
        bool sharedEdge = (_settings.DockSide == "Left" && mon.HasMonitorOnLeft)
                          || (_settings.DockSide == "Right" && mon.HasMonitorOnRight);

        WindowBackdropHelper.TryGetWindowRectPhysical(this, out var curRect);
        int topPx = Math.Clamp(curRect.Top, wa.Top + 10, Math.Max(wa.Top + 10, wa.Bottom - hPx - 10));
        int expandedXPx = _settings.DockSide == "Right" ? wa.Right - wPx : wa.Left;

        _isDockCollapsed = false;
        HideHairlineWindow();
        RestoreExpandedShellVisuals();
        UpdateTaskbarVisibility();

        void OnExpanded()
        {
            if (gen != _slideGeneration || _isDockCollapsed) return;
            _shellSlideTransform.X = 0;
            RootShell.Opacity = 1.0;
            if (ExpandedMainGrid.Visibility != Visibility.Visible)
                RestoreExpandedShellVisuals();
            if (_settings.ThemeMode == "Auto") ApplyAdaptiveTheme(false);
            if (_needsRenderOnExpand)
                RenderCurrentTab(animateFade: false);
            TryPlayQueuedEvolutionAnimation();
        }

        if (!animate)
        {
            WindowBackdropHelper.SetWindowBoundsPhysical(this, expandedXPx, topPx, wPx, hPx);
            WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: false);
            OnExpanded();
            return;
        }

        if (sharedEdge)
        {
            // Multi-monitor shared seam: keep HWND 100% inside owning monitor and slide RootShell inward via TranslateTransform!
            double startShiftDip = _settings.DockSide == "Right" ? _expandedWidthDip * 0.92 : -_expandedWidthDip * 0.92;
            _shellSlideTransform.X = startShiftDip;
            RootShell.Opacity = 0.12;
            WindowBackdropHelper.SetWindowBoundsPhysical(this, expandedXPx, topPx, wPx, hPx);
            WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: false);
            StartInnerTransformSlide(startShiftDip, 0.0, 0.12, 1.0, OnExpanded);
        }
        else
        {
            int hairlinePx = Math.Max(2, (int)Math.Round(HairlineVisibleDip * mon.Scale));
            int startXPx = _settings.DockSide == "Right" ? wa.Right - hairlinePx : wa.Left - wPx + hairlinePx;
            _shellSlideTransform.X = 0;
            const double startOp = 0.08;
            RootShell.Opacity = startOp;
            WindowBackdropHelper.SetWindowBoundsPhysical(this, startXPx, topPx, wPx, hPx);
            WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: false);
            StartPhysicalSlide(startXPx, expandedXPx, topPx, startOp, 1.0, OnExpanded);
        }
    }

    private void CollapseDockedSidebar(bool animate = true)
    {
        animate &= Motion.Enabled;
        if (_settings.DockSide is not ("Left" or "Right")) return;
        if (_isDockCollapsed && !_slideAnimTimer.IsEnabled) return;

        _slideAnimTimer.Stop();
        int gen = ++_slideGeneration;
        _mouseOutsideSince = null;
        _mouseHoverEdgeSince = null;
        Keyboard.ClearFocus();

        var mon = WindowBackdropHelper.GetMonitorForWindowPhysical(this, _settings.DockedMonitorDevice);
        var wa = mon.WorkAreaPx;
        var (wPx, hPx) = GetTargetExpandedSizePx(mon);
        bool sharedEdge = (_settings.DockSide == "Left" && mon.HasMonitorOnLeft)
                          || (_settings.DockSide == "Right" && mon.HasMonitorOnRight);

        WindowBackdropHelper.TryGetWindowRectPhysical(this, out var curRect);
        int topPx = Math.Clamp(curRect.Top, wa.Top + 10, Math.Max(wa.Top + 10, wa.Bottom - hPx - 10));

        _isDockCollapsed = true;
        UpdateTaskbarVisibility();
        UpdateCollapsedHairlineVisual();

        bool fullHide = IsCompletelyHiddenStyle;
        int hairlinePx = Math.Max(4, (int)Math.Round(HairlineVisibleDip * mon.Scale));

        void FinalizeCollapsed()
        {
            if (gen != _slideGeneration || !_isDockCollapsed) return;

            // CRITICAL ORDER TO PREVENT 1-FRAME FLASH:
            // 1. Cloak the main Acrylic window FIRST before moving or collapsing anything!
            WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: true);
            RootShell.Opacity = 0.0;
            RootShell.IsHitTestVisible = false;
            _shellSlideTransform.X = 0;
            ExpandedMainGrid.Visibility = Visibility.Collapsed;
            CollapsedHairlineStrip.Visibility = Visibility.Collapsed;
            MainWindowChrome.ResizeBorderThickness = new Thickness(0);

            // 2. Show the independent borderless 6px hairline strip (if Hairline style)
            if (fullHide)
                HideHairlineWindow();
            else
                ShowHairlineWindow(mon, topPx, hPx);

            // 3. Silently park the already-cloaked main HWND inside its owning monitor (zero visual flash!)
            int parkInsideX = _settings.DockSide == "Right" ? wa.Right - wPx : wa.Left;
            WindowBackdropHelper.SetWindowBoundsPhysical(this, parkInsideX, topPx, wPx, hPx);
        }

        if (!animate)
        {
            FinalizeCollapsed();
            return;
        }

        if (sharedEdge)
        {
            double endShiftDip = _settings.DockSide == "Right" ? _expandedWidthDip * 0.94 : -_expandedWidthDip * 0.94;
            StartInnerTransformSlide(0.0, endShiftDip, RootShell.Opacity, 0.0, FinalizeCollapsed);
        }
        else
        {
            // Fade smoothly to 0.0 during slide in BOTH Hidden & Hairline modes so the Acrylic slab dissolves seamlessly into the hairline!
            int endXPx = _settings.DockSide == "Right" ? wa.Right - hairlinePx : wa.Left - wPx + hairlinePx;
            StartPhysicalSlide(curRect.Left, endXPx, topPx, RootShell.Opacity, 0.0, FinalizeCollapsed);
        }
    }

    private Window? _hairlineWindow;
    private Border? _hairlineBarVisual;
    private bool _isDraggingHairlineWindow;
    private bool _hairlineWindowMoved;

    private void EnsureHairlineWindow()
    {
        if (_hairlineWindow is not null) return;

        _hairlineBarVisual = new Border
        {
            Width = 3,
            Margin = new Thickness(0, 36, 0, 36),
            CornerRadius = new CornerRadius(1.5),
            Opacity = 0.80,
            Background = (Brush)FindResource("AccentBrush")
        };

        var hitSurface = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            Cursor = Cursors.Hand,
            Child = _hairlineBarVisual
        };

        hitSurface.MouseLeftButtonDown += (_, e) =>
        {
            if (_hairlineWindow is null) return;
            if (!WindowBackdropHelper.TryGetCursorPhysical(out var curPx)
                || !WindowBackdropHelper.TryGetWindowRectPhysical(_hairlineWindow, out var rectPx))
                return;
            _isDraggingHairlineWindow = true;
            _hairlineWindowMoved = false;
            _dragStartCursorPx = curPx;
            _dragStartRectPx = rectPx;
            hitSurface.CaptureMouse();
            e.Handled = true;
        };

        hitSurface.MouseMove += (_, _) =>
        {
            if (!_isDraggingHairlineWindow || _hairlineWindow is null) return;
            if (!WindowBackdropHelper.TryGetCursorPhysical(out var curPx)) return;
            int dy = curPx.Y - _dragStartCursorPx.Y;
            if (Math.Abs(dy) > 5) _hairlineWindowMoved = true;
            var mon = WindowBackdropHelper.GetMonitorForWindowPhysical(this, _settings.DockedMonitorDevice);
            var wa = mon.WorkAreaPx;
            int newTop = Math.Clamp(_dragStartRectPx.Top + dy, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - 160));
            WindowBackdropHelper.MoveWindowPhysical(_hairlineWindow, _dragStartRectPx.Left, newTop);
            WindowBackdropHelper.MoveWindowPhysical(this, _settings.DockSide == "Right" ? wa.Right - GetTargetExpandedSizePx(mon).WidthPx : wa.Left, newTop);
        };

        hitSurface.MouseLeftButtonUp += (_, _) =>
        {
            if (!_isDraggingHairlineWindow) return;
            _isDraggingHairlineWindow = false;
            hitSurface.ReleaseMouseCapture();
            if (!_hairlineWindowMoved)
                ExpandDockedSidebar(animate: true);
            else
            {
                SaveWindowGeometry();
                SaveSettings();
            }
        };

        _hairlineWindow = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            Width = 6,
            Height = 400,
            Content = hitSurface
        };
    }

    private void ShowHairlineWindow(PhysicalMonitorInfo mon, int topPx, int hPx)
    {
        EnsureHairlineWindow();
        if (_hairlineWindow is null || _hairlineBarVisual is null) return;

        bool right = _settings.DockSide == "Right";
        _hairlineBarVisual.HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        _hairlineBarVisual.Background = _isUpdating
            ? (Brush)FindResource("AccentBrush")
            : _pendingWork.UnsyncedSessionCount > 0
                ? (Brush)FindResource("StatusWarnBrush")
                : (Brush)FindResource("AccentBrush");

        int stripWPx = Math.Max(6, (int)Math.Round(6 * mon.Scale));
        int stripX = right ? mon.WorkAreaPx.Right - stripWPx : mon.WorkAreaPx.Left;

        if (!_hairlineWindow.IsVisible)
            _hairlineWindow.Show();

        WindowBackdropHelper.SetTaskbarPresence(_hairlineWindow, false);
        WindowBackdropHelper.SetWindowBoundsPhysical(_hairlineWindow, stripX, topPx, stripWPx, hPx);
        _hairlineWindow.Topmost = true;
    }

    internal void HideHairlineWindow()
    {
        try
        {
            if (_hairlineWindow is not null && _hairlineWindow.IsVisible)
                _hairlineWindow.Hide();
        }
        catch { }
    }

    internal void CloseHairlineWindow()
    {
        try
        {
            _hairlineWindow?.Close();
            _hairlineWindow = null;
            _hairlineBarVisual = null;
        }
        catch { }
    }

    private void EnforceHairlineCollapsedBounds(PhysicalMonitorInfo? monOverride = null, int? topOverridePx = null, int? heightOverridePx = null)
    {
        var mon = monOverride ?? WindowBackdropHelper.GetMonitorForWindowPhysical(this, _settings.DockedMonitorDevice);
        var wa = mon.WorkAreaPx;
        var (wPx, defaultHPx) = GetTargetExpandedSizePx(mon);
        int hPx = heightOverridePx ?? defaultHPx;
        int topPx;
        if (topOverridePx.HasValue)
            topPx = topOverridePx.Value;
        else
        {
            WindowBackdropHelper.TryGetWindowRectPhysical(this, out var curRect);
            topPx = Math.Clamp(curRect.Top, wa.Top + 10, Math.Max(wa.Top + 10, wa.Bottom - hPx - 10));
        }

        int parkInsideX = _settings.DockSide == "Right" ? wa.Right - wPx : wa.Left;
        ExpandedMainGrid.Visibility = Visibility.Collapsed;
        CollapsedHairlineStrip.Visibility = Visibility.Collapsed;
        RootShell.Opacity = 0.0;
        RootShell.IsHitTestVisible = false;
        WindowBackdropHelper.SetWindowBoundsPhysical(this, parkInsideX, topPx, wPx, hPx);
        WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: true);
        ShowHairlineWindow(mon, topPx, hPx);
    }

    private void RestoreExpandedShellVisuals()
    {
        ResizeMode = ResizeMode.CanResize;
        MinWidth = 386;
        if (Math.Abs(Width - _expandedWidthDip) > 2) Width = _expandedWidthDip;
        if (Math.Abs(Height - _expandedHeightDip) > 2) Height = _expandedHeightDip;
        RootShell.BorderThickness = new Thickness(1.1);
        RootShell.CornerRadius = _settings.DockSide switch
        {
            "Right" => new CornerRadius(14, 0, 0, 14),
            "Left" => new CornerRadius(0, 14, 14, 0),
            _ => new CornerRadius(14)
        };
        RootShell.IsHitTestVisible = true;
        CollapsedHairlineStrip.Visibility = Visibility.Collapsed;
        ExpandedMainGrid.Visibility = Visibility.Visible;
        MainWindowChrome.ResizeBorderThickness = new Thickness(6);
    }

    private void StartPhysicalSlide(int fromXPx, int toXPx, int fixedTopPx, double fromOpacity, double toOpacity, Action? onDone)
    {
        if (Math.Abs(fromXPx - toXPx) <= 2 && Math.Abs(fromOpacity - toOpacity) < 0.02)
        {
            RootShell.Opacity = toOpacity;
            WindowBackdropHelper.MoveWindowPhysical(this, toXPx, fixedTopPx);
            onDone?.Invoke();
            return;
        }

        _slideUsesInnerTransform = false;
        _slideFromXPx = fromXPx;
        _slideToXPx = toXPx;
        _slideFixedTopPx = fixedTopPx;
        _slideFromOpacity = fromOpacity;
        _slideToOpacity = toOpacity;
        _slideStartTime = DateTime.UtcNow;
        _onSlideCompleted = onDone;
        _slideAnimTimer.Start();
    }

    private void StartInnerTransformSlide(double fromShiftDip, double toShiftDip, double fromOpacity, double toOpacity, Action? onDone)
    {
        _slideUsesInnerTransform = true;
        _slideFromInnerDip = fromShiftDip;
        _slideToInnerDip = toShiftDip;
        _slideFromOpacity = fromOpacity;
        _slideToOpacity = toOpacity;
        _slideStartTime = DateTime.UtcNow;
        _onSlideCompleted = onDone;
        _slideAnimTimer.Start();
    }

    private void SlideAnimTimer_Tick(object? sender, EventArgs e)
    {
        double elapsed = (DateTime.UtcNow - _slideStartTime).TotalMilliseconds;
        double t = Math.Clamp(elapsed / SlideDurationMs, 0.0, 1.0);
        double eased = 1.0 - Math.Pow(1.0 - t, 3.0);

        double currentOp = _slideFromOpacity + (_slideToOpacity - _slideFromOpacity) * eased;
        RootShell.Opacity = Math.Clamp(currentOp, 0.0, 1.0);

        if (_slideUsesInnerTransform)
        {
            _shellSlideTransform.X = _slideFromInnerDip + (_slideToInnerDip - _slideFromInnerDip) * eased;
        }
        else
        {
            int curX = (int)Math.Round(_slideFromXPx + (_slideToXPx - _slideFromXPx) * eased);
            WindowBackdropHelper.MoveWindowPhysical(this, curX, _slideFixedTopPx);
        }

        if (t >= 1.0)
        {
            _slideAnimTimer.Stop();
            var cb = _onSlideCompleted;
            _onSlideCompleted = null;
            cb?.Invoke();
        }
    }

    private void DockHoverTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible || _isExiting || _settings.DockSide is not ("Left" or "Right")) return;
        if (_isDraggingHeader || _isDraggingCollapsedHandle || _slideAnimTimer.IsEnabled) return;

        if (!WindowBackdropHelper.TryGetCursorPhysical(out var p)
            || !WindowBackdropHelper.TryGetWindowRectPhysical(this, out var winRect))
            return;

        var mon = WindowBackdropHelper.GetMonitorForWindowPhysical(this, _settings.DockedMonitorDevice);
        var wa = mon.WorkAreaPx;
        var (_, targetHPx) = GetTargetExpandedSizePx(mon);

        if (_isDockCollapsed)
        {
            int cornerExclusionPx = (int)Math.Round(56 * mon.Scale);
            int safeTop = Math.Max(winRect.Top, wa.Top + cornerExclusionPx);
            int safeBottom = Math.Min(winRect.Top + Math.Max(winRect.Height, targetHPx), wa.Bottom - cornerExclusionPx);
            if (safeBottom <= safeTop + 60)
            {
                safeTop = wa.Top + cornerExclusionPx;
                safeBottom = wa.Bottom - cornerExclusionPx;
            }

            bool sharedSeam = (_settings.DockSide == "Left" && mon.HasMonitorOnLeft)
                              || (_settings.DockSide == "Right" && mon.HasMonitorOnRight);

            int triggerPx = Math.Max(6, (int)Math.Round(7 * mon.Scale));
            bool inY = p.Y >= safeTop && p.Y <= safeBottom;
            bool inX = _settings.DockSide == "Right"
                ? (p.X >= wa.Right - triggerPx && p.X <= wa.Right + (sharedSeam ? 2 : 8))
                : (p.X >= wa.Left - (sharedSeam ? 2 : 8) && p.X <= wa.Left + triggerPx);

            if (inX && inY && Mouse.LeftButton != MouseButtonState.Pressed)
            {
                _mouseHoverEdgeSince ??= DateTime.UtcNow;
                // Require 250ms intentional dwell on a shared multi-monitor seam so normal cross-monitor mouse travel never triggers!
                int requiredDwellMs = sharedSeam ? 250 : 75;
                if ((DateTime.UtcNow - _mouseHoverEdgeSince.Value).TotalMilliseconds >= requiredDwellMs)
                {
                    ExpandDockedSidebar(animate: true);
                }
            }
            else
            {
                _mouseHoverEdgeSince = null;
            }
        }
        else if (_settings.AutoHideWhenDocked)
        {
            if (_isModalDialogOpen
                || SettingsDrawer.Visibility == Visibility.Visible
                || _drag != null
                || Mouse.LeftButton == MouseButtonState.Pressed)
            {
                _mouseOutsideSince = null;
                return;
            }

            int gracePx = (int)Math.Round(18 * mon.Scale);
            bool inside = p.X >= winRect.Left - gracePx
                          && p.X <= winRect.Right + gracePx
                          && p.Y >= winRect.Top - gracePx
                          && p.Y <= winRect.Bottom + gracePx;

            if (!inside)
            {
                _mouseOutsideSince ??= DateTime.UtcNow;
                if ((DateTime.UtcNow - _mouseOutsideSince.Value).TotalMilliseconds >= 340)
                {
                    CollapseDockedSidebar(animate: true);
                }
            }
            else
            {
                _mouseOutsideSince = null;
            }
        }
    }

    private void UpdateHeaderLayout()
    {
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var docked = _settings.DockSide is "Left" or "Right";
        ThemeBadge.Visibility = width >= 490 ? Visibility.Visible : Visibility.Collapsed;
        ThemeCycleButton.Visibility = DockToggleButton.Visibility = width >= 440 ? Visibility.Visible : Visibility.Collapsed;
        DockStateBadge.Visibility = docked && width >= 560 ? Visibility.Visible : Visibility.Collapsed;
        AutoHideLockButton.Visibility = docked && width >= 475 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateDockVisuals()
    {
        bool docked = _settings.DockSide is "Left" or "Right";

        RootShell.CornerRadius = _settings.DockSide switch
        {
            "Right" => new CornerRadius(14, 0, 0, 14),
            "Left" => new CornerRadius(0, 14, 14, 0),
            _ => new CornerRadius(14)
        };

        UpdateHeaderLayout();
        if (docked)
        {
            var sideText = _settings.DockSide == "Right" ? "右贴边" : "左贴边";
            DockStateBadgeText.Text = _settings.AutoHideWhenDocked ? sideText : $"{sideText} · 常驻";
        }

        DockToggleButton.Foreground = docked
            ? (Brush)FindResource("AccentBrush")
            : (Brush)FindResource("TextSecondaryBrush");

        DockToggleIcon.RenderTransformOrigin = new Point(0.5, 0.5);
        DockToggleIcon.RenderTransform = _settings.DockSide == "Left"
            ? new ScaleTransform(-1, 1)
            : Transform.Identity;

        AutoHideLockButton.Opacity = _settings.AutoHideWhenDocked ? 0.5 : 1.0;
        AutoHideLockButton.Foreground = _settings.AutoHideWhenDocked
            ? (Brush)FindResource("TextSecondaryBrush")
            : (Brush)FindResource("AccentBrush");

        UpdateCollapsedHairlineVisual();
        UpdateSettingsActivePills();
    }

    private void UpdateCollapsedStyleButtons() => UpdateSettingsActivePills();

    private void UpdateSettingsActivePills()
    {
        if (!_isLoaded) return;

        void StylePill(Button? btn, bool active)
        {
            if (btn is null) return;
            btn.Background = ThemeManager.GetBrush(active ? "AccentSoftBrush" : "SurfaceSubtleBrush");
            btn.Foreground = (Brush)FindResource(active ? "AccentBrush" : "TextPrimaryBrush");
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        StylePill(ThemeAutoBtn, _settings.ThemeMode == "Auto");
        StylePill(ThemeDarkBtn, _settings.ThemeMode == "Dark");
        StylePill(ThemeLightBtn, _settings.ThemeMode == "Light");

        StylePill(DockNoneBtn, _settings.DockSide == "None");
        StylePill(DockLeftBtn, _settings.DockSide == "Left");
        StylePill(DockRightBtn, _settings.DockSide == "Right");

        bool fullHide = IsCompletelyHiddenStyle;
        StylePill(StyleHiddenBtn, fullHide);
        StylePill(StyleHairlineBtn, !fullHide);
    }

    private void UpdateCollapsedHairlineVisual()
    {
        var brush = _isUpdating
            ? (Brush)FindResource("AccentBrush")
            : _pendingWork.UnsyncedSessionCount > 0
                ? (Brush)FindResource("StatusWarnBrush")
                : (Brush)FindResource("AccentBrush");
        HairlineGlowBar.Background = brush;
        if (_hairlineBarVisual is not null)
            _hairlineBarVisual.Background = brush;
    }
}
