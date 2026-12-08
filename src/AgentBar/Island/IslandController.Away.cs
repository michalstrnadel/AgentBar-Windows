using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AgentBar.Awake;
using AgentBar.Core.Integration;
using AgentBar.Core.Recap;
using AgentBar.Surfaces;

namespace AgentBar.Island;

/// What happened while the person was away (`AwayRecap`), said once on their return:
/// "away · 3 done · 1 waiting" on the pill, and the whole sentence above the rows when
/// they open it (macOS `IslandController+Visibility.tickAwayRecap`). Nothing opens for
/// it: the pill only says it, for 90 seconds or until the panel has been opened and
/// closed again. On unless `awayRecap` is switched off (`AwayWatch.Enabled`).
public sealed partial class IslandController
{
    private readonly AwayWatch _away = new();
    private int _awayTicks;
    private bool _awayShownOpen;

    /// The pill's words while a recap is current, else null.
    private string? AwayPill => _away.Current?.Pill;

    /// Every couple of seconds, not every poll: the idle clock is a Win32 read, and the
    /// recap reads the history and the ledger.
    private void TickAwayRecap()
    {
        _awayTicks++;
        if (_awayTicks % 16 != 0) return;
        if (_awayShownOpen && _host.Current == Core.Surfaces.IslandHost.Mode.Collapsed)
        {
            // Opened and closed again: it has been read.
            _awayShownOpen = false;
            _away.Seen();
            Render();
            return;
        }
        if (!AwayWatch.Enabled(SurfacePrefs.Shared)) return;
        var now = Now;
        var requests = _host.Requests;
        var sessions = _host.Sessions;
        var changed = _away.Tick(InputIdleClock.Seconds(), now, since =>
            AwayRecap.Make(since, now, HistoryStore.Cached(), RecapLedger.Entries(), requests,
                           AwayFailure.From(sessions, since, now)));
        if (changed) Render();
    }

    /// The sentence above the rows, when there is a recap to tell.
    private UIElement? AwayRow()
    {
        if (_away.Current is not { } recap) return null;
        _awayShownOpen = true;
        return new TextBlock
        {
            Text = recap.Sentence(Now),
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
            TextWrapping = TextWrapping.Wrap,
            Width = RowWidth,
            Margin = new Thickness(0, 0, 0, 6),
        };
    }
}
