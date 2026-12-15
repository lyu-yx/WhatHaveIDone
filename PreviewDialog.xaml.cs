using System.Windows;

namespace WhatHaveIDone;

public partial class PreviewDialog : Window
{
    public bool RememberAutoEvolve => RememberConsentCheck.IsChecked == true;

    internal PreviewDialog(PreparedMemoryEvolution prepared, bool autoEvolveEnabled)
    {
        InitializeComponent();
        SubtitleText.Text = $"{prepared.SessionCount} 个变更会话 · 约 {prepared.EstimatedTokens:N0} tokens · 本地已省 {prepared.EstimatedTokensSaved:N0} tokens";
        PreviewTextBox.Text = prepared.Preview;
        RememberConsentCheck.IsChecked = autoEvolveEnabled;
        SourceInitialized += (_, _) =>
        {
            WindowBackdropHelper.ApplyAcrylicBackdrop(this, ThemeManager.IsDark);
        };
    }

    private void Send_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
