<p align="center"><img src="docs/logo.png" width="96" alt="Refill logo"></p>
<h1 align="center">Refill</h1>
<p align="center">Sorts your new downloads into tidy folders by itself, with Undo.</p>
<p align="center"><a href="../../releases/latest"><b>Download the latest release</b></a></p>

## Features
- Moves finished downloads into Images, Videos, Audio, Documents, Installers, Archives and more.
- Only touches files that arrive after setup. Never overwrites, never deletes on its own.
- Leaves running programs, portable tools and partial downloads alone.
- A small popup with **Undo** for every move.
- An optional tray icon (off unless you turn it on) to open, pause or exit Refill.
- A Downloads page (aria2): queue, pause, resume, retry, speed limits, resume after restart, then sorted with Undo.
- TorBox or Real-Debrid for magnets and file hosts, torrents on the PC without them, with a file picker for torrents and unpacking of zip, 7z and rar.
- A Quick Download window for browser downloads and pasted links: rename, pick a folder, sort it or not, download now or later. More downloads wait in the same window.
- Make default for .torrent files and magnet links (Undo puts back what was there), qBittorrent as an option.
- Gallery > Downloads: every downloaded file with previews.
- Finished downloads drag straight into a folder or a chat, or copy with one click.
- Whole picture galleries (Reddit and most gallery pages) into the Gallery.
- Video links: paste a link to a video page (x.com, YouTube and more) and Refill downloads the video itself, in Best, 1080p, 720p or 480p, or just the audio as MP3, with progress, pause and retry in the Downloads list. A post with several videos lists each one; a playlist asks first. It uses the free Video sites engine (yt-dlp), downloaded once after you say yes. Settings can send video links to Pour instead. Protected (DRM) videos are never saved.
- One popup for many downloads: files that finish together, or that were added together, give "21 files downloaded", and a failure is named in it with Retry. Settings > Downloads > Notify: Each file, One summary or Off.
- A tool that stops answering is stopped with a plain reason, and a stuck file never holds up the queue. Remove stops a running file at once.
- Its own browser extension (Chrome, Edge, Brave) and a Claude hook-up (`Refill.exe --mcp`).
- History, Gallery with a quick player, Stats, Rules and Clean up.
- Dark, OLED and Light themes picked from live previews, any accent colour from its own colour picker, its own drawn icons, slim scroll bars and a side menu that folds to icons.

## Install
Get it from [Minibar](https://github.com/iiiPingo/minibar), or download the zip from [Releases](../../releases/latest), unzip it into its own folder, run `Refill.exe` and pick your files folder. If SmartScreen warns, click **More info > Run anyway** (the exe is unsigned).

Release notes are on the [Releases](../../releases) page.

## Build
C# WinForms, .NET Framework 4.8, no packages.
```
cd src
dotnet build -c Release
```
Tests: build `tests` with `-c Release` and run `RefillTests.exe` (`--only downloads` runs one section). They only use temp folders. The download tests use aria2 and python3 when they're on the machine. Notes on testing under Linux are in `docs/aria2-findings.md`.

## Third-party
- [Lexend](https://fonts.google.com/specimen/Lexend), SIL Open Font License 1.1 (`src/fonts/OFL.txt`).
- [yt-dlp](https://github.com/yt-dlp/yt-dlp), Unlicense. Not bundled: Refill downloads it (or uses the copy Pour already has) after you say yes, and checks its SHA-256.
- [aria2](https://aria2.github.io), GPL-2.0. Not bundled: the Downloads page fetches the official Windows build on Install and checks its SHA-256.

## License
PolyForm Noncommercial 1.0.0: free for non-commercial use. See `LICENSE`.
