using System.Net;
using AgentBar.Core.Usage;

namespace AgentBar.Core.Tests.Usage;

/// The two network doors, over a stub transport: what is sent, and what each answer
/// becomes. Nothing here reaches the network.
public sealed class ClaudeQuotaNetworkTests
{
    private sealed class Stub : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> answer;
        public readonly List<HttpRequestMessage> Seen = new();
        public Stub(Func<HttpRequestMessage, HttpResponseMessage> answer) => this.answer = answer;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Seen) Seen.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Answer(HttpStatusCode code, string body = "") =>
        new(code) { Content = new StringContent(body) };

    private const string Payload = """{"five_hour":{"utilization":33.0,"resets_at":null},"seven_day":{"utilization":13.0,"resets_at":null}}""";

    private static ClaudeQuota.Lookup Cli(string token = "oat-cli") =>
        new ClaudeQuota.Lookup.Found(ClaudeQuota.Credential.From(T.El("{\"claudeAiOauth\":{\"accessToken\":\"" + token + "\"},\"mcpOAuth\":{\"figma\":{\"accessToken\":\"figd_x\"}}}")), ".claude");

    private static ClaudeQuota Quota(Stub stub, bool enabled = true, bool web = false, ClaudeQuota.Lookup? lookup = null, string? stored = null) =>
        new(handler: () => stub, credential: () => lookup ?? Cli(), storedToken: () => stored,
            enabled: () => enabled, webConnected: () => web);

    [Fact]
    public async Task OffMeansNoCallAtAll()
    {
        var stub = new Stub(_ => Answer(HttpStatusCode.OK, Payload));
        var quota = Quota(stub, enabled: false);
        await quota.RefreshIfDue();
        Assert.Empty(stub.Seen);
        Assert.IsType<ClaudeQuota.Status.Off>(quota.CurrentStatus);
        // A signed-in claude.ai session answers instead: still no call from here.
        var web = Quota(stub, web: true);
        await web.RefreshIfDue();
        Assert.Empty(stub.Seen);
    }

    [Fact]
    public async Task TheRequestCarriesClaudesOwnTokenAndTheRoutingHeaders()
    {
        var stub = new Stub(_ => Answer(HttpStatusCode.OK, Payload));
        var quota = Quota(stub);
        var changed = 0;
        await quota.RefreshIfDue(changed: () => changed++);
        var request = Assert.Single(stub.Seen);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(ClaudeQuota.Endpoint, request.RequestUri);
        Assert.Equal("Bearer oat-cli", string.Join(",", request.Headers.GetValues("Authorization")));
        Assert.Equal("oauth-2025-04-20", string.Join(",", request.Headers.GetValues("anthropic-beta")));
        Assert.StartsWith("claude-code/", string.Join(" ", request.Headers.GetValues("User-Agent")));
        Assert.Equal(1, changed);
        var snap = quota.Latest()!;
        Assert.Equal(2, snap.Windows.Count);
        Assert.Equal(".claude", snap.Account);
        var ok = Assert.IsType<ClaudeQuota.Status.Ok>(quota.CurrentStatus);
        Assert.Equal(".claude", ok.Account);
    }

    [Fact]
    public async Task APastedTokenWins()
    {
        var stub = new Stub(_ => Answer(HttpStatusCode.OK, Payload));
        await Quota(stub, stored: "pasted").RefreshIfDue();
        Assert.Equal("Bearer pasted", string.Join(",", stub.Seen[0].Headers.GetValues("Authorization")));
    }

    [Fact]
    public async Task NoLoginMeansNoCallAndAReason()
    {
        var stub = new Stub(_ => Answer(HttpStatusCode.OK, Payload));
        var quota = Quota(stub, lookup: new ClaudeQuota.Lookup.Missing());
        await quota.RefreshIfDue();
        Assert.Empty(stub.Seen);
        Assert.IsType<ClaudeQuota.Status.NoCredential>(quota.CurrentStatus);
        Assert.Null(quota.Latest());
    }

    [Fact]
    public async Task EachAnswerBecomesItsStatus()
    {
        var declined = Quota(new Stub(_ => Answer(HttpStatusCode.Unauthorized, """{"error":{"message":"Invalid bearer token"}}""")));
        await declined.RefreshIfDue();
        Assert.Equal(new ClaudeQuota.Status.Declined(401, "Invalid bearer token"), declined.CurrentStatus);

        var odd = Quota(new Stub(_ => Answer(HttpStatusCode.OK, "{}")));
        await odd.RefreshIfDue();
        Assert.Equal(new ClaudeQuota.Status.Unexpected(200), odd.CurrentStatus);

        var down = Quota(new Stub(_ => Answer(HttpStatusCode.BadGateway)));
        await down.RefreshIfDue();
        Assert.Equal(new ClaudeQuota.Status.Unexpected(502), down.CurrentStatus);

        var offline = Quota(new Stub(_ => throw new HttpRequestException("no network")));
        await offline.RefreshIfDue();
        Assert.IsType<ClaudeQuota.Status.Unreachable>(offline.CurrentStatus);
    }

    /// A 429 backs off hard: the next tick inside the back-off asks nothing.
    [Fact]
    public async Task ARateLimitBacksOff()
    {
        var stub = new Stub(_ => Answer(HttpStatusCode.TooManyRequests));
        var quota = Quota(stub);
        await quota.RefreshIfDue();
        var limited = Assert.IsType<ClaudeQuota.Status.RateLimited>(quota.CurrentStatus);
        Assert.True(limited.Until > DateTimeOffset.UtcNow.AddMinutes(9));
        await quota.RefreshIfDue(DateTimeOffset.UtcNow.AddMinutes(6));
        Assert.Single(stub.Seen);
        // The button forgets the schedule.
        await quota.CheckNow();
        Assert.Equal(2, stub.Seen.Count);
    }

    /// Five minutes between asks, whatever the clock ticks.
    [Fact]
    public async Task TheScheduleHolds()
    {
        var stub = new Stub(_ => Answer(HttpStatusCode.OK, Payload));
        var quota = Quota(stub);
        var t = DateTimeOffset.UtcNow;
        await quota.RefreshIfDue(t);
        await quota.RefreshIfDue(t.AddMinutes(1));
        Assert.Single(stub.Seen);
        await quota.RefreshIfDue(t.AddMinutes(5));
        Assert.Equal(2, stub.Seen.Count);
        // Past half an hour the reading is gone.
        Assert.Null(quota.Latest(DateTimeOffset.UtcNow.AddMinutes(31)));
    }

    // MARK: - The web door

    [Collection(UsagePrefsCollection.Name)]
    public sealed class Web : IDisposable
    {
        private readonly TempDir dir = new("agentbar-web-prefs");
        private readonly AgentBar.Core.Awake.AwakePrefsStore saved = UsagePrefs.Store;
        private readonly MemoryClaudeSecretStore secrets = new();

        public Web()
        {
            UsagePrefs.Store = new AgentBar.Core.Awake.AwakePrefsStore(Path.Combine(dir.Path, "usage-prefs.json"));
            ClaudeWeb.SecretsOverride = secrets;
        }

        public void Dispose()
        {
            ClaudeWeb.SecretsOverride = null;
            ClaudeWeb.Handler = null;
            UsagePrefs.Store = saved;
            dir.Dispose();
        }

        [Fact]
        public async Task NoSessionIsNoCall()
        {
            var stub = new Stub(_ => Answer(HttpStatusCode.OK, "[]"));
            ClaudeWeb.Handler = () => stub;
            Assert.False(ClaudeWeb.Connected);
            var result = await ClaudeWeb.Fetch();
            Assert.IsType<ClaudeWeb.Failure.NoSession>(result.Failure);
            Assert.Empty(stub.Seen);
        }

        [Fact]
        public async Task TheTwoCallsTheSiteMakes()
        {
            var stub = new Stub(r => r.RequestUri!.AbsolutePath switch
            {
                "/api/organizations" => Answer(HttpStatusCode.OK, """[{"uuid":"org-1","name":"Personal"}]"""),
                "/api/organizations/org-1/usage" => Answer(HttpStatusCode.OK, Payload),
                _ => Answer(HttpStatusCode.NotFound),
            });
            ClaudeWeb.Handler = () => stub;
            Assert.True(ClaudeWeb.SaveSession(new ClaudeWeb.Cookie("sessionKey", ".claude.ai", "sid-1", DateTimeOffset.UtcNow.AddDays(1))));
            Assert.True(ClaudeWeb.Connected);
            var result = await ClaudeWeb.Fetch();
            Assert.Null(result.Failure);
            Assert.Equal("Personal", result.Snapshot!.Account);
            Assert.Equal(2, stub.Seen.Count);
            Assert.All(stub.Seen, r => Assert.Equal("sessionKey=sid-1", string.Join(";", r.Headers.GetValues("Cookie"))));
            Assert.All(stub.Seen, r => Assert.Equal(HttpMethod.Get, r.Method));

            ClaudeWeb.SignOut();
            Assert.False(ClaudeWeb.Connected);
            Assert.Null(ClaudeWeb.Session());
        }

        [Fact]
        public void AnExpiredSessionIsNoSession()
        {
            ClaudeWeb.SaveSession(new ClaudeWeb.Cookie("sessionKey", ".claude.ai", "sid-old", DateTimeOffset.UtcNow.AddDays(-1)));
            Assert.Null(ClaudeWeb.Session());
        }

        [Fact]
        public async Task TheWebQuotaIsOptInAndSpeaksTheSameWords()
        {
            var calls = 0;
            var off = new ClaudeWebQuota(enabled: () => false, connected: () => true,
                                         fetch: () => { calls++; return Task.FromResult(new ClaudeWeb.Result(null, null)); });
            await off.RefreshIfDue();
            Assert.Equal(0, calls);
            Assert.IsType<ClaudeQuota.Status.Off>(off.Status);

            var declined = new ClaudeWebQuota(enabled: () => true, connected: () => true,
                                              fetch: () => Task.FromResult(new ClaudeWeb.Result(null, new ClaudeWeb.Failure.Declined(403))));
            await declined.RefreshIfDue();
            Assert.Equal(new ClaudeQuota.Status.Declined(403, null), declined.Status);

            var snap = ClaudeQuota.Parse(Payload, "Personal")!;
            var ok = new ClaudeWebQuota(enabled: () => true, connected: () => true,
                                        fetch: () => Task.FromResult(new ClaudeWeb.Result(snap, null)));
            var changed = 0;
            await ok.RefreshIfDue(changed: () => changed++);
            Assert.Equal(1, changed);
            Assert.Equal(snap, ok.Latest());
        }
    }
}
