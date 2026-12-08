using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AgentBar.Core.Home;
using AgentBar.Core.Usage;

namespace AgentBar.Recap;

/// Where the Claude quota's stored token and claude.ai session live on Windows: DPAPI
/// (`ProtectedData`, CurrentUser), one file per name under `~/.agentbar/claude/`. The
/// macOS original keeps them in the Keychain; DPAPI CurrentUser is the Windows place for
/// a secret only this user, signed in on this PC, can read back. It never asks: a file
/// that will not decrypt reads as no secret, and is left as it is.
public sealed class DpapiClaudeSecretStore : IClaudeSecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AgentBar Claude secret v1");
    private readonly string _dir;
    private readonly object _lock = new();

    public DpapiClaudeSecretStore(string? directory = null)
    {
        _dir = directory ?? AgentBarHome.PathOf("claude");
    }

    /// The file a name is kept in: the name's letters and digits only, so no name can
    /// reach outside the folder.
    private string PathOf(string name)
    {
        var safe = new StringBuilder();
        foreach (var c in name) safe.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        return Path.Combine(_dir, (safe.Length == 0 ? "_" : safe.ToString()) + ".dpapi");
    }

    public string? Read(string name)
    {
        if (!OperatingSystem.IsWindows()) return null;
        lock (_lock)
        {
            try
            {
                var path = PathOf(name);
                if (!File.Exists(path)) return null;
                var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
                var value = Encoding.UTF8.GetString(bytes);
                return value.Length == 0 ? null : value;
            }
            catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public bool Write(string name, string? value)
    {
        if (!OperatingSystem.IsWindows()) return string.IsNullOrEmpty(value);
        lock (_lock)
        {
            try
            {
                var path = PathOf(name);
                if (string.IsNullOrEmpty(value))
                {
                    if (File.Exists(path)) File.Delete(path);
                    return true;
                }
                Directory.CreateDirectory(_dir);
                var blob = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser);
                // Beside itself, then moved into place: a crash leaves the old secret or
                // the new one, never half of either.
                var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(tmp, blob);
                File.Move(tmp, path, overwrite: true);
                return true;
            }
            catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
