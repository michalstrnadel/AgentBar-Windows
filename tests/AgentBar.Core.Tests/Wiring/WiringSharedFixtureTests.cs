using System.Text;
using System.Text.Json.Nodes;
using AgentBar.Core.Wiring;

namespace AgentBar.Core.Tests.Wiring;

/// The wiring half of the macOS `SharedFixtureTests`: each fixture under `Fixtures/`
/// is a copy of the macOS repo's language-neutral JSON, which the macOS app and the
/// Linux CLI read too — so the three halves cannot drift apart without one of the
/// suites going red. A new case goes into the fixture, never into one side's test.
public class WiringSharedFixtureTests
{
    // MARK: - Hook wiring

    /// The installer's event table and the doctor's verdict, held to the same JSON the
    /// other halves read — so `install-hooks` and the app cannot wire different
    /// events, and `doctor` and Diagnostics cannot call one config different things.
    [Fact]
    public void HookWiringAgreesWithTheFixture()
    {
        var f = Fixtures.Load("hook-wiring");
        var events = f["events"]!.AsObject();
        Assert.Equal(HookWiring.Agents.Keys.OrderBy(k => k), events.Select(kv => kv.Key).OrderBy(k => k));
        foreach (var (agent, rows) in events)
        {
            var fromFixture = rows!.AsArray().Select(r => new HookWiring.Event(
                Fixtures.Str(r!["event"]) ?? "", Fixtures.Str(r["script"]) ?? "", Fixtures.Str(r["arg"]),
                r["matcher"]?.GetValue<bool>() ?? false, r["timeout"]?.GetValue<int>(), Fixtures.Str(r["since"]))).ToList();
            Assert.True(fromFixture.SequenceEqual(HookWiring.Events(agent)), $"{agent}: the event table");
        }
        var cases = Fixtures.Cases(f).ToList();
        Assert.True(cases.Count >= 20);
        foreach (var c in cases)
        {
            var name = Fixtures.Str(c["name"]);
            var expect = c["expect"]!.AsObject();
            var v = HookWiring.VerdictFor(Fixtures.Str(c["agent"]) ?? "", Fixtures.Str(c["config"]) ?? "");
            if (Fixtures.Str(expect["status"]) == "unparseable") { Assert.True(v is null, name); continue; }
            Assert.True(v is not null, $"{name}: parses");
            Assert.True(v!.Status.ToString().ToLowerInvariant() == Fixtures.Str(expect["status"]), $"{name}: status was {v.Status}");
            Assert.True(v.Missing.SequenceEqual(expect["missing"]!.AsArray().Select(Fixtures.Str)), $"{name}: missing [{string.Join(",", v.Missing)}]");
            Assert.True(v.Misplaced.SequenceEqual(expect["misplaced"]!.AsArray().Select(Fixtures.Str)), $"{name}: misplaced [{string.Join(",", v.Misplaced)}]");
        }
    }

    // MARK: - wire-disabled / wire-enabled

    [Fact]
    public void WireDisabledReadingAgreesWithTheFixture()
    {
        foreach (var c in Fixtures.Cases(Fixtures.Load("wire-disabled")))
        {
            using var home = new TempHome("agentbar-fixture");
            if (Fixtures.Str(c["file"]) is { } text)
                home.Put(".agentbar/wire-disabled", Fixtures.Raw(text));
            var want = c["ids"]!.AsArray().Select(Fixtures.Str).ToList();
            Assert.True(WiringPrefs.Load(home.Path).OrderBy(s => s, StringComparer.Ordinal).SequenceEqual(want),
                        $"{Fixtures.Str(c["name"])}: got [{string.Join(",", WiringPrefs.Load(home.Path))}]");
        }
    }

    [Fact]
    public void WireEnabledAgreesWithTheFixture()
    {
        foreach (var c in Fixtures.Cases(Fixtures.Load("wire-enabled")))
        {
            using var home = new TempHome("agentbar-fixture");
            home.Dir(".agentbar");
            if (Fixtures.Str(c["disabled"]) is { } d) home.Put(".agentbar/wire-disabled", Fixtures.Raw(d));
            if (Fixtures.Str(c["enabled"]) is { } e) home.Put(".agentbar/wire-enabled", Fixtures.Raw(e));
            var want = c["off"]!.AsArray().Select(Fixtures.Str).ToList();
            Assert.True(WiringPrefs.EffectiveDisabled(home.Path).OrderBy(s => s, StringComparer.Ordinal).SequenceEqual(want),
                        Fixtures.Str(c["name"]));
        }
    }

    // MARK: - Unwiring one agent

    private static List<string> BackupsOf(string path) =>
        Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(path)!)
            .Select(Path.GetFileName).OfType<string>()
            .Where(n => n.StartsWith(Path.GetFileName(path) + ConfigBackup.Marker, StringComparison.Ordinal)).ToList();

    [Fact]
    public void UnwiringAgreesWithTheFixture()
    {
        foreach (var c in Fixtures.Cases(Fixtures.Load("unwire")))
        {
            var name = Fixtures.Str(c["name"]);
            var agent = Fixtures.Str(c["agent"])!;
            var files = c["files"]!.AsObject().ToDictionary(kv => kv.Key, kv => Fixtures.Str(kv.Value)!);
            using var home = new TempHome("agentbar-fixture");
            foreach (var (rel, text) in files) home.Put(rel, text);
            // The fixture's plugin-dir lists are `:`-separated (TempHome.Ctx says so).
            HookInstaller.RunPass(home.Ctx(off: new[] { agent }, pluginDirSeparator: ':'), preview: false, only: agent);

            foreach (var (rel, wantNode) in c["expect"]!.AsObject())
            {
                var want = wantNode!.AsObject();
                var path = home.At(rel);
                var now = File.Exists(path) ? File.ReadAllBytes(path) : null;
                var kept = File.Exists(path) || Directory.Exists(Path.GetDirectoryName(path)) ? BackupsOf(path) : new List<string>();
                if (want["unchanged"]?.GetValue<bool>() == true)
                {
                    Assert.True(now is not null && Encoding.UTF8.GetString(now) == files[rel], $"{name}: {rel} was rewritten");
                    Assert.True(kept.Count == 0, $"{name}: {rel} was backed up for nothing");
                }
                else if (want["removed"]?.GetValue<bool>() == true)
                {
                    Assert.True(now is null, $"{name}: {rel} is still there");
                    Assert.True(kept.Count == 1, $"{name}: {rel} was not kept first");
                }
                else if (Fixtures.Str(want["text"]) is { } text)
                {
                    Assert.True(now is not null && Encoding.UTF8.GetString(now) == text,
                                $"{name}: {rel} is {(now is null ? "gone" : Encoding.UTF8.GetString(now))}");
                    Assert.True(kept.Count == 1, $"{name}: {rel} was not kept first");
                }
                else if (want.ContainsKey("json"))
                {
                    var parsed = now is null ? null : JsonText.ParseAny(Encoding.UTF8.GetString(now), out _);
                    Assert.True(JsonText.Canonical(parsed) == JsonText.Canonical(want["json"]),
                                $"{name}: {rel} is {JsonText.Canonical(parsed)}");
                    Assert.True(kept.Count == 1, $"{name}: {rel} was not kept first");
                }
                else
                {
                    Assert.Fail($"{name}: {rel} expects nothing the test knows");
                }
            }
        }
    }
}
