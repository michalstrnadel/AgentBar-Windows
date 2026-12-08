using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AgentBar.Core.Extras;
using AgentBar.Core.Games;

namespace AgentBar.Extras;

/// Where screenshots land on this PC, and whether one is fresh enough to offer.
public static class ScreenshotFolder
{
    private static readonly ScreenshotShelf.Cache cache = new();

    /// The Screenshots known folder (it follows a redirection to OneDrive), else
    /// `%USERPROFILE%\Pictures\Screenshots`.
    public static string Path() =>
        ExtrasNative.KnownFolder(ExtrasNative.FolderIdScreenshots)
        ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");

    /// The shot to offer in an open island's footer, or null — and null without even
    /// looking while the switch is off.
    public static string? Current(IPrefsStore prefs) =>
        cache.Current(ExtrasPrefs.Read(prefs).ScreenshotShelf, Path(), DateTime.UtcNow);
}

/// The thumbnail in the footer: drag it out like the file it is, or click it to pick a
/// session. Lives only inside an island that is already open; it never opens one.
public sealed class ScreenshotChip : Border
{
    public string File { get; }
    /// A click (not a drag): the island offers the sessions to hand it to.
    public event Action<ScreenshotChip>? Choose;
    private Point? _downAt;

    public ScreenshotChip(string file)
    {
        File = file;
        Width = 34;
        Height = 22;
        CornerRadius = new CornerRadius(4);
        BorderThickness = new Thickness(1);
        BorderBrush = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255));
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        ToolTip = "Your latest screenshot — drag it onto a session, or click to choose one";
        AutomationProperties.SetName(this, "Latest screenshot. Hand it to a session.");
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad; // never hold the file open
            bmp.DecodePixelWidth = 68;
            bmp.UriSource = new Uri(file, UriKind.Absolute);
            bmp.EndInit();
            // Aspect fill: the middle of the shot, never stretched.
            Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UriFormatException or ArgumentException)
        {
            Background = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255));
        }
        MouseLeftButtonDown += (_, e) => { _downAt = e.GetPosition(this); CaptureMouse(); };
        MouseMove += (_, e) =>
        {
            if (_downAt is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - start.X) + Math.Abs(p.Y - start.Y) <= 3) return;
            _downAt = null;
            ReleaseMouseCapture();
            DragDrop.DoDragDrop(this, new DataObject(DataFormats.FileDrop, new[] { File }), DragDropEffects.Copy);
        };
        MouseLeftButtonUp += (_, _) =>
        {
            ReleaseMouseCapture();
            if (_downAt is null) return;
            _downAt = null;
            Choose?.Invoke(this);
        };
    }
}
