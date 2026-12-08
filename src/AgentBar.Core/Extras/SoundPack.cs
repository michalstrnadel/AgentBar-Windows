namespace AgentBar.Core.Extras;

/// Your own sounds: a file in `%USERPROFILE%\.agentbar\sounds\` named after a cue
/// replaces that cue, and a cue with no file keeps the synthesized one.
///
/// The names are the cues' raw values and they are a contract — somebody's folder of
/// files depends on them:
///
///   permission  a session starts waiting on an approval
///   question    a session asks a question
///   done        a working session finishes (and the Test button)
///   ack         an answer you gave actually reached disk
///
/// …with one of `wav`, `mp3`, `wma`, `m4a` (what Windows' Media Foundation plays out of
/// the box; macOS's `aiff` and `caf` are not). Nothing about *when* a cue plays changes:
/// `SoundCenter` still decides that — edges only, a cooldown, silent while the screen is
/// locked, off by default — and this only answers "which sound".
///
/// Two ceilings, because a folder is a place people drop whatever they have. A file over
/// **2 MB** is never opened, and one longer than **3 seconds** is never played: a cue is
/// a knock on the door, and a ten-minute mp3 renamed `done.mp3` would otherwise be a
/// ten-minute song after every turn, with no way to stop it short of quitting. Either way
/// the cue falls back to the synthesized one rather than going silent.
public static class SoundPack
{
    /// In the order they are preferred when one cue has more than one file.
    /// Uncompressed first: nothing to decode, nothing to go wrong.
    public static readonly IReadOnlyList<string> Extensions = new[] { "wav", "mp3", "wma", "m4a" };
    public const long MaxBytes = 2 * 1024 * 1024;
    public const double MaxSeconds = 3.0;

    public static string Directory(string? root = null) => Path.Combine(root ?? Home.AgentBarHome.Root(), "sounds");

    /// One file in the folder, as much of it as choosing needs. The modification time is
    /// part of it so a file replaced by another of the same size is noticed.
    public sealed record Entry(string Name, long Size, double Modified = 0);

    /// Why a file that is named right is still not played.
    public enum Refusal { TooLarge, TooLong, Unreadable }

    public static string Words(this Refusal r) => r switch
    {
        Refusal.TooLarge => "over 2 MB",
        Refusal.TooLong => "longer than 3 s",
        _ => "not a sound Windows can play",
    };

    /// `File`: this file is the cue, as far as a listing can tell. `Refused`: named for
    /// the cue, and refused before it was ever opened.
    public sealed record Choice(Entry Entry, Refusal? Refused = null);

    /// Directory listing → which file each cue would use.
    ///
    /// Case does not matter (`Done.WAV` is `done.wav`, as NTFS agrees), hidden files and
    /// anything not named for a cue are ignored, and where one cue has several files the
    /// first acceptable one in `Extensions` order wins. A cue whose only files are too
    /// large says so rather than disappearing from the answer, because "why is my sound
    /// not playing" is the question this has to be able to answer.
    public static Dictionary<SoundCue, Choice> Resolve(IEnumerable<Entry> entries)
    {
        var candidates = new Dictionary<SoundCue, List<(int Rank, Entry Entry)>>();
        foreach (var entry in entries)
        {
            if (entry.Name.StartsWith('.')) continue;
            var dot = entry.Name.LastIndexOf('.');
            if (dot <= 0) continue;
            var ext = entry.Name[(dot + 1)..].ToLowerInvariant();
            var rank = Extensions.ToList().IndexOf(ext);
            if (rank < 0 || SoundCues.FromRaw(entry.Name[..dot].ToLowerInvariant()) is not { } cue) continue;
            if (!candidates.TryGetValue(cue, out var list)) candidates[cue] = list = new();
            list.Add((rank, entry));
        }
        var outp = new Dictionary<SoundCue, Choice>();
        foreach (var (cue, list) in candidates)
        {
            var ordered = list.OrderBy(x => x.Rank).ThenBy(x => x.Entry.Name, StringComparer.Ordinal).ToList();
            var fits = ordered.FirstOrDefault(x => x.Entry.Size <= MaxBytes);
            outp[cue] = fits.Entry is not null ? new Choice(fits.Entry) : new Choice(ordered[0].Entry, Refusal.TooLarge);
        }
        return outp;
    }

    /// What is in the folder now. A missing folder is an empty one — that is the state
    /// every install starts in.
    public static List<Entry> Listing(string? dir = null)
    {
        dir ??= Directory();
        try
        {
            return new DirectoryInfo(dir).EnumerateFiles()
                .Where(f => (f.Attributes & FileAttributes.Hidden) == 0 && !f.Name.StartsWith('.'))
                .Select(f => new Entry(f.Name, f.Length, new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds() / 1000.0))
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new List<Entry>();
        }
    }

    /// A WAV's duration from its header — the samples are never read, so a long file
    /// costs a header parse and nothing more. Mono or stereo only: a file with a dozen
    /// channels is not a cue anybody made on purpose. Null when it is not a WAV this can
    /// read (other formats are timed by the player when it opens them).
    public static double? WavSeconds(ReadOnlySpan<byte> header, long fileLength)
    {
        if (header.Length < 12 || !header[..4].SequenceEqual("RIFF"u8) || !header[8..12].SequenceEqual("WAVE"u8))
            return null;
        int? channels = null, byteRate = null;
        var pos = 12;
        while (pos + 8 <= header.Length)
        {
            var id = header.Slice(pos, 4);
            var size = BitConverter.ToInt32(header.Slice(pos + 4, 4));
            if (size < 0) return null;
            if (id.SequenceEqual("fmt "u8) && pos + 8 + 16 <= header.Length)
            {
                channels = BitConverter.ToInt16(header.Slice(pos + 10, 2));
                byteRate = BitConverter.ToInt32(header.Slice(pos + 16, 4));
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (channels is not (1 or 2) || byteRate is not > 0) return null;
                var bytes = Math.Min(size, fileLength - pos - 8);
                return bytes <= 0 ? null : (double)bytes / byteRate.Value;
            }
            pos += 8 + size + (size & 1);
        }
        return null;
    }

    /// Whether a WAV file would be played: null when it would, else why not. Other
    /// formats return null here and are timed when opened.
    public static Refusal? ProbeWav(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaxBytes) return Refusal.TooLarge;
            var head = new byte[Math.Min(4096, info.Length)];
            using (var f = File.OpenRead(path)) f.ReadExactly(head);
            return WavSeconds(head, info.Length) switch
            {
                null => Refusal.Unreadable,
                > MaxSeconds => Refusal.TooLong,
                _ => null,
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return Refusal.Unreadable;
        }
    }

    /// The line under "Your own sounds" in Settings: which cues are yours, and which
    /// files were passed over and why. `probe` is injectable so the wording can be tested
    /// without audio files.
    public static string Summary(IEnumerable<Entry> entries, Func<Entry, Refusal?> probe)
    {
        var yours = new List<string>();
        var passed = new List<string>();
        var choices = Resolve(entries);
        foreach (var cue in SoundCues.All)
        {
            if (!choices.TryGetValue(cue, out var choice)) continue;
            var refusal = choice.Refused ?? probe(choice.Entry);
            if (refusal is { } r) passed.Add($"{choice.Entry.Name} ({r.Words()})");
            else yours.Add(cue.Raw());
        }
        var line = yours.Count == 0
            ? "All four are AgentBar's. Name a file permission, question, done or ack (.wav, .mp3, .wma, .m4a) to replace one."
            : $"Yours: {List(yours)}. The rest are AgentBar's.";
        if (passed.Count > 0) line += $" Passed over, so AgentBar's plays instead: {List(passed)}.";
        return line;
    }

    private static string List(List<string> items) =>
        items.Count <= 1 ? items.FirstOrDefault() ?? "" : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];
}
