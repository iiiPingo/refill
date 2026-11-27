using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Refill
{
    // Free Download Manager: is this file one of its downloads that isn't finished yet?
    // Reads FDM's own database (db.sqlite) read-only with Windows' built-in winsqlite3.dll. Only the folder,
    // the title, the file list and finishedTime are read; never the cookies or post data columns.
    static class Fdm
    {
        public static string DbPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Softdeluxe", "Free Download Manager", "db.sqlite");

        class Row { public string Dir, Title; public byte[] Files; }
        static List<Row> cache;
        static DateTime cacheAt;
        static readonly object gate = new object();

        public static bool IsUnfinished(string path)
        {
            try
            {
                if (!File.Exists(DbPath)) return false;
                List<Row> rows;
                lock (gate)
                {
                    if (cache == null || DateTime.UtcNow - cacheAt > TimeSpan.FromSeconds(10)) { cache = Read(); cacheAt = DateTime.UtcNow; }
                    rows = cache;
                }
                string dir = Path.GetDirectoryName(Path.GetFullPath(path)), name = Path.GetFileName(path);
                byte[] be = Encoding.BigEndianUnicode.GetBytes(name);   // Qt stores the file names as UTF-16 big endian
                foreach (var r in rows)
                {
                    if (!Paths.Same((r.Dir ?? "").Replace('/', '\\'), dir)) continue;
                    if (string.Equals(r.Title, name, StringComparison.OrdinalIgnoreCase)) return true;
                    if (r.Files != null && IndexOf(r.Files, be) >= 0) return true;
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
            return false;
        }

        static int IndexOf(byte[] hay, byte[] needle)
        {
            for (int i = 0; i + needle.Length <= hay.Length; i++)
            {
                int k = 0;
                while (k < needle.Length && hay[i + k] == needle[k]) k++;
                if (k == needle.Length) return i;
            }
            return -1;
        }

        static List<Row> Read()
        {
            var list = new List<Row>();
            IntPtr db = IntPtr.Zero, stmt = IntPtr.Zero;
            try
            {
                const int READONLY = 0x1, URI = 0x40;
                string uri = "file:///" + Uri.EscapeUriString(DbPath.Replace('\\', '/')) + "?mode=ro";
                if (sqlite3_open_v2(Utf8(uri), out db, READONLY | URI, IntPtr.Zero) != 0) return list;
                sqlite3_busy_timeout(db, 500);
                const string sql = "select destinationPath, title, files from downloads where finishedTime is null or finishedTime = 0";
                if (sqlite3_prepare_v2(db, Utf8(sql), -1, out stmt, IntPtr.Zero) != 0) return list;
                while (sqlite3_step(stmt) == 100)   // SQLITE_ROW
                {
                    var r = new Row { Dir = Text(stmt, 0), Title = Text(stmt, 1) };
                    int n = sqlite3_column_bytes(stmt, 2);
                    IntPtr p = sqlite3_column_blob(stmt, 2);
                    if (n > 0 && p != IntPtr.Zero) { r.Files = new byte[n]; Marshal.Copy(p, r.Files, 0, n); }
                    list.Add(r);
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
            finally
            {
                if (stmt != IntPtr.Zero) sqlite3_finalize(stmt);
                if (db != IntPtr.Zero) sqlite3_close(db);
            }
            return list;
        }

        static byte[] Utf8(string s) { var b = Encoding.UTF8.GetBytes(s); Array.Resize(ref b, b.Length + 1); return b; }

        static string Text(IntPtr stmt, int col)
        {
            IntPtr p = sqlite3_column_text(stmt, col);
            int n = sqlite3_column_bytes(stmt, col);
            if (p == IntPtr.Zero || n <= 0) return null;
            var b = new byte[n]; Marshal.Copy(p, b, 0, n);
            return Encoding.UTF8.GetString(b);
        }

        const string Dll = "winsqlite3.dll";
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int n, out IntPtr stmt, IntPtr tail);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_column_bytes(IntPtr stmt, int col);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Dll, CallingConvention = CallingConvention.StdCall)] static extern int sqlite3_close(IntPtr db);
    }
}
