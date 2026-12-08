using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using AgentBar.Core.Recap;
using Microsoft.Win32;
using Aspect = AgentBar.Core.Recap.ReplayExportPlan.Aspect;
using Shape = AgentBar.Core.Recap.WrapExportPlan.Shape;

namespace AgentBar.Recap;

/// The canvas and its bar: play, scrub, share. Your Day's window shows it in place of
/// the card while a replay plays (`WrapWindow.Replay.cs`), and takes the window back
/// through `BackToDay`.
public sealed class ReplayPane : DockPanel
{
    private const double BarHeight = 60;
    private const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";
    private const string PlayGlyph = "", PauseGlyph = "", ShareGlyph = "";

    public ReplayView Player { get; } = new();
    private readonly Button playButton;
    private readonly Slider slider;
    private readonly TextBlock status;
    private readonly Button shareButton;
    /// While a GIF or a video renders: how far, and the way to stop it.
    private readonly ProgressBar progress;
    private readonly Button cancelButton;
    private readonly DispatcherTimer sayTimer;
    private CancellationTokenSource? export;
    private bool syncing;
    private Window? hooked;

    /// The shape the last clip was saved in, offered again the next time.
    private static Aspect lastAspect = Aspect.Wide;

    /// What is on screen, or loading.
    public ReplayTurn.Subject? Subject { get; private set; }

    /// Off by default, as on the card: a clip you post should not say what the agent
    /// said or name your repositories.
    private bool includeNames;

    /// "Back to Your Day" in the Share menu.
    public event Action? BackToDay;

    public ReplayPane()
    {
        Background = WpfCanvas.Brush(WrapStyle.Paper);
        LastChildFill = true;

        playButton = IconButton(PlayGlyph, ReplayExportPlan.PlayTip);
        playButton.Click += (_, _) => { Player.Toggle(); Sync(); };
        slider = new Slider
        {
            Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center, IsMoveToPointEnabled = true,
            Margin = new Thickness(10, 0, 10, 0),
        };
        System.Windows.Automation.AutomationProperties.SetName(slider, "Moment in the replay");
        slider.ValueChanged += (_, _) => Scrubbed();
        status = new TextBlock
        {
            FontSize = 11, Foreground = WpfCanvas.Brush(WrapStyle.Secondary), TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0), Visibility = Visibility.Collapsed,
        };
        progress = new ProgressBar
        {
            Width = 120, Height = 6, Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 10, 0),
        };
        System.Windows.Automation.AutomationProperties.SetName(progress, "Rendering");
        cancelButton = new Button
        {
            Content = "Cancel", ToolTip = ReplayExportPlan.CancelTip, Padding = new Thickness(10, 3, 10, 3),
            VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 10, 0),
        };
        cancelButton.Click += (_, _) => CancelExport();
        shareButton = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TextBlock { Text = ShareGlyph, FontFamily = new FontFamily(IconFont), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) },
                    new TextBlock { Text = "Share", VerticalAlignment = VerticalAlignment.Center },
                },
            },
            ToolTip = ReplayExportPlan.ShareTip, Padding = new Thickness(10, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center,
        };
        shareButton.Click += (_, _) => ShowShareMenu();

        var bar = new Grid { Height = BarHeight, Margin = new Thickness(16, 0, 16, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Place(bar, playButton, 0);
        Place(bar, slider, 1);
        Place(bar, status, 1);
        Place(bar, progress, 2);
        Place(bar, cancelButton, 3);
        Place(bar, shareButton, 4);

        // The hairline over the bar, inset like the Mac's.
        var foot = new DockPanel();
        var line = new Border { Height = 1, Background = WpfCanvas.Brush(WrapStyle.Hairline), Margin = new Thickness(16, 0, 16, 0) };
        SetDock(line, Dock.Top);
        foot.Children.Add(line);
        foot.Children.Add(bar);
        SetDock(foot, Dock.Bottom);
        Children.Add(foot);
        Children.Add(Player);

        Player.Ticked += Sync;
        Player.CopyRequested += CopyFrame;
        sayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.1) };
        sayTimer.Tick += (_, _) => { sayTimer.Stop(); Say(""); };

        Loaded += (_, _) => Hook(Window.GetWindow(this));
        Unloaded += (_, _) => { Player.Stop(); Hook(null); };
        Sync();
    }

    private static void Place(Grid g, UIElement e, int column)
    {
        Grid.SetColumn(e, column);
        g.Children.Add(e);
    }

    private static Button IconButton(string glyph, string tip) => new()
    {
        Content = glyph, FontFamily = new FontFamily(IconFont), ToolTip = tip, Width = 34, Height = 28,
        VerticalAlignment = VerticalAlignment.Center,
    };

    // MARK: - The window

    /// The clock runs only while someone can see it, and a render nobody can see
    /// finish, or stop, is not left running.
    private void Hook(Window? w)
    {
        if (hooked == w) return;
        if (hooked is not null)
        {
            hooked.Closing -= WindowClosing;
            hooked.StateChanged -= WindowStateChanged;
        }
        hooked = w;
        if (w is null) return;
        w.Closing += WindowClosing;
        w.StateChanged += WindowStateChanged;
    }

    private void WindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        Player.Stop();
        CancelExport();
        Sync();
    }

    private void WindowStateChanged(object? sender, EventArgs e)
    {
        if (hooked?.WindowState != WindowState.Minimized) return;
        Player.Stop();
        Sync();
    }

    // MARK: - Content

    /// A turn is being read for `s`: the canvas says so, and names start off.
    public void Loading(ReplayTurn.Subject s)
    {
        Subject = s;
        includeNames = false;
        Player.Load(null);
        Sync();
    }

    /// The turn arrived: it plays once from the start.
    public void Load(ReplayTurn turn, IReadOnlyList<SessionTimeline.Segment> segments)
    {
        Player.Load(new Replay(turn, segments, Subject?.AgentId ?? "claude", Subject?.Project ?? "", named: true));
        Player.Play(0);
        Sync();
    }

    /// A fixed replay at a fixed moment, for verification.
    public void Show(Replay r, double t)
    {
        Player.Load(r);
        Player.Seek(t);
        Sync();
    }

    private void Sync()
    {
        syncing = true;
        try
        {
            playButton.Content = Player.IsPlaying ? PauseGlyph : PlayGlyph;
            System.Windows.Automation.AutomationProperties.SetName(playButton, Player.IsPlaying ? "Pause" : "Play");
            playButton.IsEnabled = Player.Replay is not null;
            slider.IsEnabled = Player.Replay is not null;
            slider.Value = Player.Replay is { } r ? Player.T / Math.Max(0.01, r.Duration) : 0;
        }
        finally { syncing = false; }
    }

    private void Scrubbed()
    {
        if (syncing || Player.Replay is not { } r) return;
        Player.Stop();
        Player.Seek(slider.Value * r.Duration);
        Sync();
    }

    // MARK: - Share

    private Replay? Exported
    {
        get
        {
            if (Player.Replay is not { } r) { Say(ReplayExportPlan.StillReading); return null; }
            return includeNames ? r : r.ShareSafe();
        }
    }

    private void ShowShareMenu()
    {
        var menu = new ContextMenu { PlacementTarget = shareButton, Placement = PlacementMode.Top };
        foreach (var row in ReplayExportPlan.ShareMenu())
        {
            if (row.Action == ReplayExportPlan.ShareAction.Separator) { menu.Items.Add(new Separator()); continue; }
            var item = new MenuItem { Header = row.Title };
            switch (row.Action)
            {
                case ReplayExportPlan.ShareAction.Share:
                    // Windows' share sheet needs WinRT (DataTransferManager), which this
                    // app does not carry: Share… puts the moment on the clipboard.
                    item.ToolTip = "Copy this moment as an image, to paste anywhere";
                    item.Click += (_, _) => CopyFrame();
                    break;
                case ReplayExportPlan.ShareAction.SaveImage:
                    item.Click += (_, _) => SaveImage(Shape.Story);
                    break;
                case ReplayExportPlan.ShareAction.SaveSquareImage:
                    item.Click += (_, _) => SaveImage(Shape.Square);
                    break;
                case ReplayExportPlan.ShareAction.SaveGif:
                    item.Click += (_, _) => SaveGif();
                    break;
                case ReplayExportPlan.ShareAction.SaveVideo:
                    item.Click += (_, _) => SaveVideo();
                    break;
                case ReplayExportPlan.ShareAction.IncludeNames:
                    item.IsCheckable = true;
                    item.IsChecked = includeNames;
                    item.ToolTip = ReplayExportPlan.NamesTip;
                    item.Click += (_, _) => includeNames = !includeNames;
                    break;
                case ReplayExportPlan.ShareAction.BackToDay:
                    item.Click += (_, _) => BackToDay?.Invoke();
                    break;
            }
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void CopyFrame()
    {
        if (Exported is not { } r) return;
        var bmp = ReplayExport.Frame(r, Player.T, Shape.Story);
        Say(WrapExport.Copy(bmp, ReplayExportPlan.Spoken(r)) ? ReplayExportPlan.Copied : "The clipboard is busy — try again.");
    }

    private void SaveImage(Shape shape)
    {
        if (Exported is not { } r) return;
        Player.Stop();
        Sync();
        var t = Player.T;
        var path = WrapExport.AskWhere(Window.GetWindow(this),
                                       FileName("png", shape == Shape.Square ? WrapExportPlan.SquareSuffix : ""));
        if (path is null) return;
        try
        {
            WrapExport.SavePng(ReplayExport.Frame(r, t, shape), path);
            Say(WrapExportPlan.Saved(Path.GetFileName(path)));
            WrapExport.Reveal(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Say(WrapExportPlan.NotSaved(e.Message));
        }
    }

    private void SaveVideo()
    {
        if (Exported is not { } r) return;
        SaveClip("mp4", "video", (path, aspect, p, ct) => ReplayExport.WriteMp4Async(r, path, aspect, p, ct));
    }

    private void SaveGif()
    {
        if (Exported is not { } r) return;
        SaveClip("gif", "GIF", (path, aspect, p, ct) => ReplayExport.WriteGifAsync(r, path, aspect, progress: p, ct: ct));
    }

    /// The clip, in the shape picked in the save dialog, rendered with its progress in
    /// the bar and a Cancel beside it. Done, the file is shown in Explorer, as every
    /// other save here is; cancelled, nothing was written.
    private async void SaveClip(string ext, string what, Func<string, Aspect, IProgress<double>, CancellationToken, Task> work)
    {
        if (export is not null) return;
        Player.Stop();
        Sync();
        if (AspectPicker.Ask(Window.GetWindow(this), ext, lastAspect, a => FileName(ext, ReplayExportPlan.Suffix(a)))
            is not { } choice) return;
        lastAspect = choice.Aspect;
        var cts = new CancellationTokenSource();
        SetExporting(cts);
        Say(WrapExportPlan.Progress(what, 0), hold: false);
        var report = new Progress<double>(p =>
        {
            if (export != cts) return;
            progress.Value = p;
            Say(WrapExportPlan.Progress(what, p), hold: false);
        });
        try
        {
            await work(choice.Path, choice.Aspect, report, cts.Token);
            if (export == cts) SetExporting(null);
            Say(WrapExportPlan.Saved(Path.GetFileName(choice.Path)));
            WrapExport.Reveal(choice.Path);
        }
        catch (OperationCanceledException)
        {
            if (export == cts) SetExporting(null);
            Say(ReplayExportPlan.Cancelled);
        }
        catch (Exception e) when (e is RecapEncoderException or IOException or UnauthorizedAccessException)
        {
            if (export == cts) SetExporting(null);
            Say(cts.IsCancellationRequested ? ReplayExportPlan.Cancelled : WrapExportPlan.NotSaved(e.Message));
        }
        finally
        {
            cts.Dispose();
        }
    }

    /// Stops a GIF or a video mid-render. Also called when the window closes and when
    /// Your Day takes the window back.
    public void CancelExport()
    {
        if (export is not { } e) return;
        try { e.Cancel(); } catch (ObjectDisposedException) { }
        SetExporting(null);
        Say(ReplayExportPlan.Cancelled);
    }

    private void SetExporting(CancellationTokenSource? e)
    {
        export = e;
        var busy = e is not null;
        progress.Value = 0;
        progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        cancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        shareButton.IsEnabled = !busy;
    }

    private string FileName(string ext, string suffix = "") =>
        ReplayExportPlan.FileName(Player.Replay?.Level.RealStart ?? Core.Sessions.Session.UnixNow(), ext, suffix);

    /// A line in place of the scrubber; it gives the scrubber back after a while.
    private void Say(string s, bool hold = true)
    {
        status.Text = s;
        status.Visibility = s.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        slider.Visibility = s.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        sayTimer.Stop();
        if (hold && s.Length > 0) sayTimer.Start();
    }
}

/// The clip's shape, picked in the save dialog itself: Windows' file dialog has no
/// accessory view, so the two shapes are its "Save as type" rows (16:9 / 9:16), and
/// the name follows the shape unless the person typed their own.
internal static class AspectPicker
{
    public static (string Path, Aspect Aspect)? Ask(Window? owner, string ext, Aspect selected, Func<Aspect, string> nameFor)
    {
        var kind = ext == "mp4" ? "MPEG-4 video" : ext == "gif" ? "GIF animation" : ext.ToUpperInvariant();
        var dialog = new SaveFileDialog
        {
            FileName = nameFor(selected),
            DefaultExt = "." + ext,
            AddExtension = true,
            Filter = string.Join("|", ReplayExportPlan.Aspects.Select(a => $"{kind}, {ReplayExportPlan.Title(a)} (*.{ext})|*.{ext}")),
            FilterIndex = ReplayExportPlan.Aspects.ToList().IndexOf(selected) + 1,
            OverwritePrompt = true,
            InitialDirectory = WrapExport.DefaultFolder(),
        };
        if (dialog.ShowDialog(owner) != true) return null;
        var index = Math.Clamp(dialog.FilterIndex - 1, 0, ReplayExportPlan.Aspects.Count - 1);
        var aspect = ReplayExportPlan.Aspects[index];
        var path = dialog.FileName;
        // The name follows the shape when it is still one this offered — and only onto
        // a name that is free, since the dialog asked about overwriting the other one.
        var name = Path.GetFileName(path);
        if (ReplayExportPlan.Aspects.Any(a => a != aspect && name == nameFor(a)))
        {
            var renamed = Path.Combine(Path.GetDirectoryName(path) ?? "", nameFor(aspect));
            if (!File.Exists(renamed)) path = renamed;
        }
        return (path, aspect);
    }
}
