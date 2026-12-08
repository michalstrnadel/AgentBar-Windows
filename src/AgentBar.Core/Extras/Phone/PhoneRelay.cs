using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Blast;
using AgentBar.Core.Requests;

namespace AgentBar.Core.Extras;

/// Approvals on the phone, through ntfy — the pure pieces (macOS `PhoneRelay`'s tested
/// half). The state and the network live in `PhoneRelayEngine`; the HTTP and the timers
/// in the app (`AgentBar.Extras.PhoneRelayHost`).
///
/// The one feature in AgentBar that sends anything about your work off the PC, so
/// it is written around what that costs rather than around what it can do:
///
/// - **Off by default, and off means silent.** No request is made, no timer runs,
///   nothing is polled, until the person switches it on on its own Settings page.
/// - **Only what wants an answer, and by default only when you are away** — the
///   same test `Notifier` applies to a banner, because a phone buzzing for a prompt
///   the island is already showing you is noise, not reach.
/// - **You cannot approve what you cannot read.** Allow goes along only with a
///   shell command that went along whole: not truncated, no control characters, no
///   invisible character the hook's JSON dropped. An edit, a write, a plan, a
///   command too long for a phone — and everything in *Private* mode, where the
///   push says which agent waits in which project and nothing else — gets Deny only.
/// - **The topic is the key.** ntfy topics are open to whoever knows their name, so
///   the name is 130 random bits, never something a person picked, and the page
///   says in as many words that anyone holding it can read and answer. A server
///   of your own with an access token is the stronger setup and is supported.
/// - **A reply answers exactly one request, once.** Every push carries a fresh
///   one-time token; a reply is honoured only while that same request — same file,
///   same identity — is still pending, and only with a verb that push offered.
///   A replayed, late or forged reply answers nothing.
///
/// A tap lands in the seam every other surface uses, `AgentActions.Answer`, and is
/// written to the ledger as the person's own decision, `via: "phone"`.
public static class PhoneRelay
{
    public enum When
    {
        /// Screen locked, or no keyboard or mouse for two minutes.
        Away,
        Always,
    }

    public enum Detail
    {
        /// The command goes along, and so Allow can be offered.
        Full,
        /// Agent and project only. Deny only.
        Private,
    }

    public static string Raw(this When w) => w == When.Always ? "always" : "away";
    public static string Raw(this Detail d) => d == Detail.Private ? "private" : "full";
    public static When? WhenFromRaw(string? s) => s switch { "away" => When.Away, "always" => When.Always, _ => null };
    public static Detail? DetailFromRaw(string? s) => s switch { "full" => Detail.Full, "private" => Detail.Private, _ => null };

    public const string DefaultServer = "https://ntfy.sh";
    /// How long the person has to have left the machine alone before a request is
    /// theirs to answer from the phone. Two minutes, the same as `Notifier`'s
    /// quiet summary — one idea of "away" in the app, not two.
    public const double AwayAfter = 120;
    /// The longest command a push carries whole. ntfy takes 4 096 bytes; this
    /// leaves room for the title and the agent's name, and a command longer than
    /// this is not one anybody reads properly on a phone anyway.
    public const int CommandLimit = 1_200;
    /// The most chips a push names (the island's chip row shows as many).
    private const int ChipsShown = 5;

    // MARK: - Topic, nonce

    /// `agentbar-` and 26 characters of base-32: 130 bits, lower case so it reads
    /// the same typed into the ntfy app by hand.
    public static string NewTopic() => "agentbar-" + Base32(RandomNumberGenerator.GetBytes(17))[..26];

    public static bool ValidTopic(string? t) =>
        t is not null && t.Length >= 20 && t.Length <= 64
        && t.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');

    public static string NewNonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public static string Base32(IReadOnlyList<byte> bytes)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz234567";
        var out_ = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = ((buffer << 8) | b) & 0xFFFF; bits += 8;
            while (bits >= 5)
            {
                out_.Append(alphabet[(buffer >> (bits - 5)) & 31]); bits -= 5;
            }
        }
        if (bits > 0) out_.Append(alphabet[(buffer << (5 - bits)) & 31]);
        return out_.ToString();
    }

    // MARK: - Server

    /// The server as a URL AgentBar will talk to: https anywhere, plain http only to
    /// this machine or a private network — a self-hosted ntfy on the LAN or a
    /// tailnet is a legitimate setup, a cleartext hop across the internet is not.
    public static Uri? ServerUrl(string? raw)
    {
        if (raw is null) return null;
        var trimmed = raw.Trim().Trim('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var url)) return null;
        if (string.IsNullOrEmpty(url.Host) || url.Query.Length > 0 || url.Fragment.Length > 0 || url.UserInfo.Length > 0)
            return null;
        return url.Scheme.ToLowerInvariant() switch
        {
            "https" => url,
            "http" => IsPrivateHost(url.Host) ? url : null,
            _ => null,
        };
    }

    public static bool IsPrivateHost(string host)
    {
        var h = host.ToLowerInvariant();
        if (h == "localhost" || h.EndsWith(".local") || h.EndsWith(".ts.net") || h is "::1" or "[::1]") return true;
        var parts = h.Split('.');
        if (parts.Length != 4) return false;
        var n = new int[4];
        for (var i = 0; i < 4; i++)
        {
            if (parts[i].Length == 0 || parts[i].Length > 3 || !parts[i].All(char.IsAsciiDigit)) return false;
            n[i] = int.Parse(parts[i], CultureInfo.InvariantCulture);
            if (n[i] > 255) return false;
        }
        return (n[0], n[1]) switch
        {
            (10, _) or (127, _) or (192, 168) => true,
            (172, var b) when b is >= 16 and <= 31 => true,
            (100, var b) when b is >= 64 and <= 127 => true, // CGNAT: Tailscale
            _ => false,
        };
    }

    /// The server's base without a trailing slash, for appending a topic to.
    public static string Base(Uri server) =>
        server.GetLeftPart(UriPartial.Authority) + server.AbsolutePath.TrimEnd('/');

    /// Where the phone's buttons post their replies: a second topic the phone never
    /// subscribes to, so its own taps do not arrive as notifications.
    public static string ReplyUrl(Uri server, string topic) => $"{Base(server)}/{topic}-answers";

    /// ntfy's poll endpoint on the reply topic.
    public static string PollUrl(Uri server, string topic, string? since) =>
        $"{ReplyUrl(server, topic)}/json?poll=1&since={Uri.EscapeDataString(since ?? "30s")}";

    // MARK: - The fence

    /// Whether a request that just arrived should go to the phone now.
    public static bool ShouldPush(When when, double idle, bool locked) => when switch
    {
        When.Always => true,
        _ => locked || idle >= AwayAfter,
    };

    /// A command a person can read whole on a phone: short enough to go along
    /// untruncated, and nothing in it that a lock screen draws as something else —
    /// no control characters but line breaks and tabs, no invisible format
    /// characters (a zero-width space makes `rm` and `r​m` look alike).
    public static bool Readable(string? command)
    {
        if (string.IsNullOrEmpty(command)) return false;
        if (new StringInfo(command).LengthInTextElements > CommandLimit) return false;
        // A lone surrogate is drawn as a replacement box: what the phone would show
        // is not what would run.
        if (HasLoneSurrogate(command)) return false;
        foreach (var r in command.EnumerateRunes())
        {
            if (r.Value is '\n' or '\t') continue;
            var cat = Rune.GetUnicodeCategory(r);
            if (cat is UnicodeCategory.Control or UnicodeCategory.Format) return false;
        }
        return true;
    }

    private static bool HasLoneSurrogate(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])) return true;
                i++;
            }
            else if (char.IsLowSurrogate(s[i])) return true;
        }
        return false;
    }

    /// The verbs a push for this request offers. A plan's Allow is a keystroke in
    /// the session's own dialog, which a phone cannot make; a question's answer is
    /// a list of labels, which a notification button cannot carry; and Allow goes
    /// only with a command that went along whole (`Readable`) and reaches nothing
    /// the island would make you hold Allow for long (`BlastRadius`, High): a
    /// tap on a lock screen is the least deliberate answer there is.
    public static IReadOnlyList<string> Verbs(ApprovalRequest request, Detail detail)
    {
        if (request.Questions is not null) return Array.Empty<string>();
        if (request.IsPlanRequest) return new[] { "deny" };
        if (detail != Detail.Full || request.DroppedInvisible
            || request.Context is not ApprovalContext.Bash bash || !Readable(bash.Command)
            || BlastRadius.SeverityOf(BlastRadius.Chips(request, request.Cwd)) >= BlastRadius.Severity.High)
            return new[] { "deny" };
        return new[] { "allow", "deny" };
    }

    /// "deletes, outside repo" (`BlastChipsView.Plain`, which lives in the app).
    public static string PlainChips(IReadOnlyList<BlastRadius.Chip> chips) =>
        string.Join(", ", chips.Take(ChipsShown).Select(c => c.Label));

    /// What the push says. Private: who waits where, nothing more. Full: the
    /// command whole when it is readable, otherwise the one-line summary and a
    /// note that the rest is on the PC — which is also why it then has no Allow.
    public static string Body(ApprovalRequest request, string project, string agentName, Detail detail)
    {
        var place = project.Length == 0 ? "" : $" in {project}";
        if (detail != Detail.Full)
            return $"{agentName} is waiting for you{place}. Open the PC to see what it wants.";
        if (request.Context is ApprovalContext.Bash bash && Readable(bash.Command) && !request.DroppedInvisible)
        {
            var chips = BlastRadius.Chips(request, request.Cwd);
            var reach = chips.Count == 0 ? "" : $" · {PlainChips(chips)}";
            return $"{agentName}{place}{reach}:\n{bash.Command}";
        }
        if (request.IsPlanRequest)
            return $"{agentName}{place} has a plan ready. Read it on the PC to approve it.";
        var line = request.Display.Replace("\n", " ");
        var info = new StringInfo(line);
        if (info.LengthInTextElements > 300) line = info.SubstringByTextElements(0, 299) + "…";
        return $"{agentName}{place}: {line}\nAllow it on the PC, where you can read all of it.";
    }

    /// The push's title.
    public static string Title(ApprovalRequest request, string agentName) =>
        request.IsPlanRequest ? $"{agentName} has a plan" : $"{agentName} needs approval";

    /// The JSON ntfy's publish endpoint takes. Each button is an `http` action that
    /// posts `<verb> <nonce>` to the reply topic and clears the notification.
    public static JsonObject PublishBody(string topic, Uri server, string title, string message,
                                         IReadOnlyList<string> verbs, string nonce, bool plan, string? token)
    {
        var reply = ReplyUrl(server, topic);
        var actions = new JsonArray();
        foreach (var verb in verbs)
        {
            var a = new JsonObject
            {
                ["action"] = "http",
                ["label"] = verb == "allow" ? "Allow" : (plan ? "Keep planning" : "Deny"),
                ["url"] = reply,
                ["method"] = "POST",
                ["body"] = $"{verb} {nonce}",
                ["clear"] = true,
            };
            if (!string.IsNullOrEmpty(token)) a["headers"] = new JsonObject { ["Authorization"] = $"Bearer {token}" };
            actions.Add(a);
        }
        return new JsonObject
        {
            ["topic"] = topic,
            ["title"] = title,
            ["message"] = message,
            ["priority"] = 4,
            ["tags"] = new JsonArray("robot"),
            ["actions"] = actions,
        };
    }

    /// The round-trip test's single button: `ping <nonce>` to the reply topic.
    public static JsonObject TestBody(string topic, Uri server, string nonce, string? token)
    {
        var body = PublishBody(topic, server, "AgentBar",
            "This is where an approval will arrive. Tap to confirm the way back works.",
            Array.Empty<string>(), nonce, false, token);
        var action = new JsonObject
        {
            ["action"] = "http",
            ["label"] = "Tap to confirm",
            ["url"] = ReplyUrl(server, topic),
            ["method"] = "POST",
            ["body"] = $"ping {nonce}",
            ["clear"] = true,
        };
        if (!string.IsNullOrEmpty(token)) action["headers"] = new JsonObject { ["Authorization"] = $"Bearer {token}" };
        body["actions"] = new JsonArray(action);
        return body;
    }

    public sealed record Reply(string Id, string Verb, string Nonce);

    private static readonly HashSet<string> ReplyVerbs = new() { "allow", "deny", "ping" };

    /// ntfy's poll answer: one JSON object per line. Everything that is not a
    /// `message` event of exactly `<verb> <32 hex>` is not a reply and is dropped.
    public static IReadOnlyList<Reply> ParseReplies(string data)
    {
        var replies = new List<Reply>();
        foreach (var line in data.Split('\n'))
        {
            if (line.Trim().Length == 0) continue;
            JsonObject? o;
            try { o = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { continue; }
            if (o is null
                || o["event"] is not JsonValue ev || !ev.TryGetValue(out string? evName) || evName != "message"
                || o["id"] is not JsonValue idv || !idv.TryGetValue(out string? id) || id is null
                || o["message"] is not JsonValue mv || !mv.TryGetValue(out string? text) || text is null)
                continue;
            var parts = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !ReplyVerbs.Contains(parts[0])
                || parts[1].Length != 32 || !parts[1].All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
                continue;
            replies.Add(new Reply(id, parts[0], parts[1]));
        }
        return replies;
    }

    /// One push still waiting for a tap.
    public sealed record Pending(string FileName, string Identity, IReadOnlySet<string> Verbs);

    /// The whole trust decision for a tap on the phone, as a function: which
    /// request, if any, this reply may answer. The nonce must be one this PC
    /// issued and has not spent, the verb one that push offered, and the request
    /// in that file still the one the push was about — a file name reused by the
    /// next tool of the turn holds a request the person never read.
    public static ApprovalRequest? Target(Reply reply, Pending? pending, IReadOnlyList<ApprovalRequest> requests)
    {
        if (pending is null || !pending.Verbs.Contains(reply.Verb)) return null;
        return requests.FirstOrDefault(r => r.FileName == pending.FileName && r.Identity == pending.Identity);
    }

    /// What the ntfy app opens to subscribe, for the QR code on the page.
    public static string SubscribeLink(string server, string topic)
    {
        if (ServerUrl(server) is not { } url) return "";
        var port = url.IsDefaultPort ? "" : $":{url.Port}";
        var secure = url.Scheme == "https" ? "" : "?secure=false";
        return $"ntfy://{url.Host}{port}{url.AbsolutePath.TrimEnd('/')}/{topic}{secure}";
    }
}
