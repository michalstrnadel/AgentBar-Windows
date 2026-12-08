using System.Text;
using System.Text.Json;
using AgentBar.Core.Json;

namespace AgentBar.Core.Sessions;

/// A Claude Code row that says "working" long after the turn stopped.
///
/// A turn can end without its `Stop` hook ever being recorded: the hook's write fails on
/// a full disk, or the turn dies on an error the hook never hears about. The row then
/// animates "Running command" for as long as the terminal stays open. The transcript
/// knows better. When the row has not moved for `Quiet`, the transcript has not either,
/// and nothing in it is still running — no tool call without its result — the turn is
/// over, and the row decays to done the way Antigravity's quiet rows do: a watchdog's
/// guess, marked `Decayed`.
///
/// A long build, a slow test run or a subagent is a tool call still waiting for its
/// result, so it is never mistaken for a stall however long it takes.
public static class StalledTurn
{
    public const double Quiet = 10 * 60;
    /// How much of the transcript's end is read: far more than one turn's tail.
    public const int TailBytes = 512 * 1024;

    /// Whether a tool call in these transcript lines (oldest first) is still waiting
    /// for its result.
    public static bool ToolOutstanding(IEnumerable<string> lines)
    {
        var open = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            if (!line.Contains("\"tool_use\"") && !line.Contains("\"tool_result\"")) continue;
            using var doc = JsonRead.Parse(Encoding.UTF8.GetBytes(line));
            if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object) continue;
            if (JsonRead.Get(doc.RootElement, "message") is not { ValueKind: JsonValueKind.Object } message) continue;
            if (JsonRead.ObjectArray(JsonRead.Get(message, "content")) is not { } content) continue;
            foreach (var block in content)
            {
                switch (JsonRead.AsString(JsonRead.Get(block, "type")))
                {
                    case "tool_use":
                        if (JsonRead.AsString(JsonRead.Get(block, "id")) is { } id) open.Add(id);
                        break;
                    case "tool_result":
                        if (JsonRead.AsString(JsonRead.Get(block, "tool_use_id")) is { } rid) open.Remove(rid);
                        break;
                }
            }
        }
        return open.Count > 0;
    }

    /// The decision, from plain values.
    public static bool IsStalled(bool working, double rowAge, double? transcriptAge, bool toolOutstanding)
    {
        if (!working || rowAge < Quiet || transcriptAge is not { } age || age < Quiet) return false;
        return !toolOutstanding;
    }

    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, (DateTime Mtime, bool Outstanding)> Cache = new();

    /// Reads what it needs for a Claude Code row that has been quiet for `Quiet`.
    /// `home` is where the `.claude*` folders are (the real home when null).
    public static bool Check(Session s, double? now = null, string? home = null)
    {
        var t = now ?? Session.UnixNow();
        var rowAge = t - s.Ts;
        if (s.AgentId != "claude" || !s.State.IsWorking() || rowAge < Quiet) return false;
        if (WeightReader.Transcript(s.Id, s.Cwd, home) is not { } path) return false;
        DateTime mtime;
        try { mtime = File.GetLastWriteTimeUtc(path); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        var age = t - new DateTimeOffset(mtime, TimeSpan.Zero).ToUnixTimeMilliseconds() / 1000.0;
        if (age < Quiet) return false;
        bool outstanding;
        lock (CacheLock)
        {
            if (Cache.TryGetValue(path, out var hit) && hit.Mtime == mtime) outstanding = hit.Outstanding;
            else
            {
                outstanding = ToolOutstanding(Tail(path));
                Cache[path] = (mtime, outstanding);
            }
        }
        return IsStalled(true, rowAge, age, outstanding);
    }

    private static List<string> Tail(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var size = fs.Length;
            var start = size > TailBytes ? size - TailBytes : 0;
            fs.Seek(start, SeekOrigin.Begin);
            var buf = new byte[size - start];
            var read = 0;
            int n;
            while (read < buf.Length && (n = fs.Read(buf, read, buf.Length - read)) > 0) read += n;
            // Lossy: a read that began mid-character must not lose the whole tail.
            var text = Encoding.UTF8.GetString(buf, 0, read);
            var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
            // A read that began mid-line starts with half of one.
            if (start > 0 && lines.Count > 0) lines.RemoveAt(0);
            return lines;
        }
        catch (IOException) { return new(); }
        catch (UnauthorizedAccessException) { return new(); }
    }
}
