using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Refill
{
    // status.txt in the data folder, for Minibar's side menu. key=value lines:
    //   exe=C:\...\Refill.exe          the exe Minibar runs with --undo-last / --pause 60 / --resume
    //   sorted_today=12                files sorted today (local day), undone ones not counted
    //   last_file=logo.png             the newest move still in place ("" when none)
    //   last_folder=Logos & Icons      where it went (the type's shown name)
    //   paused_until=                  "" = sorting, "resume" = paused until resumed, "off" = switched off, else a UTC time (ISO 8601)
    // The watcher keeps it current and deletes it when it closes; the command-line switches rewrite it right away.
    static class StatusFile
    {
        public static string FilePath => Path.Combine(Paths.DataDir, "status.txt");

        // the name after the last \ (Path.GetFileName throws on odd characters)
        static string FileName(string path) => path == null ? "" : path.Substring(path.LastIndexOfAny(new[] { '\\', '/' }) + 1);

        static string One(string s) => (s ?? "").Replace('\r', ' ').Replace('\n', ' ');

        // the move --undo-last puts back: the newest one whose file is still where it went
        public static Func<MoveRecord, bool> StillThere = m => Paths.Exists(m.To) && Engine.StillTheSame(m, false);   // tests: made-up paths
        public static MoveRecord LastMove(IEnumerable<MoveRecord> all) =>
            all.Where(m => m.State == MoveState.Done).OrderByDescending(m => m.When).FirstOrDefault(StillThere);

        public static int SortedToday(IEnumerable<MoveRecord> all, DateTime nowUtc)
        {
            var today = nowUtc.ToLocalTime().Date;
            return all.Count(m => m.State == MoveState.Done && m.When.ToLocalTime().Date == today);
        }

        public static string PausedText(Settings st, DateTime nowUtc) =>
            !st.On ? "off"
            : !st.Paused(nowUtc) ? ""
            : st.PausedUntil == DateTime.MaxValue ? "resume"
            : st.PausedUntil.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        public static string Build(Settings st, IReadOnlyList<MoveRecord> all, string exe, DateTime nowUtc)
        {
            var last = LastMove(all);
            var sb = new StringBuilder();
            sb.Append("# Refill status for Minibar. Kept current while Refill runs, deleted when it closes.\r\n");
            sb.Append("exe=").Append(One(exe)).Append("\r\n");
            sb.Append("sorted_today=").Append(SortedToday(all, nowUtc).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append("last_file=").Append(One(FileName(last?.To))).Append("\r\n");
            sb.Append("last_folder=").Append(One(last == null ? "" : st.FolderName(last.Kind, last.Custom))).Append("\r\n");
            sb.Append("paused_until=").Append(PausedText(st, nowUtc)).Append("\r\n");
            return sb.ToString();
        }

        static string lastWritten;

        // writes only when something changed (or the file went missing); never throws
        public static void Write(Settings st, History hist, string exe = null)
        {
            try
            {
                string text = Build(st, hist.All, exe ?? Application.ExecutablePath, DateTime.UtcNow);
                if (text == lastWritten && File.Exists(FilePath)) return;
                Directory.CreateDirectory(Paths.DataDir);
                // a name of its own: --pause and the watcher may write at the same moment
                string tmp = FilePath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                try
                {
                    File.WriteAllText(tmp, text, new UTF8Encoding(false));
                    for (int go = 0; ; go++)
                        try
                        {
                            // one step, so a reader never sees half a file
                            // (File.Replace takes several, and left files behind when two did it at once)
                            if (Environment.OSVersion.Platform != PlatformID.Win32NT) { File.Copy(tmp, FilePath, true); break; }
                            if (Native.MoveFileEx(tmp, FilePath, 1)) break;   // 1: over the one that is there
                            throw new IOException("status.txt: " + new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error()).Message);
                        }
                        catch (Exception ex) when (go < 20 && (ex is IOException || ex is UnauthorizedAccessException)) { System.Threading.Thread.Sleep(5 + go); }
                    lastWritten = text;
                }
                finally { if (File.Exists(tmp)) try { File.Delete(tmp); } catch (Exception hid) { Log.Hidden(hid); } }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        public static void Delete()
        {
            try { File.Delete(FilePath); lastWritten = null; } catch (Exception ex) { Log.Crash(ex); }
        }
    }

    // Refill.exe --undo-last / --pause <minutes> / --resume (Minibar's side menu buttons). Exit code 0 = done.
    static class Commands
    {
        public static int UndoLast()
        {
            var st = Settings.Load();
            var hist = new History();
            var engine = new Engine(st, hist, new Snapshot());
            var last = StatusFile.LastMove(hist.All);
            int code = 0;
            if (last != null)
            {
                string err = engine.Undo(last.Id);
                if (err != null) { Log.Write("--undo-last: " + err); code = 1; }
            }
            Done(st, hist);
            return code;
        }

        public static int Pause(double minutes)
        {
            var st = Settings.Change(x =>
            {
                if (minutes <= 0 || double.IsNaN(minutes) || minutes > 60 * 24 * 365) x.PausedUntil = DateTime.MaxValue;
                else x.PausedUntil = DateTime.UtcNow.AddMinutes(minutes);
                return true;
            });
            Done(st, new History());
            return 0;
        }

        public static int Resume()
        {
            var st = Settings.Change(x => { x.PausedUntil = DateTime.MinValue; x.On = true; return true; });
            Done(st, new History());
            return 0;
        }

        // minutes after --pause; a missing or odd number means an hour
        public static double Minutes(string[] args)
        {
            int i = Array.FindIndex(args, a => string.Equals(a, "--pause", StringComparison.OrdinalIgnoreCase));
            if (i >= 0 && i + 1 < args.Length && double.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double m) && m > 0) return m;
            return 60;
        }

        static void Done(Settings st, History hist)
        {
            // the watcher and the window read settings/history again; Minibar sees the new status at once
            Native.TellChanged();
            if (Watcher.Running()) StatusFile.Write(st, hist);
        }
    }
}
