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
        OsuHero osuHero;
        PageText osuHeroTitle;
        string osuReplay, osuListStamp = "", osuHeroSays = "", osuLookPicked;
        bool osuPicked, osuAll;          // he chose the replay on top; the whole list is out
        PageRow osuListRow, osuSkinRow, osuFolderRow;
        FlatBtn osuSkinBtn, osuAllBtn;
        PageKit osuHeroKit;
        string osuScore = "";
        static readonly (string label, int seconds)[] PreviewLengths = { ("10 s", 10), ("30 s", 30), ("1 min", 60), ("2 min", 120) };
        int PreviewLength(OsuSettings o) { int i = Array.FindIndex(PreviewLengths, p => p.seconds.ToString() == o.Get("previewlen", "30")); return i < 0 ? 1 : i; }
        CancellationTokenSource osuPreview, osuArt, osuSharing, osuSkinGet;
        const int OsuRowsShown = 5, OsuRowsMost = 300;   // no scrolling inside the box: the page scrolls (a window can only be so tall)

        void BuildOsuReplays(Panel body)
        {
            var o = OsuSettings.Load(st.DownloadDir);
            var k = NewOsuKit(body);

            if (osuReplay != null && !File.Exists(osuReplay)) { osuReplay = null; osuPicked = false; }
            if (!osuPicked && !OsuBusy()) osuReplay = NewestOnShow(o);

            osuHeroTitle = k.Section("Newest replay");
            k.Wide(BuildOsuHero(k));
            k.Aside(osuHero.Newest, true);
            osuHeroKit = k;

            k.Section("Your replays");
            k.Aside(OsuButton(k, "Browse\u2026", BrowseReplay), false);
            osuList = new RowList(s) { Width = body.Width, Scrolls = false, Empty = "Export a replay in osu! (F2 on the results screen), or drop an .osr here." };
            osuList.Act += OnKeptAct;
            osuList.Menu += OnKeptMenu;
            osuList.Clicked += r => { try { if (r.Tag is OsuKept.Item it) PickReplay(it.Path, true); } catch (Exception ex) { Log.Crash(ex); OsuSay(ex.Message); } };
            osuList.FileKeys += ListFileKeys;
            k.Wide(osuList);
            osuAllBtn = OsuButton(k, "Show all", () => { osuAll = !osuAll; FillKept(); });
            osuListRow = k.Row("", null, osuAllBtn);
            FillKept();
            if (!forTest)
            {
                string lazer = OsuPaths.DetectLazerRoot(o.OsuLazerDir), stable = OsuPaths.DetectStableRoot(o.OsuStableDir);
                Task.Run(() => OsuKept.Scan(new[] { OsuPaths.LazerExportsDir(lazer), OsuPaths.StableReplaysDir(stable) }));   // the watcher may have been off
            }
            ShowChosen();

            k.Section("Look");
            osuSkinBtn = OsuButton(k, osuSkinGet != null ? "Cancel" : o.OsuSkin, PickSkin);
            osuSkinBtn.Width = S(180);
            osuSkinRow = k.Row("Skin", "Get a popular one, or bring your own .osk", osuSkinBtn, OsuButton(k, "Import .osk", BrowseOsk));
            void Keep(string key, string value) { OsuSettings.Load().Set(key, value); ShowLooks(); }
            void Pick(string name, string note, string key, string[] shown, string[] values, string fallback)
            {
                var seg = new Segmented(s, shown);
                seg.Index = Math.Max(0, Array.IndexOf(values, o.Get(key, fallback)));
                seg.Picked += i => Keep(key, values[i]);
                k.Row(name, note, seg);
            }
            void Switch(string name, string note, string key, bool fallback) => k.Row(name, note, k.Switch(o.Flag(key, fallback), on => Keep(key, on ? "1" : "0")));
            void Level(string name, string key, int now)
            {
                var slide = new Slider(s, now / 100f) { Width = S(260) };
                var row = k.Row(name, now + "%", slide);
                slide.Moved += v => row.Note = (int)Math.Round(v * 100) + "%";
                slide.Set += v => Keep(key, ((int)Math.Round(v * 100)).ToString());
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
            Switch("Lazer icon", "Beside the mods of a lazer replay.", "osulazericon", false);
            foreach (var h in OsuSettings.Hud) Switch(h.name, null, "hud." + h.key, h.key != "aim");

            k.Section("osu!");
            var sources = new[] { "lazer", "stable", "both" };
            var from = new Segmented(s, "Lazer", "Stable", "Both");
            from.Index = Math.Max(0, Array.IndexOf(sources, OsuPaths.SourceKey(OsuPaths.ParseSource(o.OsuSource, OsuPaths.DefaultSource(o.OsuStableDir, o.OsuLazerDir)))));
            from.Picked += i => OsuSettings.Load().Set("osusource", sources[i]);
            k.Row("Replays come from", null, from);
            osuFolderRow = k.Row("osu! folder", OsuFolderNote(o), OsuButton(k, "Pick folder", PickOsuFolder));

            k.Done();
        }

        static string OsuFolderNote(OsuSettings o)
        {
            string lazer = OsuPaths.DetectLazerRoot(o.OsuLazerDir), stable = OsuPaths.DetectStableRoot(o.OsuStableDir);
            if (lazer == null && stable == null) return "osu! wasn't found. Pick where it is";
            return string.Join(" · ", new[] { lazer, stable }.Where(x => x != null).Select(Short));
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
            if (mixKit != null) { FillMix(); MixScan(); }   // the mixer names the folder too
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

        // ------------------------------------------------------------ the card on top
        string NewestOnShow(OsuSettings o) => OsuKept.List().FirstOrDefault()?.Path ?? NewestReplay(o);

        // something for the replay on top is under way: a new export does not push it off
        bool OsuBusy() => osuPreview != null || osuSharing != null || osuReplay != null && RenderJob(osuReplay) != null;

        static DlItem RenderJob(string replay)
        {
            var kept = OsuKept.Get(replay);
            string path = kept?.Path ?? replay;
            return Renders().LastOrDefault(x => x.Unfinished && Paths.Same(OsuQueue.ReplayOf(x), path));
        }

        // he chose this one: it stays on top until he asks for the newest
        void PickReplay(string path, bool glide)
        {
            osuReplay = path; osuPicked = true; osuHeroSays = "";
            ShowChosen();
            if (glide && bars.TryGetValue(osuPage, out var bar)) bar.GlideTo(0);
        }

        OsuHero BuildOsuHero(PageKit k)
        {
            var h = osuHero = new OsuHero(s);
            // WinForms clicks on a right button too: that one opens the button's own menu
            FlatBtn Press(string text, Action<MouseEventArgs> act, bool primary = false)
            {
                var b = k.Button(text, null, primary);
                b.Click += (o, e) => { if (e is MouseEventArgs m && m.Button != MouseButtons.Left) return; try { act(e as MouseEventArgs); } catch (Exception ex) { Log.Crash(ex); OsuSay(ex.Message); } };
                return b;
            }
            h.Render = Press("Render", m => RenderReplay(OsuSettings.Load().Flag("openwhendone", false)), true);
            h.Render.MouseUp += (o, e) => { if (e.Button == MouseButtons.Right && h.Render.Enabled) try { RenderMenu().PopAt(h.Render.PointToScreen(e.Location)); } catch (Exception ex) { Log.Crash(ex); } };
            h.Preview = Press("Preview 30 s", m =>
            {
                // the arrow (or the keyboard's Down) picks the length, the rest of the button makes it
                if (m != null && m.X >= h.Preview.Width - h.Preview.Inset - S(30)) PreviewMenu().PopAt(h.Preview.PointToScreen(new Point(0, h.Preview.Height)));
                else ShowPreview(PreviewLengths[PreviewLength(OsuSettings.Load())].seconds);
            });
            h.Preview.Drop = true;
            h.Preview.MouseUp += (o, e) => { if (e.Button == MouseButtons.Right) try { PreviewMenu().PopAt(h.Preview.PointToScreen(e.Location)); } catch (Exception ex) { Log.Crash(ex); } };
            h.Preview.KeyDown += (o, e) => { if (e.KeyCode == Keys.Down) { e.Handled = true; PreviewMenu().PopAt(h.Preview.PointToScreen(new Point(0, h.Preview.Height))); } };
            h.Preview.Text = "Preview " + PreviewLengths[PreviewLength(OsuSettings.Load())].label;
            h.Newest = OsuButton(k, "Newest", () => { osuPicked = false; osuReplay = NewestOnShow(OsuSettings.Load(st.DownloadDir)); osuHeroSays = ""; ShowChosen(); });
            h.Cancel = OsuButton(k, "Cancel", () => { if (osuReplay != null && RenderJob(osuReplay) is DlItem j) Downloads.Cancel(j.Id); TickKept(); });
            h.Anyway = OsuButton(k, "Render anyway", () => { if (osuReplay != null && RenderJob(osuReplay) is DlItem j) OsuQueue.RenderAnyway(j.Id); TickKept(); });
            h.Open = OsuButton(k, "Open", OpenVideo, true);
            h.Copy = OsuButton(k, "Copy", CopyVideo);
            h.Share = OsuButton(k, "Share", ShareVideo);
            h.Save = OsuButton(k, "+ Save", SaveLookAsk);
            h.Save.Width = Math.Max(S(84), Ux.Wide("+ Save", h.Save.Font) + S(32));
            // one width each, whatever the button says next: nothing beside it moves
            int Fit(FlatBtn b, int more, params string[] words) => Math.Max(S(80), words.Max(t => Ux.Wide(t, b.Font)) + S(more));
            h.Render.Width = Fit(h.Render, 36, "Render again");
            h.Preview.Width = Fit(h.Preview, 50, PreviewLengths.Select(p => "Preview " + p.label).ToArray());
            h.Share.Width = Fit(h.Share, 32, "Copy link", "Cancel");
            foreach (var b in new[] { h.Open, h.Copy, h.Cancel }) b.Width = Fit(b, 32, b.Text);
            h.Anyway.Width = Fit(h.Anyway, 32, h.Anyway.Text);
            h.Newest.Width = Ux.Wide("Newest", h.Newest.Font) + S(32);
            foreach (var c in new Control[] { h.Render, h.Preview, h.Cancel, h.Anyway, h.Open, h.Copy, h.Share, h.Save }) h.Put(c);
            h.Shot.Click += (o, e) => { try { PlayOrPreview(); } catch (Exception ex) { Log.Crash(ex); } };
            BuildLookPills();
            return h;
        }

        internal ToolStripDropDown RenderMenu()
        {
            var m = Menus.Make(s);
            bool on = OsuSettings.Load().Flag("openwhendone", false);
            m.Item((on ? "\u2022  " : "     ") + "Open when done", () => OsuSettings.Load().Set("openwhendone", !on), s);
            return m;
        }

        internal ToolStripDropDown PreviewMenu()
        {
            var m = Menus.Make(s);
            int now = PreviewLength(OsuSettings.Load());
            for (int i = 0; i < PreviewLengths.Length; i++)
            {
                var p = PreviewLengths[i];
                m.Item((i == now ? "\u2022  " : "     ") + p.label, () =>
                {
                    OsuSettings.Load().Set("previewlen", p.seconds.ToString());
                    if (osuHero != null && !osuHero.IsDisposed) { osuHero.Preview.Text = "Preview " + p.label; osuHero.Preview.Invalidate(); }
                }, s);
            }
            return m;
        }

        // the replay's name, score and picture
        void ShowChosen()
        {
            var h = osuHero;
            if (h == null || h.IsDisposed) return;
            OsuReplay r = null;
            string bad = null;
            if (osuReplay != null) OsuReplay.TryParse(osuReplay, out r, out bad);
            string map = osuReplay == null ? "" : OsuKept.MapName(Path.GetFileName(osuReplay), r?.PlayerName);
            if (osuHeroTitle != null) { osuHeroTitle.Text = osuPicked ? "Chosen replay" : "Newest replay"; osuHeroTitle.Invalidate(); }
            h.Title.Text = osuReplay == null ? "No replay yet" : map;
            osuScore = osuReplay == null ? "Export one in osu! (F2 on the results screen) or pick a file"
                : r == null ? bad : r.PlayerName + " \u00b7 " + r.Accuracy.ToString("0.00") + "% \u00b7 " + r.MaxCombo + "x \u00b7 " + r.ModsText;
            h.Score.Text = osuScore;
            h.Title.Invalidate(); h.Score.Invalidate();
            h.Want(h.Newest, osuPicked);
            osuHeroKit?.SetShown(h.Newest, osuPicked);
            osuHeroKit?.Layout();   // the title beside it changed
            h.Shot.Empty = r == null ? "" : "Preview shows the video's look";
            h.Shot.Show(r == null ? null : OsuArt.Have(r));
            if (r != null && !h.Shot.HasPicture && !forTest) FindArt(r, map);
            ShowHeroState();
        }

        // progress while it renders, then the video
        void ShowHeroState()
        {
            var h = osuHero;
            if (h == null || h.IsDisposed) return;
            var item = ChosenKept();
            var job = osuReplay == null ? null : RenderJob(osuReplay);
            string video = VideoOf(item);
            string says = job == null ? osuHeroSays.Length > 0 ? osuHeroSays : item?.Error ?? ""
                : job.State == "paused" ? "Paused, see Downloads" : job.Note.Length > 0 ? job.Note : job.State == "active" ? "Rendering" : "Waiting to render";
            h.Status.Text = says; h.Status.ForeColor = job == null && osuHeroSays.Length == 0 && says.Length > 0 ? Theme.Red : Theme.Sub; h.Status.Invalidate();
            h.Want(h.Status, says.Length > 0);
            h.Want(h.Cancel, job != null);
            h.Want(h.Anyway, job != null && OsuQueue.Held(job));
            h.Want(h.Bar, job != null && job.State == "active");
            h.Bar.Done = job != null && job.JobPct >= 0 ? job.JobPct / 100f : 0;
            h.Want(h.Render, job == null);
            h.Want(h.Preview, job == null);
            h.Render.Enabled = osuReplay != null && job == null;
            h.Preview.Enabled = osuReplay != null && osuPreview == null;
            bool made = video != null && job == null;
            foreach (var c in new Control[] { h.Open, h.Copy, h.Share }) h.Want(c, made);
            // the bright one is what comes next
            h.Render.Text = made ? "Render again" : "Render"; h.Render.Primary = !made;
            h.Score.Text = osuScore + (made ? " \u00b7 Rendered" : "");
            h.Render.Invalidate(); h.Score.Invalidate();
            if (made)
            {
                Hints.Set(navTip, h.Open, Path.GetFileName(video));
                h.Share.Text = osuSharing != null ? "Cancel" : item.Link.Length > 0 ? "Copy link" : "Share";
                Hints.Set(navTip, h.Share, item.Link.Length > 0 ? "Shared: " + item.Link : null);
                h.Share.Invalidate();
            }
            h.Arrange();
        }

        void HeroSay(string text) { osuHeroSays = text ?? ""; ShowHeroState(); }

        // ------------------------------------------------------------ looks: a pill each, the one that matches is lit
        void BuildLookPills()
        {
            var h = osuHero;
            foreach (var b in h.Looks) { h.Controls.Remove(b); b.Dispose(); }
            h.Looks.Clear();
            var o = OsuSettings.Load(st.DownloadDir);
            void Pill(string label, string name, bool builtIn)
            {
                var b = osuKit.Button(label, null);
                // WinForms clicks on a right button too: that one is for the menu, and must not put the look on first
                b.Click += (s2, e) => { if (e is MouseEventArgs m && m.Button != MouseButtons.Left) return; try { UseLook(name, builtIn); } catch (Exception ex) { Log.Crash(ex); OsuSay(ex.Message); } };
                b.Chip = true; b.Tag = (name, builtIn);
                b.Width = Math.Max(S(84), Ux.Wide(label, Theme.UiSemi(10f)) + S(32));
                if (!builtIn) b.MouseUp += (s2, e) => { if (e.Button == MouseButtons.Right) LookMenu(name).PopAt(b.PointToScreen(e.Location)); };
                h.Put(b); h.Looks.Add(b);
            }
            foreach (var n in OsuSettings.BuiltInLooks) Pill(n, n, true);
            foreach (var n in o.Looks()) Pill(OsuSettings.BuiltInLooks.Contains(n, StringComparer.OrdinalIgnoreCase) ? n + " (mine)" : n, n, false);
            ShowLooks();
        }

        void ShowLooks()
        {
            var h = osuHero;
            if (h == null || h.IsDisposed) return;
            var o = OsuSettings.Load(st.DownloadDir);
            bool Fits(FlatBtn b) { var (name, builtIn) = ((string, bool))b.Tag; return o.LooksLike(name, builtIn); }
            var lit = h.Looks.FirstOrDefault(b => (((string, bool))b.Tag).Item1 == osuLookPicked && Fits(b)) ?? h.Looks.FirstOrDefault(Fits);
            foreach (var b in h.Looks) { bool on = b == lit; if (b.Primary != on) { b.Primary = on; b.Invalidate(); } }
            h.Want(h.Edited, lit == null);
            h.Arrange();
        }

        void UseLook(string name, bool builtIn)
        {
            var o = OsuSettings.Load(st.DownloadDir);
            if (builtIn) o.UseBuiltIn(name); else o.UseLook(name, OsuSettings.LookKeys);
            osuLookPicked = name;
            FillOsu();   // the switches below show it
        }

        internal ToolStripDropDown LookMenu(string name)
        {
            var m = Menus.Make(s);
            m.Item("Rename\u2026", () =>
            {
                using (var d = new DarkInput("Rename look", "A new name for it.", name, "Rename", s))
                {
                    if (d.ShowDialog(this) != DialogResult.OK || d.Value.Trim().Length == 0 || d.Value.Trim() == name) return;
                    RenameLook(name, d.Value);
                }
            }, s);
            m.Item("Save over", () => SaveLook(name), s);
            m.Item("Delete", () => { OsuSettings.Load().Remove("look." + name); BuildLookPills(); }, s);
            return m;
        }

        void RenameLook(string name, string to)
        {
            to = to.Replace("=", " ").Trim();
            if (OsuSettings.BuiltInLooks.Contains(to, StringComparer.OrdinalIgnoreCase) || !OsuSettings.Load().RenameLook(name, to)) { OsuSay("That name is taken."); return; }
            if (osuLookPicked == name) osuLookPicked = to;
            BuildLookPills();
        }

        void SaveLookAsk()
        {
            using (var d = new DarkInput("Save look", "A name for these settings, such as Full UI.", "", "Save", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.Value.Trim().Length == 0) return;
                SaveLook(d.Value);
            }
        }

        void SaveLook(string name)
        {
            name = name.Replace("=", " ").Trim();
            if (OsuSettings.BuiltInLooks.Contains(name, StringComparer.OrdinalIgnoreCase)) { OsuSay("That name is taken."); return; }
            OsuSettings.Load(st.DownloadDir).SaveLook(name, OsuSettings.LookKeys);
            osuLookPicked = name;
            BuildLookPills();
        }

        public OsuHero OsuHeroForTest => osuHero;
        public void SaveLookForTest(string name) => SaveLook(name);
        public void RenameLookForTest(string name, string to) => RenameLook(name, to);
        public bool OsuPickedForTest => osuPicked;
        public string OsuHeroTitleForTest => osuHeroTitle?.Text;
        public void PickRowForTest(int row) => osuList.Clicked(osuList.Rows[row]);
        public void TickKeptForTest() => TickKept();
        public void ShowAllForTest() { osuAll = !osuAll; FillKept(); }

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
            osuPicked = true; osuHeroSays = "";
            osuTab = OsuReplaysTab;
            FillOsu();
            if (first == null) OsuSay("Only osu!standard replays can be rendered.");
        }

        OsuKept.Item ChosenKept() => osuReplay == null ? null : OsuKept.Get(osuReplay);
        static string VideoOf(OsuKept.Item k) => k != null && k.Video.Length > 0 && File.Exists(k.Video) ? k.Video : null;

        async void FindArt(OsuReplay r, string map)
        {
            try
            {
                osuArt?.Cancel();
                var cts = osuArt = new CancellationTokenSource();
                var shot = osuHero.Shot;
                var o = OsuSettings.Load();
                var found = await Task.Run(() => OsuArt.FindAsync(r, map, new[] { OsuPaths.ResolveSongsDir(o.OsuStableDir), OsuEngine.CachedSongsDir }, cts.Token, true));
                if (found != null && !cts.IsCancellationRequested && !shot.IsDisposed) shot.Show(found);
            }
            catch (Exception ex) { Log.Hidden(ex); }
        }

        void PlayOrPreview()
        {
            if (VideoOf(ChosenKept()) != null) OpenVideo();
            else ShowPreview(PreviewLengths[PreviewLength(OsuSettings.Load())].seconds);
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
            HeroSay("Uploading\u2026");
            string path = item.Path;
            try
            {
                string link = await Task.Run(() => OsuUpload.UploadVideoAsync(video, (text, pct) => OsuPost(() => { if (osuSharing == cts) HeroSay(text); }), cts.Token));
                OsuKept.Shared(path, link);
                CopyLink(link);
            }
            catch (OperationCanceledException) { OsuSay("Upload cancelled."); }
            catch (Exception ex) { Log.Crash(ex); OsuSay(ex.Message); }
            finally
            {
                osuSharing = null;
                cts.Dispose();
                HeroSay("");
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
            osuHeroSays = "";
            OsuSay(open ? "Rendering. It opens when it's done." : "Rendering.");
            TickKept();
            ShowHeroState();
        }

        async void ShowPreview(int seconds)
        {
            if (osuReplay == null || osuPreview != null) return;
            if (OsuHost.DanserBusy() || OsuEngine.IsBusy) { OsuSay("A render is running. Preview when it's done."); return; }
            if (!OsuReplay.TryParse(osuReplay, out var replay, out string bad) || !replay.IsStandard) { OsuSay(bad ?? "Only osu!standard replays can be rendered."); return; }
            var cts = osuPreview = new CancellationTokenSource();
            var shot = osuHero.Shot;
            HeroSay("Making a preview\u2026");
            try
            {
                var o = OsuSettings.Load(st.DownloadDir);
                string file = await Task.Run(() => OsuEngine.RenderAsync(replay, o, (text, pct) => OsuPost(() => { if (osuPreview == cts) HeroSay(text); }), cts, seconds));
                OsuArt.KeepShot(replay, file);   // the picture of the last preview stays with this replay
                if (!shot.IsDisposed) shot.Show(OsuArt.Have(replay) ?? file);
                OsuSay("Preview at " + seconds + " seconds.");
            }
            catch (Exception ex) { Log.Crash(ex); OsuSay(ex.Message); }
            finally
            {
                osuPreview = null;
                cts.Dispose();
                HeroSay("");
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
            ShowLooks();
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
            var all = OsuKept.List();
            var kept = all.Take(osuAll ? OsuRowsMost : OsuRowsShown).ToList();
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
                    row.Buttons.Add(("look", Glyphs.Info, "Show it on top"));
                }
                return row;
            }).ToList();
            osuList.SetRows(rows);
            osuList.Height = Math.Max(S(58), rows.Sum(x => osuList.RowHeight(x)));
            if (osuListRow != null)
            {
                osuListRow.Visible = all.Count > OsuRowsShown;
                osuListRow.Name = osuAll && all.Count > OsuRowsMost ? "The newest " + OsuRowsMost + " of " + all.Count : all.Count + " replays";
                osuAllBtn.Text = osuAll ? "Show fewer" : "Show all"; osuAllBtn.Invalidate();
            }
        }

        // the window's timer: a new export, or a render that moved on, shows without rebuilding the rest of the page
        void TickKept()
        {
            if (page != OsuPage || osuList == null || osuList.IsDisposed) return;
            if (KeptStamp(Renders()) == osuListStamp) return;
            bool busy = OsuBusy();   // as it was: a render that just ended keeps its card
            FillKept();
            var newest = osuPicked || busy ? null : OsuKept.List().FirstOrDefault()?.Path;
            if (newest != null && (osuReplay == null || !Paths.Same(newest, OsuKept.Get(osuReplay)?.Path ?? osuReplay))) { osuReplay = newest; osuHeroSays = ""; ShowChosen(); }
            else ShowHeroState();
        }

        void OnKeptAct(RowItem row, string act)
        {
            if (!(row.Tag is OsuKept.Item k)) return;
            string video = VideoOf(k);
            if (act == "open" && video != null) { if (!forTest) OpenPath(video); return; }
            if (act == "show" && video != null) { if (!forTest) ShowInFolder(video); return; }
            if (act == "look") { PickReplay(k.Path, true); return; }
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
            m.Item("Show on top", () => OnKeptAct(row, "look"), s);
            if (video != null)
            {
                m.Item("Open the video", () => OnKeptAct(row, "open"), s);
                m.Item("Copy video", () => CopyFile(video), s);
                m.Item("Show in folder", () => OnKeptAct(row, "show"), s);
                m.StarItem(new[] { video }, s);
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
