using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AgentBar.Core.Recap;
using AgentBar.Core.Sessions;

namespace AgentBar.Recap;

/// Replay: one turn of a session as a little level, shown in Your Day's window — not a
/// window of its own. It borrows the window's content while it plays (the card and its
/// bar step aside for the replay and its own bar, as on the Mac) and gives the card back
/// the moment Your Day is asked for (`LeaveReplay`, called by `Show` and `ShowYear`).
///
/// Opened only by a click: **Replay Last Turn…** on a row's right-click menu
/// (`ReplayMenu.Items(session)` → `ShowReplay(subject)`), or **Replay the Longest Run…**
/// in Your Day's Share menu (`MoreItems`). No link opens it (CLAUDE.md rule 2: a window
/// the person did not ask for is a window unfolding on its own). Its clock runs only
/// while it plays, and stops when the window closes or is minimised.
public sealed partial class WrapWindow
{
    private ReplayPane? replayPane;
    private object? replayCard;
    private string? replayTitle;

    /// Hangs "Replay the Longest Run…" on the Share menu, once, as soon as the window
    /// type is first touched (a static field's initializer, so no static constructor
    /// is claimed from the other halves of this class). Each item is still only a click.
    private static readonly bool ReplayItemsInstalled = InstallReplayItems();

    private static bool InstallReplayItems()
    {
        var before = MoreItems;
        MoreItems = w => (before?.Invoke(w) ?? Enumerable.Empty<MenuItem>()).Concat(ReplayItems(w));
        return true;
    }

    /// The Share menu's replay rows for the recap on screen (new items every call: a
    /// WPF item has one parent).
    private static IEnumerable<MenuItem> ReplayItems(DayWrap w) =>
        ReplayMenu.Items(w).Select(spec =>
        {
            var item = new MenuItem { Header = spec.Title, IsEnabled = spec.Enabled, ToolTip = spec.Tooltip };
            var subject = spec.Subject;
            item.Click += (_, _) => Shared.ShowReplay(subject);
            return item;
        });

    // MARK: - Entry points (a click, never a link)

    /// The session's last turn, from a row's **Replay Last Turn…**. UI thread.
    public static void ShowReplay(Session s)
    {
        if (ReplayMenu.ItemFor(s) is { } item) Shared.ShowReplay(item.Subject);
    }

    /// A turn by session id — `By` is the moment a Your Day row is about, and the replay
    /// is the turn that had started by then. UI thread.
    public async void ShowReplay(ReplayTurn.Subject subject)
    {
        _ = ReplayItemsInstalled;
        var pane = EnterReplay();
        pane.Loading(subject);
        // AgentBar's own record of the waits only reaches back an hour and only for
        // sessions it still holds; an older turn has no gates rather than made-up ones.
        var segments = subject.By is null
            ? SessionTimeline.Shared.Strip(subject.SessionId)
            : Array.Empty<SessionTimeline.Segment>();
        if (!IsVisible) base.Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        _ = Dispatcher.BeginInvoke(() => pane.Player.Focus(), DispatcherPriority.Input);
        ReplayTurn turn;
        try { turn = await ReplayTurn.LoadAsync(subject); }
        // An unreadable transcript is an empty turn, not a crash.
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { turn = new ReplayTurn(); }
        if (!ReferenceEquals(replayPane, pane) || pane.Subject != subject) return;
        pane.Load(turn, segments);
    }

    /// Puts the card back where the replay was. Called by `Show` and `ShowYear`.
    partial void LeaveReplay()
    {
        if (replayPane is not { } pane) return;
        pane.Player.Stop();
        pane.CancelExport();
        pane.BackToDay -= BackToDay;
        Content = replayCard;
        Title = replayTitle ?? "Your Day";
        replayPane = null;
        replayCard = null;
    }

    private void BackToDay() => Show(WrapRange.Today);

    private ReplayPane EnterReplay()
    {
        if (replayPane is { } current) return current;
        StopClocks();
        replayCard = Content;
        replayTitle = Title;
        var pane = new ReplayPane
        {
            Width = WrapExportPlan.CardWidth,
            Height = WrapExportPlan.CardHeight + WrapExportPlan.BarHeight,
        };
        pane.BackToDay += BackToDay;
        Content = pane;
        Title = "Replay";
        replayPane = pane;
        return pane;
    }

    // MARK: - Verification

    /// The replay pane at `t`, drawn to a PNG without putting it on screen.
    public bool RenderReplayForVerification(Replay r, double t, string path)
    {
        var pane = EnterReplay();
        try
        {
            pane.Show(r, t);
            var size = new Size(WrapExportPlan.CardWidth, WrapExportPlan.CardHeight + WrapExportPlan.BarHeight);
            pane.Measure(size);
            pane.Arrange(new Rect(size));
            pane.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)size.Width * 2, (int)size.Height * 2, 192, 192, PixelFormats.Pbgra32);
            bmp.Render(pane);
            bmp.Freeze();
            WrapExport.SavePng(bmp, path);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            LeaveReplay();
        }
    }
}
