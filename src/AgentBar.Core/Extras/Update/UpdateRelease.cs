using System.Text.Json.Nodes;

namespace AgentBar.Core.Extras;

/// The download a release offers, and the SHA-256 the release lists for it, when it
/// lists one (GitHub's own `digest` field, or a checksum file beside it).
public sealed record UpdateAsset(string Name, string Url, string? Sha256 = null);

/// What `GET /repos/{repo}/releases/latest` says, read defensively: anything missing or
/// of the wrong type reads as absent, never as an exception.
public sealed record UpdateRelease(string Tag, string Version, string? Body, UpdateAsset? Asset,
                                   string? ChecksumUrl = null, string? ChecksumName = null)
{
    public const string Repo = "michalstrnadel/AgentBar-Windows";
    public const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases";

    /// The release page for `version`, or the latest one.
    public static string PageFor(string? version) =>
        version is null ? ReleasesPage + "/latest" : $"{ReleasesPage}/tag/v{version}";

    /// The parsed release, or null when the payload is not one (no `tag_name`).
    /// `arch` is the running process's architecture ("x64", "arm64"): a build for the
    /// other one would not start.
    public static UpdateRelease? Parse(string json, string arch = "x64")
    {
        JsonObject? o;
        try { o = JsonNode.Parse(json) as JsonObject; }
        catch (System.Text.Json.JsonException) { return null; }
        if (o?["tag_name"] is not JsonValue tv || !tv.TryGetValue(out string? tag) || string.IsNullOrEmpty(tag)) return null;
        var version = tag.StartsWith('v') ? tag[1..] : tag;
        var body = o["body"] is JsonValue bv && bv.TryGetValue(out string? b) ? b : null;

        var assets = new List<(string Name, string Url, string? Digest)>();
        if (o["assets"] is JsonArray arr)
        {
            foreach (var n in arr)
            {
                if (n is not JsonObject a) continue;
                if (a["name"] is not JsonValue nv || !nv.TryGetValue(out string? name) || string.IsNullOrEmpty(name)) continue;
                if (a["browser_download_url"] is not JsonValue uv || !uv.TryGetValue(out string? url) || string.IsNullOrEmpty(url)) continue;
                var digest = a["digest"] is JsonValue dv && dv.TryGetValue(out string? d) ? d : null;
                assets.Add((name, url, digest));
            }
        }

        var pick = PickAsset(assets.Select(a => a.Name).ToList(), arch);
        if (pick is null) return new UpdateRelease(tag, version, body, null);
        var chosen = assets.First(a => a.Name == pick);
        var asset = new UpdateAsset(chosen.Name, chosen.Url, DigestField(chosen.Digest));
        // No digest from the API: a checksum file the release carries is the next best
        // thing — `<asset>.sha256`, or one `SHA256SUMS` for every asset.
        if (asset.Sha256 is null)
        {
            var sidecar = assets.FirstOrDefault(a => string.Equals(a.Name, chosen.Name + ".sha256", StringComparison.OrdinalIgnoreCase));
            if (sidecar.Name is null)
                sidecar = assets.FirstOrDefault(a => a.Name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase)
                                                    || a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)
                                                    || a.Name.Equals("checksums.txt", StringComparison.OrdinalIgnoreCase));
            if (sidecar.Name is not null) return new UpdateRelease(tag, version, body, asset, sidecar.Url, sidecar.Name);
        }
        return new UpdateRelease(tag, version, body, asset);
    }

    /// The zip to install: a Windows build for this architecture over a generic one. A
    /// zip that names another architecture is never picked — it would not start here.
    public static string? PickAsset(IReadOnlyList<string> names, string arch = "x64")
    {
        string[] arches = { "x64", "arm64", "x86" };
        string? best = null;
        var bestScore = -1;
        foreach (var name in names)
        {
            var lower = name.ToLowerInvariant();
            if (!lower.EndsWith(".zip", StringComparison.Ordinal)) continue;
            if (arches.Any(a => a != arch && lower.Contains(a, StringComparison.Ordinal))) continue;
            var score = (lower.Contains("win", StringComparison.Ordinal) ? 2 : 0)
                        + (lower.Contains(arch, StringComparison.Ordinal) ? 1 : 0);
            if (score > bestScore) { best = name; bestScore = score; }
        }
        return best;
    }

    /// GitHub's `"digest": "sha256:<hex>"`, as lowercase hex; null for anything else.
    public static string? DigestField(string? digest)
    {
        if (digest is null) return null;
        const string prefix = "sha256:";
        if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        return NormalizeSha256(digest[prefix.Length..]);
    }

    /// The SHA-256 a checksum file lists for `assetName`: a bare `<hex>` (a `.sha256`
    /// sidecar), or `<hex>  <name>` / `<hex> *<name>` lines (`sha256sum` output). A file
    /// that names several assets must name this one; null when it does not.
    public static string? DigestFromChecksumFile(string text, string assetName)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        foreach (var line in lines)
        {
            var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (NormalizeSha256(parts[0]) is not { } hex) continue;
            if (parts.Length == 1)
            {
                if (lines.Count == 1) return hex;
                continue;
            }
            var name = parts[1].TrimStart('*').Trim();
            if (string.Equals(name, assetName, StringComparison.Ordinal)) return hex;
        }
        return null;
    }

    /// 64 hex digits, lowercased; null for anything else.
    public static string? NormalizeSha256(string? s)
    {
        if (s is null) return null;
        s = s.Trim();
        if (s.Length != 64 || !s.All(char.IsAsciiHexDigit)) return null;
        return s.ToLowerInvariant();
    }

    /// Numeric semver compare, tolerant of stray suffixes ("1.6.0-beta" → 1.6.0).
    public static bool IsNewer(string a, string than)
    {
        static int[] Nums(string s) => s.Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => int.TryParse(new string(part.TakeWhile(char.IsAsciiDigit).ToArray()), out var n) ? n : 0)
            .ToArray();
        var x = Nums(a);
        var y = Nums(than);
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var l = i < x.Length ? x[i] : 0;
            var r = i < y.Length ? y[i] : 0;
            if (l != r) return l > r;
        }
        return false;
    }

    /// The same release, by the numbers ("1.2" and "1.2.0" are one version; a Windows
    /// file version's fourth part is zero).
    public static bool SameVersion(string a, string b) => !IsNewer(a, b) && !IsNewer(b, a);
}
