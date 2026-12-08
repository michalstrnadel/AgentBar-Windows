using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AgentBar.Core.Extras;

namespace AgentBar.Extras;

/// The answer to **Check for Updates…**, in a small alert-shaped window (macOS
/// `UpdatePrompt`).
///
/// The menu row used to be the whole answer, but the click that asks also closes the
/// menu, so the answer landed where nobody was looking: the person clicked and saw
/// nothing happen. This window opens on that click and on nothing else — the periodic
/// check, a resume and the automatic install never show it (CLAUDE.md rule 2,
/// `UpdatePromptContent.MayOpen`) — follows the check from "Checking…" to its result,
/// and closes on OK, Esc or the close button. What it says is `UpdatePromptContent`.
public sealed class UpdatePrompt
{
    public static UpdatePrompt Shared { get; } = new();

    /// What's New: Settings ▸ What's New once the Settings window exists (the main
    /// session wires it); the release page until then.
    public Action? ShowWhatsNew { get; set; }

    private const double WindowWidth = 300;
    private Window? window;
    private TextBlock? titleLabel;
    private TextBlock? messageLabel;
    private ProgressBar? spinner;
    private StackPanel? buttonRow;
    private UpdatePromptContent? shown;

    /// Start a check and show it happening — only when `origin` may open a window.
    /// Any other origin just checks, silently, the way the schedule always has.
    public void Open(UpdateCheckOrigin origin)
    {
        var u = UpdateChecker.Shared;
        if (!UpdatePromptContent.MayOpen(origin))
        {
            _ = u.Check(manual: false);
            return;
        }
        if (window is null)
        {
            Build();
            u.Changed += Sync;
        }
        _ = u.Check(manual: true);
        // A check already in flight (or an update already on offer) does not change the
        // status, so draw what is there now.
        Sync();
        if (!window!.IsVisible) window.Show();
        window.Activate();
    }

    private void Sync()
    {
        if (window is null) return;
        var u = UpdateChecker.Shared;
        var c = UpdatePromptContent.For(u.Status, u.CurrentVersion);
        if (c is null || c.Equivalent(shown)) return;
        shown = c;
        titleLabel!.Text = c.Title;
        messageLabel!.Text = c.Message;
        spinner!.Visibility = c.Busy ? Visibility.Visible : Visibility.Collapsed;
        spinner.IsIndeterminate = c.Busy;
        buttonRow!.Children.Clear();
        // Two side by side; three do not fit 300 pixels, so they stack, the default on top.
        var stacked = c.Buttons.Count > 2;
        buttonRow.Orientation = stacked ? Orientation.Vertical : Orientation.Horizontal;
        var ordered = c.Buttons.Select((b, i) => (b, i)).ToList();
        if (stacked) ordered.Reverse();
        foreach (var (spec, i) in ordered)
        {
            var b = new Button
            {
                Content = spec.Title,
                IsDefault = i == c.Buttons.Count - 1,
                MinWidth = stacked ? 0 : 110,
                Margin = stacked ? new Thickness(0, 0, 0, 6) : new Thickness(4, 0, 4, 0),
                Padding = new Thickness(10, 4, 10, 4),
                HorizontalAlignment = stacked ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
            };
            var action = spec.Action;
            b.Click += (_, _) => Clicked(action);
            buttonRow.Children.Add(b);
        }
    }

    private void Clicked(UpdatePromptContent.Action action)
    {
        switch (action)
        {
            case UpdatePromptContent.Action.Close:
                window?.Close();
                break;
            case UpdatePromptContent.Action.Install:
                _ = UpdateChecker.Shared.InstallAvailable();
                break;
            case UpdatePromptContent.Action.WhatsNew:
                window?.Close();
                if (ShowWhatsNew is { } show) show();
                else UpdateChecker.Shared.OpenReleasesPage();
                break;
            case UpdatePromptContent.Action.Retry:
                _ = UpdateChecker.Shared.Check(manual: true);
                break;
        }
    }

    private void Build()
    {
        titleLabel = new TextBlock
        {
            FontWeight = FontWeights.Bold,
            FontSize = 13,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        messageLabel = new TextBlock
        {
            FontSize = 11,
            Foreground = SystemColors.GrayTextBrush,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        spinner = new ProgressBar { Height = 4, Margin = new Thickness(20, 0, 20, 16), Visibility = Visibility.Collapsed };
        buttonRow = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
        var stack = new StackPanel { Margin = new Thickness(20, 20, 20, 20) };
        stack.Children.Add(titleLabel);
        stack.Children.Add(messageLabel);
        stack.Children.Add(spinner);
        stack.Children.Add(buttonRow);

        var w = new Window
        {
            Title = "Software Update",
            Width = WindowWidth,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            // An alert, not a document: close is the only caption button it needs.
            WindowStyle = WindowStyle.ToolWindow,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
            Content = stack,
            Background = SystemColors.WindowBrush,
        };
        w.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) w.Close();
        };
        w.Closed += (_, _) =>
        {
            UpdateChecker.Shared.Changed -= Sync;
            window = null;
            shown = null;
        };
        window = w;
    }
}
