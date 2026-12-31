using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // Watch a video (or play a song) while aria2 is still downloading it.
    // aria2 fetches pieces over several connections, so the file on disk has holes while it grows. Refill asks aria2 for
    // the pieces in order, reads which ones it has, and serves the file to the player from 127.0.0.1: bytes that haven't
    // arrived are waited for, so the player buffers where it would otherwise read zeros.
    // What can't work: yt-dlp video links (picture and sound are joined at the end), an MP4 with its index at the end
    // (only a torrent can fetch that early), and a torrent sent through qBittorrent.
    static class Peek
    {
        static readonly HashSet<string> Playable = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mp4", ".m4v", ".mov", ".mkv", ".webm", ".ts", ".avi", ".wmv", ".mp3", ".m4a", ".flac", ".ogg", ".opus", ".wav", ".aac" };
        public static bool IsPlayable(string name) => Playable.Contains(Path.GetExtension(name ?? "") ?? "");

        // offered on a download's menu: aria2 has it, and it is (or may turn out to hold) something to play
        public static bool CanWatch(DlItem it) =>
            it != null && it.InAria && (it.Kind == "torrent" || IsPlayable(it.Name) || IsPlayable(it.Path));

        public class State
        {
            public string Path = "";
            public long Length;                 // the whole file
            public long Offset;                 // where it starts inside the download (a torrent's pieces run across files)
            public long PieceLength = 1;
            public byte[] Bits;                 // which pieces have arrived, first piece = highest bit
            public bool Done, Failed;

            // how many bytes can be read from pos without a gap
            public long Run(long pos)
            {
                if (pos < 0 || pos >= Length) return 0;
                if (Done) return Length - pos;
                if (Bits == null || PieceLength <= 0) return 0;
                long abs = Offset + pos, piece = abs / PieceLength, p = piece;
                while (p / 8 < Bits.Length && (Bits[p / 8] & (0x80 >> (int)(p % 8))) != 0) p++;
                if (p == piece) return 0;
                return Math.Min(Length - pos, p * PieceLength - abs);
            }
        }

        public static byte[] Hex(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return null;
            var b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) if (!byte.TryParse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b[i])) return null;
            return b;
        }

        // aria2's answer to tellStatus, turned into the biggest playable file in the download
        public static State Read(Dictionary<string, object> o)
        {
            if (o == null) return null;
            long L(Dictionary<string, object> d, string k) => long.TryParse(MiniJson.Str(d, k) ?? "", out long v) ? v : 0;
            var files = MiniJson.Arr(o, "files")?.OfType<Dictionary<string, object>>().ToList();
            if (files == null || files.Count == 0) return null;
            long at = 0, bestAt = 0;
            Dictionary<string, object> best = null;
            foreach (var f in files)
            {
                long len = L(f, "length");
                string p = MiniJson.Str(f, "path") ?? "";
                if (MiniJson.Str(f, "selected") != "false" && IsPlayable(p) && (best == null || len > L(best, "length"))) { best = f; bestAt = at; }
                at += len;
            }
            if (best == null) return null;
            string status = MiniJson.Str(o, "status") ?? "";
            return new State
            {
                Path = MiniJson.Str(best, "path") ?? "", Length = L(best, "length"), Offset = bestAt,
                PieceLength = Math.Max(1, L(o, "pieceLength")), Bits = Hex(MiniJson.Str(o, "bitfield")),
                Done = status == "complete", Failed = status == "error" || status == "removed",
            };
        }

        static readonly object[] Keys = { new List<object> { "status", "files", "pieceLength", "bitfield", "bittorrent" } };

        // pieces in order from here on (aria2 restarts the download's connections; what it has is kept)
        static readonly HashSet<string> asked = new HashSet<string>();
        static void AskInOrder(string gid, bool torrent)
        {
            lock (asked) if (!asked.Add(gid)) return;
            try
            {
                Aria2.Call("aria2.changeOption", gid, torrent
                    ? new Dictionary<string, object> { ["bt-prioritize-piece"] = "head=48M,tail=8M" }
                    : new Dictionary<string, object> { ["stream-piece-selector"] = "inorder" });
            }
            catch (Exception ex) { Log.Write("watch while downloading: " + ex.Message); lock (asked) asked.Remove(gid); }
        }

        // what the player reads: asks aria2 again at most twice a second; once the download has left aria2, Refill's list
        // and History say where the finished file went
        public static Func<State> Source(string id, History hist)
        {
            State last = null;
            DateTime at = DateTime.MinValue;
            var gate = new object();
            return () =>
            {
                lock (gate)
                {
                    if (last != null && DateTime.UtcNow - at < TimeSpan.FromMilliseconds(500)) return last;
                    at = DateTime.UtcNow;
                    var it = DlStore.Load().FirstOrDefault(x => x.Id == id);
                    if (it == null) { if (last != null) last.Failed = !last.Done; return last; }
                    if (it.InAria)
                    {
                        try
                        {
                            var s = Read(Aria2.Call("aria2.tellStatus", it.Gid, Keys[0]) as Dictionary<string, object>);
                            if (s != null) last = s;
                            if (s != null && !s.Done) AskInOrder(it.Gid, it.Kind == "torrent");
                        }
                        catch (Exception hid) { Log.Hidden(hid); }   // finished a moment ago: the next look has it from the list
                    }
                    else if (it.State == "done")
                    {
                        string path = last?.Path ?? "";
                        if (path.Length == 0 || !File.Exists(path)) path = Where(hist, path.Length > 0 ? path : it.Path);
                        if (File.Exists(path)) last = new State { Path = path, Length = new FileInfo(path).Length, Done = true };
                        else if (Directory.Exists(path))
                        {
                            var f = new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Where(x => IsPlayable(x.Name)).OrderByDescending(x => x.Length).FirstOrDefault();
                            if (f != null) last = new State { Path = f.FullName, Length = f.Length, Done = true };
                        }
                    }
                    else if (it.State == "error" && last != null) last.Failed = true;
                    return last;
                }
            };
        }

        // where a sorted file (or the folder it was in) went
        static string Where(History hist, string path)
        {
            foreach (var m in hist.All.Reverse())
            {
                if (m.State != MoveState.Done) continue;
                if (Paths.Same(m.From, path)) return m.To;
                if (Paths.Under(path, m.From)) return m.To + Paths.Full(path).Substring(Paths.Full(m.From).Length);
            }
            return path;
        }

        // reading a piece of a file that is being written, renamed or sorted: opened and closed each time
        public static int ReadAt(string path, long pos, byte[] buf, int count)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                fs.Position = pos;
                return fs.Read(buf, 0, count);
            }
        }

        // MP4: the index (moov) has to be readable before anything plays. "ready", "wait", or "end" (it is at the end)
        public static string Mp4Index(State s)
        {
            var head = new byte[16];
            long pos = 0;
            bool sawData = false;
            for (int i = 0; i < 64 && pos + 8 <= s.Length; i++)
            {
                if (s.Run(pos) < Math.Min(16, s.Length - pos)) return sawData && !s.Done ? "end" : "wait";
                int got = ReadAt(s.Path, pos, head, (int)Math.Min(16, s.Length - pos));
                if (got < 8) return "wait";
                long size = ((long)head[0] << 24) | ((long)head[1] << 16) | ((long)head[2] << 8) | head[3];
                string type = Encoding.ASCII.GetString(head, 4, 4);
                if (size == 1 && got >= 16) { size = 0; for (int k = 8; k < 16; k++) size = (size << 8) | head[k]; }
                if (type == "moov") return size == 0 || s.Run(pos) >= size ? "ready" : "wait";
                if (size < 8) break;
                if (type == "mdat") sawData = true;
                pos += size;
            }
            return "ready";   // not a layout this knows: let the player try
        }

        public static string FindPlayer()
        {
            var roots = new[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") };
            foreach (var rel in new[] { @"VideoLAN\VLC\vlc.exe", @"mpv\mpv.exe", @"MPV Player\mpv.exe", @"DAUM\PotPlayer\PotPlayerMini64.exe", @"MPC-HC\mpc-hc64.exe" })
                foreach (var root in roots.Where(r => !string.IsNullOrEmpty(r)))
                    try { string p = Path.Combine(root, rel); if (File.Exists(p)) return p; } catch (Exception hid) { Log.Hidden(hid); }
            return null;
        }
    }

    // the window asks the watcher to play a download (the watcher keeps serving after the window closes)
    static class PeekAsk
    {
        static string File_ => Path.Combine(Paths.DataDir, "watch.txt");
        public static void Ask(string id)
        {
            try { Directory.CreateDirectory(Paths.DataDir); DataFile.Write(File_, id); FindMessages.Send(FindMessages.Watch); }
            catch (Exception ex) { Log.Write("watch: " + ex.Message); }
        }
        public static string Take()
        {
            try { var id = File.ReadAllText(File_).Trim(); File.Delete(File_); return id.Length > 0 ? id : null; }
            catch (Exception hid) { Log.Hidden(hid); return null; }
        }
    }

    // a very small web server for one file, on this PC only, under an address nobody can guess
    class PeekServer : IDisposable
    {
        readonly TcpListener listener;
        readonly Func<Peek.State> source;
        readonly string token;
        volatile bool stopped;
        public string Url { get; }
        public int WaitSeconds = 90;       // no new bytes for this long: the connection is dropped

        public PeekServer(Func<Peek.State> state, string fileName)
        {
            source = state;
            var b = new byte[12];
            using (var r = RandomNumberGenerator.Create()) r.GetBytes(b);
            token = string.Concat(b.Select(x => x.ToString("x2")));
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            Url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture) + "/" + token + "/" + Uri.EscapeDataString(fileName);
            new Thread(Accept) { IsBackground = true, Name = "Refill watch" }.Start();
        }

        void Accept()
        {
            while (!stopped)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch (Exception hid) { if (!stopped) Log.Hidden(hid); return; }
                new Thread(() => Serve(c)) { IsBackground = true, Name = "Refill watch client" }.Start();
            }
        }

        static string Line(Stream s)
        {
            var sb = new StringBuilder();
            int c;
            while ((c = s.ReadByte()) >= 0 && c != '\n') { if (c != '\r') sb.Append((char)c); if (sb.Length > 8192) break; }
            return c < 0 && sb.Length == 0 ? null : sb.ToString();
        }

        void Serve(TcpClient client)
        {
            try
            {
                using (client)
                using (var net = client.GetStream())
                {
                    net.ReadTimeout = net.WriteTimeout = 120000;
                    var first = (Line(net) ?? "").Split(' ');
                    string range = null, h;
                    for (int i = 0; i < 100 && !string.IsNullOrEmpty(h = Line(net)); i++)
                        if (h.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) range = h.Substring(6).Trim();
                    void Head(string status, params string[] more)
                    {
                        var t = "HTTP/1.1 " + status + "\r\n" + string.Concat(more.Select(x => x + "\r\n")) + "Connection: close\r\n\r\n";
                        var bytes = Encoding.ASCII.GetBytes(t);
                        net.Write(bytes, 0, bytes.Length);
                    }
                    if (first.Length < 2 || (first[0] != "GET" && first[0] != "HEAD") || !first[1].StartsWith("/" + token + "/", StringComparison.Ordinal)) { Head("404 Not Found", "Content-Length: 0"); return; }
                    var st = source();
                    if (st == null || st.Length <= 0) { Head("404 Not Found", "Content-Length: 0"); return; }
                    long from = 0, to = st.Length - 1;
                    if (range != null && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                    {
                        var p = range.Substring(6).Split(',')[0].Split('-');
                        if (p.Length == 2 && p[0].Length == 0 && long.TryParse(p[1], out long last)) from = Math.Max(0, st.Length - last);
                        else
                        {
                            if (!long.TryParse(p[0], out from)) from = 0;
                            if (p.Length == 2 && long.TryParse(p[1], out long end) && end < to) to = end;
                        }
                        if (from < 0 || from > to) { Head("416 Range Not Satisfiable", "Content-Range: bytes */" + st.Length, "Content-Length: 0"); return; }
                        Head("206 Partial Content", "Content-Type: " + Mime(st.Path), "Accept-Ranges: bytes", "Content-Length: " + (to - from + 1), "Content-Range: bytes " + from + "-" + to + "/" + st.Length);
                    }
                    else Head("200 OK", "Content-Type: " + Mime(st.Path), "Accept-Ranges: bytes", "Content-Length: " + st.Length);
                    if (first[0] == "HEAD") return;

                    var buf = new byte[128 * 1024];
                    long pos = from;
                    var moved = DateTime.UtcNow;
                    while (pos <= to && !stopped)
                    {
                        st = source();
                        if (st == null || st.Failed) return;
                        long can = st.Run(pos);
                        int got = 0;
                        if (can > 0)
                            try { got = Peek.ReadAt(st.Path, pos, buf, (int)Math.Min(Math.Min(can, to - pos + 1), buf.Length)); }
                            catch (IOException) { }
                            catch (UnauthorizedAccessException) { }
                        if (got > 0) { net.Write(buf, 0, got); pos += got; moved = DateTime.UtcNow; continue; }
                        if (DateTime.UtcNow - moved > TimeSpan.FromSeconds(WaitSeconds)) return;
                        Thread.Sleep(250);
                    }
                }
            }
            catch (IOException) { }   // the player closed or jumped
            catch (Exception hid) { Log.Hidden(hid); }
        }

        static string Mime(string path)
        {
            switch ((Path.GetExtension(path) ?? "").ToLowerInvariant())
            {
                case ".mp4": case ".m4v": return "video/mp4";
                case ".mov": return "video/quicktime";
                case ".mkv": return "video/x-matroska";
                case ".webm": return "video/webm";
                case ".ts": return "video/mp2t";
                case ".avi": return "video/x-msvideo";
                case ".mp3": return "audio/mpeg";
                case ".m4a": return "audio/mp4";
                default: return "application/octet-stream";
            }
        }

        public void Dispose()
        {
            stopped = true;
            try { listener.Stop(); } catch (Exception hid) { Log.Hidden(hid); }
        }
    }

    // the watch window's keys are the player's, as in the main window: Space and K play or pause, the arrows seek, Esc closes
    class PeekForm : Form
    {
        public VideoPlayer Player;
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            try { if (Player != null && !Player.IsDisposed && Player.HandleKey(keyData)) return true; } catch (Exception ex) { Log.Crash(ex); }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    // lives in the watcher: waits until there is enough to start, then opens VLC (or mpv, PotPlayer, MPC-HC) if he has
    // one, else Refill's own player in a small window
    class PeekPlayer : IDisposable
    {
        readonly Action<PopupItem> popup;
        readonly float s;
        readonly History hist = new History();
        readonly System.Threading.SynchronizationContext ui;
        readonly List<PeekServer> servers = new List<PeekServer>();
        Form window;
        VideoPlayer player;

        public PeekPlayer(Action<PopupItem> say, float scale) { popup = say; s = scale; ui = System.Threading.SynchronizationContext.Current; }

        void Say(string title, string sub, int seconds = 4) => ui?.Post(_ => popup?.Invoke(new PopupItem { Title = title, Sub = sub, Seconds = seconds, Key = "peek" }), null);

        public void Watch(string id)
        {
            var it = DlStore.Load().FirstOrDefault(x => x.Id == id);
            if (it == null) return;
            if (it.Kind == "video") { Say("Can't watch this one yet", "Video links join picture and sound at the end. It plays when it's done."); return; }
            var source = Peek.Source(id, hist);
            Say("Getting it ready to play", it.Name);
            var asked = DateTime.UtcNow;
            Task.Run(() =>
            {
                try
                {
                    Peek.State st = null;
                    string index = "wait";
                    var until = DateTime.UtcNow.AddSeconds(45);
                    while (DateTime.UtcNow < until)
                    {
                        st = source();
                        if (st != null && st.Failed) break;
                        if (st != null && st.Length > 0 && File.Exists(st.Path))
                        {
                            if (st.Done) { index = "ready"; break; }
                            long need = Math.Min(st.Length, Math.Max(4L << 20, st.Length / 50));
                            if (st.Run(0) >= Math.Min(need, 32L << 20))
                            {
                                index = IsMp4Name(st.Path) ? Peek.Mp4Index(st) : "ready";
                                // a torrent fetches the end early, so an index there does arrive
                                if (index == "end" && it.Kind == "torrent") index = "wait";
                                if (index != "wait") break;
                            }
                        }
                        Thread.Sleep(500);
                    }
                    if (st == null || st.Length <= 0 || st.Failed) { Say("Nothing to play yet", st == null ? "No video or song in this download." : it.Name); return; }
                    if (index == "end") { Say("Plays when it's done", "This video keeps its index at the end of the file, so no player can start it early."); return; }
                    if (index != "ready") { Say("Not enough has arrived yet", "Try again in a moment."); return; }
                    // he waited and is in a game by now: a player would throw him out of it
                    if (Late(DateTime.UtcNow - asked)) { Say("Ready to play", it.Name + ". Pick Watch again when you want it."); return; }
                    ui?.Post(_ => { try { Play(st, source); } catch (Exception ex) { Log.Crash(ex); } }, null);
                }
                catch (Exception ex) { Log.Crash(ex); Say("Couldn't play it", ex.Message, 10); }
            });
        }

        internal static Func<bool> FullScreen = Native.SomethingFullScreen;
        internal static bool Late(TimeSpan waited) => waited.TotalSeconds > 5 && FullScreen();

        static bool IsMp4Name(string path) { var e = (Path.GetExtension(path) ?? "").ToLowerInvariant(); return e == ".mp4" || e == ".m4v" || e == ".mov" || e == ".m4a"; }

        void Play(Peek.State st, Func<Peek.State> source)
        {
            if (st.Done) { FindActions.Open(st.Path); return; }
            var server = new PeekServer(source, Path.GetFileName(st.Path));
            servers.Add(server);
            // a player of its own doesn't say when it closed, so only the newest few are kept
            while (servers.Count > 3) { var old = servers[0]; servers.RemoveAt(0); old.Dispose(); }
            string exe = Peek.FindPlayer();
            if (exe != null)
            {
                try { Process.Start(new ProcessStartInfo(exe, "\"" + server.Url + "\"") { UseShellExecute = false })?.Dispose(); return; }
                catch (Exception ex) { Log.Write("watch: " + ex.Message); }
            }
            window?.Close();
            var f = new PeekForm { Text = Path.GetFileName(st.Path), Icon = Theme.AppIcon, BackColor = Theme.Bg, ClientSize = new Size((int)(960 * s), (int)(620 * s)), StartPosition = FormStartPosition.CenterScreen, AutoScaleMode = AutoScaleMode.None };
            var p = new VideoPlayer(server.Url, s);
            f.Player = p;
            p.Closed += () => { try { f.Close(); } catch (Exception hid) { Log.Hidden(hid); } };
            p.OpenOutside += _ => { var now = source(); if (now != null && now.Done) FindActions.Open(now.Path); else Say("Still downloading", "Install VLC to watch it in your own player before it's done."); };
            f.Controls.Add(p);
            f.Resize += (o, e) => { if (!p.IsDisposed) p.Bounds = f.ClientRectangle; };
            f.FormClosed += (o, e) => { p.Stop(); server.Dispose(); servers.Remove(server); if (window == f) { window = null; player = null; } };
            f.HandleCreated += (o, e) => { try { Theme.ApplyTitleBar(f.Handle); } catch (Exception hid) { Log.Hidden(hid); } };
            window = f; player = p;
            p.Bounds = f.ClientRectangle;
            f.Show();
            f.Activate();
            p.Start();
        }

        public void Dispose()
        {
            try { player?.Stop(); window?.Dispose(); } catch (Exception hid) { Log.Hidden(hid); }
            foreach (var x in servers.ToList()) x.Dispose();
            servers.Clear();
        }
    }
}
