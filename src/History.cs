using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Refill
{
    enum MoveState { Planned, Done, Failed, Undoing, Undone }

    class MoveRecord
    {
        public string Id, Batch;
        public DateTime When;           // UTC
        public Kind Kind;
        public string Custom;          // Kind.Custom: the name of his type ("osu!")
        public string From, To;         // To = where the file landed (final name)
        public long Size;
        public string Reason, Site;
        public MoveState State;
        public string RestoredTo, Error;
        public DateTime UndoneAt;
        public DateTime Written, Born; // the file's own times where it landed, so another file with its name isn't taken for it (default = not known)
        public DateTime PutBack;       // Undo: the creation time of the file it put back, which edits don't change (default = not known)
        public string Inside = "";     // a copied or new folder: what was in it when it landed ("" = not known, so Undo leaves it)
        public string Op = "";         // "" = a move or rename; "copy", "bin", "new" = the other file actions (FileOps)

        public bool Removed;           // taken off the lists because its file is gone; the record itself stays
        public int Hidden;             // he took it off a list: 1 = Home's Recent moves only, 2 = History too; the file is never touched
        public bool MovedOn;           // Refill moved the file again later: a newer record says where it is (worked out by the lists)
        // where the file should be now, or null (a move that failed or is under way)
        public string Now => State == MoveState.Done ? To : State == MoveState.Undone ? RestoredTo ?? From : null;

        public string Name => Path.GetFileName(To);
    }

    // The move journal: history.log in the data folder, one event per line, tab separated, append only.
    // Every move is written as "planned" before the file is touched and as "done" after, so a crash in between
    // is found and settled on the next start (Recover). Window and watcher both write it, under one named mutex.
    //   P id batch ticks kind from to size reason site     planned move
    //   D id ticks written born                            move done, with the landed file's own times (older lines have none)
    //   F id ticks error                                   move failed (file left where it was)
    //   R id ticks restorePath                             undo planned
    //   U id ticks restorePath                             undo done
    //   X id ticks error                                   undo failed
    //   M ticks oldDir newDir                              a type folder moved: paths under oldDir now start with newDir
    //   G ticks                                            first line of a trimmed file (Trim)
    //   O id batch ticks op from to size                   planned copy, recycle or new file (then D F R U X as above).
    //                                                      Kept out of All, so History, Stats and older versions only see moves.
    class History
    {
        readonly string file;
        readonly Dictionary<string, MoveRecord> byId = new Dictionary<string, MoveRecord>();
        readonly List<MoveRecord> order = new List<MoveRecord>();
        long readTo;
        byte[] head = new byte[0];   // how the file began when it was read: another process may have replaced it (Trim)

        // the newest moves kept in history.log; older ones go to history-old.log, so the file stops growing
        public int KeepMoves = 5000;
        static readonly Mutex mutex = new Mutex(false, "Local\\Refill.History.v1");

        public History(string path = null)
        {
            file = path ?? Paths.HistoryFile;
            Refresh();
        }

        readonly object gate = new object();   // the window reads while a background undo writes
        public IReadOnlyList<MoveRecord> All { get { Refresh(); lock (gate) return order.Where(m => m.Op.Length == 0).ToList(); } }
        public IReadOnlyList<MoveRecord> Everything { get { Refresh(); lock (gate) return order.ToList(); } }   // moves and the other file actions
        public MoveRecord Get(string id) { Refresh(); lock (gate) return byId.TryGetValue(id ?? "", out var m) ? m : null; }

        public static string NewId() => Guid.NewGuid().ToString("N").Substring(0, 12);

        static string Clean(string s) => (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        // ---------------------------------------------------------------- writing
        // false: another Refill had it for too long, and nothing was done
        public int WaitForTest = 10000;
        bool Locked(Action f, bool must = false)
        {
            bool got = false;
            try
            {
                try { got = mutex.WaitOne(must ? 30000 : WaitForTest); } catch (AbandonedMutexException) { got = true; }
                // nothing is moved without its line: with another Refill process rewriting the file, a line added now could be lost
                if (must && !got) throw new IOException("Refill's history is busy. Try again in a moment.");
                if (!got) return false;
                f();
                return true;
            }
            finally { if (got) mutex.ReleaseMutex(); }
        }

        void Append(params string[] parts) => Append(new List<string[]> { parts });
        void Append(List<string[]> lines)
        {
            string line = string.Concat(lines.Select(parts => string.Join("\t", parts.Select(Clean)) + "\r\n"));
            bool wrote = Locked(() =>
            {
                lock (owed) { line = owed + line; owed.Clear(); }
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                using (var fs = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                {
                    // a power cut can leave half a line at the end: this one starts on its own
                    bool half = false;
                    if (fs.Length > 0) { fs.Seek(-1, SeekOrigin.End); half = fs.ReadByte() != '\n'; }
                    fs.Seek(0, SeekOrigin.End);
                    var b = Encoding.UTF8.GetBytes(half ? "\r\n" + line : line);
                    fs.Write(b, 0, b.Length);
                    fs.Flush(true);   // on disk before the file is touched
                }
            }, lines.Any(parts => parts[0] == "P" || parts[0] == "O" || parts[0] == "R"));
            // another Refill is rewriting the file: a line put in now could be lost with the old copy, so it goes in with the next one
            // (closed before that, the move is settled at the next start like after a crash)
            if (!wrote) { lock (owed) owed.Append(line); Log.Write("the history was busy: a line waits for the next one"); }
            Refresh();
        }
        readonly StringBuilder owed = new StringBuilder();

        static string T(DateTime d) => d.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);

        static string[] PlanLine(MoveRecord m) => new[] { "P", m.Id, m.Batch, T(m.When), m.Kind == Kind.Custom ? "Custom:" + (m.Custom ?? "").Replace("|", "") : Kinds.Short(m.Kind), m.From, m.To, m.Size.ToString(CultureInfo.InvariantCulture), m.Reason, m.Site };

        public MoveRecord Plan(string batch, Kind kind, string from, string to, long size, string reason, string site, string custom = null)
        {
            var m = new MoveRecord { Id = NewId(), Batch = batch ?? "", When = DateTime.UtcNow, Kind = kind, Custom = kind == Kind.Custom ? custom : null, From = from, To = to, Size = size, Reason = reason, Site = site };
            Append(PlanLine(m));
            return Get(m.Id);
        }
        static string[] OpLine(MoveRecord m) => new[] { "O", m.Id, m.Batch, T(m.When), m.Op, m.From, m.To, m.Size.ToString(CultureInfo.InvariantCulture) };

        // a copy, a trip to the Recycle Bin or a file Refill just wrote: journalled like a move, so it can be undone
        public MoveRecord PlanOp(string batch, string op, string from, string to, long size)
        {
            var m = new MoveRecord { Id = NewId(), Batch = batch ?? "", When = DateTime.UtcNow, Op = op, From = from, To = to, Size = size };
            Append(OpLine(m));
            return Get(m.Id);
        }
        public void Done(string id, bool lookInside = true)   // false: settled after a crash, so what is in a folder now proves nothing
        {
            var m = Get(id);
            string written = "", born = "", inside = "";
            if (m != null && m.Op != "bin" && !string.IsNullOrEmpty(m.To))
                try
                {
                    if (File.Exists(m.To)) { written = T(File.GetLastWriteTimeUtc(m.To)); born = T(File.GetCreationTimeUtc(m.To)); }
                    else if (Directory.Exists(m.To))
                    {
                        born = T(Directory.GetCreationTimeUtc(m.To));
                        if (lookInside && (m.Op == "copy" || m.Op == "new")) inside = FileOps.Inside(m.To);
                    }
                }
                catch (Exception hid) { Log.Hidden(hid); }
            Append("D", id, T(DateTime.UtcNow), written, born, inside);
            if (m != null && m.Op.Length == 0) { Stars.Moved(m.From, m.To); Groups.Moved(m.From, m.To); }   // a star goes with its file, and so does a question about it
        }
        public void Failed(string id, string error) => Append("F", id, T(DateTime.UtcNow), error);
        public void PlanUndo(string id, string restore) => Append("R", id, T(DateTime.UtcNow), restore);
        public void Undone(string id, string restore)
        {
            var m = Get(id);
            if (m != null && m.Op.Length == 0) { Stars.Moved(m.To, restore); Groups.Moved(m.To, restore); }
            string born = "";
            try { if (File.Exists(restore)) born = T(File.GetCreationTimeUtc(restore)); }
            catch (Exception hid) { Log.Hidden(hid); }
            Append("U", id, T(DateTime.UtcNow), restore, born);
        }
        public void UndoFailed(string id, string error) => Append("X", id, T(DateTime.UtcNow), error);
        // a whole type folder moved (0.8.0: Logos & Icons and PFPs went inside Images): paths under it now live under the new place
        // an older record of a file that Refill moved or renamed again since: its place is empty, but the file isn't gone
        public static void MarkMovedOn(IReadOnlyList<MoveRecord> all)
        {
            var last = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < all.Count; i++) if (all[i].State == MoveState.Done && !string.IsNullOrEmpty(all[i].From)) last[all[i].From] = i;
            for (int i = 0; i < all.Count; i++) all[i].MovedOn = all[i].Now != null && last.TryGetValue(all[i].Now, out int by) && by > i;
        }

        // off the lists, or back on them. A line of its own ("H id ticks 1|0"), which older versions skip
        public void Remove(IEnumerable<string> ids, bool off)
        {
            var lines = ids.Select(id => new[] { "H", id, T(DateTime.UtcNow), off ? "1" : "0" }).ToList();
            if (lines.Count > 0) Append(lines);
        }
        // what he took off by hand. "HH id ticks 0|1|2", which older versions skip
        public void Hide(IEnumerable<string> ids, int where)
        {
            var lines = ids.Select(id => new[] { "HH", id, T(DateTime.UtcNow), where.ToString(CultureInfo.InvariantCulture) }).ToList();
            if (lines.Count > 0) Append(lines);
        }
        public void Rebase(string oldDir, string newDir)
        {
            Append("M", T(DateTime.UtcNow), Paths.Full(oldDir), Paths.Full(newDir));
            Stars.Moved(Paths.Full(oldDir), Paths.Full(newDir)); Groups.Moved(Paths.Full(oldDir), Paths.Full(newDir));
        }

        // ---------------------------------------------------------------- keeping it small
        // Past KeepMoves (and a fifth more, so it isn't rewritten all the time) the older moves move to history-old.log.
        // Kept whatever their age: a move or undo still under way, and an undone file that's still where it was put back
        // (without its line Refill would sort it again). Returns how many moves left.
        public int Trim()
        {
            try
            {
                if (Everything.Count <= KeepMoves + KeepMoves / 5) return 0;
                return DataFile.Locked("Local\\Refill.History.v1", 10000, () =>
                {
                    var all = Everything;   // again, with no one adding to it
                    bool Stays(MoveRecord m) => m.State == MoveState.Planned || m.State == MoveState.Undoing
                        || (m.State == MoveState.Undone && m.Op.Length == 0 && Paths.Exists(m.RestoredTo ?? m.From));
                    int room = KeepMoves;
                    var keep = new HashSet<string>(all.Reverse().Where(m => Stays(m) || room-- > 0).Select(m => m.Id));
                    if (keep.Count == all.Count) return 0;
                    var old = new StringBuilder();
                    var text = new StringBuilder("G\t" + T(DateTime.UtcNow) + "\r\n");
                    foreach (var m in all) Write(keep.Contains(m.Id) ? text : old, m);
                    File.AppendAllText(Path.Combine(Path.GetDirectoryName(file), "history-old.log"), old.ToString(), new UTF8Encoding(false));
                    DataFile.Write(file, text.ToString());
                    Refresh();
                    return all.Count - keep.Count;
                });
            }
            catch (Exception ex) { Log.Crash(ex); return 0; }
        }

        // one record as the lines that rebuild it
        static void Write(StringBuilder sb, MoveRecord m)
        {
            void Line(params string[] parts) => sb.Append(string.Join("\t", parts.Select(Clean))).Append("\r\n");
            string Own(DateTime d) => d == default(DateTime) ? "" : T(d);
            void Landed() => Line("D", m.Id, T(m.When), Own(m.Written), Own(m.Born), m.Inside);
            Line(m.Op.Length == 0 ? PlanLine(m) : OpLine(m));
            switch (m.State)
            {
                case MoveState.Done: Landed(); if (!string.IsNullOrEmpty(m.Error)) Line("X", m.Id, T(m.When), m.Error); break;
                case MoveState.Failed: Line("F", m.Id, T(m.When), m.Error); break;
                case MoveState.Undoing: Landed(); Line("R", m.Id, T(m.When), m.RestoredTo); break;
                case MoveState.Undone: Landed(); Line("U", m.Id, T(m.UndoneAt), m.RestoredTo, Own(m.PutBack)); break;
            }
            if (m.Removed) Line("H", m.Id, T(m.When), "1");
            if (m.Hidden != 0) Line("HH", m.Id, T(m.When), m.Hidden.ToString(CultureInfo.InvariantCulture));
        }

        // ---------------------------------------------------------------- reading (only the part added since last time)
        long seenLength = -1; DateTime seenAt;
        public void Refresh()
        {
            try
            {
                var now = new FileInfo(file);
                if (!now.Exists) return;
                // asked every two seconds: as it was at the last look, nobody is kept waiting for it
                if (now.Length == seenLength && now.LastWriteTimeUtc == seenAt) return;
                Locked(() =>
                {
                    var stamp = new FileInfo(file); long length = stamp.Length; var at = stamp.LastWriteTimeUtc;
                    using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        var start = new byte[(int)Math.Min(48, fs.Length)];
                        for (int n, i = 0; i < start.Length && (n = fs.Read(start, i, start.Length - i)) > 0; i += n) { }
                        if (fs.Length < readTo || !start.Take(head.Length).SequenceEqual(head)) lock (gate) { byId.Clear(); order.Clear(); readTo = 0; }   // file replaced
                        head = start;
                        if (fs.Length == readTo) { seenLength = length; seenAt = at; return; }
                        fs.Position = readTo;
                        var buf = new byte[fs.Length - readTo];
                        int got = 0;
                        while (got < buf.Length) { int n = fs.Read(buf, got, buf.Length - got); if (n <= 0) break; got += n; }
                        // only whole lines; a half-written last line is read next time
                        int last = Array.LastIndexOf(buf, (byte)'\n', got - 1);
                        if (last < 0) return;
                        string text = Encoding.UTF8.GetString(buf, 0, last + 1);
                        readTo += last + 1;
                        lock (gate) foreach (var line in text.Split('\n')) Apply(line.TrimEnd('\r'));
                        if (readTo == length) { seenLength = length; seenAt = at; }
                    }
                });
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // goes up whenever a line is read, so the window knows when to redraw
        public int Version { get; private set; }

        void Apply(string line)
        {
            if (line.Length < 3) return;
            Version++;
            var p = line.Split('\t');
            try
            {
                DateTime at(int i) => new DateTime(long.Parse(p[i], CultureInfo.InvariantCulture), DateTimeKind.Utc);
                if (p[0] == "P" && p.Length >= 10)
                {
                    string custom = null;
                    if (!Kinds.TryParse(p[4], out Kind k) && p[4].StartsWith("Custom:")) { k = Kind.Custom; custom = p[4].Substring(7); }
                    var m = new MoveRecord
                    {
                        Id = p[1], Batch = p[2], When = at(3), Kind = k, Custom = custom, From = p[5], To = p[6],
                        Size = long.Parse(p[7], CultureInfo.InvariantCulture), Reason = p[8], Site = p[9], State = MoveState.Planned,
                    };
                    if (!byId.ContainsKey(m.Id)) { byId[m.Id] = m; order.Add(m); }
                    return;
                }
                if (p[0] == "O" && p.Length >= 8)
                {
                    var o = new MoveRecord { Id = p[1], Batch = p[2], When = at(3), Op = p[4], Kind = Kind.Other, From = p[5], To = p[6], Size = long.Parse(p[7], CultureInfo.InvariantCulture), Reason = "", Site = "", State = MoveState.Planned };
                    if (!byId.ContainsKey(o.Id)) { byId[o.Id] = o; order.Add(o); }
                    return;
                }
                if (p[0] == "M" && p.Length >= 4)
                {
                    string Re(string path) => Paths.Under(path, p[2]) ? p[3] + Paths.Full(path).Substring(p[2].Length) : path;
                    foreach (var x in order) { x.To = Re(x.To); if (x.RestoredTo != null) x.RestoredTo = Re(x.RestoredTo); }
                    return;
                }
                if (p.Length < 3 || !byId.TryGetValue(p[1], out var r)) return;
                switch (p[0])
                {
                    case "D":
                        r.State = MoveState.Done;
                        if (p.Length > 4) { if (p[3].Length > 0) r.Written = at(3); if (p[4].Length > 0) r.Born = at(4); }
                        if (p.Length > 5) r.Inside = p[5];
                        break;
                    case "F": r.State = MoveState.Failed; r.Error = p.Length > 3 ? p[3] : ""; break;
                    case "R": r.State = MoveState.Undoing; r.RestoredTo = p.Length > 3 ? p[3] : r.From; break;
                    case "U": r.State = MoveState.Undone; r.RestoredTo = p.Length > 3 ? p[3] : r.From; r.UndoneAt = at(2); r.PutBack = p.Length > 4 && p[4].Length > 0 ? at(4) : default(DateTime); break;
                    case "HH": r.Hidden = p.Length > 3 && int.TryParse(p[3], out int off) ? off : 0; break;
                    case "H": r.Removed = p.Length > 3 && p[3] == "1"; break;
                    case "X": r.State = MoveState.Done; r.Error = p.Length > 3 ? p[3] : ""; break;
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // ---------------------------------------------------------------- after a crash
        // A move still "planned" or an undo still "undoing" means Refill stopped halfway. Look at the disk and settle it.
        // Nothing the user owns is deleted: the only file removed is Refill's own half-written copy (*.refill-partial).
        // only for Refill's own copies: they carry the original's read-only mark, which would stop the delete for ever
        static void DeleteCopy(string path)
        {
            var was = File.GetAttributes(path);
            if ((was & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, was & ~FileAttributes.ReadOnly);
            File.Delete(path);
        }

        public int Recover()
        {
            int n = 0;
            foreach (var m in Everything.Where(x => x.State == MoveState.Planned || x.State == MoveState.Undoing).ToList())
            {
                if (m.Op.Length > 0) { if (FileOps.Recover(this, m)) n++; continue; }
                // still being copied by a window or watcher that is running: not a crash, leave it to them
                string writing = m.State == MoveState.Planned ? m.To : m.RestoredTo ?? m.From;
                using (var claim = Claim.Try(writing))
                {
                if (claim == null) continue;
                n++;
                try
                {
                    if (m.State == MoveState.Planned)
                    {
                        string partial = m.To + Mover.PartialSuffix;
                        if (File.Exists(partial)) try { DeleteCopy(partial); } catch (Exception hid) { Log.Hidden(hid); }
                        bool src = Paths.Exists(m.From), dst = Paths.Exists(m.To);
                        // a rename that only changed capitals: both names are the same file, never delete either
                        if (string.Equals(Paths.Full(m.From), Paths.Full(m.To), StringComparison.OrdinalIgnoreCase))
                        {
                            string tmp = m.From + ".refill-rename";
                            if (!src && !dst && Paths.Exists(tmp)) { if (Directory.Exists(tmp)) Directory.Move(tmp, m.From); else File.Move(tmp, m.From); }
                            Failed(m.Id, "stopped during the rename, left in place");
                            continue;
                        }
                        if (dst && !src) Done(m.Id);
                        else if (src && !dst) Failed(m.Id, "stopped before the move");
                        else if (src && dst)
                        {
                            // a copy across drives finished but the original wasn't removed yet: keep the original, drop the copy
                            if (File.Exists(m.To) && Mover.SameContent(m.From, m.To)) { DeleteCopy(m.To); Failed(m.Id, "stopped during the move, left in place"); }
                            else Failed(m.Id, "stopped during the move");
                        }
                        else Failed(m.Id, "file is gone");
                    }
                    else
                    {
                        string back = m.RestoredTo ?? m.From;
                        if (string.Equals(Paths.Full(back), Paths.Full(m.To), StringComparison.OrdinalIgnoreCase))
                        {
                            string tmp = m.To + ".refill-rename";
                            if (!Paths.Exists(m.To) && Paths.Exists(tmp)) { if (Directory.Exists(tmp)) Directory.Move(tmp, m.To); else File.Move(tmp, m.To); }
                            UndoFailed(m.Id, "stopped during undo");
                            continue;
                        }
                        if (File.Exists(back + Mover.PartialSuffix)) try { DeleteCopy(back + Mover.PartialSuffix); } catch (Exception hid) { Log.Hidden(hid); }
                        bool there = Paths.Exists(m.To), home = Paths.Exists(back);
                        if (home && !there) Undone(m.Id, back);
                        else if (home && there && File.Exists(back) && Mover.SameContent(back, m.To)) { DeleteCopy(back); UndoFailed(m.Id, "stopped during undo"); }
                        else UndoFailed(m.Id, "stopped during undo");
                    }
                }
                catch (Exception ex) { Log.Crash(ex); }
                }
            }
            return n;
        }
    }
}
