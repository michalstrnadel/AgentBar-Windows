using AgentBar.Core.Home;
using System.Text;
using System.Text.Json;

namespace AgentBar.Core.Awake;

/// How long Keep PC Awake held the PC up, for Your Day: "PC kept awake 3 h 20 min".
///
/// One stretch per line in `~/.agentbar/awake.jsonl`, append-only like the history log
/// and for the same reasons. A stretch is written when it starts, again every ten minutes
/// while it lasts, and once more when it ends; the reader keeps the last line for each
/// `id`, so a crash costs at most ten minutes of one stretch and never the stretch.
public sealed class AwakeLog : IDisposable
{
    private static readonly Lazy<AwakeLog> shared = new(() => new AwakeLog(FilePath()));
    public static AwakeLog Shared => shared.Value;
    public static string FilePath() => AgentBarHome.PathOf("awake.jsonl");
    public const double MaxAge = 30 * 86_400;
    public const double Checkpoint = 10 * 60;

    public enum Kind { Agents, Timed, Indefinite, Trigger }

    public sealed record Stretch(string Id, DateTimeOffset Start, DateTimeOffset End, Kind Kind)
    {
        public static string KindName(Kind k) => k switch
        {
            Kind.Agents => "agents",
            Kind.Timed => "timed",
            Kind.Indefinite => "indefinite",
            _ => "trigger",
        };

        public static Kind? KindFrom(string? s) => s switch
        {
            "agents" => Kind.Agents,
            "timed" => Kind.Timed,
            "indefinite" => Kind.Indefinite,
            "trigger" => Kind.Trigger,
            _ => null,
        };

        /// One line, keys sorted as macOS writes them.
        public string Json()
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteNumber("end", End.ToUnixSeconds());
                w.WriteString("id", Id);
                w.WriteString("kind", KindName(Kind));
                w.WriteNumber("start", Start.ToUnixSeconds());
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        public static Stretch? Parse(string line)
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var o = doc.RootElement;
                if (o.ValueKind != JsonValueKind.Object) return null;
                if (!o.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String) return null;
                if (!o.TryGetProperty("start", out var s) || !s.TryGetDouble(out var start)) return null;
                if (!o.TryGetProperty("end", out var e) || !e.TryGetDouble(out var end)) return null;
                if (end < start) return null;
                if (!o.TryGetProperty("kind", out var k) || k.ValueKind != JsonValueKind.String) return null;
                if (KindFrom(k.GetString()) is not { } kind) return null;
                return new Stretch(id.GetString()!, KeepAwakePolicy.FromUnixSeconds(start),
                                   KeepAwakePolicy.FromUnixSeconds(end), kind);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    private readonly string path;
    private readonly object gate = new();
    private Stretch? open;
    private Timer? timer;

    public AwakeLog(string path) => this.path = path;

    /// The PC started being held up (`kind`), or stopped (null). The same kind again is
    /// the same stretch.
    public void Holding(Kind? kind, DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.Now;
        lock (gate)
        {
            if (open is { } current && current.Kind == kind) return;
            if (open is { } closing)
            {
                Append(closing with { End = at });
                open = null;
                timer?.Dispose();
                timer = null;
            }
            if (kind is not { } k) return;
            var s = new Stretch(Guid.NewGuid().ToString().ToUpperInvariant(), at, at, k);
            open = s;
            Append(s);
            timer = new Timer(_ => Touch(), null, TimeSpan.FromSeconds(Checkpoint), TimeSpan.FromSeconds(Checkpoint));
        }
    }

    private void Touch()
    {
        lock (gate)
        {
            if (open is not { } current) return;
            open = current with { End = DateTimeOffset.Now };
            Append(open);
        }
    }

    private void Append(Stretch s)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            // One write of one whole line, in append mode: a reader never sees half of it
            // unless the machine dies mid-write, and then `Read` skips the torn line.
            var bytes = Encoding.UTF8.GetBytes(s.Json() + "\n");
            using var f = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            f.Write(bytes, 0, bytes.Length);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// Every stretch, the last line for each id winning; a torn line is skipped.
    public static List<Stretch> Read(string? path = null)
    {
        string text;
        try { text = File.ReadAllText(path ?? FilePath(), Encoding.UTF8); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(); }
        var byId = new Dictionary<string, Stretch>();
        var order = new List<string>();
        foreach (var raw in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Stretch.Parse(raw.TrimEnd('\r')) is not { } s) continue;
            if (!byId.ContainsKey(s.Id)) order.Add(s.Id);
            byId[s.Id] = s;
        }
        return order.Select(id => byId[id]).ToList();
    }

    /// Drops stretches that ended more than a month ago, and the duplicates. At launch.
    public static void Prune(string? path = null, DateTimeOffset? now = null)
    {
        var file = path ?? FilePath();
        var at = now ?? DateTimeOffset.Now;
        var kept = Read(file).Where(s => (at - s.End).TotalSeconds < MaxAge).ToList();
        try
        {
            var lines = File.ReadAllText(file).Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
            if (lines == kept.Count) return;
            var tmp = file + ".tmp-" + Environment.ProcessId;
            File.WriteAllText(tmp, string.Concat(kept.Select(s => s.Json() + "\n")));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// Time held up inside [start, end), and how much of it was for agents.
    public static (double All, double Agents) Total(IEnumerable<Stretch> stretches, DateTimeOffset rangeStart,
                                                    DateTimeOffset rangeEnd)
    {
        double all = 0, agents = 0;
        foreach (var s in stretches)
        {
            var start = s.Start > rangeStart ? s.Start : rangeStart;
            var end = s.End < rangeEnd ? s.End : rangeEnd;
            if (end <= start) continue;
            var d = (end - start).TotalSeconds;
            all += d;
            if (s.Kind == Kind.Agents) agents += d;
        }
        return (all, agents);
    }

    public void Dispose()
    {
        lock (gate)
        {
            timer?.Dispose();
            timer = null;
        }
    }
}
