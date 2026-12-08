using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Rendering;

namespace AgentBar.Surfaces;

/// The mascot both surfaces draw (macOS `MascotDriver`'s app half): the Core driver
/// decides, `IconAnimator` plays, and this owns the two clocks the driver asks for — the
/// rotating verb every three seconds while Claude works, and the wake-up when nothing
/// ticks (Clawd falling asleep, the sad picture ending). Each surface registers a sink
/// by name and gets (picture, word); neither renders from the other's code.
public sealed class MascotRenderer : IDisposable
{
    public MascotDriver Driver { get; }
    private readonly IconAnimator _animator;
    private readonly DispatcherTimer _words = new() { Interval = TimeSpan.FromSeconds(MascotDriver.WordInterval) };
    private readonly DispatcherTimer _wake = new();
    private readonly Dictionary<string, Action<ImageSource, string>> _sinks = new();

    public ImageSource? Mark => _animator.Current;
    public string Word => Driver.Word;

    public MascotRenderer()
    {
        Driver = new MascotDriver(reduceMotion: () => !SystemParameters.ClientAreaAnimation);
        _animator = new IconAnimator(Driver.SceneFor);
        _animator.Frame += image => Fan(image);
        _words.Tick += (_, _) =>
        {
            Driver.RotateWord();
            Fan(_animator.Current);
        };
        _wake.Tick += (_, _) =>
        {
            _wake.Stop();
            Play(Driver.Render());
        };
        _animator.Monochrome = IconColor.System(SurfacePrefs.Shared);
    }

    public void Sink(string name, Action<ImageSource, string>? sink)
    {
        if (sink is null) _sinks.Remove(name);
        else
        {
            _sinks[name] = sink;
            if (_animator.Current is { } now) sink(now, Driver.Word);
        }
    }

    public void Update(IReadOnlyList<Session> sessions) => Play(Driver.Update(sessions));

    public void ColorChanged()
    {
        _animator.Monochrome = IconColor.System(SurfacePrefs.Shared);
        Play(Driver.Render());
    }

    private void Play(MascotPlan plan)
    {
        _animator.Play(plan);
        if (Driver.WordsRotate) { if (!_words.IsEnabled) _words.Start(); }
        else _words.Stop();
        _wake.Stop();
        if (Driver.NextWake is { } at)
        {
            var wait = Math.Max(0.5, at - Session.UnixNow());
            _wake.Interval = TimeSpan.FromSeconds(wait);
            _wake.Start();
        }
    }

    private void Fan(ImageSource? image)
    {
        if (image is null) return;
        foreach (var sink in _sinks.Values) sink(image, Driver.Word);
    }

    public void Dispose()
    {
        _words.Stop();
        _wake.Stop();
        _animator.Dispose();
    }
}
