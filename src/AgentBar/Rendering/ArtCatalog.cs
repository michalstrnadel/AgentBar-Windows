using System;
using System.Collections.Generic;
using System.Windows.Media.Imaging;

namespace AgentBar.Rendering;

/// Every embedded picture, by key: Resources/art/<group>/<name>_<index>.png, as
/// scripts/extract-art.js writes them from the macOS artwork (see art/manifest.json).
///
/// Groups:
/// - `mascot`: the agents' animation frames (claude, codex, copilot, antigravity);
/// - `mark`: single marks and logos (cursorLogo, geminiLogo, qwenMark, devinMark, …);
/// - `clawd-scene`: Clawd's poses, one per `ClawdScene` reel pose (think_0, …);
/// - `break`: Space Bugs (ship, drone/wasp/boss wing beats, burst, token);
/// - `hunt`: Bug Hunt (fly-<kind>, dogHold, dogLaugh, dogWalk, dogSniff, tree, …).
///
/// The text-art groups are one PNG pixel per art pixel; draw them scaled up with
/// `BitmapScalingMode.NearestNeighbor` so the pixels stay pixels. Each image is
/// decoded once, frozen and cached; a missing key is null, never an exception.
public static class ArtCatalog
{
    private static readonly Dictionary<string, BitmapSource?> Cache = new();

    /// `group/name_index`.
    public static string Key(string group, string name, int index = 0) => $"{group}/{name}_{index}";

    public static BitmapSource? Get(string group, string name, int index = 0) => Get(Key(group, name, index));

    public static BitmapSource? Get(string key)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var hit)) return hit;
            var img = Load(key);
            Cache[key] = img;
            return img;
        }
    }

    /// Every frame of `group/name`, from index 0 until the first missing one.
    public static IReadOnlyList<BitmapSource> Frames(string group, string name)
    {
        var list = new List<BitmapSource>();
        for (var i = 0; ; i++)
        {
            var img = Get(group, name, i);
            if (img is null) break;
            list.Add(img);
        }
        return list;
    }

    private static BitmapSource? Load(string key)
    {
        try
        {
            var uri = new Uri($"pack://application:,,,/AgentBar;component/Resources/art/{key}.png", UriKind.Absolute);
            var img = new BitmapImage();
            img.BeginInit();
            img.UriSource = uri;
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch { return null; }
    }
}
