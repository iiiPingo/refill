using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Refill
{
    // what the Folders page says about a folder: when Refill last sorted something out of it, and how many files a type holds
    static class FolderFacts
    {
        // the newest move that started in this folder (copies, deletes and undone moves don't count)
        public static DateTime? LastSorted(IEnumerable<MoveRecord> all, string folder)
        {
            if (string.IsNullOrEmpty(folder)) return null;
            string want = Paths.Full(folder).TrimEnd('\\', '/');
            DateTime? last = null;
            foreach (var m in all)
            {
                if (m.State != MoveState.Done || m.Op.Length > 0 || string.IsNullOrEmpty(m.From)) continue;
                if (last != null && m.When <= last.Value) continue;
                try
                {
                    var dir = Path.GetDirectoryName(Paths.Full(m.From));
                    if (dir != null && string.Equals(dir.TrimEnd('\\', '/'), want, StringComparison.OrdinalIgnoreCase)) last = m.When;
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            return last;
        }

        // files sitting in each folder (not in its subfolders); a folder that isn't there yet holds none
        public static Dictionary<string, int> Count(IEnumerable<string> folders)
        {
            var found = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in folders.Where(x => !string.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                int n = 0;
                try
                {
                    if (Directory.Exists(f))
                        foreach (var file in new DirectoryInfo(f).EnumerateFiles())
                            if ((file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0) n++;
                }
                catch (Exception hid) { Log.Hidden(hid); }
                found[f] = n;
            }
            return found;
        }

        public static string Files(int n) => n == 0 ? "empty" : n == 1 ? "1 file" : n.ToString("N0") + " files";
    }
}
