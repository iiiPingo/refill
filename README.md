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
- TorBox or Real-Debrid for magnets and file hosts, torrents on the PC without them, with a file picker for torrents and unpacking of zip, 7z and rar. One Settings group sets what goes through the service, the biggest size to send, and when to give up: anything too big, stuck or refused downloads on the PC instead.
- A Quick Download window for browser downloads and pasted links: rename, pick a folder, sort it or not, download now or later. More downloads wait in the same window.
- Make default for .torrent files and magnet links (Undo puts back what was there), qBittorrent as an option.
- Gallery > Downloads: every downloaded file with previews.
- Finished downloads drag straight into a folder or a chat, or copy with one click.
- Whole picture galleries (Reddit and most gallery pages) into the Gallery.
- Video links: paste a video page link (x.com, YouTube...) and Refill downloads the video, or just the audio, with progress and retry. Uses yt-dlp, fetched once after you say yes.
- One popup for a batch of downloads, with any failure named and a Retry button.
- A stuck helper is stopped, so one bad file never holds up the queue.
- Its own browser extension (Chrome, Edge, Brave) and a Claude hook-up (`Refill.exe --mcp`).
- History, Gallery with a quick player, Stats, Rules and Clean up.
- Try a file name to see where it would go. Back up and restore settings, rules and history. Copy a report without keys or passwords.
- Start a download at a set time. Connection drops are retried by themselves, and the PC stays awake while downloading.
- Right-click any file for a compact menu with Open, Copy, Cut, Rename and Delete. Delete goes to the Recycle Bin, with Undo, and asks again for important places.
- An osu! page: render replays, mix skins with a live play area, make practice maps and download beatmaps.
- Dark and OLED themes, any accent colour from its own colour picker, text size from Small to Biggest, its own drawn icons, slim scroll bars and a side menu that folds to icons.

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
- [yt-dlp](https://github.com/yt-dlp/yt-dlp), Unlicense. Not bundled: fetched on request, SHA-256 checked.
- osu! practice maps: [osu!beatsnap](https://github.com/ISdook/osu-beatsnap) (MIT), after [osu-trainer](https://github.com/FunOrange/osu-trainer) (MIT). Its add-on is not bundled: [ProcessMemoryDataFinder](https://github.com/Piotrekol/ProcessMemoryDataFinder) (GPL-3.0) and [oppai-ng](https://github.com/Francesco149/oppai-ng) (public domain) are fetched on request, SHA-256 checked.
- [aria2](https://aria2.github.io), GPL-2.0. Not bundled: the Downloads page fetches the official Windows build on Install and checks its SHA-256.

## License
PolyForm Noncommercial 1.0.0: free for non-commercial use. See `LICENSE`.
