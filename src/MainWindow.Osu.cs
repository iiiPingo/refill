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
    // The osu! page (only with osu mode on): pick a replay, set how it looks, see one frame of it, render it.
    partial class MainWindow
    {
        const int OsuPage = 11;
        Panel osuPage; Label osuSub; PictureBox osuShot; FlatBtn osuSkinBtn, osuPreviewBtn, osuRenderBtn;
        string osuReplay;
        bool osuOn;
        CancellationTokenSource osuPreview;

        // the keys a saved look holds (not where osu! is, or how maps are imported)
        static readonly string[] LookKeys = new[] { "osuskin", "osuquality", "osudim", "osupp", "osuhiterror", "osustoryboard", "bgvideo", "blur", "fps", "cursor.skin", "cursor.size", "cursor.trail", "cursor.glow" }
            .Concat(OsuSettings.Hud.Select(h => "hud." + h.key)).ToArray();

        void BuildOsu()
        {
            osuOn = OsuSettings.Load().On;
            var p = NewPage("osu!", "Pick a replay, set the look, render it.", out osuSub);
            osuPage = p;
            Slim(p);
            FillOsu();
        }

        void FillOsu()
        {
            var p = osuPage;
            foreach (var c in p.Controls.Cast<Control>().Skip(2).ToList()) { p.Controls.Remove(c); c.Dispose(); }
            p.AutoScrollPosition = Point.Empty;
            var o = OsuSettings.Load(st.DownloadDir);
            int w = Math.Max(S(480), p.Width - S(14)), y = S(72), field = S(150);

            Label Say(string text, int x, int top, int width, Font f, Color c)
            {
                var l = new SLabel { Text = text, Font = f, ForeColor = c, Location = new Point(x, top), Size = new Size(width, S(32)), BackColor = Theme.Bg, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
                p.Controls.Add(l);
                return l;
            }
            FlatBtn Button(string text, int x, int top, int width, Action act, bool primary = false)
            {
                var b = new FlatBtn(text, s, primary) { Location = new Point(x, top), Width = width };
                b.Click += (s2, e) => { try { act(); } catch (Exception ex) { Log.Crash(ex); osuSub.Text = ex.Message; } };
                p.Controls.Add(b);
                return b;
            }
            void Pick(string name, string key, string[] shown, string[] values, string fallback)
            {
                Say(name, 0, y, field, fBody, Theme.Text);
                var seg = new Segmented(s, shown) { Location = new Point(field, y - S(2)) };
                seg.Index = Math.Max(0, Array.IndexOf(values, o.Get(key, fallback)));
                seg.Picked += i => OsuSettings.Load().Set(key, values[i]);
                p.Controls.Add(seg);
                y += S(46);
            }
            int column = 0;
            void Switch(string name, string key, bool fallback)
            {
                var t = new Toggle(name, s) { Location = new Point(column * (w / 2), y), Width = w / 2 - S(12), Height = S(40) };
                t.On = o.Flag(key, fallback);
                t.Changed += () => OsuSettings.Load().Set(key, t.On);
                p.Controls.Add(t);
                if (++column == 2) { column = 0; y += S(44); }
            }
            void EndSwitches() { if (column != 0) { column = 0; y += S(44); } }
            void Title(string text) { y += S(10); Say(text, 0, y, w, fH2, Theme.Text); y += S(40); }

            Say("Your replays", 0, y, w, fH2, Theme.Text); y += S(40);
            BuildKeptList(p, y, w); y = osuList.Bottom + S(10);
            if (!forTest)
            {
                string lazer = OsuPaths.DetectLazerRoot(o.OsuLazerDir), stable = OsuPaths.DetectStableRoot(o.OsuStableDir);
                Task.Run(() => OsuKept.Scan(new[] { OsuPaths.LazerExportsDir(lazer), OsuPaths.StableReplaysDir(stable) }));   // the watcher may have been off
            }

            Title("One replay");
            if (osuReplay == null || !File.Exists(osuReplay)) osuReplay = NewestReplay(o);
            Say(ReplayLine(), 0, y, w, fBody, Theme.Text); y += S(38);
            osuRenderBtn = Button("Render", 0, y, S(100), RenderReplay, true);
            Button("Newest", S(108), y, S(90), () => { osuReplay = null; FillOsu(); });
            Button("Browse…", S(206), y, S(100), () =>
            {
                using (var d = new OpenFileDialog { Title = "Pick an osu! replay", Filter = "osu! replay (*.osr)|*.osr", CheckFileExists = true })
                {
                    if (osuReplay != null) d.InitialDirectory = Path.GetDirectoryName(osuReplay);
                    if (d.ShowDialog(this) == DialogResult.OK) { osuReplay = d.FileName; FillOsu(); }
                }
            });
            y += S(48);

            int shotW = Math.Min(w, S(480));
            osuShot = new PictureBox { Location = new Point(0, y), Size = new Size(shotW, shotW * 9 / 16), BackColor = Theme.Card, SizeMode = PictureBoxSizeMode.Zoom };
            p.Controls.Add(osuShot);
            y += osuShot.Height + S(10);
            var moment = new Segmented(s, "10 s", "30 s", "1 min", "2 min") { Location = new Point(S(148), y - S(2)), Index = 1 };
            osuPreviewBtn = Button("Preview", 0, y, S(130), () => ShowPreview(new[] { 10, 30, 60, 120 }[moment.Index]));
            p.Controls.Add(moment);
            y += S(48);

            Title("Look");
            Say("Skin", 0, y, field, fBody, Theme.Text);
            osuSkinBtn = Button(o.OsuSkin, field, y, Math.Min(S(330), w - field), PickSkin);
            y += S(46);
            Pick("Quality", "osuquality", new[] { "1080p", "720p", "Discord size" }, new[] { "1080p60", "720p60", "compact" }, "1080p60");
            Pick("Frames", "fps", new[] { "60", "120" }, new[] { "60", "120" }, "60");
            Say("Background dim", 0, y, field, fBody, Theme.Text);
            var dim = new Slider(s, o.OsuDim / 100f) { Location = new Point(field - S(16), y), Width = S(280) };
            dim.Set += v => OsuSettings.Load().Set("osudim", ((int)Math.Round(v * 100)).ToString());
            p.Controls.Add(dim);
            y += S(46);
            Switch("Storyboard", "osustoryboard", false); Switch("Background video", "bgvideo", false); Switch("Motion blur", "blur", false);
            EndSwitches();

            Title("Cursor");
            Switch("Use the skin's cursor", "cursor.skin", true); Switch("Trail glow (default cursor)", "cursor.glow", true);
            EndSwitches();
            Pick("Size", "cursor.size", new[] { "75%", "100%", "125%", "150%" }, new[] { "75", "100", "125", "150" }, "100");
            Pick("Trail", "cursor.trail", new[] { "Off", "Short", "Normal", "Long" }, new[] { "off", "short", "normal", "long" }, "normal");

            Title("On screen");
            Switch("pp counter", "osupp", true); Switch("Hit error bar", "osuhiterror", true);
            foreach (var h in OsuSettings.Hud) Switch(h.name, "hud." + h.key, h.key != "aim");
            EndSwitches();

            Title("Saved looks");
            foreach (var name in o.Looks())
            {
                string n = name;
                Say(n, 0, y, field + S(80), fBody, Theme.Text);
                Button("Use", field + S(90), y, S(70), () => { OsuSettings.Load(st.DownloadDir).UseLook(n, LookKeys); FillOsu(); });
                Button("Delete", field + S(168), y, S(80), () => { OsuSettings.Load().Remove("look." + n); FillOsu(); });
                y += S(40);
            }
            Button("Save this look…", 0, y, S(160), () =>
            {
                using (var d = new DarkInput("Save look", "A name for these settings, such as Clean or Full UI.", "", "Save", s))
                {
                    if (d.ShowDialog(this) != DialogResult.OK || d.Value.Length == 0) return;
                    OsuSettings.Load(st.DownloadDir).SaveLook(d.Value.Replace("=", " "), LookKeys);
                    FillOsu();
                }
            });
            y += S(60);
            p.Controls.Add(new SPanel { Location = new Point(0, y), Size = new Size(1, 1), BackColor = Theme.Bg });
        }

        static string NewestReplay(OsuSettings o)
        {
            try
            {
                return OsuPaths.FindNewestReplay(OsuSource.Both, OsuPaths.DetectStableRoot(o.OsuStableDir), OsuPaths.DetectLazerRoot(o.OsuLazerDir), out _);
            }
            catch (Exception ex) { Log.Hidden(ex); return null; }
        }

        string ReplayLine()
        {
            if (osuReplay == null) return "No replay yet. Export one in osu! (F2 on the results screen) or pick a file.";
            if (!OsuReplay.TryParse(osuReplay, out var r, out string bad)) return bad;
            return r.PlayerName + " · " + r.Accuracy.ToString("0.00") + "% · " + r.MaxCombo + "x · " + r.ModsText + " · " + Path.GetFileNameWithoutExtension(osuReplay);
        }

        void RenderReplay()
        {
            if (osuReplay == null) return;
            OsuQueue.AddRender(st, OsuKept.Add(osuReplay, true) ?? osuReplay);
            ShowPage(PDownloads);
        }

        async void ShowPreview(int seconds)
        {
            if (osuReplay == null || osuPreview != null) return;
            if (OsuHost.DanserBusy() || OsuEngine.IsBusy) { osuSub.Text = "A render is running. Preview when it's done."; return; }
            if (!OsuReplay.TryParse(osuReplay, out var replay, out string bad) || !replay.IsStandard) { osuSub.Text = bad ?? "Only osu!standard replays can be rendered."; return; }
            var cts = osuPreview = new CancellationTokenSource();
            var label = osuSub; var shot = osuShot; var btn = osuPreviewBtn;
            btn.Enabled = false;
            try
            {
                var o = OsuSettings.Load(st.DownloadDir);
                string file = await Task.Run(() => OsuEngine.RenderAsync(replay, o, (text, pct) =>
                {
                    if (!label.IsDisposed && label.IsHandleCreated) label.BeginInvoke((Action)(() => label.Text = text));
                }, cts, seconds));
                if (shot.IsDisposed) return;
                using (var from = new MemoryStream(File.ReadAllBytes(file)))
                using (var img = Image.FromStream(from)) shot.Image = new Bitmap(img);
                label.Text = "Preview at " + seconds + " seconds.";
            }
            catch (Exception ex)
            {
                Log.Crash(ex);
                if (!label.IsDisposed) label.Text = ex.Message;
            }
            finally
            {
                osuPreview = null;
                cts.Dispose();
                if (!btn.IsDisposed) btn.Enabled = true;
            }
        }

        void PickSkin()
        {
            var o = OsuSettings.Load();
            var menu = new ContextMenuStrip();
            var names = new List<string> { "Default" };
            names.AddRange(OsuPaths.ListSkins(OsuPaths.DetectStableRoot(o.OsuStableDir), OsuEngine.CachedSkinsDir, OsuPaths.DetectLazerRoot(o.OsuLazerDir))
                .Where(n => !n.Equals("Default", StringComparison.OrdinalIgnoreCase)));
            foreach (var name in names)
            {
                string n = name;
                menu.Items.Add(new ToolStripMenuItem(n.Replace("&", "&&"), null, (s2, e) =>
                {
                    OsuSettings.Load().Set("osuskin", n);
                    osuSkinBtn.Text = n; osuSkinBtn.Invalidate();
                }) { Checked = n.Equals(o.OsuSkin, StringComparison.OrdinalIgnoreCase) });
            }
            KitMenu.Open(menu, osuSkinBtn.PointToScreen(new Point(0, osuSkinBtn.Height)));
        }

        // from the window's timer and when Refill is asked to show: the page comes and goes with osu mode,
        // and a popup's "Edit look" lands on its replay
        void TakeOsu()
        {
            bool on = OsuSettings.Load().On;
            if (on != osuOn) { osuOn = on; if (!on && page == OsuPage) ShowPage(0); Invalidate(); }
            TickKept();
            string replay = OsuOpen.Take();
            if (replay == null || !osuOn || !SetUp) return;
            osuReplay = replay;
            FillOsu();
            ShowPage(OsuPage);
        }
    }
}
