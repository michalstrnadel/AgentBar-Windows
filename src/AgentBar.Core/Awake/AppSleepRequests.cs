namespace AgentBar.Core.Awake;

/// Apps that have asked Windows not to sleep right now — an editor exporting, a browser
/// downloading, a backup running. "Sleep When Agents Are Done" would cut such work
/// short, so Keep Awake reads them: as a trigger the person may switch on, and as a
/// reason to put off a sleep.
///
/// macOS lists them per process for anyone (`IOPMCopyAssertionsByProcess`). Windows lists
/// them only in `powercfg /requests`, and only to an elevated process. So the names are
/// read only when AgentBar itself runs elevated; otherwise the trigger is a platform gap
/// and the sleep check falls back to the system's aggregate execution state, which says
/// "something asks" but not who (`AgentBar.Awake.AppSleepRequestsProbe`).
///
/// Drivers and services hold these requests all the time for reasons of their own (an
/// audio stream, a network adapter) and do not count, nor do processes under the Windows
/// folder; installed apps do. AgentBar's own request never counts, and neither does one
/// an agent's CLI makes for itself, since the hooks already say, more precisely, when an
/// agent works. Unlike macOS there is no pid to find the parent from, so an agent is
/// recognised by the requester's own path.
public static class AppSleepRequests
{
    /// The `powercfg /requests` sections that keep the PC itself up. DISPLAY-only
    /// requests (a video playing) let the PC sleep once the screen does, so they are not
    /// work.
    public static readonly HashSet<string> SleepSections = new(StringComparer.OrdinalIgnoreCase) { "SYSTEM", "AWAYMODE", "EXECUTION" };

    public static readonly HashSet<string> AgentCLIs = new(StringComparer.OrdinalIgnoreCase)
    {
        "claude", "codex", "gemini", "qwen", "opencode", "cursor-agent", "copilot", "droid", "amp", "goose", "aider", "devin",
    };

    private static string[] Segments(string path) =>
        path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);

    /// The app an executable belongs to — the executable itself, Windows having no app
    /// bundle to stand for its helpers — or null for system processes.
    public static string? Owner(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var segments = Segments(path);
        // `C:\Windows\…` or `\Device\HarddiskVolume3\Windows\…`: the Windows folder sits
        // right under the volume.
        var volumeAt = segments.Length > 0 && segments[0].Equals("Device", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
        if (segments.Length > volumeAt && segments[volumeAt].Equals("Windows", StringComparison.OrdinalIgnoreCase)) return null;
        return path;
    }

    /// What a person calls an owner: "Premiere Pro", "robocopy".
    public static string NameOfOwner(string key)
    {
        var segments = Segments(key);
        var name = segments.Length > 0 ? segments[^1] : key;
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    public static bool IsAgent(string executable) =>
        Segments(executable).Any(s => AgentCLIs.Contains(s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s));

    /// The same executable, whatever the path's prefix: `\Device\HarddiskVolume3\X\a.exe`
    /// and `C:\X\a.exe` are one file to us. Compared from the volume down.
    public static bool SameFile(string a, string b)
    {
        static string Tail(string p)
        {
            var s = Segments(p);
            var skip = s.Length > 0 && s[0].Equals("Device", StringComparison.OrdinalIgnoreCase) ? 2
                : s.Length > 0 && s[0].Length == 2 && s[0][1] == ':' ? 1 : 0;
            return string.Join('\\', s.Skip(skip));
        }
        return Tail(a).Equals(Tail(b), StringComparison.OrdinalIgnoreCase);
    }

    /// The names of the apps asking, sorted, from `powercfg /requests` output. Sections
    /// are `NAME:` lines; a request is a `[PROCESS] path` line followed by its reason.
    /// `[DRIVER]` and `[SERVICE]` entries are system work and never count.
    public static List<string> Asking(string powercfgOutput, string ownExecutable)
    {
        var owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? section = null;
        foreach (var raw in powercfgOutput.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length > 1 && line.EndsWith(':') && !line.StartsWith('[') && line[..^1].All(c => char.IsAsciiLetterUpper(c)))
            {
                section = line[..^1];
                continue;
            }
            if (section is null || !SleepSections.Contains(section)) continue;
            const string tag = "[PROCESS]";
            if (!line.StartsWith(tag, StringComparison.OrdinalIgnoreCase)) continue;
            var path = line[tag.Length..].Trim();
            if (path.Length == 0 || SameFile(path, ownExecutable) || IsAgent(path)) continue;
            if (Owner(path) is { } key) owners.Add(key);
        }
        return owners.Select(NameOfOwner).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// EXECUTION_STATE bits (winnt.h), for the aggregate fallback.
    public const uint EsSystemRequired = 0x00000001;
    public const uint EsAwayModeRequired = 0x00000040;

    /// The aggregate fallback: does anything hold the PC up? Read only while AgentBar holds
    /// nothing itself, so its own request is not what answers.
    public static bool AnyoneAsking(uint systemExecutionState) =>
        (systemExecutionState & (EsSystemRequired | EsAwayModeRequired)) != 0;
}
