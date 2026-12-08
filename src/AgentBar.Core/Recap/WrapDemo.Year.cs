namespace AgentBar.Core.Recap;

public static partial class WrapDemo
{
    /// The made-up year, added up. Like the made-up day, never shown in the app.
    public static Wrapped Year(double? now = null, TimeZoneInfo? zone = null)
    {
        var z = zone ?? TimeZoneInfo.Local;
        var t = now ?? DemoNow(z);
        return Wrapped.Make(YearDays(t, z), t, z);
    }
}
