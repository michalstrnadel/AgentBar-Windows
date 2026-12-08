using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBar.Core.Home;
using AgentBar.Core.Wiring;

namespace AgentBar.Core.Settings;

/// Raises a real approval, through the real hook, and waits for you to answer it.
///
/// Every other check in `Diagnostics` reads a file and reasons about it. This one runs
/// the path: it starts the installed `permission.js` exactly the way an agent does,
/// which writes a request into `requests.d`; the app picks it up and shows a card like
/// any other; you answer it; and the hook prints the decision the agent would have
/// received. Nothing is simulated and nothing is special-cased — if this works, remote
/// approval works on this PC, and if it does not, the report says which end broke.
///
/// It exists because the feature the whole product is built on had never once been
/// exercised end to end on the author's own machine (issue #1): the ledger there was
/// empty, because Claude ran in auto mode and no prompt ever fired.
public static class ApprovalSelfTest
{
    public abstract record Outcome
    {
        /// The hook printed a decision — the whole path works. Carries `allow`/`deny`.
        public sealed record Answered(string Behavior) : Outcome;
        /// Nobody answered before the hook gave up. Not a failure of the wiring.
        public sealed record TimedOut : Outcome;
        /// The hook ran and said nothing, which is the fall-through contract working —
        /// but it means the request never reached anybody.
        public sealed record FellThrough : Outcome;
        public sealed record NoNode : Outcome;
        public sealed record NoHook : Outcome;
        public sealed record Failed(string Why) : Outcome;

        public string Line => this switch
        {
            Answered a => $"Answered “{a.Behavior}” — the whole path works: hook, request, card, answer.",
            TimedOut => "Nobody answered it in time. The card was raised; the wiring is fine.",
            FellThrough => "The hook gave up without a decision — the request never reached a card.",
            NoNode => "No node found, so no hook can run. Diagnostics says where it looked.",
            NoHook => "permission.js is not installed. Re-install the hooks and try again.",
            Failed f => $"Could not run the hook: {f.Why}",
            _ => "",
        };
    }

    /// The session this borrows. It is deleted afterwards, so the card it raises does not
    /// leave a session behind that never existed.
    public const string SessionId = "agentbar-self-test";

    public static string PermissionHook(string? hooksDir = null) =>
        Path.Combine(hooksDir ?? HookInstaller.InstalledHooks, "claude", "permission.js");

    /// Runs the hook to its end. `timeout` is the hook's own wait, so the test ends when
    /// the hook does rather than racing it. Slow by design (it waits for a human), so
    /// callers await it off the UI thread.
    public static async Task<Outcome> Run(double timeout = 90, string? node = null, string? hook = null,
                                          string? @base = null, CancellationToken cancel = default)
    {
        var root = @base ?? AgentBarHome.Root();
        try
        {
            node ??= HookInstaller.ResolvedNode;
            if (node is null) return new Outcome.NoNode();
            hook ??= PermissionHook();
            if (!File.Exists(hook)) return new Outcome.NoHook();

            var psi = new ProcessStartInfo(node)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add(hook);
            psi.Environment["AGENTBAR_APPROVAL_TIMEOUT"] = ((int)timeout).ToString(System.Globalization.CultureInfo.InvariantCulture);
            // The hook checks for a frontend before it writes anything, and the frontend
            // it is looking for is this process.
            psi.Environment["AGENTBAR_FORCE_APP"] = "1";

            var started = Stopwatch.StartNew();
            using var p = Process.Start(psi);
            if (p is null) return new Outcome.Failed("the process did not start");
            await p.StandardInput.WriteAsync(Payload(AgentBarHome.RealHome));
            p.StandardInput.Close();
            var stderr = p.StandardError.ReadToEndAsync(cancel);
            var output = await p.StandardOutput.ReadToEndAsync(cancel);
            await p.WaitForExitAsync(cancel);
            _ = await stderr;
            return Interpret(output, started.Elapsed.TotalSeconds, timeout);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new Outcome.Failed(e.Message);
        }
        finally
        {
            CleanUp(root);
        }
    }

    /// What the hook printed, read the way an agent reads it.
    public static Outcome Interpret(string output, double elapsed, double timeout)
    {
        // Silence is the contract working, and there are two of them.
        if (output.Trim().Length == 0) return Silence(elapsed, timeout);
        try
        {
            var behavior = JsonNode.Parse(output)?["hookSpecificOutput"]?["decision"]?["behavior"]?.GetValue<string>();
            return behavior is null ? new Outcome.Failed("the hook printed something this cannot read") : new Outcome.Answered(behavior);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return new Outcome.Failed("the hook printed something this cannot read");
        }
    }

    /// Which of the two silences this was.
    ///
    /// The exit code cannot tell them apart — every fall-through path in `permission.js`
    /// exits 0 and prints nothing, which is the whole point of the contract — so asking it
    /// produced one answer for both cases and the other wording was unreachable. The clock
    /// can: a hook that reached its deadline waited the entire time it was given, and one
    /// that never got as far as a card came back long before. Two seconds of slack for a
    /// process that still has to start, read stdin and exit.
    public static Outcome Silence(double elapsed, double timeout) =>
        elapsed >= timeout - 2 ? new Outcome.TimedOut() : new Outcome.FellThrough();

    /// What an agent would send for a harmless command. `AGENTBAR_AGENT` is left alone:
    /// the request has to look like a real one for the card to render, and inventing an
    /// agent id would only mean inventing a sprite for it too.
    public static string Payload(string home) => new JsonObject
    {
        ["session_id"] = SessionId,
        ["prompt_id"] = "self-test",
        ["tool_name"] = "Bash",
        ["tool_input"] = new JsonObject
        {
            ["command"] = "echo \"AgentBar can ask you things\"",
            ["description"] = "Check that AgentBar can ask you before anything runs",
        },
        ["cwd"] = home,
    }.ToJsonString();

    /// The hook writes a session row so the menu can show what is pending. That session
    /// does not exist, so it does not get to outlive the test.
    public static void CleanUp(string @base)
    {
        TryDelete(Path.Combine(@base, "state.d", SessionId + ".json"));
        foreach (var dir in new[] { "requests.d", "answers.d" })
            TryDelete(Path.Combine(@base, dir, SessionId + "-self-test.json"));
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
