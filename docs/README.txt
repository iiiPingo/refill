REFILL 1.3.0
Sorts your new downloads into a few tidy folders, by itself, with Undo.

NEW IN 1.3.0
- Themes: Settings > Theme picks Dark (the usual look), OLED (pure black) or Light.
  It changes straight away, the popups follow it, and Refill remembers it.

NEW IN 1.2.1
- Zoom: Ctrl + mouse wheel, Ctrl + / Ctrl -, or Settings > Zoom makes the whole window
  bigger or smaller (80% to 200%). Ctrl + 0 = back to 100%. Refill remembers it.

NEW IN 1.2.0
- Gallery has a Videos button (videos also show under All), with thumbnails and a
  small play sign so you can tell them from photos.
- Gallery has an Audio button: your songs play inside Refill too, with the cover art
  as the thumbnail when the file has one.
- Gallery has a Pour button when Pour's download folder exists: your Pour videos and
  mp3s, playlists included. Refill never sorts anything out of Pour's folder.
- Click a video to play it inside Refill. Space = play / pause, Left / Right = 5 s,
  Up / Down = volume, M = mute, Esc = close. Once closed, the file can be moved or
  recycled straight away. The button at the top right opens it in your video app.
- Right-click a photo or video > Open: opens it in your usual Windows app.
  Drag videos into Discord or a folder, same as images.

NEW IN 1.1.0
- On first start Refill makes its own folder, C:\Users\<you>\Refill, and sorts into it.
  No folder to pick. You can still change it on the Folders page.

NEW IN 1.0.0
- First public release.
- Works with Minibar 1.9.0: Minibar's side menu shows what Refill sorted today and
  the last file it moved, with Undo and Pause / Resume buttons.

INSTALL OR UPDATE
- Unzip this folder anywhere you like and run Refill.exe. If Windows SmartScreen shows
  up, click "More info" then "Run anyway" (the exe isn't signed).
- First run: Refill makes C:\Users\<you>\Refill and sorts into it. The folders inside
  (Images, Videos...) appear when their first file arrives. Change it on the Folders page.
- Updating: close Refill (or use Minibar), unzip over the old folder. Your settings and
  history are in %APPDATA%\Refill and are kept.

WHAT IT DOES
- Watches Downloads (and folders you add on the Folders page). A finished download moves
  to Images, Videos, Audio, Documents, Installers, Archives, Folders or Other. Logos &
  Icons and PFPs live inside Images.
- Only new files. What was already there stays until you click "Sort a folder...".
- Waits for downloads to finish, never overwrites, never deletes anything by itself.
- Leaves programs alone that are running, start with Windows, have shortcuts, or sit
  next to their own DLLs. Hidden files and Pour's folder are never touched.
- A popup shows each move with Undo. An undone file is never moved again.
- Pages: Home, Folders, Gallery, Stats, Rules, Clean up, Left alone, History, Settings.
- No tray icon. Closing the window leaves a small hidden watcher running. Settings >
  Pause stops it for an hour or until you resume.

FOR MINIBAR AND SCRIPTS
  Refill.exe --undo-last      put the newest move back
  Refill.exe --pause 60       pause for 60 minutes
  Refill.exe --resume         sort again
  Refill.exe --exit           close Refill (window and watcher)

FILES (in %APPDATA%\Refill, plain text)
  settings.ini   your choices         history.log   every move (for Undo)
  status.txt     for Minibar          crash.log     only if something went wrong

Refill uses the Lexend font (SIL Open Font License 1.1, see Lexend-OFL.txt).
