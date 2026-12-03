using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RedesignPlayer.Core;
using RedesignPlayer.UI;

namespace RedesignPlayer;

// Subtitles → Search online: finds subtitles for what's playing on OpenSubtitles.com, downloads
// the one you pick next to the video (so VLC finds it by itself next time) and turns it on.
public partial class MainWindow
{
    readonly OpenSubtitles _subs = new();
    CancellationTokenSource? _subCts;
    string _subAutoQuery = "";      // the query filled in from the file name
    string? _subHashFor, _subHash;  // file hash, computed once per file
    bool _subSignInOpen;
    string? _subMatchName;          // the playing file's name, while the search is about it
    bool _subTriedAutoSignIn;

    string SubLanguage => _settings.SubLanguage is { Length: > 0 } l ? l : OpenSubtitles.DefaultLanguage(_cfg.Get("sub-language"));

    void SubSearchOpen_Click(object sender, RoutedEventArgs e) => OpenSubSearch();

    void OpenSubSearch(string? query = null)
    {
        OpenSide(SubSearchPane);
        UpdateSubLangButton();
        BuildSubAccount();
        _ = AutoSignInAsync();
        if (!_subs.HasKey)
        {
            SubResults.Children.Clear();
            SubStatus.Text = "Subtitle search isn't set up in this build: it needs an OpenSubtitles API key (see the README).";
            return;
        }
        string auto = AutoSubQuery();
        bool newFile = auto != _subAutoQuery;
        if (query != null || newFile || SubQuery.Text.Length == 0)
        {
            _subAutoQuery = auto;
            SubQuery.Text = query ?? auto;
            SubQuery.CaretIndex = SubQuery.Text.Length;
            if (SubQuery.Text.Length > 0) _ = RunSubSearchAsync();
            else { SubResults.Children.Clear(); SubStatus.Text = "Type a title to search for."; }
        }
        SubQuery.Focus();
    }

    // "Severance.S01E04.1080p.WEB.mkv" → "Severance S01E04"; a URL uses the stream's title.
    string AutoSubQuery()
    {
        if (_player.CurrentItem is not { } item) return "";
        string name = File.Exists(item.Mrl) ? Path.GetFileNameWithoutExtension(item.Mrl) : _player.Title;
        return SubtitleQuery.Parse(name).Display();
    }

    void SubQuery_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { _ = RunSubSearchAsync(); e.Handled = true; }
        else if (e.Key == Key.Escape) { CloseSide(); e.Handled = true; }
    }

    void SubSearchGo_Click(object sender, RoutedEventArgs e) => _ = RunSubSearchAsync();

    async Task RunSubSearchAsync()
    {
        string text = SubQuery.Text.Trim();
        if (text.Length == 0) { SubStatus.Text = "Type a title to search for."; return; }
        _subCts?.Cancel();
        var cts = _subCts = new CancellationTokenSource();
        SubResults.Children.Clear();
        SubStatus.Text = "Searching…";
        var q = SubtitleQuery.Parse(text);
        // The file hash finds subtitles timed for this exact release. Only sent while the search
        // is still about the playing file, not when the user is searching for something else.
        string? hash = null;
        _subMatchName = null;
        if (text == _subAutoQuery && _player.CurrentItem is { } item && File.Exists(item.Mrl))
        {
            _subMatchName = Path.GetFileNameWithoutExtension(item.Mrl);
            if (_subHashFor != item.Mrl) { _subHash = await Task.Run(() => OpenSubtitles.MovieHash(item.Mrl)); _subHashFor = item.Mrl; }
            hash = _subHash;
        }
        try
        {
            var results = await _subs.SearchAsync(q, hash, SubLanguage == "all" ? "" : SubLanguage, cts.Token);
            if (cts.IsCancellationRequested) return;
            ShowSubResults(results);
        }
        catch (OperationCanceledException) { }
        catch (SubtitleException ex) { if (!cts.IsCancellationRequested) SubStatus.Text = ex.Message; }
        catch (Exception ex) { App.LogError(ex); if (!cts.IsCancellationRequested) SubStatus.Text = "Something went wrong while searching. Try again."; }
    }

    void ShowSubResults(List<SubtitleResult> results)
    {
        SubResults.Children.Clear();
        // Timing follows the release: exact file matches first, then the same release (group,
        // source, cut) as the playing file, and only then popularity.
        var rows = results
            .Select(r => (R: r, M: _subMatchName is { } name ? ReleaseMatch.Compare(name, r.Release) : ReleaseMatch.None))
            .OrderByDescending(x => x.R.HashMatch)
            .ThenBy(x => x.M.DifferentCut)
            .ThenByDescending(x => x.M.Score)
            .ThenBy(x => x.R.MachineTranslated)
            .ThenByDescending(x => x.R.Downloads)
            .ToList();
        int exact = rows.Count(x => x.R.HashMatch), same = rows.Count(x => !x.R.HashMatch && x.M.SameRelease);
        string good = string.Join(", ", new[] { exact > 0 ? $"{exact} made for this exact file" : null, same > 0 ? $"{same} for the same release" : null }.Where(x => x != null));
        SubStatus.Text = rows.Count == 0
            ? $"Nothing found in {LanguageLabel()}. Try a shorter title" + (SubLanguage == "all" ? "." : ", or all languages.")
            : $"{rows.Count} subtitle{(rows.Count == 1 ? "" : "s")}" + (good.Length > 0 ? $" · {good}" : "") + ". Best timed first; pick one to load it.";
        foreach (var (r, m) in rows.Take(60)) SubResults.Children.Add(SubRow(r, m));
        SubScroll.ScrollToTop();
    }

    Button SubRow(SubtitleResult r, ReleaseMatch match = default)
    {
        var meta = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        if (r.HashMatch) meta.Children.Add(Pill("Matches your file", accent: true));
        else if (match.SameRelease) meta.Children.Add(Pill("Same release", accent: true));
        if (match.DifferentCut) meta.Children.Add(Pill("Different cut"));
        if (r.HearingImpaired) meta.Children.Add(Pill("SDH"));
        if (r.MachineTranslated) meta.Children.Add(Pill("Machine-translated"));
        var parts = new List<string>();
        if (SubLanguage == "all" || !r.Language.Equals(SubLanguage, StringComparison.OrdinalIgnoreCase)) parts.Add(OpenSubtitles.LanguageName(r.Language));
        parts.Add($"{r.Downloads:N0} downloads");
        if (r.Rating > 0) parts.Add($"★ {r.Rating:0.0}");
        if (r.Trusted) parts.Add("trusted uploader");
        meta.Children.Add(new TextBlock { Text = string.Join(" · ", parts), FontSize = 11.5, Foreground = (Brush)FindResource("TextFaint"), VerticalAlignment = VerticalAlignment.Center });

        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = r.Release, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = r.Release + (r.Title.Length > 0 ? $"\n{r.Title}" : "") });
        body.Children.Add(meta);
        var row = new Button { Style = (Style)FindResource("ResultRow"), Content = body, Tag = r };
        row.Click += (_, _) => _ = PickSubtitleAsync(r, row);
        return row;
    }

    Border Pill(string text, bool accent = false) => new()
    {
        Background = accent ? new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0x88, 0x00)) : new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2A)),
        CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 10.5, Foreground = accent ? (Brush)FindResource("AccentHi") : (Brush)FindResource("TextDim") },
    };

    async Task PickSubtitleAsync(SubtitleResult r, Button row)
    {
        if (!_player.HasMedia) { SubStatus.Text = "Play something first, then pick a subtitle for it."; return; }
        foreach (var b in SubResults.Children.OfType<Button>()) b.IsEnabled = false;
        SubStatus.Text = "Downloading…";
        try
        {
            var (data, apiName) = await _subs.DownloadAsync(r.FileId, CancellationToken.None);
            string path = SaveSubtitle(data, apiName.Length > 0 ? apiName : r.FileName, r.Language);
            AddSubtitle(path);
            string left = _subs.Remaining is { } n ? $" {n} download{(n == 1 ? "" : "s")} left today." : "";
            SubStatus.Text = $"Loaded. Saved as {Path.GetFileName(path)}, so it loads by itself next time.{left} Out of sync? Player settings → Subtitles can fix the timing.";
            BuildSubAccount();
        }
        catch (SubtitleException ex) { SubStatus.Text = ex.Message; }
        catch (Exception ex) { App.LogError(ex); SubStatus.Text = "The subtitle couldn't be loaded. Try another one."; }
        finally { foreach (var b in SubResults.Children.OfType<Button>()) b.IsEnabled = true; }
    }

    /// <summary>
    /// Saves next to the video as "Movie.en.srt", which VLC (and this player) load
    /// automatically. Read-only folders and streams use %LOCALAPPDATA%\VLC-Redesign\Subtitles.
    /// </summary>
    string SaveSubtitle(byte[] data, string apiName, string lang)
    {
        string ext = Path.GetExtension(apiName) is { Length: > 1 and < 6 } x ? x.ToLowerInvariant() : ".srt";
        var item = _player.CurrentItem!;
        bool local = File.Exists(item.Mrl);
        string baseName = local ? Path.GetFileNameWithoutExtension(item.Mrl) : SafeFileName(_player.Title);
        string fallbackDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VLC-Redesign", "Subtitles");
        foreach (var dir in local ? new[] { Path.GetDirectoryName(item.Mrl)!, fallbackDir } : new[] { fallbackDir })
        {
            try
            {
                Directory.CreateDirectory(dir);
                for (int n = 1; n < 100; n++)
                {
                    string path = Path.Combine(dir, $"{baseName}.{lang}{(n > 1 ? $".{n}" : "")}{ext}");
                    if (File.Exists(path))
                    {
                        if (File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) return path; // same subtitle again
                        continue; // never overwrite a different one
                    }
                    File.WriteAllBytes(path, data);
                    return path;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }
        }
        throw new SubtitleException("The subtitle couldn't be saved anywhere.");
    }

    static string SafeFileName(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        s = s.Trim();
        return s.Length == 0 ? "subtitle" : s.Length > 80 ? s[..80] : s;
    }

    // ------------------------------------------------------------------ language

    string LanguageLabel() => SubLanguage == "all" ? "any language" : OpenSubtitles.LanguageName(SubLanguage);

    void UpdateSubLangButton() => SubLangButton.Content = SubLanguage == "all" ? "All languages ▾" : $"{OpenSubtitles.LanguageName(SubLanguage)} ▾";

    void SubLang_Click(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu();
        void Pick(string code)
        {
            _settings.SubLanguage = code;
            UpdateSubLangButton();
            if (SubQuery.Text.Trim().Length > 0) _ = RunSubSearchAsync();
        }
        m.Items.Add(Item("All languages", () => Pick("all"), isChecked: SubLanguage == "all"));
        m.Items.Add(new Separator());
        foreach (var (code, name) in OpenSubtitles.Languages.OrderBy(l => l.Name))
            m.Items.Add(Item(name, () => Pick(code), isChecked: SubLanguage == code));
        m.MaxHeight = 420;
        // Start the long list at the current language.
        m.Opened += (_, _) => m.Dispatcher.BeginInvoke(() => m.Items.OfType<MenuItem>().FirstOrDefault(i => i.IsChecked)?.BringIntoView(),
            System.Windows.Threading.DispatcherPriority.Loaded);
        ShowMenu(m, SubLangButton);
    }

    // ------------------------------------------------------------------ account

    async Task AutoSignInAsync()
    {
        if (_subTriedAutoSignIn || _subs.SignedIn || !_subs.HasKey || _settings.OpenSubtitlesUser.Length == 0) return;
        _subTriedAutoSignIn = true;
        string? pw = Unprotect(_settings.OpenSubtitlesPassword);
        if (pw == null) return;
        try { await _subs.SignInAsync(_settings.OpenSubtitlesUser, pw, CancellationToken.None); }
        catch (Exception ex) { App.LogError(ex); }
        BuildSubAccount();
    }

    void BuildSubAccount()
    {
        SubAccount.Children.Clear();
        SubAccount.Visibility = _subs.HasKey ? Visibility.Visible : Visibility.Collapsed;
        if (!_subs.HasKey) return;
        var faint = (Brush)FindResource("TextFaint");
        if (_subs.SignedIn)
        {
            var row = new DockPanel();
            var signOut = new Button { Content = "Sign out", Style = (Style)FindResource("TextButton"), VerticalAlignment = VerticalAlignment.Center };
            signOut.Click += (_, _) =>
            {
                _subs.SignOut();
                _settings.OpenSubtitlesUser = ""; _settings.OpenSubtitlesPassword = "";
                BuildSubAccount();
            };
            DockPanel.SetDock(signOut, System.Windows.Controls.Dock.Right);
            row.Children.Add(signOut);
            string left = _subs.Remaining is { } n ? $" · {n} download{(n == 1 ? "" : "s")} left today" : "";
            row.Children.Add(new TextBlock { Text = $"Signed in as {_subs.User}{left}", FontSize = 11.5, Foreground = faint, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            SubAccount.Children.Add(row);
            return;
        }
        if (!_subSignInOpen)
        {
            var row = new DockPanel();
            var open = new Button { Content = "Sign in", Style = (Style)FindResource("TextButton"), VerticalAlignment = VerticalAlignment.Center };
            open.Click += (_, _) => { _subSignInOpen = true; BuildSubAccount(); };
            DockPanel.SetDock(open, System.Windows.Controls.Dock.Right);
            row.Children.Add(open);
            row.Children.Add(new TextBlock
            {
                Text = (_subs.Remaining is { } n ? $"{n} download{(n == 1 ? "" : "s")} left today without an account." : "Downloads are limited each day without an account.") + " A free OpenSubtitles account gives you more.",
                FontSize = 11.5, Foreground = faint, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            });
            SubAccount.Children.Add(row);
            return;
        }

        var user = new TextBox { Style = (Style)FindResource("DarkText"), Text = _settings.OpenSubtitlesUser, ToolTip = "OpenSubtitles username" };
        var pass = new PasswordBox { Style = (Style)FindResource("DarkPassword"), Margin = new Thickness(0, 6, 0, 0), ToolTip = "Password" };
        var error = new TextBlock { FontSize = 11.5, Foreground = (Brush)FindResource("AccentHi"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 0, 0), Visibility = Visibility.Collapsed };
        var go = new Button { Content = "Sign in", Style = (Style)FindResource("FlatButton"), Background = (Brush)FindResource("Accent"), Foreground = new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x11)) };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("FlatButton"), Margin = new Thickness(0, 0, 8, 0) };
        var create = new Button { Content = "Create a free account", Style = (Style)FindResource("TextButton"), VerticalAlignment = VerticalAlignment.Center };
        async void SignIn()
        {
            if (user.Text.Trim().Length == 0 || pass.Password.Length == 0) { error.Text = "Enter your username and password."; error.Visibility = Visibility.Visible; return; }
            go.IsEnabled = false; error.Visibility = Visibility.Collapsed;
            try
            {
                await _subs.SignInAsync(user.Text.Trim(), pass.Password, CancellationToken.None);
                _settings.OpenSubtitlesUser = user.Text.Trim();
                _settings.OpenSubtitlesPassword = Protect(pass.Password);
                _settings.Save();
                _subSignInOpen = false;
                BuildSubAccount();
            }
            catch (SubtitleException ex) { error.Text = ex.Message; error.Visibility = Visibility.Visible; go.IsEnabled = true; }
            catch (Exception ex) { App.LogError(ex); error.Text = "Couldn't sign in. Try again."; error.Visibility = Visibility.Visible; go.IsEnabled = true; }
        }
        go.Click += (_, _) => SignIn();
        pass.KeyDown += (_, e) => { if (e.Key == Key.Enter) { SignIn(); e.Handled = true; } };
        cancel.Click += (_, _) => { _subSignInOpen = false; BuildSubAccount(); };
        create.Click += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://www.opensubtitles.com/en/users/sign_up") { UseShellExecute = true });
        var buttons = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(cancel); right.Children.Add(go);
        DockPanel.SetDock(right, System.Windows.Controls.Dock.Right);
        buttons.Children.Add(right);
        buttons.Children.Add(create);
        SubAccount.Children.Add(new TextBlock { Text = "Sign in to OpenSubtitles", FontSize = 12.5, Foreground = (Brush)FindResource("IconHi"), Margin = new Thickness(2, 0, 0, 8) });
        TextBlock Label(string t) => new() { Text = t, FontSize = 11.5, Foreground = faint, Margin = new Thickness(2, 0, 0, 3) };
        SubAccount.Children.Add(Label("Username"));
        SubAccount.Children.Add(user);
        var passLabel = Label("Password"); passLabel.Margin = new Thickness(2, 8, 0, 3);
        SubAccount.Children.Add(passLabel);
        pass.Margin = new Thickness(0);
        SubAccount.Children.Add(pass);
        SubAccount.Children.Add(error);
        SubAccount.Children.Add(buttons);
        user.Focus();
    }

    // The password is kept so the app can sign in again by itself; it's encrypted with this
    // Windows account's key (DPAPI), so the settings file alone doesn't reveal it.
    static string Protect(string s) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser));

    static string? Unprotect(string s)
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), null, DataProtectionScope.CurrentUser)); }
        catch { return null; }
    }

    /// <summary>Debug bridge: fake results, to check the panel without the network.</summary>
    void SubDemo()
    {
        OpenSide(SubSearchPane);
        UpdateSubLangButton();
        BuildSubAccount();
        SubQuery.Text = AutoSubQuery() is { Length: > 0 } q ? q : "Night Drive S01E04";
        ShowSubResults(new List<SubtitleResult>
        {
            new(1, "Night.Drive.S01E04.1080p.WEB.H264-GROUP", "a.srt", "en", 48211, 8.4, false, false, true, true, "Night Drive"),
            new(2, "Night.Drive.S01E04.720p.HDTV.x264-OTHER", "b.srt", "en", 21870, 7.9, true, false, false, false, "Night Drive"),
            new(3, "Night Drive - 1x04 - The Long Way Home (WEB-DL)", "c.srt", "en", 9304, 0, false, false, false, false, "Night Drive"),
            new(4, "Night.Drive.S01E04.WEBRip.AI", "d.srt", "en", 512, 0, false, true, false, false, "Night Drive"),
        });
    }
}
