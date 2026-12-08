using System.Globalization;

namespace AgentBar.Core.Usage;

/// `UsageCenter.compact`, in a file of its own so the history units can use it before
/// (and without) the rest of `UsageCenter`.
public sealed partial class UsageCenter
{
    /// 1 234 567 → "1.2M", 45 600 → "46k", 999 → "999".
    public static string Compact(long n) => n switch
    {
        >= 1_000_000 => (n / 1_000_000.0).ToString("F1", CultureInfo.InvariantCulture) + "M",
        >= 1_000 => (n / 1_000.0).ToString("F0", CultureInfo.InvariantCulture) + "k",
        _ => n.ToString(CultureInfo.InvariantCulture),
    };
}
