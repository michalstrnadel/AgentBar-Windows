using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AgentBar.Core.Extras;
using AgentBar.Core.Sessions;
using AgentBar.Core.Surfaces;
using AgentBar.Input;
using AgentBar.Surfaces;

namespace AgentBar.Extras;

/// The Win32 half of `DropToAgent`: what was dropped, and handing it over. Called only
/// from a drop the person made on a session's row (the island's `Drop` handler) or a
/// click on the screenshot chip followed by a pick — never from anything else.
public static class DropToAgentHost
{
    /// The paths in a drag: its files, or — for an image dragged out of a browser that has
    /// no file behind it — the image written to `DropsDir` first.
    public static List<string> PathsFrom(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            return files.ToList();
        if (!data.GetDataPresent(DataFormats.Bitmap) || data.GetData(DataFormats.Bitmap) is not BitmapSource image) return new();
        try
        {
            var dir = DropToAgent.DropsDir();
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, DropToAgent.DroppedName(DateTime.Now));
            using (var f = File.Create(path))
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(image));
                enc.Save(f);
            }
            DropToAgent.Prune(dir);
            return new List<string> { path };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new();
        }
    }

    /// Whether the drag carries anything a row can take (for the drag-over cursor).
    public static bool Accepts(IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop) || data.GetDataPresent(DataFormats.Bitmap);

    /// Brings the session forward and puts `paths` in its prompt — or on the clipboard,
    /// when its tab cannot be verified (every Windows host today). `done` runs on the UI
    /// thread with what happened, for the row to say.
    public static void Hand(IReadOnlyList<string> paths, Session s, Action<DropToAgent.Outcome> done)
    {
        var platform = AgentActions.Shared.Platform;
        var app = TerminalApp.AppName(s.TermProgram);
        switch (DropToAgent.Decide(s, paths, platform.CanTargetTab(s.TermProgram), app))
        {
            case DropToAgent.Plan.Refuse r:
                done(new DropToAgent.Outcome.Refused(r.Why));
                return;
            case DropToAgent.Plan.Copy c:
                Put(c.Text);
                platform.FocusSession(s);
                done(new DropToAgent.Outcome.Copied(c.App));
                return;
            case DropToAgent.Plan.Paste p:
                platform.FocusSession(s, landedIn =>
                {
                    if (landedIn is null)
                    {
                        // The tab was not found: the terminal is in front, the path is on
                        // the clipboard, and nothing is typed into a tab nobody verified.
                        Put(p.Text);
                        done(new DropToAgent.Outcome.Copied(p.App));
                        return;
                    }
                    var saved = Snapshot();
                    Put(p.Text);
                    var hwnd = WindowsSurfacePlatform.WindowFor(s);
                    // Typed only while that window is the one in front; Ctrl+V, never Return.
                    if (hwnd == IntPtr.Zero || ExtrasNative.GetForegroundWindow() != hwnd || !ExtrasNative.PasteChord())
                    {
                        done(new DropToAgent.Outcome.Copied(landedIn));
                        return;
                    }
                    // Long enough for the terminal to read it, then the clipboard is the
                    // person's again.
                    var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                    t.Tick += (_, _) => { t.Stop(); Restore(saved); };
                    t.Start();
                    done(new DropToAgent.Outcome.Pasted());
                });
                return;
        }
    }

    private static void Put(string text)
    {
        try { Clipboard.SetText(text); } catch (ExternalException) { }
    }

    private static IDataObject? Snapshot()
    {
        try
        {
            var d = Clipboard.GetDataObject();
            if (d is null) return null;
            var copy = new DataObject();
            foreach (var f in d.GetFormats(false))
            {
                try { if (d.GetData(f) is { } v) copy.SetData(f, v); } catch (ExternalException) { }
            }
            return copy;
        }
        catch (ExternalException) { return null; }
    }

    private static void Restore(IDataObject? saved)
    {
        try
        {
            if (saved is null) Clipboard.Clear();
            else Clipboard.SetDataObject(saved, copy: true);
        }
        catch (ExternalException) { }
    }
}
