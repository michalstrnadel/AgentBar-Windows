namespace AgentBar.Core.Surfaces;

/// The few colours both surfaces agree on, as ARGB words (Core draws nothing; WPF
/// converts). macOS's NSColors, kept to their sRGB values so a dot is the same amber
/// on either platform.
public static class Palette
{
    public static uint Rgb(double r, double g, double b, double a = 1) =>
        ((uint)Math.Round(a * 255) << 24) | ((uint)Math.Round(r * 255) << 16)
        | ((uint)Math.Round(g * 255) << 8) | (uint)Math.Round(b * 255);

    /// "Waiting on you": the permission dot.
    public static readonly uint AmberDot = Rgb(0.95, 0.73, 0.18);
    /// A question.
    public static readonly uint QuestionDot = Rgb(0.30, 0.56, 0.95);
    /// The island's red: "✕ Denied", a critical context figure.
    public static readonly uint SoftRed = Rgb(1, 0.45, 0.42);
    /// The island's green: "✓ Allowed".
    public static readonly uint Green = Rgb(0.35, 0.85, 0.45);
    public static readonly uint SystemOrange = 0xFFFF9F0A;
    public static readonly uint SystemRed = 0xFFFF453A;

    public static uint White(double alpha) => Rgb(1, 1, 1, alpha);

    /// Secondary text on the island's black (`IslandInk`). White at 30–38 % came to
    /// about 3:1, under the 4.5:1 small text needs; 55 % is about 6:1, and with high
    /// contrast on it is 75 %.
    public static uint IslandQuiet(bool highContrast) => White(highContrast ? 0.75 : 0.55);
}
