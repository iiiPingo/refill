using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace Refill
{
    // Skins opened for the play area: folders are read where they are (never written), .osk files are unpacked once.
    static class MixCache
    {
        static readonly Dictionary<string, Tuple<string, MixMap>> opened = new Dictionary<string, Tuple<string, MixMap>>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, MixSprite> sprites = new Dictionary<string, MixSprite>(StringComparer.OrdinalIgnoreCase);
        static long spriteBytes;
        static readonly object gate = new object(), unpacking = new object();

        static string Stamp(string path) =>
            (Directory.Exists(path) ? Directory.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(path)).Ticks.ToString(CultureInfo.InvariantCulture);

        // the skin's files and skin.ini, without changing anything
        public static MixMap Open(string path, CancellationToken ct = default(CancellationToken))
        {
            // one at a time: two previews must not unpack the same file over each other
            lock (unpacking) return Unpacked(path, ct);
        }

        static MixMap Unpacked(string path, CancellationToken ct)
        {
            string stamp = Stamp(path);
            lock (gate)
                if (opened.TryGetValue(path, out var had) && had.Item1 == stamp && had.Item2.Files.Values.FirstOrDefault() is MixFile first && File.Exists(first.Source))
                    return had.Item2;
            string name = Path.GetFileNameWithoutExtension(path.TrimEnd('\\', '/'));
            string dir = path;
            if (!Directory.Exists(path))
            {
                dir = Path.Combine(MixStore.WorkRoot, "work-p-" + Math.Abs((path + stamp).GetHashCode()).ToString("x8"));
                if (!OsuPaths.IsValidSkinDir(dir)) { MixStore.Delete(dir); MixStore.Extract(path, dir, ct); }
            }
            else for (int i = 0; i < 4 && !OsuPaths.HasRootSkinFiles(dir); i++)      // Skin\Skin\skin.ini
                {
                    var subs = Directory.EnumerateDirectories(dir).Where(d => OsuPaths.IsValidSkinDir(d)).ToList();
                    if (subs.Count != 1) break;
                    dir = subs[0];
                }
            var map = MixMap.Read(dir, name);
            lock (gate) opened[path] = Tuple.Create(stamp, map);
            return map;
        }

        public static void Forget(string path = null)
        {
            lock (gate)
                if (path == null) { opened.Clear(); sprites.Clear(); spriteBytes = 0; }
                else opened.Remove(path);
        }

        public static MixSprite Sprite(MixFile f, bool doubled)
        {
            string key = f.Source != null ? f.Source + "|" + File.GetLastWriteTimeUtc(f.Source).Ticks : null;
            if (key != null) lock (gate) if (sprites.TryGetValue(key, out var had)) return had;
            MixSprite s = null;
            try { if (f.Length <= 16 * 1024 * 1024) s = MixSprite.Load(f.Read(), doubled ? 2 : 1); }
            catch (Exception ex) { Log.Hidden(ex); }     // a broken picture is left out, as osu! leaves it
            if (key != null)
                lock (gate)
                {
                    if (spriteBytes > 300L * 1024 * 1024) { sprites.Clear(); spriteBytes = 0; }
                    sprites[key] = s;
                    spriteBytes += s == null ? 0 : (long)s.W * s.H * 4;
                }
            return s;
        }
    }

    // one mixed skin as the play area needs it: the pictures, the settings from skin.ini and the sound files.
    // What the skin lacks is drawn plain (osu!'s own default art isn't Refill's to ship).
    sealed class MixLook
    {
        public bool CursorCentre = true, CursorExpand = true, CursorRotate = true, TrailRotate = true;
        public bool OverlayAboveNumber = true, LongTrail, BallFlip = true, BallTint, Layered = true, OldSpinner, SpinnerFade;
        public int CircleOverlap = -2, ScoreOverlap, ComboOverlap;
        public float CursorScale = 1, GainDb, Fps = -1, Version = 1;
        public List<Color> Combos = new List<Color>();
        public Color SliderBorder = Color.White, SliderBall = Color.FromArgb(2, 170, 255), SpinnerColour = Color.FromArgb(100, 100, 100);
        public Color? SliderTrack;

        public MixSprite Cursor, CursorMiddle, CursorTrail, Circle, Overlay, Approach, StartCircle, StartOverlay, EndCircle, EndOverlay,
            Reverse, BallNd, BallSpec, ScorePoint, Lighting,
            SpinBackground, SpinCircle, SpinMetre, SpinApproach, SpinGlow, SpinBottom, SpinTop, SpinMiddle2, SpinMiddle,
            ScoreBarBg;
        public MixSprite[] Overlays, FollowCircle, FollowPoint, Ball, Hit300, Hit100, Hit50, Hit0, ScoreBarFill;
        public MixSprite[] Numbers = new MixSprite[10], ScoreDigits = new MixSprite[10], ComboDigits = new MixSprite[10];
        public MixSprite ScoreX, ComboX;
        public readonly HashSet<string> Plain = new HashSet<string>();      // parts drawn plain because the skin lacks them
        public readonly Dictionary<string, MixFile> Sounds = new Dictionary<string, MixFile>(StringComparer.OrdinalIgnoreCase);
        public bool CustomStartCircle => StartCircle != null;

        MixMap map;

        public static MixLook From(MixMap map, CancellationToken ct = default(CancellationToken))
        {
            var l = new MixLook { map = map };
            l.Read(map.Ini);
            var p = MixPrefixes.From(map.Ini);
            l.CursorScale = map.CursorScale;
            l.GainDb = map.GainDb;

            l.Cursor = l.Get("cursor") ?? l.StandIn("cursor", MixStandIns.Cursor);
            l.CursorMiddle = l.Get("cursormiddle");
            l.LongTrail = l.CursorMiddle != null;
            l.CursorTrail = l.Get("cursortrail") ?? l.StandIn("trail", MixStandIns.Trail);
            ct.ThrowIfCancellationRequested();
            l.Circle = l.Get("hitcircle") ?? l.StandIn("hit circle", MixStandIns.Circle);
            l.Overlays = l.Frames("hitcircleoverlay-", null);
            l.Overlay = l.Get("hitcircleoverlay") ?? l.Overlays?[0] ?? l.StandIn("hit circle ring", MixStandIns.Overlay);
            l.Approach = l.Get("approachcircle") ?? l.StandIn("approach circle", MixStandIns.Approach);
            for (int i = 0; i < 10; i++)
                l.Numbers[i] = l.Get(p.HitCircle + "-" + i) ?? l.StandIn("circle numbers", () => MixStandIns.Digit(i, 52));

            // slider ends: their own picture and ring if the skin has them, else the hit circle's
            l.StartCircle = l.Get("sliderstartcircle");
            l.StartOverlay = l.StartCircle != null ? l.Get("sliderstartcircleoverlay") : l.Overlay;
            l.EndCircle = l.Get("sliderendcircle");
            l.EndOverlay = l.EndCircle != null ? l.Get("sliderendcircleoverlay") : l.Overlay;
            l.Reverse = l.Get("reversearrow") ?? l.StandIn("reverse arrow", MixStandIns.Reverse);
            l.Ball = l.Frames("sliderb", null) ?? l.One("sliderb");
            if (l.Ball == null)
            {
                l.BallNd = l.Get("sliderb-nd");
                l.BallSpec = l.Get("sliderb-spec");
                l.Ball = new[] { l.StandIn("slider ball", MixStandIns.Ball) };
                l.BallTint = true;          // the default ball takes SliderBall's colour
            }
            else if (!l.BallTint) l.SliderBall = Color.White;
            l.FollowCircle = l.Frames("sliderfollowcircle-", "sliderfollowcircle") ?? new[] { l.StandIn("follow circle", MixStandIns.Follow) };
            l.ScorePoint = l.Get("sliderscorepoint") ?? l.StandIn("slider tick", MixStandIns.Tick);
            ct.ThrowIfCancellationRequested();

            l.FollowPoint = l.Frames("followpoint-", "followpoint");
            l.Hit300 = l.Frames("hit300-", "hit300") ?? new[] { l.StandIn("300", () => MixStandIns.Word("300", Color.FromArgb(70, 190, 255))) };
            l.Hit100 = l.Frames("hit100-", "hit100") ?? new[] { l.StandIn("100", () => MixStandIns.Word("100", Color.FromArgb(90, 220, 90))) };
            l.Hit50 = l.Frames("hit50-", "hit50") ?? new[] { l.StandIn("50", () => MixStandIns.Word("50", Color.FromArgb(255, 180, 60))) };
            l.Hit0 = l.Frames("hit0-", "hit0") ?? new[] { l.StandIn("miss", () => MixStandIns.Word("X", Color.FromArgb(240, 70, 70))) };
            l.Lighting = l.Get("lighting");

            l.SpinBackground = l.Get("spinner-background");
            l.SpinCircle = l.Get("spinner-circle");
            l.SpinMetre = l.Get("spinner-metre");
            l.SpinApproach = l.Get("spinner-approachcircle");
            l.SpinGlow = l.Get("spinner-glow");
            l.SpinBottom = l.Get("spinner-bottom");
            l.SpinTop = l.Get("spinner-top");
            l.SpinMiddle2 = l.Get("spinner-middle2");
            l.SpinMiddle = l.Get("spinner-middle");
            // spinner-background makes osu! use the old spinner
            l.OldSpinner = l.SpinBackground != null || (l.SpinCircle != null && l.SpinTop == null);
            if (!l.OldSpinner && l.SpinTop == null && l.SpinMiddle == null && l.SpinBottom == null)
                l.SpinMiddle = l.StandIn("spinner", MixStandIns.Spinner);

            l.ScoreBarBg = l.Get("scorebar-bg");
            l.ScoreBarFill = l.Frames("scorebar-colour-", "scorebar-colour");
            for (int i = 0; i < 10; i++)
            {
                l.ScoreDigits[i] = l.Get(p.Score + "-" + i) ?? l.StandIn("score numbers", () => MixStandIns.Digit(i, 36));
                l.ComboDigits[i] = l.Get(p.Combo + "-" + i) ?? l.ScoreDigits[i];
            }
            l.ScoreX = l.Get(p.Score + "-x");
            l.ComboX = l.Get(p.Combo + "-x") ?? l.StandIn("combo x", () => MixStandIns.Word("x", Color.White));
            ct.ThrowIfCancellationRequested();

            foreach (var kv in map.Files)
                if (kv.Key.IndexOf('/') < 0 && MixManifest.IsAudio(kv.Key))
                {
                    string stem = MixManifest.Stem(kv.Key);
                    // wav wins over mp3 and ogg of the same name
                    if (!l.Sounds.ContainsKey(stem) || kv.Key.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) l.Sounds[stem] = kv.Value;
                }
            l.map = null;
            return l;
        }

        void Read(MixIni ini)
        {
            bool Flag(string key, bool fallback) => ini.Get("General", key) is string v ? v.Trim() == "1" : fallback;
            int Int(string section, string key, int fallback) =>
                double.TryParse(ini.Get(section, key), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? (int)Math.Max(-10000, Math.Min(10000, n)) : fallback;
            CursorCentre = Flag("CursorCentre", true);
            CursorExpand = Flag("CursorExpand", true);
            CursorRotate = Flag("CursorRotate", true);
            TrailRotate = Flag("CursorTrailRotate", true);
            OverlayAboveNumber = Flag("HitCircleOverlayAboveNumber", Flag("HitCircleOverlayAboveNumer", true));
            BallFlip = Flag("SliderBallFlip", true);
            BallTint = Flag("AllowSliderBallTint", false);
            Layered = Flag("LayeredHitSounds", true);
            SpinnerFade = Flag("SpinnerFadePlayfield", false);
            Fps = Int("General", "AnimationFramerate", -1);
            string ver = ini.Get("General", "Version") ?? "1";
            Version = ver.Trim().Equals("latest", StringComparison.OrdinalIgnoreCase) ? 3
                : float.TryParse(ver, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 1;
            CircleOverlap = Int("Fonts", "HitCircleOverlap", -2);
            ScoreOverlap = Int("Fonts", "ScoreOverlap", 0);
            ComboOverlap = Int("Fonts", "ComboOverlap", 0);

            // Combo2 shows first and Combo1 last
            Combos = new List<Color>();
            for (int i = 2; i <= 8; i++) if (Colour(ini, "Combo" + i) is Color c) Combos.Add(c);
            if (Colour(ini, "Combo1") is Color last) Combos.Add(last);
            if (Combos.Count == 0) Combos.AddRange(new[] { Color.FromArgb(0, 202, 0), Color.FromArgb(18, 124, 255), Color.FromArgb(242, 24, 57), Color.FromArgb(255, 192, 0) });
            SliderBorder = Colour(ini, "SliderBorder") ?? SliderBorder;
            SliderTrack = Colour(ini, "SliderTrackOverride");
            SliderBall = Colour(ini, "SliderBall") ?? SliderBall;
            SpinnerColour = Colour(ini, "SpinnerBackground") ?? SpinnerColour;
        }

        static Color? Colour(MixIni ini, string key)
        {
            var parts = ini.Get("Colours", key)?.Split(',');
            if (parts == null || parts.Length < 3) return null;
            var v = new int[3];
            for (int i = 0; i < 3; i++)
            {
                if (!int.TryParse(parts[i].Trim(), out v[i])) return null;
                v[i] = Math.Max(0, Math.Min(255, v[i]));
            }
            return Color.FromArgb(v[0], v[1], v[2]);
        }

        static readonly string[] Exts = { ".png", ".jpg", ".jpeg" };

        // the @2x picture if there is one, as osu! does on a normal screen
        MixSprite Get(string name)
        {
            foreach (var at in new[] { "@2x", "" })
                foreach (var e in Exts)
                    if (map.Files.TryGetValue(name + at + e, out var f) && MixCache.Sprite(f, at.Length > 0) is MixSprite s) return s;
            return null;
        }

        MixSprite[] One(string name) => Get(name) is MixSprite s ? new[] { s } : null;

        // name0, name1 ... (or name-0 ...); else the single picture called still
        MixSprite[] Frames(string name, string still)
        {
            var list = new List<MixSprite>();
            for (int i = 0; i < 240; i++)
            {
                var s = Get(name + i);
                if (s == null) break;
                list.Add(s);
            }
            if (list.Count > 0) return list.ToArray();
            return still == null ? null : One(still);
        }

        MixSprite StandIn(string what, Func<MixSprite> make)
        {
            Plain.Add(what);
            return make();
        }

        // which frame of an animation is up
        public static MixSprite Frame(MixSprite[] frames, double ms, float fps, bool loop = true)
        {
            if (frames == null || frames.Length == 0) return null;
            if (fps <= 0) fps = frames.Length;          // -1: all frames in one second
            int i = (int)(Math.Max(0, ms) * fps / 1000);
            return frames[loop ? i % frames.Length : Math.Min(i, frames.Length - 1)];
        }

        // the hitsound files a hit plays: the skin's normal set, then its soft one
        public List<MixFile> HitSounds(string addition)
        {
            var names = new List<string>();
            if (addition == null || Layered) names.Add("hitnormal");
            if (addition != null) names.Add("hit" + addition);
            var found = new List<MixFile>();
            foreach (var n in names)
            {
                if (Sounds.TryGetValue("normal-" + n, out var f) || Sounds.TryGetValue("soft-" + n, out f) || Sounds.TryGetValue("drum-" + n, out f))
                    found.Add(f);
            }
            return found;
        }
    }

    // plain stand-ins for what a skin lacks, drawn by Refill
    static class MixStandIns
    {
        static MixSprite Draw(int w, int h, Action<Graphics> paint)
        {
            using (var b = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(b))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAlias;
                    paint(g);
                }
                return MixSprite.From(b, 1);
            }
        }

        static MixSprite Disc(int size, Color fill, float ring, Color edge, int inset = 4) => Draw(size, size, g =>
        {
            var r = new RectangleF(inset, inset, size - 2 * inset, size - 2 * inset);
            if (fill.A > 0) using (var b = new SolidBrush(fill)) g.FillEllipse(b, r);
            if (ring > 0) using (var p = new Pen(edge, ring)) g.DrawEllipse(p, RectangleF.Inflate(r, -ring / 2, -ring / 2));
        });

        public static MixSprite Cursor() => Disc(40, Color.FromArgb(235, 255, 214, 90), 5, Color.White);
        public static MixSprite Trail() => Disc(18, Color.FromArgb(110, 255, 214, 90), 0, Color.Empty, 3);
        public static MixSprite Circle() => Disc(128, Color.FromArgb(200, 235, 235, 235), 0, Color.Empty, 5);
        public static MixSprite Overlay() => Disc(128, Color.Empty, 8, Color.White, 5);
        public static MixSprite Approach() => Disc(126, Color.Empty, 4, Color.White, 1);
        public static MixSprite Follow() => Disc(256, Color.Empty, 8, Color.FromArgb(255, 160, 60), 4);
        public static MixSprite Ball() => Disc(118, Color.White, 10, Color.FromArgb(200, 255, 255, 255), 8);
        public static MixSprite Tick() => Disc(16, Color.White, 0, Color.Empty, 3);
        public static MixSprite Spinner() => Draw(384, 384, g =>
        {
            using (var p = new Pen(Color.FromArgb(200, 255, 255, 255), 8)) g.DrawEllipse(p, 12, 12, 360, 360);
            using (var b = new SolidBrush(Color.White)) { g.FillEllipse(b, 182, 182, 20, 20); g.FillRectangle(b, 189, 30, 6, 60); }
        });
        public static MixSprite Reverse() => Draw(128, 128, g =>
        {
            using (var p = new Pen(Color.White, 10) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLines(p, new[] { new PointF(48, 36), new PointF(84, 64), new PointF(48, 92) });
        });
        public static MixSprite Digit(int i, float px) => Word(i.ToString(CultureInfo.InvariantCulture), Color.White, px);

        public static MixSprite Word(string text, Color c, float px = 40)
        {
            using (var f = new Font(FontFamily.GenericSansSerif, px, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                int w = Math.Max(1, (int)(px * .66f * text.Length) + 4), h = Math.Max(1, (int)(px * 1.2f));
                return Draw(w, h, g =>
                {
                    using (var b = new SolidBrush(c))
                    using (var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(text, f, b, new RectangleF(-px, -px, w + 2 * px, h + 2 * px), sf);   // a tight box drops the line
                });
            }
        }
    }
}
