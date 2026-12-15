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

public partial class MainWindow : Window
{
    private static readonly string DataDir = IOPath.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WhatHaveIDone");
    private static readonly string MemoryPath = IOPath.Combine(DataDir, "memory.json");
    private static readonly string SettingsPath = IOPath.Combine(DataDir, "settings.json");

    private const double HairlineVisibleDip = 4.0;
    private const double SnapEdgeThresholdDip = 30.0;
    private const double SlideDurationMs = 190.0;

    private readonly DispatcherTimer _scanTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly DispatcherTimer _evolveTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly DispatcherTimer _themeTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _dockHoverTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private readonly DispatcherTimer _slideAnimTimer = new() { Interval = TimeSpan.FromMilliseconds(12) };
    private readonly DispatcherTimer _fsDebounceTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };

    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly TranslateTransform _shellSlideTransform = new(0, 0);
    private TrayService? _tray;
    private AppSettings _settings = new();
    private MemoryDocument _memory = new();
    private MindMapStore _mindMaps = new();
    private List<SessionRecord> _sessions = new();
    private List<AgentConnectionStatus> _agentStatuses = new();
    private PendingWorkSummary _pendingWork = new(Array.Empty<PendingSessionWork>(), 0, 0, 0, 0, false);
    private readonly HashSet<string> _foldedTopicIds = new(StringComparer.OrdinalIgnoreCase);

    private string _topicCategoryFilter = "全部";
    private string _sessionFilter = "全部";
    private string? _topicSessionFilterId;
    private string _sessionSearch = "";
    private string _timelineScope = "今日";
    private string _mindMapIdeaDraft = "";
    private string? _mindMapFocusEditNodeId;
    private bool _isGeneratingMindMap;

    private DateTime _lastSessionChangeTime = DateTime.MinValue;
    private DateTime _lastAutoAttempt = DateTime.MinValue;
    private bool _isScanning;
    private bool _isUpdating;
    private bool _isExiting;
    private bool _isLoaded;
    private bool _suppressEvents;
    private bool _bootstrapAttempted;
    private bool _isModalDialogOpen;

    // Choreographed Milestone Evolution Animation State
    private sealed record TopicSnapshot(string TopicId, string Title, List<string> DoneItems, List<string> NextGoals);
    private enum DoneAnimKind { Static, PromotedFromGoal, ReplacedOutdated, FreshAppear, ManualCheckedArrive }
    private sealed record DoneSlotAnim(DoneAnimKind Kind, string? SourceOldText);

    private sealed class TopicCardAnimPlan
    {
        public bool IsBrandNewTopic { get; init; }
        public Dictionary<int, DoneSlotAnim> DoneSlots { get; } = new();
        public HashSet<int> FreshGoalIndices { get; } = new();
        public HashSet<int> ReopenedGoalIndices { get; } = new();
    }

    private Dictionary<string, TopicCardAnimPlan>? _pendingTopicAnimations;
    private DateTime _pendingAnimCreatedAt = DateTime.MinValue;

    // Pure Physical-Pixel Multi-Monitor Dock + Drag + Slide State
    private double _expandedWidthDip = 468.0;
    private double _expandedHeightDip = 784.0;
    private bool _isDockCollapsed;
    private bool _isDraggingHeader;
    private bool _isDraggingCollapsedHandle;
    private bool _collapsedDragMoved;
    private IntPoint _dragStartCursorPx;
    private IntRect _dragStartRectPx;
    private string _dragCandidateDock = "None";
    private string? _dragCandidateMonitorDevice;

    private DateTime? _mouseOutsideSince;
    private DateTime? _mouseHoverEdgeSince;

    // Slide animation fields (supports both Outer-Edge physical X slide and Shared-Seam inner TranslateX slide!)
    private bool _slideUsesInnerTransform;
    private int _slideFixedTopPx;
    private int _slideFromXPx;
    private int _slideToXPx;
    private double _slideFromInnerDip;
    private double _slideToInnerDip;
    private double _slideFromOpacity = 1.0;
    private double _slideToOpacity = 1.0;
    private DateTime _slideStartTime;
    private Action? _onSlideCompleted;

    public MainWindow()
    {
        _suppressEvents = true;
        MigrateLegacyDataDirIfNeeded();
        LoadSettings();
        LoadMemory();
        _mindMaps = MindMapEngine.Load(DataDir);
        InitializeComponent();

        RootShell.RenderTransform = _shellSlideTransform;
        _expandedWidthDip = (_settings.ExpandedWidth ?? _settings.WindowWidth) is >= 386 and <= 880
            ? (_settings.ExpandedWidth ?? _settings.WindowWidth)!.Value
            : 468.0;
        _expandedHeightDip = _settings.WindowHeight is >= 480 and <= 1320
            ? _settings.WindowHeight.Value
            : 784.0;
        Width = _expandedWidthDip;
        Height = _expandedHeightDip;
        Topmost = _settings.AlwaysOnTop;

        OpacitySlider.Value = Math.Clamp(_settings.GlassOpacity, 0.10, 1.00);
        OpacityValueText.Text = $"{Math.Round(_settings.GlassOpacity * 100):0}%";
        AutoHideDockCheck.IsChecked = _settings.AutoHideWhenDocked;
        AutoEvolveCheck.IsChecked = _settings.AutoEvolve;
        ConfirmPreviewCheck.IsChecked = _settings.ConfirmBeforeManualSync;
        RunAtStartupCheck.IsChecked = WindowBackdropHelper.IsRunAtStartupEnabled();
        _suppressEvents = false;

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        SizeChanged += MainWindow_SizeChanged;
        Closing += MainWindow_Closing;
        SystemEvents.DisplaySettingsChanged += SystemEvents_DisplaySettingsChanged;

        _scanTimer.Tick += (_, _) => BeginScan();
        _evolveTimer.Tick += async (_, _) => await TryAutoEvolveAsync();
        _themeTimer.Tick += (_, _) => { if (_settings.ThemeMode == "Auto" && !_isDockCollapsed) ApplyAdaptiveTheme(false); };
        _dockHoverTimer.Tick += DockHoverTimer_Tick;
        _slideAnimTimer.Tick += SlideAnimTimer_Tick;
        _fsDebounceTimer.Tick += (_, _) =>
        {
            _fsDebounceTimer.Stop();
            BeginScan();
        };
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var hwndSource = PresentationSource.FromVisual(this) as HwndSource;
        hwndSource?.AddHook(WndProc);
        WindowBackdropHelper.RegisterGlobalToggleHotkey(this);

        RestorePhysicalWindowPlacement();
        ApplyAdaptiveTheme(force: true);

        if (_settings.DockSide is "Left" or "Right")
        {
            SnapToEdge(_settings.DockSide, _settings.DockedMonitorDevice, collapseImmediately: false, animate: false);
        }
        UpdateTaskbarVisibility();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WindowBackdropHelper.WM_HOTKEY && wParam.ToInt32() == WindowBackdropHelper.HOTKEY_ID_TOGGLE)
        {
            handled = true;
            ToggleViaGlobalHotkey();
        }
        return IntPtr.Zero;
    }

    private void ToggleViaGlobalHotkey()
    {
        if (!IsVisible)
        {
            RestoreAndActivate();
            return;
        }
        if (_settings.DockSide is "Left" or "Right")
        {
            if (_isDockCollapsed)
            {
                ExpandDockedSidebar(animate: true);
                Activate();
            }
            else if (IsActive)
            {
                CollapseDockedSidebar(animate: true);
            }
            else
            {
                Activate();
            }
        }
        else
        {
            if (IsActive) HideToSystemTray();
            else RestoreAndActivate();
        }
    }

    private void SystemEvents_DisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isLoaded || _isExiting) return;
            // Re-validate monitor placement on monitor hot-plug / unplug / DPI change so window never strands off-screen!
            if (_settings.DockSide is "Left" or "Right")
            {
                var mon = WindowBackdropHelper.GetMonitorForWindowPhysical(this, _settings.DockedMonitorDevice);
                _settings.DockedMonitorDevice = mon.DeviceName;
                SnapToEdge(_settings.DockSide, mon.DeviceName, collapseImmediately: _isDockCollapsed, animate: false);
            }
            else
            {
                EnsureWindowInsideAnyMonitorPhysical();
            }
        });
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        UpdatePinButtonVisual();
        UpdateDockVisuals();
        UpdateCollapsedStyleButtons();
        UpdateApiStatusVisual();
        UpdateTaskbarVisibility();

        _tray = new TrayService(
            onShow: () => Dispatcher.BeginInvoke(RestoreAndActivate),
            onToggleDock: () => Dispatcher.BeginInvoke(ToggleSidebarDockMode),
            onOpenMindMap: () => Dispatcher.BeginInvoke(() =>
            {
                RestoreAndActivate();
                TabMindMap.IsChecked = true;
            }),
            onUpdate: () => Dispatcher.BeginInvoke(async () =>
            {
                RestoreAndActivate();
                await RunUnifiedSyncAsync(automatic: false);
            }),
            onExit: () => Dispatcher.BeginInvoke(ExitApplication));

        RenderCurrentTab(animateFade: false);
        UpdateFooterBadges();
        UpdateCollapsedHairlineVisual();

        SetupSessionDirectoryWatchers();
        _scanTimer.Start();
        _evolveTimer.Start();
        _themeTimer.Start();
        _dockHoverTimer.Start();
        BeginScan();
    }

    private void SetupSessionDirectoryWatchers()
    {
        DisposeWatchers();
        foreach (var dir in SessionReader.GetWatchableDirectories())
        {
            try
            {
                var watcher = new FileSystemWatcher(dir)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                    EnableRaisingEvents = true
                };
                FileSystemEventHandler onFsChange = (_, args) =>
                {
                    if (args.Name is null) return;
                    if (!args.Name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)
                        && !args.Name.EndsWith("ssh.config", StringComparison.OrdinalIgnoreCase)
                        && !args.Name.EndsWith("cage-running.json", StringComparison.OrdinalIgnoreCase))
                        return;

                    Dispatcher.BeginInvoke(() =>
                    {
                        _lastSessionChangeTime = DateTime.Now;
                        _fsDebounceTimer.Stop();
                        _fsDebounceTimer.Start();
                    });
                };
                watcher.Changed += onFsChange;
                watcher.Created += onFsChange;
                _watchers.Add(watcher);
            }
            catch { }
        }
    }

    private void DisposeWatchers()
    {
        foreach (var w in _watchers)
        {
            try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
        }
        _watchers.Clear();
    }

    private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isLoaded || _isDockCollapsed || _slideAnimTimer.IsEnabled) return;
        if (ActualWidth >= 386)
            _expandedWidthDip = ActualWidth;
        if (ActualHeight >= 480)
            _expandedHeightDip = ActualHeight;
        if (TabMindMap.IsChecked == true && Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 24)
            RenderCurrentTab(animateFade: false);
    }

    public void RestoreAndActivate()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: false);
        _shellSlideTransform.X = 0;

        if (_isDockCollapsed)
            ExpandDockedSidebar(animate: true);
        else
        {
            RootShell.Opacity = 1.0;
            RootShell.IsHitTestVisible = true;
            EnsureWindowInsideAnyMonitorPhysical();
        }
        UpdateTaskbarVisibility();
        Activate();
        Topmost = true;
        Topmost = _settings.AlwaysOnTop;
        ApplyAdaptiveTheme(force: true);
    }

    private void HideToSystemTray()
    {
        WindowBackdropHelper.SetTaskbarPresence(this, false);
        Hide();
    }

    private void UpdateTaskbarVisibility()
    {
        bool dockedAutoHide = (_settings.DockSide is "Left" or "Right") && _settings.AutoHideWhenDocked;
        bool showInBottomTaskbar = !_isDockCollapsed && !dockedAutoHide && IsVisible;
        WindowBackdropHelper.SetTaskbarPresence(this, showInBottomTaskbar);
    }

    private void ExitApplication()
    {
        _isExiting = true;
        SystemEvents.DisplaySettingsChanged -= SystemEvents_DisplaySettingsChanged;
        WindowBackdropHelper.UnregisterGlobalToggleHotkey(this);
        WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: false);
        SaveWindowGeometry();
        SaveSettings();
        SaveMemory();
        MindMapEngine.Save(DataDir, _mindMaps);
        DisposeWatchers();
        _scanTimer.Stop();
        _evolveTimer.Stop();
        _themeTimer.Stop();
        _dockHoverTimer.Stop();
        _slideAnimTimer.Stop();
        _fsDebounceTimer.Stop();
        _tray?.Dispose();
        _tray = null;
        Close();
        Application.Current.Shutdown();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveWindowGeometry();
        SaveSettings();
        SaveMemory();
        MindMapEngine.Save(DataDir, _mindMaps);
        if (!_isExiting)
        {
            e.Cancel = true;
            HideToSystemTray();
        }
    }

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
        WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: false);
        _shellSlideTransform.X = 0;
        RootShell.Opacity = 1.0;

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
        _slideAnimTimer.Stop();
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
        if (_settings.DockSide is not ("Left" or "Right")) return;
        if (!_isDockCollapsed && !_slideAnimTimer.IsEnabled) return;

        _slideAnimTimer.Stop();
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
        RestoreExpandedShellVisuals();
        UpdateTaskbarVisibility();

        void OnExpanded()
        {
            _shellSlideTransform.X = 0;
            RootShell.Opacity = 1.0;
            if (_settings.ThemeMode == "Auto") ApplyAdaptiveTheme(false);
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
            double startOp = IsCompletelyHiddenStyle ? 0.15 : 1.0;
            RootShell.Opacity = startOp;
            WindowBackdropHelper.SetWindowBoundsPhysical(this, startXPx, topPx, wPx, hPx);
            WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: false);
            StartPhysicalSlide(startXPx, expandedXPx, topPx, startOp, 1.0, OnExpanded);
        }
    }

    private void CollapseDockedSidebar(bool animate = true)
    {
        if (_settings.DockSide is not ("Left" or "Right")) return;
        if (_isDockCollapsed && !_slideAnimTimer.IsEnabled) return;

        _slideAnimTimer.Stop();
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
            _shellSlideTransform.X = 0;
            ExpandedMainGrid.Visibility = Visibility.Collapsed;
            MainWindowChrome.ResizeBorderThickness = new Thickness(0);

            if (fullHide)
            {
                CollapsedHairlineStrip.Visibility = Visibility.Collapsed;
                RootShell.Opacity = 0.0;
                RootShell.IsHitTestVisible = false;
                // Park strictly inside owning monitor AND cloak HWND in DWM so ZERO ghost Acrylic ever appears on Monitor 2!
                int parkInsideX = _settings.DockSide == "Right" ? wa.Right - wPx : wa.Left;
                WindowBackdropHelper.MoveWindowPhysical(this, parkInsideX, topPx);
                WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: true);
            }
            else
            {
                WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: false);
                RootShell.Opacity = 1.0;
                RootShell.IsHitTestVisible = true;
                CollapsedHairlineStrip.HorizontalAlignment = HorizontalAlignment.Stretch;
                CollapsedHairlineStrip.Visibility = Visibility.Visible;
                MinWidth = HairlineVisibleDip;
                int stripX = _settings.DockSide == "Right" ? wa.Right - hairlinePx : wa.Left;
                WindowBackdropHelper.SetWindowBoundsPhysical(this, stripX, topPx, hairlinePx, hPx);
            }
        }

        if (!animate)
        {
            FinalizeCollapsed();
            return;
        }

        if (sharedEdge)
        {
            // Animate strictly inside owning monitor bounds so not 1 pixel crosses onto adjacent monitor!
            double endShiftDip = _settings.DockSide == "Right" ? _expandedWidthDip * 0.94 : -_expandedWidthDip * 0.94;
            StartInnerTransformSlide(0.0, endShiftDip, RootShell.Opacity, 0.0, FinalizeCollapsed);
        }
        else
        {
            int endXPx = _settings.DockSide == "Right" ? wa.Right - hairlinePx : wa.Left - wPx + hairlinePx;
            double endOp = fullHide ? 0.0 : 1.0;
            StartPhysicalSlide(curRect.Left, endXPx, topPx, RootShell.Opacity, endOp, FinalizeCollapsed);
        }
    }

    private void RestoreExpandedShellVisuals()
    {
        MinWidth = 386;
        if (Math.Abs(Width - _expandedWidthDip) > 2) Width = _expandedWidthDip;
        if (Math.Abs(Height - _expandedHeightDip) > 2) Height = _expandedHeightDip;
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

    private void UpdateDockVisuals()
    {
        bool docked = _settings.DockSide is "Left" or "Right";

        RootShell.CornerRadius = _settings.DockSide switch
        {
            "Right" => new CornerRadius(14, 0, 0, 14),
            "Left" => new CornerRadius(0, 14, 14, 0),
            _ => new CornerRadius(14)
        };

        DockStateBadge.Visibility = docked ? Visibility.Visible : Visibility.Collapsed;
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

        AutoHideLockButton.Visibility = docked ? Visibility.Visible : Visibility.Collapsed;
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
            btn.Background = (Brush)FindResource(active ? "AccentSoftBrush" : "SurfaceSubtleBrush");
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
        HairlineGlowBar.Background = _isUpdating
            ? (Brush)FindResource("AccentBrush")
            : _pendingWork.UnsyncedSessionCount > 0
                ? (Brush)FindResource("StatusWarnBrush")
                : (Brush)FindResource("AccentBrush");
    }

    // ==================== THEME & ACRYLIC GLASS ====================

    private void ApplyAdaptiveTheme(bool force)
    {
        double lum = WindowBackdropHelper.SampleAmbientLuminance(this);
        bool useDark = _settings.ThemeMode switch
        {
            "Dark" => true,
            "Light" => false,
            _ => DecideAutoDark(lum)
        };
        bool ultraDark = useDark && lum >= 0 && lum < 0.08;

        if (!force && useDark == ThemeManager.IsDark && ultraDark == ThemeManager.IsUltraDark)
        {
            UpdateThemeModeBadge();
            UpdateSettingsActivePills();
            return;
        }

        ThemeManager.Apply(Application.Current.Resources, useDark, _settings.GlassOpacity, ultraDark);
        WindowBackdropHelper.ApplyAcrylicBackdrop(this, useDark);
        UpdateThemeModeBadge();
        UpdateDockVisuals();
        UpdateSettingsActivePills();
        if (_isLoaded)
        {
            UpdateAgentChips();
            RenderCurrentTab(animateFade: false);
        }
    }

    private static bool DecideAutoDark(double lum)
    {
        if (lum < 0.42) return true;
        if (lum > 0.58) return false;
        return ThemeManager.IsDark;
    }

    private void UpdateThemeModeBadge()
    {
        ThemeModeBadge.Text = _settings.ThemeMode switch
        {
            "Dark" => "深色玻璃",
            "Light" => "浅色玻璃",
            _ => ThemeManager.IsDark
                ? (ThemeManager.IsUltraDark ? "纯黑高对比" : "自动深玻")
                : "自动浅玻"
        };
    }

    // ==================== CONTINUOUS REAL-TIME AUTO-SYNC & UNIFIED CONSOLIDATION ====================

    private string[] EnabledSources()
    {
        var list = new List<string>();
        if (_settings.EnableClaude) list.Add("Claude Code");
        if (_settings.EnableCodex) list.Add("Codex");
        if (_settings.EnableAntigravity) list.Add("Antigravity");
        return list.ToArray();
    }

    private void BeginScan()
    {
        if (_isScanning || _isExiting) return;
        _isScanning = true;
        var enabled = EnabledSources();

        _ = Task.Run(() => SessionReader.Scan(enabled)).ContinueWith(task =>
        {
            Dispatcher.BeginInvoke(async () =>
            {
                _isScanning = false;
                if (task.IsFaulted)
                {
                    FooterStatusText.Text = "扫描会话时遇到暂态占用，稍后自动重试";
                    return;
                }

                var result = task.Result;
                _sessions = result.Sessions.ToList();
                _agentStatuses = result.AgentStatuses.ToList();

                if (result.Changes.Count > 0)
                    _lastSessionChangeTime = DateTime.Now;

                _pendingWork = MemoryEngine.AnalyzePendingWork(_sessions, _memory);
                UpdateAgentChips();
                UpdateFooterBadges();
                UpdateCollapsedHairlineVisual();

                if (!_isUpdating)
                {
                    FooterStatusText.Text = _memory.Topics.Count > 0
                        ? $"自动追踪 {_memory.Topics.Count} 个核心话题 · {DateTime.Now:HH:mm}"
                        : $"已连接 {_agentStatuses.Count(a => a.IsDetected)}/3 Agent · {_sessions.Count} 个会话";
                }

                if (TabSessions.IsChecked == true || _memory.Topics.Count == 0)
                    RenderCurrentTab(animateFade: false);

                if (!_bootstrapAttempted && _settings.AutoEvolve && GeminiClient.HasApiKeyConfigured() && _sessions.Count > 0)
                {
                    _bootstrapAttempted = true;
                    if (_memory.Topics.Count == 0 || _pendingWork.ActivityScore >= 1.4)
                    {
                        await RunUnifiedSyncAsync(automatic: true);
                        return;
                    }
                }

                await TryAutoEvolveAsync();
            });
        }, TaskScheduler.Default);
    }

    private async Task TryAutoEvolveAsync()
    {
        if (!_settings.AutoEvolve || _isUpdating || _isExiting) return;
        if (!GeminiClient.HasApiKeyConfigured()) return;
        if (CallsToday() >= _settings.DailyCallLimit) return;

        _pendingWork = MemoryEngine.AnalyzePendingWork(_sessions, _memory);
        UpdateFooterBadges();
        UpdateCollapsedHairlineVisual();
        if (_pendingWork.Items.Count == 0) return;

        var now = DateTime.Now;
        double secsSinceLastCall = (now - _lastAutoAttempt).TotalSeconds;
        double secsSinceLastWrite = _lastSessionChangeTime == DateTime.MinValue
            ? 999
            : (now - _lastSessionChangeTime).TotalSeconds;

        if (_memory.Topics.Count == 0)
        {
            if (secsSinceLastCall >= 45)
                await RunUnifiedSyncAsync(automatic: true);
            return;
        }

        bool turnSettled = secsSinceLastWrite >= 25 && secsSinceLastCall >= 120 && _pendingWork.ActivityScore >= 1.5;
        bool liveStreamingCheckpoint = secsSinceLastCall >= 240 && _pendingWork.ActivityScore >= 3.2;
        bool historicalCatchup = secsSinceLastCall >= 40 && _pendingWork.TotalRemainingUnsyncedCount >= 3 && _memory.Topics.Count < 12;

        if (turnSettled || liveStreamingCheckpoint || historicalCatchup)
        {
            await RunUnifiedSyncAsync(automatic: true);
        }
    }

    private async Task RunUnifiedSyncAsync(bool automatic, string? scopeLabel = null, TimeSpan? scopeWindow = null)
    {
        if (_isUpdating) return;
        if (_sessions.Count == 0)
        {
            FooterStatusText.Text = "暂未发现本机会话";
            return;
        }
        if (CallsToday() >= _settings.DailyCallLimit)
        {
            FooterStatusText.Text = "今日自动同步额度已满";
            return;
        }

        bool isBroadRescan = false;
        var work = MemoryEngine.AnalyzePendingWork(_sessions, _memory, scopeWindow, forceReanalyze: false);

        if (work.Items.Count == 0)
        {
            if (automatic) return;

            isBroadRescan = scopeWindow is null;
            work = MemoryEngine.AnalyzePendingWork(_sessions, _memory, scopeWindow, forceReanalyze: true);
            if (work.Items.Count == 0)
            {
                FooterStatusText.Text = "当前话题已是最新精简状态";
                return;
            }
        }

        var modeLabel = scopeLabel ?? (work.IsInitialBootstrap
            ? "首次建立主线记忆"
            : isBroadRescan
                ? "60天广度同步与合并"
                : automatic
                    ? "实时自动同步与合并"
                    : "增量同步与合并");

        var prepared = GeminiClient.PrepareEvolution(work, _memory, modeLabel);
        if (prepared.SessionCount == 0) return;

        if (automatic && string.Equals(prepared.InputHash, _memory.LastInputHash, StringComparison.Ordinal))
            return;

        if (!automatic && _settings.ConfirmBeforeManualSync)
        {
            _isModalDialogOpen = true;
            try
            {
                var dialog = new PreviewDialog(prepared, _settings.AutoEvolve) { Owner = this };
                if (dialog.ShowDialog() != true) return;
                _settings.AutoEvolve = dialog.RememberAutoEvolve;
                AutoEvolveCheck.IsChecked = _settings.AutoEvolve;
                SaveSettings();
            }
            finally
            {
                _isModalDialogOpen = false;
            }
        }

        var beforeSnapshots = _memory.Topics
            .Select(t => new TopicSnapshot(t.TopicId, t.Title, t.DoneItems.ToList(), t.NextGoals.ToList()))
            .ToList();

        _isUpdating = true;
        _lastAutoAttempt = DateTime.Now;
        SyncButton.IsEnabled = false;
        SyncButtonLabel.Text = "同步中";
        FooterStatusText.Text = $"正在同步 {prepared.SessionCount} 个活跃会话进展…";
        UpdateCollapsedHairlineVisual();

        try
        {
            bool CanConsumeCall() => CallsToday() < _settings.DailyCallLimit;

            void RecordSuccess(int estTokens, int estSavedTokens)
            {
                _memory.ApiCallsDate = DateTime.Today.ToString("yyyy-MM-dd");
                _memory.ApiCallsToday++;
                _memory.EstimatedTokensToday += estTokens;
                _memory.EstimatedTokensSavedToday += estSavedTokens;
                SaveMemory();
                Dispatcher.BeginInvoke(UpdateFooterBadges);
            }

            var result = await GeminiClient.EvolveMemoryAsync(prepared, CancellationToken.None, CanConsumeCall, RecordSuccess);

            MemoryEngine.ApplyEvolutionPatch(_memory, result.Patch, prepared.ProcessedItems, _sessions, prepared.InputHash, result.ModelUsed);
            SaveMemory();

            _pendingWork = MemoryEngine.AnalyzePendingWork(_sessions, _memory);
            FooterStatusText.Text = $"已自动同步 · {_memory.Topics.Count} 个核心话题 · {DateTime.Now:HH:mm}";

            var animPlans = ComputeTopicAnimationPlans(beforeSnapshots, _memory.Topics);
            if (animPlans.Count > 0)
            {
                if (!_isDockCollapsed && IsVisible && TabFocus.IsChecked == true)
                {
                    _pendingTopicAnimations = null;
                    RenderTopicsViewWithAnimations(animPlans);
                }
                else
                {
                    _pendingTopicAnimations = animPlans;
                    _pendingAnimCreatedAt = DateTime.UtcNow;
                    RenderCurrentTab(animateFade: false);
                }
            }
            else
            {
                RenderCurrentTab(animateFade: true);
            }
        }
        catch (Exception ex)
        {
            var safeMsg = GeminiClient.RedactSecrets(ex.Message);
            try
            {
                Directory.CreateDirectory(DataDir);
                File.AppendAllText(IOPath.Combine(DataDir, "sync.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ({modeLabel}) {GeminiClient.RedactSecrets(ex.ToString())}\n\n");
            }
            catch { }
            FooterStatusText.Text = automatic ? $"后台同步稍后重试：{safeMsg}" : $"同步未完成：{safeMsg}";
            RenderCurrentTab(animateFade: false);
        }
        finally
        {
            _isUpdating = false;
            SyncButton.IsEnabled = true;
            UpdateFooterBadges();
            UpdateApiStatusVisual();
            UpdateCollapsedHairlineVisual();
        }
    }

    // ==================== CHOREOGRAPHED MILESTONE EVOLUTION ANIMATION ENGINE ====================

    private void TryPlayQueuedEvolutionAnimation()
    {
        if (_pendingTopicAnimations is null || _pendingTopicAnimations.Count == 0) return;
        if ((DateTime.UtcNow - _pendingAnimCreatedAt).TotalMinutes > 20)
        {
            _pendingTopicAnimations = null;
            return;
        }
        if (TabFocus.IsChecked != true) return;

        var plans = _pendingTopicAnimations;
        _pendingTopicAnimations = null;
        RenderTopicsViewWithAnimations(plans);
    }

    private void RenderTopicsViewWithAnimations(Dictionary<string, TopicCardAnimPlan> animPlans)
    {
        if (!_isLoaded) return;
        ContentHost.Children.Clear();
        RenderTopicsView(animPlans);
    }

    private static Dictionary<string, TopicCardAnimPlan> ComputeTopicAnimationPlans(
        IReadOnlyList<TopicSnapshot> beforeList,
        IReadOnlyList<TopicThread> afterList)
    {
        var plans = new Dictionary<string, TopicCardAnimPlan>(StringComparer.OrdinalIgnoreCase);
        if (beforeList.Count == 0) return plans;

        foreach (var after in afterList)
        {
            var prior = beforeList.FirstOrDefault(b => string.Equals(b.TopicId, after.TopicId, StringComparison.OrdinalIgnoreCase))
                        ?? beforeList
                            .Select(b => (Snap: b, Sim: TextSimilarity(b.Title, after.Title)))
                            .Where(x => x.Sim >= 0.48)
                            .OrderByDescending(x => x.Sim)
                            .Select(x => x.Snap)
                            .FirstOrDefault();

            if (prior is null)
            {
                var newPlan = new TopicCardAnimPlan { IsBrandNewTopic = true };
                for (int i = 0; i < after.DoneItems.Count; i++)
                    newPlan.DoneSlots[i] = new DoneSlotAnim(DoneAnimKind.FreshAppear, null);
                plans[after.TopicId] = newPlan;
                continue;
            }

            var resolvedGoals = prior.NextGoals
                .Where(og => !after.NextGoals.Any(ng => TextSimilarity(og, ng) >= 0.56))
                .ToList();

            var supersededDones = prior.DoneItems
                .Where(od => !after.DoneItems.Any(nd => TextSimilarity(od, nd) >= 0.62))
                .ToList();

            var plan = new TopicCardAnimPlan();
            bool hasChange = false;

            for (int i = 0; i < Math.Min(4, after.DoneItems.Count); i++)
            {
                var curDone = after.DoneItems[i];
                bool existedBefore = prior.DoneItems.Any(od => TextSimilarity(od, curDone) >= 0.62);
                if (existedBefore)
                {
                    plan.DoneSlots[i] = new DoneSlotAnim(DoneAnimKind.Static, null);
                    continue;
                }

                hasChange = true;

                var matchedGoal = resolvedGoals
                    .OrderByDescending(rg => TextSimilarity(rg, curDone))
                    .FirstOrDefault();

                if (matchedGoal is not null)
                {
                    resolvedGoals.Remove(matchedGoal);
                    plan.DoneSlots[i] = new DoneSlotAnim(DoneAnimKind.PromotedFromGoal, matchedGoal);
                }
                else if (supersededDones.Count > 0)
                {
                    var replaced = supersededDones
                        .OrderByDescending(sd => TextSimilarity(sd, curDone))
                        .First();
                    supersededDones.Remove(replaced);
                    plan.DoneSlots[i] = new DoneSlotAnim(DoneAnimKind.ReplacedOutdated, replaced);
                }
                else
                {
                    plan.DoneSlots[i] = new DoneSlotAnim(DoneAnimKind.FreshAppear, null);
                }
            }

            for (int g = 0; g < Math.Min(3, after.NextGoals.Count); g++)
            {
                var curGoal = after.NextGoals[g];
                if (!prior.NextGoals.Any(og => TextSimilarity(og, curGoal) >= 0.58))
                {
                    plan.FreshGoalIndices.Add(g);
                    hasChange = true;
                }
            }

            if (hasChange)
                plans[after.TopicId] = plan;
        }

        return plans;
    }

    private static double TextSimilarity(string a, string b)
    {
        static string Norm(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (var ch in s.ToLowerInvariant())
                if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            return sb.ToString();
        }

        var na = Norm(a);
        var nb = Norm(b);
        if (na.Length == 0 || nb.Length == 0) return 0;
        if (na == nb) return 1.0;
        if (na.Contains(nb, StringComparison.Ordinal) || nb.Contains(na, StringComparison.Ordinal))
            return 0.82;
        if (na.Length < 2 || nb.Length < 2) return 0;

        var setA = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < na.Length - 1; i++) setA.Add(na.Substring(i, 2));
        var setB = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < nb.Length - 1; i++) setB.Add(nb.Substring(i, 2));

        int inter = 0;
        foreach (var x in setA)
            if (setB.Contains(x)) inter++;
        int union = setA.Count + setB.Count - inter;
        return union == 0 ? 0 : (double)inter / union;
    }

    private void UpdateAgentChips()
    {
        var connected = _agentStatuses.Count(a => a.IsDetected);
        var topicNote = _memory.Topics.Count > 0 ? $" · {_memory.Topics.Count} 个核心话题" : $" · 已连 {connected}/3 Agent";
        HeaderSubtitle.Text = $"工作记忆{topicNote} · {_sessions.Count} 源会话";

        ApplyChip(_agentStatuses.FirstOrDefault(a => a.Name == "Claude Code"), ClaudeDot, ClaudeHalo, ClaudeChipText, ClaudeChip, "Claude");
        ApplyChip(_agentStatuses.FirstOrDefault(a => a.Name == "Codex"), CodexDot, CodexHalo, CodexChipText, CodexChip, "Codex");
        ApplyChip(_agentStatuses.FirstOrDefault(a => a.Name == "Antigravity"), AntigravityDot, AntigravityHalo, AntigravityChipText, AntigravityChip, "Antigravity");
    }

    private void ApplyChip(AgentConnectionStatus? st, Ellipse dot, Ellipse halo, TextBlock label, Button btn, string shortName)
    {
        if (st is null) return;
        var cageCount = shortName == "Claude" ? _sessions.Count(s => s.Source == "Claude · Cage") : 0;
        label.Text = !st.IsDetected
            ? $"{shortName} 未发现"
            : cageCount > 0
                ? $"Claude · {st.TotalSessions - cageCount}+{cageCount} Cage"
                : $"{shortName} · {st.TotalSessions}";

        var brush = !st.IsEnabled
            ? (Brush)FindResource("StatusOffBrush")
            : st.IsDetected
                ? (st.TotalSessions > 0 ? (Brush)FindResource("StatusOkBrush") : (Brush)FindResource("StatusWarnBrush"))
                : (Brush)FindResource("StatusOffBrush");
        dot.Fill = brush;
        halo.Fill = brush;
        btn.Opacity = st.IsEnabled ? 1.0 : 0.52;
        btn.ToolTip = $"{st.Name}\n{st.Detail}\n近24小时活跃：{st.Recent24hSessions}\n路径：{st.DiscoveredPath}";
    }

    // ==================== VIEW RENDERING ====================

    private void RenderCurrentTab(bool animateFade = true)
    {
        if (!_isLoaded) return;
        ContentHost.Children.Clear();

        if (TabFocus.IsChecked == true)
        {
            if (_pendingTopicAnimations is { Count: > 0 } && (DateTime.UtcNow - _pendingAnimCreatedAt).TotalMinutes <= 20)
            {
                var queued = _pendingTopicAnimations;
                _pendingTopicAnimations = null;
                RenderTopicsView(queued);
                return;
            }
            RenderTopicsView(animPlans: null);
        }
        else if (TabMindMap.IsChecked == true) RenderMindMapView();
        else if (TabTimeline.IsChecked == true) RenderTimelineView();
        else RenderSessionsView();

        if (animateFade)
        {
            var fade = new DoubleAnimation(0.6, 1.0, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            ContentHost.BeginAnimation(OpacityProperty, fade);
        }
    }

    private void RenderTopicsView(Dictionary<string, TopicCardAnimPlan>? animPlans)
    {
        if (_memory.Topics.Count == 0 && _memory.ArchivedTopics.Count == 0)
        {
            var loadingText = _isUpdating
                ? "正在自动汇总并收敛最近的跨窗口对话，提炼关键进展与下一步目标…"
                : GeminiClient.HasApiKeyConfigured()
                    ? "正在准备首次自动同步，也可点击右上角同步按钮立即生成主线记忆。"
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

        if (_memory.PriorityLinks.Count > 0 && _topicCategoryFilter != "已归档")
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
                bg = (Brush)FindResource("SurfaceSubtleBrush");
                fg = (Brush)FindResource("TextMutedBrush");
            }
            else
            {
                bg = (Brush)FindResource(active ? "AccentSoftBrush" : "SurfaceSubtleBrush");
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
            Background = (Brush)FindResource("CardBgBrush"),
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
            Background = (Brush)FindResource("SurfaceSubtleBrush"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6.5, 2.5, 6.5, 2.5),
            Cursor = Cursors.Hand,
            ToolTip = "从归档中永久删除"
        };
        delBtn.Child = new TextBlock
        {
            Text = "删除",
            FontSize = 10.2,
            Foreground = (Brush)FindResource("TextMutedBrush")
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
            Foreground = (Brush)FindResource("TextMutedBrush"),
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
                Foreground = (Brush)FindResource("TextMutedBrush"),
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
                    Foreground = (Brush)FindResource("TextMutedBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 0, 0, 2.5)
                });
            }
        }

        border.Child = outerGrid;
        return border;
    }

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
                Foreground = (Brush)FindResource("TextMutedBrush"),
                Margin = new Thickness(0, 0, 0, 4)
            };
            delBtn.Click += (_, _) =>
            {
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
            Background = (Brush)FindResource("CardBgBrush"),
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
            Text = "输入零散想法、方案构思或待理清的问题，回车生成思维导图…",
            FontSize = 11.8,
            Foreground = (Brush)FindResource("TextMutedBrush"),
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

        double canvasHeight = Math.Max(395, (ActualHeight > 0 ? ActualHeight : Height) - 245);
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
            animateEntrance: animateGraph);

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
            Background = (Brush)FindResource(active ? "AccentSoftBrush" : "SurfaceSubtleBrush"),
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
                CancellationToken.None,
                canConsumeApiCall: () => CallsToday() < _settings.DailyCallLimit,
                recordApiSuccess: tok =>
                {
                    _memory.ApiCallsDate = DateTime.Today.ToString("yyyy-MM-dd");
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
                CancellationToken.None,
                canConsumeApiCall: () => CallsToday() < _settings.DailyCallLimit,
                recordApiSuccess: tok =>
                {
                    _memory.ApiCallsDate = DateTime.Today.ToString("yyyy-MM-dd");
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

    // ==================== CARDS WITH DIRECT AGENT JUMP & EVOLUTION ANIMATIONS ====================

    private Border MakeHeroFocusCard(string title, string focusBody, IReadOnlyList<string> pills)
    {
        var border = new Border
        {
            Background = (Brush)FindResource("FocusCardBgBrush"),
            BorderBrush = (Brush)FindResource("FocusCardBorderBrush"),
            BorderThickness = new Thickness(1.1),
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 10)
        };

        var stack = new StackPanel();
        var headRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        headRow.Children.Add(new WpfPath
        {
            Data = (Geometry)FindResource("IconSparkleGeometry"),
            Fill = (Brush)FindResource("AccentBrush"),
            Width = 12,
            Height = 12,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        });
        headRow.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = (FontFamily)FindResource("DisplayFont"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("AccentBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(headRow);

        stack.Children.Add(new TextBlock
        {
            Text = focusBody,
            FontSize = 13.3,
            LineHeight = 21.5,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap
        });

        if (pills.Count > 0)
        {
            var pillRow = new WrapPanel { Margin = new Thickness(0, 9, 0, 0) };
            foreach (var p in pills)
            {
                var tag = new Border
                {
                    Background = (Brush)FindResource("SurfaceSubtleBrush"),
                    CornerRadius = new CornerRadius(5.5),
                    Padding = new Thickness(6.5, 2, 6.5, 2),
                    Margin = new Thickness(0, 0, 5, 3)
                };
                tag.Child = new TextBlock
                {
                    Text = p,
                    FontSize = 10.2,
                    Foreground = (Brush)FindResource("TextSecondaryBrush")
                };
                pillRow.Children.Add(tag);
            }
            stack.Children.Add(pillRow);
        }

        border.Child = stack;
        return border;
    }

    private Border MakePriorityStepsCard(PriorityStepLink? arrivedTodoLink = null, PriorityStepLink? arrivedDoneLink = null)
    {
        var border = new Border
        {
            Tag = "__priority_card__",
            Background = (Brush)FindResource("CardBgBrush"),
            BorderBrush = (Brush)FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12.5),
            Padding = new Thickness(13, 11, 13, 10),
            Margin = new Thickness(0, 0, 0, 10)
        };
        AttachHoverGlow(border, isProminent: false);

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "优先下一步",
            FontFamily = (FontFamily)FindResource("DisplayFont"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("AccentBrush"),
            Margin = new Thickness(0, 0, 0, 6)
        });

        var pendingLinks = _memory.PriorityLinks.Where(l => !l.IsCompleted).ToList();
        var doneLinks = _memory.PriorityLinks.Where(l => l.IsCompleted).Take(5).ToList();

        foreach (var link in pendingLinks)
        {
            var captured = link;
            var linkedTopic = _memory.Topics.FirstOrDefault(t => string.Equals(t.TopicId, captured.TopicId, StringComparison.OrdinalIgnoreCase));
            var tip = linkedTopic is not null
                ? $"联动话题：{linkedTopic.Title} · 勾选后卡片将同步完成"
                : "点击勾选标记已完成";
            var row = MakeInteractiveCheckRow(
                text: captured.Text,
                isChecked: false,
                strikeWhenChecked: true,
                tooltip: tip,
                onToggleAsync: () => CompletePriorityStepInPlace(border, captured));

            if (ReferenceEquals(arrivedTodoLink, captured))
                AttachArrivalGlide(row, fromY: 22, emeraldGlow: false);

            stack.Children.Add(row);
        }

        if (doneLinks.Count > 0)
        {
            if (pendingLinks.Count > 0)
            {
                stack.Children.Add(new Border
                {
                    Height = 1,
                    Background = (Brush)FindResource("DividerBrush"),
                    Margin = new Thickness(0, 5, 0, 6)
                });
            }

            foreach (var link in doneLinks)
            {
                var captured = link;
                var linkedTopic = _memory.Topics.FirstOrDefault(t => string.Equals(t.TopicId, captured.TopicId, StringComparison.OrdinalIgnoreCase));
                var tip = linkedTopic is not null
                    ? $"联动话题：{linkedTopic.Title} · 取消勾选将同步退回待办"
                    : "点击取消勾选，退回待办";
                var row = MakeInteractiveCheckRow(
                    text: captured.Text,
                    isChecked: true,
                    strikeWhenChecked: true,
                    tooltip: tip,
                    onToggleAsync: () => ReopenPriorityStepInPlace(border, captured));

                if (ReferenceEquals(arrivedDoneLink, captured))
                    AttachArrivalGlide(row, fromY: -20, emeraldGlow: true);

                stack.Children.Add(row);
            }
        }

        border.Child = stack;
        return border;
    }

    private void CompletePriorityStepInPlace(Border oldCard, PriorityStepLink link)
    {
        var affectedTopic = MemoryEngine.CompletePriorityLink(_memory, link);
        _memory.PriorityNextSteps = _memory.PriorityLinks.Where(p => !p.IsCompleted).Select(p => p.Text).ToList();
        SaveMemory();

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

    private void ReopenPriorityStepInPlace(Border oldCard, PriorityStepLink link)
    {
        var affectedTopic = MemoryEngine.ReopenPriorityLink(_memory, link);
        _memory.PriorityNextSteps = _memory.PriorityLinks.Where(p => !p.IsCompleted).Select(p => p.Text).ToList();
        SaveMemory();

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

    private void CompleteTopicGoalInPlace(Border oldTopicCard, TopicThread topic, string goalText)
    {
        bool touchedPriority = MemoryEngine.CompleteTopicGoal(_memory, topic, goalText);
        _memory.PriorityNextSteps = _memory.PriorityLinks.Where(p => !p.IsCompleted).Select(p => p.Text).ToList();
        SaveMemory();

        if (touchedPriority)
        {
            var matchedLink = _memory.PriorityLinks.FirstOrDefault(l =>
                string.Equals(l.TopicId, topic.TopicId, StringComparison.OrdinalIgnoreCase)
                && (MemoryEngine.IsSameStepText(l.BoundGoalText, goalText) || MemoryEngine.IsSameStepText(l.Text, goalText)));
            RefreshPriorityCardInPlaceIfVisible(arrivedDoneLink: matchedLink);
            FooterStatusText.Text = "已完成并同步更新优先下一步";
        }
        else
        {
            FooterStatusText.Text = "已完成并移至上方已完成区";
        }

        var plan = new TopicCardAnimPlan();
        plan.DoneSlots[0] = new DoneSlotAnim(DoneAnimKind.ManualCheckedArrive, null);
        ReplaceCardInContentHost(oldTopicCard, MakeTopicThreadCard(topic, plan));
    }

    private void ReopenTopicDoneInPlace(Border oldTopicCard, TopicThread topic, string doneText)
    {
        bool touchedPriority = MemoryEngine.ReopenTopicDoneItem(_memory, topic, doneText);
        _memory.PriorityNextSteps = _memory.PriorityLinks.Where(p => !p.IsCompleted).Select(p => p.Text).ToList();
        SaveMemory();

        if (touchedPriority)
        {
            var matchedLink = _memory.PriorityLinks.FirstOrDefault(l =>
                string.Equals(l.TopicId, topic.TopicId, StringComparison.OrdinalIgnoreCase)
                && (MemoryEngine.IsSameStepText(l.BoundGoalText, doneText) || MemoryEngine.IsSameStepText(l.Text, doneText)));
            RefreshPriorityCardInPlaceIfVisible(arrivedTodoLink: matchedLink);
            FooterStatusText.Text = "已退回待办并同步更新优先下一步";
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
                if (_memory.PriorityLinks.Count > 0)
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

        var groups = liveSessions
            .GroupBy(s => !SessionReader.IsNoisyFolderName(s.ProjectName) && s.ProjectName != "Antigravity" && s.ProjectName != "Codex"
                ? s.ProjectName
                : s.Source)
            .OrderByDescending(g => g.Max(x => x.LastActivity))
            .Take(5)
            .ToList();

        ContentHost.Children.Add(MakeSectionLabel($"最近活跃归类 · {groups.Count}"));
        foreach (var g in groups)
        {
            var latest = g.OrderByDescending(x => x.LastActivity).First();
            var pseudo = new TopicThread
            {
                TopicId = "local-" + g.Key,
                Title = $"{g.Key} 相关工作",
                ContextSummary = $"检测到 {g.Count()} 个关联会话，首次同步后自动提炼主线总结。",
                Status = "待同步",
                DoneItems = g.OrderByDescending(x => x.LastActivity).Take(3).Select(x => x.Title).ToList(),
                Sources = g.Select(x => x.Source).Distinct().ToList(),
                SessionIds = g.Select(x => x.Id).ToList(),
                SessionCount = g.Count(),
                LastActivity = latest.LastActivity
            };
            ContentHost.Children.Add(MakeTopicThreadCard(pseudo, animPlan: null));
        }
    }

    private Border MakeTopicThreadCard(TopicThread topic, TopicCardAnimPlan? animPlan)
    {
        var isActive = topic.Status is "活跃中" or "进行中";
        var isFolded = _foldedTopicIds.Contains(topic.TopicId);

        var border = new Border
        {
            Tag = "topic:" + topic.TopicId,
            Background = (Brush)FindResource("CardBgBrush"),
            BorderBrush = (Brush)FindResource(animPlan is not null ? "FocusCardBorderBrush" : (isActive ? "CardBorderBrush" : "DividerBrush")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(13),
            Padding = new Thickness(13, 11.5, 13, 12),
            Margin = new Thickness(0, 0, 0, 10)
        };
        AttachHoverGlow(border, isProminent: false);

        if (animPlan is { IsBrandNewTopic: true })
        {
            var cardShift = new TranslateTransform(0, 12);
            border.RenderTransform = cardShift;
            border.Opacity = 0;
            border.Loaded += (_, _) =>
            {
                border.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)));
                cardShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(340))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            };
        }

        var outerGrid = new Grid();
        outerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3.5) });
        outerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var statusColorKey = topic.Status == "活跃中" ? "AccentBrush"
            : topic.Status == "进行中" ? "StatusOkBrush"
            : topic.Status == "阻塞中" ? "StatusWarnBrush"
            : "StatusOffBrush";

        var category = ResolveTopicCategory(topic);
        var (catBgKey, catBarKey, catFgKey) = GetCategoryBrushKeys(category);

        var leftBar = new Border
        {
            CornerRadius = new CornerRadius(2),
            Margin = new Thickness(0, 2, 0, 2),
            Background = (Brush)FindResource(catBarKey),
            Opacity = isActive ? 0.90 : 0.48
        };
        Grid.SetColumn(leftBar, 0);
        outerGrid.Children.Add(leftBar);

        var stack = new StackPanel { Margin = new Thickness(11, 0, 0, 0) };
        Grid.SetColumn(stack, 1);
        outerGrid.Children.Add(stack);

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
            FontSize = 14.2,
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
            Background = (Brush)FindResource("SurfaceSubtleBrush"),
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
            FontSize = 10.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("AccentBrush")
        };
        jumpPill.MouseEnter += (_, _) => jumpPill.Background = (Brush)FindResource("SurfaceHoverBrush");
        jumpPill.MouseLeave += (_, _) => jumpPill.Background = (Brush)FindResource("SurfaceSubtleBrush");
        jumpPill.MouseLeftButtonUp += (_, e) =>
        {
            FooterStatusText.Text = AgentLauncher.JumpToTopic(topic, _sessions);
            e.Handled = true;
        };
        rightMeta.Children.Add(jumpPill);

        var statusPill = new Border
        {
            Background = (Brush)FindResource(isActive ? "AccentSoftBrush" : "SurfaceSubtleBrush"),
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
            FontSize = 10.3,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource(isActive ? "AccentBrush" : "TextSecondaryBrush")
        });
        statusPill.Child = pillStack;
        rightMeta.Children.Add(statusPill);

        rightMeta.Children.Add(new TextBlock
        {
            Text = isFolded ? "▸" : "▾",
            FontSize = 12,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        });

        if (!topic.TopicId.StartsWith("local-", StringComparison.OrdinalIgnoreCase))
        {
            var archiveBtn = new Border
            {
                Background = (Brush)FindResource("SurfaceSubtleBrush"),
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
                FontSize = 10.1,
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
                archiveBtn.Background = (Brush)FindResource("SurfaceSubtleBrush");
                archiveTxt.Foreground = (Brush)FindResource("TextSecondaryBrush");
            };
            archiveBtn.MouseLeftButtonUp += async (_, e) =>
            {
                e.Handled = true;
                var tt = border.RenderTransform as TranslateTransform ?? new TranslateTransform();
                border.RenderTransform = tt;
                border.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(210)));
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, 26, TimeSpan.FromMilliseconds(210))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
                });
                await Task.Delay(215);

                MemoryEngine.ArchiveTopic(_memory, topic);
                SaveMemory();
                FooterStatusText.Text = $"已归档「{topic.Title}」，可在「已归档」中找回";
                RenderCurrentTab(animateFade: false);
            };
            rightMeta.Children.Add(archiveBtn);
        }

        Grid.SetColumn(rightMeta, 1);
        header.Children.Add(rightMeta);
        stack.Children.Add(header);

        // Row 2: Clickable Category Pill + Time + Clickable Agent Tags + Clickable Session Count
        var metaRow = new WrapPanel { Margin = new Thickness(0, 0, 0, string.IsNullOrWhiteSpace(topic.ContextSummary) && isFolded ? 0 : 8) };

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
            FontSize = 10.1,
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
        metaRow.Children.Add(catPill);

        metaRow.Children.Add(new TextBlock
        {
            Text = $"{FormatRelativeTime(topic.LastActivity)} · {topic.LastActivity.LocalDateTime:MM-dd HH:mm}",
            FontSize = 10.8,
            Foreground = (Brush)FindResource("TextMutedBrush"),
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
            metaRow.Children.Add(tag);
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
                FontSize = 10.6,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            sessLink.Child = sessTxt;
            sessLink.MouseEnter += (_, _) => sessTxt.Foreground = (Brush)FindResource("AccentBrush");
            sessLink.MouseLeave += (_, _) => sessTxt.Foreground = (Brush)FindResource("TextMutedBrush");
            sessLink.MouseLeftButtonUp += (_, e) =>
            {
                if (topic.SessionIds.Count > 0)
                {
                    _topicSessionFilterId = topic.TopicId;
                    TabSessions.IsChecked = true;
                }
                e.Handled = true;
            };
            metaRow.Children.Add(sessLink);
        }
        stack.Children.Add(metaRow);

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
                FontSize = 12.2,
                LineHeight = 19,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap
            };
            stack.Children.Add(leadBorder);
        }

        if (!isFolded)
        {
            var doneItems = topic.DoneItems.Take(5).ToList();
            if (doneItems.Count > 0)
            {
                var doneBox = new Border
                {
                    Background = (Brush)FindResource("DoneBoxBgBrush"),
                    BorderBrush = (Brush)FindResource("DoneBoxBorderBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9.5),
                    Padding = new Thickness(9, 8, 9, 6),
                    Margin = new Thickness(0, 0, 0, topic.NextGoals.Count > 0 ? 8 : 0)
                };
                var doneStack = new StackPanel();
                doneStack.Children.Add(new TextBlock
                {
                    Text = "已完成",
                    FontSize = 11.1,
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

            var nextGoals = topic.NextGoals.Take(4).ToList();
            if (nextGoals.Count > 0)
            {
                var goalBox = new Border
                {
                    Background = (Brush)FindResource("GoalBoxBgBrush"),
                    BorderBrush = (Brush)FindResource("GoalBoxBorderBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9.5),
                    Padding = new Thickness(9, 8, 9, 6)
                };
                var goalStack = new StackPanel();
                goalStack.Children.Add(new TextBlock
                {
                    Text = "下一步目标",
                    FontSize = 11.1,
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
                        onToggleAsync: () => CompleteTopicGoalInPlace(border, topic, capturedGoal));

                    if (animPlan is not null && animPlan.ReopenedGoalIndices.Contains(g))
                        AttachArrivalGlide(row, fromY: -26, emeraldGlow: false);
                    else if (animPlan is not null && animPlan.FreshGoalIndices.Contains(g))
                        AttachFreshSlideIn(row, delayMs: 260 + g * 80);

                    goalStack.Children.Add(row);
                }

                goalBox.Child = goalStack;
                stack.Children.Add(goalBox);
            }
        }

        border.Child = outerGrid;
        return border;
    }

    private UIElement BuildAnimatedDoneRow(string finalDoneText, DoneSlotAnim? anim, int staggerIndex, Action onUncheckToTodo)
    {
        Border MakeInteractiveDone() => MakeInteractiveCheckRow(
            text: finalDoneText,
            isChecked: true,
            strikeWhenChecked: false,
            tooltip: "点击取消勾选，退回下一步目标",
            onToggleAsync: onUncheckToTodo);

        if (anim is null || anim.Kind == DoneAnimKind.Static)
            return MakeInteractiveDone();

        if (anim.Kind == DoneAnimKind.ManualCheckedArrive)
        {
            var arrived = MakeInteractiveDone();
            AttachArrivalGlide(arrived, fromY: 28, emeraldGlow: true);
            return arrived;
        }

        if (anim.Kind == DoneAnimKind.PromotedFromGoal)
        {
            var container = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(0, 74, 222, 128))
            };

            var interactiveRow = MakeInteractiveDone();
            var slideTransform = new TranslateTransform(0, 68);
            container.RenderTransform = slideTransform;
            container.Child = interactiveRow;

            container.Loaded += async (_, _) =>
            {
                int baseDelay = staggerIndex * 110;
                if (baseDelay > 0) await Task.Delay(baseDelay);

                var glideUp = new DoubleAnimation(68, 0, TimeSpan.FromMilliseconds(540))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
                };
                slideTransform.BeginAnimation(TranslateTransform.YProperty, glideUp);

                await Task.Delay(240);
                var glowBrush = new SolidColorBrush(Color.FromArgb(46, 74, 222, 128));
                container.Background = glowBrush;
                glowBrush.BeginAnimation(SolidColorBrush.ColorProperty,
                    new ColorAnimation(Color.FromArgb(0, 74, 222, 128), TimeSpan.FromMilliseconds(720)));
            };

            return container;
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
                    new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(380))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
                oldRow.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(1.0, 0.42, TimeSpan.FromMilliseconds(360)));

                await Task.Delay(500);

                var fadeOut = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(260));
                fadeOut.Completed += (_, _) => oldWrapper.Visibility = Visibility.Collapsed;
                oldWrapper.BeginAnimation(OpacityProperty, fadeOut);
                oldTranslate.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(0, -8, TimeSpan.FromMilliseconds(260)));

                newRow.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(340)));
                newTranslate.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(360))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
            };

            return hostGrid;
        }

        var freshRow = MakeInteractiveDone();
        AttachFreshSlideIn(freshRow, delayMs: 120 + staggerIndex * 90);
        return freshRow;
    }

    /// <summary>
    /// Interactive squircle checkbox row supporting tactile spring-pop + strikethrough sweep + smooth vertical flight
    /// both when checking a Todo (-> Completed) and when unchecking a Completed item (-> return to Todo).
    /// </summary>
    private Border MakeInteractiveCheckRow(
        string text,
        bool isChecked,
        bool strikeWhenChecked,
        string tooltip,
        Action onToggleAsync)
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

        var collapseScale = new ScaleTransform(1.0, 1.0);
        rowShell.LayoutTransform = collapseScale;
        var flightTranslate = new TranslateTransform(0, 0);
        rowShell.RenderTransform = flightTranslate;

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
            FontSize = 10.2,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource(isChecked ? "StatusOkBrush" : "AccentBrush"),
            Opacity = isChecked ? 1.0 : 0.0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        checkBoxBorder.Child = checkGlyph;
        Grid.SetColumn(checkBoxBorder, 0);
        grid.Children.Add(checkBoxBorder);

        var textLayer = new Grid();
        var body = new TextBlock
        {
            Text = text,
            FontSize = 12.4,
            LineHeight = 19.6,
            Foreground = (Brush)FindResource(isChecked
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
            rowShell.Background = (Brush)FindResource("SurfaceSubtleBrush");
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
            rowShell.Background = Brushes.Transparent;
            checkBoxBorder.BorderBrush = (Brush)FindResource(isChecked ? "StatusOkBrush" : "GoalBoxBorderBrush");
            checkGlyph.Foreground = (Brush)FindResource(isChecked ? "StatusOkBrush" : "AccentBrush");
            checkGlyph.Opacity = isChecked ? 1.0 : 0.0;
        };

        rowShell.MouseLeftButtonUp += async (_, e) =>
        {
            if (isAnimating) return;
            isAnimating = true;
            e.Handled = true;

            if (!isChecked)
            {
                // ---- CHECKING A TODO -> COMPLETED CHOREOGRAPHY ----
                // 1. Immediate tactile emerald check spring pop + sweeping strikethrough
                checkBoxBorder.Background = (Brush)FindResource("DoneBadgeBgBrush");
                checkBoxBorder.BorderBrush = (Brush)FindResource("StatusOkBrush");
                checkGlyph.Foreground = (Brush)FindResource("StatusOkBrush");
                checkGlyph.Opacity = 1.0;

                var pop = new DoubleAnimationUsingKeyFrames();
                pop.KeyFrames.Add(new EasingDoubleKeyFrame(0.72, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(55))));
                pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.34, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(145))));
                pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(230))));
                boxScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                boxScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);

                var flashBrush = new SolidColorBrush(Color.FromArgb(42, 74, 222, 128));
                rowShell.Background = flashBrush;

                strikeScale.BeginAnimation(ScaleTransform.ScaleXProperty,
                    new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(200))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
                body.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.58, TimeSpan.FromMilliseconds(190)));

                await Task.Delay(210);

                // 2. Glide smoothly toward target section while collapsing height cleanly
                double targetOffset = strikeWhenChecked ? 22 : -30; // Downward in PriorityCard, Upward in TopicCard!
                flightTranslate.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(0, targetOffset, TimeSpan.FromMilliseconds(210))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
                    });
                rowShell.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(195)));
                collapseScale.BeginAnimation(ScaleTransform.ScaleYProperty,
                    new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(205))
                    {
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
                    });

                await Task.Delay(205);
                onToggleAsync();
            }
            else
            {
                // ---- UNCHECKING COMPLETED -> RETURN TO TODO CHOREOGRAPHY ----
                // 1. Uncheck spring morph (✓ disappears -> open cyan todo checkbox + bright primary ink)
                checkBoxBorder.Background = (Brush)FindResource("GoalBadgeBgBrush");
                checkBoxBorder.BorderBrush = (Brush)FindResource("AccentBrush");
                checkGlyph.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(120)));
                body.TextDecorations = null;
                body.Foreground = (Brush)FindResource("TextPrimaryBrush");

                var unpop = new DoubleAnimationUsingKeyFrames();
                unpop.KeyFrames.Add(new EasingDoubleKeyFrame(0.68, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(75))));
                unpop.KeyFrames.Add(new EasingDoubleKeyFrame(1.20, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(170))));
                unpop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(230))));
                boxScale.BeginAnimation(ScaleTransform.ScaleXProperty, unpop);
                boxScale.BeginAnimation(ScaleTransform.ScaleYProperty, unpop);

                rowShell.Background = new SolidColorBrush(Color.FromArgb(38, 94, 234, 212));

                await Task.Delay(175);

                // 2. Glide smoothly toward Todo section (downward in TopicCard, upward in PriorityCard) + collapse old slot
                double targetOffset = strikeWhenChecked ? -22 : 30;
                flightTranslate.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(0, targetOffset, TimeSpan.FromMilliseconds(210))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
                    });
                rowShell.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(195)));
                collapseScale.BeginAnimation(ScaleTransform.ScaleYProperty,
                    new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(205))
                    {
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
                    });

                await Task.Delay(205);
                onToggleAsync();
            }
        };

        return rowShell;
    }

    private static void AttachArrivalGlide(Border row, double fromY, bool emeraldGlow)
    {
        var tt = row.RenderTransform as TranslateTransform ?? new TranslateTransform();
        tt.Y = fromY;
        row.RenderTransform = tt;
        row.Opacity = 0.0;

        var startColor = emeraldGlow
            ? Color.FromArgb(46, 74, 222, 128)
            : Color.FromArgb(44, 94, 234, 212);
        var endColor = emeraldGlow
            ? Color.FromArgb(0, 74, 222, 128)
            : Color.FromArgb(0, 94, 234, 212);

        row.Loaded += (_, _) =>
        {
            row.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(260)));
            tt.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(fromY, 0.0, TimeSpan.FromMilliseconds(290))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });

            var shimmer = new SolidColorBrush(startColor);
            row.Background = shimmer;
            var fadeBg = new ColorAnimation(endColor, TimeSpan.FromMilliseconds(650));
            fadeBg.Completed += (_, _) => row.Background = Brushes.Transparent;
            shimmer.BeginAnimation(SolidColorBrush.ColorProperty, fadeBg);
        };
    }

    private static void AttachFreshSlideIn(UIElement element, int delayMs)
    {
        var tt = new TranslateTransform(0, 9);
        element.RenderTransform = tt;
        element.Opacity = 0.0;
        var begin = TimeSpan.FromMilliseconds(delayMs);

        if (element is FrameworkElement fe)
        {
            fe.Loaded += (_, _) =>
            {
                fe.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)) { BeginTime = begin });
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(9, 0, TimeSpan.FromMilliseconds(320))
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
            FontSize = 12.4,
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
                    : (Brush)FindResource("SurfaceSubtleBrush"),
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
                    : (Brush)FindResource("SurfaceSubtleBrush"),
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
            Background = (Brush)FindResource("CardBgBrush"),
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
            FontSize = 12,
            ToolTip = "搜索会话标题、项目或内容"
        };
        searchBox.TextChanged += (_, _) =>
        {
            _sessionSearch = searchBox.Text;
            RenderSessionListItems();
        };
        searchBorder.Child = searchBox;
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
                query = query.Where(s => idSet.Contains(s.Id));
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
            host.Children.Add(MakeGlassCard("未匹配到会话", "请确认上方对应 Agent 监听已开启。", false));
            return;
        }

        foreach (var session in items)
            host.Children.Add(MakeRawSessionCard(session));
    }

    private UIElement MakeSectionLabel(string text) =>
        new TextBlock
        {
            Text = text,
            FontSize = 11.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextMutedBrush"),
            Margin = new Thickness(3, 4, 0, 7)
        };

    private Border MakeGlassCard(string heading, string body, bool prominent, string? footerMeta = null)
    {
        var border = new Border
        {
            Background = (Brush)FindResource(prominent ? "FocusCardBgBrush" : "CardBgBrush"),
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
                FontSize = 10.6,
                Foreground = (Brush)FindResource("TextMutedBrush"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            });
        }

        border.Child = stack;
        return border;
    }

    private Border MakeRawSessionCard(SessionRecord session)
    {
        var border = new Border
        {
            Background = (Brush)FindResource("CardBgBrush"),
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
                Background = (Brush)FindResource("SurfaceSubtleBrush"),
                CornerRadius = new CornerRadius(4.5),
                Padding = new Thickness(5.5, 1, 5.5, 1),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand,
                ToolTip = $"在资源管理器中打开目录\n{session.WorkingDirectory}"
            };
            folderBtn.Child = new TextBlock
            {
                Text = "目录",
                FontSize = 9.8,
                Foreground = (Brush)FindResource("TextSecondaryBrush")
            };
            folderBtn.MouseEnter += (_, _) => folderBtn.Background = (Brush)FindResource("SurfaceHoverBrush");
            folderBtn.MouseLeave += (_, _) => folderBtn.Background = (Brush)FindResource("SurfaceSubtleBrush");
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

        rightControls.Children.Add(new TextBlock
        {
            Text = $"↗ {FormatRelativeTime(session.LastActivity)}",
            FontSize = 10.5,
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
                Background = (Brush)FindResource("SurfaceSubtleBrush"),
                CornerRadius = new CornerRadius(4.5),
                Padding = new Thickness(5.5, 1, 5.5, 1),
                Margin = new Thickness(0, 0, 5, 2)
            };
            projPill.Child = new TextBlock
            {
                Text = session.ProjectName,
                FontSize = 10.1,
                Foreground = (Brush)FindResource("TextSecondaryBrush")
            };
            leftTags.Children.Add(projPill);
        }

        if (_memory.SyncedSessions.TryGetValue(session.Id, out var cur) && !string.IsNullOrWhiteSpace(cur.AssignedTopicId))
        {
            var matchedTopic = _memory.Topics.FirstOrDefault(t => string.Equals(t.TopicId, cur.AssignedTopicId, StringComparison.OrdinalIgnoreCase));
            if (matchedTopic is not null)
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
                    FontSize = 10.2,
                    Foreground = (Brush)FindResource("AccentBrush")
                };
                leftTags.Children.Add(topicPill);
            }
        }
        top.Children.Add(leftTags);
        stack.Children.Add(top);

        stack.Children.Add(new TextBlock
        {
            Text = session.Title,
            FontSize = 12.3,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 3)
        });

        var footer = session.IsIndexOnly
            ? $"归档索引 · {session.LastActivity.LocalDateTime:yyyy-MM-dd HH:mm}"
            : $"{session.UserMessageCount} 轮交互 · {session.LastActivity.LocalDateTime:MM-dd HH:mm}";
        stack.Children.Add(new TextBlock
        {
            Text = footer,
            FontSize = 10.3,
            Foreground = (Brush)FindResource("TextMutedBrush")
        });

        border.Child = stack;
        return border;
    }

    private Border MakeAgentTag(string source, bool clickable = false)
    {
        var (bgKey, fgKey, text) = source switch
        {
            "Claude · Cage" => ("ClaudeTagBgBrush", "ClaudeTagFgBrush", "Claude · Cage"),
            "Claude Code" => ("ClaudeTagBgBrush", "ClaudeTagFgBrush", "Claude"),
            "Codex" => ("CodexTagBgBrush", "CodexTagFgBrush", "Codex"),
            _ => ("AgTagBgBrush", "AgTagFgBrush", "Antigravity")
        };
        var pill = new Border
        {
            Background = (Brush)FindResource(bgKey),
            CornerRadius = new CornerRadius(4.5),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(0, 0, 5, 2),
            Cursor = clickable ? Cursors.Hand : Cursors.Arrow
        };
        pill.Child = new TextBlock
        {
            Text = clickable ? $"{text} ↗" : text,
            FontSize = 10.2,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource(fgKey)
        };
        return pill;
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

    private void UpdateFooterBadges()
    {
        var pending = _pendingWork.UnsyncedSessionCount;
        _ = CallsToday();
        var savedPart = _memory.EstimatedTokensSavedToday > 0
            ? $"省 {FormatCompactNumber(_memory.EstimatedTokensSavedToday)} · "
            : "";
        FooterQuotaText.Text = pending > 0
            ? $"{savedPart}变更 {pending}"
            : $"{savedPart}实时同步";
        FooterQuotaText.ToolTip = $"今日发送：约 {_memory.EstimatedTokensToday:N0} tokens\n本地已省：约 {_memory.EstimatedTokensSavedToday:N0} tokens\n今日同步：{_memory.ApiCallsToday} / {_settings.DailyCallLimit}";
        if (!_isUpdating)
            SyncButtonLabel.Text = "同步";
    }

    private void UpdateApiStatusVisual()
    {
        var hasKey = GeminiClient.HasApiKeyConfigured();
        _ = CallsToday();
        ApiStatusText.Text = hasKey
            ? $"Gemini API 已就绪 · 今日已同步 {_memory.ApiCallsToday} 次 · 已省约 {_memory.EstimatedTokensSavedToday:N0} tokens"
            : "尚未检测到 GEMINI_API_KEY，请设置环境变量或配置于 D:\\量化学习\\.env";
    }

    private void UpdatePinButtonVisual()
    {
        PinButton.Opacity = _settings.AlwaysOnTop ? 1.0 : 0.45;
        PinButton.Foreground = _settings.AlwaysOnTop
            ? (Brush)FindResource("AccentBrush")
            : (Brush)FindResource("TextSecondaryBrush");
    }

    private static Button? FindAncestorButton(DependencyObject? current)
    {
        while (current is not null)
        {
            if (current is Button b) return b;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    // ==================== UI HANDLERS ====================

    private void DockToggleButton_Click(object sender, RoutedEventArgs e) => ToggleSidebarDockMode();

    private void AutoHideLockButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.AutoHideWhenDocked = !_settings.AutoHideWhenDocked;
        _suppressEvents = true;
        AutoHideDockCheck.IsChecked = _settings.AutoHideWhenDocked;
        _suppressEvents = false;
        _mouseOutsideSince = null;
        UpdateDockVisuals();
        UpdateTaskbarVisibility();
        SaveSettings();
        FooterStatusText.Text = _settings.AutoHideWhenDocked ? "已开启移开自动隐藏" : "已锁定常驻展开";
    }

    private void SetDockMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string mode }) return;
        SettingsDrawer.Visibility = Visibility.Collapsed;
        var mon = WindowBackdropHelper.GetMonitorForWindowPhysical(this, _settings.DockedMonitorDevice);
        if (mode is "Left" or "Right")
        {
            _settings.DockSide = mode;
            _settings.DockedMonitorDevice = mon.DeviceName;
            SnapToEdge(mode, mon.DeviceName, collapseImmediately: false, animate: true);
            FooterStatusText.Text = mode == "Right" ? "已吸附当前屏幕右侧边栏" : "已吸附当前屏幕左侧边栏";
        }
        else
        {
            if (_isDockCollapsed) ExpandDockedSidebar(animate: false);
            _settings.DockSide = "None";
            var wa = mon.WorkAreaPx;
            var (wPx, hPx) = GetTargetExpandedSizePx(mon);
            WindowBackdropHelper.TryGetWindowRectPhysical(this, out var curRect);
            int leftPx = Math.Clamp(curRect.Left, wa.Left + 24, Math.Max(wa.Left + 24, wa.Right - wPx - 24));
            int topPx = Math.Clamp(curRect.Top, wa.Top + 16, Math.Max(wa.Top + 16, wa.Bottom - hPx - 16));
            WindowBackdropHelper.SetWindowBoundsPhysical(this, leftPx, topPx, wPx, hPx);
            UpdateDockVisuals();
            UpdateTaskbarVisibility();
            FooterStatusText.Text = "已切换为自由悬浮";
        }
        SaveWindowGeometry();
        SaveSettings();
    }

    private void SetCollapsedStyle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string style }) return;
        _settings.CollapsedStyle = style == "Hairline" ? "Hairline" : "Hidden";
        UpdateCollapsedStyleButtons();
        UpdateDockVisuals();
        SaveSettings();
        FooterStatusText.Text = IsCompletelyHiddenStyle ? "折叠形态已设为完全隐藏" : "折叠形态已设为极细光丝";
    }

    private void AutoHideDockCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || !_isLoaded || AutoHideDockCheck is null) return;
        _settings.AutoHideWhenDocked = AutoHideDockCheck.IsChecked == true;
        _mouseOutsideSince = null;
        UpdateDockVisuals();
        UpdateTaskbarVisibility();
        SaveSettings();
    }

    private void ThemeCycleButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.ThemeMode = _settings.ThemeMode switch
        {
            "Auto" => "Dark",
            "Dark" => "Light",
            _ => "Auto"
        };
        SaveSettings();
        ApplyAdaptiveTheme(force: true);
        FooterStatusText.Text = $"配色已切换为：{ThemeModeBadge.Text}";
    }

    private void SetThemeMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string mode })
        {
            _settings.ThemeMode = mode;
            SaveSettings();
            ApplyAdaptiveTheme(force: true);
            FooterStatusText.Text = $"配色已切换为：{ThemeModeBadge.Text}";
        }
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.AlwaysOnTop = !_settings.AlwaysOnTop;
        Topmost = _settings.AlwaysOnTop;
        UpdatePinButtonVisual();
        SaveSettings();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsDrawer.Visibility = SettingsDrawer.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        UpdateCollapsedStyleButtons();
        UpdateApiStatusVisual();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => HideToSystemTray();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => HideToSystemTray();

    private void AgentChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string source }) return;
        if (source == "Claude Code") _settings.EnableClaude = !_settings.EnableClaude;
        else if (source == "Codex") _settings.EnableCodex = !_settings.EnableCodex;
        else if (source == "Antigravity") _settings.EnableAntigravity = !_settings.EnableAntigravity;
        SaveSettings();
        SetupSessionDirectoryWatchers();
        BeginScan();
    }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || !_isLoaded || OpacityValueText is null) return;
        _settings.GlassOpacity = Math.Clamp(e.NewValue, 0.10, 1.00);
        OpacityValueText.Text = $"{Math.Round(_settings.GlassOpacity * 100):0}%";
        ThemeManager.Apply(Application.Current.Resources, ThemeManager.IsDark, _settings.GlassOpacity, ThemeManager.IsUltraDark);
        RenderCurrentTab(animateFade: false);
        SaveSettings();
    }

    private void AutoEvolveCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || !_isLoaded || AutoEvolveCheck is null) return;
        _settings.AutoEvolve = AutoEvolveCheck.IsChecked == true;
        SaveSettings();
    }

    private void ConfirmPreviewCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || !_isLoaded || ConfirmPreviewCheck is null) return;
        _settings.ConfirmBeforeManualSync = ConfirmPreviewCheck.IsChecked == true;
        SaveSettings();
    }

    private void RunAtStartupCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || !_isLoaded || RunAtStartupCheck is null) return;
        bool enable = RunAtStartupCheck.IsChecked == true;
        WindowBackdropHelper.SetRunAtStartup(enable);
        FooterStatusText.Text = enable ? "已开启开机自动启动" : "已关闭开机自动启动";
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || !_isLoaded) return;
        RenderCurrentTab(animateFade: true);
    }

    private async void SyncButton_Click(object sender, RoutedEventArgs e) =>
        await RunUnifiedSyncAsync(automatic: false);

    private void RescanButton_Click(object sender, RoutedEventArgs e)
    {
        FooterStatusText.Text = "正在扫描本机与 Cage 会话…";
        SetupSessionDirectoryWatchers();
        BeginScan();
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{DataDir}\"") { UseShellExecute = true });
        }
        catch { }
    }

    // ==================== MULTI-MONITOR PHYSICAL PERSISTENCE ====================

    private int CallsToday()
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        if (_memory.ApiCallsDate != today)
        {
            _memory.ApiCallsDate = today;
            _memory.ApiCallsToday = 0;
            _memory.EstimatedTokensToday = 0;
            _memory.EstimatedTokensSavedToday = 0;
        }
        return _memory.ApiCallsToday;
    }

    private void RestorePhysicalWindowPlacement()
    {
        var monitors = WindowBackdropHelper.GetAllPhysicalMonitors();
        var targetMon = (!string.IsNullOrWhiteSpace(_settings.DockedMonitorDevice)
                            ? monitors.FirstOrDefault(m => string.Equals(m.DeviceName, _settings.DockedMonitorDevice, StringComparison.OrdinalIgnoreCase))
                            : null)
                        ?? monitors.FirstOrDefault(m => m.IsPrimary)
                        ?? monitors[0];

        var (wPx, hPx) = GetTargetExpandedSizePx(targetMon);
        var wa = targetMon.WorkAreaPx;

        if (_settings.SavedPhysicalLeft.HasValue && _settings.SavedPhysicalTop.HasValue)
        {
            int sx = _settings.SavedPhysicalLeft.Value;
            int sy = _settings.SavedPhysicalTop.Value;
            // Accept saved coordinates if visible on ANY currently connected monitor (supports negative coords on left/top monitors!)
            var hostMon = monitors.FirstOrDefault(m =>
                sx + wPx / 2 >= m.WorkAreaPx.Left && sx + wPx / 2 <= m.WorkAreaPx.Right
                && sy + 40 >= m.WorkAreaPx.Top && sy + 40 <= m.WorkAreaPx.Bottom);

            if (hostMon is not null)
            {
                var (hw, hh) = GetTargetExpandedSizePx(hostMon);
                int clampedX = Math.Clamp(sx, hostMon.WorkAreaPx.Left, Math.Max(hostMon.WorkAreaPx.Left, hostMon.WorkAreaPx.Right - hw));
                int clampedY = Math.Clamp(sy, hostMon.WorkAreaPx.Top, Math.Max(hostMon.WorkAreaPx.Top, hostMon.WorkAreaPx.Bottom - hh));
                WindowBackdropHelper.SetWindowBoundsPhysical(this, clampedX, clampedY, hw, hh);
                return;
            }
        }

        int defaultX = Math.Max(wa.Left + 20, wa.Right - wPx - (int)Math.Round(26 * targetMon.Scale));
        int defaultY = wa.Top + Math.Max(20, (wa.Height - hPx) / 6);
        WindowBackdropHelper.SetWindowBoundsPhysical(this, defaultX, defaultY, wPx, hPx);
    }

    private void EnsureWindowInsideAnyMonitorPhysical()
    {
        if (!WindowBackdropHelper.TryGetWindowRectPhysical(this, out var r)) return;
        var monitors = WindowBackdropHelper.GetAllPhysicalMonitors();
        int centerX = r.Left + r.Width / 2;
        int topCheck = r.Top + 28;
        bool visible = monitors.Any(m => m.WorkAreaPx.Contains(centerX, topCheck));
        if (visible) return;

        var primary = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
        var (wPx, hPx) = GetTargetExpandedSizePx(primary);
        int nx = Math.Max(primary.WorkAreaPx.Left + 20, primary.WorkAreaPx.Right - wPx - 28);
        int ny = primary.WorkAreaPx.Top + Math.Max(20, (primary.WorkAreaPx.Height - hPx) / 6);
        WindowBackdropHelper.SetWindowBoundsPhysical(this, nx, ny, wPx, hPx);
    }

    private void SaveWindowGeometry()
    {
        if (WindowState != WindowState.Normal) return;
        _settings.ExpandedWidth = _expandedWidthDip;
        _settings.WindowWidth = _expandedWidthDip;
        _settings.WindowHeight = _expandedHeightDip;

        if (!_isDockCollapsed && WindowBackdropHelper.TryGetWindowRectPhysical(this, out var r))
        {
            _settings.SavedPhysicalLeft = r.Left;
            _settings.SavedPhysicalTop = r.Top;
            var mon = WindowBackdropHelper.GetMonitorForWindowPhysical(this);
            _settings.DockedMonitorDevice = mon.DeviceName;
        }
    }

    private static void MigrateLegacyDataDirIfNeeded()
    {
        try
        {
            var legacyDir = IOPath.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FocusDock");
            if (!Directory.Exists(legacyDir)) return;
            Directory.CreateDirectory(DataDir);
            foreach (var name in new[] { "memory.json", "settings.json", "mindmaps.json" })
            {
                var src = IOPath.Combine(legacyDir, name);
                var dst = IOPath.Combine(DataDir, name);
                if (File.Exists(src) && !File.Exists(dst))
                    File.Copy(src, dst, overwrite: false);
            }
        }
        catch { }
    }

    private void LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(
                    File.ReadAllText(SettingsPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (loaded is not null) _settings = loaded;
            }
        }
        catch { _settings = new AppSettings(); }
        if (_settings.DailyCallLimit < 40) _settings.DailyCallLimit = 80;
        if (_settings.DockSide is not ("None" or "Left" or "Right")) _settings.DockSide = "None";
        if (_settings.CollapsedStyle is not ("Hidden" or "Hairline")) _settings.CollapsedStyle = "Hidden";
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private void LoadMemory()
    {
        try
        {
            if (File.Exists(MemoryPath))
            {
                var loaded = JsonSerializer.Deserialize<MemoryDocument>(
                    File.ReadAllText(MemoryPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (loaded is not null && loaded.SchemaVersion >= 3)
                {
                    MemoryEngine.AutoConsolidateOverlappingTopics(loaded.Topics);
                    foreach (var t in loaded.Topics)
                    {
                        if (t.DoneItems.Count > 4) t.DoneItems = t.DoneItems.Take(4).ToList();
                        if (t.NextGoals.Count > 4) t.NextGoals = t.NextGoals.Take(4).ToList();
                    }
                    loaded.Topics = loaded.Topics.OrderByDescending(t => t.LastActivity).Take(MemoryEngine.MaxActiveTopics).ToList();
                    _memory = loaded;
                    if (MemoryEngine.EnsureMemoryMigrated(_memory))
                        SaveMemory();
                }
                else if (loaded is not null)
                {
                    _memory = new MemoryDocument
                    {
                        ApiCallsDate = loaded.ApiCallsDate,
                        ApiCallsToday = loaded.ApiCallsToday,
                        EstimatedTokensToday = loaded.EstimatedTokensToday
                    };
                }
            }
        }
        catch { _memory = new MemoryDocument(); }
    }

    private void SaveMemory()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(MemoryPath, JsonSerializer.Serialize(_memory, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
