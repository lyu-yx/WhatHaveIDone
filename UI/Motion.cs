using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WhatHaveIDone;

internal static class Motion
{
    public static bool Enabled => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
    public const int ToggleMs = 200;
    public static void Reveal(FrameworkElement content)
    {
        if (!Enabled) return;
        var shift = new TranslateTransform();
        content.RenderTransform = shift;
        DoubleAnimation Enter(double from, double to) => new(from, to, TimeSpan.FromMilliseconds(167))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        content.BeginAnimation(UIElement.OpacityProperty, Enter(.55, 1));
        shift.BeginAnimation(TranslateTransform.YProperty, Enter(5, 0));
    }
}
