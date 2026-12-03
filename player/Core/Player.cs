using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using LibVLCSharp.Shared;

namespace RedesignPlayer.Core;

public sealed class QueueItem : System.ComponentModel.INotifyPropertyChanged
{
    public required string Mrl { get; init; }
    public required string Name { get; init; }
    public long DurationMs { get; private set; }
    string _duration = "";
    bool _current;
    public string DurationText { get => _duration; private set { _duration = value; Raise(nameof(DurationText)); } }
    public bool IsCurrent { get => _current; set { if (_current != value) { _current = value; Raise(nameof(IsCurrent)); } } }
    public void SetDuration(long ms) { DurationMs = ms; DurationText = ms > 0 ? Fmt.Time(ms, compact: true) : ""; }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    void Raise(string n) => PropertyChanged?.Invoke(this, new(n));
}

public static class Fmt
{
    public static string Time(long ms, bool compact = false)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        if (compact) return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }
}

/// <summary>
/// libvlc + a simple play queue. All libvlc callbacks are marshalled to the UI thread;
/// libvlc must never be called back from its own event threads.
/// </summary>
public sealed class Player : IDisposable
{
    public LibVLC LibVlc { get; }
    public MediaPlayer Mp { get; }
    public ObservableCollection<QueueItem> Queue { get; } = new();
    public int Current { get; private set; } = -1;
    public bool Repeat { get; set; }
    public bool Shuffle { get; set; }
    public event Action? MediaChanged;
    public event Action? StateChanged;
    /// <summary>Raised when a seek is asked for (before libvlc has done it).</summary>
    public event Action? Seeking;
    readonly Dispatcher _ui;
    readonly Random _rng = new();

    // Seeks: every libvlc seek flushes the decoders and reads the file again at the new spot, and
    // a queue of them (holding an arrow key, dragging the seek bar) froze the picture until the
    // last one was done. So seeks go out at most every SeekGapMs, always with the latest target,
    // and until libvlc gets there the target is what the UI shows and what the next jump adds to.
    const int SeekGapMs = 150;
    readonly DispatcherTimer _seekTimer;
    long _seekTarget = -1, _seekSince;
    bool _seekDirty;

    public Player(VlcConfig cfg, Dispatcher ui)
    {
        _ui = ui;
        LibVLCSharp.Shared.Core.Initialize(cfg.InstallDir);
        // --no-ignore-config: load the user's vlcrc so their VLC preferences apply
        // (hardware decoding, audio output, subtitle font/encoding, languages, ...).
        // The title OSD is turned off because the top bar shows the title.
        var args = new List<string> { "--no-ignore-config", "--no-video-title-show", "--no-snapshot-preview" };
        // Extra libvlc options for troubleshooting, e.g. VLC_REDESIGN_ARGS="--verbose=2 --vout=direct3d9".
        var extra = Environment.GetEnvironmentVariable("VLC_REDESIGN_ARGS");
        if (!string.IsNullOrWhiteSpace(extra)) args.AddRange(extra.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        LibVlc = new LibVLC(args.ToArray());
        Mp = new MediaPlayer(LibVlc) { EnableKeyInput = false, EnableMouseInput = false };
        Mp.EndReached += (_, _) => _ui.BeginInvoke(OnEnded);
        // Tags (the title) are read once playback starts; pick them up then.
        Mp.Playing += (_, _) => _ui.BeginInvoke(() => { _title = null; StateChanged?.Invoke(); });
        Mp.Paused += (_, _) => _ui.BeginInvoke(() => StateChanged?.Invoke());
        Mp.Stopped += (_, _) => _ui.BeginInvoke(() => StateChanged?.Invoke());
        Mp.EncounteredError += (_, _) => _ui.BeginInvoke(() => StateChanged?.Invoke());
        _seekTimer = new DispatcherTimer(DispatcherPriority.Normal, ui) { Interval = TimeSpan.FromMilliseconds(SeekGapMs) };
        _seekTimer.Tick += (_, _) =>
        {
            if (_seekDirty && _seekTarget >= 0) { _seekDirty = false; _seekSince = Environment.TickCount64; Mp.Time = _seekTarget; }
            else _seekTimer.Stop();
        };
    }

    public QueueItem? CurrentItem => Current >= 0 && Current < Queue.Count ? Queue[Current] : null;
    public bool HasMedia => CurrentItem != null;

    public void Enqueue(IEnumerable<string> paths, bool playFirst)
    {
        int first = Queue.Count;
        foreach (var p in paths)
        {
            var item = MakeItem(p);
            Queue.Add(item);
            _ = FillDurationAsync(item);
        }
        if (playFirst && Queue.Count > first) PlayAt(first);
    }

    public void ReplaceQueue(IEnumerable<string> paths)
    {
        Mp.Stop();
        Queue.Clear();
        Current = -1;
        Enqueue(paths, playFirst: true);
    }

    // Reads the duration of local files without playing them.
    async Task FillDurationAsync(QueueItem item)
    {
        if (!File.Exists(item.Mrl)) return;
        try
        {
            using var media = new Media(LibVlc, item.Mrl, FromType.FromPath);
            await media.Parse(MediaParseOptions.ParseLocal, timeout: 5000);
            long d = media.Duration;
            await _ui.InvokeAsync(() => item.SetDuration(d));
        }
        catch { /* duration is cosmetic */ }
    }

    static QueueItem MakeItem(string p)
    {
        bool isUrl = Uri.TryCreate(p, UriKind.Absolute, out var u) && !u.IsFile;
        string name = isUrl ? u!.ToString() : Path.GetFileNameWithoutExtension(p);
        return new QueueItem { Mrl = p, Name = name };
    }

    /// <summary>Where the next item played starts, in ms (used once; restarting after an update).</summary>
    public long StartNextAt { get; set; }

    public void PlayAt(int i)
    {
        if (i < 0 || i >= Queue.Count) return;
        if (CurrentItem is { } prev) prev.IsCurrent = false;
        CancelSeek();
        _title = null;
        Current = i;
        var item = Queue[i];
        item.IsCurrent = true;
        bool isUrl = Uri.TryCreate(item.Mrl, UriKind.Absolute, out var u) && !u.IsFile;
        using var media = isUrl ? new Media(LibVlc, u!) : new Media(LibVlc, item.Mrl, FromType.FromPath);
        if (StartNextAt > 0) { media.AddOption(FormattableString.Invariant($":start-time={StartNextAt / 1000.0:0.###}")); StartNextAt = 0; }
        Mp.Play(media);
        MediaChanged?.Invoke();
    }

    public void TogglePlay()
    {
        if (!HasMedia) { if (Queue.Count > 0) PlayAt(0); return; }
        if (Mp.State is VLCState.Ended or VLCState.Stopped or VLCState.Error) PlayAt(Current);
        else Mp.SetPause(Mp.IsPlaying);
    }

    public void Stop() { CancelSeek(); Mp.Stop(); StateChanged?.Invoke(); }

    public void Next()
    {
        if (Queue.Count == 0) return;
        if (Shuffle && Queue.Count > 1) { int n; do n = _rng.Next(Queue.Count); while (n == Current); PlayAt(n); return; }
        if (Current + 1 < Queue.Count) PlayAt(Current + 1);
        else if (Repeat) PlayAt(0);
    }

    public void Prev()
    {
        // Like most players: restart the current item unless we're near its start.
        if (Time > 3000 || Current <= 0) { SeekTo(0, immediate: true); return; }
        PlayAt(Current - 1);
    }

    void OnEnded()
    {
        if (Current + 1 < Queue.Count || Repeat || Shuffle) Next();
        else StateChanged?.Invoke();
    }

    public void RemoveAt(int i)
    {
        if (i < 0 || i >= Queue.Count) return;
        Queue.RemoveAt(i);
        if (i < Current) Current--;
        else if (i == Current) { CancelSeek(); _title = null; Mp.Stop(); Current = Math.Min(Current, Queue.Count - 1); if (Queue.Count == 0) Current = -1; MediaChanged?.Invoke(); }
    }

    public void SortQueue()
    {
        var cur = CurrentItem;
        var sorted = Queue.OrderBy(q => q.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        Queue.Clear();
        foreach (var q in sorted) Queue.Add(q);
        Current = cur == null ? -1 : Queue.IndexOf(cur);
    }

    public void SeekBy(long ms) => SeekTo(Time + ms);

    /// <summary>
    /// Seeks to <paramref name="ms"/>. Rapid calls are coalesced (see SeekGapMs); pass
    /// <paramref name="immediate"/> for a final position, such as releasing the seek bar.
    /// </summary>
    public void SeekTo(long ms, bool immediate = false)
    {
        if (!Mp.IsSeekable) return;
        long len = Mp.Length;
        ms = Math.Clamp(ms, 0, Math.Max(0, len - 500));
        _seekTarget = ms;
        _seekSince = Environment.TickCount64;
        Seeking?.Invoke();
        if (_seekTimer.IsEnabled && !immediate) { _seekDirty = true; return; }
        _seekDirty = false;
        Mp.Time = ms;
        _seekTimer.Stop(); _seekTimer.Start();
    }

    void CancelSeek() { _seekTimer.Stop(); _seekDirty = false; _seekTarget = -1; }

    /// <summary>
    /// Playback time for the UI: the pending seek target until libvlc has caught up with it
    /// (libvlc keeps reporting the old time while it seeks, which made the bar jump back).
    /// </summary>
    public long Time
    {
        get
        {
            long t = Mp.Time;
            if (_seekTarget < 0) return t;
            bool arrived = !_seekDirty && Math.Abs(t - _seekTarget) < 1500;
            if (!arrived && Environment.TickCount64 - _seekSince < 2500) return _seekTarget;
            _seekTarget = -1;
            return t;
        }
    }

    string? _title;

    /// <summary>The title shown in the bars. Cached: reading it from libvlc on every UI tick
    /// created a new Media wrapper each time.</summary>
    public string Title => _title ??= ReadTitle();

    /// <summary>Forget the cached title (call when the media's tags may have changed).</summary>
    public void RefreshTitle() => _title = null;

    string ReadTitle()
    {
        using var m = Mp.Media; // disposing releases the reference libvlc handed out
        var t = m?.Meta(MetadataType.Title);
        var item = CurrentItem;
        // libvlc reports the file name as the title when there's no tag; prefer our cleaner name.
        if (string.IsNullOrWhiteSpace(t) || item == null || t.Contains(Path.GetExtension(item.Mrl), StringComparison.OrdinalIgnoreCase))
            return item?.Name ?? "";
        return t;
    }

    public void Dispose()
    {
        CancelSeek();
        Mp.Stop();
        Mp.Dispose();
        LibVlc.Dispose();
    }
}
