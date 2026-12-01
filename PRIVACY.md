# Privacy policy: VLC Redesign

_Last updated: 1 December 2026_

VLC Redesign does not collect, store or send any personal data. It has no accounts, analytics, telemetry, ads or crash reporting that leaves your PC.

**What stays on your PC**
- Window position, volume and the waveform setting are saved in `%APPDATA%\VLC-Redesign\player.json`.
- Errors are written to `%TEMP%\vlc-redesign-player.log`.
- Your VLC settings (`vlcrc`) are read, never written.
- Seek-bar preview frames and waveforms are kept in memory only. To draw a waveform, the audio is first decoded into a temporary file in `%TEMP%`, which is deleted right away.

**When it uses the network**
- When you open a network stream (a URL) yourself.
- When your own VLC settings allow VLC to look up metadata or cover art online. VLC Redesign uses your installed VLC engine and its settings; this is VLC's behaviour and is off by default in VLC.
- When you search for subtitles online (*Subtitles → Search online*). The search text (filled in from the file name), the language you picked and a fingerprint of the file (the OpenSubtitles hash: its size and a checksum of its first and last 64 KB, not its contents) are sent to [OpenSubtitles.com](https://www.opensubtitles.com/en/privacy). Nothing is sent until you open the panel. The subtitle you pick is saved next to the video (or in `%LOCALAPPDATA%\VLC-Redesign\Subtitles` if that folder is read-only).
- If you sign in to OpenSubtitles, your username and password go to OpenSubtitles only. They are kept in `player.json` so the app can sign in again by itself, with the password encrypted for your Windows account (DPAPI).

Nothing is sent anywhere else.

Questions: open an issue at https://github.com/Sayandeep1013/vlc-redesign/issues.
