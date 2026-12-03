using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using RedesignPlayer.Core;

namespace RedesignPlayer;

// Updates: checks GitHub's latest release at most once a day (after the player has settled in)
// and shows a notice under the top bar, which fades with the bars. "Update" downloads the new
// exe, checks it and puts it in place without leaving the app; "Restart now" reopens what was
// playing at the same spot. Store installs are updated by the Store and never check.
public partial class MainWindow
{
    enum UpdateState { Available, Downloading, Ready }

    static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(20);
    readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    UpdateInfo? _update;
    UpdateState _updateState;
    CancellationTokenSource? _updateCts;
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
            if (AutoUpdateAllowed && _updateState == UpdateState.Available && DateTime.UtcNow - _settings.LastUpdateCheck > UpdateInterval)
                _ = CheckForUpdatesAsync(manual: false);
        };
        _updateTimer.Start();
    }

    async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateState != UpdateState.Available)
        {
            // Already downloading or installed: the notice says so.
            if (manual) { UpdateBanner.Visibility = Visibility.Visible; ShowChrome(); }
            return;
        }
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
        if (_updateState != UpdateState.Available) return;
        string v = info.Version.ToString(3);
        // Skipped and dismissed versions stay quiet unless the user asked.
        if (!manual && (v == _settings.SkippedVersion || _updateDismissed && _update?.Version == info.Version)) return;
        _update = info;
        _updateDismissed = false;
        SetUpdateUi(UpdateState.Available);
        UpdateBanner.Visibility = Visibility.Visible;
        if (manual) ShowChrome();
    }

    void SetUpdateUi(UpdateState state, double progress = 0)
    {
        _updateState = state;
        string v = _update?.Version.ToString(3) ?? "";
        UpdateProgress.Visibility = state == UpdateState.Downloading ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgressScale.ScaleX = progress;
        UpdateSkip.Visibility = state == UpdateState.Available ? Visibility.Visible : Visibility.Collapsed;
        UpdateClose.Visibility = state == UpdateState.Downloading ? Visibility.Collapsed : Visibility.Visible;
        switch (state)
        {
            case UpdateState.Downloading:
                UpdateText.Text = $"Downloading {v}… {progress:0%}";
                UpdateMain.Content = "Cancel";
                UpdateBanner.ToolTip = null;
                break;
            case UpdateState.Ready:
                UpdateText.Text = $"VLC Redesign {v} is installed";
                UpdateMain.Content = "Restart now";
                UpdateBanner.ToolTip = "Restart to use it: what's playing reopens where you are. Or keep watching; the new version starts next time.";
                UpdateClose.ToolTip = "Later";
                break;
            default:
                UpdateText.Text = $"VLC Redesign {v} is available";
                UpdateMain.Content = "Update";
                UpdateBanner.ToolTip = $"You have {UpdateCheck.Current.ToString(3)}. Update downloads it and installs it here.";
                UpdateClose.ToolTip = "Not now";
                break;
        }
    }

    void HideUpdate() { UpdateBanner.Visibility = Visibility.Collapsed; }

    void UpdateMain_Click(object sender, RoutedEventArgs e)
    {
        switch (_updateState)
        {
            case UpdateState.Available: UpdateInstall_Click(sender, e); break;
            case UpdateState.Downloading: _updateCts?.Cancel(); break;
            case UpdateState.Ready: UpdateRestart_Click(sender, e); break;
        }
    }

    async void UpdateInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_updateState != UpdateState.Available || _update == null) return;
        _updateCts = new CancellationTokenSource();
        var ct = _updateCts.Token;
        SetUpdateUi(UpdateState.Downloading);
        try
        {
            // Fresh details (the download link): the notice may come from the saved state, or be days old.
            var latest = await UpdateCheck.LatestAsync(ct)
                ?? throw new UpdateException("Couldn't reach GitHub. Check your internet connection and try again.");
            if (!UpdateCheck.IsNewer(latest.Version))
            {
                HideUpdate();
                SetUpdateUi(UpdateState.Available);
                ShowOsd($"VLC Redesign is up to date ({UpdateCheck.Current.ToString(3)})");
                return;
            }
            _update = latest;
            var progress = new Progress<double>(p => { if (_updateState == UpdateState.Downloading) SetUpdateUi(UpdateState.Downloading, p); });
            await UpdateCheck.InstallAsync(latest, progress, ct);
            SetUpdateUi(UpdateState.Ready);
            UpdateBanner.Visibility = Visibility.Visible;
            ShowChrome();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            SetUpdateUi(UpdateState.Available);
            ShowOsd("Update cancelled");
        }
        catch (UpdateException ex)
        {
            SetUpdateUi(UpdateState.Available);
            ShowOsd(ex.Message);
            if (ex.FolderLocked) OpenReleasePage();
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            SetUpdateUi(UpdateState.Available);
            ShowOsd("The update failed: " + ex.Message);
        }
        finally { _updateCts?.Dispose(); _updateCts = null; }
    }

    // Starts the new version on what's playing, at the same spot, and closes this one.
    void UpdateRestart_Click(object sender, RoutedEventArgs e)
    {
        if (_updateState != UpdateState.Ready) return;
        var args = new List<string>();
        if (_player.CurrentItem is { } item)
        {
            args.Add(item.Mrl);
            if (_player.Mp.Length > 0 && _player.Time > 0) args.Add($"--start-ms={Math.Max(0, _player.Time - 2000)}"); // a little before, to pick up the thread
        }
        try
        {
            SaveSettings(); // the new copy reads them as it starts
            UpdateCheck.Relaunch(args);
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            ShowOsd("Couldn't restart. Close VLC Redesign and open it again to use the new version.");
            return;
        }
        Close();
    }

    void OpenReleasePage()
    {
        try { Process.Start(new ProcessStartInfo(_update?.Url ?? UpdateCheck.ReleasesPage) { UseShellExecute = true }); }
        catch (Exception ex) { App.LogError(ex); }
    }

    void UpdateSkip_Click(object sender, RoutedEventArgs e)
    {
        if (_update != null) _settings.SkippedVersion = _update.Version.ToString(3);
        _settings.Save();
        HideUpdate();
        ShowOsd("You won't be told about this version again");
    }

    // Not now / Later: hidden until the app is opened again.
    void UpdateLater_Click(object sender, RoutedEventArgs e) { _updateDismissed = true; HideUpdate(); }

    void ToggleAutoUpdate()
    {
        _settings.CheckForUpdates = !_settings.CheckForUpdates;
        _settings.Save();
        ShowOsd(_settings.CheckForUpdates ? "Will check for updates once a day" : "Won't check for updates by itself");
    }
}
