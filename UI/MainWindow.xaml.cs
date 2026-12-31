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
    private readonly string DataDir;
    private readonly MemoryStore _store;
    private string SettingsPath => IOPath.Combine(DataDir, "settings.json");

    private const double HairlineVisibleDip = 4.0;
    private const double SnapEdgeThresholdDip = 30.0;
    private const double SlideDurationMs = 190.0;

    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _opacityTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly HashSet<string> _expandedGoals = new();
    private readonly HashSet<string> _autoFolded = new();
    private readonly Dictionary<string, MindMapEngine.Camera> _cameras = new();
    private readonly DispatcherTimer _scanTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly DispatcherTimer _evolveTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly DispatcherTimer _themeTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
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
    private bool _isUpdating;
    private bool _isExiting;
    private bool _isLoaded;
    private bool _suppressEvents;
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
    private int _slideGeneration;
    private bool _needsRenderOnExpand;

    public MainWindow() : this(null) { }

    internal MainWindow(string? dataDirectory)
    {
        _liveSources = dataDirectory is null;
        DataDir = dataDirectory ?? IOPath.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WhatHaveIDone");
        _suppressEvents = true;
        if (dataDirectory is null) MigrateLegacyDataDirIfNeeded();
        _store = new MemoryStore(DataDir);
        _memory = _store.Open();
        DataDir = _store.Folder;
        RequestBudget.Folder=DataDir;
        EvidenceIndex.Configure(DataDir);
        EvidenceIndex.ScopeExclusions(_memory.Work.Forgotten);
        LoadSettings();
        _mindMaps = MindMapEngine.Load(DataDir);
        // Some launch paths create the HWND before SourceInitialized is attached.
        // Memory cards may already exist on the very first render.
        if(Application.Current.TryFindResource("MemoryMutedBrush")==null)
            ThemeManager.Apply(Application.Current.Resources,_settings.ThemeMode!="Light",_settings.GlassOpacity);
        InitializeComponent();
        MainScroll.PreviewMouseMove += (_,e) =>
        {
            if (_drag != null) TrackRule(e.GetPosition(DragLayer));
        };
        MainScroll.PreviewMouseLeftButtonUp += (_,e) =>
        {
            if (_drag == null) return;
            e.Handled = true;
            TrackRule(e.GetPosition(DragLayer));
            EndRuleDrag(true);
        };
        MainScroll.LostMouseCapture += (_,e) => { if (e.OriginalSource == MainScroll) EndRuleDrag(false); };
        PreviewKeyDown += (_,e) =>
        {
            if (_drag != null && e.Key == Key.Escape) { e.Handled = true; EndRuleDrag(false); }
        };
        Deactivated += (_,_) => EndRuleDrag(false);
        ExpandedMainGrid.SizeChanged += (_, e) =>
            SettingsDrawer.MaxHeight = Math.Max(120, e.NewSize.Height - 230);
        StartExchange();
        if (_store.ReadOnly)
        {
            ShowStorageNotice(_store.Warning!);
            _settings.AutoEvolve = false;
            _settings.EnableAutoDream = false;
            ContentHost.IsEnabled = false;
            SettingsDrawer.IsEnabled = false;
        }
        if(!_store.ReadOnly && PriorityBoard.Prepare(_memory,DataDir))SaveMemory();
        AtomicJson.Notice += ShowStorageNotice;
        if (AtomicJson.Warning is { } warning) ShowStorageNotice(warning);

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
        AutoEvolveCheck.Content = $"后台自动同步（至少间隔 {_settings.AutoSyncIntervalMinutes} 分钟）";
        AutoEvolveCheck.IsChecked = _settings.AutoEvolve;
        HistoryDreamCheck.IsChecked = _settings.EnableHistoryDream;
        ChineseSummaryCheck.IsChecked = _settings.EnableChineseSummaries;
        ConfirmPreviewCheck.IsChecked = _settings.ConfirmBeforeManualSync;
        RunAtStartupCheck.IsChecked = WindowBackdropHelper.IsRunAtStartupEnabled();
        _suppressEvents = false;

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        SizeChanged += MainWindow_SizeChanged;
        Closing += MainWindow_Closing;
        SystemEvents.DisplaySettingsChanged += SystemEvents_DisplaySettingsChanged;

        _opacityTimer.Tick += (_, _) => { _opacityTimer.Stop(); SaveSettings(); };
        _scanTimer.Tick += (_, _) => BeginScan();
        _evolveTimer.Tick += async (_, _) => { await TryAutoEvolveAsync(); await TryDreamAsync(); await TrySummariesAsync(); await TryHistoryAsync(); await TryPreferenceBootstrapOrDreamAsync(); };
        _themeTimer.Tick += (_, _) => { if (IsVisible && _settings.ThemeMode == "Auto" && !_isDockCollapsed && !_slideAnimTimer.IsEnabled) ApplyAdaptiveTheme(false); };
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
        if (msg == WindowBackdropHelper.WM_GETMINMAXINFO && _isDockCollapsed && !IsCompletelyHiddenStyle)
        {
            WindowBackdropHelper.AllowNarrowMinTrackWidth(lParam, minWidthPx: 2);
            return IntPtr.Zero;
        }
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
        ApplyAdaptiveTheme(force:true);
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
        if (!_isLoaded || _slideAnimTimer.IsEnabled) return;
        if (_isDockCollapsed) return;
        if (ExpandedMainGrid.Visibility != Visibility.Visible)
            RestoreExpandedShellVisuals();
        UpdateHeaderLayout();
        if (ActualWidth >= 386)
            _expandedWidthDip = ActualWidth;
        if (ActualHeight >= 480)
            _expandedHeightDip = ActualHeight;
        if (TabCoreMemory.IsChecked==true && (e.NewSize.Width>=720)!=(e.PreviousSize.Width>=720))
            RenderCurrentTab(false);
        if (TabMindMap.IsChecked == true && Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 24)
            RenderCurrentTab(animateFade: false);
    }

    public void RestoreAndActivate()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        HideHairlineWindow();
        WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: false);
        _shellSlideTransform.X = 0;

        if (_isDockCollapsed)
            ExpandDockedSidebar(animate: true);
        else
        {
            RestoreExpandedShellVisuals();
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
        HideHairlineWindow();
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
        _lifetime.Cancel();
        _opacityTimer.Stop();
        AtomicJson.Notice -= ShowStorageNotice;
        SystemEvents.DisplaySettingsChanged -= SystemEvents_DisplaySettingsChanged;
        WindowBackdropHelper.UnregisterGlobalToggleHotkey(this);
        WindowBackdropHelper.SetWindowCloakedForCollapse(this, cloaked: false);
        CloseHairlineWindow();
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
        if (!_store.ReadOnly) MindMapEngine.Save(DataDir, _mindMaps);
        if (!_isExiting)
        {
            e.Cancel = true;
            HideToSystemTray();
        }
    }

    // ==================== THEME & ACRYLIC GLASS ====================

    private void ApplyAdaptiveTheme(bool force)
    {
        bool auto = _settings.ThemeMode == "Auto";
        var (lum, source) = auto ? WindowBackdropHelper.SampleAmbientLuminance(this) : (-1d, "手动");
        bool useDark = _settings.ThemeMode switch
        {
            "Dark" => true,
            "Light" => false,
            _ => DecideAutoDark(lum)
        };
        bool ultraDark = useDark && lum >= 0 && lum < 0.08;
        string tone = useDark ? "深色" : "浅色";
        ThemeStatus.Text = auto ? $"自动 · {tone} · {source}" : $"手动 · {tone}";
        ThemeStatus.ToolTip = auto ? $"采样亮度 {lum:P0}，中间亮度保持上次配色" : null;
        ThemeCycleButton.ToolTip = auto ? $"自动 · {tone} · {source} {lum:P0}，点击切换配色" : $"手动 · {tone}，点击切换配色";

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

    internal static bool DecideAutoDark(double lum)
    {
        if (lum < 0) return ThemeManager.IsDark;
        if (lum < 0.43) return true;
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

    private void UpdateAgentChips()
    {
        var connected = _agentStatuses.Count(a => a.IsDetected);
        var topicNote = _memory.Topics.Count > 0 ? $"{_memory.Topics.Count} 个话题" : $"已识别 {connected}/3";
        HeaderSubtitle.Text = $"{topicNote}   ·   {_sessions.Count} 个会话";

        ApplyChip(_agentStatuses.FirstOrDefault(a => a.Name == "Claude Code"), ClaudeChipText, ClaudeChip, "Claude");
        ApplyChip(_agentStatuses.FirstOrDefault(a => a.Name == "Codex"), CodexChipText, CodexChip, "Codex");
        ApplyChip(_agentStatuses.FirstOrDefault(a => a.Name == "Antigravity"), AntigravityChipText, AntigravityChip, "Antigravity");
    }

    private void ApplyChip(AgentConnectionStatus? st, TextBlock label, Button btn, string shortName)
    {
        if (st is null) return;
        var cageCount = shortName == "Claude" ? _sessions.Count(s => s.Source == "Claude · Cage") : 0;
        string state = !st.IsEnabled ? "停用" : !st.IsDetected ? "—" : FormatCompactNumber(st.TotalSessions);
        label.Text = $"{shortName}  {state}";
        label.Foreground = Ink(st.IsDetected && st.IsEnabled ? "TextPrimary" : "TextMuted");
        string detail = cageCount > 0 ? $"（含 {cageCount} 个 Cage 会话）" : "";
        btn.Opacity = st.IsEnabled ? 1.0 : .78;
        btn.ToolTip = $"{st.Name} · {st.TotalSessions} 个会话{detail}\n{st.Detail}\n近24小时活跃：{st.Recent24hSessions}\n路径：{st.DiscoveredPath}";
    }

    // ==================== VIEW RENDERING ====================

    private void RenderCurrentTab(bool animateFade = true)
    {
        if (!_isLoaded) return;
        if (_isDockCollapsed)
        {
            // Never trigger heavy WPF layout / opacity animations while collapsed — render freshly when expanded!
            _needsRenderOnExpand = true;
            return;
        }
        _needsRenderOnExpand = false;
        bool memoryPage=TabCoreMemory.IsChecked==true;
        if (_drag != null) return;
        UndoRuleButton.Visibility = memoryPage && _undoRule != null ? Visibility.Visible : Visibility.Collapsed;
        AgentStrip.Visibility=SyncButton.Visibility=memoryPage ? Visibility.Collapsed : Visibility.Visible;
        MemoryStamp.Visibility=memoryPage ? Visibility.Visible : Visibility.Collapsed;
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
        else if (TabCoreMemory.IsChecked == true) RenderCoreMemoryView();
        else if (TabMindMap.IsChecked == true) RenderMindMapView();
        else if (TabTimeline.IsChecked == true) RenderTimelineView();
        else RenderSessionsView();

        if (animateFade) Motion.Reveal(ContentHost);
    }

    private void UpdateFooterBadges()
    {
        var pending = _pendingWork.UnsyncedSessionCount;
        _ = CallsToday();
        string state = !_settings.AutoEvolve ? "仅手动"
            : _memory.AutoSyncsToday >= _settings.DailyCallLimit ? "自动已达限 · 可手动"
            : pending > 0 ? $"变更 {pending}" : $"自动 ≥{_settings.AutoSyncIntervalMinutes} 分钟";
        FooterQuotaText.Text = state;
        FooterQuotaText.ToolTip = $"今日自动同步 {_memory.AutoSyncsToday}/{_settings.DailyCallLimit} · 手动 {_memory.ManualSyncsToday} 次\n待同步 {pending} · 本地已省约 {_memory.EstimatedTokensSavedToday:N0} tokens\n手动同步也会计入模型用量";
        FooterQuotaText.ToolTip += $"\n本轮复用 {_pendingWork.ReusedSessions} 个会话 · " + MemoryBudget.Label(true);
        if (!_isUpdating && !_manualPending)
            SyncButtonLabel.Text = "同步";
    }

    private void UpdateApiStatusVisual()
    {
        var provider = GeminiClient.ActiveProviderSummary();
        ApiStatusText.Text = GeminiClient.HasApiKeyConfigured()
            ? $"{provider}\n{RequestBudget.UsageLabel(DateTimeOffset.Now)}\n{MemoryBudget.Label()} · 今日同步 {_memory.AutoSyncsToday + _memory.ManualSyncsToday} 次"
            : "本地交接与导图已可用。可选配置 Gemini 或 OpenAI 兼容接口整理主线。";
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
        if (SettingsDrawer.Visibility == Visibility.Visible) Motion.Reveal(SettingsDrawer);
        UpdateCollapsedStyleButtons();
        UpdateApiStatusVisual();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => HideToSystemTray();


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
        _opacityTimer.Stop();
        _opacityTimer.Start();
    }

    private void AutoEvolveCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || !_isLoaded || AutoEvolveCheck is null) return;
        _settings.AutoEvolve = AutoEvolveCheck.IsChecked == true;
        UpdateFooterBadges();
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
        MainScroll.ScrollToTop();
        RenderCurrentTab(animateFade: true);
    }

    private async void SyncButton_Click(object sender, RoutedEventArgs e) =>
        await RunUnifiedSyncAsync(automatic: false);

    private void InstallMcpButton_Click(object sender, RoutedEventArgs e)
    {
        var report = McpInstaller.InstallAll();
        FooterStatusText.Text = report.Summary;
        _statusUntil = DateTimeOffset.Now.AddSeconds(25);
    }

    private void RescanButton_Click(object sender, RoutedEventArgs e)
    {
        FooterStatusText.Text = "正在扫描本机与 Cage 会话…";
        _nextNativeCheck=DateTime.MinValue;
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


}
