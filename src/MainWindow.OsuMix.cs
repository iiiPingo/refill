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
    // The osu! page's Skins tab: the skin mixer. The play area stays in sight on top; the picks, tweaks, presets and
    // backups scroll under it.
    partial class MainWindow
    {
        // what was picked outlives the page, which is built again when the text size changes
        readonly List<string> mixTargets = new List<string>();
        readonly Dictionary<MixPart, MixSlot> mixSlots = new Dictionary<MixPart, MixSlot>();
        readonly MixTweaks mixTweaks = new MixTweaks();
        bool mixTrailChosen, mixPickedTarget, mixBusy;
        readonly bool[] mixOpen = new bool[5];
        List<MixSkinEntry> mixLibrary = new List<MixSkinEntry>();
        List<MixPreset> mixPresets = new List<MixPreset>();
        List<MixResult> mixResults;
        CancellationTokenSource mixCts;
        string mixStatus, mixNameText = "";
        int mixLookId;
        MixSound mixSound;

        Panel mixRoot, mixScroll;
        MixWell mixWell;
        MixStage mixStage;
        SLabel mixSay;
        PageKit mixKit;
        Action mixSync;

        static readonly MixPart[] MixRows =
        {
            MixPart.CursorHead, MixPart.Trail, MixPart.Circles, MixPart.Sliders, MixPart.Numbers, MixPart.Extras,
            MixPart.Hitsounds, MixPart.MenuAudio, MixPart.Interface
        };

        static string MixNote(MixPart p) =>
            p == MixPart.CursorHead ? "The pointer itself" : p == MixPart.Trail ? "What follows it"
            : p == MixPart.Circles ? "With approach circles and combo colours" : p == MixPart.Sliders ? "Track, ball and ends"
            : p == MixPart.Numbers ? "The figures on the circles" : p == MixPart.Extras ? "300, 100, 50, miss, follow points"
            : p == MixPart.Hitsounds ? "Click a circle above to hear them" : p == MixPart.MenuAudio ? "Menus and clicks" : "Score, health bar, menus";

        string MixOskDir => OsuPaths.SkinsMadeDir(st.DownloadDir);
        static string MixFfmpeg => EnginePacks.Find(Eng.Ffmpeg);
        string MixStableDir => forTest ? null : OsuPaths.ResolveSkinsDir(OsuSettings.Load().OsuStableDir);
        string MixLazerDir => forTest ? MixLazerForTest : OsuPaths.DetectLazerRoot(OsuSettings.Load().OsuLazerDir);
        public string MixLazerForTest;
        // a replaced skin that lives in osu! stable isn't added to lazer unless he asks
        bool MixToLazer => MixLazerDir != null && OsuSettings.Load().Flag("mix.lazer", !MixInPlace || MixStableDir == null);

        // where a pick comes from, in the same words as the picker
        string MixFrom(string path)
        {
            var preset = mixPresets.FirstOrDefault(x => x.Dir.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (preset != null) return preset.FromPour ? "Pour preset" : "Preset";
            return (mixLibrary.FirstOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) ?? MixSkinEntry.From(path)).Badge;
        }
        internal void MixPickForTest(MixSkinEntry target, MixPart part, MixSkinEntry from)
        {
            mixLibrary = new List<MixSkinEntry> { target, from }; mixPickedTarget = true;
            mixTargets.Clear(); mixTargets.Add(target.Path); mixSlots[part] = new MixSlot(from.Path, from.Title); mixSync?.Invoke();
        }
        internal MixRequest MixAskForTest() => MixAsk();
        internal Control MixPageForTest => mixScroll;
        bool MixInPlace => OsuSettings.Load().Flag("mix.inplace", false);

        // the Skins tab calls this with its own empty panel
        void BuildOsuMix(Panel host)
        {
            mixRoot?.Dispose();
            var root = mixRoot = new SPanel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            var stage = mixStage = new MixStage { Back = Color.FromArgb(17, 17, 20), Corner = S(14), CornerColour = Theme.Bg };
            var sound = new MixSound();
            mixSound = sound;
            stage.Play = (files, gain) => MixPlay(sound, files, gain);
            root.Disposed += (o, e) => sound.Dispose();

            var before = new FlatBtn("Hold to see before", s) { Size = new Size(S(190), S(34)) };
            void Before(bool on) { stage.ShowBefore = on; stage.Invalidate(); }
            before.MouseDown += (o, e) => Before(true);
            before.MouseUp += (o, e) => Before(false);
            before.KeyDown += (o, e) => { if (e.KeyCode == Keys.Space) Before(true); };
            before.KeyUp += (o, e) => { if (e.KeyCode == Keys.Space) Before(false); };
            before.LostFocus += (o, e) => Before(false);
            var volume = new Slider(s, MixVolume / 100f) { Size = new Size(S(180), S(32)) };
            volume.Set += v => OsuSettings.Load().Set("mix.volume", ((int)Math.Round(v * 100)).ToString(CultureInfo.InvariantCulture));
            var volumeLabel = new SLabel { Text = "Volume", Font = fSmall, ForeColor = Theme.Sub, BackColor = Theme.Bg, TextAlign = ContentAlignment.MiddleRight, Size = new Size(S(70), S(34)) };
            var say = mixSay = new SLabel { Font = fSmall, ForeColor = Theme.Sub, BackColor = Theme.Bg, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false, Height = S(34) };

            var well = mixWell = new MixWell(s);
            var scroll = mixScroll = well.Content;

            void Lay()
            {
                int w = root.ClientSize.Width, h = root.ClientSize.Height, native = SystemInformation.VerticalScrollBarWidth;
                if (w < S(300) || h < S(200)) return;
                int col = Math.Min(w - native - S(2), S(PageKit.MaxColumn));
                int tall = Math.Max(S(190), Math.Min((int)(h * .44), S(440)));
                stage.SetBounds(0, 0, col, tall);
                int y = tall + S(8);
                before.SetBounds(0, y, S(190), S(34));
                volume.SetBounds(col - S(180), y + S(1), S(180), S(32));
                volumeLabel.SetBounds(volume.Left - S(74), y, S(72), S(34));
                say.SetBounds(before.Right + S(12), y, Math.Max(0, volumeLabel.Left - before.Right - S(20)), S(34));
                well.SetBounds(0, y + S(44), col + S(14), Math.Max(0, h - y - S(44)));
                mixKit?.Layout();
            }

            root.Controls.AddRange(new Control[] { stage, before, volumeLabel, volume, say, well });
            root.Resize += (o, e) => Lay();
            host.Controls.Add(root);

            // the tab's panel sits in a page that scrolls: it is made as tall as the page shows, so the play area
            // stays put and only what is under it scrolls
            if (host.Parent is Panel page && page.AutoScroll && bars.TryGetValue(page, out var bar))
            {
                Action<int> fit = room =>
                {
                    if (host.IsDisposed || room < S(100)) return;
                    int tall = Math.Max(S(520), room - (host.Top - page.AutoScrollPosition.Y) - S(8));
                    if (host.Height != tall) host.Height = tall;
                };
                bar.Fit = fit;
                root.Disposed += (o, e) => { if (bar.Fit == fit) bar.Fit = null; };
                fit(page.ClientSize.Height);
            }
            Lay();
            MixStore.CleanWork();
            OsuPaths.MadeSkinsDir = MixOskDir;
            FillMix();
            MixScan();
        }

        int MixVolume { get { var o = OsuSettings.Load(); return Math.Max(0, Math.Min(100, o.Number("mix.volume", o.OsuVolume))); } }

        void MixPlay(MixSound sound, List<MixFile> files, float gain)
        {
            int volume = MixVolume;
            string ffmpeg = MixFfmpeg;
            Task.Run(() =>
            {
                try
                {
                    var samples = MixSound.Blend(files.Select(f => MixSound.Decode(f, ffmpeg)), volume, gain);
                    if (samples != null) sound.Play(samples);
                    else if (ffmpeg == null) MixTell("Ogg and mp3 sounds need the Media engine (Settings, Convert).");
                }
                catch (Exception ex) { Log.Crash(ex); }
            });
        }

        void MixTell(string text)
        {
            var say = mixSay;
            if (say == null || say.IsDisposed) return;
            if (say.InvokeRequired) { try { say.BeginInvoke((Action)(() => MixTell(text))); } catch (InvalidOperationException ex) { Log.Hidden(ex); } return; }
            say.Text = text;
        }

        // ------------------------------------------------------------ the skins to pick from
        async void MixScan()
        {
            if (forTest) return;            // tests never walk the real skin folders
            try
            {
                var o = OsuSettings.Load();
                string made = MixOskDir;
                mixStamp = await Task.Run(() => MixStamp(o, made));
                var list = await Task.Run(() => MixSkinEntry.Scan(OsuPaths.DetectStableRoot(o.OsuStableDir), OsuEngine.CachedSkinsDir, OsuPaths.DetectLazerRoot(o.OsuLazerDir), made));
                if (IsDisposed) return;
                // files browsed to from elsewhere stay on the list
                list.AddRange(mixLibrary.Where(x => x.Kind == "File" && !list.Any(y => y.Path.Equals(x.Path, StringComparison.OrdinalIgnoreCase))));
                mixLibrary = list;
                if (!mixPickedTarget && mixTargets.Count == 0)
                {
                    // start on the skin used for renders
                    var mine = list.FirstOrDefault(x => x.Name.Equals(o.OsuSkin, StringComparison.OrdinalIgnoreCase));
                    if (mine != null) mixTargets.Add(mine.Path);
                }
                mixTargets.RemoveAll(p => !File.Exists(p) && !Directory.Exists(p));
                // not MixChanged: what a finished run says stays up
                mixSync?.Invoke();
                MixRefresh();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // back from osu! with a new export: it is on the list without opening the page again
        string mixStamp;
        static string MixStamp(OsuSettings o, string made) =>
            MixSkinEntry.Stamp(OsuPaths.ResolveSkinsDir(o.OsuStableDir), OsuEngine.CachedSkinsDir, OsuPaths.LazerExportsDir(OsuPaths.DetectLazerRoot(o.OsuLazerDir)), made);
        async void MixWindowBack()
        {
            if (forTest || mixBusy || mixStamp == null || page != OsuPage || osuTab != OsuSkinsTab) return;
            try
            {
                var o = OsuSettings.Load();
                string made = MixOskDir, now = await Task.Run(() => MixStamp(o, made));
                if (!IsDisposed && !mixBusy && now != mixStamp) MixScan();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        string MixName(string path) => mixLibrary.FirstOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase))?.Title
            ?? Path.GetFileNameWithoutExtension(path.TrimEnd('\\', '/'));

        // the trail goes with the cursor until it is chosen by itself
        Dictionary<MixPart, MixSlot> MixSlots()
        {
            var slots = new Dictionary<MixPart, MixSlot>(mixSlots);
            if (!mixTrailChosen && slots.TryGetValue(MixPart.CursorHead, out var head)) slots[MixPart.Trail] = head;
            return slots;
        }

        MixRequest MixAsk()
        {
            var o = OsuSettings.Load();
            bool inPlace = MixInPlace;
            string stable = MixStableDir;
            return new MixRequest
            {
                Targets = mixTargets.ToList(), Slots = MixSlots(), Tweaks = mixTweaks.Clone(), InPlace = inPlace,
                Name = mixTargets.Count == 1 ? mixNameText.Trim() : null,
                ToStable = !inPlace && stable != null && o.Flag("mix.stable", true),
                ToOsk = o.Flag("mix.osk", false) || MixToLazer || (!inPlace && (stable == null || !o.Flag("mix.stable", true))),
                StableSkinsDir = stable, OskDir = MixOskDir, FfmpegExe = MixFfmpeg
            };
        }

        void MixChanged()
        {
            if (!mixBusy) { mixResults = null; mixStatus = null; }
            mixSync?.Invoke();
            MixRefresh();
        }

        // ------------------------------------------------------------ the preview
        // trial: what the mouse rests on in the picker, shown without being chosen
        async void MixRefresh(string trialTarget = null, Dictionary<MixPart, MixSlot> trial = null)
        {
            var stage = mixStage;
            if (stage == null || stage.IsDisposed) return;
            int id = ++mixLookId;
            string target = trialTarget ?? mixTargets.FirstOrDefault();
            var slots = trial ?? MixSlots();
            var tweaks = mixTweaks.Clone();
            try
            {
                var made = await Task.Run(() =>
                {
                    string problem = null;
                    MixMap Open(string path)
                    {
                        try { return MixCache.Open(path); }
                        catch (Exception ex) { Log.Hidden(ex); problem = "Couldn't open " + Path.GetFileName(path) + ": " + ex.Message; return null; }
                    }
                    var own = (target == null ? null : Open(target)) ?? new MixMap { Ini = MixIni.New("Preview") };
                    var donors = new Dictionary<MixPart, MixMap>();
                    // the mouse has moved on: the skins still to unpack for this one are left alone
                    foreach (var slot in slots)
                        if (id != System.Threading.Volatile.Read(ref mixLookId)) return null;
                        else if (Open(slot.Value.Path) is MixMap m) donors[slot.Key] = m;
                    var mixed = MixLook.From(MixMap.Build(own, donors, tweaks));
                    var original = MixLook.From(MixMap.Build(own, null, null));
                    return Tuple.Create(mixed, original, problem);
                });
                if (id != mixLookId || stage.IsDisposed) return;
                stage.SetLooks(made.Item1, made.Item2);
                MixTell(made.Item3 ?? (target == null ? "Pick a skin to change. Plain shapes stand in for now."
                    : made.Item1.Plain.Count > 0 ? "Not in this skin, so drawn plain: " + string.Join(", ", made.Item1.Plain.Take(4)) : "Move the mouse over it, click the circles."));
                // decoded ahead, so the first click is as quick as the rest
                string ffmpeg = MixFfmpeg;
                var sounds = new[] { null, "clap", "whistle", "finish" }.SelectMany(made.Item1.HitSounds).ToList();
                await Task.Run(() => sounds.ForEach(f => MixSound.Decode(f, ffmpeg)));
            }
            catch (Exception ex) { Log.Crash(ex); MixTell(ex.Message); }
        }

        // ------------------------------------------------------------ the page under the play area
        void FillMix()
        {
            var p = mixScroll;
            if (p == null || p.IsDisposed) return;
            int at = mixWell.Value;
            p.SuspendLayout();
            mixSync = null;
            mixKit?.Dispose();
            mixKit = null;
            foreach (var c in p.Controls.Cast<Control>().ToList()) { p.Controls.Remove(c); c.Dispose(); }
            try { mixPresets = MixPreset.List(); } catch (Exception ex) { Log.Crash(ex); }
            var k = mixKit = new PageKit(p, s, 0);
            k.LaidOut += () => { if (!p.IsDisposed) p.Height = k.Bottom + S(24); };
            var syncs = new List<Action>();

            FlatBtn Chip(Action<FlatBtn> act, int width = 230)
            {
                FlatBtn b = null;
                b = k.Button("", () => act(b));
                b.Width = S(width);
                return b;
            }

            k.Section("Skin");
            var pick = Chip(MixPickTargets);
            var browse = k.Button("Browse…", null);
            browse.Click += (o, e) => MixBrowse(browse, path => { mixPickedTarget = true; if (!mixTargets.Contains(path)) mixTargets.Add(path); MixChanged(); });
            var skinRow = k.Row("Skin to change", "", pick, browse);
            syncs.Add(() =>
            {
                pick.Text = mixTargets.Count == 0 ? "Choose a skin" : mixTargets.Count == 1 ? MixShort(MixName(mixTargets[0])) : mixTargets.Count + " skins";
                skinRow.Note = mixTargets.Count > 1 ? MixShort(string.Join(", ", mixTargets.Select(MixName)), 80) : mixTargets.Count == 1 ? "From: " + MixFrom(mixTargets[0]) : "Tick several to change them together";
                pick.Enabled = browse.Enabled = !mixBusy;
                pick.Invalidate();
            });

            if (MixLazerDir != null) k.Row("A skin that's in osu! lazer", "Export it there first: Settings, Skin, Export. It then shows on these lists");

            k.Section("Mix in");
            foreach (var part in MixRows)
            {
                var one = part;
                var chip = Chip(b => MixPickPart(one, b));
                var controls = new List<Control> { chip };
                if (part == MixPart.Hitsounds || part == MixPart.MenuAudio)
                {
                    var play = k.Button("Play", () => MixHear(one));
                    play.Width = S(80);
                    controls.Insert(0, play);
                }
                var row = k.Row(MixManifest.Label(part), MixNote(part), controls.ToArray());
                // k.Row gives buttons side by side one width; the chip is put back to its own
                if (controls.Count > 1) controls[0].Width = S(84);     // a different number, or the kit doesn't hear of it
                syncs.Add(() =>
                {
                    MixSlots().TryGetValue(one, out var slot);
                    chip.Text = one == MixPart.Trail && !mixTrailChosen ? "With the cursor" : slot == null ? "Keep" : MixShort(slot.Label);
                    chip.Enabled = !mixBusy;
                    chip.Invalidate();
                    row.Note = slot == null ? MixNote(one) : "From: " + MixFrom(slot.Path);
                });
            }
            if (mixPresets.Count > 0)
            {
                var whole = Chip(MixPickPreset);
                whole.Text = "Choose a preset";
                k.Row("A whole preset", "All its picks at once", whole);
                syncs.Add(() => whole.Enabled = !mixBusy);
            }

            FillMixTweaks(k, syncs);
            FillMixMake(k, syncs);
            FillMixLists(k);

            k.Done();
            p.ResumeLayout(true);
            mixSync = () =>
            {
                if (p.IsDisposed) return;
                foreach (var sync in syncs) sync();
            };
            mixSync();
            k.Layout();
            foreach (var control in p.Controls.Cast<Control>().ToList()) { var one = control; one.Enter += (o, e) => mixWell.Show(one); }
            mixWell.ScrollTo(at);
        }

        static string MixShort(string text, int max = 24) => (text ?? "").Length <= max ? text : text.Substring(0, max - 1).TrimEnd() + "…";

        // ------------------------------------------------------------ tweaks, five groups that open
        void FillMixTweaks(PageKit k, List<Action> syncs)
        {
            var t = mixTweaks;
            k.Section("Tweaks");

            void Group(int index, string name, Func<int> count, Action<Func<PageRow, PageRow>> rows)
            {
                var open = k.Button("", null);
                open.Width = S(100);
                var head = k.Row(name, "", open);
                var inside = new List<PageRow>();
                rows(row => { inside.Add(row); return row; });
                open.Click += (o, e) =>
                {
                    mixOpen[index] = !mixOpen[index];
                    foreach (var r in inside) r.Visible = mixOpen[index];
                    mixSync?.Invoke();
                };
                foreach (var r in inside) r.Visible = mixOpen[index];
                syncs.Add(() =>
                {
                    int n = count();
                    head.Note = n == 0 ? "Nothing changed" : n + " changed";
                    open.Text = mixOpen[index] ? "Close" : "Open";
                    open.Invalidate();
                });
            }

            PageRow Flag(Func<PageRow, PageRow> add, string name, string note, Func<bool> get, Action<bool> set)
            {
                var sw = k.Switch(get(), v => { set(v); MixChanged(); });
                var row = add(k.Row(name, note, sw));
                syncs.Add(() => { if (sw.On != get()) sw.On = get(); sw.Enabled = !mixBusy; });
                return row;
            }

            void Level(Func<PageRow, PageRow> add, string name, Func<int> get, Action<int> set, int min, int max, int step, Func<int, string> say)
            {
                var slider = new Slider(s, (get() - min) / (float)(max - min)) { Size = new Size(S(240), S(32)) };
                var row = add(k.Row(name, say(get()), slider));
                slider.Set += v => { set((int)Math.Round((min + v * (max - min)) / step) * step); MixChanged(); };
                slider.Moved += v => row.Note = say((int)Math.Round((min + v * (max - min)) / step) * step);
                syncs.Add(() => { slider.Value = (get() - min) / (float)(max - min); row.Note = say(get()); });
            }

            void Three(Func<PageRow, PageRow> add, string name, string note, Func<TriState> get, Action<TriState> set)
            {
                var seg = new Segmented(s, "Keep", "On", "Off") { Width = S(200) };
                seg.Index = (int)get();
                seg.Picked += i => { set((TriState)i); MixChanged(); };
                add(k.Row(name, note, seg));
                syncs.Add(() => { if (seg.Index != (int)get()) seg.Index = (int)get(); });
            }

            MixSwatch Swatch(Func<Color?> get, Action<Color?> set, string what)
            {
                var sw = new MixSwatch(s) { AccessibleName = what };
                sw.Value = get();
                sw.Click += (o, e) =>
                {
                    using (var d = new ColourDialog(get() ?? Color.White, s))
                    {
                        if (d.ShowDialog(this) != DialogResult.OK) return;
                        set(d.Value);
                        MixChanged();
                    }
                };
                sw.Cleared += () => { set(null); MixChanged(); };
                syncs.Add(() => { sw.Value = get(); sw.Enabled = !mixBusy; });
                return sw;
            }

            Group(0, "Sounds", () => t.AudioCount, add =>
            {
                Flag(add, "Mute combo break", null, () => t.MuteComboBreak, v => t.MuteComboBreak = v);
                Flag(add, "Mute slider sounds", "Slide, tick and whistle", () => t.MuteSliders, v => t.MuteSliders = v);
                Flag(add, "Mute fail and spinner sounds", null, () => t.MuteFailSection, v => t.MuteFailSection = v);
                Flag(add, "Even out the volume", "The same loudness in every skin. Needs the Media engine", () => t.Normalize, v => t.Normalize = v);
                Level(add, "Hitsound volume", () => t.GainDb, v => t.GainDb = v, -12, 12, 1, v => (v > 0 ? "+" : "") + v + " dB. Needs the Media engine");
            });
            Group(1, "Judgements and screen", () => t.HudCount, add =>
            {
                Flag(add, "Hide 100, 50 and miss", null, () => t.HideLowHits, v => t.HideLowHits = v);
                Flag(add, "Hide 300s", null, () => t.Hide300, v => t.Hide300 = v);
                Flag(add, "Hide hit lighting", null, () => t.HideLighting, v => t.HideLighting = v);
                Flag(add, "Hide combo bursts", null, () => t.HideComboBursts, v => t.HideComboBursts = v);
                Flag(add, "Hide follow points", null, () => t.HideFollowPoints, v => t.HideFollowPoints = v);
                Flag(add, "Hide slider ends", null, () => t.HideSliderEnds, v => t.HideSliderEnds = v);
                Flag(add, "Hide the health bar", null, () => t.HideScorebar, v => t.HideScorebar = v);
            });
            Group(2, "Cursor", () => t.CursorCount, add =>
            {
                Level(add, "Cursor size", () => t.CursorPercent, v => t.CursorPercent = v, 50, 200, 5, v => (v / 100f).ToString("0.##", CultureInfo.InvariantCulture) + " times");
                Three(add, "Grow on click", null, () => t.CursorExpand, v => t.CursorExpand = v);
                Three(add, "Spin", null, () => t.CursorRotate, v => t.CursorRotate = v);
                Flag(add, "Remove the trail", null, () => t.NoTrail, v => { t.NoTrail = v; if (v) t.SmoothTrail = false; });
                Flag(add, "Long, unbroken trail", null, () => t.SmoothTrail, v => { t.SmoothTrail = v; if (v) t.NoTrail = false; });
            });
            Group(3, "Colours", () => t.ColourCount, add =>
            {
                var four = Enumerable.Range(0, 4).Select(i => (Control)Swatch(() => t.Combo[i], c => t.Combo[i] = c, "Combo colour " + (i + 1))).ToArray();
                add(k.Row("Combo colours", "In the order they show. Right-click clears", four));
                add(k.Row("Slider border", null, Swatch(() => t.SliderBorder, c => t.SliderBorder = c, "Slider border")));
                add(k.Row("Slider track", null, Swatch(() => t.SliderTrack, c => t.SliderTrack = c, "Slider track")));
            });
            Group(4, "Slim down", () => t.StripModes ? 1 : 0, add =>
                Flag(add, "Remove taiko, catch and mania files", "For osu! standard only", () => t.StripModes, v => t.StripModes = v));
        }

        // ------------------------------------------------------------ making the skin
        void FillMixMake(PageKit k, List<Action> syncs)
        {
            k.Section("Make it");
            var how = new Segmented(s, "New copy", "Replace it") { Width = S(230) };
            how.Index = MixInPlace ? 1 : 0;
            how.Picked += i => { OsuSettings.Load().Set("mix.inplace", i == 1); MixChanged(); };
            var howRow = k.Row("How", "", how);
            string stableDir = MixStableDir;
            var stable = k.Switch(OsuSettings.Load().Flag("mix.stable", true), v => { OsuSettings.Load().Set("mix.stable", v); MixChanged(); });
            var stableRow = k.Row("Add to osu! stable", stableDir != null ? "In osu!, press Ctrl+Shift+Alt+S to reload skins" : "osu! stable wasn't found", stable);
            string lazerDir = MixLazerDir;
            var lazer = k.Switch(MixToLazer, v => { OsuSettings.Load().Set("mix.lazer", v); MixChanged(); });
            k.Row("Add to osu! lazer", lazerDir != null ? "Goes in by itself, or the next time you open lazer" : "osu! lazer wasn't found", lazer);
            var osk = k.Switch(OsuSettings.Load().Flag("mix.osk", false), v => { OsuSettings.Load().Set("mix.osk", v); MixChanged(); });
            var oskRow = k.Row("Export .osk", "For lazer or sharing. Saved in your osu folder under Downloads", osk);
            if (!forTest) k.Row("osu! folder", OsuFolderNote(OsuSettings.Load()), k.Button("Pick folder", PickOsuFolder));
            var name = new DarkBox(s) { Size = new Size(S(300), S(36)) };
            name.Box.Text = mixNameText;
            name.Box.MaxLength = 80;
            name.Box.TextChanged += (o, e) => mixNameText = name.Box.Text;
            var nameRow = k.Row("Name", "", name);

            var save = k.Button("Save preset", MixSavePreset);
            var go = k.Button("Make skin", null, true);
            go.Click += (o, e) =>
            {
                try { if (mixBusy) mixCts?.Cancel(); else MixRun(); }
                catch (Exception ex) { Log.Crash(ex); MixTell(ex.Message); }
            };
            var goRow = k.Row("Ready", "", save, go);

            var openOsk = k.Button("Open .osk", () => { var r = mixResults?.FirstOrDefault(x => x.OskPath != null); if (r != null) OpenPath(r.OskPath); });
            var show = k.Button("Show", () => { var r = mixResults?.FirstOrDefault(x => x.Ok); if (r != null) ShowInFolder(r.FolderPath ?? r.OskPath); });
            var use = k.Button("Use in Render", () =>
            {
                var r = mixResults?.FirstOrDefault(x => x.Ok);
                if (r == null) return;
                OsuSettings.Load().Set("osuskin", r.Name);
                MixTell("Renders now use " + r.Name + ".");
            });
            var doneRow = k.Row("Made", "", openOsk, show, use);

            syncs.Add(() =>
            {
                var r = MixAsk();
                bool many = mixTargets.Count > 1;
                how.Enabled = name.Enabled = !mixBusy;
                // without osu! stable the only thing to make is the .osk, and the switches say so
                stable.Enabled = !mixBusy && stableDir != null;
                stable.On = stableDir != null && OsuSettings.Load().Flag("mix.stable", true);
                lazer.Enabled = !mixBusy && lazerDir != null;
                lazer.On = MixToLazer;
                osk.Enabled = !mixBusy && !MixToLazer && (r.InPlace || r.ToStable);
                osk.On = r.ToOsk;
                howRow.Note = r.InPlace && mixTargets.Any(x => MixFrom(x) == "Lazer export") ? "The exported file changes, with a backup. Lazer keeps its own and gets this as another skin"
                    : r.InPlace ? "The skin itself changes. A backup is saved first" : "Your skin stays as it is";
                stableRow.Visible = !r.InPlace;
                oskRow.Note = MixToLazer ? "Lazer needs it. Saved in your osu folder under Downloads" : r.InPlace ? "Also saves a .osk of the result" : "For lazer or sharing. Saved in your osu folder under Downloads";
                nameRow.Visible = !r.InPlace && mixTargets.Count == 1;
                nameRow.Note = mixTargets.Count == 1 ? "Empty: " + MixShort(MixConvert.AutoName(r, MixName(mixTargets[0])), 60) : "";
                string problem = MixConvert.Problem(r);
                goRow.Name = mixBusy ? "Working" : problem == null ? "Ready" : "Not yet";
                goRow.Note = mixStatus ?? problem ?? MixSummary(r);
                go.Text = mixBusy ? "Cancel" : r.InPlace ? (many ? "Replace " + mixTargets.Count + " skins" : "Replace skin") : many ? "Make " + mixTargets.Count + " skins" : "Make skin";
                go.Enabled = mixBusy || problem == null;
                save.Enabled = !mixBusy && (mixSlots.Count > 0 || mixTweaks.Any);
                go.Invalidate(); save.Invalidate();
                var done = mixResults?.Where(x => x.Ok).ToList();
                doneRow.Visible = done?.Count > 0;
                if (done?.Count > 0)
                {
                    doneRow.Name = done.Count == 1 ? MixShort(done[0].Name, 40) : done.Count + " skins done";
                    doneRow.Note = done.SelectMany(x => x.Notes).FirstOrDefault() ?? (done[0].Backup != null ? "The old one is under Backups below" : "");
                    openOsk.Enabled = done.Any(x => x.OskPath != null);
                    openOsk.Invalidate();
                }
            });
        }

        string MixSummary(MixRequest r)
        {
            var parts = r.Slots.Keys.Aggregate(MixPart.None, (a, b) => a | b);
            string what = parts == MixPart.None ? "" : "Swaps " + MixManifest.Describe(parts);
            int n = r.Tweaks.Total;
            if (n > 0) what += (what.Length > 0 ? ", " : "") + n + (n == 1 ? " tweak" : " tweaks");
            return what;
        }

        async void MixRun()
        {
            if (mixBusy) return;
            var r = MixAsk();
            if (MixConvert.Problem(r) != null) { mixSync?.Invoke(); return; }
            var cts = mixCts = new CancellationTokenSource();
            mixBusy = true;
            mixResults = null;
            mixStatus = "Starting";
            mixSync?.Invoke();
            var ui = SynchronizationContext.Current;
            bool toLazer = MixToLazer;
            var get = OsuSettings.Load().GetOptions();
            try
            {
                var results = await Task.Run(() => MixConvert.Run(r, (msg, part) => ui?.Post(_ =>
                {
                    if (!mixBusy) return;
                    mixStatus = msg + "  " + (int)(part * 100) + "%";
                    mixSync?.Invoke();
                }, null), cts.Token));
                if (toLazer) await Task.Run(() => MixSendToLazer(results, get));
                MixTake(results);
                var failed = results.FirstOrDefault(x => !x.Ok);
                mixStatus = failed != null ? failed.Name + ": " + failed.Error : null;
                if (results.Any(x => x.Ok)) mixNameText = "";
            }
            catch (MixStopped ex)
            {
                if (toLazer) await Task.Run(() => MixSendToLazer(ex.Done, get));
                MixTake(ex.Done);
                mixStatus = MixStopped.Say(ex.Done.Count(x => x.Ok), r.Targets.Count, r.InPlace);
            }
            catch (OperationCanceledException) { mixStatus = "Cancelled. Nothing was changed."; }
            catch (Exception ex) { Log.Crash(ex); mixStatus = ex.Message; }
            finally
            {
                mixBusy = false;
                mixCts = null;
                cts.Dispose();
                if (!IsDisposed)
                {
                    FillMix();          // the new backup shows
                    MixScan();
                }
            }
        }

        // the skin is made either way: a failed hand-over is said beside it, first
        internal static void MixSendToLazer(List<MixResult> results, OsuGetOptions get)
        {
            foreach (var x in results.Where(x => x.Ok && x.OskPath != null))
                try { x.Notes.Insert(0, OsuGet.SkinToLazer(x.OskPath, get)); }
                catch (Exception ex) { Log.Crash(ex); x.Notes.Insert(0, "Not in lazer yet: " + ex.Message); }
        }

        void MixTake(List<MixResult> results)
        {
            mixResults = results;
            foreach (var x in results.Where(x => x.Ok))
            {
                MixCache.Forget(x.Target);
                MixForgetUnpacked(x);
            }
        }

        // Refill's own unpacked copy of a .osk that just changed would be out of date; Pour's is left alone
        void MixForgetUnpacked(MixResult r)
        {
            if (r.FolderPath != null || forTest) return;
            try
            {
                string dir = UnpackedCopy(r.Name);
                if (dir != null && Directory.Exists(dir)) MixStore.Trash(dir);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // where Refill's unpacked copy of a skin is, or null
        internal static string UnpackedCopy(string name)
        {
            // one plain folder name: ".." or "..." would mean the folder above, or all the skins at once
            if (name.IndexOfAny(new[] { '\\', '/' }) >= 0 || name.TrimEnd('.', ' ').Length == 0) return null;
            string dir = Path.Combine(OsuEngine.CachedSkinsDir, name);
            return Paths.Under(dir, OsuEngine.CachedSkinsDir) && !Paths.Same(dir, OsuEngine.CachedSkinsDir) ? dir : null;
        }

        // ------------------------------------------------------------ presets and backups
        void FillMixLists(PageKit k)
        {
            if (mixPresets.Count > 0)
            {
                k.Section("Presets");
                foreach (var preset in mixPresets.Take(60))
                {
                    var p = preset;
                    var use = k.Button("Use", () => { MixUse(p); MixChanged(); });
                    FlatBtn more = null;
                    more = k.Button("More", () => MixPresetMenu(p, more));
                    string groups = MixManifest.Describe(p.Parts);
                    int tweaks = p.Tweaks?.Total ?? 0;
                    k.Row(MixShort(p.Name, 44), MixShort((p.FromPour ? "From Pour. " : "") + (groups.Length > 0 ? char.ToUpperInvariant(groups[0]) + groups.Substring(1) : "Tweaks only")
                        + (tweaks > 0 && groups.Length > 0 ? ", " + tweaks + " tweaks" : "") + (p.Source.Length > 0 ? ". From " + p.Source : ""), 90), use, more);
                }
            }
            List<MixBackup> backups = MixBackup.List();
            if (backups.Count == 0) return;
            k.Section("Backups");
            foreach (var backup in backups.Take(30))
            {
                var b = backup;
                var restore = k.Button("Restore", () => MixRestore(b));
                FlatBtn more = null;
                more = k.Button("More", () => MixMenu(more,
                    ("Open folder", () => OpenPath(b.Dir)),
                    ("Delete backup", () => { if (MixSure("Delete this backup?", b.Name + " goes to the Recycle Bin.", "Delete")) { b.Delete(); FillMix(); } })));
                k.Row(MixShort(b.Name, 44), b.Created.ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture) + ". " + Fmt.Bytes(b.Bytes), restore, more);
            }
        }

        async void MixRestore(MixBackup b)
        {
            if (mixBusy) return;
            mixBusy = true;
            mixStatus = "Restoring " + b.Name;
            mixSync?.Invoke();
            string said;
            try { await Task.Run(() => b.Restore()); said = "Restored " + b.Name + ". What was there is in the Recycle Bin."; MixCache.Forget(); }
            catch (Exception ex) { Log.Crash(ex); said = ex.Message; }
            mixBusy = false;
            mixStatus = null;
            if (IsDisposed) return;
            MixRefresh();
            mixSync?.Invoke();
            MixTell(said);
        }

        bool MixSure(string title, string text, string yes)
        {
            using (var d = new DarkConfirm(title, text, yes, s)) return d.ShowDialog(this) == DialogResult.OK;
        }

        void MixMenu(Control under, params (string text, Action act)[] items)
        {
            var menu = new ContextMenuStrip();
            foreach (var item in items)
            {
                var it = item;
                menu.Items.Add(new ToolStripMenuItem(it.text, null, (o, e) =>
                {
                    try { it.act(); }
                    catch (Exception ex) { Log.Crash(ex); MixTell(ex.Message); }
                }));
            }
            KitMenu.Open(menu, under.PointToScreen(new Point(0, under.Height)));
        }

        void MixPresetMenu(MixPreset p, Control under)
        {
            var items = new List<(string, Action)>();
            void Item(string text, Action act) => items.Add((text, act));
            if (!p.FromPour) Item("Rename", () =>
            {
                using (var d = new DarkInput("Rename preset", "Its new name.", p.Name, "Rename", s))
                {
                    if (d.ShowDialog(this) != DialogResult.OK || d.Value.Length == 0) return;
                    p.Rename(d.Value);
                    FillMix();
                }
            });
            Item(p.FromPour ? "Copy to Refill" : "Duplicate", () => { p.Duplicate(); FillMix(); });
            Item("Export .osk", async () =>
            {
                try
                {
                    MixTell("Packing " + p.Name);
                    string dir = MixOskDir, ffmpeg = MixFfmpeg;
                    string made = await Task.Run(() => p.ExportOsk(dir, ffmpeg));
                    MixTell("Exported " + Path.GetFileName(made));
                    if (!IsDisposed) ShowInFolder(made);
                }
                catch (Exception ex) { Log.Crash(ex); MixTell(ex.Message); }
            });
            Item("Open folder", () => OpenPath(p.Dir));
            if (!p.FromPour) Item("Delete", () =>
            {
                if (!MixSure("Delete this preset?", p.Name + " goes to the Recycle Bin.", "Delete")) return;
                p.Delete();
                foreach (var part in mixSlots.Where(x => x.Value.Path == p.Dir).Select(x => x.Key).ToList()) mixSlots.Remove(part);
                FillMix();
                MixRefresh();
            });
            MixMenu(under, items.ToArray());
        }

        // a whole preset: every part it holds, and its tweaks
        void MixUse(MixPreset p)
        {
            if (mixBusy) return;
            if (p.Mix) { mixSlots.Clear(); mixTweaks.CopyFrom(p.Tweaks ?? new MixTweaks()); mixTrailChosen = false; }
            foreach (var part in MixRows.Where(x => (p.Parts & x) != 0))
            {
                mixSlots[part] = new MixSlot(p.Dir, p.Name);
                if (part == MixPart.Trail) mixTrailChosen = true;
            }
        }

        void MixSavePreset()
        {
            using (var d = new DarkInput("Save preset", "Keeps these picks and tweaks, even if the skins go.", "My mix", "Save", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK || d.Value.Length == 0) return;
                var slots = MixSlots();
                var tweaks = mixTweaks.Clone();
                string name = d.Value;
                mixBusy = true;
                mixStatus = "Saving the preset";
                mixSync?.Invoke();
                Task.Run(() => MixPreset.SaveMix(slots, tweaks, name)).ContinueWith(task =>
                {
                    mixBusy = false;
                    mixStatus = null;
                    if (IsDisposed) return;
                    FillMix();
                    MixTell(task.IsFaulted ? task.Exception.GetBaseException().Message : "Saved " + name + ". It's under Presets.");
                    if (task.IsFaulted) Log.Crash(task.Exception);
                }, TaskScheduler.FromCurrentSynchronizationContext());
            }
        }

        // ------------------------------------------------------------ picking
        static MixChoice Choice(MixSkinEntry e) => new MixChoice { Title = e.Title, Badge = e.Badge, Path = e.Path, Note = string.IsNullOrEmpty(e.Author) ? null : "by " + e.Author };

        void MixPickTargets(FlatBtn under)
        {
            var items = mixLibrary.Select(Choice).ToList();
            if (items.Count == 0) { MixTell("No skins found yet. Use Browse to pick a .osk or a folder."); return; }
            var at = under.RectangleToScreen(under.ClientRectangle);
            var picker = new MixPick(s, at, items, items.Where(i => mixTargets.Contains(i.Path, StringComparer.OrdinalIgnoreCase)), true,
                picked => { mixPickedTarget = true; mixTargets.Clear(); mixTargets.AddRange(picked.Select(x => x.Path)); MixChanged(); },
                over => MixRefresh(over?.Path));
            picker.Show(this);
        }

        void MixPickPart(MixPart part, FlatBtn under)
        {
            var items = new List<MixChoice> { new MixChoice { Title = "Keep", Note = "The skin's own", Key = "keep" } };
            if (part == MixPart.Trail) items.Insert(0, new MixChoice { Title = "With the cursor", Note = "Comes from whatever the cursor comes from", Key = "with" });
            items.AddRange(mixPresets.Where(p => (p.Parts & part) != 0).Select(p => new MixChoice { Title = p.Name, Badge = p.FromPour ? "Pour preset" : "Preset", Path = p.Dir }));
            items.AddRange(mixLibrary.Select(Choice));
            var at = under.RectangleToScreen(under.ClientRectangle);
            var picker = new MixPick(s, at, items, null, false,
                picked =>
                {
                    if (picked.Count == 0) return;
                    var c = picked[0];
                    mixSlots.Remove(part);
                    if (part == MixPart.Trail) mixTrailChosen = c.Key != "with";
                    if (c.Path != null) mixSlots[part] = new MixSlot(c.Path, c.Title);
                    MixChanged();
                },
                over =>
                {
                    if (over == null) { MixRefresh(); return; }
                    var trial = MixSlots();
                    trial.Remove(part);
                    if (part == MixPart.CursorHead && !mixTrailChosen) trial.Remove(MixPart.Trail);
                    if (over.Path != null)
                    {
                        trial[part] = new MixSlot(over.Path, over.Title);
                        if (part == MixPart.CursorHead && !mixTrailChosen) trial[MixPart.Trail] = trial[part];
                    }
                    else if (over.Key == "with" && mixSlots.TryGetValue(MixPart.CursorHead, out var head)) trial[part] = head;
                    MixRefresh(null, trial);
                });
            picker.Show(this);
        }

        void MixPickPreset(FlatBtn under)
        {
            var items = mixPresets.Select(p => new MixChoice { Title = p.Name, Note = MixManifest.Describe(p.Parts), Badge = p.FromPour ? "Pour preset" : "Preset", Path = p.Dir }).ToList();
            var at = under.RectangleToScreen(under.ClientRectangle);
            var picker = new MixPick(s, at, items, null, false,
                picked =>
                {
                    var p = mixPresets.FirstOrDefault(x => picked.Count > 0 && x.Dir == picked[0].Path);
                    if (p == null) return;
                    MixUse(p);
                    MixChanged();
                },
                over =>
                {
                    var p = mixPresets.FirstOrDefault(x => x.Dir == over?.Path);
                    if (p == null) { MixRefresh(); return; }
                    var trial = MixSlots();
                    foreach (var part in MixRows.Where(x => (p.Parts & x) != 0)) trial[part] = new MixSlot(p.Dir, p.Name);
                    MixRefresh(null, trial);
                });
            picker.Show(this);
        }

        void MixBrowse(Control under, Action<string> add)
        {
            void Take(string path)
            {
                var entry = MixSkinEntry.From(path);
                if (!mixLibrary.Any(x => x.Path.Equals(entry.Path, StringComparison.OrdinalIgnoreCase))) mixLibrary.Add(entry);
                add(entry.Path);
            }
            string start = MixStableDir;
            MixMenu(under,
                ("A .osk file…", () =>
                {
                    using (var d = new OpenFileDialog { Title = "Pick an osu! skin", Filter = "osu! skin (*.osk;*.zip)|*.osk;*.zip", CheckFileExists = true })
                    {
                        if (start != null) d.InitialDirectory = start;
                        if (d.ShowDialog(this) == DialogResult.OK) Take(d.FileName);
                    }
                }),
                ("A skin folder…", () =>
                {
                    string dir = FolderPicker.Pick(this, "Pick one osu! skin folder", start);
                    if (dir == null) return;
                    if (OsuPaths.HasRootSkinFiles(dir) || Directory.EnumerateDirectories(dir).Take(2).Count() == 1 && OsuPaths.IsValidSkinDir(dir)) Take(dir);
                    else MixTell("That folder isn't a skin.");
                }));
        }

        void MixHear(MixPart part)
        {
            var stage = mixStage;
            var look = stage?.Look;
            if (look == null) return;
            var names = part == MixPart.Hitsounds
                ? new[] { "normal-hitnormal", "normal-hitclap", "normal-hitwhistle", "normal-hitfinish", "combobreak" }
                : new[] { "welcome", "menuhit", "menu-play-click", "menuback", "click-short-confirm" };
            var files = names.Select(n => look.Sounds.TryGetValue(n, out var f) || look.Sounds.TryGetValue(n.Replace("normal-", "soft-"), out f) ? f : null)
                .Where(f => f != null).Take(4).ToList();
            if (files.Count == 0) { MixTell("No sounds of its own here: osu! plays its default ones."); return; }
            var sound = mixSound;
            float gain = look.GainDb;
            Task.Run(async () =>
            {
                foreach (var f in files)
                {
                    MixPlay(sound, new List<MixFile> { f }, gain);
                    await Task.Delay(320);
                }
            });
        }
    }
}
