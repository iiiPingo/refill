# aria2 in Refill: findings and design notes

Branch `downloads`. Not released.

## Step 1: what aria2 1.37.0 does (tested in a temp folder)

- JSON-RPC on 127.0.0.1 with `--rpc-secret`: works, nothing listens on the network (`--rpc-listen-all=false`).
- Speed limits change live: `changeGlobalOption max-overall-download-limit` and per download `changeOption max-download-limit`.
- `forcePause` / `unpause` keep the bytes; a paused download stays paused across a restart when it's in the saved session.
- Resume after a kill: `--save-session` + `--input-file` bring the queue back with the same GIDs, and the `.aria2` control file next to the half file lets it carry on. The finished file's hash matched the source.
- Headers: `header=["Cookie: ..."]`, `referer`, `user-agent` per download work (needed for browser hand-offs of signed-in links).
- `out` renames the file. `--auto-file-renaming=true` + `--allow-overwrite=false` never overwrite (it writes `name.1.ext`).
- A 404 ends as `status=error`, `errorCode=3`. Refill turns codes into plain words (`Downloads.Friendly`).
- A torrent folder gets `<folder>.aria2`, a single file gets `<file>.aria2`. Refill's sorter checks for these before moving anything.
- Magnets: the first GID only fetches the metadata; the real download follows under `followedBy`. Refill follows it.

## Decisions

- `--continue=false`. With `true`, aria2 "continues" any file that already has the same name, even one from another site, which would append the wrong bytes or skip the download. Resume after restart doesn't need it: the control file is enough (tested).
- aria2 runs as its own process with `--stop-with-process=<watcher pid>`, so it saves and quits with Refill. The watcher starts it again; it also stops it after 3 idle minutes (unless torrents should keep sharing).
- The download list is `%APPDATA%\Refill\downloads.jsonl`, shared by every Refill process under a named mutex. TorBox / Real-Debrid and gallery work are "jobs" in the same list, claimed with a short lease so two processes never do the same one.
- Installing aria2: the official `aria2-1.37.0-win-64bit-build1.zip` from aria2's GitHub release, SHA-256 `67d015301eef0b612191212d564c5bb0a14b5b9c4796b76454276a4d28d9b288` (checked Dec 11 2026), unpacked with Windows' `tar.exe` (PowerShell as a fallback), kept in `%APPDATA%\Refill\aria2` with its licence files.
- Browser hand-off: `127.0.0.1:17345` only, pairing code required, requests with a web page's `Origin` or a foreign `Host` are refused, so a website can't add downloads.
- TorBox / Real-Debrid code follows Blend's client (same endpoints and parsing), with hoster links added (Real-Debrid `unrestrict/link`, TorBox web downloads).

## Testing under Linux (how these were checked)

- `tests/DownloadTests.cs` runs real downloads with aria2c and a small Python range server (python's own `http.server` can't do byte ranges, which resume needs). `mono RefillTests.exe --only downloads`: 111 checks.
- Offscreen pictures (`RefillTests.exe --render <dir>`) under `xvfb-run` need, on Linux only:
  - Lexend installed (`cp src/fonts/*.ttf ~/.fonts && fc-cache -f`);
  - a stand-in for the few user32 calls Refill makes at start, mapped in `RefillTests.exe.config` with `<dllmap dll="user32.dll" target=".../libuser32shim.so" />` (exports `RegisterWindowMessage(W)`, `PostMessage(W)`, `SendMessage(W)` returning 0 or a counter).
- Sections that call other Windows APIs (WIC, MoveFileEx, winsqlite3, DeviceDpi) fail under Mono on `main` too; run the full suite on Windows.
