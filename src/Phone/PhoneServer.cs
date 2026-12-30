using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // one file on offer, and how much of it the phone has had
    sealed class PhoneFile
    {
        public string Path, Name, Mime;
        public long Size, Have;
        readonly List<(long from, long to)> parts = new List<(long, long)>();
        // a phone may ask for a video in pieces, in any order and twice over
        public void Sent(long from, long to)
        {
            if (to <= from) return;
            lock (parts)
            {
                var near = parts.Where(p => p.from <= to && p.to >= from).ToList();
                foreach (var p in near) { from = Math.Min(from, p.from); to = Math.Max(to, p.to); parts.Remove(p); }
                parts.Add((from, to));
                Have = parts.Sum(p => p.to - p.from);
            }
        }
        public bool Done { get { lock (parts) return Have >= Size && (Size > 0 || Touched); } }
        public bool Touched;
    }

    // The door a phone comes in by, open only while "Send to phone" is on screen. It listens on one address of the home network
    // (never on all of them), on a port and behind a code made anew each time. Without the code there is nothing to see, only the
    // files handed over can be read, and what a phone sends is saved under a cleaned name and never opened.
    sealed class PhoneServer : IDisposable
    {
        public const long MostBytes = 20L << 30;          // one file from the phone
        const int MostGuests = 40;

        public readonly List<PhoneFile> Files;
        public readonly string Code = MakeCode(), SaveDir;
        public readonly bool Page;                        // several files (or none): the page. One file: the scan opens the file itself
        public string Url { get; private set; }
        public string Host { get; private set; }
        public volatile bool Seen;                        // the phone has been here
        public long Moved;                                // bytes sent and received so far, for the speed
        public volatile PhoneFile Now;                    // on its way to the phone
        public volatile string Coming = "";               // on its way from the phone
        public long ComingHave, ComingSize;
        public readonly List<string> Got = new List<string>();   // saved here
        public volatile string Trouble = "";              // one plain sentence, for the window
        public Action<string> Saved = p => { };
        public Func<string, long> FreeSpace = dir => { try { return new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(dir))).AvailableFreeSpace; } catch { return long.MaxValue; } };

        TcpListener listener;
        readonly HashSet<TcpClient> guests = new HashSet<TcpClient>();
        volatile bool closed;
        int busy;
        public bool Busy => Volatile.Read(ref busy) > 0;
        public bool Closed => closed;

        public PhoneServer(IEnumerable<string> paths, string saveDir)
        {
            SaveDir = saveDir;
            Files = new List<PhoneFile>();
            foreach (var p in paths)
                try { var f = new FileInfo(p); if (f.Exists) Files.Add(new PhoneFile { Path = f.FullName, Name = f.Name, Size = f.Length, Mime = MimeOf(f.Name) }); }
                catch (Exception hid) { Log.Hidden(hid); }
            Page = Files.Count != 1;
        }

        static string MakeCode()
        {
            const string abc = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
            var sb = new StringBuilder(); var b = new byte[64];
            using (var r = RandomNumberGenerator.Create())
                while (sb.Length < 24) { r.GetBytes(b); foreach (var x in b) if (x < abc.Length * 4 && sb.Length < 24) sb.Append(abc[x % abc.Length]); }
            return sb.ToString();
        }

        // only an address of the home network, never one the internet could reach (tests use this PC's own)
        public void Open(IPAddress ip)
        {
            if (!PhoneNet.IsHome(ip) && !IPAddress.IsLoopback(ip)) throw new ArgumentException("not a home network address");
            listener = new TcpListener(ip, 0);            // 0: Windows picks a free port
            listener.ExclusiveAddressUse = true;
            listener.Start(32);
            Host = ip + ":" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
            Url = "http://" + Host + "/" + Code;
            var l = listener;
            var t = new Thread(() => Welcome(l)) { IsBackground = true, Name = "phone" };
            t.Start();
        }

        void Welcome(TcpListener l)
        {
            while (!closed)
            {
                TcpClient c;
                try { c = l.AcceptTcpClient(); }
                catch { if (closed) return; Thread.Sleep(100); continue; }
                lock (guests)
                {
                    if (closed || guests.Count >= MostGuests) { c.Close(); continue; }
                    guests.Add(c);
                }
                new Thread(() => Serve(c)) { IsBackground = true, Name = "phone guest" }.Start();
            }
        }

        // everything ends with the window: the port, and whatever was still on its way
        public void Dispose()
        {
            if (closed) return;
            closed = true;
            try { listener?.Stop(); } catch (Exception hid) { Log.Hidden(hid); }
            lock (guests) foreach (var c in guests.ToList()) try { c.Close(); } catch (Exception hid) { Log.Hidden(hid); }
        }

        // ------------------------------------------------------------ one connection
        sealed class Ask
        {
            public string Method = "", Path = "", Query = "";
            public readonly Dictionary<string, string> Head = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string this[string k] => Head.TryGetValue(k, out var v) ? v : "";
        }

        void Serve(TcpClient c)
        {
            try
            {
                c.NoDelay = true; c.ReceiveBufferSize = 1 << 20; c.SendBufferSize = 1 << 20;
                c.SendTimeout = 120000;
                using (var s = c.GetStream())
                    while (!closed)
                    {
                        c.ReceiveTimeout = 30000;
                        var ask = Read(s);
                        if (ask == null) return;
                        c.ReceiveTimeout = 60000;
                        if (!Answer(s, ask)) return;
                    }
            }
            catch (IOException) { }                   // the phone went away, or the window closed
            catch (ObjectDisposedException) { }
            catch (Exception ex) { if (!closed) Log.Write("phone: " + ex.Message); }
            finally { lock (guests) guests.Remove(c); try { c.Close(); } catch (Exception hid) { Log.Hidden(hid); } }
        }

        static Ask Read(Stream s)
        {
            var b = new List<byte>(1024); int end = 0; var until = DateTime.UtcNow.AddSeconds(45);
            while (end < 4)
            {
                int x = s.ReadByte();
                if (x < 0) return null;
                if (b.Count == 0 && (x < 'A' || x > 'Z')) return null;    // not a request (a phone trying https first): gone at once, so it falls back
                b.Add((byte)x);
                end = x == (end % 2 == 0 ? '\r' : '\n') ? end + 1 : x == '\r' ? 1 : 0;
                if (b.Count > 16384 || DateTime.UtcNow > until) return null;
            }
            var lines = Encoding.ASCII.GetString(b.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            var top = lines[0].Split(' ');
            if (top.Length != 3 || !top[1].StartsWith("/", StringComparison.Ordinal)) return null;
            var a = new Ask { Method = top[0] };
            int q = top[1].IndexOf('?');
            a.Path = q < 0 ? top[1] : top[1].Substring(0, q); a.Query = q < 0 ? "" : top[1].Substring(q + 1);
            foreach (var l in lines.Skip(1)) { int i = l.IndexOf(':'); if (i > 0) a.Head[l.Substring(0, i).Trim()] = l.Substring(i + 1).Trim(); }
            return a;
        }

        // false: this connection ends here
        bool Answer(Stream s, Ask a)
        {
            var p = a.Path.Substring(1).Split('/');
            // the right address and the code, or there is nothing here
            if (a["Host"] != Host || !LocalApi.SameToken(p[0], Code)) { Say(s, a, 404, "text/plain", "Nothing here."); return false; }
            Seen = true;
            string what = p.Length > 1 ? p[1] : "";
            if (a.Method == "POST") return what == "u" && Take(s, a);
            if (a.Method != "GET" && a.Method != "HEAD") { Say(s, a, 405, "text/plain", "No."); return false; }
            if (what == "")
            {
                if (Page) { Say(s, a, 200, "text/html; charset=utf-8", PhonePage.Html(this)); return true; }
                Head(s, 302, "text/plain", 0, "Location: /" + Code + "/f/0/" + Uri.EscapeDataString(Files[0].Name) + "\r\n");
                return true;
            }
            if (what == "s") { Say(s, a, 200, "text/plain", "ok"); return true; }
            if (what == "z" && Files.Count > 1) return PhoneZip.Send(this, s, a.Method == "HEAD", Begin, End);
            int n = -1;
            bool known = p.Length > 2 && int.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out n) && n >= 0 && n < Files.Count;
            if (what == "t" && known)
            {
                var pic = Thumb(Files[n]);
                if (pic == null) { Say(s, a, 404, "text/plain", ""); return true; }
                Head(s, 200, "image/jpeg", pic.Length, ""); if (a.Method != "HEAD") s.Write(pic, 0, pic.Length);
                return true;
            }
            if (what == "f" && known) return Give(s, a, Files[n]);
            Say(s, a, 404, "text/html; charset=utf-8", PhonePage.Note("Nothing here", "Scan the code on your PC again."));
            return true;
        }

        static string Reason(int code) => code == 200 ? "OK" : code == 206 ? "Partial Content" : code == 302 ? "Found" : code == 304 ? "Not Modified" : code == 404 ? "Not Found" : code == 413 ? "Too Large" : code == 416 ? "Range Not Satisfiable" : code == 507 ? "Full" : "Error";
        internal static void Head(Stream s, int code, string mime, long length, string more)
        {
            var b = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + " " + Reason(code) + "\r\nContent-Type: " + mime + "\r\nContent-Length: " + length.ToString(CultureInfo.InvariantCulture)
                + "\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nX-Frame-Options: DENY\r\nCross-Origin-Resource-Policy: same-origin\r\nCache-Control: private, no-cache\r\n" + more + "\r\n");
            s.Write(b, 0, b.Length);
        }
        static void Say(Stream s, Ask a, int code, string mime, string text)
        {
            var b = Encoding.UTF8.GetBytes(text);
            Head(s, code, mime, b.Length, mime.StartsWith("text/html", StringComparison.Ordinal) ? "Content-Security-Policy: default-src 'none'; img-src 'self' data:; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; base-uri 'none'; form-action 'none'\r\n" : "");
            if (a.Method != "HEAD") s.Write(b, 0, b.Length);
        }

        void Begin() => Interlocked.Increment(ref busy);
        void End() => Interlocked.Decrement(ref busy);

        // ------------------------------------------------------------ to the phone
        internal static FileStream OpenRead(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);

        bool Give(Stream s, Ask a, PhoneFile f)
        {
            FileStream file;
            try { file = OpenRead(f.Path); }
            catch (Exception ex)
            {
                bool gone = ex is FileNotFoundException || ex is DirectoryNotFoundException;
                Trouble = gone ? f.Name + " isn't there any more." : "Couldn't read " + f.Name + ".";
                Say(s, a, 404, "text/html; charset=utf-8", PhonePage.Note(gone ? "It's gone" : "Couldn't read it", gone ? "That file isn't on your PC any more." : "Another program on your PC is using that file. Try again in a moment."));
                return true;
            }
            using (file)
            {
                long size = file.Length, from = 0, to = size - 1;
                f.Size = size; f.Touched = true;
                string tag = "\"" + size.ToString("x") + "-" + File.GetLastWriteTimeUtc(f.Path).Ticks.ToString("x") + "\"";
                bool part = a["If-Range"].Length == 0 || a["If-Range"] == tag;
                part = part && Range(a["Range"], size, ref from, ref to, out bool bad);
                if (part && from > to) { Head(s, 416, f.Mime, 0, "Content-Range: bytes */" + size + "\r\n"); return true; }
                bool save = a.Query == "d" || !Opens(f.Mime);
                Head(s, part ? 206 : 200, f.Mime, to - from + 1, "Accept-Ranges: bytes\r\nETag: " + tag + "\r\n" + (part ? "Content-Range: bytes " + from + "-" + to + "/" + size + "\r\n" : "")
                    + "Content-Disposition: " + Named(save, f.Name) + "\r\nContent-Security-Policy: sandbox\r\n");
                if (a.Method == "HEAD") return true;
                Begin(); Now = f; Trouble = "";
                try
                {
                    file.Position = from;
                    var buf = new byte[(int)Math.Min(1 << 20, Math.Max(1, to - from + 1))];
                    for (long at = from; at <= to;)
                    {
                        int n = file.Read(buf, 0, (int)Math.Min(buf.Length, to - at + 1));
                        if (n <= 0) return false;                  // it was cut short meanwhile: the phone sees a broken download, not a wrong one
                        s.Write(buf, 0, n);
                        f.Sent(at, at + n); at += n;
                        Interlocked.Add(ref Moved, n);
                    }
                }
                finally { End(); }
                return true;
            }
        }

        // "bytes=0-1", "bytes=500-", "bytes=-200". False: the whole file (none asked, or a form not handled here)
        internal static bool Range(string ask, long size, ref long from, ref long to, out bool bad)
        {
            bad = false;
            if (!ask.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || ask.IndexOf(',') >= 0) return false;
            var p = ask.Substring(6).Trim().Split('-');
            if (p.Length != 2) return false;
            bool a = long.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out long x), b = long.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out long y);
            if (!a && !b || p[0].Length > 0 && !a || p[1].Length > 0 && !b) return false;
            if (a) { from = x; to = b ? Math.Min(y, size - 1) : size - 1; if (b && y < x) return false; }
            else { from = Math.Max(0, size - y); to = size - 1; }
            if (from >= size) { bad = true; to = from - 1; }
            return true;
        }

        internal static string Named(bool save, string name)
        {
            var plain = new StringBuilder();
            foreach (char c in name) plain.Append(c < 32 || c > 126 || c == '"' || c == '\\' || c == '%' ? '_' : c);
            return (save ? "attachment" : "inline") + "; filename=\"" + plain + "\"; filename*=UTF-8''" + Uri.EscapeDataString(name);
        }

        // what a phone shows by itself. Anything that could run something (a web page, an svg) is only ever saved
        static bool Opens(string mime) => mime != "image/svg+xml" && (mime.StartsWith("image/", StringComparison.Ordinal) || mime.StartsWith("video/", StringComparison.Ordinal) || mime.StartsWith("audio/", StringComparison.Ordinal)) || mime == "application/pdf" || mime == "text/plain";

        internal static string MimeOf(string name)
        {
            switch ((System.IO.Path.GetExtension(name) ?? "").ToLowerInvariant())
            {
                case ".jpg": case ".jpeg": case ".jfif": return "image/jpeg";
                case ".png": return "image/png"; case ".gif": return "image/gif"; case ".webp": return "image/webp"; case ".avif": return "image/avif";
                case ".heic": return "image/heic"; case ".bmp": return "image/bmp"; case ".svg": return "image/svg+xml";
                case ".mp4": case ".m4v": return "video/mp4"; case ".mov": return "video/quicktime"; case ".webm": return "video/webm"; case ".mkv": return "video/x-matroska";
                case ".mp3": return "audio/mpeg"; case ".m4a": return "audio/mp4"; case ".wav": return "audio/wav"; case ".ogg": case ".opus": return "audio/ogg"; case ".flac": return "audio/flac";
                case ".pdf": return "application/pdf"; case ".txt": return "text/plain"; case ".zip": return "application/zip"; case ".apk": return "application/vnd.android.package-archive";
                default: return "application/octet-stream";
            }
        }

        readonly Dictionary<string, byte[]> thumbs = new Dictionary<string, byte[]>();
        readonly SemaphoreSlim oneThumb = new SemaphoreSlim(3);
        byte[] Thumb(PhoneFile f)
        {
            lock (thumbs) if (thumbs.TryGetValue(f.Path, out var had)) return had;
            byte[] made = null;
            oneThumb.Wait();
            try
            {
                using (var b = RowThumbs.LoadAny(f.Path, 360))
                    if (b != null)
                        using (var flat = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb)) using (var ms = new MemoryStream())
                        {
                            using (var g = Graphics.FromImage(flat)) { g.Clear(Color.FromArgb(28, 28, 31)); g.DrawImage(b, 0, 0, b.Width, b.Height); }
                            flat.Save(ms, ImageFormat.Jpeg); made = ms.ToArray();
                        }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            finally { oneThumb.Release(); }
            lock (thumbs) thumbs[f.Path] = made;
            return made;
        }

        // ------------------------------------------------------------ from the phone
        // a name from outside: only its last part, nothing Windows can't have, never a device ("con.txt") and never hidden
        internal static string CleanName(string raw)
        {
            string n = raw ?? "";
            try { n = Uri.UnescapeDataString(n); } catch (Exception hid) { Log.Hidden(hid); }
            n = n.Substring(n.LastIndexOfAny(new[] { '/', '\\' }) + 1);
            n = new string(n.Where(c => !char.IsControl(c) && !(c >= '\u202A' && c <= '\u202E') && !(c >= '\u2066' && c <= '\u2069') && c != '\u200E' && c != '\u200F').ToArray());   // no marks that turn "gpj.exe" round
            n = Downloads.CleanName(n).TrimStart('.', ' ');
            if (n.Length == 0) n = "From phone";
            string stem = n.Split('.')[0].Trim().ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])) n = "_" + n;
            return n;
        }

        readonly object oneAtATime = new object();
        bool Take(Stream s, Ask a)
        {
            // the page itself asks (another web page can't set this header without permission, and never gets it)
            if (a["X-Refill"] != "1" || a["Origin"].Length > 0 && a["Origin"] != "http://" + Host) { Say(s, a, 404, "text/plain", "Nothing here."); return false; }
            if (!long.TryParse(a["Content-Length"], NumberStyles.None, CultureInfo.InvariantCulture, out long size)) { Say(s, a, 413, "text/plain", "Your phone didn't say how big it is."); return false; }
            string name = CleanName(a["X-Name"]);
            if (size > MostBytes) { Say(s, a, 413, "text/plain", "That's too big. 20 GB is the most."); return false; }
            string temp = null; bool kept = false;
            Begin();
            try
            {
                lock (oneAtATime)
                {
                    // asked in turn: the file before this one has taken its room by now
                    if (size + (512L << 20) > FreeSpace(SaveDir)) { Trouble = "There isn't enough room on this PC for " + name + "."; Say(s, a, 507, "text/plain", "Your PC doesn't have enough room for it."); return false; }
                    Coming = name; ComingHave = 0; ComingSize = size;
                    Directory.CreateDirectory(SaveDir);
                    temp = System.IO.Path.Combine(SaveDir, "from-phone-" + Guid.NewGuid().ToString("N").Substring(0, 10) + ".part");
                    using (var to = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
                    {
                        var buf = new byte[1 << 18];
                        for (long left = size; left > 0;)
                        {
                            int n = s.Read(buf, 0, (int)Math.Min(buf.Length, left));
                            if (n <= 0) { Trouble = name + " stopped halfway. Send it again from your phone."; return false; }
                            to.Write(buf, 0, n); left -= n;
                            Interlocked.Add(ref ComingHave, n); Interlocked.Add(ref Moved, n);
                        }
                    }
                    if (closed) return false;
                    string made = Mover.FreeName(SaveDir, name);
                    DlKeep.Add(made);                    // it stays in Downloads, where the page said it goes
                    WebMark.Put(temp, Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n"));   // from outside: Windows asks before a program in it runs
                    File.Move(temp, made); kept = true;
                    lock (Got) Got.Add(made);
                    Trouble = "";
                    try { Saved(made); } catch (Exception ex) { Log.Crash(ex); }
                }
                Say(s, a, 200, "text/plain", "ok");
                return true;
            }
            catch (UnauthorizedAccessException) { Trouble = "Windows wouldn't let Refill save in " + SaveDir + "."; Say(s, a, 507, "text/plain", "Your PC couldn't save it."); return false; }
            catch (IOException ex)
            {
                if (closed) return false;
                Log.Write("phone: " + ex.Message);
                Trouble = name + " didn't arrive. Send it again from your phone.";
                throw;
            }
            finally
            {
                Coming = ""; End();
                if (!kept && temp != null) try { File.Delete(temp); } catch (Exception hid) { Log.Hidden(hid); }
            }
        }
    }

    // "Save all" on an iPhone, which won't take several downloads at once: one zip, written as it is sent, nothing squeezed.
    static class PhoneZip
    {
        static readonly uint[] table = Enumerable.Range(0, 256).Select(i => { uint c = (uint)i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1; return c; }).ToArray();
        internal static uint Sum(string path, long size, Func<bool> stop)
        {
            uint c = 0xFFFFFFFF; var buf = new byte[1 << 20];
            using (var f = PhoneServer.OpenRead(path))
                while (size > 0)
                {
                    int n = f.Read(buf, 0, (int)Math.Min(buf.Length, size));
                    if (n <= 0 || stop()) throw new IOException("changed while it was read");
                    for (int i = 0; i < n; i++) c = table[(c ^ buf[i]) & 0xFF] ^ c >> 8;
                    size -= n;
                }
            return ~c;
        }

        const uint Big = 0xFFFFFFFF;
        internal static List<(PhoneFile f, byte[] name)> Names(List<PhoneFile> files)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var list = new List<(PhoneFile, byte[])>();
            foreach (var f in files)
            {
                string n = f.Name, stem = Path.GetFileNameWithoutExtension(n), ext = Path.GetExtension(n);
                for (int i = 2; !used.Add(n); i++) n = stem + " (" + i + ")" + ext;
                list.Add((f, Encoding.UTF8.GetBytes(n)));
            }
            return list;
        }

        public static bool Send(PhoneServer from, Stream s, bool headOnly, Action begin, Action end)
        {
            var list = Names(from.Files.Where(f => File.Exists(f.Path)).ToList());
            foreach (var (f, _) in list) f.Size = new FileInfo(f.Path).Length;
            // every size is known beforehand, so the phone can show how far it is
            long at = 0, total = 0; var where = new List<long>();
            foreach (var (f, n) in list) { where.Add(at); at += 30 + n.Length + (f.Size >= Big ? 20 : 0) + f.Size; }
            long dir = at, dirSize = list.Select((x, i) => 46L + x.name.Length + (x.f.Size >= Big || where[i] >= Big ? 28 : 0)).Sum();
            bool wide = dir >= Big || list.Count >= 0xFFFF || dirSize >= Big;
            total = dir + dirSize + (wide ? 76 : 0) + 22;
            PhoneServer.Head(s, 200, "application/zip", total, "Content-Disposition: " + PhoneServer.Named(true, "From my PC.zip") + "\r\n");
            if (headOnly) return true;
            begin();
            try
            {
                var sums = new uint[list.Count];
                // the check sum stands before each file: worked out a step ahead of the sending
                Task<uint> Next(int i) => i < list.Count ? Task.Run(() => Sum(list[i].f.Path, list[i].f.Size, () => from.Closed)) : null;
                var ahead = Next(0); var buf = new byte[1 << 20];
                for (int i = 0; i < list.Count; i++)
                {
                    var (f, name) = list[i];
                    sums[i] = ahead.GetAwaiter().GetResult(); ahead = Next(i + 1);
                    ahead?.ContinueWith(t => { var seen = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    bool big = f.Size >= Big;
                    Write(s, w =>
                    {
                        w.Write(0x04034b50u); w.Write((ushort)(big ? 45 : 20)); w.Write((ushort)0x800); w.Write((ushort)0); Date(w, f.Path); w.Write(sums[i]);
                        w.Write(big ? Big : (uint)f.Size); w.Write(big ? Big : (uint)f.Size); w.Write((ushort)name.Length); w.Write((ushort)(big ? 20 : 0)); w.Write(name);
                        if (big) { w.Write((ushort)1); w.Write((ushort)16); w.Write(f.Size); w.Write(f.Size); }
                    });
                    from.Now = f; f.Touched = true;
                    using (var file = PhoneServer.OpenRead(f.Path))
                        for (long done = 0; done < f.Size;)
                        {
                            int n = file.Read(buf, 0, (int)Math.Min(buf.Length, f.Size - done));
                            if (n <= 0) return false;
                            s.Write(buf, 0, n); f.Sent(done, done + n); done += n; Interlocked.Add(ref from.Moved, n);
                        }
                }
                Write(s, w =>
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        var (f, name) = list[i]; bool big = f.Size >= Big || where[i] >= Big;
                        w.Write(0x02014b50u); w.Write((ushort)45); w.Write((ushort)(big ? 45 : 20)); w.Write((ushort)0x800); w.Write((ushort)0); Date(w, f.Path); w.Write(sums[i]);
                        w.Write(big ? Big : (uint)f.Size); w.Write(big ? Big : (uint)f.Size); w.Write((ushort)name.Length); w.Write((ushort)(big ? 28 : 0)); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)0); w.Write(0u);
                        w.Write(big ? Big : (uint)where[i]); w.Write(name);
                        if (big) { w.Write((ushort)1); w.Write((ushort)24); w.Write(f.Size); w.Write(f.Size); w.Write(where[i]); }
                    }
                    if (wide)
                    {
                        w.Write(0x06064b50u); w.Write(44L); w.Write((ushort)45); w.Write((ushort)45); w.Write(0u); w.Write(0u); w.Write((long)list.Count); w.Write((long)list.Count); w.Write(dirSize); w.Write(dir);
                        w.Write(0x07064b50u); w.Write(0u); w.Write(dir + dirSize); w.Write(1u);
                    }
                    ushort count = (ushort)Math.Min(0xFFFF, list.Count);
                    w.Write(0x06054b50u); w.Write((ushort)0); w.Write((ushort)0); w.Write(count); w.Write(count); w.Write(wide ? Big : (uint)dirSize); w.Write(wide ? Big : (uint)dir); w.Write((ushort)0);
                });
                return true;
            }
            finally { end(); }
        }
        static void Write(Stream s, Action<BinaryWriter> fill) { var ms = new MemoryStream(); using (var w = new BinaryWriter(ms)) { fill(w); w.Flush(); s.Write(ms.GetBuffer(), 0, (int)ms.Length); } }
        static void Date(BinaryWriter w, string path)
        {
            var d = File.GetLastWriteTime(path); if (d.Year < 1980 || d.Year > 2107) d = new DateTime(1980, 1, 1);
            w.Write((ushort)(d.Hour << 11 | d.Minute << 5 | d.Second / 2)); w.Write((ushort)(d.Year - 1980 << 9 | d.Month << 5 | d.Day));
        }
    }
}
