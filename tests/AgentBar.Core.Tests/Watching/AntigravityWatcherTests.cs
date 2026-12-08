using System.Text.Json.Nodes;
using AgentBar.Core.Watching;

namespace AgentBar.Core.Tests.Watching;

public class AntigravityWatcherTests
{
    private const string Final = "{\"source\":\"MODEL\",\"status\":\"DONE\",\"type\":\"PLANNER_RESPONSE\"}";
    private const string Pending = "{\"source\":\"MODEL\",\"status\":\"DONE\",\"type\":\"PLANNER_RESPONSE\",\"tool_calls\":[{\"name\":\"run_command\"}]}";
    private const string AskPermission = "{\"source\":\"MODEL\",\"tool_calls\":[{\"name\":\"ask_permission\"}]}";
    private const string User = "{\"source\":\"USER\",\"type\":\"USER_INPUT\"}";

    private sealed class World : IDisposable
    {
        public readonly TempDir Home = new();
        public readonly TempDir State = new();
        public double Now = 1_800_000_000;
        public int? AppPid = 4242;
        public int PidAsked;
        public AntigravityWatcher Watcher;

        public World() => Watcher = new AntigravityWatcher(Home.Path, State.Path, () => { PidAsked++; return AppPid; }, () => Now);

        public void Transcript(string product, string id, string lastLine, double mtime)
        {
            var dir = Path.Combine(Home.Path, ".gemini", product, "brain", id, ".system_generated", "logs");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "transcript_full.jsonl");
            File.WriteAllText(file, User + "\n" + lastLine + "\n\n");
            File.SetLastWriteTimeUtc(file, DateTimeOffset.FromUnixTimeSeconds((long)mtime).UtcDateTime);
        }

        public JsonObject? Row(string id)
        {
            var p = Path.Combine(State.Path, id + ".json");
            return File.Exists(p) ? JsonNode.Parse(File.ReadAllText(p))!.AsObject() : null;
        }

        public void Dispose() { Watcher.Dispose(); Home.Dispose(); State.Dispose(); }
    }

    [Fact]
    public void ALiveTurnIsThinkingAndBelongsToTheApp()
    {
        using var w = new World();
        w.Transcript("antigravity", "conv-1", Pending, w.Now - 2);
        w.Watcher.Scan();
        var row = w.Row("conv-1")!;
        Assert.Equal("antigravity", (string?)row["agent"]);
        Assert.Equal("thinking", (string?)row["state"]);
        Assert.Equal("antigravity-app", (string?)row["entrypoint"]);
        Assert.Equal("", (string?)row["term_program"]);
        Assert.Equal(4242, (int?)row["pid"]);
        Assert.Equal((long)(w.Now - 2), (long?)row["started_at"]);
    }

    [Fact]
    public void AFinalResponseIsDoneAtOnce()
    {
        using var w = new World();
        w.Transcript("antigravity", "conv-1", Final, w.Now - 1);
        w.Watcher.Scan();
        Assert.Equal("done", (string?)w.Row("conv-1")!["state"]);
    }

    [Fact]
    public void AQuietUnexecutedToolCallIsAPermissionNamingTheTool()
    {
        using var w = new World();
        w.Transcript("antigravity", "conv-1", Pending, w.Now - 60);
        w.Transcript("antigravity", "conv-2", AskPermission, w.Now - 60);
        w.Watcher.Scan();
        Assert.Equal("permission", (string?)w.Row("conv-1")!["state"]);
        Assert.Equal("run_command", (string?)w.Row("conv-1")!["label"]);
        Assert.Equal("", (string?)w.Row("conv-2")!["label"]); // the prompt itself, not a tool
    }

    [Fact]
    public void AQuietTranscriptWithNothingPendingWritesNothing()
    {
        using var w = new World();
        w.Transcript("antigravity", "conv-1", Final, w.Now - 60);
        w.Watcher.Scan();
        Assert.Null(w.Row("conv-1"));
    }

    [Fact]
    public void AnAbandonedPromptGetsOneDoneOnTheWayOut()
    {
        using var w = new World();
        w.Transcript("antigravity", "conv-1", Pending, w.Now - 60);
        w.Watcher.Scan();
        w.Now += 900;
        w.Watcher.Scan();
        Assert.Equal("done", (string?)w.Row("conv-1")!["state"]);
        File.Delete(Path.Combine(w.State.Path, "conv-1.json"));
        w.Watcher.Scan();
        Assert.Null(w.Row("conv-1")); // once
    }

    [Fact]
    public void CliRowsTakeTheirWorkspaceFromHistoryAndNoPid()
    {
        using var w = new World();
        var cli = Path.Combine(w.Home.Path, ".gemini", "antigravity-cli");
        Directory.CreateDirectory(cli);
        File.WriteAllText(Path.Combine(cli, "history.jsonl"),
            "{\"conversationId\":\"c9\",\"workspace\":\"C:\\\\work\\\\api\"}\nnot json\n{\"conversationId\":\"c9\",\"workspace\":\"C:\\\\work\\\\web\\\\\"}\n");
        w.Transcript("antigravity-cli", "c9", Pending, w.Now - 1);
        w.Watcher.Scan();
        var row = w.Row("c9")!;
        Assert.Equal("cli", (string?)row["entrypoint"]);
        Assert.Equal("C:\\work\\web\\", (string?)row["cwd"]);
        Assert.Equal("web", (string?)row["project"]);
        Assert.Null(row["pid"]);
        Assert.Null(row["term_program"]);
    }

    [Fact]
    public void ANewerHookWriteWinsAndAnotherAgentsFileIsLeftAlone()
    {
        using var w = new World();
        File.WriteAllText(Path.Combine(w.State.Path, "conv-1.json"), $"{{\"agent\":\"antigravity\",\"state\":\"tool\",\"ts\":{(long)w.Now + 5},\"pid\":77}}");
        File.WriteAllText(Path.Combine(w.State.Path, "conv-2.json"), "{\"agent\":\"claude\",\"state\":\"tool\",\"ts\":1}");
        w.Transcript("antigravity", "conv-1", Pending, w.Now - 1);
        w.Transcript("antigravity", "conv-2", Pending, w.Now - 1);
        w.Watcher.Scan();
        Assert.Equal("tool", (string?)w.Row("conv-1")!["state"]);
        Assert.Equal("claude", (string?)w.Row("conv-2")!["agent"]);
    }

    [Fact]
    public void AHookPidStaysAndTheAppIsAskedOnlyWhenNeeded()
    {
        var existing = JsonNode.Parse("{\"agent\":\"antigravity\",\"state\":\"tool\",\"ts\":10,\"pid\":77,\"started_at\":3}")!.AsObject();
        var asked = 0;
        var row = AntigravityWatcher.Merged(existing, "c", "antigravity-app", 20, "thinking", null, null, () => { asked++; return 1; })!;
        Assert.Equal(77, (int?)row["pid"]);
        Assert.Equal(3, (int?)row["started_at"]);
        Assert.Equal(0, asked);
    }

    [Fact]
    public void ASameTsStateChangeStillLands()
    {
        var existing = JsonNode.Parse("{\"agent\":\"antigravity\",\"state\":\"thinking\",\"ts\":10}")!.AsObject();
        Assert.NotNull(AntigravityWatcher.Merged(existing, "c", "cli", 10, "permission", "x", null, () => null));
        Assert.Null(AntigravityWatcher.Merged(existing, "c", "cli", 10, "thinking", null, null, () => null));
        Assert.Null(AntigravityWatcher.Merged(existing, "c", "cli", 9, "permission", null, null, () => null));
    }

    [Theory]
    [InlineData("abc-DEF_1.2", "abc-DEF_1.2")]
    [InlineData("..\\..\\evil", "....evil")]
    [InlineData("a/b:c", "abc")]
    public void SafeIdKeepsOnlyFileNameCharacters(string id, string expected) =>
        Assert.Equal(expected, AntigravityWatcher.SafeId(id));

    [Fact]
    public void NoInstallMeansNoTimer()
    {
        using var w = new World();
        Assert.False(w.Watcher.Start());
        Directory.CreateDirectory(Path.Combine(w.Home.Path, ".gemini", "antigravity-cli", "brain"));
        Assert.True(w.Watcher.Start());
    }

    [Fact]
    public void FinalAndPendingReadTheLastEntryOnly()
    {
        Assert.True(AntigravityWatcher.IsFinalResponse(JsonNode.Parse(Final)!.AsObject()));
        Assert.False(AntigravityWatcher.IsFinalResponse(JsonNode.Parse(Pending)!.AsObject()));
        Assert.False(AntigravityWatcher.IsFinalResponse(null));
        Assert.Equal("run_command", AntigravityWatcher.PendingToolCall(JsonNode.Parse(Pending)!.AsObject()));
        Assert.Equal("tool", AntigravityWatcher.PendingToolCall(JsonNode.Parse("{\"source\":\"MODEL\",\"tool_calls\":[{}]}")!.AsObject()));
        Assert.Null(AntigravityWatcher.PendingToolCall(JsonNode.Parse(User)!.AsObject()));
    }
}
