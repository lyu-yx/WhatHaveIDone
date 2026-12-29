using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WhatHaveIDone;

public sealed class ClientIcon : Image
{
    public static readonly DependencyProperty ClientProperty = DependencyProperty.Register(
        nameof(Client), typeof(string), typeof(ClientIcon),
        new PropertyMetadata(null, (d, e) => ((ClientIcon)d).SelectIcon(e.NewValue as string)));

    public string? Client
    {
        get => (string?)GetValue(ClientProperty);
        set => SetValue(ClientProperty, value);
    }

    public ClientIcon()
    {
        Width = Height = 16;
        VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    private void SelectIcon(string? client)
    {
        var file = client?.Trim().ToLowerInvariant() switch
        {
            "claude code" or "claude" or "claude · cage" => "claudecode-color",
            "codex" => "codex-color",
            "antigravity" => "antigravity-color",
            "gemini" or "gemini cli" => "gemini-color",
            "copilot" or "github copilot" => "githubcopilot",
            "cursor" => "cursor",
            "windsurf" => "windsurf",
            "opencode" => "opencode",
            "mcp" => "mcp",
            "cage" => "cage",
            _ => null
        };
        Visibility = file == null ? Visibility.Collapsed : Visibility.Visible;
        if (file == null) ClearValue(SourceProperty);
        else SetResourceReference(SourceProperty, "Client." + file);
    }

    // The four full-color files are identical in both upstream themes.
    private static readonly Dictionary<string, BitmapImage> Cache = new();
    private static readonly string[] Files = ["claudecode-color", "codex-color", "antigravity-color", "gemini-color",
        "githubcopilot", "cursor", "windsurf", "opencode", "mcp"];

    internal static void ApplyTheme(ResourceDictionary resources, bool dark)
    {
        if (resources["Client.Dark"] is bool applied && applied == dark) return;
        foreach (var file in Files)
        {
            var folder = dark && !file.EndsWith("-color", StringComparison.Ordinal) ? "dark" : "light";
            var path = $"/WhatHaveIDone;component/Assets/Clients/{folder}/{file}.png";
            if (!Cache.TryGetValue(path, out var bitmap))
            {
                bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri("pack://application:,,," + path);
                bitmap.DecodePixelWidth = 64;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();
                Cache.Add(path, bitmap);
            }
            resources["Client." + file] = bitmap;
        }
        resources["Client.Dark"] = dark;
    }
}
