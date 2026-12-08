using System.Globalization;
using System.Text;

namespace AgentBar.Core.Agents;

/// How an agent's mark is drawn. Core holds the kind and a resource key only; the app
/// owns the pixels (`src/AgentBar/Resources/art/`, loaded by key through `ArtCatalog`).
public enum ArtworkKind
{
    /// Multi-frame full-color sprite sheet played at `Fps`.
    Frames,
    /// Like `Frames`, but frame 0 is a resting-only mark (shown when the agent is
    /// idle/done) and the animation loops over frames 1…N while working.
    MarkFrames,
    /// Clawd: frames for the walk (frame 0 rests), plus a scene for each thing a
    /// session can be seen doing.
    Clawd,
    /// Single monochrome mark, tinted with the brand; animated as a bob.
    TintedMark,
    /// Single full-color mark; animated as a bob.
    ColorMark,
    /// Full-color app-icon-style mark on an opaque dark plate; templates as a knockout
    /// (plate becomes ink, bright artwork is cut out). Animated as a bob.
    AppIconMark,
    /// One letter knocked out of a filled rounded square, drawn rather than shipped:
    /// the mark of an agent AgentBar has never heard of, so a row written by any tool
    /// still gets a face that is its own and not Claude's.
    Monogram,
}

/// An agent's mark: what kind, where its art lives, and how fast it plays.
/// `Letter` is set only for `Monogram` (one character, already upper-cased).
public sealed record AgentArtwork(ArtworkKind Kind, string ResourceKey, double Fps = 0, string? Letter = null);

public enum AgentOpenKind
{
    /// Start or bring forward a desktop app: `Target` is its display name, `Exe` the
    /// executable to look for (Start menu shortcut, App Paths, or a running process).
    App,
    /// Bring the user's terminal forward (the session's own window when it can be found).
    Terminal,
    /// Web-only agents: open `Target` in the default browser.
    Url,
}

/// What a click on an agent's row or its Open entry does on Windows. macOS opened by
/// bundle identifier or `open -a <name>`; Windows has neither, so an app is named by
/// what a person would find in the Start menu and the exe it runs as.
public sealed record AgentOpenAction(AgentOpenKind Kind, string Target = "", string Exe = "")
{
    public static AgentOpenAction App(string name, string exe) => new(AgentOpenKind.App, name, exe);
    public static readonly AgentOpenAction Terminal = new(AgentOpenKind.Terminal);
    public static AgentOpenAction Url(string url) => new(AgentOpenKind.Url, url);
}

/// Everything AgentBar knows about one AI coding agent.
/// Adding an agent = one entry in `Agent.All` + a sprite + (optionally) hooks.
public sealed record Agent
{
    public required string Id { get; init; }
    public required string Name { get; init; }

    /// The brand colour as `0xAARRGGBB`. Ignored when `UsesLabelColor`.
    public required uint Brand { get; init; }

    /// The brand is monochrome (Cursor, OpenCode): draw in the surface's own label
    /// colour, so it reads on a light and a dark taskbar alike.
    public bool UsesLabelColor { get; init; }

    public required AgentArtwork Artwork { get; init; }
    public required AgentOpenAction Open { get; init; }

    /// Windows virtual-key codes posted to approve a permission prompt in the agent's
    /// own UI (`VK_RETURN` = 0x0D, `'Y'` = 0x59). null = no keystroke backend (Claude
    /// has the native hook path; a generic agent is a stranger).
    public IReadOnlyList<ushort>? ApproveKeys { get; init; }

    /// The command that starts this agent in a terminal, if it has one. null for the
    /// agents that only exist as an app or in somebody's cloud — the launcher does not
    /// offer those, because it could not start them.
    public string? Cli { get; init; }

    /// Whether that command takes the prompt as a plain argument.
    ///
    /// **Verified, not assumed** — each `true` here was read out of the tool's own
    /// `--help`. Copilot, OpenCode and Qwen document a prompt *flag* for their
    /// non-interactive modes, which is a different thing: guessing would start a
    /// session that runs once and exits with the work half done, so they open in the
    /// directory and wait for you to type.
    public bool TakesPrompt { get; init; }

    public const ushort VkReturn = 0x0D;
    public const ushort VkY = 0x59;

    public static readonly IReadOnlyList<Agent> All = new[]
    {
        new Agent
        {
            Id = "claude", Name = "Claude", Brand = 0xFFD97757,
            Artwork = new(ArtworkKind.Clawd, "claude", Fps: 12.5),
            Open = AgentOpenAction.App("Claude", "claude.exe"),
            ApproveKeys = null,
            Cli = "claude", TakesPrompt = true,             // claude [options] [prompt]
        },
        new Agent
        {
            Id = "codex", Name = "Codex", Brand = 0xFF10A37F,
            Artwork = new(ArtworkKind.MarkFrames, "codex", Fps: 11),
            Open = AgentOpenAction.Terminal,
            // Return confirms the preselected "1. Yes, proceed (y)" — once, never
            // "don't ask again". Measured on codex-cli 0.157.0 at a real escalation
            // prompt (#1). Since 0.155 its PermissionRequest hook answers first; this
            // is the fallback for a session that started without the hook.
            ApproveKeys = new[] { VkReturn },
            Cli = "codex", TakesPrompt = true,              // codex [OPTIONS] [PROMPT]
        },
        new Agent
        {
            Id = "copilot", Name = "Copilot", Brand = 0xFF8250DF,
            Artwork = new(ArtworkKind.Frames, "copilot", Fps: 11),
            Open = AgentOpenAction.Terminal,
            ApproveKeys = new[] { VkY, VkReturn },          // "y" then Return
            Cli = "copilot",                                // -p is non-interactive only
        },
        new Agent
        {
            Id = "antigravity", Name = "Antigravity", Brand = 0xFF4285F4,
            Artwork = new(ArtworkKind.MarkFrames, "antigravity", Fps: 11),
            Open = AgentOpenAction.App("Antigravity", "Antigravity.exe"),
            // Return — the approval dialog preselects "Yes, allow this time".
            ApproveKeys = new[] { VkReturn },
        },
        // Hook-driven live status (Cursor: ~/.cursor/hooks.json; Gemini CLI: hooks).
        new Agent
        {
            Id = "cursor", Name = "Cursor", Brand = 0xFF000000,
            UsesLabelColor = true,                          // monochrome brand; adapt to the surface
            Artwork = new(ArtworkKind.AppIconMark, "cursor"),
            Open = AgentOpenAction.Terminal,
            Cli = "cursor-agent", TakesPrompt = true,       // agent [options] [prompt...]
        },
        new Agent
        {
            Id = "gemini", Name = "Gemini", Brand = 0xFF1A80FD, // CLI icon blue
            Artwork = new(ArtworkKind.ColorMark, "gemini"),
            Open = AgentOpenAction.Terminal,
            Cli = "gemini", TakesPrompt = true,             // gemini [query..]
        },
        // Hook-driven live status: Qwen Code speaks Claude-style hooks
        // (~/.qwen/settings.json), OpenCode loads a JS plugin.
        new Agent
        {
            Id = "qwen", Name = "Qwen", Brand = 0xFF615CED,
            Artwork = new(ArtworkKind.TintedMark, "qwen"),
            Open = AgentOpenAction.Terminal,
            Cli = "qwen",                                   // prompt argument unverified
        },
        new Agent
        {
            Id = "opencode", Name = "OpenCode", Brand = 0xFF000000,
            UsesLabelColor = true,                          // monochrome brand; adapt to the surface
            Artwork = new(ArtworkKind.AppIconMark, "opencode"),
            Open = AgentOpenAction.Terminal,
            Cli = "opencode",                               // `run` is non-interactive only
        },
        // Cloud-only: rows come from the external poller (scripts/cloud), never hooks.
        new Agent
        {
            Id = "devin", Name = "Devin", Brand = 0xFF2B80FF,
            Artwork = new(ArtworkKind.TintedMark, "devin"),
            Open = AgentOpenAction.Url("https://app.devin.ai"),
        },
    };

    /// The agent a row names. A known id is that agent; an empty id is Claude, the
    /// protocol's documented default for a file with no `agent` key (Claude Code's hooks
    /// predate the field). Anything else is an agent somebody wired up themselves, and
    /// it gets a generic entry of its own — it used to get `All[0]`, so an `aider` row
    /// wore the crab, said "Claude needs approval" and opened Claude Desktop when clicked.
    public static Agent ById(string id, string name = "")
    {
        if (string.IsNullOrEmpty(id)) return All[0];
        foreach (var a in All) if (a.Id == id) return a;
        return Generic(id, name);
    }

    /// An agent known only by the id a writer chose. Everything here is the least
    /// AgentBar can promise about a stranger: the terminal is where it probably runs,
    /// there is no command to launch it with, and above all `ApproveKeys` stays null —
    /// posting Return into a terminal we know nothing about could approve something
    /// nobody read. Never added to `All`, so it cannot appear in the Open menu or the
    /// launcher.
    public static Agent Generic(string id, string name)
    {
        var shown = string.IsNullOrEmpty(name) ? TitleCased(id) : name;
        return new Agent
        {
            Id = id,
            Name = string.IsNullOrEmpty(shown) ? id : shown,
            Brand = Hue(id),
            Artwork = new(ArtworkKind.Monogram, "", Letter: MonogramLetter(shown)),
            Open = AgentOpenAction.Terminal,
            ApproveKeys = null,
            Cli = null, TakesPrompt = false,
        };
    }

    /// The first letter or digit of `shown`, upper-cased; "?" when it has none.
    public static string MonogramLetter(string shown)
    {
        foreach (var r in shown.EnumerateRunes())
        {
            if (Rune.IsLetter(r) || Rune.IsNumber(r))
                return r.ToString().ToUpper(CultureInfo.InvariantCulture);
        }
        return "?";
    }

    /// "my-agent" → "My Agent".
    public static string TitleCased(string id) =>
        string.Join(" ", id.Split(new[] { '-', '_' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(w =>
            {
                var first = Text.Chars.Prefix(w, 1);
                return first.ToUpper(CultureInfo.InvariantCulture) + w[first.Length..];
            }));

    /// A brand colour that is the same on every launch and every machine, so an agent
    /// keeps its colour from one day to the next. .NET's `string.GetHashCode` is seeded
    /// per process and would repaint it at every launch; FNV-1a over the id's UTF-8
    /// bytes picks the hue instead. Saturation and brightness are held in the middle so
    /// the mark reads on a light taskbar and a dark island alike, and never shouts
    /// louder than the vendors' own colours beside it.
    public static uint Hue(string id)
    {
        var h = HueDegrees(id);
        return Argb.FromHsv(h / 360.0, 0.45, 0.72);
    }

    /// The FNV-1a hash of `id`'s UTF-8 bytes, mod 360.
    public static uint HueDegrees(string id)
    {
        uint h = 2_166_136_261;
        foreach (var b in Encoding.UTF8.GetBytes(id)) h = unchecked((h ^ b) * 16_777_619);
        return h % 360;
    }
}

/// `0xAARRGGBB` colours, the way Core carries them (WPF converts).
public static class Argb
{
    public static uint FromRgb(byte r, byte g, byte b, byte a = 0xFF) =>
        ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;

    public static byte A(uint argb) => (byte)(argb >> 24);
    public static byte R(uint argb) => (byte)(argb >> 16);
    public static byte G(uint argb) => (byte)(argb >> 8);
    public static byte B(uint argb) => (byte)argb;

    /// Hue, saturation and brightness in 0…1, as `NSColor(hue:saturation:brightness:)`.
    public static uint FromHsv(double h, double s, double v)
    {
        h = (h % 1 + 1) % 1 * 6;
        var i = (int)Math.Floor(h);
        var f = h - i;
        double p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        var (r, g, b) = i switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };
        return FromRgb(Byte(r), Byte(g), Byte(b));
    }

    /// (hue, saturation, brightness), each 0…1.
    public static (double H, double S, double V) ToHsv(uint argb)
    {
        double r = R(argb) / 255.0, g = G(argb) / 255.0, b = B(argb) / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var d = max - min;
        double h = 0;
        if (d > 0)
        {
            if (max == r) h = (g - b) / d % 6;
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h /= 6;
            if (h < 0) h += 1;
        }
        return (h, max == 0 ? 0 : d / max, max);
    }

    private static byte Byte(double x) => (byte)Math.Clamp(Math.Round(x * 255), 0, 255);
}
