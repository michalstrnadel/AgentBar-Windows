using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AgentBar.Core.Extras;
using AgentBar.Core.Settings;
using AgentBar.Core.Surfaces;
using AgentBar.Extras;
using AgentBar.Surfaces;

namespace AgentBar.Settings;

/// Settings ▸ What's New: the version that is running and the update on offer, then the
/// notes of what arrived — the releases not yet read on top, tagged, and a few before
/// them for context.
///
/// It is the one place an update has room to explain itself, so it is also where the
/// menu's "What's New" row leads. Opening it is what marks the notes read
/// (`ReleaseNotes.MarkSeen`); nothing else does, and nothing opens it but the person.
public sealed partial class SettingsWindow
{
    private readonly StackPanel _whatsNewHost = new();
    /// Versions whose notes were unseen when this window last showed them. They keep
    /// their "New" tag until the window closes: opening the page is what marks them
    /// read, and a tag that vanished under the reader's eyes would say nothing.
    private readonly HashSet<string> _freshNotes = new();
    private bool _watching;

    private void StartWatching()
    {
        if (_watching) return;
        _watching = true;
        UpdateChecker.Shared.Changed += OnUpdateChanged;
        ReleaseNotes.Changed += OnNotesChanged;
        WatchQuota(true);
    }

    private void StopWatching()
    {
        if (!_watching) return;
        _watching = false;
        UpdateChecker.Shared.Changed -= OnUpdateChanged;
        ReleaseNotes.Changed -= OnNotesChanged;
        WatchQuota(false);
        _freshNotes.Clear();
    }

    private void OnUpdateChanged() => Dispatcher.BeginInvoke(() => SyncWhatsNew(markingSeen: false));
    private void OnNotesChanged() => Dispatcher.BeginInvoke(SyncNotesDot);

    private static string Current => UpdateChecker.Shared.CurrentVersion;

    private void SyncNotesDot()
    {
        var unread = ReleaseNotes.Unseen(Current, ReleaseNotes.Bundled, SurfacePrefs.Shared).Count > 0;
        if (_items.TryGetValue(SettingsPage.WhatsNew, out var item)) item.ShowsDot = unread;
    }

    /// The updater's state in What's New's words.
    public static (UpdatePhase Phase, string Version) Phase(UpdateChecker u) => u.Status.State switch
    {
        UpdateStatus.Kind.Checking => (UpdatePhase.Checking, ""),
        UpdateStatus.Kind.UpToDate => (UpdatePhase.UpToDate, ""),
        UpdateStatus.Kind.Available => (UpdatePhase.Available, u.LatestVersion ?? ""),
        UpdateStatus.Kind.Downloading => (UpdatePhase.Downloading, u.LatestVersion ?? ""),
        UpdateStatus.Kind.Ready => (UpdatePhase.Ready, u.LatestVersion ?? ""),
        UpdateStatus.Kind.Failed => (UpdatePhase.Failed, ""),
        _ => (UpdatePhase.Idle, ""),
    };

    /// The page from scratch. `markingSeen` when it is on screen: the unread notes are
    /// drawn with their tag first, then counted as read.
    private void SyncWhatsNew(bool markingSeen)
    {
        var d = SurfacePrefs.Shared;
        var all = ReleaseNotes.Bundled;
        var unseen = ReleaseNotes.Unseen(Current, all, d);
        if (markingSeen) foreach (var r in unseen) _freshNotes.Add(r.Version);

        _whatsNewHost.Children.Clear();
        var (phase, version) = Phase(UpdateChecker.Shared);
        var button = SettingsChrome.SmallButton(WhatsNewPage.ButtonTitle(phase), () =>
        {
            if (WhatsNewPage.ButtonInstalls(Phase(UpdateChecker.Shared).Phase)) _ = UpdateChecker.Shared.InstallAvailable();
            else _ = UpdateChecker.Shared.Check(manual: true);
        });
        button.IsEnabled = WhatsNewPage.ButtonEnabled(phase);
        // The sentence has a row of its own: under the name, the caption's width leaves
        // room for a switch, and "Check for Updates" was cut short.
        _whatsNewHost.Children.Add(SettingsChrome.Card(
            SettingsChrome.Row($"AgentBar {Current}", null, button),
            Note(WhatsNewPage.StatusLine(phase, version, UpdatePrefs.AutoUpdate(d)))));

        var unread = unseen.Select(r => r.Version).Concat(_freshNotes).ToHashSet();
        var shown = WhatsNewPage.Shown(all, Current, unread, WhatsNewPage.OlderNotesShown);
        if (all.Count == 0)
        {
            _whatsNewHost.Children.Add(Note(WhatsNewPage.NoBundledNotes));
        }
        else
        {
            _whatsNewHost.Children.Add(SettingsChrome.Header(WhatsNewPage.InstalledHeader(shown.Unread.Count)));
            foreach (var r in shown.Unread) _whatsNewHost.Children.Add(ReleaseCard(r, "New"));
            foreach (var r in shown.Older) _whatsNewHost.Children.Add(ReleaseCard(r, null));
        }
        var more = SettingsChrome.SmallButton("All releases on GitHub", () => OpenUri(ReleaseNotes.AllReleasesUrl));
        more.ToolTip = ReleaseNotes.AllReleasesUrl;
        more.HorizontalAlignment = HorizontalAlignment.Left;
        more.Margin = new Thickness(0, 8, 0, 0);
        _whatsNewHost.Children.Add(more);

        if (markingSeen) ReleaseNotes.MarkSeen(Current, d);
        SyncNotesDot();
    }

    /// One release: its number, a tag, its date, and its notes.
    private static FrameworkElement ReleaseCard(ReleaseNotes.Release r, string? tag)
    {
        var date = SettingsChrome.Caption(r.Date is { } ymd ? ReleaseNotes.DisplayDate(ymd) : "");
        var name = new StackPanel { Orientation = Orientation.Horizontal };
        name.Children.Add(SettingsChrome.Title(r.Version, 13.5, FontWeights.SemiBold));
        if (tag is not null) name.Children.Add(Pill(tag));
        var rows = new List<FrameworkElement> { SettingsChrome.CustomRow(SettingsChrome.Line(name, date)) };
        if (r.Blocks.Count > 0) rows.Add(SettingsChrome.CustomRow(new ReleaseNotesView(r), minHeight: 0));
        return SettingsChrome.Card(rows.ToArray());
    }

    /// The accent-filled tag beside an unread release.
    private static FrameworkElement Pill(string text) => new Border
    {
        Background = new SolidColorBrush(SettingsChrome.Accent),
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(6, 1, 6, 1),
        Margin = new Thickness(8, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White },
    };
}
