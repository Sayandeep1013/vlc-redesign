using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RedesignPlayer.Core;

/// <summary>One subtitle file offered by OpenSubtitles.</summary>
public sealed record SubtitleResult(
    long FileId, string Release, string FileName, string Language, int Downloads, double Rating,
    bool HearingImpaired, bool MachineTranslated, bool Trusted, bool HashMatch, string Title);

/// <summary>What to search for, worked out from a file name like "Show.Name.S01E04.1080p.WEB.mkv".</summary>
public sealed record SubtitleQuery(string Text, int? Season, int? Episode, int? Year)
{
    static readonly Regex SeasonEpisode = new(@"\b[Ss](\d{1,2})[ ._-]?[Ee](\d{1,3})\b|\b(\d{1,2})x(\d{2,3})\b", RegexOptions.Compiled);
    static readonly Regex YearRx = new(@"(?<![\d])(19\d\d|20\d\d)(?![\d])", RegexOptions.Compiled);
    // Release tags: everything from the first one on is noise for a search.
    static readonly Regex Junk = new(@"\b(2160p|1080p|720p|576p|480p|4k|uhd|hdr10?|dv|web[- ]?(dl|rip)?|bluray|blu-ray|brrip|bdrip|dvdrip|hdtv|hdrip|remux|x264|x265|h\.?26[45]|hevc|avc|aac\d?|ac3|dts|ddp?\d|atmos|10bit|proper|repack|extended|unrated|imax|amzn|nf|dsnp|hmax|atvp)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static SubtitleQuery Parse(string text)
    {
        string s = text.Replace('.', ' ').Replace('_', ' ');
        int? season = null, episode = null, year = null;
        var se = SeasonEpisode.Match(s);
        if (se.Success)
        {
            season = int.Parse(se.Groups[1].Success ? se.Groups[1].Value : se.Groups[3].Value);
            episode = int.Parse(se.Groups[2].Success ? se.Groups[2].Value : se.Groups[4].Value);
            s = s[..se.Index]; // the show name comes before SxxEyy; the episode title after it is optional noise
        }
        var junk = Junk.Match(s);
        if (junk.Success && junk.Index > 0) s = s[..junk.Index];
        // A year in the name is kept as a filter and cut from the text ("Dune 2021" → "Dune", 2021).
        var y = YearRx.Matches(s).LastOrDefault();
        if (y != null && y.Index > 0) { year = int.Parse(y.Value); s = s[..y.Index]; }
        s = Regex.Replace(s, @"[\[\]\(\)\{\}]", " ");
        s = Regex.Replace(s, @"\s+", " ").Trim(' ', '-');
        if (s.Length == 0) s = text.Trim();
        return new SubtitleQuery(s, season, episode, season == null ? year : null);
    }

    /// <summary>The query as the user sees it in the search box.</summary>
    public string Display() =>
        Text + (Season is { } se && Episode is { } ep ? $" S{se:00}E{ep:00}" : "") + (Year is { } y ? $" {y}" : "");
}

/// <summary>
/// How likely a subtitle is timed for this video, judged from release names. Subtitles are
/// timed to one release: the same group and source (BluRay, WEB, HDTV) almost always line up,
/// while another cut (extended, director's) or source can be seconds off or drift.
/// </summary>
public readonly record struct ReleaseMatch(int Score, bool SameRelease, bool DifferentCut)
{
    public static readonly ReleaseMatch None = new(0, false, false);

    static readonly string[][] Sources =
    {
        new[] { "bluray", "bdrip", "brrip", "bdremux", "bd25", "bd50" },
        new[] { "webdl", "webrip", "web", "amzn", "nf", "dsnp", "hmax", "atvp", "itunes" },
        new[] { "hdtv", "pdtv", "dsr" },
        new[] { "dvdrip", "dvd", "dvd5", "dvd9" },
    };
    static readonly string[] Cuts = { "extended", "unrated", "directors", "dc", "theatrical", "uncut", "remastered" };
    static readonly string[] Resolutions = { "2160p", "1080p", "720p", "576p", "480p" };
    // The group ends the name: "-SPARKS", "-[YTS.AM]", "-YTS.MX", "-NTb[rarbg]".
    static readonly Regex Group = new(@"-\s*\[?([A-Za-z0-9]+)(?:[.\[\]][^-]*)?$", RegexOptions.Compiled);
    static readonly Regex FileExt = new(@"\.(mkv|mp4|m4v|avi|webm|ts|srt|ass|ssa|sub|vtt|smi)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static ReleaseMatch Compare(string videoName, string subtitleRelease)
    {
        var a = Tokens(videoName);
        var b = Tokens(subtitleRelease);
        int score = 0;
        bool sameGroup = GroupOf(videoName) is { } ga && GroupOf(subtitleRelease) is { } gb && ga == gb;
        if (sameGroup) score += 4;
        int sa = SourceOf(a), sb = SourceOf(b);
        if (sa >= 0 && sa == sb) score += 2;
        else if (sa >= 0 && sb >= 0) score -= 1;
        if (Resolutions.FirstOrDefault(a.Contains) is { } ra && b.Contains(ra)) score += 1;
        // A cut named on one side only (or different cuts) means different running times.
        var ca = Cuts.Where(a.Contains).ToHashSet();
        var cb = Cuts.Where(b.Contains).ToHashSet();
        bool differentCut = !ca.SetEquals(cb);
        if (differentCut) score -= 3;
        return new ReleaseMatch(score, sameGroup && !differentCut && (sa < 0 || sb < 0 || sa == sb), differentCut);
    }

    static HashSet<string> Tokens(string s)
    {
        s = s.ToLowerInvariant().Replace("web-dl", "webdl").Replace("web dl", "webdl").Replace("blu-ray", "bluray").Replace("director's", "directors");
        return Regex.Split(s, @"[^a-z0-9]+").Where(t => t.Length > 0).ToHashSet();
    }

    static int SourceOf(HashSet<string> tokens)
    {
        for (int i = 0; i < Sources.Length; i++) if (Sources[i].Any(tokens.Contains)) return i;
        return -1;
    }

    // "Movie.2018.1080p.BluRay.x264-[YTS.AM]" → "yts"; YIFY and YTS are one group.
    static string? GroupOf(string s)
    {
        var m = Group.Match(FileExt.Replace(s.Trim(), ""));
        if (!m.Success) return null;
        var g = m.Groups[1].Value.ToLowerInvariant();
        if (g is "yify") g = "yts";
        // Codecs and tags sometimes end a name without a group ("...-x264").
        return g is "x264" or "x265" or "h264" or "h265" or "hevc" or "avc" or "dl" or "rip" ? null : g;
    }
}

/// <summary>Thrown with a message that can be shown as is.</summary>
public sealed class SubtitleException(string message) : Exception(message);

/// <summary>
/// The OpenSubtitles.com REST API (https://opensubtitles.stoplight.io). Searching is free;
/// downloads count against a daily quota, which is small without an account and bigger with
/// a free one. Needs an API key: built in at release time, or set in VLC_REDESIGN_OPENSUBTITLES_KEY.
/// </summary>
public sealed class OpenSubtitles
{
    static readonly HttpClient Http = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };
    const string DefaultHost = "api.opensubtitles.com";
    string _host = DefaultHost;
    string? _token;

    public string ApiKey { get; }
    public bool HasKey => ApiKey.Length > 0;
    public bool SignedIn => _token != null;
    public string User { get; private set; } = "";
    /// <summary>Downloads left today, once a download or sign-in has told us.</summary>
    public int? Remaining { get; private set; }

    public OpenSubtitles()
    {
        ApiKey = Environment.GetEnvironmentVariable("VLC_REDESIGN_OPENSUBTITLES_KEY") is { Length: > 0 } env ? env
            : typeof(OpenSubtitles).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "OpenSubtitlesApiKey")?.Value ?? "";
    }

    static string UserAgent => $"VLC Redesign v{typeof(OpenSubtitles).Assembly.GetName().Version?.ToString(3) ?? "1"}";

    HttpRequestMessage Request(HttpMethod method, string pathAndQuery)
    {
        var req = new HttpRequestMessage(method, $"https://{_host}/api/v1/{pathAndQuery}");
        req.Headers.TryAddWithoutValidation("Api-Key", ApiKey);
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (_token != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return req;
    }

    async Task<JsonElement> Send(HttpRequestMessage req, CancellationToken ct)
    {
        if (!HasKey) throw new SubtitleException("Subtitle search isn't set up in this build (no OpenSubtitles API key).");
        HttpResponseMessage resp;
        try { resp = await Http.SendAsync(req, ct); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new SubtitleException("OpenSubtitles didn't answer in time. Try again."); }
        catch (HttpRequestException) { throw new SubtitleException("Couldn't reach OpenSubtitles. Check your internet connection."); }
        using (resp)
        {
            string body = await resp.Content.ReadAsStringAsync(ct);
            JsonElement json = default;
            try { json = JsonDocument.Parse(body.Length > 0 ? body : "{}").RootElement.Clone(); } catch (JsonException) { }
            if (resp.IsSuccessStatusCode) return json;
            string? msg = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("message", out var m) ? m.GetString() : null;
            throw resp.StatusCode switch
            {
                HttpStatusCode.Unauthorized when req.RequestUri!.AbsolutePath.EndsWith("/login") => new SubtitleException("Wrong username or password."),
                HttpStatusCode.Unauthorized => new SubtitleException("OpenSubtitles rejected the request. Sign in again."),
                HttpStatusCode.Forbidden => new SubtitleException("OpenSubtitles refused this app's API key."),
                // 406 and 429 both come back when the daily download quota is used up.
                (HttpStatusCode)406 or HttpStatusCode.TooManyRequests => new SubtitleException(QuotaMessage(json, msg)),
                HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway => new SubtitleException("OpenSubtitles is busy right now. Try again in a minute."),
                _ => new SubtitleException(msg is { Length: > 0 } ? $"OpenSubtitles: {msg}" : $"OpenSubtitles returned an error ({(int)resp.StatusCode})."),
            };
        }
    }

    string QuotaMessage(JsonElement json, string? msg)
    {
        Remaining = 0;
        string reset = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("reset_time", out var r) ? $" It resets in {r.GetString()}." : "";
        return SignedIn
            ? $"You've used today's OpenSubtitles downloads.{reset}"
            : $"You've used today's downloads without an account.{reset} Sign in with a free OpenSubtitles account for more.";
    }

    /// <summary>
    /// Searches by file hash (exact matches for this very file) and by name together.
    /// Languages are OpenSubtitles codes ("en", "pt-br"); empty means all.
    /// </summary>
    public async Task<List<SubtitleResult>> SearchAsync(SubtitleQuery q, string? movieHash, string languages, CancellationToken ct)
    {
        // The API wants lower-case parameters in alphabetical order (otherwise it redirects).
        var p = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (q.Episode is { } ep) p["episode_number"] = ep.ToString(CultureInfo.InvariantCulture);
        if (languages.Length > 0) p["languages"] = languages.ToLowerInvariant();
        if (movieHash != null) p["moviehash"] = movieHash;
        p["query"] = q.Text.ToLowerInvariant();
        if (q.Season is { } se) p["season_number"] = se.ToString(CultureInfo.InvariantCulture);
        if (q.Year is { } y) p["year"] = y.ToString(CultureInfo.InvariantCulture);
        string qs = string.Join("&", p.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
        var json = await Send(Request(HttpMethod.Get, "subtitles?" + qs), ct);

        var list = new List<SubtitleResult>();
        if (!json.TryGetProperty("data", out var data)) return list;
        foreach (var d in data.EnumerateArray())
        {
            var a = d.GetProperty("attributes");
            if (!a.TryGetProperty("files", out var files) || files.GetArrayLength() == 0) continue;
            var f = files[0];
            string title = "";
            if (a.TryGetProperty("feature_details", out var fd) && fd.ValueKind == JsonValueKind.Object)
                title = Str(fd, "movie_name") is { Length: > 0 } mn ? mn : Str(fd, "title");
            list.Add(new SubtitleResult(
                FileId: f.GetProperty("file_id").GetInt64(),
                Release: Str(a, "release") is { Length: > 0 } rel ? rel : Str(f, "file_name"),
                FileName: Str(f, "file_name"),
                Language: Str(a, "language"),
                Downloads: a.TryGetProperty("download_count", out var dc) && dc.ValueKind == JsonValueKind.Number ? dc.GetInt32() : 0,
                Rating: a.TryGetProperty("ratings", out var rt) && rt.ValueKind == JsonValueKind.Number ? rt.GetDouble() : 0,
                HearingImpaired: Bool(a, "hearing_impaired"),
                MachineTranslated: Bool(a, "machine_translated") || Bool(a, "ai_translated"),
                Trusted: Bool(a, "from_trusted"),
                HashMatch: Bool(a, "moviehash_match"),
                Title: title));
        }
        // Exact file matches first, then human translations, then the most downloaded.
        return list.OrderByDescending(r => r.HashMatch).ThenBy(r => r.MachineTranslated).ThenByDescending(r => r.Downloads).ToList();
    }

    /// <summary>Downloads one subtitle file and returns its text and the API's suggested file name.</summary>
    public async Task<(byte[] Data, string FileName)> DownloadAsync(long fileId, CancellationToken ct)
    {
        var req = Request(HttpMethod.Post, "download");
        req.Content = new StringContent(JsonSerializer.Serialize(new { file_id = fileId }), Encoding.UTF8, "application/json");
        var json = await Send(req, ct);
        if (json.TryGetProperty("remaining", out var rem) && rem.ValueKind == JsonValueKind.Number) Remaining = rem.GetInt32();
        string link = Str(json, "link");
        if (link.Length == 0) throw new SubtitleException(Str(json, "message") is { Length: > 0 } m ? m : "OpenSubtitles didn't return a download link.");
        try
        {
            var bytes = await Http.GetByteArrayAsync(link, ct);
            // Some networks answer blocked downloads with their own web page (an ISP's court-order
            // notice, a captive portal). That used to be saved as the subtitle.
            if (LooksLikeWebPage(bytes))
                throw new SubtitleException("The download was blocked on your network: a web page came back instead of the subtitle. Try another network or a VPN. (OpenSubtitles may still count it as a download.)");
            return (bytes, Str(json, "file_name"));
        }
        catch (HttpRequestException) { throw new SubtitleException("The subtitle file couldn't be downloaded. Try again."); }
    }

    /// <summary>HTML rather than a subtitle (SAMI subtitles are HTML-like, so they're let through).</summary>
    public static bool LooksLikeWebPage(byte[] data)
    {
        var head = Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, 2048)).TrimStart('﻿', ' ', '\t', '\r', '\n');
        if (!head.StartsWith('<')) return false;
        if (head.Contains("<sami", StringComparison.OrdinalIgnoreCase)) return false;
        return new[] { "<!doctype html", "<html", "<head", "<meta", "<iframe", "<script", "<body" }
            .Any(t => head.Contains(t, StringComparison.OrdinalIgnoreCase));
    }

    public async Task SignInAsync(string user, string password, CancellationToken ct)
    {
        _token = null;
        _host = DefaultHost;
        var req = Request(HttpMethod.Post, "login");
        req.Content = new StringContent(JsonSerializer.Serialize(new { username = user, password }), Encoding.UTF8, "application/json");
        var json = await Send(req, ct);
        _token = Str(json, "token") is { Length: > 0 } t ? t : throw new SubtitleException("OpenSubtitles didn't accept the sign-in.");
        // Accounts may be served from a different host (VIP); use the one the API names.
        if (Str(json, "base_url") is { Length: > 0 } host) _host = host.Replace("https://", "").Replace("http://", "").TrimEnd('/');
        User = user;
        if (json.TryGetProperty("user", out var u) && u.TryGetProperty("allowed_downloads", out var ad) && ad.ValueKind == JsonValueKind.Number)
            Remaining = u.TryGetProperty("remaining_downloads", out var rd) && rd.ValueKind == JsonValueKind.Number ? rd.GetInt32() : ad.GetInt32();
    }

    public void SignOut() { _token = null; _host = DefaultHost; User = ""; Remaining = null; }

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>
    /// The OpenSubtitles file hash: the file size plus the 64-bit sums of the first and last
    /// 64 KiB. Lets the search find subtitles timed for exactly this release.
    /// </summary>
    public static string? MovieHash(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            const int Chunk = 65536;
            long size = fs.Length;
            if (size < Chunk * 2) return null;
            ulong hash = (ulong)size;
            var buf = new byte[Chunk];
            foreach (long offset in new[] { 0L, size - Chunk })
            {
                fs.Position = offset;
                fs.ReadExactly(buf);
                for (int i = 0; i < Chunk; i += 8) hash = unchecked(hash + BitConverter.ToUInt64(buf, i));
            }
            return hash.ToString("x16");
        }
        catch { return null; }
    }

    /// <summary>OpenSubtitles language codes and names, for the language picker.</summary>
    public static readonly (string Code, string Name)[] Languages =
    {
        ("en", "English"), ("es", "Spanish"), ("fr", "French"), ("de", "German"), ("it", "Italian"), ("pt-pt", "Portuguese"),
        ("pt-br", "Portuguese (Brazil)"), ("nl", "Dutch"), ("pl", "Polish"), ("ru", "Russian"), ("uk", "Ukrainian"), ("tr", "Turkish"),
        ("ar", "Arabic"), ("fa", "Persian"), ("he", "Hebrew"), ("hi", "Hindi"), ("bn", "Bengali"), ("ta", "Tamil"), ("te", "Telugu"),
        ("ml", "Malayalam"), ("ur", "Urdu"), ("id", "Indonesian"), ("ms", "Malay"), ("vi", "Vietnamese"), ("th", "Thai"),
        ("zh-cn", "Chinese (simplified)"), ("zh-tw", "Chinese (traditional)"), ("ja", "Japanese"), ("ko", "Korean"),
        ("el", "Greek"), ("cs", "Czech"), ("sk", "Slovak"), ("hu", "Hungarian"), ("ro", "Romanian"), ("bg", "Bulgarian"),
        ("hr", "Croatian"), ("sr", "Serbian"), ("sl", "Slovenian"), ("sv", "Swedish"), ("no", "Norwegian"), ("da", "Danish"),
        ("fi", "Finnish"), ("et", "Estonian"), ("lv", "Latvian"), ("lt", "Lithuanian"),
    };

    public static string LanguageName(string code) =>
        Languages.FirstOrDefault(l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase)).Name ?? code.ToUpperInvariant();

    /// <summary>
    /// A starting language: VLC's own "sub-language" preference if it names one we know
    /// (it takes names or ISO codes, comma separated), otherwise the Windows display language.
    /// </summary>
    public static string DefaultLanguage(string vlcSubLanguage)
    {
        foreach (var raw in vlcSubLanguage.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (FromIso(raw) is { } code) return code;
        return FromIso(CultureInfo.CurrentUICulture.Name) ?? FromIso(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) ?? "en";
    }

    static string? FromIso(string s)
    {
        s = s.ToLowerInvariant();
        if (s is "pt-br" or "zh-tw" or "zh-cn") return s;
        if (s is "zh-hant" or "zh-hk") return "zh-tw";
        if (s.StartsWith("zh")) return "zh-cn";
        if (s.StartsWith("pt")) return "pt-pt";
        if (s is "nb" or "nn") return "no";
        var match = Languages.FirstOrDefault(l => l.Code == s || l.Name.Equals(s, StringComparison.OrdinalIgnoreCase));
        if (match.Code != null) return match.Code;
        // Three-letter codes ("eng", "fre", "ger"): match through .NET's culture table.
        foreach (var c in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
            if (c.ThreeLetterISOLanguageName == s || c.EnglishName.Equals(s, StringComparison.OrdinalIgnoreCase) || s is "fre" && c.Name == "fr" || s is "ger" && c.Name == "de" || s is "dut" && c.Name == "nl")
                return Languages.FirstOrDefault(l => l.Code == c.TwoLetterISOLanguageName).Code;
        return null;
    }
}
