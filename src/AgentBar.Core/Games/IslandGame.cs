using System.Globalization;

namespace AgentBar.Core.Games;

/// What the island needs from a game it opens into: a view of the island's size
/// that runs a clock only while it is played, can be paused and stopped, and says
/// when it wants to close or wants the keys back. Both games — Space Bugs and Bug
/// Hunt — and the office are one of these; the island's rules for them (opened on a
/// click, stepping aside for work) are the same.
///
/// The rules, from CLAUDE.md rule 2, that every implementation keeps:
/// - it takes the keyboard, and gives it back on Esc or Close (`OnClose`);
/// - it pauses the moment its window loses the keyboard (`Pause`);
/// - it steps aside the instant something new waits on the person (`Yield`, which
///   the host calls; `BreakGame.Yields` / `Office.Yields` decide when);
/// - closed, paused or yielded, its clock does not run (`GameClock`).
///
/// Platform-neutral so the host (the island) can be written against it; the WPF
/// views in AgentBar.Games implement it.
public interface IIslandGame
{
    int Score { get; }
    /// Esc, or the view's Close: the island takes it from here.
    Action? OnClose { get; set; }
    /// The view was clicked while paused: it wants the keyboard back.
    Action? OnWantsKeys { get; set; }
    void Resume();
    void Pause();
    /// Something new waits on the person: hold still and let the island show it.
    /// Different from `Pause` only in who asked; the clock stops all the same.
    void Yield();
    void Stop();
}

/// The one clock rule all three share, as a value so it can be tested: time passes
/// only while `Running`. A frame callback asks `Advance(now)` for its dt; closed,
/// paused or yielded, the answer is 0, and the first frame after a resume starts
/// from the resume, not from when it stopped — so a laptop waking, or a break put
/// aside for an hour, never arrives as one enormous step.
public sealed class GameClock
{
    public enum State { Closed, Running, Paused, Yielded }

    public State Current { get; private set; } = State.Closed;
    private double? _last;

    public bool IsRunning => Current == State.Running;

    public void Resume(double now) { Current = State.Running; _last = now; }
    public void Pause() { if (Current == State.Running) Current = State.Paused; _last = null; }
    public void Yield() { if (Current != State.Closed) Current = State.Yielded; _last = null; }
    public void Stop() { Current = State.Closed; _last = null; }

    /// Seconds since the last frame while running; 0 otherwise.
    public double Advance(double now)
    {
        if (Current != State.Running) return 0;
        var dt = _last is { } l ? Math.Max(0, now - l) : 0;
        _last = now;
        return dt;
    }
}

/// What a game asks the sound player for; `BreakGameView` and `HuntGameView` raise
/// these and whoever owns sound (SoundCenter on macOS) plays them.
public enum GameSound { Over, Lost, Token, Hit, Perfect, RoundClear, Fall, FlyAway, Laugh, Retrieve, Thump, Shot }

/// What the island can open into for a break, in the order the picker lists them:
/// the two games, and the office (`Office`) — no game, no score, but opened and
/// closed by the same rules.
public enum GameChoice { SpaceBugs, BugHunt, Office }

public static class GameChoices
{
    public static readonly IReadOnlyList<GameChoice> All = new[] { GameChoice.SpaceBugs, GameChoice.BugHunt, GameChoice.Office };

    /// The value stored for it ("space", "hunt", "office"), as on macOS.
    public static string RawValue(this GameChoice c) => c switch
    {
        GameChoice.SpaceBugs => "space",
        GameChoice.BugHunt => "hunt",
        _ => "office",
    };

    public static GameChoice? FromRawValue(string? raw) => raw switch
    {
        "space" => GameChoice.SpaceBugs,
        "hunt" => GameChoice.BugHunt,
        "office" => GameChoice.Office,
        _ => null,
    };

    public static string Title(this GameChoice c) => c switch
    {
        GameChoice.SpaceBugs => "Space Bugs",
        GameChoice.BugHunt => "Bug Hunt",
        _ => "Office",
    };

    public static string Detail(this GameChoice c) => c switch
    {
        GameChoice.SpaceBugs => "Clawd vs. a formation of bugs. Arrows and Space.",
        GameChoice.BugHunt => "Shoot the bugs out of the sky; the dog fetches. Aim and click.",
        _ => "Everyone at their desk, doing what they are doing right now. Click a desk to go there.",
    };

    /// A Segoe Fluent Icons glyph standing in for the SF Symbol macOS shows
    /// (gamecontroller, scope, building.2).
    public static string Symbol(this GameChoice c) => c switch
    {
        GameChoice.SpaceBugs => "", // Game
        GameChoice.BugHunt => "",   // Target-ish (Location)
        _ => "",                    // Home / building
    };

    /// A game keeps a score and is "the last game played"; the office does neither.
    public static bool IsGame(this GameChoice c) => c != GameChoice.Office;

    /// The way back to it once it was put aside: a game says its score, the office
    /// has none to say.
    public static string BackTitle(this GameChoice c, int score)
        => c.IsGame() ? $"Back to the break — {c.Title()} {Grouped(score)}" : "Back to the office";

    /// Every break view is the island's size.
    public static readonly (double Width, double Height) Size = (432, 470);

    public const string LastKey = "islandLastGame";

    /// The game last started, listed first next time.
    public static GameChoice Last(IPrefsStore d)
        => FromRawValue(d.GetString(LastKey)) is { } c && c.IsGame() ? c : GameChoice.SpaceBugs;

    public static void SetLast(IPrefsStore d, GameChoice value)
    {
        if (!value.IsGame()) return;
        d.SetString(LastKey, value.RawValue());
    }

    /// The games in the picker's order: the last one played first. The office is
    /// listed after them by the host, never among them.
    public static IReadOnlyList<GameChoice> GameOrder(IPrefsStore d)
    {
        var last = Last(d);
        return new[] { last }.Concat(All.Where(c => c != last && c.IsGame())).ToList();
    }

    /// Scores read with a thin space between thousands: "1 230".
    public static string Grouped(int n)
    {
        var f = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
        f.NumberGroupSeparator = " ";
        return n.ToString("#,0", f);
    }
}
