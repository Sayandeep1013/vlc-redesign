using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using RedesignPlayer.Core;

namespace RedesignPlayer;

// "A new version is available": checks GitHub's latest release at most once a day (after the
// player has settled in) and shows a small notice under the top bar, which fades with the bars.
// Store installs are updated by the Store and never check.
public partial class MainWindow
{
    static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(20);
    readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    UpdateInfo? _update;
    bool _updateChecking, _updateDismissed;

    // Test runs (VLC_REDESIGN_SETTINGS) don't go online by themselves.
    bool AutoUpdateAllowed => !ShellIntegration.IsPackaged && _settings.CheckForUpdates
        && Environment.GetEnvironmentVariable("VLC_REDESIGN_SETTINGS") is not { Length: > 0 };

    void InitUpdates()
    {
        // A newer version found earlier: say so straight away, no need to ask GitHub again.
        if (!ShellIntegration.IsPackaged && Version.TryParse(_settings.LatestVersion, out var known) && UpdateCheck.IsNewer(known))
            ShowUpdate(new UpdateInfo(known, _settings.LatestVersionUrl is { Length: > 0 } u ? u : UpdateCheck.ReleasesPage), manual: false);
        // First look 20 s after start (not while the film is opening), then every few hours
        // whether a day has passed, for players left open.
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(3);
            if (AutoUpdateAllowed && DateTime.UtcNow - _settings.LastUpdateCheck > UpdateInterval) _ = CheckForUpdatesAsync(manual: false);
        };
        _updateTimer.Start();
    }

    async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateChecking) return;
        _updateChecking = true;
        if (manual) ShowOsd("Checking for updates…");
        try
        {
            var latest = await UpdateCheck.LatestAsync(CancellationToken.None);
            if (latest == null)
            {
                if (manual) ShowOsd("Couldn't check for updates. Check your internet connection and try again.");
                return;
            }
            _settings.LastUpdateCheck = DateTime.UtcNow;
            _settings.LatestVersion = latest.Version.ToString(3);
            _settings.LatestVersionUrl = latest.Url;
            _settings.Save();
            if (UpdateCheck.IsNewer(latest.Version)) ShowUpdate(latest, manual);
            else
            {
                HideUpdate();
                if (manual) ShowOsd($"VLC Redesign is up to date ({UpdateCheck.Current.ToString(3)})");
            }
        }
        catch (Exception ex) { App.LogError(ex); }
        finally { _updateChecking = false; }
    }

    void ShowUpdate(UpdateInfo info, bool manual)
    {
        string v = info.Version.ToString(3);
        // Skipped and dismissed versions stay quiet unless the user asked.
        if (!manual && (v == _settings.SkippedVersion || _updateDismissed && _update?.Version == info.Version)) return;
        _update = info;
        _updateDismissed = false;
        UpdateText.Text = $"VLC Redesign {v} is available";
        UpdateBanner.ToolTip = $"You have {UpdateCheck.Current.ToString(3)}. Download opens the release page.";
        UpdateBanner.Visibility = Visibility.Visible;
        if (manual) ShowChrome();
    }

    void HideUpdate() { UpdateBanner.Visibility = Visibility.Collapsed; }

    void UpdateDownload_Click(object sender, RoutedEventArgs e)
    {
        string url = _update?.Url ?? UpdateCheck.ReleasesPage;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { App.LogError(ex); ShowOsd("Couldn't open the browser"); }
        _updateDismissed = true;
        HideUpdate();
    }

    void UpdateSkip_Click(object sender, RoutedEventArgs e)
    {
        if (_update != null) _settings.SkippedVersion = _update.Version.ToString(3);
        _settings.Save();
        HideUpdate();
        ShowOsd("You won't be told about this version again");
    }

    // Not now: hidden until the app is opened again.
    void UpdateLater_Click(object sender, RoutedEventArgs e) { _updateDismissed = true; HideUpdate(); }

    void ToggleAutoUpdate()
    {
        _settings.CheckForUpdates = !_settings.CheckForUpdates;
        _settings.Save();
        ShowOsd(_settings.CheckForUpdates ? "Will check for updates once a day" : "Won't check for updates by itself");
    }
}
