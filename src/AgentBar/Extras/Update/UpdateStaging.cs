using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using AgentBar.Core.Extras;

namespace AgentBar.Extras;

/// The file work behind `UpdateEngine`'s dependencies: unzip into a private staging
/// directory, check it is the promised version, verify it, and hand it to the swap
/// script (`UpdateInstallation.SwapScript`).
///
/// A staging directory holds `update.zip` (kept, so the listed SHA-256 can be checked
/// again right before the swap) and `app\`, the extracted release.
///
/// Integrity model (deliberate): GitHub TLS, the version check below, and the check in
/// `UpdateSignature.Decide` — the staged `AgentBar.exe` signed by the running copy's
/// publisher when the running copy is signed, or else the download matching the SHA-256
/// the release lists. Checked once when staged and again right before the swap.
public static class UpdateStaging
{
    public const string ExeName = "AgentBar.exe";
    private const string ZipName = "update.zip";
    private const string AppDir = "app";

    /// Unzip into a fresh temp dir and check the exe inside is `version`. Returns the
    /// staging dir; throws (and removes it) otherwise.
    public static string Stage(string downloaded, string version)
    {
        var work = Path.Combine(Path.GetTempPath(), "agentbar-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        // A rejected staging dir holds a full copy of the app; it must not outlive the attempt.
        var accepted = false;
        try
        {
            var zip = Path.Combine(work, ZipName);
            File.Move(downloaded, zip);
            // .NET refuses entries that would land outside the destination ("zip slip").
            ZipFile.ExtractToDirectory(zip, Path.Combine(work, AppDir));
            var exe = FindExe(work) ?? throw new InvalidDataException($"{ExeName} is not in the downloaded archive");
            var onDisk = VersionOfExe(exe);
            if (onDisk is null || !UpdateRelease.SameVersion(onDisk, version))
                throw new InvalidDataException($"staged version mismatch: {onDisk ?? "none"}, expected {version}");
            accepted = true;
            return work;
        }
        finally
        {
            if (!accepted) TryDelete(work);
        }
    }

    /// The version of the app in a staging dir, or null when there is none.
    public static string? VersionOf(string work) => FindExe(work) is { } exe ? VersionOfExe(exe) : null;

    /// `UpdateSignature.Decide` over what the staging dir holds now.
    public static string? Verify(string work, string? expectedSha256)
    {
        var zip = Path.Combine(work, ZipName);
        if (!File.Exists(zip)) return "the downloaded archive is gone";
        if (FindExe(work) is not { } exe) return $"{ExeName} is gone from the staging directory";
        var actual = expectedSha256 is null ? null : UpdateSignatureNative.Sha256(zip);
        return UpdateSignature.Decide(UpdateSignatureNative.Running(), UpdateSignatureNative.Check(exe),
                                      expectedSha256, actual);
    }

    /// Write the swap script and start it, detached. It waits for this process to exit.
    /// Throws when it could not start; the caller then shuts the app down on success.
    public static void Install(string work)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("unknown running exe");
        var installDir = Path.GetDirectoryName(exe) ?? throw new InvalidOperationException("unknown install directory");
        var app = FindExe(work) is { } staged ? Path.GetDirectoryName(staged)! : throw new FileNotFoundException(ExeName);
        var backup = Path.Combine(Path.GetTempPath(), "agentbar-backup-" + Guid.NewGuid().ToString("N"));
        // The script lives outside `work` so it can delete `work` and then itself.
        var script = Path.Combine(Path.GetTempPath(), "agentbar-swap-" + Guid.NewGuid().ToString("N") + ".cmd");
        var line = UpdateInstallation.CommandLine(script,
            UpdateInstallation.Arguments(Environment.ProcessId, app, installDir, exe, work, backup))
            ?? throw new InvalidOperationException("a path cmd.exe cannot carry safely");
        File.WriteAllText(script, UpdateInstallation.SwapScript);
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var swap = Process.Start(new ProcessStartInfo(cmd, line)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetTempPath(),
        }) ?? throw new InvalidOperationException("the swap script did not start");
    }

    /// The archive may wrap the payload in a top-level folder: anchor on the exe nearest
    /// the top.
    private static string? FindExe(string work)
    {
        var dir = Path.Combine(work, AppDir);
        if (!Directory.Exists(dir)) return null;
        try
        {
            return Directory.GetFiles(dir, ExeName, SearchOption.AllDirectories)
                .OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar))
                .FirstOrDefault();
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// The exe's product version, without build metadata ("1.2.0+abc" → "1.2.0").
    private static string? VersionOfExe(string exe)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(exe).ProductVersion;
            if (string.IsNullOrWhiteSpace(v)) return null;
            var plus = v.IndexOf('+');
            return (plus >= 0 ? v[..plus] : v).Trim();
        }
        catch (FileNotFoundException) { return null; }
    }

    public static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
