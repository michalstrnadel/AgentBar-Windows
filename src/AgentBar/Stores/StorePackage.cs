using System;
using System.IO;
using System.Runtime.InteropServices;

namespace AgentBar.Stores;

/// Whether this copy runs from an MSIX package (the Microsoft Store build) rather than
/// from the installer or the portable zip.
///
/// A packaged copy lives in a read-only, versioned folder under `WindowsApps` and gets
/// its writes to `HKCU` folded into a private hive, so four things work differently:
/// the Store updates it (the in-app updater stays out), Start at sign-in is the
/// manifest's `StartupTask`, `agentbar://` and the toast identity come from the
/// manifest, and a hook relaunches it through the `agentbar.exe` execution alias, not
/// the exe's own path (which changes with every version and cannot be started directly).
public static class StorePackage
{
    private const int AppModelErrorNoPackage = 15700;

    private static readonly Lazy<bool> packaged = new(Detect);

    public static bool IsPackaged => packaged.Value;

    /// The page Windows shows for Store updates: a click on Check for Updates… in a
    /// packaged copy lands there, because the Store, not AgentBar, installs its updates.
    public const string UpdatesUri = "ms-windows-store://downloadsandupdates";

    /// The path a hook starts to bring AgentBar back: the execution alias the manifest
    /// declares (`installer/msix/AppxManifest.xml`).
    public static string AliasPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "WindowsApps", "agentbar.exe");

    private static bool Detect()
    {
        try
        {
            uint length = 0;
            return GetCurrentPackageFullName(ref length, IntPtr.Zero) != AppModelErrorNoPackage;
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);
}
