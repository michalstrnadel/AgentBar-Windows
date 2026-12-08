using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentBar.Core.Awake;

/// Awake with the lid closed — the plain-value half of `AgentBar.Awake.LidSleep`.
///
/// Windows sleeps a closed laptop whatever any power request says; what it does is the
/// power plan's lid-close action (`SUB_BUTTONS\LIDACTION`, one value on AC, one on
/// battery). Setting it to "Do nothing" is the Windows twin of macOS's `pmset
/// disablesleep 1`, and it is dangerous in the same way the rest of the feature is not:
/// it outlives the app that set it, so a crash would leave a laptop that stays up when
/// closed — in a bag, hot, until the battery is flat. So it is never left to the app's
/// good behaviour:
///
/// - It starts only from a click. Writing the plan is normally allowed without
///   elevation; where a policy forbids it, the one fallback is a UAC prompt, and that
///   prompt only ever appears inside the click that asked for it.
/// - A small watcher process (AgentBar's own exe in watcher mode, `LidWatchArgs`) puts
///   the previous values back by itself as soon as AgentBar's process is gone (quit,
///   crash, update), a stop file appears in `.agentbar`, or a hard deadline passes — at
///   most 12 hours. Turning it off is writing that file.
/// - A marker records what was there before. If the PC restarted while it was on (the
///   watcher dies, the setting stays), the next launch sees marker + "Do nothing" still
///   in place and puts the old values back — silently when no prompt is needed, since
///   nothing appears; otherwise it offers **Restore…** and never prompts by itself.
/// - Only a value that still reads "Do nothing" is restored: a value somebody changed in
///   the meantime is theirs.
/// - Whenever the old action comes back with the lid closed, the watcher carries it out.
///   Windows acts on the lid's event, not its state: left alone, the PC would stay up in
///   the bag.
/// - Another app or Power Options can change the action, or switch plans, underneath it.
///   Putting it back would take another click, so the session ends instead and says so
///   (`interrupted`), and a click starts it again.
public static class LidSleepPolicy
{
    public const double MaxDuration = 12 * 3600;
    public const int PollSeconds = 5;

    /// The power-setting GUIDs (winnt.h).
    public static readonly Guid SubButtons = new("4f971e89-eebd-4455-a8de-9e59040e7347");
    public static readonly Guid LidAction = new("5ca83367-6e45-459f-a27b-476b1d01c936");

    /// LIDACTION values.
    public const uint DoNothing = 0;
    public const uint Sleep = 1;
    public const uint Hibernate = 2;
    public const uint ShutDown = 3;

    public const string WatchFlag = "--agentbar-lid-watch";

    /// The lid action the plan holds right now, per power source.
    public readonly record struct LidActions(uint Ac, uint Dc)
    {
        public bool BothDoNothing => Ac == DoNothing && Dc == DoNothing;
        public bool AnyDoNothing => Ac == DoNothing || Dc == DoNothing;
    }

    /// A running session whose action was changed back by something else: before the
    /// deadline, when the watcher itself would do it. `held` is "the active plan is the
    /// one we changed, and both of its values still read Do nothing".
    public static bool WasTurnedOffUnderneath(bool isOn, DateTimeOffset? deadline, DateTimeOffset now, bool held)
    {
        if (!isOn || deadline is not { } end) return false;
        return now < end && !held;
    }

    /// The lid is still held open from a session this process did not start — after a
    /// restart, or a watcher that never ran.
    public static bool IsLeftover(bool markerExists, bool stillDoNothing, bool ownSession) =>
        markerExists && stillDoNothing && !ownSession;

    /// The plan says "Do nothing" on a lid close and nothing says by whom. On Windows that
    /// is often a deliberate setting (a docked laptop), unlike macOS's `disablesleep`, so it
    /// is said but never offered for undoing: the PC still idle-sleeps, and the choice is
    /// the person's.
    public static bool IsSleepOffElsewhere(bool markerExists, bool anyDoNothing, bool ownSession) =>
        !markerExists && anyDoNothing && !ownSession;

    /// What to write back: for each source, the previous value only where ours ("Do
    /// nothing") is still in place; null where there is nothing to write.
    public static (uint? Ac, uint? Dc) Restore(LidActions previous, LidActions current) =>
        (current.Ac == DoNothing && previous.Ac != DoNothing ? previous.Ac : null,
         current.Dc == DoNothing && previous.Dc != DoNothing ? previous.Dc : null);

    public enum AfterRestore { Nothing, Sleep, Hibernate }

    /// With the lid closed when the old action comes back, do what Windows would have
    /// done on the close — except shut down, which the watcher softens to sleep: losing
    /// unsaved work is not ours to cause.
    public static AfterRestore ActionAfterRestore(bool lidClosed, bool onBattery, LidActions restored)
    {
        if (!lidClosed) return AfterRestore.Nothing;
        return (onBattery ? restored.Dc : restored.Ac) switch
        {
            DoNothing => AfterRestore.Nothing,
            Hibernate => AfterRestore.Hibernate,
            _ => AfterRestore.Sleep,
        };
    }

    // MARK: - The marker

    public sealed record Marker(long Started, long Until, Guid Scheme, LidActions Previous, bool Elevated)
    {
        public string Json() => new JsonObject
        {
            ["started"] = Started,
            ["until"] = Until,
            ["scheme"] = Scheme.ToString("D"),
            ["ac"] = Previous.Ac,
            ["dc"] = Previous.Dc,
            ["elevated"] = Elevated,
        }.ToJsonString();

        /// Null for anything malformed: a marker that cannot be read restores nothing.
        public static Marker? Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                if (JsonNode.Parse(text) is not JsonObject o) return null;
                long started = Num(o["started"]), until = Num(o["until"]);
                if (o["scheme"] is not JsonValue sv || !sv.TryGetValue(out string? s) || !Guid.TryParse(s, out var scheme))
                    return null;
                var ac = Num(o["ac"]);
                var dc = Num(o["dc"]);
                if (ac is < 0 or > 3 || dc is < 0 or > 3) return null;
                var elevated = o["elevated"] is JsonValue ev && ev.TryGetValue(out bool b) && b;
                return new Marker(started, until, scheme, new LidActions((uint)ac, (uint)dc), elevated);
            }
            catch (JsonException)
            {
                return null;
            }

            static long Num(JsonNode? n) =>
                n is JsonValue v && v.TryGetValue(out long l) ? l
                : n is JsonValue d && d.TryGetValue(out double x) && double.IsFinite(x) ? (long)x : -1;
        }
    }

    // MARK: - The watcher's command line

    public enum WatchMode
    {
        /// Watch a session the app already started (the plan was writable).
        Watch,
        /// Elevated: write "Do nothing" first, then watch.
        Apply,
        /// Elevated: put the previous values back now, then exit.
        Restore,
    }

    public sealed record LidWatchArgs(WatchMode Mode, int Pid, long ParentStartTicks, string StopFile, string MarkerFile,
                                      long Deadline, Guid Scheme, LidActions Previous)
    {
        public IReadOnlyList<string> ToArgs() => new[]
        {
            WatchFlag,
            "--mode", Mode.ToString().ToLowerInvariant(),
            "--pid", Pid.ToString(CultureInfo.InvariantCulture),
            "--parent-start", ParentStartTicks.ToString(CultureInfo.InvariantCulture),
            "--stop", StopFile,
            "--marker", MarkerFile,
            "--deadline", Deadline.ToString(CultureInfo.InvariantCulture),
            "--scheme", Scheme.ToString("D"),
            "--ac", Previous.Ac.ToString(CultureInfo.InvariantCulture),
            "--dc", Previous.Dc.ToString(CultureInfo.InvariantCulture),
        };

        /// The whole command line for CreateProcess / ShellExecute, each argument quoted.
        public string CommandLine() => string.Join(" ", ToArgs().Select(QuoteArgument));

        /// Null unless every value is present and sane: a watcher given something it
        /// cannot read writes nothing at all. Paths must be fully qualified — the
        /// elevated watcher starts in System32, where a relative path would land.
        public static LidWatchArgs? Parse(IReadOnlyList<string> args)
        {
            if (args.Count == 0 || args[0] != WatchFlag) return null;
            var map = new Dictionary<string, string>();
            for (var i = 1; i + 1 < args.Count; i += 2)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal)) return null;
                map[args[i]] = args[i + 1];
            }
            string? Get(string k) => map.TryGetValue(k, out var v) ? v : null;
            WatchMode? mode = Get("--mode") switch
            {
                "watch" => WatchMode.Watch,
                "apply" => WatchMode.Apply,
                "restore" => WatchMode.Restore,
                _ => null,
            };
            if (mode is null) return null;
            if (!int.TryParse(Get("--pid"), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0) return null;
            if (!long.TryParse(Get("--parent-start"), NumberStyles.None, CultureInfo.InvariantCulture, out var start)) return null;
            if (!long.TryParse(Get("--deadline"), NumberStyles.None, CultureInfo.InvariantCulture, out var deadline)) return null;
            if (!Guid.TryParse(Get("--scheme"), out var scheme)) return null;
            if (!uint.TryParse(Get("--ac"), NumberStyles.None, CultureInfo.InvariantCulture, out var ac) || ac > 3) return null;
            if (!uint.TryParse(Get("--dc"), NumberStyles.None, CultureInfo.InvariantCulture, out var dc) || dc > 3) return null;
            var stop = Get("--stop");
            var marker = Get("--marker");
            if (stop is null || marker is null || !IsFullyQualifiedWindowsPath(stop) || !IsFullyQualifiedWindowsPath(marker))
                return null;
            return new LidWatchArgs(mode.Value, pid, start, stop, marker, deadline, scheme, new LidActions(ac, dc));
        }
    }

    /// `C:\…` or `\\server\share\…`, judged the same on any machine (tests run on macOS,
    /// where `Path.IsPathFullyQualified` would call a drive path relative).
    public static bool IsFullyQualifiedWindowsPath(string p) =>
        (p.Length >= 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && (p[2] == '\\' || p[2] == '/'))
        || p.StartsWith(@"\\", StringComparison.Ordinal);

    /// One argument quoted for the Windows command-line parser (CommandLineToArgvW and the
    /// C runtime): wrapped in quotes when it has a space, tab or quote; a quote is
    /// escaped with a backslash, and backslashes are doubled only where they come before a
    /// quote. The twin of macOS's `shellQuote`: a path with a quote in it cannot break out.
    public static string QuoteArgument(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return arg;
        var sb = new StringBuilder("\"");
        for (var i = 0; i < arg.Length; i++)
        {
            var slashes = 0;
            while (i < arg.Length && arg[i] == '\\') { slashes++; i++; }
            if (i == arg.Length)
            {
                sb.Append('\\', slashes * 2);
                break;
            }
            if (arg[i] == '"') sb.Append('\\', slashes * 2 + 1).Append('"');
            else sb.Append('\\', slashes).Append(arg[i]);
        }
        return sb.Append('"').ToString();
    }
}
