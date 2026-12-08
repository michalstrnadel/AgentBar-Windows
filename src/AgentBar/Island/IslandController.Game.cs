using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AgentBar.Core.Games;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Games;
using AgentBar.Surfaces;
using AgentBar.Core.Usage;

namespace AgentBar.Island;

/// Take a break (macOS `IslandController+Game`): the island itself, opened into a game
/// or the Office — not a new surface — and only from a click on ⋯ or the joystick. When
/// it pauses, yields or stops is `IslandHost`'s call; this half owns the view.
public sealed partial class IslandController
{
    private IslandGameView? _game;

    private void BeginBreak(GameChoice? choice)
    {
        if (_host.BeginBreak(choice, GameChoices.Last(GamePrefs.Shared), Now) is { } opened && opened.Choice.IsGame())
            GameChoices.SetLast(GamePrefs.Shared, opened.Choice);
    }

    private void OnBreakChanged(IslandHost.BreakEvent e)
    {
        switch (e)
        {
            case IslandHost.BreakEvent.Open:
                _game?.Stop();
                _game = GameViews.Make(_host.BreakChoice ?? GameChoice.SpaceBugs, GamePrefs.Shared);
                _game.OnClose = () => _host.EndBreak();
                _game.OnWantsKeys = () => _host.GameWantsKeys();
                if (_game is OfficeView office)
                {
                    office.OnPick = OfficePicked;
                    office.Update(Seats(_host.Sessions), RequestLines(), Now);
                }
                break;
            case IslandHost.BreakEvent.Resume: _game?.Resume(); break;
            case IslandHost.BreakEvent.Pause: _game?.Pause(); break;
            case IslandHost.BreakEvent.Yield: _game?.Yield(); break;
            case IslandHost.BreakEvent.Stop:
                _game?.Stop();
                _game = null;
                break;
        }
    }

    /// A desk was clicked. A raised hand closes the office onto the rows, the request
    /// among them — never a focus, which would hand that request back to the terminal.
    /// Any other desk brings its terminal forward.
    private void OfficePicked(Office.Target target)
    {
        var s = _host.Sessions.FirstOrDefault(x => x.Id == target.SessionId);
        if (_host.OfficePicked(target) == IslandHost.OfficeOutcome.Focus && s is not null)
            AgentActions.Shared.Focus(s, System.Array.Empty<Core.Requests.ApprovalRequest>());
    }

    private FrameworkElement GameBody(IslandGameView game)
    {
        if (game.Parent is Panel p) p.Children.Remove(game);
        if (game.Parent is Decorator d) d.Child = null;
        game.Width = IslandGameView.IslandSize.Width;
        game.Height = IslandGameView.IslandSize.Height;
        return game;
    }

    private Dictionary<string, string> RequestLines()
        => _host.Requests.GroupBy(r => r.SessionId).ToDictionary(g => g.Key, g => g.First().Display);

    /// The island's sessions, in its order, as desks.
    private static IReadOnlyList<Office.Seat> Seats(IReadOnlyList<Session> sessions)
    {
        var now = Now;
        return IslandHost.Ordered(sessions).Select(s => new Office.Seat(
            s.Id, s.AgentId, s.Project, s.State.ToMascot(), s.Label, s.Activity, s.Ts,
            s.SubagentCount, s.Signals.Sweating(now), s.Agent.Name,
            s.SubagentDetails.Select(a => SubagentLine.Text(a, now)).ToList())).ToList();
    }
}
