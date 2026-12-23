# PC check for duet/merge

Self-contained: follow it as it is.

Check the joined Refill build on the Windows PC, fix what fails, finish what can be finished, and report. Use the drink-app-builder skill.

**Rules**
- Do not release, tag, merge to main or bump the version until the owner says go. Commit fixes to duet/merge and push.
- Keep it quick. One build. Run only targeted tests (the list below, plus one for each thing you fix). No full suite: GitHub already ran it on this branch.
- Never test on real files. Make copies in a test folder. Don't empty the Recycle Bin. Back up %APPDATA%\Refill first. For the file tests, a separate data folder helps: set REFILL_DATA to an empty test folder and point Refill only at test folders (close the normal Refill first, they can't both run).
- If something is uncommitted in the repo, leave it and use a git worktree.

**Set up**
1. Refill: `git fetch`, check out `duet/merge`, `dotnet build src -c Release`, `dotnet build tests -c Release`. Close Refill with `--exit`, keep the old exe as a backup, run the new one.
2. Pour (the running copy is old, so each osu link pops up twice): in the Pour source folder on the PC find the commit that makes Pour stay quiet for Refill's osu mode (`git log --all --oneline -S "Refill.OsuMode"`). Build Pour from it, back up the old Pour.exe, close Pour and swap it in. If you can't find that commit, say so.
3. Tests: `RefillTests.exe --only` once each for "organising", "gallery: folder view", "drives and cleaning", "clean up", "search", "glass", "settings:", "osu mode".

**1. Anything that moves or deletes (riskiest, copies only)**
- Link a copy of a uni folder. "Let Refill organise this" off: cut, delete, rename, paste, drop and move from search or the Shelf INTO or OUT of it are all refused with a reason; copy and drag out work. Switch on: they work, and Undo (Ctrl+Z in Gallery, or History) brings each one back.
- Sort into course folders (include a Blackboard download with no course code), Flatten, Rename files, then Undo each. Undo again after closing and reopening Refill.
- Move a 2 GB+ file to another drive: Pause, Resume, Cancel (original stays, no .refill-partial left).
- A file locked by another program: the message names the program.
- Rule "videos over 100 MB, by year and month" then Sort this folder now.
- What's inside on a zip, 7z and rar: take one file (try [brackets] and Arabic names), Extract here, Undo.
- Recycle then Undo: the file really comes back.
- A linked folder inside OneDrive.
- Stats > C: > Clean: with Chrome open its cache isn't listed. Tick Temporary files, See what would go, check the paths are only temp, then recycle.
- Clean up and drive Clean never offer linked folders or Refill's own data.

**2. Settings width and look**
- Maximise, open Settings > Downloads, restore small, visit every section. Ctrl +/- on Appearance then open Downloads. Glass off and on, fold the side menu, move to the other screen. Cards and "Save and test" must stay inside the window. (This one was never reproduced: if it fails, note window size, zoom, scale and steps.)
- Liquid glass on ("Clear lens", then "Soft light"): Home, History, Clean up, Gallery hover keeps words and icons sharp and still; lens only glides between neighbours; no square edge; hints are solid, after a moment, not over names; row buttons sit in one pill; Downloads scroll bar starts under the filter row; disabled buttons are readable; Stats first card has no glow.
- Light theme, zoom 100 and 150%, smallest window: Gallery toolbar, new boxes and Rules rows don't overlap. None of the glass has been seen on a real screen yet.

**3. Hotkey and search**
- Alt+Space from another app opens it; Esc, click outside and Alt+Space close it. If another app holds Alt+Space, Settings > Search & Shelf shows it in red and another key works.
- Box and Shelf draw text, icons and thumbnails on both screens. Right-click actions work. Move to, then Ctrl+Z.
- Turn on search inside files: finds words in a lecture PDF, a pptx and a screenshot; no PowerShell window flashes; watcher stays light; pauses in a full screen game.

**4. Drag, copy and paste with Explorer**
- Gallery: Ctrl+C/X in Explorer then Ctrl+V in Refill, and the reverse. Paste a screenshot and copied text. Drag to Discord and a browser upload box. Ctrl drag copies, Shift drag moves. Drop onto a folder tile and a breadcrumb. Drop a tile back on Refill: nothing gets sorted.
- Home, History, Downloads, Clean up, Left alone: Ctrl+C / Ctrl+X on a selected row, paste in Explorer. Dragging a row out still works. A drag from search that you cancel leaves the box open.
- Shelf: add from Gallery ("Put on the Shelf") and Explorer, drag out, Shift drag, Move to then Undo.

**5. Gallery**
- Linked folder: tiles, counts, peeks, Recent row, breadcrumb, Backspace, Folders / Everything. Changes made in Explorer show within a second.
- Space on photo, HEIC, MP4, MP3, PDF (several pages, and one with a password), .java, zip, ttf, docx, exe; arrows; a 4 GB video doesn't freeze; two files side by side; Copy text on a slide photo. Closing Refill closes quick look, and so does Minibar Stop.
- Convert to (Converter on), 3 photos to One PDF then Ctrl+Z, size slider, month groups, natural shapes, colour tags; all kept after restart. All / Images / Videos / Downloads chips still open, recycle and hide.

**6. Drive totals**
- Each drive tile's used/free/total matches `Get-PSDrive` within 0.1 GB. Time the first C: scan, window stays responsive, Stop stops it. "Couldn't read" under about 10%. Spot check 3 folders against Explorer's "Size on disk" (one OneDrive). Make a junction to C:\Windows in %TEMP%: it isn't counted. Games and apps: 2 Steam games, 1 HoYoverse game, Discord. Week starts Monday, month is the calendar month.
- Weekly tidy (off by default): turn on, delete %APPDATA%\Refill\tidy.txt, restart the watcher; popup only from 300 MB, and nothing goes without pressing Recycle.

**7. Watch while downloading**
- Watch now on a large MP4 and MKV (plain link and TorBox), with VLC and without it; seek; let it finish and be sorted while playing; a torrent. First check VLC and Windows' player accept the local address. yt-dlp links and qBittorrent torrents can't be watched.

**8. osu mode (never run for real: look hard here)**
- Copy several map links quickly: one "N osu! downloads queued" popup, each popup once (new Pour), maps arrive in lazer and in stable. Cancel, pause, resume.
- A direct skin link downloads; a browser-only skin link offers "Open in browser". An already owned map says so, with "Download again".
- Export a replay from lazer and from stable: popup, and a row under "Your replays" with the right map name, accuracy, mods and date, listed once. Export one with Refill closed, open Refill: it's there. Delete the export in osu!'s folder: the row stays and still renders.
- Render from a row (one click), then Open, Show, drag the video to Discord. Remove from list: osu!'s files untouched.
- A replay whose map you don't have: the renderer fetches it from a mirror; if it can't, the row says so.
- Render with a game or full screen video up: it says "Waiting for your game", starts after, and "Render anyway" works.
- Edit look, saved looks, Preview, cancel / pause / resume a render. osu mode off: no popups, no new rows.
- With the new parts: the osu page and osu settings at narrow width with glass; copying a map link from Gallery or search doesn't queue Refill's own copy; organise and sorting never move replays, Songs or Downloads\osu (try with Folders sorting on); a rendered video shows in search.
- Watcher.cs now runs osu (clipboard, replays, timer), search (hotkey, indexing) and the weekly tidy together: with all on, check nothing blocks or doubles, and idle CPU stays near zero.

**When done**
- Fix what fails. Look for osu bugs beyond this list and fix small ones. Suggest improvements but don't build big ones.
- Commit, push, leave the new exe running, update HANDOFF.md.
- Report in short: what passed, what was fixed, what couldn't be checked, and suggestions. Then wait for the owner's go to release. It is one release.


## What is not finished
Built and tested on GitHub's Windows runner (full suite passed), but nothing has run on a real PC: no glass seen, no real osu download, import or render.

Finish these where it is small; list the rest in the report:
- The settings-width bug was never reproduced (two likely causes are fixed).
- README.md and docs/README.txt don't describe the new features. Update docs/README.txt before a release; keep README.md in its short fixed layout.

Known limits, choices rather than bugs (don't change them without asking):
- Quick look is flat, not glass. No "New folder". PDFs show their first 40 pages. Tags don't follow moves made in Explorer.
- Organise moves count in Stats. Copies and deletes aren't on the History page. A paused move doesn't resume after a crash.
- Convert and photos-to-PDF still add a new file beside the originals in a look-only folder.
- Torrents and yt-dlp links can't really be watched while downloading.
- Quick look inside Explorer and on the desktop is for later.

## What's in the branch
2.3.0 plus liquid glass and osu mode, then: glass fixes; Stats and drive pages with cleaning; the Gallery folder view and quick look; quick search, Shelf and watch while downloading; organising with Undo. Added while joining: search and the Shelf use the same copy, cut, drag and "Let Refill organise this" rules as the Gallery; copy and cut keys on the other lists; osu renders wait during full screen; the kept replay list on the osu page.
