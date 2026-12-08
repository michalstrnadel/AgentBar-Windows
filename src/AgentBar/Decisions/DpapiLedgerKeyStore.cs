using System.IO;
using System.Security.Cryptography;
using System.Text;
using AgentBar.Core.Home;
using AgentBar.Core.Ledger;

namespace AgentBar.Decisions;

/// Where the seal's key and the chain's heads live on Windows: DPAPI
/// (`ProtectedData`, CurrentUser) in files of AgentBar's own, under `~/.agentbar/seal/`.
/// The macOS original keeps both in the Keychain; DPAPI is the Windows place for a
/// secret that only this user, signed in on this PC, can read back.
///
/// Three promises, each one the macOS store's as well:
///
/// - **It never asks.** DPAPI CurrentUser has no prompt, and nothing here shows a
///   window, a dialog or a file picker. A store that cannot keep the key says
///   `Unavailable` and the rows go in unsealed (`LedgerSeal`).
/// - **An existing key that cannot be read is never replaced.** A key file that will
///   not decrypt (a profile restored onto another PC, a damaged file) stays exactly
///   as it is: writing a new key over it would make every seal the old one made
///   unverifiable, and quietly. Only a key file that does not exist is made.
/// - **Writes are atomic.** Each file is written beside itself and moved into place,
///   so a crash leaves the old file or the new one, never half of either. The key
///   file is moved without overwriting, so two processes racing to make the first
///   key agree on one.
///
/// Heads are protected too. They are not secrets, but a head only another program
/// running as this user can forge is a little harder to roll back than a plain file.
public sealed class DpapiLedgerKeyStore : ILedgerKeyStore
{
    /// Mixed into every protect/unprotect, so a blob made by some other program for
    /// this user cannot be handed in as ours, and ours is no use to it.
    private static readonly byte[] KeyEntropy = Encoding.UTF8.GetBytes("AgentBar ledger seal key v1");
    private static readonly byte[] HeadEntropy = Encoding.UTF8.GetBytes("AgentBar ledger head v1");

    private readonly object _lock = new();
    private readonly string _dir;

    public DpapiLedgerKeyStore(string? directory = null)
    {
        _dir = directory ?? AgentBarHome.PathOf("seal");
    }

    public string KeyPath => Path.Combine(_dir, "ledger-key.dpapi");
    private string HeadPath(string account) => Path.Combine(_dir, Safe(account) + ".dpapi");

    public LedgerKeyLoad LoadKey()
    {
        if (!OperatingSystem.IsWindows()) return new LedgerKeyLoad.Unavailable("DPAPI is Windows-only");
        lock (_lock)
        {
            try
            {
                if (File.Exists(KeyPath)) return Existing();
                Directory.CreateDirectory(_dir);
                var key = RandomNumberGenerator.GetBytes(32);
                var blob = ProtectedData.Protect(key, KeyEntropy, DataProtectionScope.CurrentUser);
                var tmp = KeyPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(tmp, blob);
                try
                {
                    // No overwrite: if another process made one first, its key wins.
                    File.Move(tmp, KeyPath, overwrite: false);
                }
                catch (IOException)
                {
                    TryDelete(tmp);
                    return File.Exists(KeyPath) ? Existing() : new LedgerKeyLoad.Unavailable("the key file could not be written");
                }
                // A new key: heads written under an old one can only fail to verify.
                foreach (var head in Directory.EnumerateFiles(_dir, "head-*.dpapi")) TryDelete(head);
                return new LedgerKeyLoad.Created(key);
            }
            catch (CryptographicException e) { return new LedgerKeyLoad.Unavailable("DPAPI refused: " + e.Message); }
            catch (IOException e) { return new LedgerKeyLoad.Unavailable("the key file could not be read: " + e.Message); }
            catch (UnauthorizedAccessException e) { return new LedgerKeyLoad.Unavailable("the key file is not readable: " + e.Message); }
        }
    }

    /// The key file as it is. Unreadable means Unavailable — never a new key.
    private LedgerKeyLoad Existing()
    {
        if (!OperatingSystem.IsWindows()) return new LedgerKeyLoad.Unavailable("DPAPI is Windows-only");
        try
        {
            var key = ProtectedData.Unprotect(File.ReadAllBytes(KeyPath), KeyEntropy, DataProtectionScope.CurrentUser);
            return key.Length == 32
                ? new LedgerKeyLoad.Existing(key)
                : new LedgerKeyLoad.Unavailable("the key file holds something that is not a seal key");
        }
        catch (CryptographicException)
        {
            return new LedgerKeyLoad.Unavailable("the key file cannot be decrypted by this user on this PC; it was left as it is");
        }
    }

    public LedgerSeal.HeadMark? Head(string account)
    {
        if (!OperatingSystem.IsWindows()) return null;
        lock (_lock)
        {
            try
            {
                var path = HeadPath(account);
                if (!File.Exists(path)) return null;
                var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), HeadEntropy, DataProtectionScope.CurrentUser);
                return LedgerSeal.HeadMark.FromJson(Encoding.UTF8.GetString(bytes));
            }
            catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public bool SetHead(LedgerSeal.HeadMark head, string account)
    {
        if (!OperatingSystem.IsWindows()) return false;
        lock (_lock)
        {
            var path = HeadPath(account);
            var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(_dir);
                var blob = ProtectedData.Protect(Encoding.UTF8.GetBytes(head.ToJson()), HeadEntropy, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(tmp, blob);
                File.Move(tmp, path, overwrite: true);
                return true;
            }
            catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException)
            {
                TryDelete(tmp);
                return false;
            }
        }
    }

    /// An account is `head-<16 hex>` already; anything else is reduced to what a file
    /// name may hold, so no account can name a path.
    private static string Safe(string account) =>
        new(account.Select(c => char.IsAsciiLetterOrDigit(c) || c == '-' ? c : '_').ToArray());

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
