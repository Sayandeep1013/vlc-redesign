using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace RedesignPlayer.Core;

/// <summary>A published release newer than this one. Asset fields are empty when it came from the saved state.</summary>
public sealed record UpdateInfo(Version Version, string Url, string AssetUrl = "", long AssetSize = 0, string SumsUrl = "");

/// <summary>
/// Updates from GitHub releases: asks for the latest published release (no drafts, no
/// pre-releases), downloads this build's variant of the exe, checks it against the release's
/// SHA256SUMS.txt and puts it in place of the running exe. Windows lets a running exe be renamed
/// (not deleted), so the old one becomes "&lt;exe&gt;.old" and is deleted on the next start.
/// Nothing about the user or their files is sent.
/// </summary>
public static class UpdateCheck
{
    public const string Repo = "Sayandeep1013/vlc-redesign";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";
    const string DownloadPrefix = "https://github.com/" + Repo + "/releases/download/";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    // Downloads can take minutes on a slow line; stalls are caught per read instead.
    static readonly HttpClient Download = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>This build's version (major.minor.patch).</summary>
    public static Version Current => Normalize(typeof(UpdateCheck).Assembly.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>Built with .NET inside (the big exe) rather than the small one that needs .NET installed.</summary>
#if SELF_CONTAINED
    public static readonly bool SelfContained = true;
#else
    public static readonly bool SelfContained = false;
#endif

    /// <summary>The release file that matches this build (the one with .NET inside, or the small one).</summary>
    public static string AssetName(Version v) => $"VLC-Redesign-{v.ToString(3)}-win-x64{(SelfContained ? "" : "-small")}.exe";

    static string ExePath => Environment.ProcessPath ?? throw new InvalidOperationException("The app's own path is unknown.");
    static string OldPath => ExePath + ".old";
    static string PartPath => ExePath + ".download";

    /// <summary>The latest release, or null if it couldn't be read. Throws only on cancellation.</summary>
    public static async Task<UpdateInfo?> LatestAsync(CancellationToken ct)
    {
        try
        {
            using var req = Request($"https://api.github.com/repos/{Repo}/releases/latest");
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            using var resp = await Http.SendAsync(req, ct);
            // 404: no release yet; 403/429: rate limited. Either way, try again another day.
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (Flag(root, "draft") || Flag(root, "prerelease")) return null;
            if (!Version.TryParse(Str(root, "tag_name").TrimStart('v', 'V'), out var v)) return null;
            v = Normalize(v);
            string url = Str(root, "html_url");
            // Only ever open or download from this repository.
            if (!url.StartsWith($"https://github.com/{Repo}/", StringComparison.OrdinalIgnoreCase)) url = ReleasesPage;
            string asset = "", sums = ""; long size = 0;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                foreach (var a in assets.EnumerateArray())
                {
                    string name = Str(a, "name"), dl = Str(a, "browser_download_url");
                    if (!dl.StartsWith(DownloadPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.Equals(AssetName(v), StringComparison.OrdinalIgnoreCase))
                    {
                        asset = dl;
                        size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
                    }
                    else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) sums = dl;
                }
            return new UpdateInfo(v, url, asset, size, sums);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException) { return null; }
    }

    public static bool IsNewer(Version v) => Normalize(v) > Current;

    /// <summary>
    /// Downloads the update, checks its SHA-256 and swaps it in for the running exe.
    /// Throws <see cref="UpdateException"/> with a message for the user when it can't.
    /// </summary>
    public static async Task InstallAsync(UpdateInfo info, IProgress<double> progress, CancellationToken ct)
    {
        if (info.AssetUrl.Length == 0 || info.SumsUrl.Length == 0)
            throw new UpdateException($"Version {info.Version.ToString(3)} has no {(SelfContained ? "" : "small ")}download for this app.");
        string exe = ExePath, part = PartPath;
        string want = await ExpectedHashAsync(info, ct);
        try
        {
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                using var req = Request(info.AssetUrl);
                using var resp = await Download.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!resp.IsSuccessStatusCode) throw new UpdateException($"The download failed (HTTP {(int)resp.StatusCode}). Try again later.");
                long total = resp.Content.Headers.ContentLength ?? info.AssetSize;
                await using var body = await resp.Content.ReadAsStreamAsync(ct);
                var buf = new byte[1 << 16];
                long got = 0;
                while (true)
                {
                    // Give up if nothing arrives for 60 s.
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    stall.CancelAfter(TimeSpan.FromSeconds(60));
                    int n;
                    try { n = await body.ReadAsync(buf, stall.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new UpdateException("The download stalled. Check your internet connection and try again."); }
                    if (n == 0) break;
                    await file.WriteAsync(buf.AsMemory(0, n), ct);
                    got += n;
                    if (total > 0) progress.Report(Math.Min(1, (double)got / total));
                }
            }
            string have;
            await using (var check = File.OpenRead(part)) have = Convert.ToHexString(await SHA256.HashDataAsync(check, ct));
            if (!have.Equals(want, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("The download didn't match the release's checksum, so it wasn't installed. Try again later.");

            // Swap: the running exe can be renamed but not overwritten.
            TryDelete(OldPath);
            string old = File.Exists(OldPath) ? $"{exe}.{Environment.ProcessId}.old" : OldPath; // another copy still runs the last old one
            File.Move(exe, old);
            try { File.Move(part, exe); }
            catch { File.Move(old, exe); throw; }
        }
        catch (UnauthorizedAccessException)
        {
            throw new UpdateException($"VLC Redesign can't write to its folder ({Path.GetDirectoryName(exe)}), so it can't update itself there. Download the new version from the release page instead.", folderLocked: true);
        }
        catch (IOException ex) when (ex is not FileNotFoundException)
        {
            throw new UpdateException("The update couldn't be saved next to the app: " + ex.Message);
        }
        catch (HttpRequestException)
        {
            throw new UpdateException("The download failed. Check your internet connection and try again.");
        }
        finally { TryDelete(part); }
    }

    /// <summary>Deletes what an earlier update left behind (the replaced exe, an unfinished download).</summary>
    public static void CleanUp()
    {
        try
        {
            string exe = ExePath, dir = Path.GetDirectoryName(exe)!, name = Path.GetFileName(exe);
            foreach (var f in Directory.EnumerateFiles(dir, name + ".*"))
                if (f.EndsWith(".old", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".download", StringComparison.OrdinalIgnoreCase))
                    TryDelete(f); // still in use by another running copy: next time
        }
        catch { }
    }

    /// <summary>Starts the (updated) exe with these arguments.</summary>
    public static void Relaunch(IEnumerable<string> args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(ExePath) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        System.Diagnostics.Process.Start(psi);
    }

    static async Task<string> ExpectedHashAsync(UpdateInfo info, CancellationToken ct)
    {
        string text;
        try
        {
            using var req = Request(info.SumsUrl);
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) throw new UpdateException("Couldn't read the release's checksums. Try again later.");
            text = await resp.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException) { throw new UpdateException("The download failed. Check your internet connection and try again."); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new UpdateException("GitHub didn't answer. Try again later."); }
        string name = AssetName(info.Version);
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*').Equals(name, StringComparison.OrdinalIgnoreCase) && parts[0].Length == 64)
                return parts[0];
        }
        throw new UpdateException("The release's checksums don't list this download, so it wasn't installed.");
    }

    static HttpRequestMessage Request(string url)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", $"VLC-Redesign/{Current}");
        return req;
    }

    static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;
    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
}

public sealed class UpdateException(string message, bool folderLocked = false) : Exception(message)
{
    /// <summary>The app's folder isn't writable; the release page is the way to update.</summary>
    public bool FolderLocked { get; } = folderLocked;
}
