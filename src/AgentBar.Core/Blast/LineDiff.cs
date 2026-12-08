namespace AgentBar.Core.Blast;

/// Two versions of a file, turned into the lines that actually differ — the part of
/// the macOS `LineDiff` an approval card needs (rows, emphasis, window, counts). The
/// unified printer the installer uses is not here; it lives with the installer.
///
/// The mini-diff on an approval card used to show the **first three lines of the
/// old text and the first three of the new**, which for a change in the middle of a
/// function shows neither — three identical lines of context twice over, and the
/// edit itself off the bottom. You were approving a change you could not see.
///
/// So: a real line diff, and only the parts that moved, with a line of context
/// either side. Sizes here are tiny by construction — the hook caps each side at
/// 4 KB before it ever reaches a frontend — so the plain O(n·m) table is the right
/// amount of machinery, and its worst case is a few hundred lines.
public static class LineDiff
{
    public enum Kind { Same, Add, Del, Gap }

    /// `Emphasis` is the characters that differ (start, end exclusive), when this row
    /// is one half of a one-line replacement. Everything outside it is shared with the
    /// other half, and drawing it dimmer is what makes a one-character change findable.
    public sealed record Row(string Text, Kind Kind, (int Start, int End)? Emphasis = null);

    /// The rows worth showing: every changed line, `context` unchanged lines around
    /// each run of them, and a `Gap` marker wherever something was skipped.
    public static List<Row> Rows(IReadOnlyList<string> old, IReadOnlyList<string> @new, int context = 1, int limit = 10) =>
        Cap(Trim(Align(old, @new), context), limit);

    /// Longest common subsequence over whole lines, walked back into a unified
    /// sequence. Deletions come before insertions at the same position, which is
    /// the order every diff tool prints and therefore the order people read.
    public static List<Row> Align(IReadOnlyList<string> old, IReadOnlyList<string> @new)
    {
        int n = old.Count, m = @new.Count;
        if (n == 0) return @new.Select(l => new Row(l, Kind.Add)).ToList();
        if (m == 0) return old.Select(l => new Row(l, Kind.Del)).ToList();
        var table = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                table[i, j] = old[i] == @new[j] ? table[i + 1, j + 1] + 1 : Math.Max(table[i + 1, j], table[i, j + 1]);
        var output = new List<Row>();
        int a = 0, b = 0;
        while (a < n && b < m)
        {
            if (old[a] == @new[b]) { output.Add(new Row(old[a], Kind.Same)); a++; b++; }
            else if (table[a + 1, b] >= table[a, b + 1]) { output.Add(new Row(old[a], Kind.Del)); a++; }
            else { output.Add(new Row(@new[b], Kind.Add)); b++; }
        }
        while (a < n) output.Add(new Row(old[a++], Kind.Del));
        while (b < m) output.Add(new Row(@new[b++], Kind.Add));
        return EmphasiseSingleLineReplacements(output);
    }

    /// A deletion immediately followed by one insertion is somebody editing a line,
    /// not replacing it. Mark the middle that actually changed so a renamed variable
    /// or a flipped comparison is visible at a glance.
    public static List<Row> EmphasiseSingleLineReplacements(List<Row> rows)
    {
        var output = rows.ToList();
        for (var i = 0; i + 1 < output.Count; i++)
        {
            if (output[i].Kind != Kind.Del || output[i + 1].Kind != Kind.Add) continue;
            if (i + 2 < output.Count && output[i + 2].Kind == Kind.Add) continue;
            if (i > 0 && output[i - 1].Kind == Kind.Del) continue;
            if (ChangedMiddle(output[i].Text, output[i + 1].Text) is not { } r) continue;
            output[i] = output[i] with { Emphasis = r.A };
            output[i + 1] = output[i + 1] with { Emphasis = r.B };
            i++;    // the pair is handled
        }
        return output;
    }

    /// The part of each string left once the shared start and the shared end are
    /// taken off. Null when the two share nothing at either edge (a whole-line
    /// rewrite, where emphasising everything would emphasise nothing).
    public static ((int, int) A, (int, int) B)? ChangedMiddle(string a, string b)
    {
        var prefix = 0;
        while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix]) prefix++;
        var suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix
               && a[a.Length - 1 - suffix] == b[b.Length - 1 - suffix]) suffix++;
        if (prefix == 0 && suffix == 0) return null;
        return ((prefix, a.Length - suffix), (prefix, b.Length - suffix));
    }

    /// Drops runs of unchanged lines longer than `context * 2`, leaving a `Gap`
    /// where they were. A file that changed in two places reads as two places.
    public static List<Row> Trim(List<Row> rows, int context)
    {
        if (rows.All(r => r.Kind == Kind.Same)) return new List<Row>();
        var keep = new bool[rows.Count];
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Kind == Kind.Same) continue;
            for (var j = Math.Max(0, i - context); j <= Math.Min(rows.Count - 1, i + context); j++) keep[j] = true;
        }
        var output = new List<Row>();
        var skipped = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            if (keep[i])
            {
                if (skipped > 0)
                {
                    output.Add(new Row($"⋯ {skipped} unchanged line{(skipped == 1 ? "" : "s")}", Kind.Gap));
                    skipped = 0;
                }
                output.Add(rows[i]);
            }
            else skipped++;
        }
        // A tail of unchanged lines needs no marker: nothing follows it to separate.
        return output;
    }

    /// Slides a too-long line so the part that changed is inside the first `width`
    /// characters. Text is dropped from the **front**, with a marker, since the front
    /// is the part both versions share.
    public static (string Text, (int Start, int End)? Emphasis) Window(string text, (int Start, int End)? emphasis, int width) =>
        Slide(text, emphasis, WindowStart(text, emphasis, width));

    /// How many characters would have to go from the front for the change to be
    /// visible. Zero when the line already fits or has nothing to point at. A `−`/`+`
    /// pair is slid by the same amount, so the two lines still line up column by column.
    public static int WindowStart(string text, (int Start, int End)? emphasis, int width)
    {
        if (emphasis is not { } e || width <= 12 || text.Length <= width || e.End <= width) return 0;
        // A little of the shared text stays visible, so the change has somewhere to
        // sit rather than starting flush against the marker.
        const int lead = 6;
        return Math.Max(0, Math.Min(e.Start - lead, text.Length - width + 1));
    }

    public static (string Text, (int Start, int End)? Emphasis) Slide(string text, (int Start, int End)? emphasis, int start)
    {
        if (start <= 0 || start >= text.Length) return (text, emphasis);
        var shifted = "…" + text[start..];
        var offset = 1 - start;
        if (emphasis is not { } e) return (shifted, null);
        return (shifted, (Math.Max(0, e.Start + offset), Math.Max(0, e.End + offset)));
    }

    /// How many lines each side of the change actually moved, which is what a
    /// summary should say. Counting the whole old and new blocks instead reports a
    /// one-character edit inside an eight-line window as "+8 −8".
    public static (int Added, int Removed) Counts(IReadOnlyList<string> old, IReadOnlyList<string> @new)
    {
        int added = 0, removed = 0;
        foreach (var row in Align(old, @new))
        {
            if (row.Kind == Kind.Add) added++;
            else if (row.Kind == Kind.Del) removed++;
        }
        return (added, removed);
    }

    /// Never taller than `limit`, and the truncation says how much it took —
    /// silently showing the first few and stopping is how the old mini-diff hid
    /// the edit in the first place.
    public static List<Row> Cap(List<Row> rows, int limit)
    {
        if (rows.Count <= limit || limit <= 1) return rows;
        var output = rows.Take(limit - 1).ToList();
        var hidden = rows.Count - output.Count;
        output.Add(new Row($"⋯ {hidden} more line{(hidden == 1 ? "" : "s")}", Kind.Gap));
        return output;
    }
}
