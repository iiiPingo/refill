<p align="center"><img src="docs/logo.png" width="96" alt="Refill logo"></p>
<h1 align="center">Refill</h1>
<p align="center">Sorts your new downloads into a few tidy folders, by itself, with Undo.</p>
<p align="center"><a href="../../releases/latest"><b>Download the latest release</b></a></p>

## What it does
- Watches Downloads (and any folder you add). When a download is **finished**, Refill moves it into your files folder:
  Images (with Logos & Icons and PFPs inside), Videos, Audio, Documents, Installers, Archives, Folders and Other.
- Only files that arrive **after** you set it up. What's already there stays until you press "Sort a folder…".
- Never overwrites (`name (2).ext`), never deletes on its own, waits for partial downloads (`.crdownload`, `.part`, Free Download Manager...).
- Leaves alone: running programs, apps that start with Windows or have shortcuts, portable tools next to their DLLs, hidden files, Pour's folder.
- A small popup "Moved logo.png to Logos" with **Undo**. Undone files are never moved again.
- History, Gallery, Stats, Rules ("always do this" by website or name), Clean up (old installers, duplicates, leftovers to the Recycle Bin, only when you click), and your own types.
- No tray icon: closing the window leaves a tiny hidden watcher. Pause for an hour or until you resume.

## New in 1.3.0
- **Themes**: Settings > Theme picks Dark (the usual look), OLED (pure black) or Light. It changes straight away, the popups follow it, and Refill remembers it.

## New in 1.2.1
- **Zoom**: make the whole window bigger or smaller (80% to 200%) with Ctrl + mouse wheel, Ctrl + / Ctrl -, or Settings > Zoom. Ctrl + 0 goes back to 100%. Refill remembers it.

## New in 1.2.0
- **Videos in the Gallery**: a Videos chip (and videos under All) with Windows' own thumbnails and a small play badge.
- **Audio chip**: your songs (mp3, m4a, flac...) play in the same quick player, with the cover art as the thumbnail when the file has one.
- **Pour chip**: browse the videos and mp3s you downloaded with Pour (its folder from Pour's settings). Refill still never sorts or moves anything out of Pour's folder by itself.
- **Quick player**: click a video to play it right inside Refill. Space plays / pauses, arrows seek 5 s, Up / Down change the volume, M mutes, Esc closes. The file is let go of the moment you close it.
- Right-click **Open** on photos and videos opens them in your usual Windows app. Videos can be dragged into Discord or a folder like images.

## New in 1.0.0
- First public release.
- Works with **Minibar 1.9.0**: its side menu shows what Refill sorted today and the last file it moved, with Undo and Pause / Resume.
- `Refill.exe --undo-last`, `--pause <minutes>`, `--resume` and `--exit` for Minibar (and scripts).

## Install
1. Download `Refill-1.3.0.zip` from [Releases](../../releases/latest) and unzip it into its own folder.
2. Run `Refill.exe` and pick your files folder. If SmartScreen warns, click **More info > Run anyway** (the exe is unsigned).

Settings, history and the status file for Minibar live in `%APPDATA%\Refill` (plain text).

## Build
C# WinForms, .NET Framework 4.8, no packages.
```
cd src
dotnet build -c Release
```
Tests: `cd tests`, `dotnet build -c Release`, then `bin\Release\net48\RefillTests.exe` (exit code 0 = all passed). They only use temp folders with fake files.

## Third-party
- **Lexend** (Medium and Bold), built into Refill.exe. Copyright 2018 The Lexend Project Authors, [SIL Open Font License 1.1](src/fonts/OFL.txt).

## License
PolyForm Noncommercial License 1.0.0: free to use, copy and change for non-commercial purposes. See `LICENSE`. Lexend keeps its own license.
