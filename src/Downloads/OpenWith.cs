using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Refill
{
    // Windows starts "Refill.exe <magnet or .torrent>" once Refill is the default app for them. That quick process leaves the
    // link in %APPDATA%\Refill\open\ and nudges the watcher, which shows the Quick Download window (or adds it straight away).
    static class OpenWith
    {
        public static string Folder => Path.Combine(Paths.DataDir, "open");

        // a magnet, a .torrent file on this PC, a web link ("Refill.exe https://...", from a shortcut, a script or another app),
        // or a .url internet shortcut (Open with > Refill, or dropped on Refill.exe)
        public static bool IsLink(string arg)
        {
            string a = (arg ?? "").Trim().Trim('"');
            if (a.StartsWith("-")) return false;
            if (Downloads.IsMagnet(a) || Downloads.IsWebLink(a)) return true;
            try { return (a.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) || a.EndsWith(".url", StringComparison.OrdinalIgnoreCase) && UrlIn(a) != null) && Path.IsPathRooted(a) && File.Exists(a); } catch { return false; }
        }

        // Windows starts "Refill.exe <link>" with the link's own text. A crafted magnet link can break out of its quotes and
        // add switches (--exit, --undo-last, --convert), so when the first thing isn't a switch, no switch after it counts.
        public static string[] SafeArgs(string[] args) =>
            args.Length == 0 || args[0].TrimStart().StartsWith("-") ? args : args.Where(a => !a.TrimStart().StartsWith("-")).ToArray();

        // the web link inside a .url internet shortcut ("URL=https://..."), or null
        public static string UrlIn(string urlFile)
        {
            try
            {
                if (!File.Exists(urlFile) || new FileInfo(urlFile).Length > 64 * 1024) return null;
                foreach (var l in File.ReadAllLines(urlFile))
                    if (l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                    {
                        string u = l.Substring(4).Trim();
                        return Downloads.IsWebLink(u) || Downloads.IsMagnet(u) ? u : null;
                    }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return null;
        }

        // what to hand on: a .url shortcut becomes the link inside it
        public static string Resolve(string arg)
        {
            string a = (arg ?? "").Trim().Trim('"');
            return a.EndsWith(".url", StringComparison.OrdinalIgnoreCase) ? UrlIn(a) ?? a : a;
        }

        public static string Drop(string link)
        {
            Directory.CreateDirectory(Folder);
            string f = Path.Combine(Folder, DateTime.UtcNow.Ticks.ToString("D19") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt");
            File.WriteAllText(f, link.Trim().Trim('"'), new UTF8Encoding(false));
            return f;
        }

        // every link waiting, oldest first; each file is removed as it's read. Links left over a day are dropped unread.
        public static List<string> Take()
        {
            var got = new List<string>();
            try
            {
                if (!Directory.Exists(Folder)) return got;
                foreach (var f in Directory.GetFiles(Folder, "*.txt").OrderBy(x => x, StringComparer.Ordinal))
                {
                    try
                    {
                        bool old = DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromDays(1);
                        string link = old ? "" : File.ReadAllText(f).Trim();
                        File.Delete(f);
                        if (IsLink(link) && !got.Contains(link)) got.Add(link);
                    }
                    catch (Exception hid) { Log.Hidden(hid); }
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
            return got;
        }

        // the request the watcher makes of it
        public static DlRequest Request(string link) => new DlRequest { Url = link, Source = Downloads.IsMagnet(link) ? "Magnet link" : Downloads.IsWebLink(link) ? "Opened with Refill" : "Torrent file" };

        // Program.Main: hand it over and quit
        public static int Hand(string link)
        {
            try
            {
                Drop(Resolve(link));
                if (Watcher.Running()) Native.PostMessage(Native.HWND_BROADCAST, Native.WM_OPEN, IntPtr.Zero, IntPtr.Zero);
                else Watcher.EnsureRunning();   // it picks the link up as it starts
                return 0;
            }
            catch (Exception ex) { Log.Crash(ex); return 1; }
        }
    }
}
