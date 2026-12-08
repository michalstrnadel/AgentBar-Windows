using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;
using AgentBar.Core.Recap;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Rendering;
using AgentBar.Surfaces;

namespace AgentBar.Recap;

/// Over the shoulder, on the island (macOS `LiveFeedView`): under the first row of a
/// working Claude Code or Codex session, the last few things it reached for and the last
/// thing it said — and, under the newest shell command that has finished, the last lines
/// it printed.
///
/// It keeps itself current — re-reading the transcript's end every 1.5 s while it is on
/// screen — rather than asking the panel to rebuild, because a rebuild would end a hold
/// on Allow halfway through. It is inside a panel the person opened and goes with it;
/// nothing here opens anything. Off in Settings ▸ General ▸ Island.
///
/// The box hugs what it draws: its height is fixed when the row is built (the panel was
/// sized around it), and a refresh that brings more than fits drops the oldest lines
/// instead of growing past the panel (`LiveFeed.Fitting`).
public sealed class LiveFeedView : FrameworkElement
{
    private static readonly Typeface Mono = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface MonoBold = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface Body = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private readonly Session _session;
    private readonly DispatcherTimer _timer;
    private LiveFeed.Feed _feed;

    public static bool Enabled => SurfacePrefs.Shared.GetBool(LiveFeed.PrefKey) ?? true;

    /// The feed for `session`, or null when it is off, the session is not working, or
    /// there is nothing to show.
    public static LiveFeedView? For(Session session)
    {
        if (!Enabled || !session.State.IsWorking()) return null;
        var feed = LiveFeed.Calm(LiveFeed.Read(session));
        return feed.IsEmpty ? null : new LiveFeedView(session, feed);
    }

    private LiveFeedView(Session session, LiveFeed.Feed feed)
    {
        _session = session;
        _feed = feed;
        Height = LiveFeed.Height(feed);
        Margin = new Thickness(0, 5, 0, 0);
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1.5) };
        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
        Speak();
    }

    private void Refresh()
    {
        if (!IsVisible) return;
        var next = LiveFeed.Calm(LiveFeed.Read(_session));
        if (next.Equals(_feed) || next.IsEmpty) return;
        _feed = next;
        Speak();
        InvalidateVisual();
    }

    private void Speak() => AutomationProperties.SetName(this, LiveFeed.AccessibilityLabel(_feed));

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRoundedRectangle(Ink.Brush(Palette.White(0.05)), null, new Rect(0, 0, ActualWidth, ActualHeight), 6, 6);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var outputIndent = 8 + Text("› ", MonoBold, 10.5, Brushes.White, dpi).WidthIncludingTrailingWhitespace;
        var y = LiveFeed.Pad;
        foreach (var line in LiveFeed.Fitting(_feed, ActualHeight))
        {
            var x = 8.0;
            FormattedText text;
            switch (line)
            {
                case LiveFeed.Line.ItemLine { Item: LiveFeed.Item.Tool t, Newest: var newest }:
                {
                    var arg = t.Arg.Length == 0 ? "" : "  " + t.Arg;
                    text = Text("› " + t.Name + arg, Mono, 10.5, Ink.Brush(Palette.White(newest ? 0.75 : 0.42)), dpi);
                    text.SetForegroundBrush(Ink.Brush(Palette.White(newest ? 0.85 : 0.5)), 0, 2 + t.Name.Length);
                    text.SetFontWeight(FontWeights.SemiBold, 0, 2 + t.Name.Length);
                    break;
                }
                case LiveFeed.Line.ItemLine { Item: LiveFeed.Item.Said said, Newest: var newest }:
                    text = Text($"“{said.Text}”", Body, 11, Ink.Brush(Palette.White(newest ? 0.92 : 0.55)), dpi);
                    break;
                case LiveFeed.Line.OutputLine o:
                    x = outputIndent;
                    text = Text(o.Text, Mono, 9.5, o.Error ? Ink.Brush(Palette.AmberDot & 0xCCFFFFFF) : Ink.Brush(Palette.White(0.4)), dpi);
                    break;
                default:
                    continue;
            }
            text.MaxTextWidth = Math.Max(1, ActualWidth - x - 8);
            text.MaxLineCount = 1;
            text.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(text, new Point(x, y));
            y += line.Height;
        }
    }

    private static FormattedText Text(string s, Typeface face, double size, Brush brush, double dpi) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, dpi);
}
