using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AgentBar.Core.Mascot;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;

namespace AgentBar.Rendering;

/// Plays a `MascotPlan` (decided by `MascotDriver` in Core): steps the working loop at
/// the sprite's own rate times the tempo, holds the resting picture otherwise, and hands
/// every frame — badged with the plan's dot — to whoever draws the mascot. The tray icon
/// and the island pill are both fed from one of these, so they show the same mascot from
/// one timer.
///
/// Loops come from `Sprite.Loop`, rests from `Sprite.Resting`: a `markFrames` agent's
/// frame 0 is a resting-only mark and never plays in its loop. Claude plays its scenes
/// (`ClawdScenes`) whole, cutting only at a scene's last frame (`MascotReel`).
public sealed class IconAnimator : IDisposable
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render);
    private readonly Func<string, ClawdScene> _sceneFor;
    private readonly Func<bool> _reduceMotion;
    private MascotReel<ImageSource>? _reel;
    private MascotPlan _plan = new();
    private int _hopFrames;

    /// A new picture, badged and ready to draw.
    public event Action<ImageSource>? Frame;
    /// Draw in the taskbar's own colour instead of the brands' (`IconColor`).
    public bool Monochrome { get; set; }
    public ImageSource? Current { get; private set; }

    public IconAnimator(Func<string, ClawdScene> sceneFor, Func<bool>? reduceMotion = null)
    {
        _sceneFor = sceneFor;
        _reduceMotion = reduceMotion ?? (() => !SystemParameters.ClientAreaAnimation);
        _timer.Tick += (_, _) => Advance();
    }

    public void Play(MascotPlan plan)
    {
        var sameReel = plan.ReelKey.Length > 0 && plan.ReelKey == _plan.ReelKey && _reel is not null;
        _plan = plan;
        switch (plan.Kind)
        {
            case MascotPlanKind.Working:
            case MascotPlanKind.Multi when plan.AnimatorId is not null:
            {
                var agent = plan.Kind == MascotPlanKind.Multi ? plan.AnimatorId! : plan.AgentId;
                var sprite = SpriteCatalog.For(agent);
                if (!sameReel)
                {
                    _reel = agent == "claude"
                        ? new MascotReel<ImageSource>(plan.ReelKey, SceneFrames(_sceneFor(agent), sprite), () => SceneFrames(_sceneFor(agent), sprite))
                        : new MascotReel<ImageSource>(plan.ReelKey, sprite.Loop);
                }
                var fps = Math.Max(1, sprite.Fps) * Math.Max(0.1, plan.Pace);
                _timer.Interval = TimeSpan.FromSeconds(1.0 / fps);
                if (_reduceMotion()) _timer.Stop(); else _timer.Start();
                Publish(_reel?.Current);
                break;
            }
            default:
                _reel = null;
                // One celebratory hop, then rest; nothing else moves.
                _hopFrames = plan.Hop ? 6 : 0;
                if (_hopFrames > 0)
                {
                    _timer.Interval = TimeSpan.FromSeconds(1.0 / 24);
                    _timer.Start();
                }
                else _timer.Stop();
                Publish(null);
                break;
        }
    }

    private void Advance()
    {
        if (_hopFrames > 0)
        {
            _hopFrames--;
            Publish(null, hop: Math.Sin(Math.PI * _hopFrames / 6) * 3);
            if (_hopFrames == 0) _timer.Stop();
            return;
        }
        Publish(_reel?.Advance());
    }

    /// A scene's frames in the order its rhythm plays them; the walk is the sprite loop.
    private IReadOnlyList<ImageSource> SceneFrames(ClawdScene scene, Sprite sprite)
    {
        var reel = scene.Reel();
        if (scene == ClawdScene.Walk || reel is null) return sprite.Loop;
        var frames = new List<ImageSource>();
        for (var i = 0; i < reel.Rhythm.Count; i++)
        {
            var pose = scene.PoseAt(i, _reduceMotion()) ?? 0;
            if (ArtCatalog.Get("clawd-scene", scene.ArtKey(), pose) is { } img) frames.Add(img);
        }
        return frames.Count > 0 ? frames : sprite.Loop;
    }

    private void Publish(ImageSource? working, double hop = 0)
    {
        var image = _plan.Kind == MascotPlanKind.Multi
            ? MascotImage.Row(_plan.Parts, working, Monochrome)
            : MascotImage.Compose(working ?? RestingPicture(_plan), _plan.Dot, Monochrome, hop);
        Current = image;
        Frame?.Invoke(image);
    }

    /// The still a plan rests on: Clawd asleep, sad, raising a hand — or the agent's mark.
    private static ImageSource? RestingPicture(MascotPlan plan)
    {
        var sprite = SpriteCatalog.For(plan.AgentId);
        ClawdScene? scene = plan.Kind == MascotPlanKind.Still ? plan.Scene
            : plan.Kind == MascotPlanKind.Waiting && plan.AgentId == "claude" ? plan.Scene
            : plan.Asleep ? ClawdScene.Sleep
            : plan.Sad ? ClawdScene.Sad
            : null;
        if (scene is { } s && plan.AgentId == "claude" && ArtCatalog.Get("clawd-scene", s.ArtKey(), 0) is { } still) return still;
        return sprite.Resting;
    }

    public void Dispose() => _timer.Stop();
}

/// The mascot picture, composed: the frame scaled into a square, a dot in the corner for
/// a request (amber), a question (blue) or a failure (red).
public static class MascotImage
{
    public const int Size = 32; // oversized so the shell downscales crisply across DPIs

    public static ImageSource Compose(ImageSource? frame, MascotDot dot, bool monochrome, double hop = 0)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            DrawFrame(dc, frame, new Rect(0, -hop, Size, Size), monochrome);
            DrawDot(dc, dot, Size);
        }
        return Freeze(visual, Size, Size);
    }

    /// Two or more agents side by side; only the animator's frame moves.
    public static ImageSource Row(IReadOnlyList<MascotPart> parts, ImageSource? working, bool monochrome)
    {
        var n = Math.Max(1, parts.Count);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            for (var i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                var sprite = SpriteCatalog.For(p.AgentId);
                var frame = p.Animates && working is not null ? working : sprite.Resting;
                var rect = new Rect(i * Size, 0, Size, Size);
                DrawFrame(dc, frame, rect, monochrome);
                dc.PushTransform(new TranslateTransform(i * Size, 0));
                DrawDot(dc, p.Dot, Size);
                dc.Pop();
            }
        }
        return Freeze(visual, n * Size, Size);
    }

    private static void DrawFrame(DrawingContext dc, ImageSource? frame, Rect box, bool monochrome)
    {
        if (frame is null || frame.Width <= 0 || frame.Height <= 0)
        {
            dc.DrawEllipse(new SolidColorBrush(StatusColors.Idle), null, new Point(box.X + box.Width / 2, box.Y + box.Height / 2), box.Width * 0.3, box.Width * 0.3);
            return;
        }
        var scale = Math.Min(box.Width / frame.Width, box.Height / frame.Height);
        var w = frame.Width * scale;
        var h = frame.Height * scale;
        var r = new Rect(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
        if (!monochrome)
        {
            dc.DrawImage(frame, r);
            return;
        }
        // Monochrome: the silhouette in the taskbar's text colour.
        dc.PushOpacityMask(new ImageBrush(frame) { Viewport = r, ViewportUnits = BrushMappingMode.Absolute });
        dc.DrawRectangle(SystemColors.ControlLightLightBrush, null, r);
        dc.Pop();
    }

    private static void DrawDot(DrawingContext dc, MascotDot dot, double size)
    {
        if (dot == MascotDot.None) return;
        var color = dot switch
        {
            MascotDot.Amber => Palette.AmberDot,
            MascotDot.Question => Palette.QuestionDot,
            _ => Palette.SystemRed,
        };
        var d = size * 0.36;
        var ring = new Pen(new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0)), 0.75);
        dc.DrawEllipse(new SolidColorBrush(Ink.Color(color)), ring, new Point(size - d / 2, d / 2), d / 2, d / 2);
    }

    private static ImageSource Freeze(Visual visual, int w, int h)
    {
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }
}

/// ARGB `uint` (Core's colours) to WPF.
public static class Ink
{
    public static Color Color(uint argb) => System.Windows.Media.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    public static SolidColorBrush Brush(uint argb)
    {
        var b = new SolidColorBrush(Color(argb));
        b.Freeze();
        return b;
    }
}
