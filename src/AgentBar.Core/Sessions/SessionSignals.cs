using System.Text.Json;
using AgentBar.Core.Json;

namespace AgentBar.Core.Sessions;

/// How a session's tools have been going, as the Claude Code hook writes it (`fails`,
/// `tests`, `comeback` in docs/protocol.md; `edits` is `Session.Edits`). Read off the
/// row and nothing more: the mascot sweats on a streak and celebrates a comeback, and
/// both decisions are taken elsewhere (`ClawdScene`, `Comeback`).
public sealed record SessionSignals
{
    /// Failed tool calls in a row, and when the newest failed; null once a call has
    /// gone through.
    public sealed record FailStreak(int Streak, double At);

    public FailStreak? Fails { get; init; }
    /// The newest test run's verdict: true red, false green, null none seen.
    public bool? TestsRed { get; init; }
    /// When a test run last went green after a red one, or a pull request was opened;
    /// 0 when neither has happened.
    public double Comeback { get; init; }
    /// How many comebacks the session has had in all.
    public int Comebacks { get; init; }

    public static readonly SessionSignals None = new();

    /// The signals on a row object.
    public static SessionSignals From(JsonElement o)
    {
        FailStreak? fails = null;
        if (JsonRead.Get(o, "fails") is { ValueKind: JsonValueKind.Object } f
            && JsonRead.NSNumberIntValue(JsonRead.Get(f, "streak")) is { } n && n > 0)
            fails = new FailStreak((int)Math.Min(n, 99), Session.PlausibleTime(JsonRead.Get(f, "at")));
        bool? red = null;
        if (JsonRead.Get(o, "tests") is { ValueKind: JsonValueKind.Object } t)
        {
            red = JsonRead.Str(t, "last") switch { "red" => true, "green" => false, _ => null };
        }
        var comebacks = 0;
        if (JsonRead.NSNumberIntValue(JsonRead.Get(o, "comebacks")) is { } c && c > 0) comebacks = (int)Math.Min(c, 999);
        return new SessionSignals
        {
            Fails = fails,
            TestsRed = red,
            Comeback = Session.PlausibleTime(JsonRead.Get(o, "comeback")),
            Comebacks = comebacks,
        };
    }

    /// How many failures in a row make him sweat, and for how long after the newest one:
    /// a streak the session walked away from an hour ago is not what it is struggling
    /// with now.
    public const int SweatsAt = 3;
    public const double SweatFor = 5 * 60;

    public bool Sweating(double now) =>
        Fails is { } f && f.Streak >= SweatsAt && now - f.At < SweatFor;
}
