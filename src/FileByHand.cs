using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace Refill
{
    // Delete and Rename for the search box and the Shelf (the hidden watcher's windows), with the same rules, questions
    // and History as the main window
    static class FileByHand
    {
        public static FileOps Ops(History hist, out Settings st, out List<string> protectedDirs)
        {
            st = Settings.Load();
            var engine = new Engine(st, hist, null);
            protectedDirs = engine.Protected;
            return new FileOps(engine);
        }

        // done(null): nothing was touched
        public static void Delete(Control over, History hist, IEnumerable<string> paths, float s, Action<string> say, Action<OpResult> done)
        {
            var ops = Ops(hist, out var st, out var keep);
            DeleteFiles.Start(over, ops, st, keep, paths, s, say, done);
        }

        public static OpResult Undo(History hist, string batch) => Ops(hist, out _, out _).Undo(batch);

        // asks for the new name; the new path, or null when nothing changed
        public static string Rename(Form over, History hist, string path, float s, Action<string> say)
        {
            var ops = Ops(hist, out _, out _);
            if (!ops.MayChange(path, out string why)) { say(why); return null; }
            string name = Path.GetFileName(path.TrimEnd('\\', '/'));
            Func<string, string> check = typed =>
            {
                try
                {
                    string n = Engine.TidyName(path, typed), bad = Engine.BadName(n);
                    if (bad != null) return bad;
                    if (n == name) return "That's already its name.";
                    string to = Path.Combine(Path.GetDirectoryName(path), n);
                    return !string.Equals(to, path, StringComparison.OrdinalIgnoreCase) && Paths.Exists(to) ? "There's already something called " + n + " there." : null;
                }
                catch (Exception ex) { Log.Crash(ex); return "Refill can't use that name."; }
            };
            using (var d = new RenameBox(name, null, check, s))
            {
                if (d.ShowDialog(over) != DialogResult.OK) return null;
                var r = ops.Rename(path, d.Value);
                if (!r.Ok) { say(r.Errors[0]); return null; }
                return r.Paths.Count > 0 ? r.Paths[0] : null;
            }
        }
    }
}
