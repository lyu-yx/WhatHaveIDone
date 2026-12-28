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
        IsUltraDark = dark && ultraDarkBackdrop;
        var alpha = Math.Clamp(glassOpacity + (IsUltraDark ? .05 : 0), .10, 1);
        byte shell = (byte)Math.Round(alpha * 255);
        byte paper = (byte)Math.Round(Math.Clamp(.35 + alpha * .65, .44, 1) * 255);
        Color Tone(int day, int night, byte opacity = 255)
        {
            var rgb = dark ? night : day;
            return Color.FromArgb(opacity, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }
        void Paint(string name, int day, int night, byte opacity = 255) =>
            SetBrush(resources, name + "Brush", Tone(day, night, opacity));

        Paint("ShellBg", 0xF5F7FB, IsUltraDark ? 0x10131A : 0x171A23, shell);
        Paint("ShellBorder", 0xC8D0DF, 0x464C5B);
        Paint("CardBg", 0xFFFFFF, 0x222631, paper);
        Paint("CardBorder", 0xDFE4EF, 0x343946);
        Paint("CardHoverBorder", 0xB1C4F1, 0x586991);
        Paint("MemoryPaper", 0xFFFFFF, 0x222631, paper);
        Paint("MemoryTag", 0xEFF2F8, 0x323845);
        Paint("MemoryLine", 0xE1E6EF, 0x363B47);
        Paint("MemoryMuted", 0x536077, 0xBAC3D4);
        Paint("MemoryEdge", 0xA9BFEE, 0x526B9E);
        SetGradient(resources, "FocusCardBgBrush", new Point(0, 0), new Point(1, .5),
            (0, Tone(0xE7EEFF, 0x253458, paper)), (1, Tone(0xF0F4FF, 0x262B46, paper)));
        Paint("FocusCardBorder", 0xD0DCFA, 0x394B75);
        Paint("DoneBoxBg", 0xECF9F5, 0x203732, paper);
        Paint("DoneBoxBorder", 0xCCE9DD, 0x36574F);
        Paint("DoneBadgeBg", 0xD6F3E7, 0x214A43);
        Paint("GoalBoxBg", 0xF2F5FC, 0x292E3D, paper);
        Paint("GoalBoxBorder", 0x93A5C6, 0x7F91B3);
        Paint("GoalBadgeBg", 0xE0E9FF, 0x344267);
        Paint("SurfaceSubtle", 0x304A81, 0xC1D3FF, dark ? (byte)17 : (byte)13);
        Paint("SurfaceHover", 0x395EA1, 0xB1C4F7, dark ? (byte)38 : (byte)25);
        Paint("Divider", 0x334777, 0xD6E2FF, dark ? (byte)33 : (byte)26);
        Paint("TextPrimary", 0x171E30, 0xF3F5FD);
        Paint("TextSecondary", 0x43516B, 0xCBD2E0);
        Paint("TextMuted", alpha < .36 ? 0x34435F : 0x586680, alpha < .36 ? 0xD1D6E2 : 0xA7B1C5);
        Paint("Accent", 0x2952C4, 0xA1BDFF);
        Paint("AccentSoft", 0xDDE7FF, 0x334268);
        Paint("ActionBg", 0x345ED7, 0x4068DA);
        Paint("ActionHover", 0x244AC0, 0x3357C6);
        SetBrush(resources, "ActionTextBrush", Colors.White);
        Paint("StatusOk", 0x087557, 0x6CD7B5);
        Paint("StatusWarn", 0x995708, 0xF5C47D);
        Paint("StatusOff", 0x6B7992, 0x9AA5BA);

        if (dark)
        {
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
