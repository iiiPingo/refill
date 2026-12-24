using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // The Practice tab: pick a map, change its speed and difficulty, make the new difficulty. Ported from Pour's BeatSnap
    // tab (itself built on ISdook's osu!beatsnap and FunOrange's osu-trainer). It needs a small add-on, downloaded only
    // when Install is pressed; Pour's copy is used when it is there.
    partial class MainWindow
    {
        readonly BsEditor bsEd = new BsEditor();
        List<BsDiff> bsDiffs = new List<BsDiff>();
        string bsDir, bsMsg, bsFail, bsStatus = "";
        bool bsInit, bsLoading, bsBusy, bsInstalling, bsTriedLatest, bsSetting, bsHooked;
        int bsLoadId, bsStarId, bsOldStarId;
        double bsOldStars, bsNewStars;
        BsResult bsResult;
        BsWatcher bsWatch;
        BsClient bsSource;          // where the map lives: osu! stable's Songs folder, or a file
        CancellationTokenSource bsCts, bsLife, bsInstallCts;
        System.Windows.Forms.Timer bsStarTimer;

        PageRow bsMapRow, bsGameRow, bsBpmRow, bsMakeRow, bsDoneRow;
        FlatBtn bsBpmBtn, bsBpmLock, bsMake, bsReset, bsOpenOsz, bsFolder;
        readonly List<Action> bsRefreshers = new List<Action>();

        const string BsRepo = "https://github.com/ISdook/osu-beatsnap";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        string BsSongs => OsuPaths.ResolveSongsDir(OsuSettings.Load().OsuStableDir);
        bool BsOnScreen => !IsDisposed && SetUp && page == OsuPage && osuTab == OsuPracticeTab && Visible && WindowState != FormWindowState.Minimized;

        // ------------------------------------------------------------ following osu!, only while the tab is on screen
        void BsStart()
        {
            if (forTest || bsLife != null || !BsOnScreen || !BsAddon.Installed) return;
            BsHook();
            bsLife = new CancellationTokenSource();
            var watch = new BsWatcher(exe => exe != null ? OsuInstalls.SongsDir(Path.GetDirectoryName(exe)) : BsSongs);
            watch.Selected += path => OsuPost(() => { if (bsWatch == watch) BsSelectedInGame(path); });
            watch.LinkChanged += () => OsuPost(() => { if (bsWatch == watch) BsLinkChanged(); });
            watch.Paused = bsBusy;
            bsWatch = watch;
            watch.Start();
            if (bsEd.Ready) { BsRateDiffs(bsDir); BsStars(true); BsStars(false); }
        }

        // closing the window ends the looking and anything it started
        void BsHook()
        {
            if (bsHooked) return;
            bsHooked = true;
            FormClosed += (o, e) => { BsStop(); bsCts?.Cancel(); BsProcs.KillAll(); };
            Disposed += (o, e) => { BsStop(); bsCts?.Cancel(); bsStarTimer?.Dispose(); };
        }

        // a map being made carries on; only the looking stops
        void BsStop()
        {
            if (bsLife == null && bsWatch == null) return;
            bsLife?.Cancel();
            bsLife = null;
            bsStarTimer?.Stop();
            var watch = bsWatch;
            bsWatch = null;
            if (watch != null) Task.Run(() => watch.Dispose());
        }

        void BsSelectedInGame(string path)
        {
            if (bsBusy || !BsOnScreen) return;
            if (bsEd.Ready && string.Equals(Path.GetFullPath(path), bsEd.Original.Filename, StringComparison.OrdinalIgnoreCase)) return;
            BsOpen(path, BsClient.Stable);
        }

        void BsLinkChanged()
        {
            if (bsWatch == null) return;
            if (bsWatch.Link == BsLink.Waiting && !bsEd.Ready && !bsLoading && !bsTriedLatest) { bsTriedLatest = true; BsLatest(); }
            if (bsGameRow != null) bsGameRow.Note = BsGameNote();
        }

        string BsGameNote()
        {
            var link = bsWatch?.Link ?? BsLink.Waiting;
            return link == BsLink.Stable ? "Stable is open: the map picked in song select appears here"
                : link == BsLink.Lazer ? "Lazer is open: export a map (File, Export, For compatibility) and drop it here"
                : link == BsLink.StableError ? "osu! can't be read (running as administrator?). Browse or drop a map"
                : "Start osu! stable and pick a map there, or browse, or drop a map here";
        }

        // ------------------------------------------------------------ the tab
        void BuildOsuPractice(Panel body)
        {
            if (!bsInit) { bsInit = true; BsStore.Load(bsEd); }
            var k = NewOsuKit(body);
            bsRefreshers.Clear();
            bsMapRow = bsGameRow = bsBpmRow = bsMakeRow = bsDoneRow = null;
            bsMake = null;

            if (!BsAddon.Installed)
            {
                k.Section("Practice maps");
                k.Row("Practice add-on", "Makes a copy of a map at another speed or difficulty. " + BsAddon.SizeText + " from its authors' own releases",
                    OsuButton(k, bsInstalling ? "Cancel" : "Install", BsInstall, true));
                BsCredit(k, false);
                k.Done();
                return;
            }

            k.Section("Map");
            var controls = new List<Control>();
            if (bsEd.Ready && bsDiffs.Count > 1) controls.Add(OsuButton(k, "Difficulty…", BsDiffMenu));
            controls.Add(OsuButton(k, "Browse…", BsBrowseMenu));
            bsMapRow = k.Row("Pick a beatmap", "", controls.ToArray());
            bsGameRow = k.Row("From osu!", BsGameNote());

            if (bsEd.Ready)
            {
                BsMap o = bsEd.Original;
                bool std = bsEd.New.StdOrCatch;

                k.Section("Speed");
                BsValue(k, "Rate", () => "Was 1.00x", 10, 500, () => (int)Math.Round(bsEd.Rate * 100m), v => bsEd.SetRate(v / 100m),
                    () => bsEd.Rate.ToString("0.0#", Inv) + "x", () => BsType("Rate, 0.1 to 5", bsEd.Rate.ToString("0.0#", Inv), BsTypeRate), null, null);
                bsBpmBtn = OsuButton(k, "0", () => BsType("New BPM", bsEd.New.Bpms.Bpm.ToString("0", Inv), BsTypeBpm));
                bsBpmLock = OsuButton(k, "Lock", () => { bsEd.LockBpm(!bsEd.BpmLocked); BsChanged(); });
                bsBpmRow = k.Row("BPM", "", bsBpmBtn, bsBpmLock);

                k.Section("Difficulty");
                BsValue(k, "HP", () => "Was " + Dp(o.HP), 0, 100, () => (int)Math.Round(bsEd.New.HP * 10), v => bsEd.SetHP(v / 10m),
                    () => Dp(bsEd.New.HP), () => BsType("HP, 0 to 10", Dp(bsEd.New.HP), t => BsTypeDiff(t, 10, bsEd.SetHP)), () => bsEd.HpLocked, v => bsEd.LockHP(v));
                if (std) BsValue(k, "CS", () => "Was " + Dp(o.CS), 0, Math.Max(100, (int)Math.Ceiling(bsEd.New.CS * 10)), () => (int)Math.Round(bsEd.New.CS * 10), v => bsEd.SetCS(v / 10m),
                    () => Dp(bsEd.New.CS), () => BsType("CS, 0 to 10", Dp(bsEd.New.CS), t => BsTypeDiff(t, 10, bsEd.SetCS)), () => bsEd.CsLocked, v => bsEd.LockCS(v));
                if (std) BsValue(k, "AR", () => bsEd.ScaleAR && !bsEd.ArLocked && bsEd.Rate != 1m ? "Follows the rate" : "Was " + Dp(o.AR), 0, 110, () => (int)Math.Round(bsEd.New.AR * 10), v => bsEd.SetAR(v / 10m),
                    () => Dp(bsEd.New.AR), () => BsType("AR, 0 to 11", Dp(bsEd.New.AR), t => BsTypeDiff(t, 11, bsEd.SetAR)), () => bsEd.ArLocked, v => bsEd.LockAR(v));
                BsValue(k, "OD", () => bsEd.ScaleOD && !bsEd.OdLocked && bsEd.Rate != 1m ? "Follows the rate" : "Was " + Dp(o.OD), 0, 110, () => (int)Math.Round(bsEd.New.OD * 10), v => bsEd.SetOD(v / 10m),
                    () => Dp(bsEd.New.OD), () => BsType("OD, 0 to 11", Dp(bsEd.New.OD), t => BsTypeDiff(t, 11, bsEd.SetOD)), () => bsEd.OdLocked, v => bsEd.LockOD(v));

                k.Section("Options");
                if (std) BsOption(k, "Scale AR with rate", "AR follows the rate like DoubleTime does", () => bsEd.ScaleAR, v => bsEd.SetScaleAR(v));
                BsOption(k, "Scale OD with rate", "OD follows the rate like DoubleTime does", () => bsEd.ScaleOD, v => bsEd.SetScaleOD(v));
                if (std) BsOption(k, "Hard Rock circle size", "Circle size times 1.3", () => bsEd.HardRock, v => bsEd.SetHardRock(v));
                BsOption(k, "No spinners", null, () => bsEd.NoSpin, v => bsEd.NoSpin = v);
                BsOption(k, "Change pitch", "The pitch follows the speed, like Nightcore", () => bsEd.Pitch, v => bsEd.Pitch = v);
                BsOption(k, "High quality audio", "Slower, bigger audio file", () => bsEd.Hq, v => bsEd.Hq = v);

                k.Section("Presets");
                for (int i = 0; i < bsEd.Profiles.Length; i++)
                {
                    int n = i;
                    PageRow row = null;
                    row = k.Row(bsEd.Profiles[n].Name, BsSummary(bsEd.Profiles[n]),
                        OsuButton(k, "Use", () => { if (!bsBusy) { bsEd.LoadProfile(n); BsChanged(); } }),
                        OsuButton(k, "Save", () => { bsEd.SaveProfile(n); BsStore.Save(bsEd); row.Note = BsSummary(bsEd.Profiles[n]); }),
                        OsuButton(k, "Rename", () => BsType("Rename preset", bsEd.Profiles[n].Name, t =>
                        {
                            t = t.Trim();
                            if (t.Length == 0) return;
                            bsEd.Profiles[n].Name = t.Length > 40 ? t.Substring(0, 40) : t;
                            BsStore.Save(bsEd);
                            row.Name = bsEd.Profiles[n].Name;
                        })));
                }

                k.Section("New difficulty");
                bsReset = OsuButton(k, "Reset", () => { if (!bsBusy) { bsEd.Reset(); BsChanged(); } });
                bsMake = OsuButton(k, "Create map", BsCreate, true);
                bsMakeRow = k.Row("", "", bsReset, bsMake);
                bsOpenOsz = OsuButton(k, "Open .osz", () => { if (bsResult?.OszPath is string z && !forTest) OpenPath(z); });
                bsFolder = OsuButton(k, "Show in folder", () => { if (bsResult != null && !forTest) ShowInFolder(bsResult.OszPath ?? bsResult.OsuPath); });
                bsDoneRow = k.Row("Made", "", bsOpenOsz, bsFolder);
            }
            BsCredit(k, true);
            BsRefresh();
            k.Done();
        }

        void BsCredit(PageKit k, bool installed)
        {
            k.Section(null);
            var controls = new List<Control> { OsuButton(k, "Open GitHub", () => { if (!forTest) OpenPath(BsRepo); }) };
            if (installed && !BsAddon.Borrowed) controls.Add(OsuButton(k, "Remove add-on", BsRemove));
            k.Row("Powered by ISdook/osu-beatsnap", installed && BsAddon.Borrowed ? "Using the add-on Pour installed" : "Map reader by Piotrekol (GPL-3.0), star rating by Francesco149", controls.ToArray());
        }

        // a row with a slider, its value (press to type one) and a lock
        void BsValue(PageKit k, string name, Func<string> note, int min, int max, Func<int> get, Action<int> set, Func<string> text, Action type, Func<bool> locked, Action<bool> setLock)
        {
            var slide = new Slider(s, 0) { Width = S(220) };
            var value = OsuButton(k, "0", () => { if (!bsBusy) type(); });
            value.Width = S(76);
            var controls = new List<Control> { slide, value };
            FlatBtn lockBtn = null;
            if (locked != null)
            {
                lockBtn = OsuButton(k, "Lock", () => { if (!bsBusy) { setLock(!locked()); BsChanged(); } });
                lockBtn.Width = S(96);
                controls.Add(lockBtn);
            }
            var row = k.Row(name, note(), controls.ToArray());
            int At() => (int)Math.Round(slide.Value * (max - min)) + min;
            slide.Moved += v => { if (bsBusy || bsSetting || At() == get()) return; set(At()); BsEdited(); };
            slide.Set += v => { BsStore.Save(bsEd); BsRefresh(); };
            bsRefreshers.Add(() =>
            {
                bsSetting = true;
                slide.Value = (get() - min) / (float)Math.Max(1, max - min);
                bsSetting = false;
                value.Text = text(); value.Invalidate();
                row.Note = note();
                if (lockBtn != null) { lockBtn.Text = locked() ? "Locked" : "Lock"; lockBtn.Invalidate(); }
            });
        }

        void BsOption(PageKit k, string name, string note, Func<bool> get, Action<bool> set)
        {
            var t = k.Switch(get(), v => { set(v); BsChanged(); });
            k.Row(name, note, t);
            bsRefreshers.Add(() => t.On = get());
        }

        // the values and the bottom rows, after anything changed
        void BsRefresh()
        {
            if (bsMapRow != null)
            {
                string title = "Pick a beatmap", sub = bsLoading ? "Opening…" : bsMsg ?? "Browse, or drop a map file or folder here";
                if (bsEd.Ready)
                {
                    var o = bsEd.Original;
                    title = o.Artist + " - " + o.Title;
                    sub = o.Version + " · by " + o.Creator;
                    if (o.Mode != BsMode.Osu) sub += " · " + BsModeName(o.Mode);
                    else if (bsOldStars > 0)
                        sub += " · " + bsOldStars.ToString("0.00", Inv) + (bsNewStars > 0 && Math.Abs(bsNewStars - bsOldStars) >= 0.005 ? " → " + bsNewStars.ToString("0.00", Inv) : "") + " stars";
                }
                else if (bsLoading) title = "Opening…";
                bsMapRow.Name = title; bsMapRow.Note = sub;
            }
            foreach (var r in bsRefreshers) r();
            if (!bsEd.Ready || bsMake == null) return;

            if (bsBpmRow != null)
            {
                var ob = bsEd.Original.OriginalBpms; var nb = bsEd.New.Bpms;
                string was = ob.Min == ob.Max ? ob.Bpm.ToString("0", Inv) : ob.Min.ToString("0", Inv) + "-" + ob.Max.ToString("0", Inv);
                bsBpmRow.Note = "Was " + was;
                bsBpmBtn.Text = (Math.Abs(nb.Min - nb.Max) < 0.5m ? nb.Bpm.ToString("0", Inv) : nb.Min.ToString("0", Inv) + "-" + nb.Max.ToString("0", Inv)) + " bpm";
                bsBpmBtn.Invalidate();
                bsBpmLock.Text = bsEd.BpmLocked ? "Locked" : "Lock"; bsBpmLock.Invalidate();
            }

            string problem = !bsEd.Different ? "Change the speed or a difficulty value first" : null;
            if (bsBusy) { bsMakeRow.Name = bsStatus; bsMakeRow.Note = "Press Cancel to stop"; }
            else if (bsFail != null) { bsMakeRow.Name = "Couldn't make it"; bsMakeRow.Note = bsFail; }
            else if (problem != null) { bsMakeRow.Name = "Nothing changed yet"; bsMakeRow.Note = problem; }
            else
            {
                bsMakeRow.Name = BsExport.Plan(bsEd).Version;
                bsMakeRow.Note = bsSource == BsClient.Stable ? "Saved in the map's folder. In osu! stable press F5 on song select" : "Makes a .osz you open in osu!";
            }
            bsMake.Text = bsBusy ? "Cancel" : "Create map";
            bsMake.Enabled = bsBusy || problem == null;
            bsMake.Invalidate();
            bsReset.Enabled = !bsBusy && bsEd.Different;

            bsDoneRow.Visible = bsResult != null;
            if (bsResult != null)
            {
                bsDoneRow.Name = "Made “" + bsResult.Name + "”";
                bsDoneRow.Note = bsResult.Standalone ? "Open the .osz to import it into osu!" : "In osu! stable, go to song select and press F5";
                if (bsOpenOsz.Visible != (bsResult.OszPath != null)) bsOpenOsz.Visible = bsResult.OszPath != null;
            }
        }

        static string Dp(decimal d) => d.ToString("0.#", Inv);
        static string BsModeName(BsMode m) => m == BsMode.Taiko ? "Taiko" : m == BsMode.Catch ? "Catch" : m == BsMode.Mania ? "Mania" : "osu!";

        static string BsSummary(BsProfile p)
        {
            var l = new List<string> { p.BpmLocked ? p.Bpm + " bpm" : p.Rate.ToString("0.0#", Inv) + "x" };
            if (p.HpLocked) l.Add("HP " + Dp(p.HP));
            if (p.CsLocked) l.Add("CS " + Dp(p.CS));
            if (p.ArLocked) l.Add("AR " + Dp(p.AR));
            if (p.OdLocked) l.Add("OD " + Dp(p.OD));
            if (p.HardRock) l.Add("HR");
            if (p.Pitch) l.Add("pitch");
            if (p.NoSpin) l.Add("no spin");
            return string.Join(" · ", l);
        }

        // anything about the next map changed; the stars follow a moment later
        void BsEdited()
        {
            if (bsBusy) return;
            bsResult = null;
            bsFail = null;
            if (bsStarTimer == null)
            {
                bsStarTimer = new System.Windows.Forms.Timer { Interval = 180 };
                bsStarTimer.Tick += (o, e) => { bsStarTimer.Stop(); BsStars(false); };
                BsHook();
            }
            bsStarTimer.Stop();
            bsStarTimer.Start();
            BsRefresh();
        }

        void BsChanged() { BsEdited(); BsStore.Save(bsEd); }

        void BsType(string title, string value, Action<string> done)
        {
            using (var d = new DarkInput(title, "", value, "OK", s))
                if (d.ShowDialog(this) == DialogResult.OK) done(d.Value);
        }

        static bool BsNumber(string text, out decimal d)
        {
            text = (text ?? "").Trim().TrimEnd('x', 'X', '%').Trim().Replace(',', '.');
            return decimal.TryParse(text, NumberStyles.Float, Inv, out d);
        }

        void BsTypeRate(string t)
        {
            if (!BsNumber(t, out decimal d)) return;
            if (t.Contains("%")) d /= 100m;
            if (bsEd.SetRate(Math.Round(d, 3))) BsChanged();
        }

        void BsTypeBpm(string t) { if (BsNumber(t, out decimal d) && bsEd.SetBpm((int)Math.Round(d))) BsChanged(); }

        void BsTypeDiff(string t, decimal max, Action<decimal> set)
        {
            if (!BsNumber(t, out decimal d)) return;
            set(Math.Round(BsMath.Clamp(d, 0m, max), 1));
            BsChanged();
        }

        // ------------------------------------------------------------ opening a map
        internal static string BsDroppable(string[] files)
        {
            foreach (var f in files ?? new string[0])
            {
                try
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (Directory.Exists(f) ? Directory.EnumerateFiles(f, "*.osu").Any() : (ext == ".osu" || ext == ".osz" || ext == ".olz") && File.Exists(f)) return f;
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            return null;
        }

        void BsBrowseMenu()
        {
            var m = Menus.Make(s);
            m.Item("Latest map in Songs", BsLatest, s);
            m.Item("Browse for a map file…", () =>
            {
                using (var d = new OpenFileDialog { Title = "Pick an osu! beatmap", Filter = "osu! beatmap (*.osu;*.osz;*.olz)|*.osu;*.osz;*.olz", CheckFileExists = true })
                {
                    if (BsSongs is string songs) d.InitialDirectory = songs;
                    if (d.ShowDialog(this) == DialogResult.OK) BsOpen(d.FileName);
                }
            }, s);
            m.Item("Browse map folder…", () => { if (FolderPicker.Pick(this, "Pick one beatmap folder", BsSongs ?? Paths.Downloads) is string f) BsOpen(f); }, s);
            m.Pop();
        }

        void BsDiffMenu()
        {
            string cur = bsEd.Original?.Filename ?? "";
            var m = Menus.Make(s);
            foreach (var diff in bsDiffs)
            {
                var d = diff;
                bool on = string.Equals(Path.GetFullPath(d.Path), cur, StringComparison.OrdinalIgnoreCase);
                m.Item((on ? "•  " : "     ") + d.Version.Replace("&", "&&") + "    " + (d.Stars > 0 ? d.Stars.ToString("0.00", Inv) + " ★" : d.Generated ? "made here" : BsModeName(d.Mode)), () => BsOpen(d.Path), s);
            }
            m.Pop();
        }

        async void BsLatest()
        {
            try
            {
                string songs = BsSongs;
                bsLoading = true;
                BsRefresh();
                string path = await Task.Run(() => BsLoader.Latest(songs));
                bsLoading = false;
                if (IsDisposed) return;
                if (path != null) BsOpen(path);
                else { bsMsg = songs == null ? "No Songs folder found. Browse for a map" : "No maps in the Songs folder yet"; BsRefresh(); }
            }
            catch (Exception ex) { bsLoading = false; Log.Crash(ex); }
        }

        async void BsOpen(string path, BsClient client = BsClient.None)
        {
            if (bsBusy) return;
            int id = ++bsLoadId;
            bsLoading = true;
            bsMsg = null;
            BsRefresh();
            try
            {
                var res = await Task.Run(() => BsLoader.Resolve(path));
                if (id != bsLoadId || IsDisposed) return;
                BsTake(res, client);
            }
            catch (Exception ex) { Log.Crash(ex); bsMsg = ex.Message; BsRefresh(); }
            finally { if (id == bsLoadId) bsLoading = false; }
        }

        void BsTake(BsLoaded res, BsClient client)
        {
            bsLoading = false;
            string err = res.Map == null ? res.Error ?? "Couldn't open that" : bsEd.Load(res.Map);
            if (err != null)
            {
                // the map that was loaded (and what was set on it) stays
                if (bsEd.Ready) bsFail = err; else bsMsg = err;
                BsRefresh();
                return;
            }
            bsDir = res.Dir;
            bsSource = client != BsClient.None ? client : BsExport.Inside(res.Dir, BsSongs) ? BsClient.Stable : BsClient.None;
            bsDiffs = res.Diffs;
            bsMsg = null; bsResult = null; bsFail = null;
            bsOldStars = bsNewStars = 0;
            if (osuTab == OsuPracticeTab) FillOsu();
            BsRateDiffs(res.Dir);
            BsStars(true);
            BsStars(false);
        }

        // tests: what opening a file does, without the threads
        public void BsOpenForTest(string path) => BsTake(BsLoader.Resolve(path), BsClient.None);
        public string BsMapForTest => bsEd.Ready ? bsEd.Original.Title : null;

        async void BsRateDiffs(string dir)
        {
            try
            {
                if (bsLife == null) return;
                var life = bsLife.Token;
                var before = bsDiffs;
                var list = before.ToList();
                var rated = await Task.Run(() => BsLoader.Rate(list, life));
                if (IsDisposed || life.IsCancellationRequested || dir != bsDir || !ReferenceEquals(bsDiffs, before)) return;
                bsDiffs = rated;
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        async void BsStars(bool original)
        {
            try
            {
                if (!bsEd.Ready || bsLife == null) return;
                var life = bsLife.Token;
                int id = original ? ++bsOldStarId : ++bsStarId;
                var map = original ? bsEd.Original : bsEd.New.Clone();
                double stars = await Task.Run(() => BsOppai.Stars(map, life));
                if (id != (original ? bsOldStarId : bsStarId) || IsDisposed || !bsEd.Ready) return;
                if (original) bsOldStars = stars; else bsNewStars = stars;
                if (osuTab == OsuPracticeTab) BsRefresh();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // ------------------------------------------------------------ the add-on
        async void BsInstall()
        {
            if (bsInstalling) { bsInstallCts?.Cancel(); return; }
            if (forTest) return;
            var cts = bsInstallCts = new CancellationTokenSource();
            bsInstalling = true;
            FillOsu();
            try
            {
                await Task.Run(() => BsAddon.InstallAsync(text => OsuPost(() => OsuSay(text)), cts.Token));
                OsuSay("Practice is ready.");
            }
            catch (OperationCanceledException) { OsuSay("Install cancelled."); }
            catch (Exception ex) { Log.Crash(ex); OsuSay("Couldn't install it: " + ex.Message); }
            finally
            {
                bsInstalling = false;
                cts.Dispose();
                if (!IsDisposed && osuTab == OsuPracticeTab) { string said = osuSub.Text; FillOsu(); OsuSay(said); BsStart(); }
            }
        }

        void BsRemove()
        {
            if (bsBusy) return;
            using (var d = new DarkConfirm("Remove the practice add-on?", "Takes the downloaded files away. Your presets and the maps you made stay.", "Remove", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            BsStop();
            string bad = BsAddon.Uninstall();
            FillOsu();
            OsuSay(bad ?? "Add-on removed.");
        }

        // ------------------------------------------------------------ making the map
        async void BsCreate()
        {
            if (bsBusy) { bsCts?.Cancel(); bsStatus = "Cancelling…"; BsRefresh(); return; }
            if (!bsEd.Ready || !bsEd.Different) return;
            var ed = bsEd.Snapshot();
            string dir = bsDir, oszDir = Path.Combine(OsuPaths.OsuOutputDir(st.DownloadDir), "practice");
            // a map from the running game is in that game's own Songs folder, wherever it is
            string songs = bsSource == BsClient.Stable ? Path.GetDirectoryName(dir.TrimEnd('\\', '/')) : BsSongs;
            if (BsExport.Plan(ed).NeedsAudio && !OsuHost.FfmpegReady)
            {
                GetEngineThen(EnginePacks.Get("media"), BsCreate);
                return;
            }
            var cts = bsCts = new CancellationTokenSource();
            bsBusy = true;
            bsResult = null; bsFail = null;
            bsStatus = "Starting…";
            if (bsWatch != null) bsWatch.Paused = true;
            BsRefresh();
            try
            {
                string ffmpeg = Path.Combine(OsuHost.FfmpegDir, "ffmpeg.exe");
                Action<string, double> report = (text, pct) => OsuPost(() => { if (bsBusy && bsMakeRow != null) { bsStatus = text; bsMakeRow.Name = text; } });
                bsResult = await Task.Run(() => BsExport.Run(ed, dir, songs, oszDir, ffmpeg, report, cts.Token));
            }
            catch (OperationCanceledException) { bsFail = "Cancelled"; }
            catch (Exception ex) { Log.Crash(ex); bsFail = ex.Message; }
            finally
            {
                bsBusy = false;
                if (bsWatch != null) bsWatch.Paused = false;
                cts.Dispose();
                if (bsCts == cts) bsCts = null;
                if (!IsDisposed && osuTab == OsuPracticeTab) BsRefresh();
            }
        }
    }
}
