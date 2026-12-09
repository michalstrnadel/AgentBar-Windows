using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using AgentBar.Core.Extras;
using Microsoft.Win32;

namespace AgentBar.Extras;

/// `agentbar://` on Windows: the per-user protocol registration, and the hand-over from
/// the instance Windows starts for a link to the one already running.
///
/// The registration lives under `HKCU\Software\Classes\agentbar` — per user, no
/// elevation — and runs `"AgentBar.exe" "%1"`. Every link therefore starts a second
/// AgentBar, which finds the first through the single-instance mutex and passes the link
/// over a named pipe (`Forward`), then exits. The pipe takes only the current user's
/// connections, and what arrives on it is parsed by `URLCommands.Parse` like anything
/// else: it is a way in for links, not for anything a link may not do.
public static class UrlProtocol
{
    private const string Key = @"Software\Classes\" + URLCommands.Scheme;
    private static string PipeName => "AgentBar.Links." + Environment.UserName;

    /// Writes the registration, pointing at this exe. Idempotent; repairs a stale path
    /// after the app moved. Best effort: a policy that forbids it leaves links dead, and
    /// nothing else changes.
    public static void Register(string? exe = null)
    {
        // The Store build declares the scheme in its manifest, and its HKCU writes would
        // land in a private hive no browser reads.
        if (AgentBar.Stores.StorePackage.IsPackaged) return;
        exe ??= Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(Key);
            root.SetValue("", "URL:AgentBar");
            root.SetValue("URL Protocol", "");
            using (var icon = root.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{exe}\",0");
            using var cmd = root.CreateSubKey(@"shell\open\command");
            var want = $"\"{exe}\" \"%1\"";
            if (cmd.GetValue("") as string != want) cmd.SetValue("", want);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException)
        {
            Debug.WriteLine("AgentBar: agentbar:// not registered: " + e.Message);
        }
    }

    /// The second instance: hand the links to the running one. True when it took them
    /// (the caller then exits); false when nobody is listening.
    public static bool Forward(string[] args)
    {
        var links = Array.FindAll(args, URLCommands.LooksLikeLink);
        if (links.Length == 0) return false;
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(2000);
            var bytes = Encoding.UTF8.GetBytes(string.Join("\n", links));
            pipe.Write(bytes, 0, Math.Min(bytes.Length, MaxMessage));
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// Bigger than any link the parser accepts (a 2,000-character prompt, percent-encoded),
    /// and a bound on what one connection can make AgentBar read.
    private const int MaxMessage = 64 * 1024;

    /// The running instance's end: each message becomes `URLCommands.Handle`, on the UI
    /// thread.
    public static IDisposable Listen(Dispatcher dispatcher, Action<string[]> handle)
    {
        var cts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(cts.Token);
                    var buffer = new byte[MaxMessage];
                    var total = 0;
                    int n;
                    while (total < buffer.Length && (n = await server.ReadAsync(buffer.AsMemory(total), cts.Token)) > 0) total += n;
                    var links = Encoding.UTF8.GetString(buffer, 0, total).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    _ = dispatcher.BeginInvoke(() => handle(links));
                }
                catch (OperationCanceledException) { return; }
                catch (IOException) { await Task.Delay(500); }
                catch (UnauthorizedAccessException) { return; }
            }
        });
        return new Stop(cts);
    }

    private sealed class Stop : IDisposable
    {
        private readonly CancellationTokenSource _cts;
        public Stop(CancellationTokenSource cts) => _cts = cts;
        public void Dispose() => _cts.Cancel();
    }
}
