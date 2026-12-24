using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // The Replays tab: every export, kept (one click renders it, even weeks later), the chosen one with its picture, how the
    // video should look, and the finished video (open, copy, share as a link).
    partial class MainWindow
    {
        RowList osuList;
        OsuPicture osuShot;
        string osuReplay, osuListStamp = "";
        PageRow osuChosenRow, osuRenderRow, osuVideoRow, osuSkinRow, osuFolderRow;
        FlatBtn osuSkinBtn, osuPreviewBtn, osuShareBtn;
        CancellationTokenSource osuPreview, osuArt, osuSharing, osuSkinGet;
        const int OsuRowsShown = 6;   // more than this and the list scrolls on its own

        // the keys a saved look holds (not where osu! is, or how maps are imported)
        static readonly string[] LookKeys = new[] { "osuskin", "osuquality", "osudim", "osuvolume", "osucleanplay", "osupp", "osuhiterror", "osustoryboard", "bgvideo", "blur", "fps", "cursor.skin", "cursor.size", "cursor.trail", "cursor.glow" }
            .Concat(OsuSettings.Hud.Select(h => "hud." + h.key)).ToArray();

        void BuildOsuReplays(Panel body)
        {
            var o = OsuSettings.Load(st.DownloadDir);
            var k = NewOsuKit(body);

            k.Section("Your replays");
            osuList = new RowList(s) { Width = body.Width, Empty = "Export a replay in osu! (F2 on the results screen), or drop an .osr here." };
            osuList.Act += OnKeptAct;
            osuList.Menu += OnKeptMenu;
            osuList.FileKeys += ListFileKeys;
            FillKept();
            k.Wide(osuList);
            if (!forTest)
            {
                string lazer = OsuPaths.DetectLazerRoot(o.OsuLazerDir), stable = OsuPaths.DetectStableRoot(o.OsuStableDir);
                Task.Run(() => OsuKept.Scan(new[] { OsuPaths.LazerExportsDir(lazer), OsuPaths.StableReplaysDir(stable) }));   // the watcher may have been off
            }

            if (osuReplay == null || !File.Exists(osuReplay)) osuReplay = OsuKept.List().FirstOrDefault()?.Path ?? NewestReplay(o);
            k.Section("Chosen replay");
            osuChosenRow = k.Row("No replay yet", "Export one in osu!, or pick a file", OsuButton(k, "Newest", () => { osuReplay = null; FillOsu(); }), OsuButton(k, "Browse…", BrowseReplay));
            osuShot = new OsuPicture(s);
            osuShot.Click += (s2, e) => { try { PlayOrPreview(); } catch (Exception ex) { Log.Crash(ex); } };
            k.Wide(osuShot);
            var moment = new Segmented(s, "10 s", "30 s", "1 min", "2 min");
            moment.Index = 1;
            osuPreviewBtn = OsuButton(k, "Preview", () => ShowPreview(new[] { 10, 30, 60, 120 }[moment.Index]));
            k.Row("Preview", "One frame of the video, as it will look", moment, osuPreviewBtn);
            osuRenderRow = k.Row("Render", "Saved to Downloads\\osu", OsuButton(k, "Render and open", () => RenderReplay(true)), OsuButton(k, "Render", () => RenderReplay(false), true));
            osuShareBtn = OsuButton(k, "Share link", ShareVideo);
            osuVideoRow = k.Row("Video", "", OsuButton(k, "Open", OpenVideo), OsuButton(k, "Copy video", CopyVideo), osuShareBtn);
            ShowChosen();

            k.Section("Look");
            osuSkinBtn = OsuButton(k, osuSkinGet != null ? "Cancel" : o.OsuSkin, PickSkin);
            osuSkinBtn.Width = S(180);
            osuSkinRow = k.Row("Skin", "Get a popular one, or bring your own .osk", osuSkinBtn, OsuButton(k, "Import .osk", BrowseOsk));
            void Pick(string name, string note, string key, string[] shown, string[] values, string fallback)
            {
                var seg = new Segmented(s, shown);
                seg.Index = Math.Max(0, Array.IndexOf(values, o.Get(key, fallback)));
                seg.Picked += i => OsuSettings.Load().Set(key, values[i]);
                k.Row(name, note, seg);
            }
            void Switch(string name, string note, string key, bool fallback) => k.Row(name, note, k.Switch(o.Flag(key, fallback), on => OsuSettings.Load().Set(key, on)));
            void Level(string name, string key, int now)
            {
                var slide = new Slider(s, now / 100f) { Width = S(260) };
                var row = k.Row(name, now + "%", slide);
                slide.Moved += v => row.Note = (int)Math.Round(v * 100) + "%";
                slide.Set += v => OsuSettings.Load().Set(key, ((int)Math.Round(v * 100)).ToString());
            }
            Pick("Quality", null, "osuquality", new[] { "1080p", "720p", "Discord size" }, new[] { "1080p60", "720p60", "compact" }, "1080p60");
            Pick("Frames a second", null, "fps", new[] { "60", "120" }, new[] { "60", "120" }, "60");
            Level("Background dim", "osudim", o.OsuDim);
            Level("Volume", "osuvolume", o.OsuVolume);
            Switch("Clean play", "Circle hit sounds only, no 50, 100 or miss marks", "osucleanplay", false);
            Switch("Storyboard", null, "osustoryboard", false);
            Switch("Background video", null, "bgvideo", false);
            Switch("Motion blur", null, "blur", false);

            k.Section("Cursor");
            Switch("Use the skin's cursor", null, "cursor.skin", true);
            Switch("Trail glow", "For the default cursor", "cursor.glow", true);
            Pick("Size", null, "cursor.size", new[] { "75%", "100%", "125%", "150%" }, new[] { "75", "100", "125", "150" }, "100");
            Pick("Trail", null, "cursor.trail", new[] { "Off", "Short", "Normal", "Long" }, new[] { "off", "short", "normal", "long" }, "normal");

            k.Section("On screen");
            Switch("pp counter", null, "osupp", true);
            Switch("Hit error bar", null, "osuhiterror", true);
            foreach (var h in OsuSettings.Hud) Switch(h.name, null, "hud." + h.key, h.key != "aim");

            k.Section("osu!");
            var sources = new[] { "lazer", "stable", "both" };
            var from = new Segmented(s, "Lazer", "Stable", "Both");
            from.Index = Math.Max(0, Array.IndexOf(sources, OsuPaths.SourceKey(OsuPaths.ParseSource(o.OsuSource, OsuPaths.DefaultSource(o.OsuStableDir, o.OsuLazerDir)))));
            from.Picked += i => OsuSettings.Load().Set("osusource", sources[i]);
            k.Row("Replays come from", null, from);
            osuFolderRow = k.Row("osu! folder", OsuFolderNote(o), OsuButton(k, "Pick folder", PickOsuFolder));

            k.Section("Saved looks");
            foreach (var name in o.Looks())
            {
                string n = name;
                k.Row(n, null, OsuButton(k, "Use", () => { OsuSettings.Load(st.DownloadDir).UseLook(n, LookKeys); FillOsu(); }),
                    OsuButton(k, "Delete", () => { OsuSettings.Load().Remove("look." + n); FillOsu(); }));
            }
            k.Row("Save this look", "Keeps the settings above under a name", OsuButton(k, "Save…", () =>
            {
                using (var d = new DarkInput("Save look", "A name for these settings, such as Clean or Full UI.", "", "Save", s))
                {
                    if (d.ShowDialog(this) != DialogResult.OK || d.Value.Length == 0) return;
                    OsuSettings.Load(st.DownloadDir).SaveLook(d.Value.Replace("=", " "), LookKeys);
                    FillOsu();
                }
            }));
            k.Done();
        }

        static string OsuFolderNote(OsuSettings o)
        {
            string lazer = OsuPaths.DetectLazerRoot(o.OsuLazerDir), stable = OsuPaths.DetectStableRoot(o.OsuStableDir);
            if (lazer == null && stable == null) return "osu! wasn't found. Pick where it is";
            return string.Join("  ·  ", new[] { lazer, stable }.Where(x => x != null).Select(Short));
        }

        void PickOsuFolder()
        {
            var o = OsuSettings.Load();
            string f = FolderPicker.Pick(this, "Your osu! folder", OsuPaths.DetectStableRoot(o.OsuStableDir) ?? OsuPaths.DetectLazerRoot(o.OsuLazerDir) ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            if (f != null) UseOsuFolder(f);
        }

        // lazer keeps its data and its program apart, stable keeps everything in one folder
        public void UseOsuFolder(string f)
        {
            var o = OsuSettings.Load();
            if (OsuInstalls.IsLazerDir(f)) o.Set("osulazerapp", f);
            else if (File.Exists(Path.Combine(f, "client.realm")) || Directory.Exists(Path.Combine(f, "exports"))) o.Set("osulazerdir", f);
            else if (File.Exists(Path.Combine(f, "osu!.exe")) || Directory.Exists(Path.Combine(f, "Songs")) || Directory.Exists(Path.Combine(f, "Replays")) || Directory.Exists(Path.Combine(f, "Skins"))) o.Set("osustabledir", f);
            else { OsuSay("That folder doesn't look like osu!"); return; }
            FillOsu();
        }

        static string NewestReplay(OsuSettings o)
        {
            try
            {
                return OsuPaths.FindNewestReplay(OsuSource.Both, OsuPaths.DetectStableRoot(o.OsuStableDir), OsuPaths.DetectLazerRoot(o.OsuLazerDir), out _);
            }
            catch (Exception ex) { Log.Hidden(ex); return null; }
        }

        void BrowseReplay()
        {
            using (var d = new OpenFileDialog { Title = "Pick an osu! replay", Filter = "osu! replay (*.osr)|*.osr", CheckFileExists = true })
            {
                if (osuReplay != null) d.InitialDirectory = Path.GetDirectoryName(osuReplay);
                if (d.ShowDialog(this) == DialogResult.OK) UseReplays(new[] { d.FileName });
            }
        }

        // picked or dropped: copied into the kept list (the file itself stays), and the first one is shown
        void UseReplays(IList<string> files)
        {
            string first = null;
            foreach (var f in files)
            {
                string kept = OsuKept.Add(f, true);
                if (first == null) first = kept;
            }
            osuReplay = first ?? files[0];
            osuTab = OsuReplaysTab;
            FillOsu();
            if (first == null) OsuSay("Only osu!standard replays can be rendered.");
        }

        OsuKept.Item ChosenKept() => osuReplay == null ? null : OsuKept.Get(osuReplay);
        static string VideoOf(OsuKept.Item k) => k != null && k.Video.Length > 0 && File.Exists(k.Video) ? k.Video : null;

        // the chosen replay's name, picture and video
        void ShowChosen()
        {
            if (osuChosenRow == null || osuShot == null) return;
            OsuReplay r = null;
            string bad = null;
            if (osuReplay != null) OsuReplay.TryParse(osuReplay, out r, out bad);
            string map = osuReplay == null ? "" : OsuKept.MapName(Path.GetFileName(osuReplay), r?.PlayerName);
            osuChosenRow.Name = osuReplay == null ? "No replay yet" : map;
            osuChosenRow.Note = osuReplay == null ? "Export one in osu! (F2 on the results screen) or pick a file"
                : r == null ? bad : r.PlayerName + "  ·  " + r.Accuracy.ToString("0.00") + "%  ·  " + r.MaxCombo + "x  ·  " + r.ModsText;
            osuShot.Empty = r == null ? "" : "Preview shows the video's look";
            osuShot.Show(r == null ? null : OsuArt.Have(r));
            if (r != null && !osuShot.HasPicture && !forTest) FindArt(r, map);
            ShowChosenVideo();
        }

        void ShowChosenVideo()
        {
            if (osuVideoRow == null) return;
            var item = ChosenKept();
            string video = VideoOf(item);
            osuVideoRow.Visible = video != null;
            if (video == null) return;
            osuVideoRow.Note = item.Link.Length > 0 ? "Shared: " + item.Link : Path.GetFileName(video);
            osuShareBtn.Text = osuSharing != null ? "Cancel upload" : item.Link.Length > 0 ? "Copy link" : "Share link";
            osuShareBtn.Invalidate();
        }

        async void FindArt(OsuReplay r, string map)
        {
            try
            {
                osuArt?.Cancel();
                var cts = osuArt = new CancellationTokenSource();
                var shot = osuShot;
                var o = OsuSettings.Load();
                var found = await Task.Run(() => OsuArt.FindAsync(r, map, new[] { OsuPaths.ResolveSongsDir(o.OsuStableDir), OsuEngine.CachedSongsDir }, cts.Token, true));
                if (found != null && !cts.IsCancellationRequested && !shot.IsDisposed) shot.Show(found);
            }
            catch (Exception ex) { Log.Hidden(ex); }
        }

        void PlayOrPreview()
        {
            if (VideoOf(ChosenKept()) != null) OpenVideo();
            else ShowPreview(30);
        }

        void OpenVideo() { if (VideoOf(ChosenKept()) is string v && !forTest) OpenPath(v); }

        void CopyVideo()
        {
            if (!(VideoOf(ChosenKept()) is string v)) return;
            CopyFile(v);
            OsuSay("Video copied. Paste it into a folder or a chat.");
        }

        public static string ShareWarning = "It's uploaded to catbox.moe, and anyone with the link can see it. A video over 25 MB is made smaller first, and one still over 200 MB is kept for 3 days only.";

        // only ever from a press here, and only after saying who can see it
        async void ShareVideo()
        {
            if (osuSharing != null) { osuSharing.Cancel(); return; }
            var item = ChosenKept();
            string video = VideoOf(item);
            if (video == null) return;
            if (item.Link.Length > 0) { CopyLink(item.Link); return; }
            if (forTest) return;
            using (var d = new DarkConfirm("Share this video?", ShareWarning, "Upload and copy link", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            var cts = osuSharing = new CancellationTokenSource();
            osuShareBtn.Text = "Cancel upload"; osuShareBtn.Invalidate();
            string path = item.Path;
            try
            {
                string link = await Task.Run(() => OsuUpload.UploadVideoAsync(video, (text, pct) => OsuPost(() => { if (osuSharing == cts) OsuSay(text); }), cts.Token));
                OsuKept.Shared(path, link);
                CopyLink(link);
            }
            catch (OperationCanceledException) { OsuSay("Upload cancelled."); }
            catch (Exception ex) { Log.Crash(ex); OsuSay(ex.Message); }
            finally
            {
                osuSharing = null;
                cts.Dispose();
                if (osuShareBtn != null && !osuShareBtn.IsDisposed) { osuShareBtn.Text = "Share link"; ShowChosenVideo(); }
            }
        }

        void CopyLink(string link)
        {
            try { Clipboard.SetText(link); OsuSay("Link copied: " + link); }
            catch (Exception ex) { Log.Hidden(ex); OsuSay("Uploaded: " + link); }
        }

        void RenderReplay(bool open)
        {
            if (osuReplay == null) return;
            if (!OsuReplay.TryParse(osuReplay, out var r, out string bad) || !r.IsStandard) { OsuSay(bad ?? "Only osu!standard replays can be rendered."); return; }
            string path = OsuKept.Add(osuReplay, true) ?? osuReplay;
            osuReplay = path;
            OsuQueue.AddRender(st, path, open);
            OsuSay(open ? "Rendering. It opens when it's done." : "Rendering. Its progress is on the list above.");
            TickKept();
        }

        async void ShowPreview(int seconds)
        {
            if (osuReplay == null || osuPreview != null) return;
            if (OsuHost.DanserBusy() || OsuEngine.IsBusy) { OsuSay("A render is running. Preview when it's done."); return; }
            if (!OsuReplay.TryParse(osuReplay, out var replay, out string bad) || !replay.IsStandard) { OsuSay(bad ?? "Only osu!standard replays can be rendered."); return; }
            var cts = osuPreview = new CancellationTokenSource();
            var shot = osuShot; var btn = osuPreviewBtn;
            btn.Enabled = false;
            try
            {
                var o = OsuSettings.Load(st.DownloadDir);
                string file = await Task.Run(() => OsuEngine.RenderAsync(replay, o, (text, pct) => OsuPost(() => OsuSay(text)), cts, seconds));
                OsuArt.KeepShot(replay, file);   // the picture of the last preview stays with this replay
                if (!shot.IsDisposed) shot.Show(OsuArt.Have(replay) ?? file);
                OsuSay("Preview at " + seconds + " seconds.");
            }
            catch (Exception ex) { Log.Crash(ex); OsuSay(ex.Message); }
            finally
            {
                osuPreview = null;
                cts.Dispose();
                if (!btn.IsDisposed) btn.Enabled = true;
            }
        }

        // ------------------------------------------------------------ skins
        void PickSkin()
        {
            if (osuSkinGet != null) { osuSkinGet.Cancel(); return; }
            var o = OsuSettings.Load();
            var menu = Menus.Make(s);
            var items = OsuPaths.BuildSkinMenuItems(OsuPaths.DetectStableRoot(o.OsuStableDir), OsuEngine.CachedSkinsDir, OsuPaths.DetectLazerRoot(o.OsuLazerDir));
            foreach (var item in items)
            {
                var it = item;
                if (it.SeparatorBefore) menu.Sep(s);
                string name = it.Name.Replace("&", "&&");
                if (it.NeedsInstall) menu.Item("Get " + name, () => GetSkin(it.Curated), s);
                else menu.Item((it.Name.Equals(o.OsuSkin, StringComparison.OrdinalIgnoreCase) ? "•  " : "     ") + name, () => UseSkin(it.Name), s);
            }
            menu.PopAt(osuSkinBtn.PointToScreen(new Point(0, osuSkinBtn.Height)));
        }

        void UseSkin(string name)
        {
            OsuSettings.Load().Set("osuskin", name);
            if (osuSkinBtn != null && !osuSkinBtn.IsDisposed) { osuSkinBtn.Text = name; osuSkinBtn.Invalidate(); }
        }

        async void GetSkin(CuratedSkin skin)
        {
            if (skin == null || osuSkinGet != null) return;
            var cts = osuSkinGet = new CancellationTokenSource();
            var btn = osuSkinBtn;
            btn.Text = "Cancel"; btn.Invalidate();
            try
            {
                string got = await Task.Run(() => OsuEngine.InstallCuratedSkinAsync(skin, OsuEngine.CachedSkinsDir, (text, pct) => OsuPost(() => OsuSay(text)), cts.Token));
                UseSkin(got);
                OsuSay("Added " + got);
            }
            catch (OperationCanceledException) { OsuSay("Skin download cancelled."); UseSkin(OsuSettings.Load().OsuSkin); }
            catch (Exception ex) { Log.Crash(ex); OsuSay("Couldn't get that skin: " + ex.Message); UseSkin(OsuSettings.Load().OsuSkin); }
            finally { osuSkinGet = null; cts.Dispose(); }
        }

        void BrowseOsk()
        {
            using (var d = new OpenFileDialog { Title = "Import an osu! skin (.osk)", Filter = "osu! skin (*.osk)|*.osk", CheckFileExists = true })
                if (d.ShowDialog(this) == DialogResult.OK) ImportOsk(d.FileName);
        }

        // unpacked into danser's own skins folder; the .osk and osu! itself are left as they are
        async void ImportOsk(string osk)
        {
            try
            {
                OsuSay("Adding the skin…");
                string name = forTest ? OsuPaths.ImportOskSkin(osk, OsuEngine.CachedSkinsDir) : await Task.Run(() => OsuPaths.ImportOskSkin(osk, OsuEngine.CachedSkinsDir));
                UseSkin(name);
                OsuSay("Added " + name + ". Renders use it now.");
            }
            catch (Exception ex) { Log.Crash(ex); OsuSay("Couldn't add that skin: " + ex.Message); }
        }

        // ------------------------------------------------------------ the list
        static List<DlItem> Renders() => DlStore.Load().Where(x => x.Kind == "osu" && OsuQueue.IsRender(x)).ToList();

        List<string> osuListVideos = new List<string>();   // the rows' videos: one deleted or moved away shows too

        string KeptStamp(List<DlItem> renders) =>
            OsuKept.Stamp() + "|" + string.Concat(osuListVideos.Select(v => File.Exists(v) ? "1" : "0")) + "|" + string.Join(";", renders.Where(x => x.Unfinished).Select(x => x.Id + x.State + x.Note + x.JobPct));

        void FillKept()
        {
            var renders = Renders();
            var kept = OsuKept.List();
            osuListVideos = kept.Where(x => x.Video.Length > 0).Select(x => x.Video).ToList();
            osuListStamp = KeptStamp(renders);
            var rows = kept.Select(k =>
            {
                var job = renders.LastOrDefault(x => x.Unfinished && Paths.Same(OsuQueue.ReplayOf(x), k.Path));
                string video = VideoOf(k);
                var r = k.Replay;
                string state = job != null ? (job.State == "paused" ? "Paused, see Downloads" : job.Note.Length > 0 ? job.Note : job.State == "active" ? "Rendering" : "Waiting to render")
                    : k.Error.Length > 0 ? k.Error : video != null ? "Rendered" : "";
                var row = new RowItem
                {
                    Key = k.File, Tag = k, Title = OsuKept.MapName(k.File, r.PlayerName), Right = Glyphs.When(k.When),
                    Sub = r.Accuracy.ToString("0.00") + "% · " + r.MaxCombo + "x · " + r.ModsText + (state.Length > 0 ? " · " + state : ""),
                    Glyph = Glyphs.Of(Kind.Videos), Tint = Theme.KindTint(Kind.Videos),
                    Thumb = video ?? OsuArt.Have(r), DragPath = video,
                    Progress = job != null && job.State == "active" && job.JobPct >= 0 ? job.JobPct / 100f : -1,
                    SubColor = job == null && k.Error.Length > 0 ? Theme.Red : Color.Empty,
                };
                if (job != null)
                {
                    row.Buttons.Add(("stop", Glyphs.Remove, "Cancel this render"));
                    if (OsuQueue.Held(job)) row.Buttons.Add(("anyway", Glyphs.Play, "Render anyway"));   // waiting for a game or full screen video
                }
                else
                {
                    row.Buttons.Add(("remove", Glyphs.Remove, "Take it off this list"));
                    if (video != null) { row.Buttons.Add(("show", Glyphs.Show, "Show in folder")); row.Buttons.Add(("open", Glyphs.Open, "Open the video")); }
                    else row.Buttons.Add(("render", Glyphs.Play, "Render it to a video"));
                    row.Buttons.Add(("look", Glyphs.Info, "Show it below"));
                }
                return row;
            }).ToList();
            osuList.SetRows(rows);
            osuList.Height = S(58) * Math.Max(1, Math.Min(OsuRowsShown, rows.Count));
            osuList.Scrolls = rows.Count > OsuRowsShown;
        }

        // the window's timer: a new export, or a render that moved on, shows without rebuilding the rest of the page
        void TickKept()
        {
            if (page != OsuPage || osuList == null || osuList.IsDisposed) return;
            if (KeptStamp(Renders()) == osuListStamp) return;
            FillKept();
            if (osuReplay == null) { osuReplay = OsuKept.List().FirstOrDefault()?.Path; if (osuReplay != null) ShowChosen(); }
            else ShowChosenVideo();
        }

        void OnKeptAct(RowItem row, string act)
        {
            if (!(row.Tag is OsuKept.Item k)) return;
            string video = VideoOf(k);
            if (act == "open" && video != null) { if (!forTest) OpenPath(video); return; }
            if (act == "show" && video != null) { if (!forTest) ShowInFolder(video); return; }
            if (act == "look") { osuReplay = k.Path; ShowChosen(); return; }
            var job = Renders().LastOrDefault(x => x.Unfinished && Paths.Same(OsuQueue.ReplayOf(x), k.Path));
            if (act == "stop") { if (job != null) Downloads.Cancel(job.Id); }
            else if (act == "anyway") { if (job != null) OsuQueue.RenderAnyway(job.Id); }
            else if (act == "remove") OsuKept.Remove(k.Path);
            else if ((act == "render" || act == "open") && job == null)   // a double-click on one that isn't rendered yet renders it
            {
                OsuKept.Add(k.Path, true);   // an old error clears
                OsuQueue.AddRender(st, k.Path);
            }
            TickKept();
        }

        void OnKeptMenu(RowItem row, Point at)
        {
            if (!(row.Tag is OsuKept.Item k)) return;
            string video = VideoOf(k);
            var m = Menus.Make(s);
            m.Item("Show below", () => OnKeptAct(row, "look"), s);
            if (video != null)
            {
                m.Item("Open the video", () => OnKeptAct(row, "open"), s);
                m.Item("Copy video", () => CopyFile(video), s);
                m.Item("Show in folder", () => OnKeptAct(row, "show"), s);
            }
            else m.Item("Render", () => OnKeptAct(row, "render"), s);
            m.Sep(s);
            m.Item("Take off this list", () => OnKeptAct(row, "remove"), s);
            // the video only: the replay is his, and osu!'s own files are never touched
            if (video != null) m.Item("Delete video", () => DeleteFilesAsk(new List<string> { video }, r => FillKept()), s);
            m.PopAt(osuList.PointToScreen(at));
        }

        public void KeptActForTest(string act) => OnKeptAct(osuList.Rows[0], act);
        public IReadOnlyList<RowItem> KeptRowsForTest => osuList.Rows;
        public string ChosenReplayForTest => osuReplay;
    }
}
