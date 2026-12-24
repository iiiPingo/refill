using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Refill
{
    // Every replay exported from osu!, kept: a copy of the .osr (it is tiny) in Refill's data folder, so it can be rendered
    // weeks later even after osu! has cleared its own exports. list.tsv remembers each one's video, or why it couldn't be
    // made. Taking one off the list only hides it; nothing of osu!'s is ever touched.
    static class OsuKept
    {
        public static string Dir => Path.Combine(Paths.DataDir, "osu-replays");
        static string Index => Path.Combine(Dir, "list.tsv");

        public sealed class Item
        {
            public string Key = "", File = "", Video = "", Error = "", Link = "";   // Link: where its video was shared, if he did
            public bool Hidden;
            public OsuReplay Replay;
            public string Path => System.IO.Path.Combine(Dir, File);
            public DateTime When => Replay != null && Replay.TimestampUtc > new DateTime(2008, 1, 1) ? Replay.TimestampUtc : System.IO.File.GetLastWriteTimeUtc(Path);
        }

        static T Locked<T>(Func<T> f) => DataFile.Locked("Local\\Refill.OsuReplays.v1", 5000, f);

        static List<Item> Load()
        {
            var list = new List<Item>();
            string text = DataFile.ReadText(Index);
            if (text == null) return list;
            foreach (var line in text.Split('\n'))
            {
                var p = line.TrimEnd('\r').Split('\t');
                if (p.Length < 5 || p[0].Length == 0 || p[1].Length == 0) continue;
                list.Add(new Item { Key = p[0], File = System.IO.Path.GetFileName(p[1]), Video = p[2], Error = p[3], Hidden = p[4] == "1", Link = p.Length > 5 ? p[5] : "" });
            }
            return list;
        }

        static void Save(List<Item> list)
        {
            Directory.CreateDirectory(Dir);
            DataFile.Write(Index, string.Concat(list.Select(i => i.Key + "\t" + i.File + "\t" + i.Video + "\t" + Clean(i.Error) + "\t" + (i.Hidden ? "1" : "0") + "\t" + Clean(i.Link) + "\n")));
        }

        static string Clean(string s) => (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        // one play, however many times and under whatever name it was exported
        static string KeyOf(OsuReplay r) =>
            string.Join("|", r.BeatmapMd5, r.ReplayMd5, r.TotalScore.ToString(CultureInfo.InvariantCulture), r.Mods.ToString(CultureInfo.InvariantCulture), r.TimestampUtc.Ticks.ToString(CultureInfo.InvariantCulture)).Replace('\t', ' ').Replace('\n', ' ');

        static bool Ours(string path) => Paths.Same(System.IO.Path.GetDirectoryName(path) ?? "", Dir);

        static Item Find(List<Item> list, string replayPath)
        {
            if (Ours(replayPath)) return list.FirstOrDefault(i => string.Equals(i.File, System.IO.Path.GetFileName(replayPath), StringComparison.OrdinalIgnoreCase));
            if (!OsuReplay.TryParse(replayPath, out var r, out _)) return null;
            string key = KeyOf(r);
            return list.FirstOrDefault(i => i.Key == key);
        }

        // keeps a copy of this replay; the path of that copy (null: not a replay that can be rendered).
        // asked: he picked it himself, so one he had taken off the list comes back.
        public static string Add(string replayPath, bool asked = false)
        {
            try
            {
                if (Ours(replayPath)) return Locked(() =>
                {
                    var all = Load();
                    var mine = Find(all, replayPath);
                    if (mine != null && asked && (mine.Hidden || mine.Error.Length > 0)) { mine.Hidden = false; mine.Error = ""; Save(all); }
                    return mine?.Path;
                });
                if (!OsuReplay.TryParse(replayPath, out var r, out _) || !r.IsStandard) return null;
                string key = KeyOf(r);
                return Locked(() =>
                {
                    var list = Load();
                    var it = list.FirstOrDefault(i => i.Key == key);
                    if (it != null)
                    {
                        // copied while osu! was still writing it: the whole file replaces the short one
                        if (!System.IO.File.Exists(it.Path) || new FileInfo(replayPath).Length > new FileInfo(it.Path).Length) System.IO.File.Copy(replayPath, it.Path, true);
                        if (asked && (it.Hidden || it.Error.Length > 0)) { it.Hidden = false; it.Error = ""; Save(list); }
                        return it.Path;
                    }
                    Directory.CreateDirectory(Dir);
                    string name = System.IO.Path.GetFileNameWithoutExtension(replayPath), file = name + ".osr";
                    for (int n = 2; System.IO.File.Exists(System.IO.Path.Combine(Dir, file)); n++) file = name + " (" + n + ").osr";
                    System.IO.File.Copy(replayPath, System.IO.Path.Combine(Dir, file), false);
                    it = new Item { Key = key, File = file };
                    list.Add(it);
                    Save(list);
                    return it.Path;
                });
            }
            catch (Exception ex) { Log.Hidden(ex); return null; }
        }

        // what was exported while Refill wasn't watching
        public static void Scan(IEnumerable<string> folders)
        {
            foreach (var dir in folders.Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d)))
                try { foreach (var f in Directory.GetFiles(dir, "*.osr")) Add(f); }
                catch (Exception ex) { Log.Hidden(ex); }
        }

        // the kept entry for this replay (by the play, so his own file finds its copy); null when it isn't kept
        public static Item Get(string replayPath)
        {
            try { return Find(Load(), replayPath); }
            catch (Exception ex) { Log.Hidden(ex); return null; }
        }

        // newest play first
        public static List<Item> List()
        {
            try
            {
                var list = Load().Where(i => !i.Hidden && System.IO.File.Exists(i.Path)).ToList();
                foreach (var i in list) if (OsuReplay.TryParse(i.Path, out var r, out _)) i.Replay = r;
                return list.Where(i => i.Replay != null).OrderByDescending(i => i.When).ToList();
            }
            catch (Exception ex) { Log.Hidden(ex); return new List<Item>(); }
        }

        static void Change(string replayPath, Action<Item> change)
        {
            try
            {
                Locked(() =>
                {
                    var list = Load();
                    var it = Find(list, replayPath);
                    if (it != null) { change(it); Save(list); }
                    return true;
                });
            }
            catch (Exception ex) { Log.Hidden(ex); }
        }

        public static void Remove(string replayPath) => Change(replayPath, i => i.Hidden = true);
        public static void Rendered(string replayPath, string video) => Change(replayPath, i => { i.Video = video; i.Error = ""; i.Link = ""; });
        public static void Shared(string replayPath, string link) => Change(replayPath, i => i.Link = link ?? "");
        public static void Failed(string replayPath, string error) => Change(replayPath, i => i.Error = error ?? "");

        // changes whenever the list does, so the page knows to look again
        public static long Stamp() { try { return System.IO.File.Exists(Index) ? System.IO.File.GetLastWriteTimeUtc(Index).Ticks : 0; } catch { return 0; } }

        // "Player playing Artist - Title [Diff] (2026-12-24_00-12)" or "Player - Artist - Title [Diff] (2026-12-24) Osu" → the map
        public static string MapName(string file, string player)
        {
            string name = System.IO.Path.GetFileNameWithoutExtension(file) ?? "";
            name = Regex.Replace(name, @"( \(\d\))?\s*\(\d{4}-\d{2}-\d{2}[^)]*\)(\s*Osu)?(\s*\(\d+\))?\s*$", "");
            if (!string.IsNullOrEmpty(player))
                foreach (var start in new[] { player + " playing ", player + " - " })
                    if (name.StartsWith(start, StringComparison.OrdinalIgnoreCase)) { name = name.Substring(start.Length); break; }
            return name.Length > 0 ? name : System.IO.Path.GetFileNameWithoutExtension(file);
        }
    }
}
