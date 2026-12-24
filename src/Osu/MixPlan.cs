using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Refill
{
    enum TriState { Keep, On, Off }

    // optional changes applied on top of (or without) picked parts; everything starts off. Pour's set, kept line for line
    // in its file form, so a mix saved in Pour reads here.
    sealed class MixTweaks
    {
        public bool MuteComboBreak, MuteSliders, MuteFailSection;
        public int GainDb;                      // -12..12
        public bool Normalize;
        public bool HideLowHits, Hide300, HideLighting, HideComboBursts, HideFollowPoints, HideSliderEnds, HideScorebar;
        public int CursorPercent = 100;         // 50..200
        public TriState CursorExpand, CursorRotate;
        public bool NoTrail, SmoothTrail;
        public readonly Color?[] Combo = new Color?[4];
        public Color? SliderBorder, SliderTrack;
        public bool StripModes;

        static int Count(params bool[] on) => on.Count(b => b);
        public int AudioCount => Count(MuteComboBreak, MuteSliders, MuteFailSection, GainDb != 0, Normalize);
        public int HudCount => Count(HideLowHits, Hide300, HideLighting, HideComboBursts, HideFollowPoints, HideSliderEnds, HideScorebar);
        public int CursorCount => Count(CursorPercent != 100, CursorExpand != TriState.Keep, CursorRotate != TriState.Keep, NoTrail, SmoothTrail);
        public int ColourCount => Combo.Count(c => c.HasValue) + Count(SliderBorder.HasValue, SliderTrack.HasValue);
        public int Total => AudioCount + HudCount + CursorCount + ColourCount + Count(StripModes);
        public bool Any => Total > 0;
        public bool NeedsFfmpeg => GainDb != 0 || Normalize;

        static System.Reflection.FieldInfo[] Plain => typeof(MixTweaks).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(f => f.FieldType == typeof(bool) || f.FieldType == typeof(int) || f.FieldType == typeof(TriState)).ToArray();

        public void CopyFrom(MixTweaks other)
        {
            foreach (var f in Plain) f.SetValue(this, f.GetValue(other));
            for (int i = 0; i < Combo.Length; i++) Combo[i] = other.Combo[i];
            SliderBorder = other.SliderBorder;
            SliderTrack = other.SliderTrack;
        }

        public MixTweaks Clone()
        {
            var t = new MixTweaks();
            t.CopyFrom(this);
            return t;
        }

        // only what differs from "off" is written, as readable key=value lines
        public List<string> ToLines()
        {
            var off = new MixTweaks();
            var lines = Plain.Where(f => !Equals(f.GetValue(this), f.GetValue(off)))
                .Select(f => f.Name + "=" + Convert.ToString(f.GetValue(this), CultureInfo.InvariantCulture)).ToList();
            Action<string, Color?> colour = (key, c) => { if (c is Color v) lines.Add(key + "=" + Theme.Hex(v)); };
            for (int i = 0; i < Combo.Length; i++) colour("Combo" + (i + 1), Combo[i]);
            colour("SliderBorder", SliderBorder);
            colour("SliderTrack", SliderTrack);
            return lines;
        }

        // lines that make no sense (a hand edit, a newer version) are skipped
        public static MixTweaks FromLines(IEnumerable<string> lines)
        {
            var t = new MixTweaks();
            var plain = Plain;
            foreach (var line in lines)
            {
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                var f = plain.FirstOrDefault(x => x.Name == k);
                if (f != null)
                {
                    if (f.FieldType == typeof(bool)) { if (bool.TryParse(v, out var on)) f.SetValue(t, on); }
                    else if (f.FieldType == typeof(int)) { if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) f.SetValue(t, n); }
                    else if (Enum.TryParse(v, out TriState state) && Enum.IsDefined(typeof(TriState), state)) f.SetValue(t, state);
                }
                else if (Theme.TryHex(v, out var c))
                {
                    if (k == "SliderBorder") t.SliderBorder = c;
                    else if (k == "SliderTrack") t.SliderTrack = c;
                    else for (int n = 0; n < t.Combo.Length; n++) if (k == "Combo" + (n + 1)) t.Combo[n] = c;
                }
            }
            t.GainDb = Math.Max(-12, Math.Min(12, t.GainDb));
            t.CursorPercent = Math.Max(50, Math.Min(200, t.CursorPercent));
            return t;
        }
    }

    // one file of a skin that isn't written yet: copied from somewhere, or made here
    sealed class MixFile
    {
        public string Source;
        public byte[] Bytes;
        public byte[] Read() => Bytes ?? File.ReadAllBytes(Source);
        public long Length => Bytes?.Length ?? new FileInfo(Source).Length;
    }

    // a whole skin as a list of files and its skin.ini. The play area draws it and Write() puts it on disk, so what is
    // shown and what is made come from the same list.
    sealed class MixMap
    {
        public readonly Dictionary<string, MixFile> Files = new Dictionary<string, MixFile>(StringComparer.OrdinalIgnoreCase);
        public MixIni Ini;
        public float CursorScale = 1;       // applied to the cursor's own pictures when written, and when drawn
        public int GainDb;
        public bool Normalize;

        public static MixMap Read(string dir, string name)
        {
            var map = new MixMap { Ini = MixIni.LoadOrNew(dir, name) };
            foreach (var f in MixManifest.Files(dir)) map.Files[f] = new MixFile { Source = MixManifest.Full(dir, f) };
            return map;
        }

        public MixMap Copy()
        {
            var m = new MixMap { Ini = Ini.Clone(), CursorScale = CursorScale, GainDb = GainDb, Normalize = Normalize };
            foreach (var kv in Files) m.Files[kv.Key] = kv.Value;
            return m;
        }

        string IniKey => Files.Keys.FirstOrDefault(k => k.Equals("skin.ini", StringComparison.OrdinalIgnoreCase));

        // the target with the picked parts and the tweaks on top. The target itself is never changed.
        public static MixMap Build(MixMap target, IDictionary<MixPart, MixMap> donors, MixTweaks tweaks)
        {
            var map = new MixMap { Ini = target.Ini.Clone() };
            foreach (var kv in target.Files) map.Files[kv.Key] = kv.Value;
            Swap(map, donors);
            Apply(map, tweaks ?? new MixTweaks());
            return map;
        }

        // replaces whole groups: everything the target had in a group goes (every extension, @2x and frame),
        // then the donor's files and only that group's skin.ini keys come in
        public static void Swap(MixMap map, IDictionary<MixPart, MixMap> donors)
        {
            if (donors == null || donors.Count == 0) return;
            var replaced = donors.Keys.Aggregate(MixPart.None, (a, b) => a | b);
            var prefixes = MixPrefixes.From(map.Ini);
            foreach (var f in map.Files.Keys.ToList())
            {
                var parts = MixManifest.Classify(f, prefixes);
                // a file another, untouched group also uses stays
                if ((parts & replaced) != 0 && (parts & ~replaced) == 0) map.Files.Remove(f);
            }

            var incoming = new List<KeyValuePair<string, MixFile>>();
            foreach (var kv in donors)
            {
                var donor = kv.Value;
                var donorPrefixes = MixPrefixes.From(donor.Ini);
                foreach (var f in donor.Files)
                    if ((MixManifest.Classify(f.Key, donorPrefixes) & kv.Key) != 0) incoming.Add(f);

                // the group's keys become exactly the donor's: one it doesn't set goes back to osu!'s default
                foreach (var key in MixManifest.IniKeys(kv.Key))
                {
                    string v = donor.Ini?.Get(key.Item1, key.Item2);
                    if (v == null) map.Ini.Remove(key.Item1, key.Item2);
                    else map.Ini.Set(key.Item1, key.Item2, v);
                }
            }

            // leftovers under a font folder the target never used would otherwise mix with the new files
            var elements = new HashSet<string>(incoming.Select(t => MixManifest.ElementKey(t.Key)));
            foreach (var f in map.Files.Keys.ToList())
                if (elements.Contains(MixManifest.ElementKey(f)) && (MixManifest.Classify(f, prefixes) & ~replaced) == 0)
                    map.Files.Remove(f);

            foreach (var t in incoming) map.Files[t.Key] = t.Value;
        }

        // ------------------------------------------------------------ tweaks
        static readonly string[] SliderSounds = { "sliderslide", "slidertick", "sliderwhistle" };
        static readonly string[] Banks = { "normal", "soft", "drum" };

        static void Apply(MixMap map, MixTweaks t)
        {
            map.GainDb = t.GainDb;
            map.Normalize = t.Normalize;
            map.CursorScale = t.CursorPercent / 100f;

            if (t.MuteComboBreak) map.Mute("combobreak");
            if (t.MuteSliders) map.Mute(Banks.SelectMany(b => SliderSounds.Select(n => b + "-" + n)).ToArray());
            if (t.MuteFailSection) map.Mute("failsound", "sectionpass", "sectionfail", "spinnerspin", "spinnerbonus");

            if (t.HideLowHits) map.Hide("hit0", "hit50", "hit100", "hit100k");
            if (t.Hide300) map.Hide("hit300", "hit300g", "hit300k");
            if (t.HideLighting) map.Hide("lighting");
            if (t.HideComboBursts) map.Hide("comboburst");
            if (t.HideFollowPoints) map.Hide("followpoint");
            if (t.HideSliderEnds) map.Hide("sliderendcircle", "sliderendcircleoverlay");
            if (t.HideScorebar)
            {
                map.RemoveRoot(s => s.StartsWith("scorebar-", StringComparison.Ordinal), MixManifest.ImageExts);
                foreach (var n in new[] { "scorebar-bg", "scorebar-colour", "scorebar-ki", "scorebar-kidanger", "scorebar-kidanger2", "scorebar-marker" })
                    map.Blank(n);
            }

            if (t.CursorExpand != TriState.Keep) { map.Ini.EnsureGeneral(); map.Ini.Set("General", "CursorExpand", t.CursorExpand == TriState.On ? "1" : "0"); }
            if (t.CursorRotate != TriState.Keep) { map.Ini.EnsureGeneral(); map.Ini.Set("General", "CursorRotate", t.CursorRotate == TriState.On ? "1" : "0"); }
            if (t.NoTrail)
            {
                map.RemoveRoot(s => s == "cursortrail", MixManifest.ImageExts);
                map.Blank("cursortrail");
                map.Files["cursortrail@2x.png"] = new MixFile { Bytes = OsuPaths.TransparentPng1x1 };
            }
            else if (t.SmoothTrail && !map.RootFiles(s => s == "cursormiddle", MixManifest.ImageExts).Any())
                map.Blank("cursormiddle");

            var colours = t.Combo.Where(c => c.HasValue).Select(c => c.Value).ToList();
            if (colours.Count > 0)
            {
                for (int i = 1; i <= 8; i++) map.Ini.Remove("Colours", "Combo" + i);
                // osu! shows Combo2 first and Combo1 last: the first swatch is written where it shows first
                for (int i = 0; i < colours.Count; i++)
                    map.Ini.Set("Colours", "Combo" + (i == colours.Count - 1 ? 1 : i + 2), Rgb(colours[i]));
            }
            if (t.SliderBorder.HasValue) map.Ini.Set("Colours", "SliderBorder", Rgb(t.SliderBorder.Value));
            if (t.SliderTrack.HasValue) map.Ini.Set("Colours", "SliderTrackOverride", Rgb(t.SliderTrack.Value));

            if (t.StripModes) map.RemoveOtherModes();
        }

        static string Rgb(Color c) => c.R + "," + c.G + "," + c.B;

        // top-level files of one element; the stem passed to the filter has no extension, @2x or frame number
        public IEnumerable<string> RootFiles(Func<string, bool> element, string[] exts) =>
            Files.Keys.Where(name =>
            {
                if (name.IndexOf('/') >= 0 || !exts.Contains(Path.GetExtension(name).ToLowerInvariant())) return false;
                string stem = MixManifest.Stem(name);
                return element(stem) || element(Regex.Replace(stem, @"-\d+$", ""));
            });

        void RemoveRoot(Func<string, bool> element, string[] exts)
        {
            foreach (var f in RootFiles(element, exts).ToList()) Files.Remove(f);
        }

        void Mute(params string[] names)
        {
            foreach (var n in names)
            {
                RemoveRoot(s => s == n, MixManifest.AudioExts);
                Files[n + ".wav"] = new MixFile { Bytes = OsuPaths.SilentWav44 };
            }
        }

        void Blank(string name) => Files[name + ".png"] = new MixFile { Bytes = OsuPaths.TransparentPng1x1 };

        void Hide(params string[] names)
        {
            foreach (var n in names)
            {
                RemoveRoot(s => s == n, MixManifest.ImageExts);
                Blank(n);
            }
        }

        static readonly Regex ManiaImageKey = new Regex(@"^(KeyImage|NoteImage|Stage|Lighting|Hit|WarningArrow)", RegexOptions.IgnoreCase);

        void RemoveOtherModes()
        {
            // pictures only mania's skin.ini blocks point at, usually in their own folder
            var mania = new HashSet<string>(Ini.Entries("Mania").Where(kv => ManiaImageKey.IsMatch(kv.Key) && kv.Value.Length > 0)
                .Select(kv => kv.Value.Replace('\\', '/').Trim('/').ToLowerInvariant()));
            var prefixes = MixPrefixes.From(Ini);
            foreach (var f in Files.Keys.ToList())
            {
                bool other = MixManifest.IsModeAsset(f);
                if (!other && mania.Count > 0 && MixManifest.IsImage(f) && MixManifest.Classify(f, prefixes) == MixPart.None)
                    other = mania.Contains(Regex.Replace(MixManifest.Stem(f), @"-\d+$", "")) || mania.Contains(MixManifest.Stem(f));
                if (other) Files.Remove(f);
            }
            Ini.RemoveSection("Mania");
            Ini.RemoveSection("CatchTheBeat");
        }

        // ------------------------------------------------------------ onto disk, into an empty folder
        static readonly Regex VolumeRx = new Regex(@"^(normal|soft|drum)-(hitnormal|hitwhistle|hitfinish|hitclap|sliderslide|slidertick|sliderwhistle)\d*$");

        public static bool IsCursorPicture(string rel)
        {
            string stem = MixManifest.Stem(rel);
            return MixManifest.IsImage(rel) && (stem == "cursor" || stem == "cursormiddle");
        }

        public void Write(string dir, string ffmpegExe, List<string> notes, CancellationToken ct = default(CancellationToken))
        {
            Directory.CreateDirectory(dir);
            string iniKey = IniKey;
            foreach (var kv in Files)
            {
                ct.ThrowIfCancellationRequested();
                if (kv.Key == iniKey && Ini.Changed) continue;
                string to = MixManifest.Full(dir, kv.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                if (kv.Value.Bytes != null) File.WriteAllBytes(to, kv.Value.Bytes);
                else
                {
                    File.Copy(kv.Value.Source, to, true);
                    var a = File.GetAttributes(to);
                    if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(to, a & ~FileAttributes.ReadOnly);
                }
            }
            if (Ini.Changed || iniKey == null) Ini.Save(MixManifest.Full(dir, iniKey ?? "skin.ini"));

            // volume before anything else touches the sounds; muted ones are made here and left alone
            if (GainDb != 0 || Normalize)
                ChangeVolume(Files.Where(f => f.Value.Source != null && f.Key.IndexOf('/') < 0 && MixManifest.IsAudio(f.Key)
                        && VolumeRx.IsMatch(MixManifest.Stem(f.Key))).Select(f => MixManifest.Full(dir, f.Key)).Where(f => new FileInfo(f).Length > 64).ToList(),
                    dir, ffmpegExe, notes, ct);

            if (Math.Abs(CursorScale - 1) > .001f)
            {
                if (!Files.Any(f => f.Value.Source != null && MixManifest.Stem(f.Key) == "cursor" && MixManifest.IsImage(f.Key)))
                    notes?.Add("Uses the default cursor, so there was nothing to resize");
                foreach (var f in Files.Where(f => f.Value.Source != null && IsCursorPicture(f.Key)))
                {
                    try { ScaleImage(MixManifest.Full(dir, f.Key), CursorScale); }
                    catch (Exception ex) { Log.Crash(ex); notes?.Add("Couldn't resize " + f.Key); }
                }
            }
        }

        public static void ScaleImage(string path, float factor)
        {
            byte[] data = File.ReadAllBytes(path);
            using (var ms = new MemoryStream(data))
            using (var src = Image.FromStream(ms))
            {
                if (src.Width <= 1 && src.Height <= 1) return;     // an intentionally blank element
                int w = Math.Max(1, (int)Math.Round(src.Width * factor)), h = Math.Max(1, (int)Math.Round(src.Height * factor));
                if (w > 4096 || h > 4096) throw new Exception("Image too large to resize");
                using (var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(dst))
                    using (var wrap = new ImageAttributes())
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.CompositingQuality = CompositingQuality.HighQuality;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        wrap.SetWrapMode(WrapMode.TileFlipXY);      // no dark fringe at the edges
                        g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, wrap);
                    }
                    dst.Save(path, Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) ? ImageFormat.Png : ImageFormat.Jpeg);
                }
            }
        }

        // one gain for all hitsounds, so claps and whistles keep their balance; originals are only replaced on success
        void ChangeVolume(List<string> sounds, string dir, string ffmpegExe, List<string> notes, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(ffmpegExe) || !File.Exists(ffmpegExe)) throw new Exception("Volume changes need the Media engine.");
            if (sounds.Count == 0) { notes?.Add("No hitsounds to change the volume of"); return; }

            double gain = Math.Max(-12, Math.Min(12, GainDb));
            if (Normalize)
            {
                double loudest = double.NegativeInfinity;
                foreach (var f in sounds)
                {
                    ct.ThrowIfCancellationRequested();
                    MixStore.Run(ffmpegExe, "-hide_banner -nostats -i \"" + f + "\" -af volumedetect -f null -", dir, ct, out var log, 30000);
                    var m = Regex.Match(log, @"max_volume:\s*(-?[\d.]+) dB");
                    if (m.Success) loudest = Math.Max(loudest, double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
                }
                if (double.IsNegativeInfinity(loudest) || loudest < -60) notes?.Add("The hitsounds are silent, so they weren't normalized");
                else gain += -1.0 - loudest;        // loudest peak lands at -1 dB, then the slider on top
            }
            if (Math.Abs(gain) < 0.05) return;

            int failed = 0;
            string filter = "volume=" + gain.ToString("0.##", CultureInfo.InvariantCulture) + "dB";
            foreach (var f in sounds)
            {
                ct.ThrowIfCancellationRequested();
                string tmp = Path.Combine(dir, "_gain_" + Guid.NewGuid().ToString("N") + Path.GetExtension(f).ToLowerInvariant());
                try
                {
                    int code = MixStore.Run(ffmpegExe, "-hide_banner -loglevel error -y -i \"" + f + "\" -af " + filter + " -map_metadata -1 \"" + tmp + "\"", dir, ct, out _, 30000);
                    if (code != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length == 0) { failed++; continue; }
                    // skins mute things with sounds that hold no audio; ffmpeg writes those back unreadable,
                    // and osu! would then play its default sound. A tiny result is checked before it is used
                    if (new FileInfo(tmp).Length < 16384 && MixStore.Run(ffmpegExe, "-v error -i \"" + tmp + "\" -f null -", dir, ct, out _, 30000) != 0) continue;
                    File.Copy(tmp, f, true);
                }
                finally { try { File.Delete(tmp); } catch (Exception ex) { Log.Hidden(ex); } }
            }
            if (failed > 0) notes?.Add(failed + " sound" + (failed == 1 ? "" : "s") + " couldn't be changed and kept the old volume");
        }
    }
}
