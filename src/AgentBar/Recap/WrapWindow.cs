using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using AgentBar.Core.Recap;
using Shape = AgentBar.Core.Recap.WrapExportPlan.Shape;

namespace AgentBar.Recap;

/// Your Day: the recap, as one card in a small window of its own.
///
/// A window the person opens — from **Your Day…** in the tray menu or an
/// `agentbar://day|week|month` link — and nothing else ever does: a recap nobody asked
/// for would be a window unfolding on its own (CLAUDE.md rule 2). The card builds once
/// when it opens and then holds still; its clock runs only for those two seconds.
///
/// **Year** is AgentBar Wrapped: the same window, a run of slides instead of one card,
/// played once from the click or `agentbar://year` link that opened it. That half lives
/// in `WrapWindow.Wrapped.cs` and plugs into the `Year…` partial methods below; a
/// replay (`WrapWindow.Replay.cs`) plugs into `LeaveReplay`, `MoreItems` and
/// `ShowPane` / `ClosePane`. Without them the window still builds: the year says it is
/// not here yet, and the Share menu has no replay row.
///
/// Closing the window really closes it; `Shared` builds a new one next time, so a hidden
/// window never keeps a clock or a render alive.
public sealed partial class WrapWindow : Window
{
    private static WrapWindow? shared;

    /// The one Your Day window, built if it was not yet. UI thread.
    public static WrapWindow Shared => shared ??= new WrapWindow();

    /// Whether the window is open right now (without building it).
    public static bool IsOpen => shared is { IsVisible: true };

    /// The decision ledger's rows, mapped to `LedgerEntry` by the host — the ledger is
    /// not this unit's. Called off the UI thread on every reload. Default: none.
    public static Func<IReadOnlyList<LedgerEntry>> LedgerSource { get; set; } = () => Array.Empty<LedgerEntry>();

    /// The ledger's verification stamp for `[start, end]`, when the host has one.
    public static Func<double, double, LedgerStamp?>? StampSource { get; set; }

    /// More rows for the Share menu, built from the recap on screen — the hook a later
    /// feature (a Replay of the longest run, `DayWrap.Longest`) hangs its items on
    /// without this window knowing what they do. Each is still only a click the person
    /// makes; nothing here opens on its own. Return new items each call (a WPF item has
    /// one parent).
    public static Func<DayWrap, IEnumerable<MenuItem>>? MoreItems { get; set; }

    /// Off by default: a card you post should not name your private repositories. Kept
    /// for as long as the app runs, like the Mac's.
    private static bool includeNames;

    private readonly Grid root;
    private readonly Grid cardArea;
    private readonly WrapCardView player;
    private readonly Border paneHost;
    private readonly RadioButton[] segments;
    private readonly TextBlock status;
    private readonly Button copyButton;
    private readonly Button shareButton;
    private bool selecting;
    private int loading;
    private bool busy;
    private CancellationTokenSource? saving;

    /// Wrapped is on screen rather than a day, a week or a month.
    public bool ShowingYear { get; private set; }

    public WrapRange Range { get; private set; } = WrapRange.Today;

    /// The recap on the card (the placeholder until it has been added up).
    public DayWrap Wrap => player.Wrap;

    /// The card's view, for a mode that wants to draw over or beside it.
    public WrapCardView Card => player;

    /// What `ShowPane` put over the card, if anything.
    public FrameworkElement? Pane { get; private set; }

    public bool IncludeNames
    {
        get => includeNames;
        set => includeNames = value;
    }

    private WrapWindow()
    {
        Title = "Your Day";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = WpfCanvas.Brush(WrapStyle.Paper);
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

        player = new WrapCardView();
        paneHost = new Border { Visibility = Visibility.Collapsed, Background = WpfCanvas.Brush(WrapStyle.Paper) };
        cardArea = new Grid { Width = WrapExportPlan.CardWidth, Height = WrapExportPlan.CardHeight };
        cardArea.Children.Add(player);
        cardArea.Children.Add(paneHost);

        // The bar: which recap on the left, what to do with it on the right — two
        // buttons, with every way out of the window behind the second.
        var segmentStyle = Styles.Segment;
        segments = WrapExportPlan.Segments.Select((title, i) =>
        {
            var b = new RadioButton { Content = title, GroupName = "WrapRange", Style = segmentStyle };
            if (WrapExportPlan.SegmentTips.TryGetValue(i, out var tip)) b.ToolTip = tip;
            var index = i;
            b.Checked += (_, _) => RangeChanged(index);
            return b;
        }).ToArray();
        var segmented = new Border
        {
            Background = WpfCanvas.Brush(Argb.Hex(0xEAE6DE)),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Row(segments),
        };

        copyButton = new Button { Content = "Copy", Style = Styles.Button, ToolTip = WrapExportPlan.CopyTip };
        copyButton.Click += (_, _) => CopyCard();
        var shareLabel = new StackPanel { Orientation = Orientation.Horizontal };
        shareLabel.Children.Add(new TextBlock
        {
            Text = "", // Share
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 12,
            Margin = new Thickness(0, 1, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        shareLabel.Children.Add(new TextBlock { Text = "Share", VerticalAlignment = VerticalAlignment.Center });
        shareButton = new Button { Content = shareLabel, Style = Styles.Button, ToolTip = WrapExportPlan.ShareTip };
        shareButton.Click += (_, _) => ShowShareMenu();

        status = new TextBlock
        {
            FontSize = 11.5,
            Foreground = WpfCanvas.Brush(WrapStyle.Secondary),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 8, 0),
        };

        var bar = new Grid { Height = WrapExportPlan.BarHeight, Margin = new Thickness(16, 0, 16, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Place(bar, segmented, 0);
        Place(bar, status, 1);
        copyButton.Margin = new Thickness(0, 0, 8, 0);
        Place(bar, copyButton, 2);
        Place(bar, shareButton, 3);

        // A hairline between the card and the bar, the card's own.
        var line = new Rectangle
        {
            Height = 1,
            Fill = WpfCanvas.Brush(WrapStyle.Hairline),
            Margin = new Thickness(16, 0, 16, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };

        root = new Grid { Background = WpfCanvas.Brush(WrapStyle.Paper) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(WrapExportPlan.CardHeight) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(WrapExportPlan.BarHeight) });
        Grid.SetRow(cardArea, 0);
        Grid.SetRow(bar, 1);
        Grid.SetRow(line, 1);
        root.Children.Add(cardArea);
        root.Children.Add(bar);
        root.Children.Add(line);
        Content = root;

        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, e) => { CopyCard(); e.Handled = true; }));
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) StopClocks();
        };
        Closed += (_, _) =>
        {
            StopClocks();
            saving?.Cancel();
            if (shared == this) shared = null;
        };

        Select(0);
        // Whether this PC can write an MP4 is known before anyone asks to save one.
        _ = RecapEncoder.ProbeMp4Async();
    }

    // MARK: - Entry points (a click or a link, never a schedule)

    /// Your Day for `range`, brought forward.
    public void Show(WrapRange range)
    {
        LeaveReplay(); // WrapWindow.Replay.cs
        Range = range;
        ShowingYear = false;
        Select(WrapExportPlan.Segment(range));
        Reload();
        Present();
    }

    /// AgentBar Wrapped: this year, as far as the record goes (WrapWindow.Wrapped.cs).
    public void ShowYear()
    {
        LeaveReplay(); // WrapWindow.Replay.cs
        ShowingYear = true;
        Select(WrapExportPlan.Segments.Count - 1);
        Reload();
        Present();
    }

    /// **Your Day…** in a menu.
    public static void OpenFromMenu() => Shared.Show(WrapRange.Today);

    /// An `agentbar://day|week|month|year` link's host: true when it named a recap.
    /// A link only opens the window; it never saves, copies or shares anything.
    public static bool OpenFromLink(string host)
    {
        if (string.Equals(host, "year", StringComparison.OrdinalIgnoreCase))
        {
            Shared.ShowYear();
            return true;
        }
        if (WrapRanges.FromLinkHost(host.ToLowerInvariant()) is not { } range) return false;
        Shared.Show(range);
        return true;
    }

    private void Present()
    {
        if (!IsVisible) base.Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Dispatcher.BeginInvoke(() =>
        {
            if (Pane is { Focusable: true } pane) pane.Focus();
            else player.Focus();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    // MARK: - Hooks for Wrapped (WrapWindow.Wrapped.cs) and Replay (WrapWindow.Replay.cs)

    /// Replay: leave the replay, if one is playing, before the window shows a recap.
    partial void LeaveReplay();

    /// Wrapped: put the year on screen (`ShowPane`) and start adding it up. `ticket` is
    /// this load's; check `IsCurrent(ticket)` before showing what came back. Set
    /// `handled` — otherwise the window says the year is not here yet.
    partial void YearReload(int ticket, ref bool handled);

    /// Wrapped: stop its clock (the window closed, minimised, or left the year).
    partial void YearStop();

    /// Wrapped: whether the year is still being added up (nothing leaves until it is).
    partial void YearPending(ref bool pending);

    /// Wrapped: the card that Copy and Share… take while the year is on screen.
    partial void YearCard(ref BitmapSource? card);

    /// Wrapped: the words copied with that card.
    partial void YearText(ref string? text);

    /// Wrapped: "AgentBar Wrapped 2026.png" (`WrapExportPlan.WrappedFileName`).
    partial void YearFileName(string ext, string suffix, ref string? name);

    /// A Share row another unit answers: Wrapped takes `SaveWrappedCard`,
    /// `SaveWrappedVideo` and `SaveArena` (the Agent Arena for the year, or for `Range`
    /// on a day, a week or a month). Set `handled` once it has.
    partial void ShareRow(WrapExportPlan.ShareAction action, ref bool handled);

    /// Whether a load started with `ticket` is still the one the window wants.
    public bool IsCurrent(int ticket) => ticket == loading;

    /// Puts `pane` over the card (Wrapped's slides, a replay), in the card's 405 × 720.
    public void ShowPane(FrameworkElement pane)
    {
        if (!ReferenceEquals(Pane, pane))
        {
            paneHost.Child = null;
            if (pane.Parent is Border old) old.Child = null;
            paneHost.Child = pane;
            Pane = pane;
        }
        player.Stop();
        player.Visibility = Visibility.Hidden;
        paneHost.Visibility = Visibility.Visible;
        if (IsVisible && pane.Focusable) pane.Focus();
    }

    /// Takes the pane away and shows the card again.
    public void ClosePane()
    {
        paneHost.Child = null;
        paneHost.Visibility = Visibility.Collapsed;
        Pane = null;
        player.Visibility = Visibility.Visible;
        if (IsVisible) player.Focus();
    }

    // MARK: - Loading

    /// The recap is read off the UI thread — the transcripts behind the agent time can
    /// be megabytes — and the card builds once it is in.
    private void Reload()
    {
        var ticket = ++loading;
        Say("");
        if (ShowingYear)
        {
            player.Stop();
            var handled = false;
            YearReload(ticket, ref handled);
            if (!handled)
                ShowPane(new TextBlock
                {
                    Text = "AgentBar Wrapped is not in this build yet.",
                    Foreground = WpfCanvas.Brush(WrapStyle.Secondary),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 14,
                });
            return;
        }
        YearStop();
        if (Pane is not null) ClosePane();
        var range = Range;
        player.Load(DayWrap.Placeholder(range));
        player.Finish();
        _ = LoadAsync(ticket, range);
    }

    private async Task LoadAsync(int ticket, WrapRange range)
    {
        DayWrap wrap;
        try
        {
            var ledger = LedgerSource;
            var stamp = StampSource;
            wrap = await Task.Run(() => DayWrap.Load(range, ledger(), stamp));
        }
        catch (Exception e)
        {
            if (IsCurrent(ticket)) Say($"Could not add it up: {e.Message}");
            return;
        }
        if (!IsCurrent(ticket) || ShowingYear) return;
        player.Load(wrap);
        if (IsVisible && WindowState != WindowState.Minimized) player.Build();
        else player.Finish();
    }

    private void Select(int index)
    {
        selecting = true;
        try { segments[Math.Clamp(index, 0, segments.Length - 1)].IsChecked = true; }
        finally { selecting = false; }
    }

    private void RangeChanged(int index)
    {
        if (selecting) return;
        ShowingYear = index == WrapExportPlan.Segments.Count - 1;
        if (!ShowingYear) Range = WrapExportPlan.RangeOf(index) ?? WrapRange.Today;
        Reload();
        if (Pane is { Focusable: true } pane) pane.Focus();
        else player.Focus();
    }

    private void StopClocks()
    {
        player.Stop();
        YearStop();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    // MARK: - The Share menu

    /// Everything that takes the card somewhere, in one menu.
    private void ShowShareMenu()
    {
        var more = !ShowingYear && MoreItems is { } f ? f(player.Wrap).ToList() : new List<MenuItem>();
        var menu = new ContextMenu { PlacementTarget = shareButton, Placement = PlacementMode.Bottom };
        foreach (var row in WrapExportPlan.ShareMenu(ShowingYear, more.Count > 0))
        {
            switch (row.Action)
            {
                case WrapExportPlan.ShareAction.Separator:
                    menu.Items.Add(new Separator());
                    break;
                case WrapExportPlan.ShareAction.More:
                    foreach (var item in more)
                    {
                        if (item.Parent is ItemsControl owner) owner.Items.Remove(item);
                        menu.Items.Add(item);
                    }
                    break;
                case WrapExportPlan.ShareAction.IncludeNames:
                {
                    var names = new MenuItem
                    {
                        Header = row.Title,
                        IsCheckable = true,
                        IsChecked = IncludeNames,
                        ToolTip = WrapExportPlan.NamesTip,
                    };
                    names.Click += (_, _) => IncludeNames = names.IsChecked;
                    menu.Items.Add(names);
                    break;
                }
                default:
                {
                    var action = row.Action;
                    var item = new MenuItem { Header = row.Title, IsEnabled = !busy };
                    item.Click += (_, _) => Run(action);
                    menu.Items.Add(item);
                    break;
                }
            }
        }
        menu.IsOpen = true;
    }

    private void Run(WrapExportPlan.ShareAction action)
    {
        var handled = false;
        ShareRow(action, ref handled);
        if (handled) return;
        switch (action)
        {
            case WrapExportPlan.ShareAction.Share: ShareCard(); break;
            case WrapExportPlan.ShareAction.SaveImage: SaveImage(Shape.Story); break;
            case WrapExportPlan.ShareAction.SaveSquareImage: SaveImage(Shape.Square); break;
            case WrapExportPlan.ShareAction.SaveVideo: _ = SaveVideo(); break;
            case WrapExportPlan.ShareAction.SaveGif: SaveGif(); break;
            case WrapExportPlan.ShareAction.SaveReceipt: SaveReceipt(); break;
            case WrapExportPlan.ShareAction.CopyReceipt: CopyReceipt(); break;
            default: Say("That is not in this build yet."); break;
        }
    }

    // MARK: - Export

    /// Nothing leaves the PC before the numbers are in: a copied placeholder would be a
    /// recap of nothing.
    public bool Ready()
    {
        var pending = player.Wrap.Pending;
        if (ShowingYear)
        {
            pending = false;
            YearPending(ref pending);
        }
        if (pending) Say(WrapExportPlan.StillAddingUp);
        return !pending;
    }

    /// The recap as it leaves the PC: without project names and tasks unless the box
    /// says otherwise. Only after `Ready()`.
    public DayWrap Exported => WrapExportPlan.Exported(player.Wrap, IncludeNames) ?? player.Wrap.ShareSafe();

    /// The card on screen as a bitmap: Your Day's, or Wrapped's summary.
    private BitmapSource? CurrentCard()
    {
        if (!ShowingYear) return WrapExport.Card(Exported, Shape.Story);
        BitmapSource? card = null;
        YearCard(ref card);
        return card;
    }

    private void CopyCard()
    {
        if (busy || !Ready()) return;
        BitmapSource? card;
        try { card = CurrentCard(); }
        catch (Exception e) { Say(WrapExportPlan.NotSaved(e.Message)); return; }
        if (card is null) return;
        string? text = null;
        if (ShowingYear) YearText(ref text);
        else text = WrapExport.Text(Exported);
        Say(WrapExport.Copy(card, text) ? WrapExportPlan.CardCopied : "The clipboard is busy — try again.");
    }

    /// Windows' Share sheet needs WinRT, which this app does not link: the card is
    /// written to a temporary PNG, copied, and shown in Explorer, from where it drags
    /// into anything.
    private void ShareCard()
    {
        if (busy || !Ready()) return;
        try
        {
            if (CurrentCard() is not { } card) return;
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AgentBar");
            Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, FileName("png"));
            WrapExport.SavePng(card, path);
            string? text = null;
            if (ShowingYear) YearText(ref text);
            else text = WrapExport.Text(Exported);
            WrapExport.Copy(card, text);
            WrapExport.Reveal(path);
            Say("Card copied — paste it, or drag the file anywhere.");
        }
        catch (Exception e)
        {
            Say(WrapExportPlan.NotSaved(e.Message));
        }
    }

    private void SaveImage(Shape shape)
    {
        if (busy || !Ready()) return;
        var wrap = Exported;
        _ = SaveAsync(FileName("png", shape == Shape.Square ? WrapExportPlan.SquareSuffix : ""), null,
                      (path, _, _) => { WrapExport.SavePng(WrapExport.Card(wrap, shape), path); return Task.CompletedTask; });
    }

    private void SaveReceipt()
    {
        if (busy || !Ready()) return;
        var wrap = Exported;
        _ = SaveAsync(FileName("png", WrapExportPlan.ReceiptSuffix), null,
                      (path, _, _) => { WrapExport.SavePng(WrapExport.Receipt(wrap), path); return Task.CompletedTask; });
    }

    private void CopyReceipt()
    {
        if (busy || !Ready()) return;
        try
        {
            Say(WrapExport.Copy(WrapExport.Receipt(Exported)) ? WrapExportPlan.ReceiptCopied : "The clipboard is busy — try again.");
        }
        catch (Exception e) { Say(WrapExportPlan.NotSaved(e.Message)); }
    }

    /// The MP4 — or, on a Windows without an H.264 encoder (an N edition without the
    /// Media Feature Pack), the GIF, saying why.
    private async Task SaveVideo()
    {
        if (busy || !Ready()) return;
        var wrap = Exported;
        if (!await RecapEncoder.ProbeMp4Async())
        {
            await SaveAsync(FileName("gif"), "GIF", (path, p, ct) => WrapExport.WriteGifAsync(wrap, path, Shape.Story, p, ct),
                            note: $"no MP4 here: {RecapEncoder.Mp4UnavailableReason ?? "no H.264 encoder"}");
            return;
        }
        await SaveAsync(FileName("mp4"), "video", (path, p, ct) => WrapExport.WriteMp4Async(wrap, path, Shape.Story, p, ct));
    }

    private void SaveGif()
    {
        if (busy || !Ready()) return;
        var wrap = Exported;
        _ = SaveAsync(FileName("gif"), "GIF", (path, p, ct) => WrapExport.WriteGifAsync(wrap, path, Shape.Story, p, ct));
    }

    /// "AgentBar day 2026-10-07.png", or Wrapped's name while the year is on screen.
    public string FileName(string ext, string suffix = "")
    {
        if (ShowingYear)
        {
            string? name = null;
            YearFileName(ext, suffix, ref name);
            if (name is not null) return name;
        }
        return WrapExportPlan.FileName(player.Wrap, ext, suffix);
    }

    /// A save dialog, then the work, then what happened. `what` names the progress
    /// ("video" → "Rendering video… 40 %"); null shows only "Rendering…". `work` runs on
    /// the UI thread (it draws) and awaits whatever it hands off. The saved file is shown
    /// in Explorer, as the Mac shows it in the Finder.
    public async Task SaveAsync(string name, string? what, Func<string, IProgress<double>, CancellationToken, Task> work,
                                string? note = null)
    {
        if (busy) return;
        var path = WrapExport.AskWhere(this, name);
        if (path is null) return;
        SetBusy(true);
        Say(WrapExportPlan.Rendering);
        var cts = new CancellationTokenSource();
        saving = cts;
        var progress = new Progress<double>(p =>
        {
            if (what is not null && busy) Say(WrapExportPlan.Progress(what, p));
        });
        try
        {
            // Let "Rendering…" reach the screen before a still card takes the thread.
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            await work(path, progress, cts.Token);
            var file = System.IO.Path.GetFileName(path);
            var gif = System.IO.Path.ChangeExtension(path, "gif");
            var both = ShowingYear && string.Equals(System.IO.Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase)
                       && File.Exists(gif);
            var said = WrapExportPlan.Saved(file, both ? System.IO.Path.GetFileName(gif) : null);
            Say(note is null ? said : $"{said} ({note})");
            WrapExport.Reveal(path);
        }
        catch (OperationCanceledException)
        {
            Say(WrapExportPlan.NotSaved("cancelled"));
        }
        catch (Exception e)
        {
            Say(WrapExportPlan.NotSaved(e.Message));
        }
        finally
        {
            if (ReferenceEquals(saving, cts)) saving = null;
            cts.Dispose();
            SetBusy(false);
        }
    }

    public void Say(string s) => status.Text = s;

    private void SetBusy(bool on)
    {
        busy = on;
        copyButton.IsEnabled = !on;
        shareButton.IsEnabled = !on;
    }

    // MARK: - Verification

    /// The window with its card finished, drawn to a PNG without putting it on screen.
    public bool RenderForVerification(DayWrap wrap, string path)
    {
        try
        {
            if (Pane is not null) ClosePane();
            player.Load(wrap);
            player.Finish();
            var size = new Size(WrapExportPlan.CardWidth, WrapExportPlan.CardHeight + WrapExportPlan.BarHeight);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)size.Width * 2, (int)size.Height * 2, 192, 192, PixelFormats.Pbgra32);
            bmp.Render(root);
            bmp.Freeze();
            WrapExport.SavePng(bmp, path);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // MARK: - Layout helpers

    private static StackPanel Row(IEnumerable<UIElement> children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    private static void Place(Grid g, UIElement e, int column)
    {
        Grid.SetColumn(e, column);
        g.Children.Add(e);
    }

    /// Paper and ink, flat: no gradients, no glows, no shadows. A hairline border, a
    /// slightly darker fill on hover and press, ink around whatever has the keyboard.
    private static class Styles
    {
        private const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" "
                                  + "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

        public static readonly Style Segment = (Style)XamlReader.Parse($$"""
            <Style {{Ns}} TargetType="RadioButton">
              <Setter Property="Foreground" Value="#6E6E73"/>
              <Setter Property="FontSize" Value="12"/>
              <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="RadioButton">
                    <Border x:Name="b" Background="Transparent" BorderBrush="Transparent" BorderThickness="1"
                            CornerRadius="5" Padding="11,3,11,4" MinWidth="44">
                      <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property="IsMouseOver" Value="True">
                        <Setter TargetName="b" Property="Background" Value="#F2EFE9"/>
                      </Trigger>
                      <Trigger Property="IsChecked" Value="True">
                        <Setter TargetName="b" Property="Background" Value="#FFFFFF"/>
                        <Setter Property="Foreground" Value="#1D1D1F"/>
                        <Setter Property="FontWeight" Value="SemiBold"/>
                      </Trigger>
                      <Trigger Property="IsKeyboardFocused" Value="True">
                        <Setter TargetName="b" Property="BorderBrush" Value="#1D1D1F"/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """);

        public static readonly Style Button = (Style)XamlReader.Parse($$"""
            <Style {{Ns}} TargetType="Button">
              <Setter Property="Foreground" Value="#1D1D1F"/>
              <Setter Property="FontSize" Value="12"/>
              <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
              <Setter Property="VerticalAlignment" Value="Center"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="Button">
                    <Border x:Name="b" Background="#FFFFFF" BorderBrush="#E2DED6" BorderThickness="1"
                            CornerRadius="6" Padding="12,4,12,5">
                      <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property="IsMouseOver" Value="True">
                        <Setter TargetName="b" Property="Background" Value="#F2EFE9"/>
                      </Trigger>
                      <Trigger Property="IsPressed" Value="True">
                        <Setter TargetName="b" Property="Background" Value="#E2DED6"/>
                      </Trigger>
                      <Trigger Property="IsKeyboardFocused" Value="True">
                        <Setter TargetName="b" Property="BorderBrush" Value="#1D1D1F"/>
                      </Trigger>
                      <Trigger Property="IsEnabled" Value="False">
                        <Setter TargetName="b" Property="Opacity" Value="0.5"/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """);
    }
}
