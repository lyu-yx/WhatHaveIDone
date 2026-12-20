using System;
using System.Windows;
using System.Windows.Media;

namespace WhatHaveIDone;

internal static class ThemeManager
{
    public static bool IsDark { get; private set; } = true;
    public static bool IsUltraDark { get; private set; }

    public static void Apply(ResourceDictionary resources, bool dark, double glassOpacity, bool ultraDarkBackdrop = false)
    {
        IsDark = dark;
        SetBrush(resources, "MemoryTagBrush", dark ? Color.FromRgb(42,61,78) : Color.FromRgb(237,242,245));
        SetBrush(resources, "MemoryPaperBrush", dark ? Color.FromRgb(30,45,61) : Color.FromRgb(255,255,255));
        SetBrush(resources, "MemoryLineBrush", dark ? Color.FromRgb(51,70,87) : Color.FromRgb(219,228,232));
        SetBrush(resources, "MemoryMutedBrush", dark ? Color.FromRgb(177,192,202) : Color.FromRgb(82,102,113));
        SetBrush(resources, "MemoryEdgeBrush", dark ? Color.FromRgb(74,120,121) : Color.FromRgb(155,199,196));
        IsUltraDark = dark && ultraDarkBackdrop;

        // Full 10% – 100% smooth glass translucency range
        var alpha = Math.Clamp(glassOpacity, 0.10, 1.00);
        var effectiveAlpha = IsUltraDark ? Math.Clamp(alpha + 0.05, 0.14, 1.00) : alpha;

        byte shellA = (byte)Math.Round(effectiveAlpha * 255);
        byte cardA = (byte)Math.Round(Math.Clamp(effectiveAlpha * (dark ? 0.68 : 0.84), dark ? 0.32 : 0.40, 0.96) * 255);
        byte focusCardA = (byte)Math.Round(Math.Clamp(effectiveAlpha * (dark ? 0.82 : 0.92), dark ? 0.38 : 0.44, 0.98) * 255);
        byte subtleA = (byte)Math.Round(Math.Clamp(effectiveAlpha * (dark ? 0.26 : 0.18), 0.08, 0.38) * 255);

        if (dark)
        {
            // Deep obsidian-sapphire frosted shell with muted specular border
            SetBrush(resources, "ShellBgBrush", IsUltraDark
                ? Color.FromArgb(shellA, 20, 26, 40)
                : Color.FromArgb(shellA, 15, 21, 33));

            SetGradient(resources, "ShellBorderBrush", new Point(0, 0), new Point(1, 1),
                (0.0, Color.FromArgb(IsUltraDark ? (byte)150 : (byte)112, 206, 224, 240)),
                (0.45, Color.FromArgb(IsUltraDark ? (byte)86 : (byte)62, 148, 178, 208)),
                (1.0, Color.FromArgb(IsUltraDark ? (byte)102 : (byte)74, 118, 198, 186)));

            SetBrush(resources, "AuroraPrimaryBrush", Color.FromArgb(24, 94, 196, 182));
            SetBrush(resources, "AuroraSecondaryBrush", Color.FromArgb(18, 134, 142, 204));

            SetBrush(resources, "CardBgBrush", IsUltraDark
                ? Color.FromArgb(cardA, 32, 41, 59)
                : Color.FromArgb(cardA, 26, 35, 52));
            SetGradient(resources, "CardBorderBrush", new Point(0, 0), new Point(1, 1),
                (0.0, Color.FromArgb(IsUltraDark ? (byte)88 : (byte)68, 198, 218, 240)),
                (1.0, Color.FromArgb(IsUltraDark ? (byte)44 : (byte)32, 142, 172, 206)));
            SetBrush(resources, "CardHoverBorderBrush", Color.FromArgb(132, 134, 208, 198));

            SetGradient(resources, "FocusCardBgBrush", new Point(0, 0), new Point(1, 1),
                (0.0, Color.FromArgb(focusCardA, 22, 52, 66)),
                (1.0, Color.FromArgb(focusCardA, 25, 38, 60)));
            SetGradient(resources, "FocusCardBorderBrush", new Point(0, 0), new Point(1, 1),
                (0.0, Color.FromArgb(156, 118, 206, 194)),
                (1.0, Color.FromArgb(92, 102, 172, 214)));

            // Low-contrast refined semantic sub-containers inside Topic Cards
            SetBrush(resources, "DoneBoxBgBrush", Color.FromArgb(42, 22, 48, 44));
            SetBrush(resources, "DoneBoxBorderBrush", Color.FromArgb(48, 116, 196, 152));
            SetBrush(resources, "DoneBadgeBgBrush", Color.FromArgb(44, 116, 196, 152));

            SetGradient(resources, "GoalBoxBgBrush", new Point(0, 0), new Point(1, 0),
                (0.0, Color.FromArgb(62, 22, 58, 72)),
                (1.0, Color.FromArgb(40, 24, 46, 66)));
            SetBrush(resources, "GoalBoxBorderBrush", Color.FromArgb(92, 118, 204, 194));
            SetBrush(resources, "GoalBadgeBgBrush", Color.FromArgb(46, 118, 204, 194));

            SetBrush(resources, "SurfaceSubtleBrush", Color.FromArgb(subtleA, 255, 255, 255));
            SetBrush(resources, "SurfaceHoverBrush", Color.FromArgb(46, 255, 255, 255));
            SetBrush(resources, "DividerBrush", Color.FromArgb(34, 210, 226, 246));

            SetBrush(resources, "TextPrimaryBrush", Color.FromRgb(245, 248, 252));
            SetBrush(resources, "TextSecondaryBrush", Color.FromRgb(203, 215, 230));
            SetBrush(resources, "TextMutedBrush", alpha < 0.36 ? Color.FromRgb(206, 217, 230) : Color.FromRgb(148, 165, 188));

            SetBrush(resources, "AccentBrush", Color.FromRgb(126, 214, 202));
            SetBrush(resources, "AccentSoftBrush", Color.FromArgb(38, 126, 214, 202));

            SetGradient(resources, "ActionBgBrush", new Point(0, 0), new Point(1, 1),
                (0.0, Color.FromRgb(24, 134, 128)),
                (1.0, Color.FromRgb(28, 124, 164)));
            SetGradient(resources, "ActionHoverBrush", new Point(0, 0), new Point(1, 1),
                (0.0, Color.FromRgb(32, 156, 148)),
                (1.0, Color.FromRgb(38, 144, 188)));
            SetBrush(resources, "ActionTextBrush", Colors.White);

            SetBrush(resources, "StatusOkBrush", Color.FromRgb(120, 208, 156));
            SetBrush(resources, "StatusWarnBrush", Color.FromRgb(228, 186, 108));
            SetBrush(resources, "StatusOffBrush", Color.FromRgb(122, 138, 160));

            // Muted Agent Tags (low-saturation luxury palette)
            SetBrush(resources, "ClaudeTagBgBrush", Color.FromArgb(38, 212, 166, 104));
            SetBrush(resources, "ClaudeTagFgBrush", Color.FromRgb(228, 198, 150));
            SetBrush(resources, "CodexTagBgBrush", Color.FromArgb(38, 108, 168, 206));
            SetBrush(resources, "CodexTagFgBrush", Color.FromRgb(168, 208, 232));
            SetBrush(resources, "AgTagBgBrush", Color.FromArgb(40, 154, 140, 196));
            SetBrush(resources, "AgTagFgBrush", Color.FromRgb(202, 192, 230));

            // Low-Saturation Morandi 4-Category Palette (Dark Mode)
            // 日常工作 — Muted Champagne Sand
            SetBrush(resources, "CatWorkBgBrush", Color.FromArgb(34, 196, 168, 122));
            SetBrush(resources, "CatWorkBarBrush", Color.FromRgb(186, 160, 118));
            SetBrush(resources, "CatWorkFgBrush", Color.FromRgb(218, 196, 158));
            // 前沿探索 — Muted Dusty Lavender
            SetBrush(resources, "CatExploreBgBrush", Color.FromArgb(34, 154, 138, 192));
            SetBrush(resources, "CatExploreBarBrush", Color.FromRgb(152, 136, 188));
            SetBrush(resources, "CatExploreFgBrush", Color.FromRgb(196, 184, 224));
            // 工程开发 — Muted Nordic Steel Blue
            SetBrush(resources, "CatEngBgBrush", Color.FromArgb(34, 116, 156, 178));
            SetBrush(resources, "CatEngBarBrush", Color.FromRgb(118, 158, 178));
            SetBrush(resources, "CatEngFgBrush", Color.FromRgb(166, 198, 214));
            // 个人生活 — Muted Dusty Rose
            SetBrush(resources, "CatLifeBgBrush", Color.FromArgb(34, 184, 132, 144));
            SetBrush(resources, "CatLifeBarBrush", Color.FromRgb(180, 128, 140));
            SetBrush(resources, "CatLifeFgBrush", Color.FromRgb(216, 174, 184));

            SetBrush(resources, "DialogBgBrush", Color.FromRgb(20, 27, 41));
            SetBrush(resources, "DialogFieldBgBrush", Color.FromRgb(14, 19, 30));
        }
        else
        {
            // High-Legibility Pearl Frosted Glass with Deep Editorial Charcoal Ink
            SetBrush(resources, "ShellBgBrush", Color.FromArgb(shellA, 245, 248, 252));
            SetGradient(resources, "ShellBorderBrush", new Point(0, 0), new Point(1, 1),
                (0.0, Color.FromArgb(110, 30, 64, 88)),
                (0.5, Color.FromArgb(72, 51, 65, 85)),
                (1.0, Color.FromArgb(92, 15, 118, 110)));

            SetBrush(resources, "AuroraPrimaryBrush", Color.FromArgb(20, 15, 118, 110));
            SetBrush(resources, "AuroraSecondaryBrush", Color.FromArgb(16, 99, 102, 178));

            SetBrush(resources, "CardBgBrush", Color.FromArgb(cardA, 255, 255, 255));
            SetGradient(resources, "CardBorderBrush", new Point(0, 0), new Point(1, 1),
                (0.0, Color.FromArgb(78, 30, 41, 59)),
                (1.0, Color.FromArgb(42, 30, 41, 59)));
            SetBrush(resources, "CardHoverBorderBrush", Color.FromArgb(136, 15, 118, 110));

            SetGradient(resources, "FocusCardBgBrush", new Point(0, 0), new Point(1, 1),
                (0.0, Color.FromArgb(focusCardA, 232, 245, 245)),
                (1.0, Color.FromArgb(focusCardA, 238, 244, 251)));
            SetGradient(resources, "FocusCardBorderBrush", new Point(0, 0), new Point(1, 1),
                (0.0, Color.FromArgb(148, 15, 118, 110)),
                (1.0, Color.FromArgb(100, 38, 102, 146)));

            SetBrush(resources, "DoneBoxBgBrush", Color.FromArgb(153, 237, 248, 242));
            SetBrush(resources, "DoneBoxBorderBrush", Color.FromArgb(90, 21, 128, 61));
            SetBrush(resources, "DoneBadgeBgBrush", Color.FromArgb(46, 21, 128, 61));

            SetGradient(resources, "GoalBoxBgBrush", new Point(0, 0), new Point(1, 0),
                (0.0, Color.FromArgb(167, 230, 244, 245)),
                (1.0, Color.FromArgb(146, 238, 246, 252)));
            SetBrush(resources, "GoalBoxBorderBrush", Color.FromArgb(124, 15, 118, 110));
            SetBrush(resources, "GoalBadgeBgBrush", Color.FromArgb(44, 15, 118, 110));

            SetBrush(resources, "SurfaceSubtleBrush", Color.FromArgb(Math.Max((byte)22, subtleA), 15, 23, 42));
            SetBrush(resources, "SurfaceHoverBrush", Color.FromArgb(38, 15, 23, 42));
            SetBrush(resources, "DividerBrush", Color.FromArgb(46, 15, 23, 42));

            // Sharp, crystal-clear dark charcoal ink for effortless reading on light glass
            SetBrush(resources, "TextPrimaryBrush", Color.FromRgb(11, 17, 32));
            SetBrush(resources, "TextSecondaryBrush", Color.FromRgb(30, 41, 59));
            SetBrush(resources, "TextMutedBrush", alpha < 0.36 ? Color.FromRgb(39, 53, 73) : Color.FromRgb(71, 85, 105));

            SetBrush(resources, "AccentBrush", Color.FromRgb(15, 110, 106));
            SetBrush(resources, "AccentSoftBrush", Color.FromArgb(34, 15, 110, 106));

            SetGradient(resources, "ActionBgBrush", new Point(0, 0), new Point(1, 1),
                (0.0, Color.FromRgb(15, 118, 110)),
                (1.0, Color.FromRgb(22, 108, 148)));
            SetGradient(resources, "ActionHoverBrush", new Point(0, 0), new Point(1, 1),
                (0.0, Color.FromRgb(18, 138, 128)),
                (1.0, Color.FromRgb(26, 126, 172)));
            SetBrush(resources, "ActionTextBrush", Colors.White);

            SetBrush(resources, "StatusOkBrush", Color.FromRgb(21, 128, 61));
            SetBrush(resources, "StatusWarnBrush", Color.FromRgb(161, 98, 7));
            SetBrush(resources, "StatusOffBrush", Color.FromRgb(100, 116, 139));

            // Muted Agent Tags (Light Mode — deep ink, soft tint)
            SetBrush(resources, "ClaudeTagBgBrush", Color.FromArgb(34, 168, 116, 46));
            SetBrush(resources, "ClaudeTagFgBrush", Color.FromRgb(114, 72, 18));
            SetBrush(resources, "CodexTagBgBrush", Color.FromArgb(30, 38, 104, 152));
            SetBrush(resources, "CodexTagFgBrush", Color.FromRgb(22, 74, 112));
            SetBrush(resources, "AgTagBgBrush", Color.FromArgb(30, 96, 74, 152));
            SetBrush(resources, "AgTagFgBrush", Color.FromRgb(68, 48, 118));

            // Low-Saturation Morandi 4-Category Palette (Light Mode — high-readability deep ink)
            // 日常工作 — Warm Sand Umber
            SetBrush(resources, "CatWorkBgBrush", Color.FromArgb(34, 166, 126, 62));
            SetBrush(resources, "CatWorkBarBrush", Color.FromRgb(154, 118, 64));
            SetBrush(resources, "CatWorkFgBrush", Color.FromRgb(104, 74, 28));
            // 前沿探索 — Muted Slate Plum
            SetBrush(resources, "CatExploreBgBrush", Color.FromArgb(32, 112, 92, 158));
            SetBrush(resources, "CatExploreBarBrush", Color.FromRgb(114, 96, 156));
            SetBrush(resources, "CatExploreFgBrush", Color.FromRgb(72, 54, 116));
            // 工程开发 — Muted Steel Slate
            SetBrush(resources, "CatEngBgBrush", Color.FromArgb(32, 62, 112, 142));
            SetBrush(resources, "CatEngBarBrush", Color.FromRgb(72, 118, 146));
            SetBrush(resources, "CatEngFgBrush", Color.FromRgb(32, 76, 102));
            // 个人生活 — Muted Rosewood
            SetBrush(resources, "CatLifeBgBrush", Color.FromArgb(32, 158, 86, 102));
            SetBrush(resources, "CatLifeBarBrush", Color.FromRgb(154, 92, 106));
            SetBrush(resources, "CatLifeFgBrush", Color.FromRgb(116, 48, 64));

            SetBrush(resources, "DialogBgBrush", Color.FromRgb(245, 248, 252));
            SetBrush(resources, "DialogFieldBgBrush", Colors.White);
        }
    }

    internal static Color Highlight(bool done, byte alpha)
    {
        var color = done
            ? (IsDark ? Color.FromRgb(121, 215, 164) : Color.FromRgb(40, 131, 87))
            : (IsDark ? Color.FromRgb(116, 217, 203) : Color.FromRgb(27, 125, 121));
        color.A = alpha;
        return color;
    }

    // Application resource dictionaries freeze Freezables. Keep live instances for
    // programmatically generated cards, and publish snapshots for XAML DynamicResource.
    private static readonly System.Collections.Generic.Dictionary<string, Brush> Live = new();

    public static Brush GetBrush(string key) => Live.TryGetValue(key, out var brush)
        ? brush : (Brush)Application.Current.FindResource(key);

    private static void SetBrush(ResourceDictionary resources, string key, Color color)
    {
        if (Live.TryGetValue(key, out var existing) && existing is SolidColorBrush current)
        {
            if (current.Color == color) return;
            current.Color = color;
        }
        else Live[key] = new SolidColorBrush(color);
        var snapshot = new SolidColorBrush(color);
        snapshot.Freeze();
        resources[key] = snapshot;
    }

    private static void SetGradient(ResourceDictionary resources, string key, Point start, Point end,
        params (double Offset, Color Color)[] stops)
    {
        if (!Live.TryGetValue(key, out var existing) || existing is not LinearGradientBrush brush)
        {
            brush = new LinearGradientBrush();
            Live[key] = brush;
        }
        else if (brush.StartPoint == start && brush.EndPoint == end && brush.GradientStops.Count == stops.Length)
        {
            bool same = true;
            for (int i = 0; i < stops.Length; i++)
                same &= brush.GradientStops[i].Color == stops[i].Color && brush.GradientStops[i].Offset == stops[i].Offset;
            if (same) return;
        }
        brush.StartPoint = start;
        brush.EndPoint = end;
        brush.GradientStops.Clear();
        foreach (var (offset, color) in stops) brush.GradientStops.Add(new GradientStop(color, offset));
        var snapshot = brush.Clone();
        snapshot.Freeze();
        resources[key] = snapshot;
    }
}
