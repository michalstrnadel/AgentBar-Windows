using System.Text.Json;
using AgentBar.Core.Json;
using AgentBar.Core.Sessions;

namespace AgentBar.Core.Ledger;

/// Reads the chain `LedgerSeal` writes and says what it proves: intact, broken at a
/// named line, or partial — and, when partial, exactly which part is unproven.
///
/// Three verdicts and not two, because the honest answer is often "some of it": rows
/// the CLI wrote carry a link but no seal (it has no key), rows from before 1.67 carry
/// neither, and a machine whose key was replaced holds seals it can no longer check.
/// None of that is tampering, and none of it may be reported as proof either. A break
/// is reserved for what only an edit, a removal, an insertion, a reordering or a cut
/// produces.
public static class LedgerVerify
{
    public enum Status
    {
        /// No file, or nothing in it.
        Empty,
        Intact,
        /// Nothing contradicts the record, but not all of it is proven.
        Partial,
        Broken,
    }

    public static string Raw(this Status s) => s switch
    {
        Status.Empty => "empty",
        Status.Intact => "intact",
        Status.Partial => "partial",
        _ => "broken",
    };

    /// The file's line, as an editor numbers it; 0 when it is about the file as a whole.
    public sealed record Break(int Line, string Why);

    /// One linked line: when it was written, what it hashes to, whether it is sealed.
    public sealed record Mark(int Line, double Ts, string Hash, bool Sealed, bool Row);

    public sealed record CheckpointMark(int Line, string Reason, double Ts, int Dropped, bool Sealed);

    public sealed class Report
    {
        public Status Status { get; set; } = Status.Empty;
        public int Lines { get; set; }
        /// Lines that are not checkpoints.
        public int Rows { get; set; }
        /// Lines before the chain began (written before 1.67).
        public int PreChain { get; set; }
        public int Sealed { get; set; }
        /// Seals that were checked against the key and matched.
        public int SealsChecked { get; set; }
        /// Seals present but not checkable: no key here.
        public int UncheckedSeals { get; set; }
        /// Seals made under a key this machine no longer has.
        public int OldKey { get; set; }
        /// Linked lines without a seal.
        public int Unsealed { get; set; }
        /// …of which after the last seal, so covered by nothing.
        public int UnsealedTail { get; set; }
        /// Lines after the chain began that carry no link at all.
        public int Unlinked { get; set; }
        public int FirstUnlinked { get; set; }
        public Break? FirstBreak { get; set; }
        /// What keeps a whole record from being proven, one phrase each.
        public List<string> Gaps { get; } = new();
        /// Things worth saying that prove and disprove nothing ("emptied on …").
        public List<string> Facts { get; } = new();
        /// The hash of the file's last line and its number: the chain head.
        public string Head { get; set; } = "";
        public int HeadLine { get; set; }
        public int LastSealedLine { get; set; }
        /// Lines whose seal was checked against the key and matched, and the last.
        public HashSet<int> CheckedLines { get; } = new();
        public int LastCheckedLine { get; set; }
        public List<Mark> Marks { get; } = new();
        public List<CheckpointMark> Checkpoints { get; } = new();

        /// The head as people quote it.
        public string ShortHead => Head.Length > 12 ? Head[..12] : Head;

        public int ExitCode => Status switch
        {
            Status.Empty or Status.Intact => 0,
            Status.Broken => 1,
            _ => 2,
        };

        /// One sentence: the verdict, then what qualifies it.
        public string Summary
        {
            get
            {
                switch (Status)
                {
                    case Status.Empty:
                        return "No decisions recorded yet.";
                    case Status.Broken:
                        var b = FirstBreak ?? new Break(0, "unknown");
                        return b.Line > 0 ? $"Broken at line {b.Line}: {b.Why}." : $"Broken: {b.Why}.";
                    default:
                        var sealedRows = Marks.Count(m => m.Row && m.Sealed);
                        var parts = new List<string> { $"{Rows} row{(Rows == 1 ? "" : "s")}, {sealedRows} sealed" };
                        var covered = Unsealed - UnsealedTail;
                        if (covered > 0) parts.Add($"{covered} written without the key, each covered by a later seal");
                        if (PreChain > 0 && Status == Status.Intact)
                            parts.Add($"{PreChain} from before the chain began, unchanged since it did");
                        parts.AddRange(Facts);
                        var head = Status == Status.Intact ? "Intact" : "Partial";
                        var rest = Status == Status.Partial ? Gaps.Concat(parts) : parts;
                        return $"{head}: " + string.Join("; ", rest) + ".";
                }
            }
        }
    }

    private sealed class Parsed
    {
        public required int Number { get; init; }
        public required int Offset { get; init; }
        public required byte[] Bytes { get; init; }
        public required string Hash { get; init; }
        public JsonElement? Object { get; init; }
        public (byte[] Body, string Mac)? Seal { get; init; }

        public string? Prev => Object is { } o ? JsonRead.AsString(JsonRead.Get(o, "prev")) : null;
        public bool IsCheckpoint => Object is { } o && JsonRead.AsString(JsonRead.Get(o, "kind")) == "checkpoint";
        public string Reason => Object is { } o ? JsonRead.AsString(JsonRead.Get(o, "reason")) ?? "" : "";
        public double Ts => Object is { } o ? Session.PlausibleTime(JsonRead.Get(o, "ts")) : 0;
        public string? Str(string key) => Object is { } o ? JsonRead.AsString(JsonRead.Get(o, key)) : null;
        public int Int(string key) => Object is { } o && JsonRead.AsInt(JsonRead.Get(o, key)) is { } n
            ? (int)Math.Clamp(n, int.MinValue, int.MaxValue) : 0;
    }

    private static string Day(double ts) => LedgerSeal.Day(ts);

    /// The whole check. `key` null checks the links and counts the seals unchecked;
    /// `head` null skips the check against the stored head.
    public static Report Verify(byte[]? data, byte[]? key, LedgerSeal.HeadMark? head)
    {
        var r = new Report();
        var lines = data is null ? new List<LedgerSeal.LineBytes>() : LedgerSeal.Lines(data);
        if (data is null || lines.Count == 0)
        {
            if (head is not null)
            {
                r.Status = Status.Broken;
                r.FirstBreak = new Break(0, "the ledger is gone or empty, but AgentBar had sealed "
                                            + $"{head.Line} line{(head.Line == 1 ? "" : "s")} of it (last on {Day(head.Ts)})");
            }
            return r;
        }

        var parsed = lines.Select(l =>
        {
            JsonElement? o = null;
            using (var doc = JsonRead.Parse(l.Bytes))
                if (doc is not null && doc.RootElement.ValueKind == JsonValueKind.Object) o = doc.RootElement.Clone();
            return new Parsed
            {
                Number = l.Number, Offset = l.Offset, Bytes = l.Bytes, Hash = LedgerSeal.Hash(l.Bytes),
                Object = o, Seal = LedgerSeal.Unsealed(l.Bytes),
            };
        }).ToList();

        // Where the current key's seals begin: the last key change it sealed itself.
        var macOk = new Dictionary<int, bool>();
        var segment = 0;
        if (key is not null)
        {
            foreach (var p in parsed.Where(p => p.Prev is not null))
            {
                if (p.Seal is { } s) macOk[p.Number] = LedgerSeal.Mac(s.Body, key) == s.Mac;
                if (p.IsCheckpoint && p.Reason == "rekey" && macOk.GetValueOrDefault(p.Number)) segment = p.Number;
            }
        }
        // Every seal failing and no head to say this key ever sealed this file: the seals
        // were made under a key this machine no longer has. With a head, the same picture
        // is an edit of every row, and is reported as one.
        var checkable = macOk.Where(kv => kv.Key >= segment).ToList();
        var foreignKey = head is null && checkable.Count > 0 && checkable.All(kv => !kv.Value);

        void BreakAt(int line, string why)
        {
            r.FirstBreak ??= new Break(line, why);
        }

        var chainStarted = false;
        Parsed? previous = null;
        for (var i = 0; i < parsed.Count; i++)
        {
            var p = parsed[i];
            try
            {
                r.Lines++;
                if (!p.IsCheckpoint) r.Rows++;
                if (p.Prev is not { } prev)
                {
                    if (chainStarted)
                    {
                        r.Unlinked++;
                        if (r.FirstUnlinked == 0) r.FirstUnlinked = p.Number;
                    }
                    else
                    {
                        r.PreChain++;
                    }
                    continue;
                }
                var expected = previous?.Hash ?? "";
                if (prev != expected)
                {
                    BreakAt(p.Number, previous is { } pv
                        ? $"it does not follow line {pv.Number} — a row was changed, removed, inserted or moved there"
                        : "the lines that came before it are gone");
                }
                if (p.IsCheckpoint)
                {
                    var before = LedgerSeal.Hash(data.AsSpan(0, p.Offset));
                    if (p.Str("before") != before)
                        BreakAt(p.Number, "the lines above this checkpoint changed after it was written");
                    var when = Day(p.Ts);
                    switch (p.Reason)
                    {
                        case "start":
                            if (chainStarted) BreakAt(p.Number, "it starts the chain again after it had begun");
                            break;
                        case "rekey":
                            if (p.Seal is null) BreakAt(p.Number, "a change of key that nobody sealed");
                            break;
                        case "prune":
                            var dropped = p.Int("dropped");
                            if (p.Seal is null)
                                r.Gaps.Add($"{dropped} row{(dropped == 1 ? " was" : "s were")} pruned on {when} "
                                           + $"by something without the key (line {p.Number})");
                            var note = p.Str("priorNote") ?? "";
                            switch (p.Str("prior") ?? "")
                            {
                                case "broken":
                                    BreakAt(p.Number, $"before the prune on {when} the record was already broken"
                                                      + (note.Length == 0 ? "" : $" ({note.Trim('.')})"));
                                    break;
                                case "partial":
                                    r.Facts.Add($"before the prune on {when} part of it could not be proven");
                                    break;
                                case "unchecked":
                                    r.Facts.Add($"the prune on {when} could not check what it dropped");
                                    break;
                            }
                            break;
                        case "forget":
                            if (i != 0) BreakAt(p.Number, "the record was emptied in the middle of itself");
                            var n = p.Int("dropped");
                            r.Facts.Add($"emptied by agentbar forget on {when} ({n} row{(n == 1 ? "" : "s")})");
                            break;
                        default:
                            r.Gaps.Add($"line {p.Number} is a checkpoint this version does not know");
                            break;
                    }
                    r.Checkpoints.Add(new CheckpointMark(p.Number, p.Reason, p.Ts, p.Int("dropped"), p.Seal is not null));
                }
                chainStarted = true;
                if (p.Seal is not null)
                {
                    r.Sealed++;
                    r.LastSealedLine = p.Number;
                    if (key is null)
                    {
                        r.UncheckedSeals++;
                    }
                    else if (p.Number < segment || foreignKey)
                    {
                        r.OldKey++;
                    }
                    else if (macOk.GetValueOrDefault(p.Number))
                    {
                        r.SealsChecked++;
                        r.CheckedLines.Add(p.Number);
                        r.LastCheckedLine = p.Number;
                    }
                    else
                    {
                        BreakAt(p.Number, "its seal does not match — the line was changed after AgentBar wrote it");
                    }
                }
                else
                {
                    r.Unsealed++;
                }
                r.Marks.Add(new Mark(p.Number, p.Ts, p.Hash, p.Seal is not null, !p.IsCheckpoint));
            }
            finally
            {
                previous = p;
            }
        }
        r.Head = parsed.Count > 0 ? parsed[^1].Hash : "";
        r.HeadLine = parsed.Count > 0 ? parsed[^1].Number : 0;
        r.UnsealedTail = r.Marks.Count(m => !m.Sealed && m.Line > r.LastSealedLine);

        if (head is not null)
        {
            if (parsed.Any(p => p.Hash == head.Hash))
            {
                // Still there.
            }
            else if (parsed.FirstOrDefault(p => p.IsCheckpoint && p.Str("replaced") == head.Hash) is { } cp)
            {
                if (cp.Seal is null)
                    r.Gaps.Add($"what AgentBar last sealed was replaced on {Day(cp.Ts)} by something without the key (line {cp.Number})");
            }
            else
            {
                BreakAt(0, $"the last line AgentBar sealed (line {head.Line}, {Day(head.Ts)}) is no longer "
                           + "in the file — it was cut short or replaced");
            }
        }

        if (r.UnsealedTail > 0)
        {
            var n = r.UnsealedTail;
            r.Gaps.Add(r.Sealed == 0
                ? $"{n} row{(n == 1 ? "" : "s")} linked but not sealed — nothing that wrote them holds the key"
                : $"the last {n} row{(n == 1 ? " is" : "s are")} linked but not sealed yet");
        }
        if (r.UncheckedSeals > 0)
            r.Gaps.Add($"{r.UncheckedSeals} seal{(r.UncheckedSeals == 1 ? "" : "s")} not checked — no key here");
        if (r.OldKey > 0)
            r.Gaps.Add($"{r.OldKey} row{(r.OldKey == 1 ? "" : "s")} sealed under a key this machine no longer has");
        if (r.Unlinked > 0)
            r.Gaps.Add($"{r.Unlinked} row{(r.Unlinked == 1 ? "" : "s")} with no link (first at line {r.FirstUnlinked}) "
                       + "— written by something older than AgentBar 1.67, or by hand");
        if (!chainStarted)
            r.Gaps.Add($"the chain has not begun: {r.PreChain} row{(r.PreChain == 1 ? "" : "s")} from before AgentBar 1.67");

        if (r.FirstBreak is not null) r.Status = Status.Broken;
        else if (r.Gaps.Count > 0) r.Status = Status.Partial;
        else r.Status = Status.Intact;
        return r;
    }

    // MARK: - For a period

    /// What the Trust Receipt prints: the chain head as of the period's end, and how the
    /// record up to it stands.
    public sealed record Stamp(Status Status, string Head, int Rows, int Sealed, int? BrokenAt);

    public static Stamp? StampOf(Report r, double start, double end)
    {
        var last = r.Marks.LastOrDefault(m => m.Ts <= end);
        if (last is null) return null;
        var inside = r.Marks.Where(m => m.Row && m.Ts >= start && m.Ts <= end).ToList();
        // A break after the period's last line leaves the period's own rows as they were.
        var status = r.Status != Status.Broken ? r.Status : r.Gaps.Count == 0 ? Status.Intact : Status.Partial;
        if (r.FirstBreak is { } b && (b.Line == 0 || b.Line <= last.Line)) status = Status.Broken;
        return new Stamp(status, last.Hash.Length > 12 ? last.Hash[..12] : last.Hash, inside.Count,
                         inside.Count(m => m.Sealed), status == Status.Broken ? r.FirstBreak?.Line : null);
    }

    /// `LedgerVerify.Report` as the primitives Diagnostics takes.
    public static Wiring.Diagnostics.LedgerSummary ToDiagnostics(Report r, string? trouble) =>
        new(r.Status switch
        {
            Status.Empty => Wiring.Diagnostics.LedgerStatus.Empty,
            Status.Intact => Wiring.Diagnostics.LedgerStatus.Intact,
            Status.Partial => Wiring.Diagnostics.LedgerStatus.Partial,
            _ => Wiring.Diagnostics.LedgerStatus.Broken,
        }, r.Summary, r.ShortHead, trouble);
}
