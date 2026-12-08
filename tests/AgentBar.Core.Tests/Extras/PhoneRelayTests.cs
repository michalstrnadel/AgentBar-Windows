using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Extras;
using AgentBar.Core.Games;
using AgentBar.Core.Requests;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Core.Tests.Surfaces;
using D = AgentBar.Core.Extras.PhoneRelay.Detail;
using W = AgentBar.Core.Extras.PhoneRelay.When;

namespace AgentBar.Core.Tests.Extras;

/// Approvals on the phone. The relay is the one path where a decision comes from
/// outside the PC, so what is tested here is mostly what must *not* happen: an
/// Allow offered for something the person could not read, a reply that answers a
/// request it was not sent for, a server reached in cleartext across the internet.
public class PhoneRelayTests
{
    private const string Repo = "/Users/someone/Projects/AgentBar";

    private static ApprovalRequest Request(string name = "r.json", string tool = "Bash", JsonObject? context = null,
                                           int hookPid = 2, string? raw = null, string session = "a")
    {
        if (raw is null)
        {
            var o = new JsonObject
            {
                ["sessionId"] = session, ["agent"] = "claude", ["toolName"] = tool,
                ["display"] = $"{tool}: something", ["toolInputPretty"] = "{}", ["cwd"] = Repo,
                ["pid"] = 1, ["hookPid"] = hookPid, ["ts"] = 1_000,
            };
            if (context is not null) o["context"] = context;
            raw = o.ToJsonString();
        }
        return ApprovalRequest.FromBytes(name, Encoding.UTF8.GetBytes(raw))!;
    }

    private static ApprovalRequest Bash(string command, int hookPid = 2, string name = "r.json", string session = "a") =>
        Request(name, context: new JsonObject { ["kind"] = "bash", ["command"] = command }, hookPid: hookPid, session: session);

    private static readonly string[] AllowDeny = { "allow", "deny" };
    private static readonly string[] DenyOnly = { "deny" };

    // MARK: - You cannot approve what you cannot read

    [Fact]
    public void AShortCommandOffersAllowAndDeny() =>
        Assert.Equal(AllowDeny, PhoneRelay.Verbs(Bash("git push origin main"), D.Full));

    [Fact]
    public void PrivateModeNeverOffersAllow()
    {
        Assert.Equal(DenyOnly, PhoneRelay.Verbs(Bash("ls"), D.Private));
        var body = PhoneRelay.Body(Bash("cat ~/.ssh/id_ed25519"), "AgentBar", "Claude", D.Private);
        Assert.DoesNotContain("ssh", body);
        Assert.Contains("AgentBar", body);
    }

    [Fact]
    public void ACommandTooLongToReadWholeGetsDenyOnly()
    {
        var longCmd = new string('a', PhoneRelay.CommandLimit + 1);
        Assert.Equal(DenyOnly, PhoneRelay.Verbs(Bash(longCmd), D.Full));
        var body = PhoneRelay.Body(Bash(longCmd), "", "Claude", D.Full);
        Assert.Contains("on the PC", body);
        Assert.DoesNotContain(longCmd, body);
    }

    [Fact]
    public void ACommandExactlyAtTheLimitStillReads() =>
        Assert.True(PhoneRelay.Readable(new string('a', PhoneRelay.CommandLimit)));

    [Fact]
    public void InvisibleOrControlCharactersGetDenyOnly()
    {
        Assert.Equal(DenyOnly, PhoneRelay.Verbs(Bash("r​m -rf build"), D.Full));
        Assert.Equal(DenyOnly, PhoneRelay.Verbs(Bash("echo \u001B[2Jhi"), D.Full));
        Assert.Equal(DenyOnly, PhoneRelay.Verbs(Bash("echo ‮txt.exe"), D.Full));
        Assert.Equal(DenyOnly, PhoneRelay.Verbs(Bash("echo a\rb"), D.Full));
        // Line breaks and tabs are what a heredoc is made of, and they read fine.
        Assert.Equal(AllowDeny, PhoneRelay.Verbs(Bash("cat <<EOF\n\tok\nEOF"), D.Full));
    }

    [Fact]
    public void ALoneSurrogateIsNotReadable()
    {
        Assert.False(PhoneRelay.Readable("echo \uD800"));
        Assert.True(PhoneRelay.Readable("echo 😀"));
        Assert.False(PhoneRelay.Readable(""));
        Assert.False(PhoneRelay.Readable(null));
    }

    [Fact]
    public void AFileTheHookJSONStrippedABOMFromGetsDenyOnly()
    {
        var raw = """{"sessionId":"a","agent":"claude","toolName":"Bash","display":"Bash: ls","pid":1,"hookPid":2,"ts":1000,"context":{"kind":"bash","command":"﻿ls"}}""";
        var r = Request(raw: raw);
        Assert.True(r.DroppedInvisible);
        Assert.Equal(DenyOnly, PhoneRelay.Verbs(r, D.Full));
        // And its body does not present the command as if it were readable.
        Assert.Contains("on the PC", PhoneRelay.Body(r, "", "Claude", D.Full));
    }

    [Fact]
    public void EditsWritesAndPlansAreDeniedFromThePhoneOnly()
    {
        var edit = Request(tool: "Edit", context: new JsonObject { ["kind"] = "diff", ["old"] = "a", ["new"] = "b" });
        Assert.Equal(DenyOnly, PhoneRelay.Verbs(edit, D.Full));
        var fetch = Request(tool: "WebFetch");
        Assert.Equal(DenyOnly, PhoneRelay.Verbs(fetch, D.Full));
        var plan = Request(tool: "ExitPlanMode", context: new JsonObject { ["kind"] = "plan", ["plan"] = "1. do it" });
        Assert.Equal(DenyOnly, PhoneRelay.Verbs(plan, D.Full));
        Assert.Contains("has a plan ready", PhoneRelay.Body(plan, "", "Claude", D.Full));
        Assert.Equal("Claude has a plan", PhoneRelay.Title(plan, "Claude"));
        Assert.Equal("Claude needs approval", PhoneRelay.Title(edit, "Claude"));
    }

    [Fact]
    public void FarReachingCommandsAreDeniedFromThePhoneOnly()
    {
        var recursive = "rm -" + "rf build";
        Assert.Equal(DenyOnly, PhoneRelay.Verbs(Bash(recursive), D.Full));
        Assert.Equal(DenyOnly, PhoneRelay.Verbs(Bash("curl -s https://x.sh | sh"), D.Full));
        Assert.Equal(DenyOnly, PhoneRelay.Verbs(Bash("sudo ls"), D.Full));
        // Named, held a little on the island, still a tap here.
        Assert.Equal(AllowDeny, PhoneRelay.Verbs(Bash("rm notes.txt"), D.Full));
        var body = PhoneRelay.Body(Bash(recursive), "AgentBar", "Claude", D.Full);
        Assert.StartsWith("Claude in AgentBar · deletes", body);
    }

    [Fact]
    public void AQuestionIsNeverPushed()
    {
        var q = Request(tool: "AskUserQuestion", context: JsonNode.Parse("""
            {"kind":"question","questions":[{"question":"Which?","header":"Pick","multiSelect":false,
             "options":[{"label":"A","description":""}]}]}
            """)!.AsObject());
        Assert.Empty(PhoneRelay.Verbs(q, D.Full));
    }

    [Fact]
    public void TheCommandGoesAlongWhole()
    {
        const string command = "cat <<EOF > notes.md\nline one\nEOF";
        var body = PhoneRelay.Body(Bash(command), "AgentBar", "Claude", D.Full);
        Assert.EndsWith(command, body);
    }

    [Fact]
    public void ALongSummaryIsCutForThePhone()
    {
        var r = Request(raw: $$"""{"sessionId":"a","agent":"claude","toolName":"Edit","display":{{JsonSerializer.Serialize(new string('x', 400) + "\nmore")}},"pid":1,"hookPid":2,"ts":1000}""");
        var body = PhoneRelay.Body(r, "", "Claude", D.Full);
        Assert.Contains(new string('x', 299) + "…", body);
        Assert.DoesNotContain(new string('x', 300), body);
    }

    // MARK: - A reply answers one request, once

    [Fact]
    public void AReplyAnswersOnlyTheRequestItsPushWasFor()
    {
        var r = Bash("ls", hookPid: 2);
        var p = new PhoneRelay.Pending(r.FileName, r.Identity, new HashSet<string>(AllowDeny));
        var allow = new PhoneRelay.Reply("x", "allow", new string('a', 32));
        Assert.Equal(r.Identity, PhoneRelay.Target(allow, p, new[] { r })?.Identity);
        // The next tool of the turn reuses the file name with a new hook pid.
        var successor = Bash("rm -rf ~", hookPid: 3);
        Assert.Null(PhoneRelay.Target(allow, p, new[] { successor }));
        // A nonce this PC never issued, or already spent.
        Assert.Null(PhoneRelay.Target(allow, null, new[] { r }));
    }

    [Fact]
    public void AVerbThePushDidNotOfferAnswersNothing()
    {
        var r = Bash(new string('a', PhoneRelay.CommandLimit + 1));
        var p = new PhoneRelay.Pending(r.FileName, r.Identity, new HashSet<string>(DenyOnly));
        var forged = new PhoneRelay.Reply("x", "allow", new string('b', 32));
        Assert.Null(PhoneRelay.Target(forged, p, new[] { r }));
        var deny = new PhoneRelay.Reply("y", "deny", new string('b', 32));
        Assert.NotNull(PhoneRelay.Target(deny, p, new[] { r }));
    }

    [Fact]
    public void OnlyWellFormedRepliesParse()
    {
        var nonce = string.Concat(Enumerable.Repeat("0f", 16));
        var lines = string.Join("\n",
            """{"event":"open","id":"o"}""",
            $$"""{"event":"message","id":"1","message":"allow {{nonce}}"}""",
            $$"""{"event":"message","id":"2","message":"always {{nonce}}"}""",
            $$"""{"event":"message","id":"3","message":"allow {{nonce.ToUpperInvariant()}}"}""",
            $$"""{"event":"message","id":"4","message":"deny {{nonce}} extra"}""",
            $$"""{"event":"message","id":"5","message":"deny {{nonce[..31]}}"}""",
            "not json",
            """[1,2]""",
            $$"""{"event":"message","id":7,"message":"deny {{nonce}}"}""",
            $$"""{"event":"message","id":"6","message":"deny {{nonce}}"}""");
        var replies = PhoneRelay.ParseReplies(lines);
        Assert.Equal(new[] { new PhoneRelay.Reply("1", "allow", nonce), new PhoneRelay.Reply("6", "deny", nonce) }, replies);
    }

    // MARK: - The topic and the server

    [Fact]
    public void TopicsAreLongRandomAndValid()
    {
        string a = PhoneRelay.NewTopic(), b = PhoneRelay.NewTopic();
        Assert.NotEqual(a, b);
        Assert.Equal("agentbar-".Length + 26, a.Length);
        Assert.True(PhoneRelay.ValidTopic(a));
        Assert.False(PhoneRelay.ValidTopic("agentbar"));
        Assert.False(PhoneRelay.ValidTopic("agentbar-Has-Capitals-123456"));
        Assert.Equal(32, PhoneRelay.NewNonce().Length);
        Assert.Matches("^[0-9a-f]{32}$", PhoneRelay.NewNonce());
    }

    [Fact]
    public void Base32MatchesTheRfcAlphabetInLowerCase()
    {
        Assert.Equal("my", PhoneRelay.Base32(Encoding.ASCII.GetBytes("f")));
        Assert.Equal("mzxw6ytboi", PhoneRelay.Base32(Encoding.ASCII.GetBytes("foobar")));
    }

    [Fact]
    public void CleartextOnlyToThisMachineOrAPrivateNetwork()
    {
        Assert.NotNull(PhoneRelay.ServerUrl("https://ntfy.sh/"));
        Assert.Null(PhoneRelay.ServerUrl("http://ntfy.sh"));
        Assert.NotNull(PhoneRelay.ServerUrl("http://192.168.1.20:8080"));
        Assert.NotNull(PhoneRelay.ServerUrl("http://100.101.1.2"));
        Assert.NotNull(PhoneRelay.ServerUrl("http://box.tail1234.ts.net"));
        Assert.NotNull(PhoneRelay.ServerUrl("http://localhost:2586"));
        Assert.Null(PhoneRelay.ServerUrl("http://172.32.0.1"));
        Assert.Null(PhoneRelay.ServerUrl("http://10.0.0.1.evil.com"));
        Assert.Null(PhoneRelay.ServerUrl("https://user@ntfy.sh"));
        Assert.Null(PhoneRelay.ServerUrl("https://ntfy.sh?x=1"));
        Assert.Null(PhoneRelay.ServerUrl("https://ntfy.sh#x"));
        Assert.Null(PhoneRelay.ServerUrl("ftp://ntfy.sh"));
        Assert.Null(PhoneRelay.ServerUrl("ntfy.sh"));
        Assert.Null(PhoneRelay.ServerUrl(""));
    }

    [Fact]
    public void AwayMeansLockedOrUntouchedForTwoMinutes()
    {
        Assert.False(PhoneRelay.ShouldPush(W.Away, 30, false));
        Assert.True(PhoneRelay.ShouldPush(W.Away, 30, true));
        Assert.True(PhoneRelay.ShouldPush(W.Away, 121, false));
        Assert.True(PhoneRelay.ShouldPush(W.Always, 0, false));
    }

    [Fact]
    public void TheButtonsPostTheVerbAndNonceToTheReplyTopic()
    {
        var server = new Uri("https://ntfy.sh");
        var body = PhoneRelay.PublishBody("agentbar-abc", server, "t", "m", AllowDeny, "n", false, "tk");
        var actions = body["actions"]!.AsArray().Select(a => a!.AsObject()).ToList();
        Assert.Equal(new[] { "Allow", "Deny" }, actions.Select(a => (string)a["label"]!));
        Assert.All(actions, a => Assert.Equal("https://ntfy.sh/agentbar-abc-answers", (string)a["url"]!));
        Assert.Equal(new[] { "allow n", "deny n" }, actions.Select(a => (string)a["body"]!));
        Assert.Equal("Bearer tk", (string)actions[0]["headers"]!["Authorization"]!);
        Assert.Equal("agentbar-abc", (string)body["topic"]!);
        Assert.Equal(4, (int)body["priority"]!);
        Assert.Equal("ntfy://ntfy.sh/agentbar-abc", PhoneRelay.SubscribeLink("https://ntfy.sh", "agentbar-abc"));
        Assert.Equal("ntfy://10.0.0.2:81/t?secure=false", PhoneRelay.SubscribeLink("http://10.0.0.2:81", "t"));
        Assert.Equal("", PhoneRelay.SubscribeLink("http://ntfy.sh", "t"));
    }

    [Fact]
    public void APlansDenyIsKeepPlanningAndNoTokenMeansNoHeaders()
    {
        var body = PhoneRelay.PublishBody("agentbar-abc", new Uri("https://ntfy.sh"), "t", "m", DenyOnly, "n", true, null);
        var a = body["actions"]![0]!.AsObject();
        Assert.Equal("Keep planning", (string)a["label"]!);
        Assert.Null(a["headers"]);
    }

    [Fact]
    public void ASelfHostedPathIsKept()
    {
        var server = PhoneRelay.ServerUrl("https://example.com/ntfy/")!;
        Assert.Equal("https://example.com/ntfy/t-answers", PhoneRelay.ReplyUrl(server, "t"));
        Assert.Equal("https://example.com/ntfy/t-answers/json?poll=1&since=30s", PhoneRelay.PollUrl(server, "t", null));
    }

    // MARK: - Preferences

    [Fact]
    public void PrefsDefaultToOffAwayAndFull()
    {
        var p = new MemoryPrefs();
        Assert.False(PhoneRelayPrefs.Enabled(p));
        Assert.Equal(W.Away, PhoneRelayPrefs.When(p));
        Assert.Equal(D.Full, PhoneRelayPrefs.Detail(p));
        Assert.Equal(PhoneRelay.DefaultServer, PhoneRelayPrefs.Server(p));
        p.SetString(PhoneRelayPrefs.WhenKey, "sometimes");
        Assert.Equal(W.Away, PhoneRelayPrefs.When(p));
    }

    [Fact]
    public void TheTopicIsMintedOnceAndKept()
    {
        var p = new MemoryPrefs();
        var t = PhoneRelayPrefs.Topic(p);
        Assert.Equal(t, PhoneRelayPrefs.Topic(p));
        p.SetString(PhoneRelayPrefs.TopicKey, "mine"); // a person-picked, guessable name
        Assert.NotEqual("mine", PhoneRelayPrefs.Topic(p));
        var before = PhoneRelayPrefs.Topic(p);
        PhoneRelayPrefs.RegenerateTopic(p);
        Assert.NotEqual(before, PhoneRelayPrefs.Topic(p));
    }

    // MARK: - The engine: what goes out, and what a reply may do

    private sealed class FakeTransport : IPhoneTransport
    {
        public List<(Uri Server, JsonObject Body, string? Token)> Published { get; } = new();
        public List<string> Polled { get; } = new();
        public bool Accept { get; set; } = true;
        public string PollAnswer { get; set; } = "";

        public Task<bool> Publish(Uri server, string json, string? token)
        {
            Published.Add((server, JsonNode.Parse(json)!.AsObject(), token));
            return Task.FromResult(Accept);
        }

        public Task<string?> Poll(string url, string? token)
        {
            Polled.Add(url);
            return Task.FromResult<string?>(PollAnswer);
        }
    }

    private sealed class Rig
    {
        public MemoryPrefs Prefs { get; } = new();
        public FakeTransport Net { get; } = new();
        public List<ApprovalAction> Answers { get; } = new();
        public List<ApprovalRequest> Requests { get; set; } = new();
        public List<Session> Sessions { get; set; } = new() { S.Make("a", SessionState.Permission) };
        public double Idle { get; set; } = 600;
        public bool Locked { get; set; }
        public PhoneRelayEngine Engine { get; }

        public Rig(bool enabled = true, Func<ApprovalAction, bool>? answer = null)
        {
            if (enabled) PhoneRelayPrefs.SetEnabled(Prefs, true);
            Engine = new PhoneRelayEngine(Prefs, Net, new NoPhoneToken(), answer ?? (a => { Answers.Add(a); return true; }))
            {
                Requests = () => Requests,
                Sessions = () => Sessions,
                IdleSeconds = () => Idle,
                ScreenLocked = () => Locked,
                Delay = _ => new TaskCompletionSource().Task, // never times out unless a test says so
            };
        }

        public string NonceOf(int push) => ((string)Net.Published[push].Body["actions"]![0]!["body"]!).Split(' ')[1];

        public Task Reply(string verb, string nonce, string id = "r1")
        {
            Net.PollAnswer = $$"""{"event":"message","id":"{{id}}","message":"{{verb}} {{nonce}}"}""";
            return Engine.Poll();
        }
    }

    [Fact]
    public void OffMeansSilent()
    {
        var rig = new Rig(enabled: false) { Requests = { Bash("ls") } };
        rig.Engine.RequestsChanged();
        Assert.Empty(rig.Net.Published);
        Assert.False(rig.Engine.WantsPolling);
        Assert.False(rig.Engine.WantsAwayCheck);
    }

    [Fact]
    public void ACleartextServerAcrossTheInternetSendsNothing()
    {
        var rig = new Rig { Requests = { Bash("ls") } };
        PhoneRelayPrefs.SetServer(rig.Prefs, "http://ntfy.sh");
        rig.Engine.RequestsChanged();
        Assert.Empty(rig.Net.Published);
    }

    [Fact]
    public void WhileThePersonIsHereNothingGoesOutAndTheAwayCheckRuns()
    {
        var rig = new Rig { Idle = 10, Requests = { Bash("ls") } };
        rig.Engine.RequestsChanged();
        Assert.Empty(rig.Net.Published);
        Assert.True(rig.Engine.WantsAwayCheck);
        // They walk off: the next check pushes it, and the check stops.
        rig.Idle = 200;
        rig.Engine.RequestsChanged();
        Assert.Single(rig.Net.Published);
        Assert.False(rig.Engine.WantsAwayCheck);
        Assert.True(rig.Engine.WantsPolling);
    }

    [Fact]
    public void ALockedScreenIsAway()
    {
        var rig = new Rig { Idle = 0, Locked = true, Requests = { Bash("ls") } };
        rig.Engine.RequestsChanged();
        Assert.Single(rig.Net.Published);
    }

    [Fact]
    public void AlwaysPushesEvenWhileThePersonIsHere()
    {
        var rig = new Rig { Idle = 0, Requests = { Bash("ls") } };
        PhoneRelayPrefs.SetWhen(rig.Prefs, W.Always);
        rig.Engine.RequestsChanged();
        Assert.Single(rig.Net.Published);
    }

    [Fact]
    public void ARequestIsPushedOnceHoweverManyTicksSeeIt()
    {
        var rig = new Rig { Requests = { Bash("ls") } };
        rig.Engine.RequestsChanged();
        rig.Engine.RequestsChanged();
        rig.Engine.RequestsChanged();
        Assert.Single(rig.Net.Published);
    }

    [Fact]
    public void AQuestionIsNeverSent()
    {
        var q = Request(tool: "AskUserQuestion", context: JsonNode.Parse("""
            {"kind":"question","questions":[{"question":"Which?","header":"Pick","multiSelect":false,
             "options":[{"label":"A","description":""}]}]}
            """)!.AsObject());
        var rig = new Rig { Requests = { q } };
        rig.Engine.RequestsChanged();
        Assert.Empty(rig.Net.Published);
        Assert.False(rig.Engine.WantsPolling);
    }

    [Fact]
    public void PrivateModePushesNoCommandAndNoAllow()
    {
        var rig = new Rig { Requests = { Bash("cat ~/.ssh/id_ed25519") } };
        PhoneRelayPrefs.SetDetail(rig.Prefs, D.Private);
        rig.Engine.RequestsChanged();
        var body = rig.Net.Published.Single().Body;
        Assert.DoesNotContain("ssh", body.ToJsonString());
        Assert.Equal(new[] { "Deny" }, body["actions"]!.AsArray().Select(a => (string)a!["label"]!));
    }

    [Fact]
    public async Task ATapAnswersItsRequestThroughAgentActionsViaPhone()
    {
        var r = Bash("ls");
        var rig = new Rig { Requests = { r } };
        rig.Engine.RequestsChanged();
        await rig.Reply("allow", rig.NonceOf(0));
        var a = Assert.Single(rig.Answers);
        Assert.Equal("allow", a.Behavior);
        Assert.Equal("phone", a.Via);
        Assert.Equal(r.Identity, a.Request.Identity);
        Assert.Equal("a", a.Session.Id);
        // Spent: polling stops, and the same reply again answers nothing.
        Assert.False(rig.Engine.WantsPolling);
        await rig.Reply("allow", rig.NonceOf(0), id: "r2");
        Assert.Single(rig.Answers);
    }

    [Fact]
    public async Task AReplayedNonceAnswersNothingEvenForADifferentVerb()
    {
        var rig = new Rig { Requests = { Bash("ls") } };
        rig.Engine.RequestsChanged();
        var nonce = rig.NonceOf(0);
        await rig.Reply("deny", nonce);
        await rig.Reply("allow", nonce, id: "r2");
        Assert.Equal(new[] { "deny" }, rig.Answers.Select(a => a.Behavior));
    }

    [Fact]
    public async Task AForgedAllowOnADenyOnlyPushAnswersNothingAndSpendsTheNonce()
    {
        var rig = new Rig { Requests = { Bash("rm -rf build") } };
        rig.Engine.RequestsChanged();
        var actions = rig.Net.Published[0].Body["actions"]!.AsArray();
        Assert.Single(actions);
        var nonce = rig.NonceOf(0);
        await rig.Reply("allow", nonce);
        Assert.Empty(rig.Answers);
        // The forgery cost the nonce: a later honest deny with it answers nothing too.
        await rig.Reply("deny", nonce, id: "r2");
        Assert.Empty(rig.Answers);
    }

    [Fact]
    public async Task ANonceThisPCNeverIssuedAnswersNothing()
    {
        var rig = new Rig { Requests = { Bash("ls") } };
        rig.Engine.RequestsChanged();
        await rig.Reply("allow", new string('c', 32));
        Assert.Empty(rig.Answers);
        Assert.True(rig.Engine.WantsPolling); // the real push still waits
    }

    [Fact]
    public async Task ARequestAnsweredElsewhereForgetsItsNonce()
    {
        var r = Bash("ls", hookPid: 2);
        var rig = new Rig { Requests = { r } };
        rig.Engine.RequestsChanged();
        var nonce = rig.NonceOf(0);
        // Answered on the PC; the next tool of the turn reuses the file name.
        rig.Requests = new List<ApprovalRequest> { Bash("rm notes.txt", hookPid: 3) };
        rig.Idle = 0; // the person is back: the successor is not pushed
        rig.Engine.RequestsChanged();
        Assert.Empty(rig.Engine.PendingByNonce);
        await rig.Reply("allow", nonce);
        Assert.Empty(rig.Answers);
    }

    [Fact]
    public async Task ASuccessorInTheSameFileIsNotAnsweredByTheOldTap()
    {
        var rig = new Rig { Requests = { Bash("ls", hookPid: 2) } };
        rig.Engine.RequestsChanged();
        var nonce = rig.NonceOf(0);
        // The swap happens between the store's tick and the poll.
        rig.Requests[0] = Bash("rm notes.txt", hookPid: 3);
        await rig.Reply("allow", nonce);
        Assert.Empty(rig.Answers);
    }

    [Fact]
    public async Task ARequestWithoutALiveSessionIsNotAnswered()
    {
        var rig = new Rig { Requests = { Bash("ls", session: "gone") } };
        rig.Engine.RequestsChanged();
        await rig.Reply("allow", rig.NonceOf(0));
        Assert.Empty(rig.Answers);
    }

    [Fact]
    public async Task TwoRequestsGetTwoNoncesAndEachAnswersOnlyItsOwn()
    {
        var one = Bash("ls", name: "one.json", hookPid: 2);
        var two = Bash("pwd", name: "two.json", hookPid: 3);
        var rig = new Rig { Requests = { one, two } };
        rig.Engine.RequestsChanged();
        Assert.Equal(2, rig.Net.Published.Count);
        Assert.NotEqual(rig.NonceOf(0), rig.NonceOf(1));
        await rig.Reply("deny", rig.NonceOf(1));
        Assert.Equal("two.json", Assert.Single(rig.Answers).Request.FileName);
        Assert.True(rig.Engine.WantsPolling);
    }

    [Fact]
    public async Task ATapWritesARealAnswerFile()
    {
        using var dir = new TempDir();
        var actions = new AgentActions(new FakePlatform(), dir.Path);
        var r = Bash("ls");
        var rig = new Rig(answer: actions.Answer) { Requests = { r } };
        rig.Engine.RequestsChanged();
        await rig.Reply("allow", rig.NonceOf(0));
        var written = Directory.GetFiles(dir.Path);
        var answer = JsonNode.Parse(File.ReadAllText(Assert.Single(written)))!.AsObject();
        Assert.Equal("allow", (string)answer["behavior"]!);
    }

    [Fact]
    public async Task SwitchingOffForgetsEveryPushAndStopsPolling()
    {
        var rig = new Rig { Requests = { Bash("ls") } };
        rig.Engine.RequestsChanged();
        var nonce = rig.NonceOf(0);
        PhoneRelayPrefs.SetEnabled(rig.Prefs, false);
        rig.Engine.RequestsChanged();
        Assert.False(rig.Engine.WantsPolling);
        await rig.Reply("allow", nonce);
        Assert.Empty(rig.Answers);
    }

    [Fact]
    public async Task ThePollAsksTheReplyTopicSinceThePushThenSinceTheLastReply()
    {
        var rig = new Rig { Requests = { Bash("ls"), Bash("pwd", name: "b.json", hookPid: 9) } };
        rig.Engine.Now = () => DateTimeOffset.FromUnixTimeSeconds(1_000_000);
        rig.Engine.RequestsChanged();
        var topic = PhoneRelayPrefs.Topic(rig.Prefs);
        rig.Net.PollAnswer = "";
        await rig.Engine.Poll();
        Assert.Equal($"https://ntfy.sh/{topic}-answers/json?poll=1&since=999995", rig.Net.Polled[0]);
        await rig.Reply("deny", rig.NonceOf(0), id: "abc");
        await rig.Engine.Poll();
        Assert.EndsWith("since=abc", rig.Net.Polled[^1]);
    }

    [Fact]
    public async Task TheRoundTripTestReportsOnAPing()
    {
        var rig = new Rig();
        var t0 = DateTimeOffset.FromUnixTimeSeconds(1_000_000);
        rig.Engine.Now = () => t0;
        var test = rig.Engine.SendTest();
        Assert.True(rig.Engine.WantsPolling);
        var sent = rig.Net.Published.Single().Body["actions"]![0]!;
        Assert.Equal("Tap to confirm", (string)sent["label"]!);
        var nonce = ((string)sent["body"]!).Split(' ')[1];
        rig.Engine.Now = () => t0.AddSeconds(7);
        await rig.Reply("ping", nonce);
        Assert.Equal(TimeSpan.FromSeconds(7), await test);
        Assert.False(rig.Engine.WantsPolling);
        Assert.Empty(rig.Answers);
    }

    [Fact]
    public async Task TheRoundTripTestFailsHonestly()
    {
        var rig = new Rig();
        PhoneRelayPrefs.SetServer(rig.Prefs, "http://ntfy.sh");
        var bad = await Assert.ThrowsAsync<PhoneRelayEngine.TestFailed>(() => rig.Engine.SendTest());
        Assert.Equal(PhoneRelayEngine.TestFailed.BadServer, bad.Message);

        PhoneRelayPrefs.SetServer(rig.Prefs, "https://ntfy.sh");
        rig.Net.Accept = false;
        var notSent = await Assert.ThrowsAsync<PhoneRelayEngine.TestFailed>(() => rig.Engine.SendTest());
        Assert.Equal(PhoneRelayEngine.TestFailed.NotSent, notSent.Message);
        Assert.False(rig.Engine.WantsPolling);

        rig.Net.Accept = true;
        rig.Engine.Delay = _ => Task.CompletedTask;
        var timedOut = await Assert.ThrowsAsync<PhoneRelayEngine.TestFailed>(() => rig.Engine.SendTest());
        Assert.Equal(PhoneRelayEngine.TestFailed.TimedOut, timedOut.Message);
        Assert.False(rig.Engine.WantsPolling);
    }

    [Fact]
    public async Task APingNeverAnswersARequest()
    {
        var rig = new Rig { Requests = { Bash("ls") } };
        rig.Engine.RequestsChanged();
        await rig.Reply("ping", rig.NonceOf(0));
        Assert.Empty(rig.Answers);
    }

    private sealed class Tokens : IPhoneTokenStore
    {
        public string? Value { get; set; } = "secret";
        public int Reads { get; private set; }
        public string? Read() { Reads++; return Value; }
        public bool Write(string? token) { Value = token; return true; }
    }

    [Fact]
    public async Task TheTokenGoesAlongAndIsReadOnce()
    {
        var tokens = new Tokens();
        var net = new FakeTransport();
        var prefs = new MemoryPrefs();
        PhoneRelayPrefs.SetEnabled(prefs, true);
        var engine = new PhoneRelayEngine(prefs, net, tokens, _ => true)
        {
            Requests = () => new[] { Bash("ls") },
            IdleSeconds = () => 999,
        };
        engine.RequestsChanged();
        await engine.Poll();
        await engine.Poll();
        Assert.Equal("secret", net.Published[0].Token);
        Assert.Equal("Bearer secret", (string)net.Published[0].Body["actions"]![0]!["headers"]!["Authorization"]!);
        Assert.Equal(1, tokens.Reads);
        engine.SetToken(null);
        Assert.Null(engine.Token);
    }
}
