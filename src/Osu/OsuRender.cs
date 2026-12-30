// Ported from Pour (the same author's video app), so Refill renders and imports exactly as Pour does.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Refill
{
    enum OsuSource { Stable, Lazer, Both }
    enum OsuQuality { P1080_60, P720_60, CompactDiscord }

    sealed class CuratedSkin
    {
        public readonly string Name;
        public readonly string SearchQuery;
        public CuratedSkin(string name, string searchQuery) { Name = name; SearchQuery = searchQuery; }
    }

    sealed class SkinMenuItem
    {
        public string Name;
        public bool NeedsInstall;
        public bool SeparatorBefore;
        public CuratedSkin Curated;
    }

    // ---------------------------------------------------------------- .osr binary header parser (zero dependencies)
    sealed class OsuReplay
    {
        public string FilePath;
        public byte GameMode;
        public int GameVersion;
        public string BeatmapMd5 = "";
        public string PlayerName = "";
        public string ReplayMd5 = "";
        public ushort Count300;
        public ushort Count100;
        public ushort Count50;
        public ushort CountGeki;
        public ushort CountKatu;
        public ushort CountMiss;
        public int TotalScore;
        public ushort MaxCombo;
        public bool Perfect;
        public int Mods;
        public DateTime TimestampUtc = DateTime.MinValue;
        public OsuSource? SourceHint;

        public bool IsStandard => GameMode == 0;

        public string ModeName
        {
            get
            {
                switch (GameMode)
                {
                    case 0: return "osu!standard";
                    case 1: return "osu!taiko";
                    case 2: return "osu!catch";
                    case 3: return "osu!mania";
                    default: return "Mode " + GameMode;
                }
            }
        }

        public double Accuracy
        {
            get
            {
                if (GameMode == 0)
                {
                    int total = Count300 + Count100 + Count50 + CountMiss;
                    if (total <= 0) return 100.0;
                    return (300.0 * Count300 + 100.0 * Count100 + 50.0 * Count50) / (300.0 * total) * 100.0;
                }
                if (GameMode == 1)
                {
                    int total = Count300 + Count100 + CountMiss;
                    if (total <= 0) return 100.0;
                    return (Count300 + 0.5 * Count100) / total * 100.0;
                }
                if (GameMode == 2)
                {
                    int total = Count300 + Count100 + Count50 + CountKatu + CountMiss;
                    if (total <= 0) return 100.0;
                    return (double)(Count300 + Count100 + Count50) / total * 100.0;
                }
                int mtotal = CountGeki + Count300 + CountKatu + Count100 + Count50 + CountMiss;
                if (mtotal <= 0) return 100.0;
                return (300.0 * (CountGeki + Count300) + 200.0 * CountKatu + 100.0 * Count100 + 50.0 * Count50) / (300.0 * mtotal) * 100.0;
            }
        }

        public string ModsText => FormatMods(Mods);

        public string DisplayMap
        {
            get
            {
                string name = Path.GetFileNameWithoutExtension(FilePath ?? "") ?? "";
                if (string.IsNullOrWhiteSpace(name)) return "Unknown replay";
                return name;
            }
        }

        public static string FormatMods(int m)
        {
            if (m == 0) return "NM";
            var list = new List<string>();
            bool nc = (m & (1 << 9)) != 0;
            bool pf = (m & (1 << 14)) != 0;
            if ((m & (1 << 1)) != 0) list.Add("EZ");
            if ((m & (1 << 0)) != 0) list.Add("NF");
            if ((m & (1 << 8)) != 0) list.Add("HT");
            if ((m & (1 << 3)) != 0) list.Add("HD");
            if ((m & (1 << 4)) != 0) list.Add("HR");
            if (pf) list.Add("PF"); else if ((m & (1 << 5)) != 0) list.Add("SD");
            if (nc) list.Add("NC"); else if ((m & (1 << 6)) != 0) list.Add("DT");
            if ((m & (1 << 10)) != 0) list.Add("FL");
            if ((m & (1 << 12)) != 0) list.Add("SO");
            if ((m & (1 << 7)) != 0) list.Add("RX");
            if ((m & (1 << 13)) != 0) list.Add("AP");
            if ((m & (1 << 2)) != 0) list.Add("TD");
            if ((m & (1 << 11)) != 0) list.Add("AT");
            if ((m & (1 << 29)) != 0) list.Add("V2");
            return list.Count == 0 ? "NM" : string.Join(" ", list);
        }

        public static bool TryParse(string path, out OsuReplay replay, out string error)
        {
            replay = null;
            error = null;
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) { error = "Replay file not found."; return false; }
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    replay = Parse(fs, path);
                return true;
            }
            catch (Exception ex)
            {
                error = "Couldn't read replay: " + ex.Message;
                return false;
            }
        }

        public static OsuReplay Parse(Stream s, string filePath = null)
        {
            if (s == null) throw new ArgumentNullException(nameof(s));
            using (var r = new BinaryReader(s, Encoding.UTF8, true))
            {
                var rep = new OsuReplay { FilePath = filePath ?? "" };
                rep.GameMode = r.ReadByte();
                rep.GameVersion = r.ReadInt32();
                rep.BeatmapMd5 = ReadOsuString(r);
                rep.PlayerName = ReadOsuString(r);
                rep.ReplayMd5 = ReadOsuString(r);
                rep.Count300 = r.ReadUInt16();
                rep.Count100 = r.ReadUInt16();
                rep.Count50 = r.ReadUInt16();
                rep.CountGeki = r.ReadUInt16();
                rep.CountKatu = r.ReadUInt16();
                rep.CountMiss = r.ReadUInt16();
                rep.TotalScore = r.ReadInt32();
                rep.MaxCombo = r.ReadUInt16();
                rep.Perfect = r.ReadByte() != 0;
                rep.Mods = r.ReadInt32();
                ReadOsuString(r); // life bar graph
                long rawTicks = r.ReadInt64();
                long ticks = rawTicks & 0x3FFFFFFFFFFFFFFFL;
                if (ticks > 0 && ticks <= DateTime.MaxValue.Ticks)
                    rep.TimestampUtc = new DateTime(ticks, DateTimeKind.Utc);
                return rep;
            }
        }

        static string ReadOsuString(BinaryReader r)
        {
            byte flag = r.ReadByte();
            if (flag == 0x00) return "";
            if (flag != 0x0b) throw new InvalidDataException("Invalid osu! string marker 0x" + flag.ToString("X2"));
            int len = ReadUleb128(r);
            if (len < 0 || len > 1024 * 1024) throw new InvalidDataException("Invalid osu! string length");
            if (len == 0) return "";
            byte[] bytes = r.ReadBytes(len);
            if (bytes.Length != len) throw new EndOfStreamException("Unexpected end of .osr header");
            return Encoding.UTF8.GetString(bytes);
        }

        static int ReadUleb128(BinaryReader r)
        {
            int result = 0, shift = 0;
            for (int i = 0; i < 5; i++)
            {
                byte b = r.ReadByte();
                result |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
            throw new InvalidDataException("Invalid ULEB128 integer");
        }
    }

    // ---------------------------------------------------------------- Stable & Lazer detection + on-demand scanner
    static class OsuPaths
    {
        public static OsuSource ParseSource(string s, OsuSource fallback = OsuSource.Stable)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "stable": return OsuSource.Stable;
                case "lazer": return OsuSource.Lazer;
                case "both": return OsuSource.Both;
                default: return fallback;
            }
        }

        public static string SourceKey(OsuSource s) => s == OsuSource.Lazer ? "lazer" : s == OsuSource.Both ? "both" : "stable";

        public static OsuQuality ParseQuality(string s)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "720p60": return OsuQuality.P720_60;
                case "compact": return OsuQuality.CompactDiscord;
                default: return OsuQuality.P1080_60;
            }
        }

        public static string DetectStableRoot(string overrideDir = null)
        {
            if (!string.IsNullOrWhiteSpace(overrideDir) && Directory.Exists(overrideDir))
                return NormalizeStableRoot(overrideDir);

            var candidates = new List<string>
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "osu!"),
                @"C:\osu!",
                @"D:\osu!"
            };

            try
            {
                foreach (var rootKey in new[] { Registry.CurrentUser, Registry.LocalMachine })
                {
                    foreach (var sub in new[]
                    {
                        @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
                        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
                    })
                    {
                        using (var k = rootKey.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            foreach (var name in k.GetSubKeyNames())
                            {
                                using (var sk = k.OpenSubKey(name))
                                {
                                    if (sk == null) continue;
                                    string dn = (sk.GetValue("DisplayName") as string ?? "").Trim();
                                    string il = sk.GetValue("InstallLocation") as string ?? "";
                                    string di = sk.GetValue("DisplayIcon") as string ?? "";
                                    string us = sk.GetValue("UninstallString") as string ?? "";
                                    if (!dn.Equals("osu!", StringComparison.OrdinalIgnoreCase)
                                        && !dn.StartsWith("osu! ", StringComparison.OrdinalIgnoreCase)
                                        && di.IndexOf("osu!.exe", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                    AddExeOrDir(candidates, il);
                                    AddExeOrDir(candidates, di);
                                    AddExeOrDir(candidates, us);
                                }
                            }
                        }
                    }
                }
                using (var k = Registry.ClassesRoot.OpenSubKey(@"osu\DefaultIcon")) AddExeOrDir(candidates, k?.GetValue(null) as string);
                using (var k = Registry.ClassesRoot.OpenSubKey(@"osu\shell\open\command")) AddExeOrDir(candidates, k?.GetValue(null) as string);
            }
            catch (Exception hid) { Log.Hidden(hid); }

            foreach (var c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(c) || !Directory.Exists(c)) continue;
                if (File.Exists(Path.Combine(c, "osu!.exe")) || Directory.Exists(Path.Combine(c, "Replays")) || Directory.Exists(Path.Combine(c, "Songs")))
                    return c;
            }
            return null;
        }

        static string NormalizeStableRoot(string dir)
        {
            dir = dir.Trim().TrimEnd('\\', '/');
            string leaf = Path.GetFileName(dir);
            if (leaf.Equals("Replays", StringComparison.OrdinalIgnoreCase) || leaf.Equals("Songs", StringComparison.OrdinalIgnoreCase))
            {
                string parent = Path.GetDirectoryName(dir);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) return parent;
            }
            return dir;
        }

        static void AddExeOrDir(List<string> list, string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string p = raw.Trim();
            if (p.StartsWith("\""))
            {
                int q = p.IndexOf('"', 1);
                if (q > 1) p = p.Substring(1, q - 1);
            }
            else
            {
                int exe = p.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exe > 0) p = p.Substring(0, exe + 4);
            }
            int comma = p.LastIndexOf(',');
            if (comma > 0 && int.TryParse(p.Substring(comma + 1), out _)) p = p.Substring(0, comma);
            if (p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) p = Path.GetDirectoryName(p);
            if (!string.IsNullOrWhiteSpace(p)) list.Add(p);
        }

        public static string DetectLazerRoot(string overrideDir = null)
        {
            if (!string.IsNullOrWhiteSpace(overrideDir) && Directory.Exists(overrideDir))
                return NormalizeLazerRoot(overrideDir);

            string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "osu");
            if (Directory.Exists(appData) && (Directory.Exists(Path.Combine(appData, "exports"))
                || File.Exists(Path.Combine(appData, "client.realm"))
                || Directory.Exists(Path.Combine(appData, "files"))))
                return appData;
            return null;
        }

        static string NormalizeLazerRoot(string dir)
        {
            dir = dir.Trim().TrimEnd('\\', '/');
            if (Path.GetFileName(dir).Equals("exports", StringComparison.OrdinalIgnoreCase))
            {
                string parent = Path.GetDirectoryName(dir);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) return parent;
            }
            return dir;
        }

        public static string StableReplaysDir(string stableRoot) => string.IsNullOrWhiteSpace(stableRoot) ? null : Path.Combine(stableRoot, "Replays");
        public static string StableSongsDir(string stableRoot) => string.IsNullOrWhiteSpace(stableRoot) ? null : Path.Combine(stableRoot, "Songs");
        public static string StableSkinsDir(string stableRoot) => string.IsNullOrWhiteSpace(stableRoot) ? null : Path.Combine(stableRoot, "Skins");
        // where Convert saves .osk files; set by the panel, null until then
        public static string MadeSkinsDir;
        public static string SkinsMadeDir(string baseFolder) => Path.Combine(OsuOutputDir(baseFolder), "skins");

        public static string LazerExportsDir(string lazerRoot) => string.IsNullOrWhiteSpace(lazerRoot) ? null : Path.Combine(lazerRoot, "exports");
        public static string OsuOutputDir(string baseFolder) =>
            Path.Combine(string.IsNullOrWhiteSpace(baseFolder)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
                : baseFolder, "osu");

        public static string ResolveSongsDir(string stableOverride = null)
        {
            if (!string.IsNullOrWhiteSpace(stableOverride) && Directory.Exists(stableOverride))
            {
                string trimmed = stableOverride.Trim().TrimEnd('\\', '/');
                if (Path.GetFileName(trimmed).Equals("Songs", StringComparison.OrdinalIgnoreCase))
                    return trimmed;
                string sub = Path.Combine(trimmed, "Songs");
                if (Directory.Exists(sub)) return sub;
                // User may have selected a custom flat Songs folder directly
                try
                {
                    if (!Directory.Exists(Path.Combine(trimmed, "Replays"))
                        && !File.Exists(Path.Combine(trimmed, "osu!.exe"))
                        && Directory.EnumerateDirectories(trimmed).Any())
                        return trimmed;
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            string root = DetectStableRoot(stableOverride);
            string songs = StableSongsDir(root);
            return !string.IsNullOrWhiteSpace(songs) && Directory.Exists(songs) ? songs : null;
        }

        public static string ResolveSkinsDir(string stableOverride = null)
        {
            if (!string.IsNullOrWhiteSpace(stableOverride) && Directory.Exists(stableOverride))
            {
                string trimmed = stableOverride.Trim().TrimEnd('\\', '/');
                string sub = Path.Combine(trimmed, "Skins");
                if (Directory.Exists(sub)) return sub;
                string parent = Path.GetDirectoryName(trimmed);
                if (!string.IsNullOrEmpty(parent))
                {
                    string pSkins = Path.Combine(parent, "Skins");
                    if (Directory.Exists(pSkins)) return pSkins;
                }
            }
            string root = DetectStableRoot(stableOverride);
            string skins = StableSkinsDir(root);
            return !string.IsNullOrWhiteSpace(skins) && Directory.Exists(skins) ? skins : null;
        }

        public static OsuSource DefaultSource(string stableOverride = null, string lazerOverride = null)
        {
            bool stable = DetectStableRoot(stableOverride) != null;
            bool lazer = DetectLazerRoot(lazerOverride) != null;
            if (stable && lazer) return OsuSource.Both;
            if (lazer) return OsuSource.Lazer;
            return OsuSource.Stable;
        }

        // On-demand scan: never uses a background FileSystemWatcher.
        public static string FindNewestReplay(OsuSource source, string stableRoot, string lazerRoot, out OsuSource detectedFrom)
        {
            OsuSource bestSource = source == OsuSource.Lazer ? OsuSource.Lazer : OsuSource.Stable;
            string bestPath = null;
            DateTime bestTime = DateTime.MinValue;

            void Scan(string dir, OsuSource tag)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "*.osr", SearchOption.TopDirectoryOnly))
                    {
                        try
                        {
                            DateTime wt = File.GetLastWriteTimeUtc(f);
                            if (bestPath == null || wt > bestTime)
                            {
                                bestTime = wt;
                                bestPath = f;
                                bestSource = tag;
                            }
                        }
                        catch (Exception hid) { Log.Hidden(hid); }
                    }
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }

            if (source == OsuSource.Stable || source == OsuSource.Both)
            {
                string rep = StableReplaysDir(stableRoot);
                Scan(Directory.Exists(rep) ? rep : stableRoot, OsuSource.Stable);
            }
            if (source == OsuSource.Lazer || source == OsuSource.Both)
            {
                string exp = LazerExportsDir(lazerRoot);
                Scan(Directory.Exists(exp) ? exp : lazerRoot, OsuSource.Lazer);
            }
            detectedFrom = bestSource;
            return bestPath;
        }

        public static readonly CuratedSkin[] CuratedSkins =
        {
            new CuratedSkin("owoTuna v1.4 Selyu", "owoTuna"),
            new CuratedSkin("FlyingTuna", "FlyingTuna"),
            new CuratedSkin("WhiteCat 2.1", "WhiteCat 2.1"),
            new CuratedSkin("Rafis HDDT", "Rafis"),
            new CuratedSkin("Aristia", "Aristia")
        };

        // one for each Refill process: the window's preview and the watcher's render never share it, or clean it away under each other
        const string CleanTempSkins = "_pour_clean_temp";
        public static readonly string CleanTempSkinName = CleanTempSkins + "_" + Process.GetCurrentProcess().Id;

        public static readonly string[] CleanMuteSoundNames =
        {
            "combobreak", "failsound", "sectionfail", "sectionpass",
            "normal-sliderslide", "normal-slidertick", "normal-sliderwhistle",
            "soft-sliderslide", "soft-slidertick", "soft-sliderwhistle",
            "drum-sliderslide", "drum-slidertick", "drum-sliderwhistle",
            "spinnerspin", "spinnerbonus"
        };

        public static readonly string[] CleanHideJudgementNames =
        {
            "hit50", "hit50@2x", "hit100", "hit100@2x",
            "hit100k", "hit100k@2x", "hit0", "hit0@2x"
        };

        static readonly HashSet<string> CleanMuteSoundSet = new HashSet<string>(CleanMuteSoundNames, StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> CleanAudioExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".wav", ".mp3", ".ogg" };
        static readonly HashSet<string> CleanImageExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg" };
        static readonly Regex CleanJudgementFileRx = new Regex(@"^hit(?:50|100k?|0)(?:-\d+)?(?:@2x)?$", RegexOptions.IgnoreCase);

        // Valid 44-byte silent PCM WAV (44100 Hz, 16-bit mono, 0 sample bytes)
        public static readonly byte[] SilentWav44 = BuildSilentWav44();
        // Valid 1x1 transparent RGBA PNG
        public static readonly byte[] TransparentPng1x1 = BuildTransparent1x1Png();

        static byte[] BuildSilentWav44()
        {
            using (var ms = new MemoryStream(44))
            using (var w = new BinaryWriter(ms))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF"));
                w.Write(36);
                w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt "));
                w.Write(16);
                w.Write((ushort)1);     // PCM
                w.Write((ushort)1);     // mono
                w.Write(44100);         // sample rate
                w.Write(88200);         // byte rate
                w.Write((ushort)2);     // block align
                w.Write((ushort)16);    // bits per sample
                w.Write(Encoding.ASCII.GetBytes("data"));
                w.Write(0);             // 0 sample bytes
                w.Flush();
                return ms.ToArray();
            }
        }

        static byte[] BuildTransparent1x1Png()
        {
            byte[] ihdr = { 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0 };
            // zlib stored block wrapping 1 scanline: filter byte 0 + RGBA(0,0,0,0) + Adler32 = 0x00050001
            byte[] idat = { 0x78, 0x01, 0x01, 0x05, 0x00, 0xFA, 0xFF, 0, 0, 0, 0, 0, 0x00, 0x05, 0x00, 0x01 };
            using (var ms = new MemoryStream())
            {
                ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, 0, 8);
                WritePngChunk(ms, "IHDR", ihdr);
                WritePngChunk(ms, "IDAT", idat);
                WritePngChunk(ms, "IEND", new byte[0]);
                return ms.ToArray();
            }
        }

        static void WritePngChunk(Stream dst, string type, byte[] data)
        {
            byte[] t = Encoding.ASCII.GetBytes(type);
            WriteBeUInt32(dst, (uint)data.Length);
            dst.Write(t, 0, 4);
            if (data.Length > 0) dst.Write(data, 0, data.Length);
            uint crc = 0xFFFFFFFFu;
            foreach (byte b in t) crc = StepCrc32(crc, b);
            foreach (byte b in data) crc = StepCrc32(crc, b);
            WriteBeUInt32(dst, crc ^ 0xFFFFFFFFu);
        }

        static uint StepCrc32(uint crc, byte b)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            return crc;
        }

        static void WriteBeUInt32(Stream dst, uint v)
        {
            dst.WriteByte((byte)(v >> 24));
            dst.WriteByte((byte)((v >> 16) & 0xFF));
            dst.WriteByte((byte)((v >> 8) & 0xFF));
            dst.WriteByte((byte)(v & 0xFF));
        }

        public static CuratedSkin FindCuratedSkin(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            return CuratedSkins.FirstOrDefault(s => s.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        static readonly HashSet<string> SkinAssetExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".png", ".jpg", ".wav", ".ogg", ".mp3" };

        public static bool IsSkinAssetFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return false;
            string name = Path.GetFileName(filePath);
            if (name.Equals("skin.ini", StringComparison.OrdinalIgnoreCase)) return true;
            return SkinAssetExts.Contains(Path.GetExtension(name));
        }

        public static bool IsValidSkinDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
            try
            {
                return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any(IsSkinAssetFile);
            }
            catch { return false; }
        }

        static IEnumerable<string> EnumerateLazerExportDirs(string lazerRoot)
        {
            if (string.IsNullOrWhiteSpace(lazerRoot)) yield break;
            string exp = LazerExportsDir(lazerRoot);
            if (!string.IsNullOrWhiteSpace(exp) && Directory.Exists(exp)) yield return exp;
            if (Directory.Exists(lazerRoot) && !string.Equals(exp, lazerRoot, StringComparison.OrdinalIgnoreCase))
                yield return lazerRoot;
        }

        public static List<string> ListSkins(string stableRoot, string cachedSkinsDir = null, string lazerRoot = null)
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void ScanOskFiles(string dir)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                try
                {
                    foreach (var osk in Directory.EnumerateFiles(dir, "*.osk", SearchOption.TopDirectoryOnly))
                    {
                        string name = Path.GetFileNameWithoutExtension(osk);
                        if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith(".") && !name.StartsWith("_")
                            && !name.Equals("Default", StringComparison.OrdinalIgnoreCase))
                            found.Add(name);
                    }
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }

            void ScanDir(string dir)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        string name = Path.GetFileName(sub);
                        if (string.IsNullOrWhiteSpace(name) || name.StartsWith(".") || name.StartsWith("_")
                            || name.Equals("Default", StringComparison.OrdinalIgnoreCase)) continue;
                        if (IsValidSkinDir(sub)) found.Add(name);
                    }
                    ScanOskFiles(dir);
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }

            ScanDir(StableSkinsDir(stableRoot));
            if (!string.IsNullOrWhiteSpace(cachedSkinsDir)) ScanDir(cachedSkinsDir);
            foreach (var lDir in EnumerateLazerExportDirs(lazerRoot)) ScanOskFiles(lDir);
            ScanOskFiles(MadeSkinsDir);

            var skins = new List<string> { "Default" };
            skins.AddRange(found.OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
            return skins;
        }

        public static List<SkinMenuItem> BuildSkinMenuItems(string stableRoot, string cachedSkinsDir, string lazerRoot = null)
        {
            var local = ListSkins(stableRoot, cachedSkinsDir, lazerRoot);
            var localSet = new HashSet<string>(local, StringComparer.OrdinalIgnoreCase);
            var items = new List<SkinMenuItem>(local.Count + CuratedSkins.Length);

            foreach (var name in local)
            {
                items.Add(new SkinMenuItem
                {
                    Name = name,
                    NeedsInstall = false,
                    Curated = FindCuratedSkin(name)
                });
            }

            bool firstCurated = true;
            foreach (var c in CuratedSkins)
            {
                if (localSet.Contains(c.Name)) continue;
                items.Add(new SkinMenuItem
                {
                    Name = c.Name,
                    NeedsInstall = true,
                    SeparatorBefore = firstCurated,
                    Curated = c
                });
                firstCurated = false;
            }
            return items;
        }

        public static string FindOskForSkin(string skinName, string stableRoot, string cachedSkinsDir, string lazerRoot = null)
        {
            if (string.IsNullOrWhiteSpace(skinName) || skinName.Equals("Default", StringComparison.OrdinalIgnoreCase)) return null;
            var dirs = new List<string>();
            if (!string.IsNullOrWhiteSpace(cachedSkinsDir)) dirs.Add(cachedSkinsDir);
            string stableSkins = StableSkinsDir(stableRoot);
            if (!string.IsNullOrWhiteSpace(stableSkins)) dirs.Add(stableSkins);
            dirs.AddRange(EnumerateLazerExportDirs(lazerRoot));
            if (!string.IsNullOrWhiteSpace(MadeSkinsDir)) dirs.Add(MadeSkinsDir);

            foreach (var dir in dirs)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                try
                {
                    var match = Directory.EnumerateFiles(dir, "*.osk", SearchOption.TopDirectoryOnly)
                        .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Equals(skinName, StringComparison.OrdinalIgnoreCase));
                    if (match != null) return match;
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            return null;
        }

        public static string FindSkinDir(string skinName, string stableRoot, string cachedSkinsDir)
        {
            if (string.IsNullOrWhiteSpace(skinName) || skinName.Equals("Default", StringComparison.OrdinalIgnoreCase)) return null;
            if (!string.IsNullOrWhiteSpace(cachedSkinsDir))
            {
                string cached = FindExactSkinFolder(cachedSkinsDir, skinName);
                if (cached != null && IsValidSkinDir(cached)) return cached;
            }
            string stableSkins = StableSkinsDir(stableRoot);
            if (!string.IsNullOrWhiteSpace(stableSkins))
            {
                string stableDir = FindExactSkinFolder(stableSkins, skinName);
                if (stableDir != null && IsValidSkinDir(stableDir)) return stableDir;
            }
            return null;
        }

        static string FindExactSkinFolder(string parentDir, string skinName)
        {
            if (string.IsNullOrWhiteSpace(parentDir) || !Directory.Exists(parentDir)) return null;
            string direct = Path.Combine(parentDir, skinName);
            if (Directory.Exists(direct))
            {
                try
                {
                    var match = Directory.EnumerateDirectories(parentDir)
                        .FirstOrDefault(d => Path.GetFileName(d).Equals(skinName, StringComparison.OrdinalIgnoreCase));
                    return match ?? direct;
                }
                catch { return direct; }
            }
            return null;
        }

        public static bool HasRootSkinFiles(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;
            try
            {
                return Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly).Any(f =>
                {
                    string n = Path.GetFileName(f);
                    if (n.Equals("skin.ini", StringComparison.OrdinalIgnoreCase)) return true;
                    string ext = Path.GetExtension(n);
                    return ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
                });
            }
            catch { return false; }
        }

        public static bool FlattenSkinDirectoryIfNested(string skinDir)
        {
            if (string.IsNullOrWhiteSpace(skinDir) || !Directory.Exists(skinDir)) return false;
            bool flattened = false;
            for (int depth = 0; depth < 4; depth++)
            {
                if (HasRootSkinFiles(skinDir)) break;
                List<string> subs;
                try
                {
                    subs = Directory.EnumerateDirectories(skinDir)
                        .Where(d =>
                        {
                            string name = Path.GetFileName(d);
                            return !name.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)
                                && !name.StartsWith(".", StringComparison.Ordinal)
                                && !name.StartsWith("_flat_", StringComparison.OrdinalIgnoreCase);
                        })
                        .ToList();
                }
                catch { break; }

                string nested = null;
                if (subs.Count == 1 && IsValidSkinDir(subs[0])) nested = subs[0];
                else
                {
                    var validSubs = subs.Where(IsValidSkinDir).ToList();
                    if (validSubs.Count == 1) nested = validSubs[0];
                }
                if (nested == null) break;

                string tmpStage = Path.Combine(skinDir, "_flat_" + Guid.NewGuid().ToString("N"));
                Directory.Move(nested, tmpStage);
                try
                {
                    foreach (var d in Directory.EnumerateDirectories(tmpStage))
                    {
                        string dstD = Path.Combine(skinDir, Path.GetFileName(d));
                        if (!Directory.Exists(dstD)) Directory.Move(d, dstD);
                        else
                        {
                            CopyDirectoryContents(d, dstD);
                            try { Directory.Delete(d, true); } catch (Exception hid) { Log.Hidden(hid); }
                        }
                    }
                    foreach (var f in Directory.EnumerateFiles(tmpStage))
                    {
                        string dstF = Path.Combine(skinDir, Path.GetFileName(f));
                        if (File.Exists(dstF)) File.Delete(dstF);
                        File.Move(f, dstF);
                    }
                    flattened = true;
                }
                finally
                {
                    try { if (Directory.Exists(tmpStage)) Directory.Delete(tmpStage, true); } catch (Exception hid) { Log.Hidden(hid); }
                }
            }
            return flattened;
        }

        public static string EnsureSkinExtracted(string skinName, string stableRoot, string cachedSkinsDir, string lazerRoot = null)
        {
            if (string.IsNullOrWhiteSpace(skinName) || skinName.Equals("Default", StringComparison.OrdinalIgnoreCase)) return null;
            if (!string.IsNullOrWhiteSpace(cachedSkinsDir))
            {
                string cached = FindExactSkinFolder(cachedSkinsDir, skinName);
                if (cached != null && IsValidSkinDir(cached))
                {
                    // the .osk is newer than the copy unpacked from it (he downloaded the skin again): unpacked again
                    string newer = FindOskForSkin(skinName, stableRoot, cachedSkinsDir, lazerRoot);
                    if (newer != null && OlderThan(cached, newer))
                        try { return Path.Combine(cachedSkinsDir, ImportOskSkin(newer, cachedSkinsDir, skinName)); }
                        catch (Exception ex) { Log.Write("skin: " + ex.Message); }   // a broken .osk: the copy that works stays
                    FlattenSkinDirectoryIfNested(cached);
                    return cached;
                }
            }
            string existing = FindSkinDir(skinName, stableRoot, cachedSkinsDir);
            if (existing != null) return existing;
            string osk = FindOskForSkin(skinName, stableRoot, cachedSkinsDir, lazerRoot);
            if (osk != null && !string.IsNullOrWhiteSpace(cachedSkinsDir))
            {
                string importedName = ImportOskSkin(osk, cachedSkinsDir, skinName);
                return Path.Combine(cachedSkinsDir, importedName);
            }
            return null;
        }

        public static void ResolveRenderSkin(
            string selectedSkin,
            string stableOverride,
            string cachedSkinsDir,
            string lazerOverride,
            bool cleanPlay,
            out string skinsParentDir,
            out string skinFolderName)
        {
            string stableRoot = DetectStableRoot(stableOverride);
            string lazerRoot = DetectLazerRoot(lazerOverride);
            string foundSkinDir = EnsureSkinExtracted(selectedSkin, stableRoot, cachedSkinsDir, lazerRoot);
            if (!string.IsNullOrWhiteSpace(foundSkinDir) && !string.IsNullOrWhiteSpace(cachedSkinsDir))
            {
                string normFound = Path.GetFullPath(foundSkinDir).TrimEnd('\\', '/');
                string normCache = Path.GetFullPath(cachedSkinsDir).TrimEnd('\\', '/');
                if (normFound.StartsWith(normCache + "\\", StringComparison.OrdinalIgnoreCase))
                    FlattenSkinDirectoryIfNested(foundSkinDir);
            }

            if (cleanPlay)
            {
                string cleanDir = Path.Combine(cachedSkinsDir, CleanTempSkinName);
                PrepareCleanPlaySkin(foundSkinDir, cleanDir);
                skinsParentDir = Path.GetDirectoryName(cleanDir);
                skinFolderName = Path.GetFileName(cleanDir);
                return;
            }

            if (!string.IsNullOrWhiteSpace(foundSkinDir) && Directory.Exists(foundSkinDir))
            {
                skinsParentDir = Path.GetDirectoryName(foundSkinDir);
                skinFolderName = Path.GetFileName(foundSkinDir);
                return;
            }

            skinsParentDir = ResolveSkinsDir(stableOverride) ?? cachedSkinsDir;
            skinFolderName = "default";
        }

        static bool OlderThan(string dir, string osk)
        {
            try { return File.GetLastWriteTimeUtc(osk) > Directory.GetCreationTimeUtc(dir).AddSeconds(2); }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        public static string ImportOskSkin(string oskPath, string cachedSkinsDir, string targetSkinName = null)
        {
            if (string.IsNullOrWhiteSpace(oskPath) || !File.Exists(oskPath))
                throw new FileNotFoundException("Skin archive (.osk) not found.", oskPath);
            if (string.IsNullOrWhiteSpace(cachedSkinsDir))
                throw new ArgumentException("Target skins directory is missing.");

            string rawName = !string.IsNullOrWhiteSpace(targetSkinName)
                ? targetSkinName
                : (Path.GetFileNameWithoutExtension(oskPath) ?? "ImportedSkin");
            foreach (char c in Path.GetInvalidFileNameChars()) rawName = rawName.Replace(c, '_');
            string skinName = rawName.Trim();
            if (skinName.TrimEnd('.', ' ').Length == 0 || skinName.Equals("Default", StringComparison.OrdinalIgnoreCase))
                skinName = "ImportedSkin";

            string destDir = Path.Combine(cachedSkinsDir, skinName);
            if (IsValidSkinDir(destDir) && !OlderThan(destDir, oskPath))
            {
                FlattenSkinDirectoryIfNested(destDir);
                return skinName;
            }

            Directory.CreateDirectory(cachedSkinsDir);
            string stageDir = Path.Combine(cachedSkinsDir, "_unpack_" + Guid.NewGuid().ToString("N"));
            try
            {
                OsuHost.Unzip(oskPath, stageDir);

                // the old copy goes in one step: one a render is reading right now stays whole, and is replaced next time
                if (Directory.Exists(destDir))
                {
                    if (!IsValidSkinDir(stageDir) && IsValidSkinDir(destDir)) return skinName;
                    string aside = Path.Combine(cachedSkinsDir, "_unpack_" + Guid.NewGuid().ToString("N"));
                    try { Directory.Move(destDir, aside); }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Log.Hidden(ex); return skinName; }
                    try { Directory.Delete(aside, true); } catch (Exception hid) { Log.Hidden(hid); }
                }
                try
                {
                    Directory.Move(stageDir, destDir);
                }
                catch
                {
                    CopyDirectoryContents(stageDir, destDir);
                }
                FlattenSkinDirectoryIfNested(destDir);
                // Windows can give a folder the birthday of the one it replaced, and OlderThan goes by it
                try { var now = DateTime.UtcNow; var osk = File.GetLastWriteTimeUtc(oskPath); Directory.SetCreationTimeUtc(destDir, osk > now ? osk : now); } catch (Exception hid) { Log.Hidden(hid); }
                return skinName;
            }
            finally
            {
                try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true); } catch (Exception hid) { Log.Hidden(hid); }
            }
        }

        public static void PrepareCleanPlaySkin(string sourceSkinDir, string cleanTargetDir)
        {
            if (string.IsNullOrWhiteSpace(cleanTargetDir))
                throw new ArgumentException("Clean play skin target directory is missing.");

            if (Directory.Exists(cleanTargetDir))
                try { Directory.Delete(cleanTargetDir, true); } catch (Exception hid) { Log.Hidden(hid); }
            Directory.CreateDirectory(cleanTargetDir);

            if (!string.IsNullOrWhiteSpace(sourceSkinDir) && Directory.Exists(sourceSkinDir))
                CopyDirectoryContents(sourceSkinDir, cleanTargetDir);

            // Remove any conflicting sound or judgement assets (including .mp3/.ogg and animated frames like hit50-0.png)
            foreach (var f in Directory.EnumerateFiles(cleanTargetDir, "*", SearchOption.AllDirectories).ToList())
            {
                string ext = Path.GetExtension(f);
                string stem = Path.GetFileNameWithoutExtension(f);
                if (CleanAudioExts.Contains(ext) && CleanMuteSoundSet.Contains(stem))
                {
                    try { File.Delete(f); } catch (Exception hid) { Log.Hidden(hid); }
                    continue;
                }
                if (CleanImageExts.Contains(ext) && CleanJudgementFileRx.IsMatch(stem))
                {
                    try { File.Delete(f); } catch (Exception hid) { Log.Hidden(hid); }
                }
            }

            foreach (var name in CleanMuteSoundNames)
                File.WriteAllBytes(Path.Combine(cleanTargetDir, name + ".wav"), SilentWav44);

            foreach (var name in CleanHideJudgementNames)
                File.WriteAllBytes(Path.Combine(cleanTargetDir, name + ".png"), TransparentPng1x1);
        }

        public static void CleanupCleanTempSkin(string cleanTargetDir)
        {
            if (string.IsNullOrWhiteSpace(cleanTargetDir)) return;
            try { if (Directory.Exists(cleanTargetDir)) Directory.Delete(cleanTargetDir, true); } catch (Exception hid) { Log.Hidden(hid); }
            try
            {
                // ones a crash left behind
                string parent = Path.GetDirectoryName(cleanTargetDir);
                if (Directory.Exists(parent))
                    foreach (var d in Directory.GetDirectories(parent, CleanTempSkins + "*"))
                        if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(d) > TimeSpan.FromDays(1)) Directory.Delete(d, true);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        static void CopyDirectoryContents(string srcDir, string dstDir)
        {
            Directory.CreateDirectory(dstDir);
            foreach (var d in Directory.EnumerateDirectories(srcDir, "*", SearchOption.AllDirectories))
            {
                string rel = d.Substring(srcDir.Length).TrimStart('\\', '/');
                if (rel.Length > 0) Directory.CreateDirectory(Path.Combine(dstDir, rel));
            }
            foreach (var f in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
            {
                string rel = f.Substring(srcDir.Length).TrimStart('\\', '/');
                string dst = Path.Combine(dstDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(f, dst, true);
            }
        }
    }

    // ---------------------------------------------------------------- minimal zero-dependency JSON parser/writer
    static class OsuJson
    {
        // nested deeper than this is no answer Refill knows, and would run the program out of stack
        const int Deepest = 128;
        public static object ParseValue(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            int i = 0;
            SkipWs(json, ref i);
            return ReadValue(json, ref i, 0);
        }

        public static Dictionary<string, object> ParseObject(string json)
        {
            return ParseValue(json) as Dictionary<string, object> ?? new Dictionary<string, object>();
        }

        public static Dictionary<string, object> EnsureObj(Dictionary<string, object> parent, string key)
        {
            if (parent.TryGetValue(key, out object v) && v is Dictionary<string, object> d) return d;
            d = new Dictionary<string, object>();
            parent[key] = d;
            return d;
        }

        static void SkipWs(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static object ReadValue(string s, ref int i, int deep)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            if ((c == '{' || c == '[') && deep >= Deepest) { i = s.Length; return null; }
            if (c == '{') return ReadObj(s, ref i, deep + 1);
            if (c == '[') return ReadArr(s, ref i, deep + 1);
            if (c == '"') return ReadStr(s, ref i);
            if (c == 't' && string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (c == 'f' && string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (c == 'n' && string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            return ReadNum(s, ref i);
        }

        static Dictionary<string, object> ReadObj(string s, ref int i, int deep)
        {
            var d = new Dictionary<string, object>();
            i++; // '{'
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (i < s.Length)
            {
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != '"') break;
                string k = ReadStr(s, ref i);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                d[k] = ReadValue(s, ref i, deep);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; break; }
                break;
            }
            return d;
        }

        static List<object> ReadArr(string s, ref int i, int deep)
        {
            var list = new List<object>();
            i++; // '['
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return list; }
            while (i < s.Length)
            {
                list.Add(ReadValue(s, ref i, deep));
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; break; }
                break;
            }
            return list;
        }

        static string ReadStr(string s, ref int i)
        {
            i++; // '"'
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c == '\\' && i < s.Length)
                {
                    char e = s[i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 <= s.Length && int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int u))
                            { sb.Append((char)u); i += 4; }
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        static object ReadNum(string s, ref int i)
        {
            int start = i;
            if (i < s.Length && s[i] == '-') i++;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.' || s[i] == 'e' || s[i] == 'E' || s[i] == '+' || s[i] == '-')) i++;
            string raw = s.Substring(start, i - start);
            if (raw.IndexOfAny(new[] { '.', 'e', 'E' }) < 0 && long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long lv)) return lv;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double dv)) return dv;
            return 0;
        }

        public static string Write(object value, int indent = 0)
        {
            var sb = new StringBuilder();
            WriteVal(sb, value, indent);
            return sb.ToString();
        }

        static void WriteVal(StringBuilder sb, object v, int indent)
        {
            if (v == null) { sb.Append("null"); return; }
            if (v is bool b) { sb.Append(b ? "true" : "false"); return; }
            if (v is int || v is long || v is double || v is float) { sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)); return; }
            if (v is string s) { WriteStr(sb, s); return; }
            if (v is IDictionary dict)
            {
                if (dict.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\n");
                int k = 0;
                foreach (DictionaryEntry de in dict)
                {
                    if (k++ > 0) sb.Append(",\n");
                    sb.Append(' ', (indent + 1) * 2);
                    WriteStr(sb, de.Key.ToString());
                    sb.Append(": ");
                    WriteVal(sb, de.Value, indent + 1);
                }
                sb.Append('\n').Append(' ', indent * 2).Append('}');
                return;
            }
            if (v is IEnumerable list)
            {
                var items = list.Cast<object>().ToList();
                if (items.Count == 0) { sb.Append("[]"); return; }
                sb.Append("[\n");
                for (int i = 0; i < items.Count; i++)
                {
                    if (i > 0) sb.Append(",\n");
                    sb.Append(' ', (indent + 1) * 2);
                    WriteVal(sb, items[i], indent + 1);
                }
                sb.Append('\n').Append(' ', indent * 2).Append(']');
                return;
            }
            WriteStr(sb, v.ToString());
        }

        static void WriteStr(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.Append("\\u" + ((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    // ---------------------------------------------------------------- danser-go config + arguments + renderer
    class OsuRenderOptions
    {
        public string ReplayPath;
        public OsuSource Source = OsuSource.Stable;
        public string StableRoot;
        public string LazerRoot;
        public string SongsDir;
        public string SkinsDir;
        public string Skin = "Default";
        public OsuQuality Quality = OsuQuality.P1080_60;
        public int Dim = 85;
        public bool PpCounter = true;
        public bool HitError = true;
        public bool Storyboard = false;
        public bool CleanPlay = false;
        public int Volume = 80;
        public string OutputDir;
        public string OutputName;
        public Action<Dictionary<string, object>> Tweak;
        public int Still;   // > 0: no video, one picture at this many seconds (the render tab's preview)
    }

    static class DanserConfig
    {

        public static string BuildSettingsJson(OsuRenderOptions opt, bool useNvenc, string baseDefaultJson = null)
        {
            var root = OsuJson.ParseObject(baseDefaultJson);

            var gen = OsuJson.EnsureObj(root, "General");
            string songs = !string.IsNullOrWhiteSpace(opt.SongsDir) ? opt.SongsDir : OsuPaths.StableSongsDir(opt.StableRoot);
            string skins = !string.IsNullOrWhiteSpace(opt.SkinsDir) ? opt.SkinsDir : OsuPaths.StableSkinsDir(opt.StableRoot);
            if (!string.IsNullOrWhiteSpace(songs)) gen["OsuSongsDir"] = songs;
            if (!string.IsNullOrWhiteSpace(skins)) gen["OsuSkinsDir"] = skins;
            // danser-go cannot read lazer's client.realm database; always clear OsuLazerDir so it uses extracted Songs folders
            gen.Remove("OsuLazerDir");

            var audio = OsuJson.EnsureObj(root, "Audio");
            double vol = Math.Max(0, Math.Min(100, opt.Volume)) / 100.0;
            audio["GeneralVolume"] = Math.Round(vol, 2);
            audio["MusicVolume"] = 1.0;
            audio["SampleVolume"] = 1.0;
            if (opt.CleanPlay)
            {
                audio["IgnoreBeatmapSamples"] = true;
                audio["IgnoreBeatmapSampleVolume"] = true;
            }

            var skin = OsuJson.EnsureObj(root, "Skin");
            skin["CurrentSkin"] = string.IsNullOrWhiteSpace(opt.Skin) || opt.Skin.Equals("Default", StringComparison.OrdinalIgnoreCase) ? "default" : opt.Skin;
            ApplySkinColours(root, skin);

            double dimVal = Math.Max(0, Math.Min(100, opt.Dim)) / 100.0;
            var playfield = OsuJson.EnsureObj(root, "Playfield");
            // straight into the map: no seizure warning (danser adds 5 s for it only while it is on) and no danser logo
            OsuJson.EnsureObj(playfield, "SeizureWarning")["Enabled"] = false;
            OsuJson.EnsureObj(playfield, "Logo")["Enabled"] = false;
            var bg = OsuJson.EnsureObj(playfield, "Background");
            bg["LoadStoryboards"] = opt.Storyboard;
            bg["LoadVideos"] = opt.Storyboard;
            var dimObj = OsuJson.EnsureObj(bg, "Dim");
            dimObj["Intro"] = Math.Round(dimVal, 2);
            dimObj["Normal"] = Math.Round(dimVal, 2);
            dimObj["Breaks"] = Math.Round(Math.Max(0, dimVal - 0.20), 2);

            var gameplay = OsuJson.EnsureObj(root, "Gameplay");
            var pp = OsuJson.EnsureObj(gameplay, "PPCounter");
            pp["Show"] = opt.PpCounter;
            var err = OsuJson.EnsureObj(gameplay, "HitErrorMeter");
            err["Show"] = opt.HitError;
            // danser frames the play area and darkens inside the frame; osu! shows neither
            OsuJson.EnsureObj(gameplay, "Boundaries")["Enabled"] = false;

            var rec = OsuJson.EnsureObj(root, "Recording");
            int w = opt.Quality == OsuQuality.P1080_60 ? 1920 : 1280;
            int h = opt.Quality == OsuQuality.P1080_60 ? 1080 : 720;
            rec["FrameWidth"] = w;
            rec["FrameHeight"] = h;
            rec["FPS"] = 60;
            rec["Container"] = "mp4";
            rec["Encoder"] = useNvenc ? "h264_nvenc" : "libx264";
            rec["PixelFormat"] = "yuv420p";
            if (!string.IsNullOrWhiteSpace(opt.OutputDir)) rec["OutputDir"] = opt.OutputDir;
            rec["AudioCodec"] = "aac";

            bool compact = opt.Quality == OsuQuality.CompactDiscord;
            var aac = OsuJson.EnsureObj(rec, "aac");
            aac["Bitrate"] = compact ? "96k" : opt.Quality == OsuQuality.P720_60 ? "160k" : "192k";

            var x264 = OsuJson.EnsureObj(rec, "libx264");
            if (compact)
            {
                // Tuned so typical ~2.5 min plays stay under ~18 MB (Discord's 20 MB limit) with clean 720p60 quality
                x264["RateControl"] = "vbr";
                x264["Bitrate"] = "780k";
                x264["Preset"] = "fast";
                x264["Profile"] = "high";
                x264["AdditionalOptions"] = "-maxrate 860k -bufsize 1560k -pix_fmt yuv420p -movflags +faststart";
            }
            else
            {
                x264["RateControl"] = "crf";
                x264["CRF"] = 23;
                x264["Preset"] = "fast";
                x264["Profile"] = "high";
                x264["AdditionalOptions"] = "-pix_fmt yuv420p -movflags +faststart";
            }

            var nvenc = OsuJson.EnsureObj(rec, "h264_nvenc");
            if (compact)
            {
                nvenc["RateControl"] = "vbr";
                nvenc["Bitrate"] = "780k";
                nvenc["Preset"] = "p4";
                nvenc["Profile"] = "high";
                nvenc["AdditionalOptions"] = "-maxrate 860k -bufsize 1560k -pix_fmt yuv420p -movflags +faststart";
            }
            else
            {
                nvenc["RateControl"] = "cq";
                nvenc["CQ"] = 24;
                nvenc["Preset"] = "p4";
                nvenc["Profile"] = "high";
                nvenc["AdditionalOptions"] = "-pix_fmt yuv420p -movflags +faststart";
            }

            opt.Tweak?.Invoke(root);
            return OsuJson.Write(root);
        }

        // danser-go's own defaults paint rainbow colours over circles, sliders and the cursor.
        // The video should look like the skin in osu!, so take every colour from its skin.ini (key names: danser-go 0.12).
        static void ApplySkinColours(Dictionary<string, object> root, Dictionary<string, object> skin)
        {
            skin["UseColorsFromSkin"] = true;
            skin["UseBeatmapColors"] = false;
            OsuJson.EnsureObj(skin, "Cursor")["UseSkinCursor"] = true;

            var objects = OsuJson.EnsureObj(OsuJson.EnsureObj(root, "Objects"), "Colors");
            objects["UseSkinComboColors"] = true;
            objects["UseComboColors"] = false;
            objects["UseBeatmapComboColors"] = false;
            OsuJson.EnsureObj(objects, "Color")["EnableRainbow"] = false;

            var sliders = OsuJson.EnsureObj(objects, "Sliders");
            OsuJson.EnsureObj(OsuJson.EnsureObj(sliders, "Border"), "Color")["EnableRainbow"] = false;
            OsuJson.EnsureObj(OsuJson.EnsureObj(sliders, "Body"), "Color")["EnableRainbow"] = false;

            OsuJson.EnsureObj(OsuJson.EnsureObj(root, "Cursor"), "Colors")["EnableRainbow"] = false;
        }

        public static string BuildFaststartRemuxArgs(string inputPath, string outputPath) =>
            "-hide_banner -loglevel error -y -i \"" + inputPath + "\" -c copy -movflags +faststart \"" + outputPath + "\"";

        public static void ComputeUploadBitrates(double durationSeconds, long targetBytes, out int videoKbps, out int audioKbps)
        {
            double sec = durationSeconds > 1.0 ? durationSeconds : 180.0;
            int totalKbps = (int)Math.Max(180, Math.Min(4500, (targetBytes * 8.0) / sec / 1000.0));
            audioKbps = totalKbps >= 500 ? 96 : 64;
            videoKbps = Math.Max(120, totalKbps - audioKbps);
        }

        public static string BuildUploadCompressArgs(string inputPath, string outputPath, int videoKbps, int audioKbps) =>
            "-hide_banner -loglevel error -y -i \"" + inputPath + "\" -vf \"scale=-2:min(720\\,ih)\" -c:v libx264 -preset fast -pix_fmt yuv420p -b:v "
            + videoKbps + "k -maxrate " + (int)(videoKbps * 1.15) + "k -bufsize " + (videoKbps * 2) + "k -c:a aac -b:a "
            + audioKbps + "k -movflags +faststart \"" + outputPath + "\"";

        public static string SanitizeOutName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "osu-play";
            // Always strip any drive/directory prefix and .mp4 extension; danser -out accepts base name only
            string name = raw.Trim();
            int slash = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/'));
            if (slash >= 0) name = name.Substring(slash + 1);
            if (name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            name = name.Replace(":", "_").Trim().TrimEnd('.');
            if (name.Length > 100) name = name.Substring(0, 100).Trim();
            return name.Length == 0 ? "osu-play" : name;
        }

        public static List<string> BuildArgs(string replayPath, string settingsName, string outputBaseName, string skinName = null, int still = 0)
        {
            string safeOut = SanitizeOutName(outputBaseName);
            var args = new List<string>
            {
                "-replay=" + replayPath,
                "-settings=" + settingsName,
                "-out=" + safeOut,
                still > 0 ? "-ss=" + still : "-record",   // one picture, or the whole video
                "-preciseprogress",
                "-noupdatecheck"
            };
            if (!string.IsNullOrWhiteSpace(skinName) && !skinName.Equals("default", StringComparison.OrdinalIgnoreCase))
                args.Add("-skin=" + skinName);
            return args;
        }

        public static ProcessStartInfo BuildProcessStartInfo(string danserExe, string danserDir, string ffmpegDir, string replayPath, string settingsName, string outputBaseName, string skinName = null, int still = 0)
        {
            string args = string.Join(" ", BuildArgs(replayPath, settingsName, outputBaseName, skinName, still).Select(Q));
            var psi = new ProcessStartInfo(danserExe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = danserDir
            };
            string oldPath = Environment.GetEnvironmentVariable("PATH") ?? "";
            if (!string.IsNullOrWhiteSpace(ffmpegDir))
                psi.EnvironmentVariables["PATH"] = ffmpegDir + (oldPath.Length > 0 ? ";" + oldPath : "");
            return psi;
        }

        public static string SafeOutputBaseName(OsuReplay replay)
        {
            string raw = replay != null ? Path.GetFileNameWithoutExtension(replay.FilePath ?? "") : "osu-play";
            return SanitizeOutName(raw);
        }

        static string Q(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return a;
            var sb = new StringBuilder("\"");
            int bs = 0;
            foreach (char c in a)
            {
                if (c == '\\') { bs++; continue; }
                if (c == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); bs = 0; continue; }
                sb.Append('\\', bs); bs = 0; sb.Append(c);
            }
            sb.Append('\\', bs * 2);
            sb.Append('"');
            return sb.ToString();
        }

        public static string FreeMp4Path(string folder, string baseName)
        {
            string path = Path.Combine(folder, baseName + ".mp4");
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, baseName + " (" + i + ").mp4");
            return path;
        }
    }

    static class OsuEngine
    {
        public static string ToolsDir = OsuHost.DanserDir();
        public static string CachedSongsDir => Path.Combine(ToolsDir, "songs");
        public static string CachedSkinsDir => Path.Combine(ToolsDir, "skins");
        const string DanserZip = "https://github.com/Wieku/danser-go/releases/download/0.12.1/danser-0.12.1-win.zip";
        const string DanserSha256 = "68b9529ac7a745283d59d26d7fa7178d8b7cccd50d070746791c397b7594da71";
        public const string CatboyMd5Prefix = "https://catboy.best/api/v2/md5/";
        public const string OsuDirectMd5Prefix = "https://osu.direct/api/v2/md5/";
        public const string CatboyOszPrefix = "https://catboy.best/d/";
        public const string NerinyanOszPrefix = "https://api.nerinyan.moe/d/";
        public const string OrdrSkinsApiPrefix = "https://apis.issou.best/ordr/skins?search=";
        public const string MissingBeatmapMessage = "Beatmap not found locally or on mirrors. Pick your osu! Songs folder or import the map.";

        static readonly object procLock = new object();
        static Process activeProc;
        static string activeTempDir;
        static bool cancelRequested;
        static bool? nvencSupported;
        public const long CatboxMaxBytes = 200L * 1024L * 1024L;
        public const string CatboxApiUrl = "https://catbox.moe/user/api.php";
        public const string LitterboxApiUrl = "https://litterbox.catbox.moe/resources/internals/api.php";
        public const long DiscordProxySafeMaxBytes = 25L * 1024L * 1024L;
        public const long UploadTargetMaxBytes = 22L * 1024L * 1024L;
        public const int UploadHostStallTimeoutMs = 25000;

        public static bool IsBusy { get; private set; }
        public static bool IsRendering { get; private set; }

        public static void EnsureNetworkDefaults()
        {
            ServicePointManager.Expect100Continue = false;
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; }
            catch { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
        }





        static Task RunFfmpegArgsAsync(string ffmpegExe, string args, CancellationToken ct) => Task.Run(() =>
        {
            using (var p = Process.Start(new ProcessStartInfo(ffmpegExe, args) { UseShellExecute = false, CreateNoWindow = true }))
            {
                while (!p.WaitForExit(100))
                    if (ct.IsCancellationRequested) { OsuHost.KillTree(p); ct.ThrowIfCancellationRequested(); }
                if (p.ExitCode != 0) throw new Exception("ffmpeg exited with code " + p.ExitCode);
            }
        }, ct);

        // the new file under the old one's name. When that can't be done, the old one is back where it was
        internal static void SwapIn(string fresh, string path)
        {
            string old = path + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(path, old);
            try { File.Move(fresh, path); }
            catch { File.Move(old, path); throw; }
            try { File.Delete(old); } catch (Exception hid) { Log.Hidden(hid); }
        }

        static async Task<string> EnsureFaststartAsync(string ffmpegExe, string mp4Path, CancellationToken ct)
        {
            string fastPath = Path.Combine(Path.GetDirectoryName(mp4Path), Path.GetFileNameWithoutExtension(mp4Path) + "_faststart.mp4");
            try
            {
                await RunFfmpegArgsAsync(ffmpegExe, DanserConfig.BuildFaststartRemuxArgs(mp4Path, fastPath), ct);
                if (File.Exists(fastPath) && new FileInfo(fastPath).Length > 0)
                {
                    SwapIn(fastPath, mp4Path);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                try { if (File.Exists(fastPath)) File.Delete(fastPath); } catch (Exception hid) { Log.Hidden(hid); }
            }
            return mp4Path;
        }

        public static string ParseOrdrSkinDownloadUrl(string json, string preferredName = null)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                object parsed = OsuJson.ParseValue(json);
                var candidates = new List<IDictionary>();

                if (parsed is IDictionary rootDict)
                {
                    foreach (var k in new[] { "skins", "data", "results" })
                    {
                        if (rootDict.Contains(k) && rootDict[k] is IEnumerable arr)
                        {
                            foreach (var item in arr)
                                if (item is IDictionary d) candidates.Add(d);
                        }
                    }
                    if (candidates.Count == 0) candidates.Add(rootDict);
                }
                else if (parsed is IEnumerable topArr)
                {
                    foreach (var item in topArr)
                        if (item is IDictionary d) candidates.Add(d);
                }

                string firstUrl = null;
                string preferredUrl = null;
                string prefNorm = NormalizeSkinToken(preferredName);

                foreach (var d in candidates)
                {
                    if (d.Contains("removed") && d["removed"] is bool rem && rem) continue;
                    string url = null;
                    foreach (var uk in new[] { "downloadLink", "downloadUrl", "download_url", "url", "link" })
                    {
                        if (d.Contains(uk) && d[uk] != null)
                        {
                            string u = Convert.ToString(d[uk], CultureInfo.InvariantCulture)?.Trim();
                            if (IsValidUploadUrl(u)) { url = u; break; }
                        }
                    }
                    if (url == null) continue;
                    if (firstUrl == null) firstUrl = url;

                    if (prefNorm.Length > 0)
                    {
                        foreach (var nk in new[] { "presentationName", "skinName", "name", "skin" })
                        {
                            if (!d.Contains(nk) || d[nk] == null) continue;
                            string candName = NormalizeSkinToken(Convert.ToString(d[nk], CultureInfo.InvariantCulture));
                            if (candName == prefNorm || candName.Contains(prefNorm) || prefNorm.Contains(candName))
                            {
                                preferredUrl = url;
                                break;
                            }
                        }
                        if (preferredUrl != null) return preferredUrl;
                    }
                }
                return preferredUrl ?? firstUrl;
            }
            catch { return null; }
        }

        static string NormalizeSkinToken(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s.ToLowerInvariant())
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        public static async Task<string> InstallCuratedSkinAsync(
            CuratedSkin skin,
            string cachedSkinsDir,
            Action<string, double> progress,
            CancellationToken ct,
            HttpMessageHandler handler = null)
        {
            if (skin == null) throw new ArgumentNullException(nameof(skin));
            string existing = OsuPaths.FindSkinDir(skin.Name, null, cachedSkinsDir);
            if (existing != null) return skin.Name;

            EnsureNetworkDefaults();
            Directory.CreateDirectory(cachedSkinsDir);
            string tempOsk = Path.Combine(cachedSkinsDir, "_curated_" + Guid.NewGuid().ToString("N") + ".osk");
            try
            {
                progress?.Invoke("Installing skin " + skin.Name + "…", -1);
                using (var http = CreateHttpClient(handler, 120))
                {
                    string queryUrl = OrdrSkinsApiPrefix + Uri.EscapeDataString(skin.SearchQuery ?? skin.Name);
                    string searchJson;
                    using (var resp = await http.GetAsync(queryUrl, ct).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode)
                            throw new Exception("Skin lookup failed (HTTP " + (int)resp.StatusCode + ").");
                        searchJson = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }

                    string dlUrl = ParseOrdrSkinDownloadUrl(searchJson, skin.Name);
                    if (string.IsNullOrEmpty(dlUrl))
                        throw new Exception("Couldn't find download URL for " + skin.Name + ".");

                    using (var dlResp = await http.GetAsync(dlUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        if (!dlResp.IsSuccessStatusCode)
                            throw new Exception("Skin download failed (HTTP " + (int)dlResp.StatusCode + ").");
                        long total = dlResp.Content.Headers.ContentLength ?? -1;
                        using (var src = await dlResp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var dst = File.Create(tempOsk))
                        {
                            byte[] buf = new byte[65536];
                            long got = 0;
                            int n;
                            while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                            {
                                if (got + n > ZipCheck.MostBytes) throw new Exception("That skin is too big.");
                                await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                                got += n;
                                if (total > 0)
                                    progress?.Invoke("Installing skin " + skin.Name + " · " + (int)(got * 100 / total) + "%", Math.Max(0, Math.Min(1, (double)got / total)));
                            }
                        }
                    }
                }

                if (!ZipCheck.Looks(tempOsk, OsuKind.Skin)) throw new Exception("What came for " + skin.Name + " isn't a skin file.");
                progress?.Invoke("Unpacking skin " + skin.Name + "…", -1);
                return await Task.Run(() => OsuPaths.ImportOskSkin(tempOsk, cachedSkinsDir, skin.Name), ct).ConfigureAwait(false);
            }
            finally
            {
                try { if (File.Exists(tempOsk)) File.Delete(tempOsk); } catch (Exception hid) { Log.Hidden(hid); }
            }
        }

        public static bool IsValidUploadUrl(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim();
            return Uri.TryCreate(t, UriKind.Absolute, out var u)
                && u.Scheme == "https" && !u.IsLoopback && u.HostNameType == UriHostNameType.Dns;
        }

        public static string FindExe()
        {
            if (!Directory.Exists(ToolsDir)) return null;
            foreach (var name in new[] { "danser-cli.exe", "danser.exe" })
            {
                string top = Path.Combine(ToolsDir, name);
                if (File.Exists(top)) return top;
                try
                {
                    var found = Directory.EnumerateFiles(ToolsDir, name, SearchOption.AllDirectories).FirstOrDefault();
                    if (found != null) return found;
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            return null;
        }

        public static bool Ready => FindExe() != null;

        public static async Task EnsureDanserAsync(Action<string, double> progress, CancellationToken ct)
        {
            if (Ready) return;
            Directory.CreateDirectory(ToolsDir);
            string zip = Path.Combine(ToolsDir, "danser-win.zip");
            string part = zip + ".part";
            string unpack = Path.Combine(ToolsDir, "_unpack");
            try
            {
                string url = DanserZip;
                ct.ThrowIfCancellationRequested();

                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = OsuHost.Agent;
                    using (ct.Register(() => wc.CancelAsync()))
                    {
                        wc.DownloadProgressChanged += (s, e) =>
                        {
                            double p = e.TotalBytesToReceive > 0 ? Math.Max(0, Math.Min(1, (double)e.BytesReceived / e.TotalBytesToReceive)) : -1;
                            string label = p >= 0 ? "Downloading danser-go " + (int)(p * 100) + "%" : "Downloading danser-go " + OsuHost.Size(e.BytesReceived);
                            progress(label, p);
                        };
                        await wc.DownloadFileTaskAsync(new Uri(url), part);
                    }
                }
                ct.ThrowIfCancellationRequested();
                if (File.Exists(zip)) File.Delete(zip);
                File.Move(part, zip);
                using (var sha = System.Security.Cryptography.SHA256.Create())
                using (var f = File.OpenRead(zip))
                    if (BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant() != DanserSha256) throw new Exception("The danser-go download didn't pass its check.");

                progress("Unpacking danser-go…", -1);
                await Task.Run(() => ExtractZip(zip, unpack), ct);

                string exe = FindExe();
                if (exe == null) throw new Exception("Couldn't find danser-cli.exe in the downloaded archive.");
            }
            finally
            {
                try { if (File.Exists(part)) File.Delete(part); } catch (Exception hid) { Log.Hidden(hid); }
                try { if (File.Exists(zip)) File.Delete(zip); } catch (Exception hid) { Log.Hidden(hid); }
                try { if (Directory.Exists(unpack)) Directory.Delete(unpack, true); } catch (Exception hid) { Log.Hidden(hid); }
            }
        }

        static void ExtractZip(string zip, string unpack)
        {
            if (Directory.Exists(unpack)) Directory.Delete(unpack, true);
            Directory.CreateDirectory(unpack);
            string tar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "tar.exe");
            if (File.Exists(tar)) RunSimple(tar, "-xf \"" + zip + "\" -C \"" + unpack + "\"", ToolsDir, 300000);
            if (!Directory.EnumerateFiles(unpack, "danser*.exe", SearchOption.AllDirectories).Any())
            {
                RunSimple("powershell.exe", EnginePacks.UnzipArgs(zip, unpack), ToolsDir, 300000);
            }
            string exe = Directory.EnumerateFiles(unpack, "danser-cli.exe", SearchOption.AllDirectories).FirstOrDefault()
                ?? Directory.EnumerateFiles(unpack, "danser.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (exe == null) throw new Exception("Couldn't unpack danser-go.");
            string srcRoot = Path.GetDirectoryName(exe);
            foreach (var dir in Directory.EnumerateDirectories(srcRoot, "*", SearchOption.AllDirectories))
            {
                string rel = dir.Substring(srcRoot.Length).TrimStart('\\', '/');
                Directory.CreateDirectory(Path.Combine(ToolsDir, rel));
            }
            foreach (var f in Directory.EnumerateFiles(srcRoot, "*", SearchOption.AllDirectories))
            {
                string rel = f.Substring(srcRoot.Length).TrimStart('\\', '/');
                string dst = Path.Combine(ToolsDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(f, dst);
            }
        }

        static void RunSimple(string exe, string args, string workDir, int timeoutMs)
        {
            using (var p = Process.Start(new ProcessStartInfo(EnginePacks.SystemTool(exe), args) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workDir }))
                if (!p.WaitForExit(timeoutMs)) try { p.Kill(); } catch (Exception hid) { Log.Hidden(hid); }
        }

        public static bool ProbeNvenc(string ffmpegExe)
        {
            if (nvencSupported.HasValue) return nvencSupported.Value;
            try
            {
                if (string.IsNullOrEmpty(ffmpegExe) || !File.Exists(ffmpegExe)) { nvencSupported = false; return false; }
                var psi = new ProcessStartInfo(ffmpegExe, "-hide_banner -loglevel error -f lavfi -i color=c=black:s=256x256:d=0.1 -frames:v 1 -c:v h264_nvenc -f null -")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
                };
                using (var p = Process.Start(psi))
                {
                    // read as it comes: a full pipe would leave ffmpeg waiting, and the answer wrong
                    p.OutputDataReceived += (o, e) => { }; p.ErrorDataReceived += (o, e) => { };
                    p.BeginOutputReadLine(); p.BeginErrorReadLine();
                    if (!p.WaitForExit(4000)) { try { p.Kill(); } catch (Exception hid) { Log.Hidden(hid); } nvencSupported = false; return false; }
                    nvencSupported = p.ExitCode == 0;
                    return nvencSupported.Value;
                }
            }
            catch { nvencSupported = false; return false; }
        }

        public static string DanserLastLogPath => Path.Combine(Paths.DataDir, "danser-last.log");

        public static async Task<string> RenderAsync(OsuReplay replay, OsuSettings st, Action<string, double> progress, CancellationTokenSource cts, int still = 0)
        {
            if (IsBusy) throw new InvalidOperationException("A render is already running.");
            IsBusy = true;
            cancelRequested = false;
            string tempDir = Path.Combine(Path.GetTempPath(), "Refill-osu-" + Guid.NewGuid().ToString("N"));
            string cleanSkinDir = Path.Combine(CachedSkinsDir, OsuPaths.CleanTempSkinName);
            lock (procLock) { activeTempDir = tempDir; }

            try
            {
                string stableRoot = OsuPaths.DetectStableRoot(st.OsuStableDir);
                string lazerRoot = OsuPaths.DetectLazerRoot(st.OsuLazerDir);
                string songsDir = OsuPaths.ResolveSongsDir(st.OsuStableDir);

                OsuPaths.EnsureSkinExtracted(st.OsuSkin, stableRoot, CachedSkinsDir, lazerRoot);
                var curated = OsuPaths.FindCuratedSkin(st.OsuSkin);
                if (curated != null && OsuPaths.FindSkinDir(st.OsuSkin, stableRoot, CachedSkinsDir) == null)
                    await InstallCuratedSkinAsync(curated, CachedSkinsDir, progress, cts.Token).ConfigureAwait(false);

                OsuPaths.ResolveRenderSkin(st.OsuSkin, st.OsuStableDir, CachedSkinsDir, st.OsuLazerDir, st.OsuCleanPlay, out string skinsDir, out string renderSkin);

                if (!OsuHost.FfmpegReady)
                    await OsuHost.EnsureFfmpegAsync(msg => progress(msg, -1), cts.Token).ConfigureAwait(false);
                cts.Token.ThrowIfCancellationRequested();

                await EnsureDanserAsync((msg, p) => progress(msg, p), cts.Token).ConfigureAwait(false);
                cts.Token.ThrowIfCancellationRequested();

                string danserExe = FindExe();
                if (danserExe == null) throw new Exception("danser-go is missing.");
                string danserDir = Path.GetDirectoryName(danserExe);
                string ffmpegExe = Path.Combine(OsuHost.FfmpegDir, "ffmpeg.exe");
                if (!File.Exists(ffmpegExe)) throw new Exception("ffmpeg.exe not found.");

                Directory.CreateDirectory(tempDir);
                IsRendering = true;

                OsuSource src = replay.SourceHint ?? OsuPaths.ParseSource(st.OsuSource, OsuPaths.DefaultSource(st.OsuStableDir, st.OsuLazerDir));
                string baseName = DanserConfig.SafeOutputBaseName(replay);

                var opt = new OsuRenderOptions
                {
                    ReplayPath = replay.FilePath,
                    Source = src,
                    StableRoot = stableRoot,
                    LazerRoot = lazerRoot,
                    SongsDir = songsDir,
                    SkinsDir = skinsDir,
                    Skin = renderSkin,
                    Quality = OsuPaths.ParseQuality(st.OsuQuality),
                    Dim = st.OsuDim,
                    PpCounter = st.OsuPp,
                    HitError = st.OsuHitError,
                    Storyboard = st.OsuStoryboard,
                    CleanPlay = st.OsuCleanPlay,
                    Volume = st.OsuVolume,
                    OutputDir = tempDir,
                    OutputName = still > 0 ? "refill-preview" : baseName,
                    Still = still,
                    Tweak = st.Tweak
                };

                progress("Checking GPU encoder…", -1);
                bool tryNvenc = await Task.Run(() => ProbeNvenc(ffmpegExe), cts.Token).ConfigureAwait(false);

                string renderedFile = await RenderWithBeatmapFallbackAsync(
                    replay,
                    opt,
                    danserDir,
                    CachedSongsDir,
                    progress,
                    cts.Token,
                    curOpt => RunWithNvencFallbackAsync(
                        tryNvenc,
                        cts.Token,
                        useNvenc => RunDanserOnceAsync(danserExe, danserDir, curOpt, useNvenc, progress, cts.Token),
                        () => progress("NVENC failed, retrying with CPU (libx264)…", -1))).ConfigureAwait(false);

                cts.Token.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(renderedFile) || !File.Exists(renderedFile))
                    throw new Exception("danser-go exited without producing an MP4. See danser-last.log.");

                if (still > 0)
                {
                    string shot = Path.Combine(Paths.DataDir, "osu-preview.png");
                    File.Copy(renderedFile, shot, true);
                    File.Delete(renderedFile);
                    return shot;
                }

                await EnsureFaststartAsync(ffmpegExe, renderedFile, cts.Token).ConfigureAwait(false);

                string osuOutDir = OsuPaths.OsuOutputDir(st.Folder);
                Directory.CreateDirectory(osuOutDir);
                string dest = DanserConfig.FreeMp4Path(osuOutDir, baseName);
                File.Move(renderedFile, dest);
                return dest;
            }
            finally
            {
                IsRendering = false;
                IsBusy = false;
                OsuPaths.CleanupCleanTempSkin(cleanSkinDir);
                CleanupTemp();
            }
        }

        public static bool LooksLikeBeatmapNotFound(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string low = text.ToLowerInvariant();
            return low.Contains("beatmap not found")
                || low.Contains("beatmap wasn't found")
                || low.Contains("couldn't find beatmap")
                || low.Contains("could not find beatmap");
        }

        static string PourUserAgent
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                string ver = v != null ? v.ToString(3) : "1.6.0";
                return "Refill/" + ver;
            }
        }

        public static HttpClient CreateHttpClient(HttpMessageHandler handler, int timeoutSec = 30)
        {
            var client = handler != null ? new HttpClient(handler, false) : new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(timeoutSec);
            client.DefaultRequestHeaders.UserAgent.ParseAdd(PourUserAgent);
            return client;
        }

        public static long ParseBeatmapSetId(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return 0;
            try
            {
                var obj = OsuJson.ParseObject(json);
                foreach (var k in new[] { "beatmapset_id", "BeatmapSetID", "beatmapSetId", "beatmapsetId" })
                {
                    if (obj.TryGetValue(k, out var val) && TryPositiveLong(val, out long id)) return id;
                }
                if (obj.TryGetValue("beatmapset", out var bsObj) && bsObj is IDictionary bsDict)
                {
                    foreach (var k in new[] { "id", "BeatmapSetID", "beatmapset_id" })
                    {
                        if (bsDict.Contains(k) && TryPositiveLong(bsDict[k], out long id)) return id;
                    }
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            var m = Regex.Match(json, "\"beatmapset_id\"\\s*:\\s*(\\d+)", RegexOptions.IgnoreCase);
            return m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long rid) && rid > 0 ? rid : 0;
        }

        static bool TryPositiveLong(object val, out long id)
        {
            id = 0;
            if (val == null) return false;
            try
            {
                long v = Convert.ToInt64(val, CultureInfo.InvariantCulture);
                if (v > 0) { id = v; return true; }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return false;
        }

        public static async Task<long> LookupBeatmapSetIdAsync(string md5, CancellationToken ct, HttpMessageHandler handler = null)
        {
            string clean = (md5 ?? "").Trim().ToLowerInvariant();
            if (clean.Length != 32 || !clean.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                return 0;

            using (var http = CreateHttpClient(handler, 20))
            {
                foreach (var endpoint in new[] { CatboyMd5Prefix + clean, OsuDirectMd5Prefix + clean })
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        using (var resp = await http.GetAsync(endpoint, ct).ConfigureAwait(false))
                        {
                            if (!resp.IsSuccessStatusCode) continue;
                            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            long setId = ParseBeatmapSetId(body);
                            if (setId > 0) return setId;
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception hid) { Log.Hidden(hid); }
                }
            }
            return 0;
        }

        public static async Task<string> FetchBeatmapByMd5Async(
            string md5,
            string cacheSongsDir,
            Action<string, double> progress,
            CancellationToken ct,
            HttpMessageHandler handler = null)
        {
            long setId = await LookupBeatmapSetIdAsync(md5, ct, handler).ConfigureAwait(false);
            if (setId <= 0) return null;

            string mapDir = Path.Combine(cacheSongsDir, setId.ToString(CultureInfo.InvariantCulture));
            if (Directory.Exists(mapDir))
            {
                try
                {
                    if (HasMap(mapDir, md5)) return mapDir;
                    // another version of the same set, which an older replay may still need: this one goes beside it
                    if (Directory.EnumerateFiles(mapDir, "*.osu", SearchOption.AllDirectories).Any()) mapDir += "-" + md5.Trim().ToLowerInvariant().Substring(0, 8);
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }

            Directory.CreateDirectory(cacheSongsDir);
            string tempZip = Path.Combine(cacheSongsDir, "_dl_" + setId + "_" + Guid.NewGuid().ToString("N") + ".zip");
            string tempExtract = Path.Combine(cacheSongsDir, "_unpack_" + setId + "_" + Guid.NewGuid().ToString("N"));
            try
            {
                progress?.Invoke("Downloading beatmap…", -1);
                bool downloaded = false;
                using (var http = CreateHttpClient(handler, 120))
                {
                    foreach (var url in new[] { CatboyOszPrefix + setId, NerinyanOszPrefix + setId })
                    {
                        ct.ThrowIfCancellationRequested();
                        if (await OsuGet.DownloadToFileAsync(http, url, tempZip, (got, total) =>
                        {
                            if (total > 0) progress?.Invoke("Downloading beatmap · " + (int)(got * 100 / total) + "%", Math.Max(0, Math.Min(1, (double)got / total)));
                        }, ct).ConfigureAwait(false)) { downloaded = true; break; }
                    }
                }

                if (!downloaded) return null;
                ct.ThrowIfCancellationRequested();

                progress?.Invoke("Unpacking beatmap…", -1);
                await Task.Run(() => ExtractOszZip(tempZip, tempExtract, mapDir), ct).ConfigureAwait(false);
                return Directory.Exists(mapDir) && Directory.EnumerateFiles(mapDir, "*.osu", SearchOption.AllDirectories).Any()
                    ? mapDir
                    : null;
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch (Exception hid) { Log.Hidden(hid); }
                try { if (Directory.Exists(tempExtract)) Directory.Delete(tempExtract, true); } catch (Exception hid) { Log.Hidden(hid); }
            }
        }

        internal static void ExtractOszZip(string zipPath, string stageDir, string destDir)
        {
            if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true);
            Directory.CreateDirectory(stageDir);

            if (!ZipCheck.Looks(zipPath, OsuKind.Map)) { Log.Write("the map that came isn't a map file"); return; }
            try { ZipCheck.Unpack(zipPath, stageDir); }
            catch (InvalidDataException ex) { Log.Write("couldn't unpack the map: " + ex.Message); return; }

            if (!Directory.EnumerateFiles(stageDir, "*.osu", SearchOption.AllDirectories).Any())
                return;

            if (Directory.Exists(destDir)) try { Directory.Delete(destDir, true); } catch (Exception hid) { Log.Hidden(hid); }
            Directory.CreateDirectory(Path.GetDirectoryName(destDir));
            try
            {
                Directory.Move(stageDir, destDir);
            }
            catch
            {
                Directory.CreateDirectory(destDir);
                foreach (var d in Directory.EnumerateDirectories(stageDir, "*", SearchOption.AllDirectories))
                {
                    string rel = d.Substring(stageDir.Length).TrimStart('\\', '/');
                    Directory.CreateDirectory(Path.Combine(destDir, rel));
                }
                foreach (var f in Directory.EnumerateFiles(stageDir, "*", SearchOption.AllDirectories))
                {
                    string rel = f.Substring(stageDir.Length).TrimStart('\\', '/');
                    string dst = Path.Combine(destDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(f, dst, true);
                }
            }
        }

        public static void RefreshDanserDb(string danserDir)
        {
            if (string.IsNullOrWhiteSpace(danserDir) || !Directory.Exists(danserDir)) return;
            foreach (var name in new[] { "danser.db", "danser.db-wal", "danser.db-shm" })
            {
                string p = Path.Combine(danserDir, name);
                if (File.Exists(p)) try { File.Delete(p); } catch (Exception hid) { Log.Hidden(hid); }
            }
        }

        // is the map with this hash in the folder? mapName given: only song folders named after it are read (a Songs folder can hold tens of thousands of files)
        public static bool HasMap(string songs, string md5, string mapName = null)
        {
            string want = (md5 ?? "").Trim(), key = mapName == null ? null : OsuArt.Plain(OsuArt.SongName(mapName));
            if (want.Length != 32 || key != null && key.Length < 4 || string.IsNullOrWhiteSpace(songs) || !Directory.Exists(songs)) return false;
            try
            {
                var files = key == null ? Directory.EnumerateFiles(songs, "*.osu", SearchOption.AllDirectories)
                    : Directory.EnumerateDirectories(songs).Where(d => OsuArt.Plain(Path.GetFileName(d)).Contains(key)).SelectMany(d => Directory.EnumerateFiles(d, "*.osu"));
                foreach (var f in files)
                    try
                    {
                        using (var m = System.Security.Cryptography.MD5.Create())
                            if (BitConverter.ToString(m.ComputeHash(File.ReadAllBytes(f))).Replace("-", "").Equals(want, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch (Exception hid) { Log.Hidden(hid); }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return false;
        }

        // The map is looked for by its hash first, so danser is only started where it is: a map he has in lazer alone isn't in
        // the osu! Songs folder, and starting danser there only to hear "Beatmap not found" cost a run and a crash report each time.
        public static async Task<string> RenderWithBeatmapFallbackAsync(
            OsuReplay replay,
            OsuRenderOptions opt,
            string danserDir,
            string cachedSongsDir,
            Action<string, double> progress,
            CancellationToken ct,
            Func<OsuRenderOptions, Task<string>> renderAttempt,
            HttpMessageHandler mirrorHandler = null)
        {
            bool hasLocal = !string.IsNullOrWhiteSpace(opt.SongsDir) && Directory.Exists(opt.SongsDir);
            string md5 = replay?.BeatmapMd5;
            bool here = hasLocal && HasMap(opt.SongsDir, md5, OsuKept.MapName(Path.GetFileName(replay?.FilePath ?? ""), replay?.PlayerName));
            if (here)
            {
                try
                {
                    return await renderAttempt(opt).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (LooksLikeBeatmapNotFound(ex.Message))
                {
                    // Fall through to public beatmap mirror lookup
                }
            }

            ct.ThrowIfCancellationRequested();
            bool ready = HasMap(cachedSongsDir, md5);   // downloaded for an earlier video
            if (!ready)
            {
                progress?.Invoke("Downloading beatmap…", -1);
                ready = !string.IsNullOrEmpty(await FetchBeatmapByMd5Async(md5, cachedSongsDir, progress, ct, mirrorHandler).ConfigureAwait(false));
            }
            // nowhere online either: it can still be in his Songs folder under a name that doesn't say so. danser reads them all
            if (!ready && (!hasLocal || here)) throw new InvalidOperationException(MissingBeatmapMessage);
            if (ready)
            {
                opt.SongsDir = cachedSongsDir;
                RefreshDanserDb(danserDir);
            }
            progress?.Invoke("Rendering…", -1);

            try
            {
                return await renderAttempt(opt).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (LooksLikeBeatmapNotFound(ex.Message))
            {
                throw new InvalidOperationException(MissingBeatmapMessage, ex);
            }
        }

        public static async Task<T> RunWithNvencFallbackAsync<T>(
            bool tryNvenc,
            CancellationToken ct,
            Func<bool, Task<T>> runAttempt,
            Action onFallback = null) where T : class
        {
            if (tryNvenc)
            {
                try
                {
                    T res = await runAttempt(true).ConfigureAwait(false);
                    if (res != null) return res;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (!LooksLikeBeatmapNotFound(ex.Message)) { Log.Crash(ex); }

                ct.ThrowIfCancellationRequested();
                nvencSupported = false;
                onFallback?.Invoke();
            }

            return await runAttempt(false).ConfigureAwait(false);
        }

        // its settings are a file of this Refill's own: a preview in the window and a video from the watcher don't write into one
        static async Task<string> RunDanserOnceAsync(string danserExe, string danserDir, OsuRenderOptions opt, bool useNvenc, Action<string, double> progress, CancellationToken ct)
        {
            string profile = "refill-" + Process.GetCurrentProcess().Id;
            try { return await RunDanserWithAsync(profile, danserExe, danserDir, opt, useNvenc, progress, ct).ConfigureAwait(false); }
            finally { try { File.Delete(Path.Combine(danserDir, "settings", profile + ".json")); } catch (Exception hid) { Log.Hidden(hid); } }
        }

        static async Task<string> RunDanserWithAsync(string profileName, string danserExe, string danserDir, OsuRenderOptions opt, bool useNvenc, Action<string, double> progress, CancellationToken ct)
        {
            string settingsDir = Path.Combine(danserDir, "settings");
            Directory.CreateDirectory(settingsDir);
            string defaultJsonPath = Path.Combine(settingsDir, "default.json");
            string baseJson = File.Exists(defaultJsonPath) ? File.ReadAllText(defaultJsonPath, Encoding.UTF8) : null;

            string profilePath = Path.Combine(settingsDir, profileName + ".json");
            File.WriteAllText(profilePath, DanserConfig.BuildSettingsJson(opt, useNvenc, baseJson), Encoding.UTF8);

            var psi = DanserConfig.BuildProcessStartInfo(danserExe, danserDir, OsuHost.FfmpegDir, opt.ReplayPath, profileName, opt.OutputName, opt.Skin, opt.Still);
            var fullLog = new StringBuilder();
            string encLabel = useNvenc ? "NVENC" : "CPU";
            DateTime startedUtc = DateTime.UtcNow.AddSeconds(-2);
            progress("Rendering (" + encLabel + ")…", 0);

            int code = await Task.Run(() =>
            {
                using (var p = new Process { StartInfo = psi })
                {
                    p.OutputDataReceived += (o, e) => { if (e.Data != null) HandleLine("[out] " + e.Data, e.Data, encLabel, fullLog, progress); };
                    p.ErrorDataReceived += (o, e) => { if (e.Data != null) HandleLine("[err] " + e.Data, e.Data, encLabel, fullLog, progress); };
                    p.Start();
                    lock (procLock) { activeProc = p; }
                    try
                    {
                        p.BeginOutputReadLine();
                        p.BeginErrorReadLine();
                        while (!p.WaitForExit(150))
                        {
                            if (ct.IsCancellationRequested || cancelRequested)
                            {
                                OsuHost.KillTree(p);
                                break;
                            }
                        }
                        try { p.WaitForExit(1500); } catch (Exception hid) { Log.Hidden(hid); }
                        return p.HasExited ? p.ExitCode : -1;
                    }
                    finally
                    {
                        lock (procLock) { if (activeProc == p) activeProc = null; }
                    }
                }
            }).ConfigureAwait(false);

            string captured;
            lock (fullLog) captured = fullLog.ToString();
            WriteDanserLastLog(psi, opt, encLabel, code, captured);
            CheckSkinFallbackLog(captured, opt);

            if (ct.IsCancellationRequested || cancelRequested) throw new OperationCanceledException();

            string videosDir = Path.Combine(danserDir, "videos");
            string still = Path.Combine(danserDir, "screenshots", opt.OutputName + ".png");
            string outFile = code != 0 ? null : opt.Still > 0 ? (File.Exists(still) ? still : null) : FindRenderedMp4(opt.OutputDir, videosDir, opt.OutputName, startedUtc);
            if (outFile == null)
            {
                string reason = ExtractErrorReason(captured, code);
                var ex = new Exception(reason);
                // a map that isn't there is said once, by whoever asked for the video, and only when it is nowhere to be found
                if (!LooksLikeBeatmapNotFound(reason)) Log.Crash(new Exception("danser-go (" + encLabel + ") failed with code " + code + ": " + reason + "\r\nLog: " + DanserLastLogPath));
                throw ex;
            }
            return outFile;
        }

        public static string FindRenderedMp4(string configuredOutputDir, string danserVideosDir, string outputBaseName, DateTime startedUtc)
        {
            string safeBase = DanserConfig.SanitizeOutName(outputBaseName);
            string exact = safeBase + ".mp4";

            // only what this run wrote: an older video in the folder is not the one asked for
            string SearchDir(string dir)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
                try
                {
                    var files = FileOps.Tree(dir).Where(f => f.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                        .Select(f => new FileInfo(f))
                        .Where(fi => fi.Length > 0 && fi.LastWriteTimeUtc >= startedUtc)
                        .OrderByDescending(fi => fi.Name.Equals(exact, StringComparison.OrdinalIgnoreCase))
                        .ThenByDescending(fi => fi.Name.StartsWith(safeBase, StringComparison.OrdinalIgnoreCase))
                        .ThenByDescending(fi => fi.LastWriteTimeUtc)
                        .ToList();
                    return files.FirstOrDefault()?.FullName;
                }
                catch { return null; }
            }

            return SearchDir(configuredOutputDir) ?? SearchDir(danserVideosDir);
        }

        static void WriteDanserLastLog(ProcessStartInfo psi, OsuRenderOptions opt, string encLabel, int exitCode, string output)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DanserLastLogPath));
                var sb = new StringBuilder();
                sb.AppendLine("Timestamp: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("Encoder: " + encLabel);
                sb.AppendLine("WorkingDirectory: " + psi.WorkingDirectory);
                sb.AppendLine("Executable: " + psi.FileName);
                sb.AppendLine("Arguments: " + psi.Arguments);
                sb.AppendLine("OsuSongsDir: " + (opt?.SongsDir ?? ""));
                sb.AppendLine("OsuSkinsDir: " + (opt?.SkinsDir ?? ""));
                sb.AppendLine("CurrentSkin: " + (opt?.Skin ?? ""));
                sb.AppendLine("ConfiguredOutputDir: " + (opt?.OutputDir ?? ""));
                sb.AppendLine("ExitCode: " + exitCode);
                sb.AppendLine("---- OUTPUT ----");
                sb.AppendLine(output);
                File.WriteAllText(DanserLastLogPath, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        public static string FindSkinFallbackLine(string capturedOutput, string requestedSkin)
        {
            if (string.IsNullOrWhiteSpace(capturedOutput) || string.IsNullOrWhiteSpace(requestedSkin)
                || requestedSkin.Equals("Default", StringComparison.OrdinalIgnoreCase))
                return null;

            foreach (var raw in capturedOutput.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("[out] ") || line.StartsWith("[err] ")) line = line.Substring(6).Trim();
                if (line.Length == 0 || line.IndexOf("skin", StringComparison.OrdinalIgnoreCase) < 0) continue;

                string low = line.ToLowerInvariant();
                if (low.Contains("falling back")
                    || low.Contains("fallback")
                    || low.Contains("not found")
                    || low.Contains("doesn't exist")
                    || low.Contains("does not exist")
                    || low.Contains("failed to load")
                    || low.Contains("couldn't load")
                    || low.Contains("could not load")
                    || low.Contains("\"default\"")
                    || low.Contains("'default'")
                    || low.Contains("default skin"))
                    return line;
            }
            return null;
        }

        public static bool CheckSkinFallbackLog(string capturedOutput, OsuRenderOptions opt, Action<string> logSink = null)
        {
            string line = FindSkinFallbackLine(capturedOutput, opt?.Skin);
            if (string.IsNullOrEmpty(line)) return false;

            string msg = "danser-go skin fallback detected: Skin=\"" + (opt?.Skin ?? "")
                + "\", OsuSkinsDir=\"" + (opt?.SkinsDir ?? "") + "\", Detail=\"" + line + "\". See " + DanserLastLogPath;
            if (logSink != null) logSink(msg);
            else Log.Crash(new Exception(msg));
            return true;
        }

        static readonly Regex PctRx = new Regex(@"Progress:\s*(\d{1,3})%", RegexOptions.IgnoreCase);
        static void HandleLine(string logLine, string rawLine, string encLabel, StringBuilder fullLog, Action<string, double> progress)
        {
            lock (fullLog)
            {
                if (fullLog.Length > 512 * 1024) fullLog.Remove(0, fullLog.Length - 256 * 1024);
                fullLog.AppendLine(logLine);
            }
            var m = PctRx.Match(rawLine);
            if (m.Success && int.TryParse(m.Groups[1].Value, out int pct))
            {
                double v = Math.Max(0, Math.Min(100, pct)) / 100.0;
                progress("Rendering (" + encLabel + ") · " + pct + "%", v);
            }
        }

        public static string ExtractErrorReason(string text, int exitCode)
        {
            var lines = (text ?? "")
                .Split('\n')
                .Select(r =>
                {
                    string s = r.Trim();
                    if (s.StartsWith("[out] ") || s.StartsWith("[err] ")) s = s.Substring(6).Trim();
                    return s;
                })
                .Where(s => s.Length > 0)
                .ToList();

            string[] keys = { "panic:", "fatal", "error", "fail", "not found", "doesn't exist", "does not exist", "no such file", "unable to", "could not", "cannot ", "missing", "invalid", "nvenc", "cuda", "exit status", "access is denied" };
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                string s = lines[i];
                if (PctRx.IsMatch(s)) continue;
                foreach (var k in keys)
                {
                    if (s.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)
                        return s.Length > 140 ? s.Substring(0, 140) + "…" : s;
                }
            }

            for (int i = lines.Count - 1; i >= 0; i--)
            {
                string s = lines[i];
                if (!PctRx.IsMatch(s))
                    return s.Length > 140 ? s.Substring(0, 140) + "…" : s;
            }

            return exitCode == 0
                ? "danser-go finished without creating an MP4 (see danser-last.log)"
                : "danser-go exited with code " + exitCode + " (see danser-last.log)";
        }

        static void CleanupTemp()
        {
            string dir;
            lock (procLock) { dir = activeTempDir; activeTempDir = null; }
            if (!string.IsNullOrEmpty(dir))
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception hid) { Log.Hidden(hid); }
            OsuPaths.CleanupCleanTempSkin(Path.Combine(CachedSkinsDir, OsuPaths.CleanTempSkinName));
        }
    }
}
