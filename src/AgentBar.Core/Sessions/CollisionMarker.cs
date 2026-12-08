namespace AgentBar.Core.Sessions;

/// The Collision Radar marker (`Collisions`): a small flat square, filled for a file two
/// sessions edited, an outline for a shared working tree. No glow, no badge — it sits at
/// the front of a row's note and says which of the two it is.
///
/// Core holds what the marker is — its size, whether it is filled, its colour — and the
/// app draws it (the macOS unit draws with AppKit; the WPF side draws a `Rectangle`).
public static class CollisionMarker
{
    /// Side of the square, in device-independent pixels.
    public const double Size = 7;
    public const double CornerRadius = 1.5;
    /// The outline's width for a tree overlap.
    public const double StrokeWidth = 1.5;

    /// The amber of the "needs you" dot (`IconRenderer.amberDot` on macOS: sRGB 0.95, 0.73,
    /// 0.18), `0xAARRGGBB`.
    public const uint Amber = 0xFFF2BA2E;

    /// Filled for a file collision, an outline for a tree overlap.
    public static bool IsFilled(Collisions.Kind kind) => kind == Collisions.Kind.File;

    /// Amber for a file collision; null for a tree overlap, which is drawn in the
    /// surface's own quiet ink (the island's quiet grey, the menu's tertiary label).
    public static uint? Color(Collisions.Kind kind) => kind == Collisions.Kind.File ? Amber : null;
}
