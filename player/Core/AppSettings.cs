using System.IO;
using System.Text.Json;

namespace RedesignPlayer.Core;

/// <summary>The player's own state (window placement, volume). Never touches vlcrc.</summary>
public sealed class AppSettings
{
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public double Width { get; set; } = 1120;
    public double Height { get; set; } = 680;
    public bool Maximized { get; set; }
    public int Volume { get; set; } = 100;
    public bool Muted { get; set; }
    public string LastFolder { get; set; } = "";
    public bool Waveform { get; set; } = true;
    public bool AlwaysOnTop { get; set; }
    public EffectsState Effects { get; set; } = new();
    /// <summary>Keep a Start menu shortcut (off once the user removes it from the ⋯ menu).</summary>
    public bool StartMenu { get; set; } = true;
    // Online subtitle search (OpenSubtitles.com).
    public string SubLanguage { get; set; } = "";
    public string OpenSubtitlesUser { get; set; } = "";
    /// <summary>The account password, encrypted for this Windows user (DPAPI), base64.</summary>
    public string OpenSubtitlesPassword { get; set; } = "";
    // Update check (GitHub releases), at most once a day.
    public bool CheckForUpdates { get; set; } = true;
    public DateTime LastUpdateCheck { get; set; }
    /// <summary>Newest version seen on GitHub, so the notice shows again without going online.</summary>
    public string LatestVersion { get; set; } = "";
    public string LatestVersionUrl { get; set; } = "";
    /// <summary>A version the user chose to skip ("Skip this version").</summary>
    public string SkippedVersion { get; set; } = "";

    // VLC_REDESIGN_SETTINGS points test runs at a scratch file so they never touch real settings.
    static string FilePath => Environment.GetEnvironmentVariable("VLC_REDESIGN_SETTINGS") is { Length: > 0 } custom ? custom : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VLC-Redesign", "player.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* settings are best-effort */ }
    }
}
