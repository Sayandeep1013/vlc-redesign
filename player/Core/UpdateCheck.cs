using System.Net.Http;
using System.Text.Json;

namespace RedesignPlayer.Core;

/// <summary>A published release newer than this one.</summary>
public sealed record UpdateInfo(Version Version, string Url);

/// <summary>
/// Asks GitHub for the latest published release (no drafts, no pre-releases). Only the version
/// number and the release page link are used; nothing about the user or their files is sent.
/// </summary>
public static class UpdateCheck
{
    public const string Repo = "Sayandeep1013/vlc-redesign";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>This build's version (major.minor.patch).</summary>
    public static Version Current => Normalize(typeof(UpdateCheck).Assembly.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>The latest release, or null if it couldn't be read. Throws only on cancellation.</summary>
    public static async Task<UpdateInfo?> LatestAsync(CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
            req.Headers.TryAddWithoutValidation("User-Agent", $"VLC-Redesign/{Current}");
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            using var resp = await Http.SendAsync(req, ct);
            // 404: no release yet; 403/429: rate limited. Either way, try again another day.
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (Flag(root, "draft") || Flag(root, "prerelease")) return null;
            string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v)) return null;
            string url = root.TryGetProperty("html_url", out var u) ? u.GetString() ?? "" : "";
            // Only ever open this repository's pages.
            if (!url.StartsWith($"https://github.com/{Repo}/", StringComparison.OrdinalIgnoreCase)) url = ReleasesPage;
            return new UpdateInfo(Normalize(v), url);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException) { return null; }
    }

    public static bool IsNewer(Version v) => Normalize(v) > Current;

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;
}
