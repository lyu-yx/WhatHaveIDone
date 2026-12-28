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
    // ==================== MULTI-MONITOR PHYSICAL PERSISTENCE ====================

    private int CallsToday()
    {
        _memory.RefreshUsage(DateTime.Today);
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

    private void MigrateLegacyDataDirIfNeeded()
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
        _settings = UserOptions.Current = AtomicJson.Load<AppSettings>(SettingsPath) ?? new();
        if (_settings.AutoSyncIntervalMinutes is < 1 or > 1440) _settings.AutoSyncIntervalMinutes = 10;
        if (_settings.DailyCallLimit < 1) _settings.DailyCallLimit = 80;
        if (_settings.DockSide is not ("None" or "Left" or "Right")) _settings.DockSide = "None";
        if (_settings.CollapsedStyle is not ("Hidden" or "Hairline")) _settings.CollapsedStyle = "Hidden";
    }

    private void ShowStorageNotice(string message)
    {
        StorageWarning.Text = message;
        StorageWarning.Visibility = Visibility.Visible;
    }

    private void SaveSettings()
    {
        if (!_store.ReadOnly) AtomicJson.Save(SettingsPath,_settings);
    }
    internal void ReloadFromExternalChange()
    {
        if (_isExiting) return;
        var latest = _store.ReloadLatest();
        if (latest is null) return;
        MemoryEngine.PrepareLoadedMemory(latest);
        _memory = latest;
        _pendingWork = MemoryEngine.AnalyzePendingWork(_sessions, _memory);
        FooterStatusText.Text = $"已同步 Agent MCP 变更 · {DateTime.Now:HH:mm}";
        _statusUntil = DateTimeOffset.Now.AddSeconds(20);
        UpdateFooterBadges();
        UpdateAgentChips();
        RenderCurrentTab(animateFade: false);
    }

    private bool SaveMemory()
    {
        SceneSyncEngine.Sync(_memory);
        if (_store.Save(_memory)) return true;
        ShowStorageNotice(_store.Warning ?? "记忆只读");
        return false;
    }
}
