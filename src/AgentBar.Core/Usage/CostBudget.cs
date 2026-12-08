using System.Globalization;
using System.Text.Json;
using AgentBar.Core.Awake;
using AgentBar.Core.Home;

namespace AgentBar.Core.Usage;

/// The usage area's small preferences (the session budget, the Claude quota switch,
/// whether a claude.ai sign-in exists). On macOS these lived in `UserDefaults`; here they
/// are one JSON object in `.agentbar\usage-prefs.json`, kept by the same small
/// key-value store Keep Awake uses (`AwakePrefsStore`): read once, written whole and
/// atomically, a missing or unreadable file reading as empty. A file of its own rather
/// than a shared settings file, because two writers rewriting one file from their own
/// in-memory copies undo each other's changes.
///
/// `Store` is settable so a test can point it at a temporary file. Nothing secret is
/// ever written here: tokens and session keys go through `IClaudeSecretStore`.
public static class UsagePrefs
{
    private static readonly object Gate = new();
    private static AwakePrefsStore? store;

    public static AwakePrefsStore Store
    {
        get { lock (Gate) return store ??= new AwakePrefsStore(AgentBarHome.PathOf("usage-prefs.json")); }
        set { lock (Gate) store = value; }
    }

    public static bool Bool(string key) => Store.Bool(key) ?? false;

    public static void SetBool(string key, bool value) => Store.Set(key, value);
}

/// A per-session budget the person set in Settings ▸ Usage: a session whose cost
/// (`Session.CostUsd`, at API prices) has reached it gets an amber cost chip and a
/// line in its tooltip. That is all it does — it never stops, interrupts or answers
/// a session (rule 3) and never puts anything on the screen by itself (rule 2).
/// Off until a positive amount is typed in.
public static class CostBudget
{
    public const string Key = "sessionCostBudget";
    /// Anything at or above this is not a budget anybody meant; read as off.
    public const double Ceiling = 1_000_000.0;

    /// The budget in dollars, null when off.
    public static double? Limit
    {
        get
        {
            var s = UsagePrefs.Store;
            // A number, or a string somebody wrote into the file by hand: both are
            // read through `Parse`, as `UserDefaults.object(forKey:)` was.
            if (s.Double(Key) is { } d) return Parse(d);
            if (s.String(Key) is { } text) return Parse(text);
            return null;
        }
        set
        {
            if (value is { } raw && Parse(raw) is { } v) UsagePrefs.Store.Set(Key, v);
            else UsagePrefs.Store.Remove(Key);
        }
    }

    /// A stored or typed value as a budget: a positive, finite amount under the
    /// ceiling, from a number or a string ("5", "$5", "2.50", "2,50"). Everything
    /// else — empty, zero, negative, NaN, words, a boolean — is off.
    public static double? Parse(object? raw)
    {
        double? value = raw switch
        {
            // A stored `true` would read as $1 if it were taken for a number.
            bool => null,
            double d => d,
            float f => f,
            int i => i,
            long l => l,
            decimal m => (double)m,
            JsonElement { ValueKind: JsonValueKind.Number } e when e.TryGetDouble(out var n) => n,
            JsonElement { ValueKind: JsonValueKind.String } e => ParseText(e.GetString() ?? ""),
            string s => ParseText(s),
            _ => null,
        };
        if (value is not { } v || !double.IsFinite(v) || v <= 0 || v >= Ceiling) return null;
        return v;
    }

    private static double? ParseText(string s)
    {
        var t = s.Trim(' ', '\t').Replace("$", "").Replace(",", ".").Trim(' ', '\t');
        if (t.Length == 0) return null;
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    /// True when the cost has reached the stored budget. No budget or no cost is never
    /// over. This is `SessionStore.IsOverBudget`'s seam (`Func<double?, bool>`).
    public static bool IsOver(double? costUsd) => IsOver(costUsd, Limit);

    /// True when the cost has reached `limit`.
    public static bool IsOver(double? cost, double? limit)
    {
        if (limit is not { } l || cost is not { } c || !double.IsFinite(c)) return false;
        return c >= l;
    }

    /// "$5", "$2.50" — whole dollars without cents.
    public static string Amount(double limit) =>
        limit == Math.Round(limit, MidpointRounding.AwayFromZero)
            ? "$" + limit.ToString("F0", CultureInfo.InvariantCulture)
            : "$" + limit.ToString("F2", CultureInfo.InvariantCulture);

    /// "over your $5 budget" when `cost` has reached the stored budget, null otherwise.
    public static string? Note(double? cost) => Note(cost, Limit);

    public static string? Note(double? cost, double? limit)
    {
        if (!IsOver(cost, limit) || limit is not { } l) return null;
        return "over your " + Amount(l) + " budget";
    }
}
