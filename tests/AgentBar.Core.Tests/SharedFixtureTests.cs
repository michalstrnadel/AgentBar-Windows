using System.Text.Json;
using System.Text.RegularExpressions;
using AgentBar.Core.Sessions;
using AgentBar.Core.Watching;

namespace AgentBar.Core.Tests;

/// The app's half of the rules the CLI implements a second time. Each fixture under
/// `Fixtures/` is a copy of the macOS repository's language-neutral JSON
/// (`Tests/Fixtures/`), which the CLI's own suite reads too — so the halves cannot drift
/// apart without a suite going red. A new case goes into the fixture, never into one
/// side's test. (Only the fixtures of the units ported here are copied; the rule,
/// ledger, wiring and test-run fixtures belong to their own ports.)
public class SharedFixtureTests
{
    /// `$LIVE`, `$DEAD`, `$NOW` and `$NOW-N`, exactly as the CLI half fills them.
    public static string Filled(string row, long now, int live)
    {
        var outp = row.Replace("$LIVE", live.ToString()).Replace("$DEAD", "999999");
        outp = Regex.Replace(outp, @"\$NOW-([0-9]+)", m => (now - long.Parse(m.Groups[1].Value)).ToString());
        return outp.Replace("$NOW", now.ToString());
    }

    [Fact]
    public void SessionRowsAgreeWithTheFixture()
    {
        var now = (long)T.Now;
        var live = Environment.ProcessId;
        var cases = T.Fixture("session-rows").GetProperty("cases").EnumerateArray().ToList();
        Assert.True(cases.Count >= 20);
        // `$DEAD` must really be dead here, or the case proves nothing.
        Assert.False(ProcessProbe.Instance.IsAlive(999999));
        foreach (var c in cases)
        {
            var name = c.GetProperty("name").GetString();
            var expect = c.GetProperty("expect");
            var row = Filled(c.GetProperty("row").GetString()!, now, live);
            using var dir = new TempDir("agentbar-fixture");
            var path = dir.File("row.json", row);

            // SessionStore.Refresh, decision for decision: unreadable is skipped and left;
            // not live is deleted; never started is left and not listed.
            var session = Session.FromFile(path);
            var kept = session is null || SessionStore.IsLive(session, ProcessProbe.Instance);
            var visible = kept && session?.Started == true;
            Assert.True(expect.GetProperty("kept").GetBoolean() == kept, $"{name}: kept");
            Assert.True(expect.GetProperty("visible").GetBoolean() == visible, $"{name}: visible");
            Assert.True(expect.GetProperty("agentName").GetString() == (session?.AgentName ?? ""),
                        $"{name}: agentName \"{session?.AgentName}\"");

            // And the store itself does the same to the file.
            var store = new SessionStore(dir.Sub("state.d"), new ModSidecars(dir.Sub("mods.d")), ProcessProbe.Instance);
            File.Copy(path, Path.Combine(store.StateDir, "row.json"));
            store.Refresh();
            Assert.True(kept == File.Exists(Path.Combine(store.StateDir, "row.json")), $"{name}: store kept");
            Assert.True(visible == (store.Sessions.Count == 1), $"{name}: store visible");
        }
    }
}
