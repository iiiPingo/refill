// Ported from Pour (the same author's video app): the engine behind the Practice tab.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // The engine behind the BeatSnap tab on the osu! page: make a practice difficulty of a beatmap by changing its
    // speed (rate / BPM), HP, CS, AR and OD, with a matching audio file. No UI in here.
    //
    // This is a port of the behaviour of osu!beatsnap (MIT, (c) 2026 ISdook, https://github.com/ISdook/osu-beatsnap), which is
    // itself a rebuild of osu-trainer (MIT, FunOrange). Every number goes through the invariant culture. Differences from
    // osu!beatsnap: the audio is made with the Media engine's ffmpeg instead of SoundTouch + LAME, and there is no
    // global hotkey and nothing writes into lazer's database. It is part of an optional add-on (see BeatSnapAddon.cs).

    enum BsMode { Osu = 0, Taiko = 1, Catch = 2, Mania = 3 }

    sealed class BsParseException : Exception { public BsParseException(string m) : base(m) { } }

    // one "Key: Value" line of [General] / [Metadata] / [Difficulty]; anything else is kept as it was
    sealed class BsKv
    {
        public string Key, Value, Raw;
        public static BsKv Parse(string line)
        {
            string t = line.Trim();
            int i = t.IndexOf(':');
            if (t.Length == 0 || t.StartsWith("//", StringComparison.Ordinal) || i <= 0) return new BsKv { Key = null, Value = "", Raw = line };
            return new BsKv { Key = t.Substring(0, i).Trim(), Value = t.Substring(i + 1).Trim(), Raw = line };
        }
    }

    sealed class BsTiming
    {
        public int Time; public decimal Beat; public int Meter, SampleSet, SampleIndex, Volume, Effects; public bool Uninherited;
        public BsTiming Copy() => (BsTiming)MemberwiseClone();
        public string Serialize() => string.Join(",", Time.ToString(CultureInfo.InvariantCulture), Beat.ToString(CultureInfo.InvariantCulture),
            Meter.ToString(CultureInfo.InvariantCulture), SampleSet.ToString(CultureInfo.InvariantCulture), SampleIndex.ToString(CultureInfo.InvariantCulture),
            Volume.ToString(CultureInfo.InvariantCulture), Uninherited ? "1" : "0", Effects.ToString(CultureInfo.InvariantCulture));
    }

    // a [HitObjects] line: only the times are understood, the rest is carried over untouched
    sealed class BsHit
    {
        readonly string[] f;
        public int Time, Type;
        public BsHit(string[] fields)
        {
            if (fields == null || fields.Length < 4) throw new BsParseException("hit object needs at least x,y,time,type");
            f = (string[])fields.Clone();
            Time = Int(f[2]);
            Type = Int(f[3]);
        }
        public bool IsSpinner => (Type & 8) != 0;
        bool Timed => IsSpinner || (Type & 128) != 0;      // spinners and mania holds have an end time

        public BsHit WithRate(decimal rate)
        {
            var n = (string[])f.Clone();
            n[2] = BsMath.Scale(Time, rate).ToString(CultureInfo.InvariantCulture);
            if (Timed && n.Length >= 6)
            {
                string tail = n[5];
                int colon = tail.IndexOf(':');
                string end = BsMath.Scale(Int(colon >= 0 ? tail.Substring(0, colon) : tail), rate).ToString(CultureInfo.InvariantCulture);
                n[5] = colon >= 0 ? end + tail.Substring(colon) : end;
            }
            return new BsHit(n);
        }
        public string Serialize() => string.Join(",", f);
        internal static int Int(string s)
        {
            if (decimal.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return (int)d;
            throw new BsParseException("not a number: '" + s + "'");
        }
    }

    // an [Events] line. Background and storyboard lines never move; videos and breaks do
    sealed class BsEvent
    {
        public char Kind;            // B background, V video, K break, R anything else (kept verbatim)
        public int A, B;             // video start | break start and end
        public string File = "", Line = "";
        public int? X, Y;
        public BsEvent Scaled(decimal rate)
        {
            if (Kind == 'V') return new BsEvent { Kind = Kind, A = BsMath.Scale(A, rate), File = File };
            if (Kind == 'K') return new BsEvent { Kind = Kind, A = BsMath.Scale(A, rate), B = BsMath.Scale(B, rate) };
            return this;
        }
        public string Serialize()
        {
            var ic = CultureInfo.InvariantCulture;
            switch (Kind)
            {
                case 'B': return X.HasValue && Y.HasValue ? "0," + A.ToString(ic) + ",\"" + File + "\"," + X.Value.ToString(ic) + "," + Y.Value.ToString(ic) : "0," + A.ToString(ic) + ",\"" + File + "\"";
                case 'V': return "Video," + A.ToString(ic) + ",\"" + File + "\"";      // offsets are dropped, like osu!beatsnap
                case 'K': return "2," + A.ToString(ic) + "," + B.ToString(ic);
                default: return Line;
            }
        }
    }

    // what was read from the .osu file; never changed afterwards, so any number of rate changes cannot drift
    sealed class BsSource
    {
        public List<BsKv> General = new List<BsKv>(), Metadata = new List<BsKv>(), Difficulty = new List<BsKv>();
        public List<string> Editor = new List<string>(), Colours = new List<string>();
        public List<BsEvent> Events = new List<BsEvent>();
        public List<BsTiming> Timing = new List<BsTiming>();
        public List<BsHit> Hits = new List<BsHit>();
        public List<KeyValuePair<string, List<string>>> Extra = new List<KeyValuePair<string, List<string>>>();
        public bool HasAr = true;
    }

    struct BsBpm
    {
        public decimal Bpm, Min, Max;
        public BsBpm(decimal b, decimal lo, decimal hi) { Bpm = b; Min = lo; Max = hi; }
    }

    static class BsMath
    {
        public const decimal MinRate = 0.1m, MaxRate = 5.0m, RateEpsilon = 0.001m, DoubleTime = 1.5m;

        public static int Scale(int t, decimal rate) => (int)((decimal)t / rate);      // truncates, like osu-trainer
        public static decimal Clamp(decimal v, decimal lo, decimal hi) => v < lo ? lo : v > hi ? hi : v;

        public static decimal ArToMs(decimal ar) => ar <= 5m ? 1800m - 120m * ar : 1200m - 150m * (ar - 5m);

        // walks AR 0..11 in 0.1 steps and stops when it stops getting closer: ties round down, no match gives 300
        public static decimal MsToAr(decimal ms)
        {
            decimal best = decimal.MaxValue;
            for (int ar = 0; ar <= 110; ar++)
            {
                decimal diff = Math.Abs(ArToMs(ar / 10m) - ms);
                if (diff >= best) return (ar - 1) / 10m;
                best = diff;
            }
            return 300m;
        }

        public static decimal ScaledAr(decimal ar, decimal rate)
        {
            if (rate <= 0m) throw new ArgumentOutOfRangeException("rate");
            return Clamp(MsToAr(ArToMs(ar) / rate), 0m, 11m);
        }

        public static decimal OdToMs(decimal od) => -6m * od + 79.5m;
        public static decimal MsToOd(decimal ms) => (79.5m - ms) / 6m;

        public static decimal ScaledOd(decimal od, decimal rate)
        {
            if (rate <= 0m) throw new ArgumentOutOfRangeException("rate");
            return Clamp(Math.Round(MsToOd(OdToMs(od) / rate) * 10m) / 10m, 0m, 11m);
        }

        public static decimal HardRockCs(decimal cs) => cs * 1.3m;     // not clamped, like the original

        // time-weighted dominant BPM; only red lines count, each lasts until the next one (the last until the last object)
        public static BsBpm Bpm(IList<BsTiming> timing, IList<BsHit> hits)
        {
            var red = timing.Where(t => t.Uninherited && t.Beat > 0m).ToList();
            if (red.Count == 0) return new BsBpm(0, 0, 0);
            int last = hits.Count == 0 ? 0 : hits[hits.Count - 1].Time;
            var order = new List<decimal>();
            var dur = new Dictionary<decimal, long>();
            for (int i = 0; i < red.Count; i++)
            {
                long d = i < red.Count - 1 ? (long)red[i + 1].Time - red[i].Time : Math.Max(0L, (long)last - red[i].Time);
                if (!dur.ContainsKey(red[i].Beat)) { dur[red[i].Beat] = 0; order.Add(red[i].Beat); }
                dur[red[i].Beat] += d;
            }
            decimal dom = order[0];
            foreach (var b in order) if (dur[b] > dur[dom]) dom = b;
            return new BsBpm(60000m / dom, 60000m / red.Max(t => t.Beat), 60000m / red.Min(t => t.Beat));
        }

        public static string Safe(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            foreach (char c in text) if ("\"*\\/?<>|:".IndexOf(c) < 0) sb.Append(c);
            return sb.ToString();
        }
    }

    // a beatmap: the untouched source plus a working copy that edits are applied to
    sealed class BsMap
    {
        public BsSource Src;
        public string Filename = "";
        public string OutputFileName;
        public decimal Rate = 1m;
        public decimal HP, CS, AR, OD;
        public string AudioFilename = "", Version = "", Tags = "";
        public int PreviewTime = -1;
        public bool SpinnersRemoved;
        public List<BsTiming> Timing = new List<BsTiming>();
        public List<BsHit> Hits = new List<BsHit>();
        public List<BsEvent> Events = new List<BsEvent>();
        List<BsKv> metadata = new List<BsKv>();

        public const string Header = "osu file format v";

        public static BsMap Parse(string text, string filename)
        {
            if (text == null) throw new ArgumentNullException("text");
            string[] lines = text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
            int i = 0;
            while (i < lines.Length && lines[i].Trim('﻿', ' ', '\t').Length == 0) i++;
            if (i >= lines.Length) throw new BsParseException("file is empty");
            if (!lines[i].Trim('﻿', ' ', '\t').StartsWith(Header, StringComparison.OrdinalIgnoreCase)) throw new BsParseException("not an osu! beatmap");
            i++;

            var sections = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var extraOrder = new List<string>();
            var known = new[] { "General", "Editor", "Metadata", "Difficulty", "Events", "TimingPoints", "Colours", "HitObjects" };
            List<string> cur = null;
            for (; i < lines.Length; i++)
            {
                string t = lines[i].Trim();
                if (t.Length > 2 && t[0] == '[' && t[t.Length - 1] == ']')
                {
                    string name = t.Substring(1, t.Length - 2);
                    if (!sections.TryGetValue(name, out cur))
                    {
                        cur = new List<string>();
                        sections[name] = cur;
                        if (!known.Contains(name, StringComparer.OrdinalIgnoreCase)) extraOrder.Add(name);
                    }
                    continue;
                }
                if (cur != null) cur.Add(lines[i]);
            }
            if (!sections.ContainsKey("General")) throw new BsParseException("[General] section is missing");

            Func<string, List<string>> get = n => sections.TryGetValue(n, out var l) ? l : new List<string>();
            Func<IEnumerable<string>, List<string>> nonBlank = ls => ls.Where(l => l.Trim().Length > 0).ToList();
            Func<string, List<BsKv>> kv = n => nonBlank(get(n)).Select(BsKv.Parse).ToList();

            var src = new BsSource { General = kv("General"), Metadata = kv("Metadata"), Difficulty = kv("Difficulty"), Editor = nonBlank(get("Editor")), Colours = nonBlank(get("Colours")) };
            if (string.IsNullOrWhiteSpace(Find(src.General, "AudioFilename"))) throw new BsParseException("the map has no audio file");
            src.HasAr = src.Difficulty.Any(l => string.Equals(l.Key, "ApproachRate", StringComparison.OrdinalIgnoreCase));
            src.Events = nonBlank(get("Events")).Select(ParseEvent).ToList();
            foreach (string raw in nonBlank(get("TimingPoints")))
            {
                string line = raw.Trim();
                if (line.StartsWith("//", StringComparison.Ordinal)) continue;
                src.Timing.Add(ParseTiming(line));
            }
            foreach (string raw in nonBlank(get("HitObjects")))
            {
                string line = raw.Trim();
                if (!line.StartsWith("//", StringComparison.Ordinal)) src.Hits.Add(new BsHit(line.Split(',')));
            }
            foreach (string n in extraOrder) src.Extra.Add(new KeyValuePair<string, List<string>>(n, sections[n].ToList()));
            return new BsMap(src, filename);
        }

        public static BsMap ParseFile(string path) => Parse(File.ReadAllText(path, Encoding.UTF8), Path.GetFullPath(path));

        static BsTiming ParseTiming(string line)
        {
            string[] f = line.Split(',');
            if (f.Length < 2) throw new BsParseException("bad timing point: " + line);
            Func<int, int, int> num = (k, def) => f.Length > k ? (int)Dec(f[k]) : def;
            decimal beat = Dec(f[1]);
            return new BsTiming
            {
                Time = (int)Dec(f[0]), Beat = beat, Meter = num(2, 4), SampleSet = num(3, 0), SampleIndex = num(4, 0), Volume = num(5, 100),
                Uninherited = f.Length > 6 ? f[6].Trim() == "1" : beat > 0m,        // v5 has no flag: a negative beat length is a slider velocity
                Effects = num(7, 0)
            };
        }

        static decimal Dec(string s)
        {
            if (decimal.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
            throw new BsParseException("not a number: '" + s + "'");
        }

        static BsEvent ParseEvent(string line)
        {
            string t = line.Trim();
            if (t.StartsWith("//", StringComparison.Ordinal) || line.StartsWith(" ", StringComparison.Ordinal) || line.StartsWith("_", StringComparison.Ordinal))
                return new BsEvent { Kind = 'R', Line = line };
            string[] f = SplitCsv(t);
            try
            {
                if (f.Length >= 3)
                {
                    if (f[0] == "0") return new BsEvent { Kind = 'B', A = BsHit.Int(f[1]), File = f[2], X = f.Length >= 5 ? BsHit.Int(f[3]) : (int?)null, Y = f.Length >= 5 ? BsHit.Int(f[4]) : (int?)null };
                    if (f[0] == "1" || f[0] == "Video") return new BsEvent { Kind = 'V', A = BsHit.Int(f[1]), File = f[2] };
                    if (f[0] == "2") return new BsEvent { Kind = 'K', A = BsHit.Int(f[1]), B = BsHit.Int(f[2]) };
                }
            }
            catch (BsParseException) { }          // a line it can't read is carried over untouched
            return new BsEvent { Kind = 'R', Line = line };
        }

        // splits on commas outside double quotes and drops the quotes
        internal static string[] SplitCsv(string line)
        {
            var fields = new List<string>();
            var sb = new StringBuilder();
            bool quoted = false;
            foreach (char c in line)
            {
                if (c == '"') { quoted = !quoted; continue; }
                if (c == ',' && !quoted) { fields.Add(sb.ToString()); sb.Clear(); continue; }
                sb.Append(c);
            }
            fields.Add(sb.ToString());
            return fields.ToArray();
        }

        internal static string Find(IEnumerable<BsKv> lines, string key) =>
            lines.FirstOrDefault(l => l.Key != null && string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase))?.Value;

        internal static decimal Read(IEnumerable<BsKv> lines, string key, decimal fallback)
        {
            string v = Find(lines, key);
            return v != null && decimal.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;
        }

        BsMap() { }

        public BsMap(BsSource src, string filename)
        {
            Src = src;
            Filename = filename ?? "";
            Timing = src.Timing.ToList();
            Hits = src.Hits.ToList();
            Events = src.Events.ToList();
            metadata = src.Metadata.ToList();
            HP = Read(src.Difficulty, "HPDrainRate", 5m);
            CS = Read(src.Difficulty, "CircleSize", 5m);
            OD = Read(src.Difficulty, "OverallDifficulty", 5m);
            AR = src.HasAr ? Read(src.Difficulty, "ApproachRate", OD) : OD;     // old maps: AR is OD
            AudioFilename = Find(src.General, "AudioFilename") ?? "";
            PreviewTime = (int)Read(src.General, "PreviewTime", -1m);
            Version = Find(src.Metadata, "Version") ?? "";
            Tags = Find(src.Metadata, "Tags") ?? "";
        }

        public BsMap Clone() => new BsMap
        {
            Src = Src, Filename = Filename, OutputFileName = OutputFileName, Rate = Rate, HP = HP, CS = CS, AR = AR, OD = OD,
            AudioFilename = AudioFilename, Version = Version, Tags = Tags, PreviewTime = PreviewTime, SpinnersRemoved = SpinnersRemoved,
            Timing = Timing.ToList(), Hits = Hits.ToList(), Events = Events.ToList(), metadata = metadata.ToList()
        };

        public string Artist => Find(metadata, "Artist") ?? "";
        public string Title => Find(metadata, "Title") ?? "";
        public string Creator => Find(metadata, "Creator") ?? "";
        public int BeatmapID => (int)Read(metadata, "BeatmapID", 0m);
        public BsMode Mode { get { int m = (int)Read(Src.General, "Mode", 0m); return m >= 0 && m <= 3 ? (BsMode)m : BsMode.Osu; } }
        public bool StdOrCatch => Mode != BsMode.Taiko && Mode != BsMode.Mania;
        public int HitCount => Hits.Count;
        public string Background => Events.Where(e => e.Kind == 'B').Select(e => e.File).FirstOrDefault();
        public BsBpm Bpms => BsMath.Bpm(Timing, Hits);
        public BsBpm OriginalBpms => BsMath.Bpm(Src.Timing, Src.Hits);

        public static readonly string[] GeneratedTags = { "osubeatsnap", "osutrainer" };      // osu-trainer's tag counts too
        public bool Generated => Tags.Split(' ').Any(t => GeneratedTags.Any(g => string.Equals(t, g, StringComparison.OrdinalIgnoreCase)));

        void SetMeta(string key, string value)
        {
            int i = metadata.FindIndex(l => string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase));
            var line = new BsKv { Key = key, Value = value, Raw = key + ":" + value };
            if (i >= 0) metadata[i] = line; else metadata.Add(line);
        }

        // a stand-alone map: osu!lazer would replace an existing set that has the same set id
        // a new difficulty inside an existing set: no id of its own
        public void ClearBeatmapId() { SetMeta("BeatmapID", "0"); }

        public void DetachOnlineIds() { SetMeta("BeatmapID", "0"); SetMeta("BeatmapSetID", "-1"); }

        // every timestamp is recomputed from the source: int(t / rate); only red lines change their beat length
        public void SetRate(decimal rate)
        {
            if (rate <= 0m) throw new ArgumentOutOfRangeException("rate");
            Timing = Src.Timing.Select(t => { var c = t.Copy(); c.Time = BsMath.Scale(t.Time, rate); if (t.Uninherited) c.Beat = t.Beat / rate; return c; }).ToList();
            Hits = Src.Hits.Where(h => !(SpinnersRemoved && h.IsSpinner)).Select(h => h.WithRate(rate)).ToList();
            Events = Src.Events.Select(e => e.Scaled(rate)).ToList();
            int prev = (int)Read(Src.General, "PreviewTime", -1m);
            PreviewTime = prev < 0 ? prev : (int)((1m / rate) * prev);
            Rate = rate;
        }

        public void RemoveSpinners() { SpinnersRemoved = true; Hits = Hits.Where(h => !h.IsSpinner).ToList(); }

        // ---- writing
        const string NL = "\r\n";
        static string Num(decimal d) => d.ToString("0.############", CultureInfo.InvariantCulture);
        static bool Is(BsKv l, string key) => l.Key != null && string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase);

        public string Serialize()
        {
            var sb = new StringBuilder();
            Action<string> line = s => sb.Append(s).Append(NL);
            line(Header + "14"); line("");

            line("[General]");
            bool audio = false, prev = false;
            foreach (var l in Src.General)
            {
                if (Is(l, "AudioFilename")) { audio = true; line("AudioFilename: " + AudioFilename); }
                else if (Is(l, "PreviewTime")) { prev = true; line("PreviewTime: " + PreviewTime.ToString(CultureInfo.InvariantCulture)); }
                else line(l.Raw);
            }
            if (!audio) line("AudioFilename: " + AudioFilename);
            if (!prev && PreviewTime >= 0) line("PreviewTime: " + PreviewTime.ToString(CultureInfo.InvariantCulture));
            line("");

            line("[Editor]"); foreach (var l in Src.Editor) line(l); line("");

            line("[Metadata]");
            bool ver = false, tags = false;
            foreach (var l in metadata)
            {
                if (Is(l, "Version")) { ver = true; line("Version:" + Version); }
                else if (Is(l, "Tags")) { tags = true; line("Tags:" + Tags); }
                else line(l.Raw);
            }
            if (!ver) line("Version:" + Version);
            if (!tags && Tags.Length > 0) line("Tags:" + Tags);
            line("");

            line("[Difficulty]");
            bool hp = false, cs = false, ar = false, od = false;
            foreach (var l in Src.Difficulty)
            {
                if (Is(l, "HPDrainRate")) { hp = true; line("HPDrainRate:" + Num(HP)); }
                else if (Is(l, "CircleSize")) { cs = true; line("CircleSize:" + Num(CS)); }
                else if (Is(l, "ApproachRate")) { ar = true; line("ApproachRate:" + Num(AR)); }
                else if (Is(l, "OverallDifficulty")) { od = true; line("OverallDifficulty:" + Num(OD)); }
                else line(l.Raw);
            }
            if (!hp) line("HPDrainRate:" + Num(HP));
            if (!cs) line("CircleSize:" + Num(CS));
            if (!od) line("OverallDifficulty:" + Num(OD));
            if (!ar) line("ApproachRate:" + Num(AR));
            line("");

            line("[Events]"); foreach (var e in Events) line(e.Serialize()); line("");
            line("[TimingPoints]"); foreach (var t in Timing) line(t.Serialize()); line("");
            line("[Colours]"); foreach (var l in Src.Colours) line(l); line("");
            line("[HitObjects]"); foreach (var h in Hits) line(h.Serialize());
            foreach (var x in Src.Extra) { line(""); line("[" + x.Key + "]"); foreach (var l in x.Value) line(l); }
            return sb.ToString();
        }

        public void Write(string path)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, Serialize(), new UTF8Encoding(true));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
    }

    // one of the four saved settings
    sealed class BsProfile
    {
        public string Name = "";
        public bool HpLocked, CsLocked, ArLocked, OdLocked, ScaleAR = true, ScaleOD = true, HardRock, Pitch, NoSpin, BpmLocked;
        public decimal HP, CS, AR, OD, Rate = 1m;
        public int Bpm = 200;
        public BsProfile Copy() => (BsProfile)MemberwiseClone();
        public static BsProfile[] Defaults() => Enumerable.Range(1, 4).Select(i => new BsProfile { Name = "Preset " + i }).ToArray();
    }

    // the editing state: locks, scaling, presets, and the rules that tie rate, AR, OD, CS and HP together
    sealed class BsEditor
    {
        public BsMap Original, New;
        public bool HpLocked, CsLocked, ArLocked, OdLocked, BpmLocked;
        public decimal LockedHP = 4m, LockedCS = 4m, LockedAR = 9m, LockedOD = 8m;
        public int LockedBpm = 200;
        public bool ScaleAR = true, ScaleOD = true, HardRock, NoSpin, Pitch, Hq;
        public decimal Rate = 1m;
        public BsProfile[] Profiles = BsProfile.Defaults();

        public bool Ready => Original != null && New != null;

        // a new map was picked; returns why it can't be used, or null
        public string Load(BsMap doc)
        {
            if (doc.HitCount == 0) return "That map has no hit objects";
            if (doc.OriginalBpms.Bpm <= 0m) return "That map has no timing";
            Original = doc;
            New = doc.Clone();
            bool std = New.StdOrCatch;
            // order: rate (or BPM lock) -> scale AR -> scale OD -> locks -> hard rock
            if (BpmLocked) SetBpmInternal(LockedBpm); else New.SetRate(Rate);
            if (ScaleAR && std) New.AR = BsMath.ScaledAr(Original.AR, Rate);
            if (ScaleOD) New.OD = BsMath.ScaledOd(Original.OD, Rate);
            if (HpLocked) New.HP = LockedHP;
            if (CsLocked && std) New.CS = LockedCS;
            if (ArLocked && std) New.AR = LockedAR;
            if (OdLocked) New.OD = LockedOD;
            if (HardRock && std) New.CS = BsMath.HardRockCs(Original.CS);
            return null;
        }

        public void Clear() { Original = New = null; }

        // a copy the export can read on a worker thread while the screen keeps changing
        public BsEditor Snapshot() { var c = (BsEditor)MemberwiseClone(); if (New != null) c.New = New.Clone(); return c; }

        public void SetHP(decimal v) { if (!Ready) return; New.HP = v; if (HpLocked) LockedHP = v; }
        public void SetCS(decimal v) { if (!Ready) return; New.CS = v; HardRock = false; if (CsLocked) LockedCS = v; }
        public void SetAR(decimal v) { if (!Ready) return; New.AR = v; ScaleAR = false; if (ArLocked) LockedAR = v; }
        public void SetOD(decimal v) { if (!Ready) return; New.OD = v; ScaleOD = false; HardRock = false; if (OdLocked) LockedOD = v; }

        public void LockHP(bool on) { if (!Ready) return; HpLocked = on; if (on) LockedHP = New.HP; else New.HP = Original.HP; }
        public void LockCS(bool on) { if (!Ready) return; HardRock = false; CsLocked = on; if (on) LockedCS = New.CS; else New.CS = Original.CS; }
        public void LockAR(bool on)
        {
            if (!Ready) return;
            ArLocked = on;
            if (on) { ScaleAR = false; LockedAR = New.AR; } else SetScaleAR(true);
        }
        public void LockOD(bool on)
        {
            if (!Ready) return;
            HardRock = false; OdLocked = on;
            if (on) { ScaleOD = false; LockedOD = New.OD; } else SetScaleOD(true);
        }
        public void LockBpm(bool on) { if (!Ready) return; BpmLocked = on; if (on) LockedBpm = (int)Math.Round(New.Bpms.Bpm, MidpointRounding.AwayFromZero); }

        public void SetHardRock(bool on)
        {
            if (!Ready) return;
            CsLocked = false; HardRock = on;
            if (New.StdOrCatch) New.CS = on ? BsMath.HardRockCs(Original.CS) : Original.CS;
        }
        public void SetScaleAR(bool on)
        {
            if (!Ready) return;
            ArLocked = false; ScaleAR = on;
            if (on && New.StdOrCatch) New.AR = BsMath.ScaledAr(Original.AR, Rate);
        }
        public void SetScaleOD(bool on)
        {
            if (!Ready) return;
            OdLocked = false; ScaleOD = on;
            if (on) New.OD = BsMath.ScaledOd(Original.OD, Rate);
        }

        // below 0.1 is refused, above 5 is clamped
        public bool SetRate(decimal r)
        {
            if (!Ready || r < BsMath.MinRate) return false;
            ApplyRate(Math.Min(r, BsMath.MaxRate));
            if (BpmLocked) LockedBpm = (int)Math.Round(New.Bpms.Bpm, MidpointRounding.AwayFromZero);
            return true;
        }

        // the new BPM, whole numbers: rate becomes bpm / original bpm
        public bool SetBpm(int bpm)
        {
            if (!Ready || bpm <= 0) return false;
            SetBpmInternal(bpm);
            return true;
        }

        void SetBpmInternal(int bpm)
        {
            decimal raw = (decimal)bpm / Original.OriginalBpms.Bpm;
            decimal rate = BsMath.Clamp(raw, BsMath.MinRate, BsMath.MaxRate);
            ApplyRate(rate);
            if (BpmLocked) LockedBpm = rate == raw ? bpm : (int)Math.Round(New.Bpms.Bpm, MidpointRounding.AwayFromZero);
        }

        void ApplyRate(decimal rate)
        {
            Rate = rate;
            New.SetRate(rate);
            if (ScaleAR && !ArLocked && New.StdOrCatch) New.AR = BsMath.ScaledAr(Original.AR, rate);
            if (ScaleOD && !OdLocked)
            {
                decimal od = BsMath.ScaledOd(Original.OD, rate);
                New.OD = HardRock ? BsMath.Clamp(od * 1.4m, 0m, 10m) : od;      // osu-trainer: hard rock also makes OD 1.4x
            }
        }

        public void Reset()
        {
            if (!Ready) return;
            New.HP = Original.HP; New.CS = Original.CS; New.AR = Original.AR; New.OD = Original.OD;
            HpLocked = CsLocked = ArLocked = OdLocked = BpmLocked = false;
            HardRock = false; ScaleAR = true; ScaleOD = true; Rate = 1m;
            New.SetRate(1m);
        }

        // true when an exported map would differ from the original
        public bool Different
        {
            get
            {
                if (!Ready) return false;
                if (New.HP != Original.HP || New.CS != Original.CS || New.AR != Original.AR || New.OD != Original.OD) return true;
                if (Math.Abs(Rate - 1m) > BsMath.RateEpsilon) return true;
                return NoSpin && Original.Src.Hits.Any(h => h.IsSpinner);
            }
        }

        // ---- presets
        public void SaveProfile(int i)
        {
            if (!Ready || i < 0 || i >= Profiles.Length) return;
            var p = Profiles[i];
            p.HP = New.HP; p.HpLocked = HpLocked || New.HP != Original.HP;           // anything different is saved as locked
            p.CS = New.CS; p.CsLocked = CsLocked || New.CS != Original.CS;
            p.AR = New.AR;
            if (ScaleAR) { p.ScaleAR = true; p.ArLocked = false; } else { p.ScaleAR = false; p.ArLocked = ArLocked || New.AR != Original.AR; }
            p.OD = New.OD;
            if (ScaleOD) { p.ScaleOD = true; p.OdLocked = false; } else { p.ScaleOD = false; p.OdLocked = OdLocked || New.OD != Original.OD; }
            p.HardRock = HardRock; p.Pitch = Pitch; p.NoSpin = NoSpin; p.BpmLocked = BpmLocked;
            p.Bpm = BpmLocked ? LockedBpm : (int)Math.Round(New.Bpms.Bpm, MidpointRounding.AwayFromZero);
            p.Rate = Rate;
        }

        public void LoadProfile(int i)
        {
            if (!Ready || i < 0 || i >= Profiles.Length) return;
            var p = Profiles[i];
            bool std = New.StdOrCatch;
            HpLocked = p.HpLocked; if (HpLocked) { LockedHP = p.HP; New.HP = LockedHP; } else New.HP = Original.HP;
            CsLocked = p.CsLocked; if (CsLocked) { LockedCS = p.CS; if (std) New.CS = LockedCS; } else New.CS = Original.CS;
            ArLocked = p.ArLocked; if (ArLocked) { LockedAR = p.AR; if (std) New.AR = LockedAR; } else New.AR = Original.AR;
            OdLocked = p.OdLocked; if (OdLocked) { LockedOD = p.OD; New.OD = LockedOD; } else New.OD = Original.OD;
            HardRock = p.HardRock;
            if (HardRock && std) New.CS = BsMath.HardRockCs(Original.CS);
            Pitch = p.Pitch; NoSpin = p.NoSpin;
            ScaleAR = p.ScaleAR; ScaleOD = p.ScaleOD;        // before the rate, so the rate scales (or leaves alone) correctly
            BpmLocked = p.BpmLocked; LockedBpm = p.Bpm;
            if (BpmLocked) SetBpmInternal(LockedBpm); else ApplyRate(BsMath.Clamp(p.Rate, BsMath.MinRate, BsMath.MaxRate));
            if (ScaleAR && !ArLocked && std) New.AR = BsMath.ScaledAr(Original.AR, Rate);
            if (ScaleOD && !OdLocked) New.OD = BsMath.ScaledOd(Original.OD, Rate);
        }
    }

    // what an export would make, worked out the same way the real run does it
    sealed class BsPlan
    {
        public BsMap Map;                 // the difficulty to write
        public string OsuName, AudioName, Version;
        public bool PreDt, NeedsAudio;
        public decimal Rate;
    }

    sealed class BsResult
    {
        public string OsuPath, AudioPath, OszPath, Folder, Name, OsuName, AudioName;
        public bool AudioMade, PreDt, Standalone;
    }

    static class BsExport
    {
        public static bool NeedsAudio(decimal rate, bool preDt) => preDt || Math.Abs(rate - 1m) > BsMath.RateEpsilon;

        public static string AudioName(string original, decimal rate, bool preDt, bool pitch)
        {
            if (!NeedsAudio(rate, preDt)) return original;
            var sb = new StringBuilder(Path.GetFileNameWithoutExtension(original));
            sb.Append(' ').Append(rate.ToString("0.000", CultureInfo.InvariantCulture)).Append('x');
            if (preDt) sb.Append(" withDT");
            if (pitch && Math.Abs(rate - 1m) > BsMath.RateEpsilon) sb.Append(rate < 1m ? " (pitch lowered)" : " (pitch raised)");
            return sb.Append(".mp3").ToString();
        }

        public static string OsuFileName(string artist, string title, string creator, string version) =>
            BsMath.Safe(artist) + " - " + BsMath.Safe(title) + " (" + BsMath.Safe(creator) + ") [" + BsMath.Safe(version) + "].osu";

        // version suffixes, the "osubeatsnap" tag, the new audio name and the .osu name
        public static void ModifyMetadata(BsMap target, BsMap made, BsMap original, bool preDt, bool pitch)
        {
            var ic = CultureInfo.InvariantCulture;
            decimal m = made.Rate;
            bool changed = preDt || Math.Abs(m - 1m) > BsMath.RateEpsilon;
            var v = new StringBuilder(made.Version);
            if (changed) v.Append(' ').Append(m.ToString("0.##", ic)).Append("x (").Append(made.Bpms.Bpm.ToString("0", ic)).Append("bpm)");
            if (made.HP != original.HP) v.Append(" HP").Append(made.HP.ToString("0.#", ic));
            if (made.StdOrCatch && made.CS != original.CS) v.Append(" CS").Append(made.CS.ToString("0.#", ic));
            if (made.StdOrCatch && (made.AR != BsMath.ScaledAr(original.AR, m) || made.AR > 10m)) v.Append(" AR").Append(made.AR.ToString("0.#", ic));
            if (made.OD != BsMath.ScaledOd(original.OD, m) || made.OD > 10m) v.Append(" OD").Append(made.OD.ToString("0.#", ic));
            target.Version = v.ToString();
            if (!target.Generated) target.Tags = string.IsNullOrWhiteSpace(target.Tags) ? "osubeatsnap" : target.Tags.TrimEnd() + " osubeatsnap";
            target.AudioFilename = AudioName(made.AudioFilename, m, preDt, pitch);
            target.OutputFileName = OsuFileName(target.Artist, target.Title, target.Creator, target.Version);
        }

        public static BsPlan Plan(BsEditor ed)
        {
            BsMap src = ed.New, orig = ed.Original;
            decimal rate = src.Rate;
            bool hasAr = src.StdOrCatch;
            bool preDt = (hasAr && src.AR > 10m) || src.OD > 10m;       // above 10 only exists with DoubleTime: the map is made 1.5x slower
            BsMap export = src.Clone();
            ModifyMetadata(export, src, orig, preDt, ed.Pitch);
            if (preDt)
            {
                if (hasAr) export.AR = BsMath.ScaledAr(export.AR, 1m / BsMath.DoubleTime);
                export.OD = BsMath.ScaledOd(export.OD, 1m / BsMath.DoubleTime);
                export.SetRate(rate / BsMath.DoubleTime);
            }
            if (ed.NoSpin)
            {
                export.RemoveSpinners();
                if (export.Version == orig.Version)
                {
                    export.Version += " nospin";      // otherwise the file would take the original's name
                    export.OutputFileName = OsuFileName(export.Artist, export.Title, export.Creator, export.Version);
                }
            }
            return new BsPlan
            {
                Map = export, PreDt = preDt, Rate = rate, Version = export.Version, AudioName = export.AudioFilename,
                OsuName = export.OutputFileName ?? OsuFileName(export.Artist, export.Title, export.Creator, export.Version),
                NeedsAudio = NeedsAudio(rate, preDt)
            };
        }

        // writes the new .osu and its audio (if the audio changes) into a scratch folder; nothing else is touched
        public static BsResult BuildScratch(BsEditor ed, string sourceDir, string scratch, string ffmpeg, Action<string, double> progress, CancellationToken ct)
        {
            BsMap orig = ed.Original;
            var plan = Plan(ed);
            plan.Map.ClearBeatmapId();
            if (string.Equals(plan.OsuName, Path.GetFileName(orig.Filename), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("That would overwrite the original difficulty. Change a setting first");
            var res = new BsResult { Name = plan.Version, PreDt = plan.PreDt, OsuName = plan.OsuName, AudioName = plan.AudioName };
            res.OsuPath = Path.Combine(scratch, plan.OsuName);
            plan.Map.Write(res.OsuPath);
            if (plan.NeedsAudio)
            {
                string input = Path.Combine(sourceDir, orig.AudioFilename);
                if (!File.Exists(input)) throw new FileNotFoundException("The map's audio file is missing: " + orig.AudioFilename);
                res.AudioPath = Path.Combine(scratch, "audio.mp3");
                progress("Making the audio", 0.05);
                BsAudio.Generate(ffmpeg, input, res.AudioPath, plan.Rate, plan.PreDt, ed.Pitch, ed.Hq, p => progress("Making the audio", 0.05 + 0.9 * p), ct);
                res.AudioMade = true;
            }
            return res;
        }

        public static bool Inside(string folder, string songs)
        {
            if (string.IsNullOrWhiteSpace(songs) || string.IsNullOrWhiteSpace(folder)) return false;
            try
            {
                string root = Path.GetFullPath(songs).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                return (Path.GetFullPath(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar).StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        static readonly HashSet<string> Packed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mp3", ".ogg", ".jpg", ".jpeg", ".png", ".mp4", ".avi", ".flv", ".m4v", ".mkv", ".webm", ".zip" };

        // Inside the Songs folder the new .osu and audio go next to the original (osu! stable sees them on F5). Anywhere else
        // (a lazer export, a dropped .osz) the new difficulty becomes a stand-alone .osz in oszDir: Refill never starts the game.
        // The original .osu and its audio are never touched.
        public static BsResult Run(BsEditor ed, string sourceDir, string songsDir, string oszDir, string ffmpeg, Action<string, double> progress, CancellationToken ct)
        {
            BsMap orig = ed.Original;
            if (string.IsNullOrEmpty(sourceDir) || !Directory.Exists(sourceDir)) throw new IOException("The map's folder is gone");
            var plan = Plan(ed);
            bool standalone = !Inside(sourceDir, songsDir);
            if (standalone) plan.Map.DetachOnlineIds();
            if (string.Equals(plan.OsuName, Path.GetFileName(orig.Filename), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("That would overwrite the original difficulty. Change a setting first");

            string audioInput = Path.Combine(sourceDir, orig.AudioFilename);
            bool needAudio = plan.NeedsAudio;
            string audioOut = Path.Combine(sourceDir, plan.AudioName);
            // a file from an earlier run is reused, unless High-quality mp3 is on (its name says nothing about quality)
            bool makeAudio = needAudio && (standalone || ed.Hq || !File.Exists(audioOut));
            if (makeAudio && !File.Exists(audioInput)) throw new FileNotFoundException("The map's audio file is missing: " + orig.AudioFilename);

            string work = Path.Combine(Path.GetTempPath(), "pour-beatsnap-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                string tempOsu = Path.Combine(work, plan.OsuName);
                plan.Map.Write(tempOsu);
                ct.ThrowIfCancellationRequested();

                string tempAudio = null;
                if (makeAudio)
                {
                    tempAudio = Path.Combine(work, "audio.mp3");
                    progress("Making the audio", 0.05);
                    BsAudio.Generate(ffmpeg, audioInput, tempAudio, plan.Rate, plan.PreDt, ed.Pitch, ed.Hq, p => progress("Making the audio", 0.05 + 0.9 * p), ct);
                }
                ct.ThrowIfCancellationRequested();
                progress("Saving", 0.97);

                var res = new BsResult { Name = plan.Version, AudioMade = makeAudio, PreDt = plan.PreDt, Standalone = standalone };
                if (!standalone)
                {
                    if (tempAudio != null)
                    {
                        try
                        {
                            if (File.Exists(audioOut)) File.Delete(audioOut);
                            File.Move(tempAudio, audioOut);
                            res.AudioPath = audioOut;
                        }
                        // osu! is playing the old file: it stays, with the same speed and pitch, and the map still works
                        catch (Exception ex) when (File.Exists(audioOut) && (ex is IOException || ex is UnauthorizedAccessException)) { res.AudioPath = audioOut; res.AudioMade = false; }
                    }
                    res.OsuPath = Path.Combine(sourceDir, plan.OsuName);
                    if (File.Exists(res.OsuPath)) File.Delete(res.OsuPath);
                    File.Move(tempOsu, res.OsuPath);
                    res.Folder = sourceDir;
                }
                else
                {
                    Directory.CreateDirectory(oszDir);
                    string name = BsMath.Safe(orig.Artist + " - " + orig.Title + " [" + plan.Version + "]").Trim();
                    foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
                    if (name.Length > 120) name = name.Substring(0, 120).TrimEnd();
                    string osz = Path.Combine(oszDir, (name.Length == 0 ? "beatmap" : name) + ".osz");
                    BuildOsz(osz, sourceDir, tempOsu, plan.OsuName, tempAudio, plan.AudioName, ct);
                    res.OszPath = osz; res.Folder = oszDir;
                }
                progress("Done", 1);
                return res;
            }
            finally { try { Directory.Delete(work, true); } catch { } }
        }

        // every file of the map folder except .osu files and the ones being replaced, then the new difficulty and audio
        static void BuildOsz(string osz, string dir, string tempOsu, string osuName, string tempAudio, string audioName, CancellationToken ct)
        {
            var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { osuName };
            if (tempAudio != null) replaced.Add(audioName);
            string tmp = osz + ".tmp";
            using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                string root = dir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    string entry = file.Substring(root.Length).Replace('\\', '/');
                    string ext = Path.GetExtension(file);
                    if (replaced.Contains(entry) || ext.Equals(".osu", StringComparison.OrdinalIgnoreCase) || ext.Equals(".osz", StringComparison.OrdinalIgnoreCase) || ext.Equals(".olz", StringComparison.OrdinalIgnoreCase)) continue;
                    Add(zip, file, entry);
                }
                Add(zip, tempOsu, osuName);
                if (tempAudio != null) Add(zip, tempAudio, audioName);
            }
            if (File.Exists(osz)) File.Delete(osz);
            File.Move(tmp, osz);
        }

        static void Add(ZipArchive zip, string path, string entryName)
        {
            var e = zip.CreateEntry(entryName, Packed.Contains(Path.GetExtension(path)) ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var output = e.Open()) input.CopyTo(output);
        }
    }

    // the new audio, made with the ffmpeg Refill already has
    static class BsAudio
    {
        // atempo only takes 0.5 to 2 in older builds, so a big change is a chain of steps
        public static string Tempo(decimal factor)
        {
            var steps = new List<string>();
            decimal f = factor;
            while (f < 0.5m) { steps.Add("atempo=0.5"); f /= 0.5m; }
            while (f > 2m) { steps.Add("atempo=2.0"); f /= 2m; }
            steps.Add("atempo=" + f.ToString("0.########", CultureInfo.InvariantCulture));
            return string.Join(",", steps);
        }

        // keep the pitch: tempo only. Change it: speed and pitch move together (as if played faster), and with DoubleTime
        // compensation the speed is then brought back to rate / 1.5 while the pitch stays at rate
        public static string Filter(decimal rate, bool preDt, bool pitch)
        {
            var ic = CultureInfo.InvariantCulture;
            if (!pitch) return Tempo(preDt ? rate / BsMath.DoubleTime : rate);
            string f = "aresample=44100,asetrate=" + Math.Round(44100m * rate).ToString(ic) + ",aresample=44100";
            return preDt ? f + "," + Tempo(1m / BsMath.DoubleTime) : f;
        }

        public static string Args(string input, string output, decimal rate, bool preDt, bool pitch, bool hq) =>
            "-y -hide_banner -nostdin -i \"" + input + "\" -vn -map 0:a:0 -af \"" + Filter(rate, preDt, pitch) + "\" -c:a libmp3lame -q:a " + (hq ? "2" : "4") + " \"" + output + "\"";

        static readonly Regex Dur = new Regex(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
        static readonly Regex At = new Regex(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
        static double Secs(Match m) => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 3600.0 + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 60.0
            + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);

        // blocks until done; ffmpeg is killed on cancel
        public static void Generate(string ffmpeg, string input, string output, decimal rate, bool preDt, bool pitch, bool hq, Action<double> progress, CancellationToken ct)
        {
            if (!File.Exists(ffmpeg)) throw new FileNotFoundException("ffmpeg isn't ready yet");
            var psi = new ProcessStartInfo(ffmpeg, Args(input, output, rate, preDt, pitch, hq))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
                StandardErrorEncoding = Encoding.UTF8
            };
            var err = new StringBuilder();
            double total = 0;
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (o, e) => { };
                p.ErrorDataReceived += (o, e) =>
                {
                    if (e.Data == null) return;
                    lock (err) { err.AppendLine(e.Data); if (err.Length > 4000) err.Remove(0, err.Length - 2000); }
                    var d = Dur.Match(e.Data);
                    if (d.Success && total <= 0) total = Secs(d) / (double)Math.Max(0.1m, rate);
                    var t = At.Match(e.Data);
                    if (t.Success && total > 0) progress(Math.Max(0, Math.Min(1, Secs(t) / total)));
                };
                if (!BsProcs.Start(p, ct)) ct.ThrowIfCancellationRequested();
                try
                {
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    var started = DateTime.UtcNow;
                    while (!p.WaitForExit(200))
                    {
                        if (ct.IsCancellationRequested || DateTime.UtcNow - started > TimeSpan.FromMinutes(20))
                        {
                            try { p.Kill(); } catch { }
                            p.WaitForExit(2000);
                            try { if (File.Exists(output)) File.Delete(output); } catch { }
                            ct.ThrowIfCancellationRequested();
                            throw new TimeoutException("ffmpeg took too long");
                        }
                    }
                    p.WaitForExit();
                    ct.ThrowIfCancellationRequested();      // killed from outside because BeatSnap was left
                    if (p.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length == 0)
                    {
                        string tail;
                        lock (err) tail = err.ToString().Trim();
                        if (tail.Length > 300) tail = tail.Substring(tail.Length - 300);
                        throw new InvalidOperationException("ffmpeg couldn't make the audio: " + tail);
                    }
                }
                finally { BsProcs.Done(p); }
            }
        }
    }

    // star rating of an osu!standard map through oppai-ng (public domain), one of the add-on's downloaded files
    static class BsOppai
    {
        public static string ExePath => BsAddon.PathOf("oppai.exe");
        static readonly object gate = new object();
        static string checkedKey;

        // there, and still the file that was installed (checked once, and again if it changes)
        static bool Ready()
        {
            try
            {
                var info = new FileInfo(ExePath);
                if (!info.Exists) return false;
                string key = info.FullName + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
                if (key != checkedKey) { BsAddon.ReadVerified("oppai.exe"); checkedKey = key; }
                return true;
            }
            catch { return false; }
        }

        // 0 when it can't be worked out (not osu!standard, a broken map, BeatSnap was left)
        public static double Stars(BsMap map, CancellationToken ct = default(CancellationToken))
        {
            if (map == null || map.Mode != BsMode.Osu) return 0;
            string tmp = Path.Combine(Path.GetTempPath(), "pour-oppai-" + Guid.NewGuid().ToString("N") + ".osu");
            try
            {
                lock (gate)
                {
                    if (ct.IsCancellationRequested || !Ready()) return 0;
                    File.WriteAllText(tmp, map.Serialize(), new UTF8Encoding(true));
                    var psi = new ProcessStartInfo(ExePath, "\"" + tmp + "\" -ojson")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
                    using (var p = new Process { StartInfo = psi })
                    {
                        if (!BsProcs.Start(p, ct)) return 0;
                        try
                        {
                            var errors = p.StandardError.ReadToEndAsync();
                            var output = p.StandardOutput.ReadToEndAsync();
                            if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } return 0; }
                            return ParseStars(output.Result);
                        }
                        finally { BsProcs.Done(p); }
                    }
                }
            }
            catch { return 0; }
            finally { try { File.Delete(tmp); } catch { } }
        }

        public static double ParseStars(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || !Regex.IsMatch(json, "\"errstr\"\\s*:\\s*\"no error\"")) return 0;
            var m = Regex.Match(json, "\"stars\"\\s*:\\s*(-?[0-9]+(?:\\.[0-9]+)?(?:[eE][-+]?[0-9]+)?)");
            return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0 ? d : 0;
        }
    }

    // presets and the last settings, in one small file in Refill's own data folder
    static class BsStore
    {
        static string filePath;
        public static string FilePath { get => filePath ?? Path.Combine(Paths.DataDir, "beatsnap.ini"); set => filePath = value; }
        // Pour's presets are read once, until Refill has its own; Pour's file is never written
        static string PourFile => Path.Combine(PourLink.Dir, "beatsnap.ini");

        static string B(bool b) => b ? "1" : "0";
        static string D(decimal d) => d.ToString(CultureInfo.InvariantCulture);
        static bool Bool(string v) => v == "1";
        static bool Dec(string v, out decimal d) => decimal.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d);

        public static void Load(BsEditor e)
        {
            try
            {
                string from = File.Exists(FilePath) ? FilePath : PourFile;
                if (!File.Exists(from)) return;
                foreach (var line in File.ReadAllLines(from, Encoding.UTF8))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    decimal d;
                    if (k.Length > 3 && k[0] == 'p' && k[2] == '.' && char.IsDigit(k[1])) { ReadProfile(e, k[1] - '0', k.Substring(3), v); continue; }
                    switch (k)
                    {
                        case "nospin": e.NoSpin = Bool(v); break;
                        case "pitch": e.Pitch = Bool(v); break;
                        case "hq": e.Hq = Bool(v); break;
                        case "hplock": e.HpLocked = Bool(v); break;
                        case "cslock": e.CsLocked = Bool(v); break;
                        case "arlock": e.ArLocked = Bool(v); break;
                        case "odlock": e.OdLocked = Bool(v); break;
                        case "bpmlock": e.BpmLocked = Bool(v); break;
                        case "lockhp": if (Dec(v, out d)) e.LockedHP = BsMath.Clamp(d, 0, 10); break;
                        case "lockcs": if (Dec(v, out d)) e.LockedCS = BsMath.Clamp(d, 0, 10); break;
                        case "lockar": if (Dec(v, out d)) e.LockedAR = BsMath.Clamp(d, 0, 11); break;
                        case "lockod": if (Dec(v, out d)) e.LockedOD = BsMath.Clamp(d, 0, 11); break;
                        case "lockbpm": if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bpm) && bpm > 0) e.LockedBpm = bpm; break;
                        case "rate": if (Dec(v, out d)) e.Rate = BsMath.Clamp(d, BsMath.MinRate, BsMath.MaxRate); break;
                    }
                }
                e.ScaleAR = !e.ArLocked;
                e.ScaleOD = !e.OdLocked;
                if (e.BpmLocked) e.Rate = 1m;      // the locked BPM decides the rate for the next map
            }
            catch { }
        }

        static void ReadProfile(BsEditor e, int n, string field, string v)
        {
            if (n < 0 || n >= e.Profiles.Length) return;
            var p = e.Profiles[n];
            decimal d;
            switch (field)
            {
                case "name": if (v.Length > 0 && v.Length <= 40) p.Name = v; break;
                case "hplock": p.HpLocked = Bool(v); break;
                case "cslock": p.CsLocked = Bool(v); break;
                case "arlock": p.ArLocked = Bool(v); break;
                case "odlock": p.OdLocked = Bool(v); break;
                case "scalear": p.ScaleAR = Bool(v); break;
                case "scaleod": p.ScaleOD = Bool(v); break;
                case "hr": p.HardRock = Bool(v); break;
                case "pitch": p.Pitch = Bool(v); break;
                case "nospin": p.NoSpin = Bool(v); break;
                case "bpmlock": p.BpmLocked = Bool(v); break;
                case "hp": if (Dec(v, out d)) p.HP = d; break;
                case "cs": if (Dec(v, out d)) p.CS = d; break;
                case "ar": if (Dec(v, out d)) p.AR = d; break;
                case "od": if (Dec(v, out d)) p.OD = d; break;
                case "rate": if (Dec(v, out d)) p.Rate = BsMath.Clamp(d, BsMath.MinRate, BsMath.MaxRate); break;
                case "bpm": if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bpm) && bpm > 0) p.Bpm = bpm; break;
            }
        }

        public static void Save(BsEditor e)
        {
            try
            {
                var l = new List<string>
                {
                    "nospin=" + B(e.NoSpin), "pitch=" + B(e.Pitch), "hq=" + B(e.Hq),
                    "hplock=" + B(e.HpLocked), "cslock=" + B(e.CsLocked), "arlock=" + B(e.ArLocked), "odlock=" + B(e.OdLocked), "bpmlock=" + B(e.BpmLocked),
                    "lockhp=" + D(e.LockedHP), "lockcs=" + D(e.LockedCS), "lockar=" + D(e.LockedAR), "lockod=" + D(e.LockedOD),
                    "lockbpm=" + e.LockedBpm.ToString(CultureInfo.InvariantCulture), "rate=" + D(e.Rate)
                };
                for (int i = 0; i < e.Profiles.Length; i++)
                {
                    var p = e.Profiles[i];
                    string x = "p" + i + ".";
                    l.AddRange(new[]
                    {
                        x + "name=" + p.Name.Replace('\r', ' ').Replace('\n', ' '), x + "hplock=" + B(p.HpLocked), x + "cslock=" + B(p.CsLocked), x + "arlock=" + B(p.ArLocked),
                        x + "odlock=" + B(p.OdLocked), x + "scalear=" + B(p.ScaleAR), x + "scaleod=" + B(p.ScaleOD), x + "hr=" + B(p.HardRock), x + "pitch=" + B(p.Pitch),
                        x + "nospin=" + B(p.NoSpin), x + "bpmlock=" + B(p.BpmLocked), x + "hp=" + D(p.HP), x + "cs=" + D(p.CS), x + "ar=" + D(p.AR), x + "od=" + D(p.OD),
                        x + "rate=" + D(p.Rate), x + "bpm=" + p.Bpm.ToString(CultureInfo.InvariantCulture)
                    });
                }
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, l, Encoding.UTF8);
            }
            catch { }
        }
    }

    // picks the map: a .osu, an .osz (unpacked into a work folder), or a map folder
    sealed class BsDiff { public string Path, Version, Creator; public BsMode Mode; public bool Generated; public double Stars; }

    sealed class BsLoaded
    {
        public BsMap Map;
        public string Dir, Error, Source;
        public List<BsDiff> Diffs = new List<BsDiff>();
    }

    static class BsLoader
    {
        // inside Refill's own add-on folder (never Pour's), so removing the add-on removes the unpacked copies too
        static string workRoot;
        public static string WorkRoot { get => workRoot ?? Path.Combine(BsAddon.OwnDir, "work"); set => workRoot = value; }

        public static BsDiff Peek(string osu)
        {
            var d = new BsDiff { Path = osu, Version = System.IO.Path.GetFileNameWithoutExtension(osu) };
            try
            {
                foreach (string line in File.ReadLines(osu, Encoding.UTF8).Take(80))
                {
                    var kv = BsKv.Parse(line);
                    if (kv.Key == null) continue;
                    if (kv.Key == "Version") d.Version = kv.Value;
                    else if (kv.Key == "Creator") d.Creator = kv.Value;
                    else if (kv.Key == "Mode" && int.TryParse(kv.Value, out int m) && m >= 0 && m <= 3) d.Mode = (BsMode)m;
                    else if (kv.Key == "Tags") d.Generated = kv.Value.Split(' ').Any(t => BsMap.GeneratedTags.Any(g => string.Equals(g, t, StringComparison.OrdinalIgnoreCase)));
                }
            }
            catch { }
            return d;
        }

        // a .osz is a zip: it is unpacked once into a folder named after its contents
        public static string Unpack(string osz)
        {
            var info = new FileInfo(osz);
            string key;
            using (var sha = SHA1.Create())
                key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(info.FullName.ToLowerInvariant() + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks))).Replace("-", "").Substring(0, 16);
            string dir = Path.Combine(WorkRoot, "map-" + key);
            if (Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*.osu").Any()) return dir;
            Sweep();
            string tmp = dir + ".part";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            Directory.CreateDirectory(tmp);
            string root = Path.GetFullPath(tmp).TrimEnd('\\') + "\\";
            using (var zip = ZipFile.OpenRead(osz))
                foreach (var e in zip.Entries)
                {
                    if (e.FullName.EndsWith("/", StringComparison.Ordinal) || e.Name.Length == 0) continue;
                    string target = Path.GetFullPath(Path.Combine(tmp, e.FullName.Replace('/', '\\')));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;       // a name that climbs out of the folder
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    e.ExtractToFile(target, true);
                }
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.Move(tmp, dir);
            return dir;
        }

        static void Sweep()
        {
            try
            {
                if (!Directory.Exists(WorkRoot)) return;
                foreach (var d in Directory.EnumerateDirectories(WorkRoot))
                    if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(d) > TimeSpan.FromDays(3)) try { Directory.Delete(d, true); } catch { }
            }
            catch { }
        }

        // a tagged difficulty goes back to the one it was made from: same BeatmapID, or (unsubmitted maps) the untagged one
        // whose version is the longest start of the tagged version
        static BsMap Original(BsMap tagged, string dir)
        {
            BsMap best = null;
            foreach (string f in Directory.EnumerateFiles(dir, "*.osu"))
            {
                if (string.Equals(Path.GetFullPath(f), tagged.Filename, StringComparison.OrdinalIgnoreCase)) continue;
                BsMap c;
                try { c = BsMap.ParseFile(f); } catch { continue; }
                if (c.Generated) continue;
                if (tagged.BeatmapID != 0) { if (c.BeatmapID == tagged.BeatmapID) return c; }
                else if (c.BeatmapID == 0 && c.Version.Length > 0 && tagged.Version.StartsWith(c.Version, StringComparison.Ordinal)
                    && c.Title == tagged.Title && c.Creator == tagged.Creator && (best == null || c.Version.Length > best.Version.Length)) best = c;
            }
            return best;
        }

        static readonly Dictionary<string, double> StarCache = new Dictionary<string, double>();

        // adds the star rating (osu!standard only) and sorts like the game does: by mode, then easiest to hardest.
        // Without a rating (other modes) the name decides
        public static List<BsDiff> Rate(List<BsDiff> list, CancellationToken ct = default(CancellationToken))
        {
            foreach (var d in list)
            {
                if (d.Mode != BsMode.Osu) continue;
                try
                {
                    var fi = new FileInfo(d.Path);
                    string key = d.Path.ToLowerInvariant() + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                    double stars;
                    lock (StarCache) if (StarCache.TryGetValue(key, out stars)) { d.Stars = stars; continue; }
                    stars = BsOppai.Stars(BsMap.ParseFile(d.Path), ct);
                    if (stars > 0) lock (StarCache) StarCache[key] = stars;     // a stopped rating isn't remembered
                    d.Stars = stars;
                }
                catch { }
            }
            return Order(list);
        }

        public static List<BsDiff> Order(List<BsDiff> list) =>
            list.OrderBy(d => d.Mode).ThenBy(d => d.Stars > 0 ? d.Stars : double.MaxValue).ThenBy(d => d.Generated).ThenBy(d => d.Path, StringComparer.OrdinalIgnoreCase).ToList();

        public static List<BsDiff> Diffs(string dir) =>
            Order(Directory.EnumerateFiles(dir, "*.osu").Select(Peek).ToList());

        public static BsLoaded Resolve(string path)
        {
            var r = new BsLoaded { Source = path };
            try
            {
                string dir, file = null;
                if (Directory.Exists(path)) dir = path;
                else if (!File.Exists(path)) { r.Error = "That file is gone"; return r; }
                // .olz is what lazer's "for editing" export makes: the same kind of zip
                else if (path.EndsWith(".osz", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".olz", StringComparison.OrdinalIgnoreCase)) dir = Unpack(path);
                else if (path.EndsWith(".osu", StringComparison.OrdinalIgnoreCase)) { file = path; dir = Path.GetDirectoryName(Path.GetFullPath(path)); }
                else { r.Error = "Pick a .osu, a .osz or a map folder"; return r; }

                r.Dir = dir;
                r.Diffs = Diffs(dir);
                if (r.Diffs.Count == 0) { r.Error = "No difficulties in there"; return r; }
                if (file == null) file = (r.Diffs.FirstOrDefault(d => !d.Generated) ?? r.Diffs[0]).Path;

                var map = BsMap.ParseFile(file);
                if (map.Generated) map = Original(map, dir) ?? map;
                r.Map = map;
            }
            catch (BsParseException ex) { r.Error = "Can't read that map: " + ex.Message; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException) { r.Error = "Can't open that: " + ex.Message; }
            return r;
        }

        // the map folder that changed last in the Songs folder, and its newest difficulty
        public static string Latest(string songs)
        {
            if (string.IsNullOrWhiteSpace(songs) || !Directory.Exists(songs)) return null;
            try
            {
                string dir = null; DateTime best = DateTime.MinValue;
                foreach (var d in Directory.EnumerateDirectories(songs))
                {
                    var t = Directory.GetLastWriteTimeUtc(d);
                    if (t > best) { best = t; dir = d; }
                }
                if (dir == null) return null;
                return Directory.EnumerateFiles(dir, "*.osu").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            }
            catch { return null; }
        }
    }
}
