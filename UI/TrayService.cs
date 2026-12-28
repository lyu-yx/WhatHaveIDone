using System;
using System.Drawing;
using System.IO;
using System.Windows;
using Forms = System.Windows.Forms;

namespace WhatHaveIDone;

internal sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private Icon? _customIcon;

    public TrayService(Action onShow, Action onToggleDock, Action onOpenMindMap, Action onUpdate, Action onExit)
    {
        _notifyIcon = new Forms.NotifyIcon
        {
            Text = "WhatHaveIDone · 工作记忆与思路导图",
            Visible = true
        };

        try
        {
            var uri = new Uri("pack://application:,,,/Assets/WhatHaveIDone.ico", UriKind.Absolute);
            var streamInfo = Application.GetResourceStream(uri);
            if (streamInfo?.Stream is not null)
            {
                using var ms = new MemoryStream();
                streamInfo.Stream.CopyTo(ms);
                ms.Position = 0;
                _customIcon = new Icon(ms);
                _notifyIcon.Icon = _customIcon;
            }
            else
            {
                _notifyIcon.Icon = SystemIcons.Application;
            }
        }
        catch
        {
            _notifyIcon.Icon = SystemIcons.Application;
        }

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("展开主窗口", null, (_, _) => onShow());
        menu.Items.Add("打开思路导图", null, (_, _) => onOpenMindMap());
        menu.Items.Add("切换贴边与悬浮", null, (_, _) => onToggleDock());
        menu.Items.Add("立即同步记忆", null, (_, _) => onUpdate());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出 WhatHaveIDone", null, (_, _) => onExit());

        _notifyIcon.ContextMenuStrip = menu;
        _notifyIcon.DoubleClick += (_, _) => onShow();
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _customIcon?.Dispose();
    }
}
