<p align="center"><img src="docs/logo.png" width="96" alt="Refill logo"></p>
<h1 align="center">Refill</h1>
<p align="center">Sorts your new downloads into tidy folders by itself, with Undo.</p>
<p align="center"><a href="../../releases/latest"><b>Download the latest release</b></a></p>

## Features
- Moves finished downloads into Images, Videos, Audio, Documents, Installers, Archives and more.
- Only touches files that arrive after setup. Never overwrites, never deletes on its own.
- Leaves running programs, portable tools and partial downloads alone.
- A small popup with **Undo** for every move.
- History, Gallery with a quick player, Stats, Rules and Clean up.
- Dark, OLED and Light themes.

## Install
Get it from [Minibar](https://github.com/iiiPingo/minibar), or download the zip from [Releases](../../releases/latest), unzip it into its own folder, run `Refill.exe` and pick your files folder. If SmartScreen warns, click **More info > Run anyway** (the exe is unsigned).

Release notes are on the [Releases](../../releases) page.

## Build
C# WinForms, .NET Framework 4.8, no packages.
```
cd src
dotnet build -c Release
```
Tests: build `tests` with `-c Release` and run `RefillTests.exe`. They only use temp folders.

## Third-party
- [Lexend](https://fonts.google.com/specimen/Lexend), SIL Open Font License 1.1 (`src/fonts/OFL.txt`).

## License
PolyForm Noncommercial 1.0.0: free for non-commercial use. See `LICENSE`.
