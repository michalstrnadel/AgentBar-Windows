namespace AgentBar.Core.Wiring;

/// The unified-text half of `LineDiff.swift`: two versions of a file, printed the
/// way `diff -u` prints them. This is what the installer records for a settings file
/// it wrote, and it has to be the *whole* truth — no cap, no gap rows — so a person
/// can check every line that moved, or paste it into `patch -R`.
///
/// (The approval card's trimmed glance is the other half of `LineDiff` and lives
/// with the card.)
public static class UnifiedDiff
{
    public enum Kind { Same, Add, Del }

    public readonly record struct Row(string Text, Kind Kind);

    /// `---`/`+++` headers, `@@ -a,b +c,d @@` hunks, `context` unchanged lines around
    /// each change. Empty when the two texts are identical.
    ///
    /// Lines are compared with their newline attached, which is how a file that only
    /// gained a trailing newline still shows a change (and the `\ No newline at end of
    /// file` marker `diff` prints for it) instead of an empty diff over a file that
    /// did change on disk.
    public static string Unified(string old, string @new, string oldLabel, string newLabel, int context = 3)
    {
        var a = Tokens(old);
        var b = Tokens(@new);
        if (a.SequenceEqual(b)) return "";
        var rows = AlignLarge(a, b);

        // Hunks as inclusive row ranges, merged when their context would touch.
        var hunks = new List<(int Lo, int Hi)>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Kind == Kind.Same) continue;
            int lo = Math.Max(0, i - context), hi = Math.Min(rows.Count - 1, i + context);
            if (hunks.Count > 0 && lo <= hunks[^1].Hi + 1)
                hunks[^1] = (hunks[^1].Lo, Math.Max(hunks[^1].Hi, hi));
            else
                hunks.Add((lo, hi));
        }

        // Line numbers before each row, on either side.
        var oldBefore = new int[rows.Count + 1];
        var newBefore = new int[rows.Count + 1];
        for (var i = 0; i < rows.Count; i++)
        {
            oldBefore[i + 1] = oldBefore[i] + (rows[i].Kind == Kind.Add ? 0 : 1);
            newBefore[i + 1] = newBefore[i] + (rows[i].Kind == Kind.Del ? 0 : 1);
        }
        // `diff` writes a one-line range as just its start, and an empty one as the
        // line *before* it — `@@ -0,0 +1,3 @@` is a file that did not exist.
        static string Range(int start, int count)
        {
            var first = count == 0 ? start : start + 1;
            return count == 1 ? $"{first}" : $"{first},{count}";
        }

        var out_ = new List<string> { $"--- {oldLabel}", $"+++ {newLabel}" };
        foreach (var (lo, hi) in hunks)
        {
            var oldCount = oldBefore[hi + 1] - oldBefore[lo];
            var newCount = newBefore[hi + 1] - newBefore[lo];
            out_.Add($"@@ -{Range(oldBefore[lo], oldCount)} +{Range(newBefore[lo], newCount)} @@");
            for (var i = lo; i <= hi; i++)
            {
                var row = rows[i];
                var mark = row.Kind == Kind.Add ? "+" : row.Kind == Kind.Del ? "-" : " ";
                if (row.Text.EndsWith('\n'))
                {
                    out_.Add(mark + row.Text[..^1]);
                }
                else
                {
                    out_.Add(mark + row.Text);
                    out_.Add("\\ No newline at end of file");
                }
            }
        }
        return string.Join("\n", out_) + "\n";
    }

    /// A file's lines with their newline kept, the last one without it when the file
    /// does not end in one.
    public static List<string> Tokens(string text)
    {
        if (text.Length == 0) return new List<string>();
        var lines = text.Split('\n').ToList();
        var terminated = lines[^1] == "";
        if (terminated) lines.RemoveAt(lines.Count - 1);
        return lines.Select((line, i) => i < lines.Count - 1 || terminated ? line + "\n" : line).ToList();
    }

    /// Longest common subsequence over whole lines, walked back into a unified
    /// sequence. Deletions come before insertions at the same position, which is the
    /// order every diff tool prints and therefore the order people read.
    public static List<Row> Align(IReadOnlyList<string> old, IReadOnlyList<string> @new)
    {
        int n = old.Count, m = @new.Count;
        if (n == 0) return @new.Select(s => new Row(s, Kind.Add)).ToList();
        if (m == 0) return old.Select(s => new Row(s, Kind.Del)).ToList();

        var table = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                table[i, j] = old[i] == @new[j]
                    ? table[i + 1, j + 1] + 1
                    : Math.Max(table[i + 1, j], table[i, j + 1]);

        var out_ = new List<Row>();
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (old[x] == @new[y]) { out_.Add(new Row(old[x], Kind.Same)); x++; y++; }
            else if (table[x + 1, y] >= table[x, y + 1]) { out_.Add(new Row(old[x], Kind.Del)); x++; }
            else { out_.Add(new Row(@new[y], Kind.Add)); y++; }
        }
        while (x < n) out_.Add(new Row(old[x++], Kind.Del));
        while (y < m) out_.Add(new Row(@new[y++], Kind.Add));
        return out_;
    }

    /// `Align`, made safe for whole config files.
    ///
    /// The shared head and tail are taken off first — a hook block appended to a
    /// 2,000-line `config.toml` leaves a middle of a few dozen lines for the table,
    /// not four million cells. And a middle that is still too big for the table is
    /// printed as everything removed, then everything added: a worse-looking diff,
    /// never a wrong one, and never a quarter of a gigabyte allocated on a launch.
    public static List<Row> AlignLarge(IReadOnlyList<string> old, IReadOnlyList<string> @new, long maxCells = 4_000_000)
    {
        var head = 0;
        while (head < old.Count && head < @new.Count && old[head] == @new[head]) head++;
        var tail = 0;
        while (tail < old.Count - head && tail < @new.Count - head
               && old[old.Count - 1 - tail] == @new[@new.Count - 1 - tail]) tail++;
        var a = old.Skip(head).Take(old.Count - tail - head).ToList();
        var b = @new.Skip(head).Take(@new.Count - tail - head).ToList();
        var middle = (long)a.Count * b.Count > maxCells
            ? a.Select(s => new Row(s, Kind.Del)).Concat(b.Select(s => new Row(s, Kind.Add))).ToList()
            : Align(a, b);
        return old.Take(head).Select(s => new Row(s, Kind.Same))
            .Concat(middle)
            .Concat(old.Skip(old.Count - tail).Select(s => new Row(s, Kind.Same)))
            .ToList();
    }
}
