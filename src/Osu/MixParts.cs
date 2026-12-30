using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Refill
{
    // The groups the skin mixer can take from another skin. Finer than Pour's: the trail apart from the cursor, and
    // circles, sliders and numbers apart from each other. "Cursor" and "Gameplay" are Pour's own two names for the whole
    // of each, so its presets read straight in.
    [Flags]
    enum MixPart
    {
        None = 0,
        Hitsounds = 1,
        MenuAudio = 2,
        Interface = 4,
        CursorHead = 8,
        Trail = 16,
        Circles = 32,
        Sliders = 64,
        Numbers = 128,
        Extras = 256,       // judgements, follow points, spinner and the rest of gameplay
        Cursor = CursorHead | Trail,
        Gameplay = Circles | Sliders | Numbers | Extras,
        All = 511
    }

    sealed class MixPrefixes
    {
        public string HitCircle = "default", Score = "score", Combo = "score";

        public static MixPrefixes From(MixIni ini)
        {
            var p = new MixPrefixes();
            if (ini == null) return p;
            p.HitCircle = Norm(ini.Get("Fonts", "HitCirclePrefix"), p.HitCircle);
            p.Score = Norm(ini.Get("Fonts", "ScorePrefix"), p.Score);
            p.Combo = Norm(ini.Get("Fonts", "ComboPrefix"), p.Combo);
            return p;
        }

        static string Norm(string v, string fallback)
        {
            v = (v ?? "").Replace('\\', '/').Trim().Trim('/').ToLowerInvariant();
            while (v.StartsWith("./")) v = v.Substring(2);
            return v.Length == 0 ? fallback : v;
        }
    }

    // which files and skin.ini keys belong to which group
    static class MixManifest
    {
        public static readonly MixPart[] Parts =
        {
            MixPart.CursorHead, MixPart.Trail, MixPart.Circles, MixPart.Sliders, MixPart.Numbers, MixPart.Extras,
            MixPart.Hitsounds, MixPart.MenuAudio, MixPart.Interface
        };

        public static string Label(MixPart p)
        {
            switch (p)
            {
                case MixPart.CursorHead: return "Cursor";
                case MixPart.Trail: return "Cursor trail";
                case MixPart.Circles: return "Hit circles";
                case MixPart.Sliders: return "Sliders";
                case MixPart.Numbers: return "Circle numbers";
                case MixPart.Extras: return "Judgements and spinner";
                case MixPart.Hitsounds: return "Hitsounds";
                case MixPart.MenuAudio: return "Menu audio";
                case MixPart.Interface: return "Interface";
                default: return "";
            }
        }

        // "cursor, sliders": whole groups by their one name
        public static string Describe(MixPart parts)
        {
            var names = new List<string>();
            if ((parts & MixPart.Cursor) == MixPart.Cursor) { names.Add("cursor"); parts &= ~MixPart.Cursor; }
            if ((parts & MixPart.Gameplay) == MixPart.Gameplay) { names.Add("gameplay"); parts &= ~MixPart.Gameplay; }
            names.AddRange(Parts.Where(p => (parts & p) != 0).Select(p => Label(p).ToLowerInvariant()));
            return string.Join(", ", names);
        }

        public static readonly string[] AudioExts = { ".wav", ".mp3", ".ogg" };
        public static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg" };

        public static bool IsAudio(string path) => AudioExts.Contains(Path.GetExtension(path).ToLowerInvariant());
        public static bool IsImage(string path) => ImageExts.Contains(Path.GetExtension(path).ToLowerInvariant());

        static Regex Rx(string pattern) => new Regex(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);

        static readonly Regex HitsoundRx = Rx(@"^((normal|soft|drum)-(hitnormal|hitwhistle|hitfinish|hitclap|sliderslide|slidertick|sliderwhistle)\d*|combobreak|failsound|sectionpass|sectionfail|spinnerspin|spinnerbonus(-max)?|spinner-osu|comboburst(-\d+)?)$");
        static readonly Regex MenuAudioRx = Rx(@"^(menu.*|back-button.*|click-.*|applause|pause-.*|welcome.*|seeya|check-.*|select-.*|shutter|key-.*|readys|count.*|gos|match-.*|heartbeat|nightcore-.*|sliderbar|metronome.*)$");
        static readonly Regex InterfaceRx = Rx(@"^(menu-.*|mode-.*|selection-.*|button-.*|options-.*|songselect-.*|back-button.*|welcome_text|scorebar-.*|score-.*|scoreentry-.*|combo-.*|inputoverlay-.*|skip(-\d+)?|play-skip.*|play-warningarrow.*|play-unranked|multi-skipped|arrow-.*|section-.*|star\d?(-\d+)?|count[123](-\d+)?|go(-\d+)?|ready(-\d+)?|pause-.*|fail-.*|ranking-.*|masking-border)$");
        static readonly Regex HeadRx = Rx(@"^cursor(-smoke|expand|-ripple)?(-\d+)?$");
        // cursormiddle goes with the trail: whether a skin has one is what makes osu! draw its trail long or dotted
        static readonly Regex TrailRx = Rx(@"^cursor(trail|middle)(-\d+)?$");
        static readonly Regex CirclesRx = Rx(@"^(hitcircle|hitcircleoverlay|hitcircleselect|approachcircle)(-\d+)?$");
        static readonly Regex SlidersRx = Rx(@"^((sliderfollowcircle|sliderstartcircle|sliderstartcircleoverlay|sliderendcircle|sliderendcircleoverlay|sliderscorepoint|sliderpoint10|sliderpoint30|sliderendmiss|slidertickmiss|reversearrow)(-\d+)?|sliderb.*)$");
        static readonly Regex ExtrasRx = Rx(@"^((followpoint|hit0|hit50|hit100|hit100k|hit300|hit300g|hit300k|particle50|particle100|particle300|lighting|comboburst|circularmetre)(-\d+)?|spinner-.*)$");
        static readonly Regex ModeRx = Rx(@"^(taiko.*|pippidon.*|fruit-.*|mania-.*|comboburst-(fruits|mania).*|lighting[ln](-\d+)?)$");
        static readonly Regex DigitRx = Rx(@"^(\d|comma|dot|percent|x)$");
        static readonly Regex FrameRx = Rx(@"(-\d+|(?<=sliderb)\d+)$");

        // lower case, '/' separators, no extension and no @2x
        public static string Stem(string relativePath)
        {
            string r = (relativePath ?? "").Replace('\\', '/').TrimStart('/').ToLowerInvariant();
            string ext = Path.GetExtension(r);
            r = r.Substring(0, r.Length - ext.Length);
            if (r.EndsWith("@2x")) r = r.Substring(0, r.Length - 3);
            return r;
        }

        // one element with all its variants: any extension, @2x and animation frames
        public static string ElementKey(string relativePath)
        {
            string kind = IsAudio(relativePath) ? "a:" : "i:";
            return kind + FrameRx.Replace(Stem(relativePath), "");
        }

        static bool IsDigitOf(string stem, string prefix) =>
            stem.Length > prefix.Length + 1 && stem.StartsWith(prefix + "-", StringComparison.Ordinal) && DigitRx.IsMatch(stem.Substring(prefix.Length + 1));

        public static bool IsModeAsset(string relativePath)
        {
            if (!IsAudio(relativePath) && !IsImage(relativePath)) return false;
            string stem = Stem(relativePath);
            return stem.IndexOf('/') < 0 && ModeRx.IsMatch(stem);
        }

        // a file can serve two groups (a skin that reuses its circle numbers as the combo font)
        public static MixPart Classify(string relativePath, MixPrefixes prefixes = null)
        {
            prefixes = prefixes ?? new MixPrefixes();
            bool audio = IsAudio(relativePath), image = IsImage(relativePath);
            if (!audio && !image) return MixPart.None;
            string stem = Stem(relativePath);
            bool root = stem.IndexOf('/') < 0;
            if (root && ModeRx.IsMatch(stem)) return MixPart.None;

            if (audio)
            {
                if (!root) return MixPart.None;
                if (HitsoundRx.IsMatch(stem)) return MixPart.Hitsounds;
                return MenuAudioRx.IsMatch(stem) ? MixPart.MenuAudio : MixPart.None;
            }

            var parts = MixPart.None;
            if (IsDigitOf(stem, prefixes.HitCircle)) parts |= MixPart.Numbers;
            if (IsDigitOf(stem, prefixes.Score) || IsDigitOf(stem, prefixes.Combo)) parts |= MixPart.Interface;
            if (root)
            {
                if (TrailRx.IsMatch(stem)) parts |= MixPart.Trail;
                else if (HeadRx.IsMatch(stem)) parts |= MixPart.CursorHead;
                else if (CirclesRx.IsMatch(stem)) parts |= MixPart.Circles;
                else if (SlidersRx.IsMatch(stem)) parts |= MixPart.Sliders;
                else if (ExtrasRx.IsMatch(stem)) parts |= MixPart.Extras;
                else if (InterfaceRx.IsMatch(stem)) parts |= MixPart.Interface;
            }
            return parts;
        }

        static readonly Dictionary<MixPart, string[]> Keys = new Dictionary<MixPart, string[]>
        {
            [MixPart.Hitsounds] = new[] { "General.LayeredHitSounds", "General.SpinnerFrequencyModulate" },
            [MixPart.MenuAudio] = new string[0],
            [MixPart.Interface] = new[]
            {
                "Fonts.ScorePrefix", "Fonts.ScoreOverlap", "Fonts.ComboPrefix", "Fonts.ComboOverlap",
                "Colours.SongSelectActiveText", "Colours.SongSelectInactiveText", "Colours.MenuGlow", "Colours.InputOverlayText"
            },
            [MixPart.CursorHead] = new[] { "General.CursorExpand", "General.CursorRotate", "General.CursorCentre" },
            [MixPart.Trail] = new[] { "General.CursorTrailRotate" },
            [MixPart.Circles] = new[]
            {
                "General.HitCircleOverlayAboveNumber", "General.HitCircleOverlayAboveNumer",
                "Colours.Combo1", "Colours.Combo2", "Colours.Combo3", "Colours.Combo4", "Colours.Combo5", "Colours.Combo6", "Colours.Combo7", "Colours.Combo8"
            },
            [MixPart.Sliders] = new[]
            {
                "General.SliderBallFlip", "General.SliderBallFrames", "General.SliderStyle", "General.AllowSliderBallTint",
                "Colours.SliderBall", "Colours.SliderBallTint", "Colours.SliderBorder", "Colours.SliderTrackOverride"
            },
            [MixPart.Numbers] = new[] { "Fonts.HitCirclePrefix", "Fonts.HitCircleOverlap" },
            [MixPart.Extras] = new[]
            {
                "General.AnimationFramerate", "General.CustomComboBurstSounds", "General.ComboBurstRandom",
                "General.SpinnerFadePlayfield", "General.SpinnerNoBlink", "Colours.SpinnerBackground"
            }
        };

        // (section, key) pairs owned by the given groups
        public static IEnumerable<Tuple<string, string>> IniKeys(MixPart parts) =>
            Parts.Where(p => (parts & p) != 0).SelectMany(p => Keys[p])
                .Select(k => { int dot = k.IndexOf('.'); return Tuple.Create(k.Substring(0, dot), k.Substring(dot + 1)); });

        // every file under a skin folder, as '/' relative paths
        public static List<string> Files(string skinDir)
        {
            string root = Path.GetFullPath(skinDir).TrimEnd('\\', '/');
            return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(f => f.Substring(root.Length + 1).Replace('\\', '/'))
                .Where(f => !f.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        public static string Full(string dir, string relative) => Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    // ---------------------------------------------------------------- the skins the mixer can pick from
    sealed class MixSkinEntry
    {
        public string Path;
        public string Name;         // folder or file name: what osu! lists it as
        public string Author;
        // lazer exports "Name (Creator).osk": the creator is shown beside the name, and kept out of the names made from it
        public string Title => Plain(Name, Author);
        public static string Plain(string name, string author)
        {
            if (string.IsNullOrWhiteSpace(author)) return name;
            foreach (char c in System.IO.Path.GetInvalidFileNameChars()) author = author.Replace(c, '_');
            string end = " (" + author.Trim() + ")";
            return name.Length > end.Length && name.EndsWith(end, StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - end.Length).TrimEnd() : name;
        }
        public string Kind;         // Stable | Downloaded | Lazer | Made | File
        public bool IsFolder;
        public DateTime Modified;

        public static MixSkinEntry From(string path, string kind = "File")
        {
            bool folder = Directory.Exists(path);
            string author = null;
            if (!folder) try { author = MixIni.FromOsk(path)?.Author; } catch (Exception ex) { Log.Hidden(ex); }
            return new MixSkinEntry
            {
                Path = System.IO.Path.GetFullPath(path),
                Name = folder ? System.IO.Path.GetFileName(path.TrimEnd('\\', '/')) : System.IO.Path.GetFileNameWithoutExtension(path),
                Kind = kind,
                Author = author,
                IsFolder = folder,
                Modified = folder ? Directory.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(path)
            };
        }

        public string Badge => Kind == "Stable" ? "osu! stable" : Kind == "Lazer" ? "Lazer export" : Kind == "Made" ? "Made by you" : Kind == "Downloaded" ? "Downloaded" : IsFolder ? "Your folder" : "Your .osk";

        public bool Matches(string search)
        {
            if (string.IsNullOrWhiteSpace(search)) return true;
            string all = Name + " " + Author + " " + Badge;
            return search.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .All(w => all.IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0);
        }

        // changes when a skin is added to or taken from any of these folders
        public static string Stamp(params string[] dirs) =>
            string.Join("|", dirs.Select(d => { try { return d != null && Directory.Exists(d) ? Directory.GetLastWriteTimeUtc(d).Ticks.ToString() : ""; } catch (Exception ex) { Log.Hidden(ex); return ""; } }));

        // folders and .osk files from every place Refill knows about; only read, never written
        public static List<MixSkinEntry> Scan(string stableRoot, string downloadedDir, string lazerRoot, string madeDir)
        {
            var found = new List<MixSkinEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Add(string path, string kind)
            {
                try
                {
                    var e = From(path, kind);
                    if (e.Name.Length == 0 || e.Name.StartsWith(".") || e.Name.StartsWith("_") || e.Name.Equals("Default", StringComparison.OrdinalIgnoreCase)) return;
                    if (e.IsFolder && !OsuPaths.IsValidSkinDir(path)) return;   // empty folders such as "User"
                    if (e.IsFolder && MixIni.FindIn(path) is string ini) e.Author = MixIni.Load(ini).Author;
                    if (seen.Add(e.Path)) found.Add(e);
                }
                catch (Exception ex) { Log.Hidden(ex); }
            }

            void Folder(string dir, string kind, bool folders, bool archives)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                try
                {
                    if (folders) foreach (var d in Directory.EnumerateDirectories(dir)) Add(d, kind);
                    if (archives) foreach (var f in Directory.EnumerateFiles(dir, "*.osk")) Add(f, kind);
                }
                catch (Exception ex) { Log.Hidden(ex); }
            }

            Folder(OsuPaths.StableSkinsDir(stableRoot), "Stable", true, true);
            Folder(downloadedDir, "Downloaded", true, true);
            Folder(OsuPaths.LazerExportsDir(lazerRoot), "Lazer", false, true);
            Folder(madeDir, "Made", false, true);
            return found.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(e => e.Kind, StringComparer.Ordinal).ToList();
        }
    }
}
