# Changelog

All notable changes to VLC Redesign. Downloads are on the [releases page](https://github.com/Sayandeep1013/vlc-redesign/releases).

## [1.3.2] - 2026-12-03

Updates itself from inside the app.

### Added
- **Updates inside the app.** Once a day VLC Redesign asks GitHub whether a newer version is out. If so, a notice under the top bar says which. *Update* downloads it (with progress, and a Cancel button), checks it against the release's SHA-256 checksums and puts it in place of the old exe, keeping the same name and folder so the Start menu and *Open with* keep working. *Restart now* reopens what you were watching at the same spot; or keep watching and the new version starts next time. *Skip this version* and the close button quiet the notice. `⋯` → *Check for Updates…* checks right away; `⋯` → *Check for updates automatically* turns the daily check off. If the app's folder can't be written to, *Update* opens the release page instead. Only the version number and the download come from GitHub; see [PRIVACY.md](PRIVACY.md). The Store version is updated by the Store and doesn't check.
- *About* shows the app's version.

[1.3.2]: https://github.com/Sayandeep1013/vlc-redesign/releases/tag/v1.3.2

## [1.3.1] - 2026-12-03

Smoother playback while you change things.

### Fixed
- **Changing the subtitle or audio delay froze the film.** VLC re-times the stream whenever a delay changes, and the slider, the sync panel and the delay keys sent it a change for every step. The new value now shows at once and goes to VLC once you stop changing it.
- **Seeking queued up.** Holding an arrow key or dragging the seek bar sent VLC a seek for every key repeat or mouse move, and each one made it read the file again, so the picture froze until the last one was done. Seeks are now combined (a few a second, always to the latest spot). Holding ← now keeps going back instead of restarting from the same place, and the seek bar no longer jumps back for a moment after a seek.
- **Seek previews were heavy.** The hidden frame grabber decoded exact frames on every core and stayed loaded for the whole film. It now uses keyframes and two threads, waits while the film starts or seeks, and unloads when idle.
- **Long menus couldn't scroll.** The subtitle language list (and any long menu) ran off the bottom; menus scroll now, and the language list opens at the current language.
- **The mouse wheel changed the volume over panels.** Scrolling over the side panel or a dialog no longer changes the volume.
- **Mute didn't last.** The next file in the queue played unmuted. Mute now stays on (and is remembered), and changing the volume unmutes, like VLC.
- The speed slider sends VLC fewer rate changes while you drag.
- **Blocked subtitle downloads were saved as subtitles.** When a network answers a blocked download with its own web page (some ISPs show a court-order notice), that page was saved next to the video as an `.srt`. Now it's refused with a message instead.

### Added
- **Subtitle results ranked by timing.** After subtitles made for your exact file come subtitles for the same release (group, source such as BluRay or WEB, and cut), marked *Same release*; ones for another cut (extended, director's) are marked *Different cut* and listed last.
- **Fix subtitle timing by ear.** The Subtitles tab has *I heard a line* / *Its subtitle showed*: click each at the moment it happens and the delay is set for you. VLC's sync keys (`subsync-markaudio`, `subsync-marksub`, `subsync-apply`, `subsync-reset`) work too. There are also −1 s, −0.1 s, +0.1 s and +1 s buttons.

[1.3.1]: https://github.com/Sayandeep1013/vlc-redesign/releases/tag/v1.3.1

## [1.3.0] - 2026-12-02

Subtitles from the internet, and a place in the Start menu.

### Added
- **Search subtitles online.** *Subtitles → Search online…* (also in the `⋯` menu and the Subtitles tab) finds subtitles for what's playing on OpenSubtitles.com. The search is filled in from the file name ("Show.S01E04.1080p.WEB.mkv" becomes "Show S01E04"), and subtitles made for your exact file are matched by its hash and listed first. Pick one and it loads straight away, saved next to the video so it loads by itself next time. Downloads have a daily limit, and the panel shows how many are left; a free OpenSubtitles account raises it.
- **VLC Redesign is in the Start menu.** The first launch adds a per-user Start menu shortcut, so you can find it in Windows Search. If you move the exe, the shortcut follows the next time you open it. `⋯` → *Remove from Start Menu* takes it out for good.

### Changed
- VLC Redesign has its own repository now: [Sayandeep1013/vlc-redesign](https://github.com/Sayandeep1013/vlc-redesign) (it used to live in `vlc-skins`, which redirects here). The VLC skins moved to [vlc-skin-collection](https://github.com/Sayandeep1013/vlc-skin-collection).

[1.3.0]: https://github.com/Sayandeep1013/vlc-redesign/releases/tag/v1.3.0

## [1.2.0] - 2026-10-13

A redesigned Effects and Filters panel.

### Changed
- **Effects update live while you drag.** Sliders used to apply only after you let go, so free-angle rotate and others lagged. Settings VLC can change on the fly (rotate angle, picture adjustments, most filter settings) now update on the next frame. The rest rebuild the filter chain continuously as you drag.
- **New panel design:**
  - Each effect is a card with a one-line summary of its settings and an on/off switch.
  - Choices are chips (rotate and flip, crop, zoom, aspect ratio, stereo mode, deinterlace).
  - Color and style filters are a tile grid; settings for the tiles you turn on appear below it.
  - Sliders fill from their default and reset on double-click.
  - Overlays have a 3×3 position picker.
  - The equalizer has centered bands on a zero line.
  - Sync shows large readouts with ±50 ms nudges.
- Tabs show how many effects are active. The panel no longer jumps back to the top when you change something.
- Moving a setting on an effect that is off switches the effect on.

### Fixed
- The keyboard shortcuts list (F1) showed player settings on Ctrl+E. It now lists the VLC Tools shortcuts, with player settings on Ctrl+Shift+E.

[1.2.0]: https://github.com/Sayandeep1013/vlc-redesign/releases/tag/v1.2.0

## [1.1.0] - 2026-10-13

VLC's Tools, with the same names, ranges and defaults as VLC.

### Added
- **Effects and Filters** (<kbd>Ctrl</kbd>+<kbd>E</kbd>), applied live the way VLC's own window does:
  - Audio: 10-band equalizer with presets, preamp and 2-pass; compressor; spatializer; stereo widener; pitch shift; stereo mode.
  - Video: image adjust, sharpen, banding removal, film grain, crop (ratios and pixels), zoom, aspect ratio, rotate and flip, color filters, text and logo overlay, advanced filters, deinterlace.
  - Synchronization: audio and subtitle delay.
  - Effects are remembered between sessions; crop, zoom and overlays reset each session, as in VLC.
- **Media Information** (<kbd>Ctrl</kbd>+<kbd>I</kbd>) with editable tags and *Save metadata*, **Codec Information** (<kbd>Ctrl</kbd>+<kbd>J</kbd>) and live **Statistics**.
- **Messages** (<kbd>Ctrl</kbd>+<kbd>M</kbd>) with verbosity, Copy and Clear, and a **Plugins** list.
- **Preferences** (<kbd>Ctrl</kbd>+<kbd>P</kbd>) opens classic VLC's preferences.
- **Jump to time** (<kbd>Ctrl</kbd>+<kbd>T</kbd>) and VLC's video/audio menu items: zoom, crop, deinterlace, always on top, stereo mode.

### Changed
- <kbd>Ctrl</kbd>+<kbd>E</kbd> now opens Effects and Filters, as in VLC. Player settings moved to <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>E</kbd>.
- Quicker close: the window hides at once.

### Fixed
- Text boxes no longer double their padding.

## [1.0.1] - 2026-10-13

### Added
- Release exes are now built from source by GitHub Actions.
- A friendly "VLC isn't installed" dialog with a link to videolan.org.

### Changed
- Smaller self-contained exe (English-only runtime resources).

## 1.0.0

First release.

- The redesign's look: dark menus, rounded corners, the orange play/pause pill and a cone volume control.
- Auto-hiding bars that slide in when you move the mouse and slide away while you watch.
- Fullscreen floating controller that fades out.
- YouTube-style seek-bar previews with time and chapter.
- Music view with cover art and a waveform seek bar.
- Player-settings sidebar and a queue.
- Your VLC hotkeys and settings from `vlcrc`, including VLC's arrow-key behaviour.
- Explorer *Open with* registration.

[1.1.0]: https://github.com/Sayandeep1013/vlc-redesign/releases/tag/v1.1.0
[1.0.1]: https://github.com/Sayandeep1013/vlc-redesign/releases/tag/v1.0.1
