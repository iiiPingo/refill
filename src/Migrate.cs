using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Refill
{
    // One-time changes to his files when Refill's layout changes.
    static class Migrate
    {
        // 0.8.0: Logos & Icons and PFPs live inside Images. Settings from before still name the old top-level folders:
        // move each folder into Images (one rename, same drive), tell History so Undo still finds the files, and save.
        // Skipped (setting left as it was) when the new place already exists or the move fails.
        public static void IntoImages(Settings st, History hist, Action<string> log = null)
        {
            if (string.IsNullOrWhiteSpace(st.FilesRoot)) return;
            bool changed = false;
            foreach (var k in new[] { Kind.Logos, Kind.PFPs })
            {
                string oldName = k == Kind.Logos ? "Logos & Icons" : "PFPs";
                if (!string.Equals(st.Types[k].Folder, oldName, StringComparison.OrdinalIgnoreCase)) continue;   // renamed or already new
                string from = Path.Combine(st.FilesRoot, st.Types[k].Folder), to = Path.Combine(st.FilesRoot, Kinds.DefaultFolder(k));
                try
                {
                    if (Directory.Exists(from))
                    {
                        if (Paths.Exists(to)) { log?.Invoke("left " + from + ": " + to + " is already there"); continue; }
                        Directory.CreateDirectory(Path.GetDirectoryName(to));
                        hist.Rebase(from, to);           // journal first: if the move fails, the line points at nothing and is harmless...
                        try { Directory.Move(from, to); }
                        catch { hist.Rebase(to, from); throw; }   // ...and is taken back
                    }
                    st.Types[k].Folder = Kinds.DefaultFolder(k);
                    changed = true;
                }
                catch (Exception ex) { Log.Write("moving " + from + " into Images: " + ex.Message); }
            }
            if (changed) st.Save();
        }

        // window and watcher may start together: only one does it, and the other reads the result
        public static Settings Run(Settings st, History hist)
        {
            if (!NeedsIt(st)) return st;
            using (var m = new Mutex(false, "Local\\Refill.Migrate.v1"))
            {
                bool got = false;
                try { try { got = m.WaitOne(15000); } catch (AbandonedMutexException) { got = true; } if (!got) return st; var fresh = Settings.Load(); IntoImages(fresh, hist); return fresh; }
                finally { if (got) m.ReleaseMutex(); }
            }
        }

        static bool NeedsIt(Settings st) =>
            new[] { Kind.Logos, Kind.PFPs }.Any(k => string.Equals(st.Types[k].Folder, k == Kind.Logos ? "Logos & Icons" : "PFPs", StringComparison.OrdinalIgnoreCase));
    }
}
