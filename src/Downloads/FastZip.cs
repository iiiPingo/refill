using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // Unpacks an ordinary zip on many threads: 7-Zip, tar and the rest write one file at a time, and with many small files
    // nearly all of the time goes to an antivirus looking at each new one.
    // Only ordinary: Read gives null for anything with a link, a password, another packing method, a name Windows would
    // change, two entries that touch, or a list that doesn't add up. Those go to 7-Zip or tar, which know the odd cases.
    // Every file must come out at exactly the size and checksum the zip gives, or the whole attempt counts as failed.
    sealed class FastZip : FastArchive
    {
        string path;
        Func<Stream> open;             // a new reader over the whole zip
        long listAt;
        public long ListAt => listAt;

        // the zip's list, or null when it isn't an ordinary one
        public static FastZip Read(string path)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return null;
            return Read(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16), path);
        }

        // the same for one that is held open already, in one piece or several (see Shrink)
        public static FastZip Read(Func<Stream> open, string path)
        {
            try { return new FastZip { open = open, path = path }.Load(); }
            catch (Exception hid) { Log.Hidden(hid); return null; }
        }

        static byte[] Bytes(Stream s, long at, int count)
        {
            var b = new byte[count];
            s.Position = at;
            for (int n = 0, r; n < count; n += r) if ((r = s.Read(b, n, count - n)) == 0) throw new EndOfStreamException();
            return b;
        }

        FastZip Load()
        {
            using (var f = open())
            {
                long length = f.Length;
                if (length < 22) return null;
                int tail = (int)Math.Min(length, 22 + 65535);
                var b = Bytes(f, length - tail, tail);
                int e = tail - 22;
                while (e >= 0 && !(BitConverter.ToUInt32(b, e) == 0x06054b50 && e + 22 + BitConverter.ToUInt16(b, e + 20) == tail)) e--;
                if (e < 0) return null;
                long end = length - tail + e;
                if (BitConverter.ToUInt32(b, e + 4) != 0) return null;   // more than one disk
                long count = BitConverter.ToUInt16(b, e + 10), size = BitConverter.ToUInt32(b, e + 12);
                listAt = BitConverter.ToUInt32(b, e + 16);
                if (count != BitConverter.ToUInt16(b, e + 8)) return null;
                if (count == 0xFFFF || size == 0xFFFFFFFF || listAt == 0xFFFFFFFF)
                {
                    if (end < 20) return null;
                    var l = Bytes(f, end - 20, 20);
                    if (BitConverter.ToUInt32(l, 0) != 0x07064b50) return null;
                    long at = BitConverter.ToInt64(l, 8);
                    if (at < 0 || at > end - 76) return null;
                    var z = Bytes(f, at, 56);
                    if (BitConverter.ToUInt32(z, 0) != 0x06064b50 || BitConverter.ToInt64(z, 16) != 0 || BitConverter.ToInt64(z, 24) != BitConverter.ToInt64(z, 32)) return null;
                    count = BitConverter.ToInt64(z, 32); size = BitConverter.ToInt64(z, 40); listAt = BitConverter.ToInt64(z, 48);
                    end = at;
                }
                // the list ends where the end record starts, with nothing between or before that isn't accounted for
                if (size < 0 || size > 512 << 20 || listAt < 0 || listAt + size != end || count < 0 || count > size / 46) return null;
                var c = Bytes(f, listAt, (int)size);
                int p = 0;
                for (long i = 0; i < count; i++) { var x = One(c, ref p); if (x == null) return null; Entries.Add(x); }
                if (p != c.Length) return null;
            }
            return AddsUp() ? this : null;
        }

        static readonly UTF8Encoding Strict = new UTF8Encoding(false, true);

        static Entry One(byte[] c, ref int p)
        {
            if (p + 46 > c.Length || BitConverter.ToUInt32(c, p) != 0x02014b50) return null;
            int host = c[p + 5], flags = BitConverter.ToUInt16(c, p + 8), method = BitConverter.ToUInt16(c, p + 10);
            int nameLen = BitConverter.ToUInt16(c, p + 28), extraLen = BitConverter.ToUInt16(c, p + 30), noteLen = BitConverter.ToUInt16(c, p + 32);
            uint ext = BitConverter.ToUInt32(c, p + 38);
            int next = p + 46 + nameLen + extraLen + noteLen;
            if (next > c.Length || (flags & ~0x080E) != 0 || method != 0 && method != 8 || BitConverter.ToUInt16(c, p + 34) != 0) return null;
            if (host != 0 && host != 3 && host != 10 && host != 11) return null;
            uint type = host == 3 ? ext >> 28 : 0;
            if (type != 0 && type != 8 && type != 4 || (ext & 0x400) != 0 && host != 3) return null;   // a link, a device
            var e = new Entry { Crc = BitConverter.ToUInt32(c, p + 16), Packed = BitConverter.ToUInt32(c, p + 20), Size = BitConverter.ToUInt32(c, p + 24), At = BitConverter.ToUInt32(c, p + 42), Deflated = method == 8 };
            int n0 = p + 46;
            if ((flags & 0x800) == 0) for (int i = n0; i < n0 + nameLen; i++) if (c[i] >= 0x80) return null;   // which code page? 7-Zip knows better
            string name = Strict.GetString(c, n0, nameLen);
            e.Folder = name.EndsWith("/");
            e.Name = e.Folder ? name.Substring(0, name.Length - 1) : name;
            if (!PlainName(e.Name) || type == 4 != e.Folder && type != 0 || e.Folder && (e.Size != 0 || e.Packed > 2)) return null;

            int time = BitConverter.ToUInt16(c, p + 12), date = BitConverter.ToUInt16(c, p + 14);
            try { e.When = new DateTime(1980 + (date >> 9), date >> 5 & 15, date & 31, time >> 11, time >> 5 & 63, (time & 31) * 2, DateTimeKind.Local).ToUniversalTime(); }
            catch (ArgumentException) { }   // no date
            int x = n0 + nameLen, xe = x + extraLen;
            bool needSize = e.Size == 0xFFFFFFFF, needPacked = e.Packed == 0xFFFFFFFF, needAt = e.At == 0xFFFFFFFF;
            while (x + 4 <= xe)
            {
                int id = BitConverter.ToUInt16(c, x), len = BitConverter.ToUInt16(c, x + 2), d = x + 4;
                if (d + len > xe) break;
                if (id == 1)
                {
                    int q = d;
                    if (needSize) { if (q + 8 > d + len) return null; e.Size = BitConverter.ToInt64(c, q); q += 8; needSize = false; }
                    if (needPacked) { if (q + 8 > d + len) return null; e.Packed = BitConverter.ToInt64(c, q); q += 8; needPacked = false; }
                    if (needAt) { if (q + 8 > d + len) return null; e.At = BitConverter.ToInt64(c, q); needAt = false; }
                }
                else if (id == 0x7075) return null;   // another name for it
                else if (id == 0x5455 && len >= 5 && (c[d] & 1) != 0) e.When = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(BitConverter.ToUInt32(c, d + 1));   // read as 7-Zip does, so it holds past 2038
                else if (id == 0x000A && len >= 32 && BitConverter.ToInt32(c, d + 4) == 0x00180001)
                {
                    long ft = BitConverter.ToInt64(c, d + 8);
                    if (ft > 0 && ft < 2650467743990000000) e.When = DateTime.FromFileTimeUtc(ft);
                }
                x = d + len;
            }
            if (needSize || needPacked || needAt || e.Size < 0 || e.Packed < 0 || e.At < 0 || !e.Deflated && e.Size != e.Packed) return null;
            if (host != 3) e.Attributes = (FileAttributes)(ext & 0x7);   // read-only, hidden, system
            p = next;
            return e;
        }

        // no name twice (a and A are one to Windows), no file that is also a folder, and no two entries sharing bytes
        bool AddsUp()
        {
            if (!NamesAddUp()) return false;
            var ordered = Entries.OrderBy(x => x.At).ToList();
            long free = 0;
            for (int i = 0; i < ordered.Count; i++)
            {
                var e = ordered[i];
                int nameBytes = Strict.GetByteCount(e.Name) + (e.Folder ? 1 : 0);
                if (e.At < free || e.Packed > listAt || e.At > listAt - 30 - nameBytes - e.Packed) return false;
                free = e.At + 30 + nameBytes + e.Packed;
                e.Limit = i + 1 < ordered.Count ? ordered[i + 1].At : listAt;
            }
            return true;
        }

        // everything into dir (new and empty), each file with the mark. False when one thing wasn't right: nothing in dir can
        // be trusted then. stop is asked a few times a second, from any thread
        public override bool Extract(string dir, byte[] mark, Func<bool> stop, ArchiveProgress progress)
        {
            var to = MakeFolders(dir);
            bool spins = Spins(path) || Spins(dir);   // a hard disk is quicker with one thing at a time, in the zip's own order
            if (!Each(spins, stop, progress, (from, e, buffer, halt, wrote) => File1(from, e, to(e.Name), mark, buffer, halt, wrote))) return false;
            DateFolders(to);
            return true;
        }

        // every file read and checked, nothing written: each local header has to agree with the list, and the data with both
        // only: just these; at: how far the progress already is
        public bool Test(Func<bool> stop, ArchiveProgress progress, Func<Entry, bool> only = null, long at = 0) => Each(Spins(path), stop, progress, Check1, only, at);

        // one file read and checked, nothing written
        public bool Check(Stream from, Entry e, byte[] buffer)
        {
            try { return Check1(from, e, buffer, () => false, n => { }); }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        // one file out, flushed to the disk
        public bool TakeOut(Stream from, Entry e, string to, byte[] mark, byte[] buffer, Func<bool> halt, Action<int> wrote) => File1(from, e, to, mark, buffer, halt, wrote, true);

        delegate bool One1(Stream from, Entry e, byte[] buffer, Func<bool> halt, Action<int> wrote);

        // does that to every file, several at once
        bool Each(bool spins, Func<bool> stop, ArchiveProgress progress, One1 one, Func<Entry, bool> only = null, long at = 0)
        {
            var todo = Entries.Where(e => !e.Folder && (only == null || only(e))).ToList();
            todo = spins ? todo.OrderBy(e => e.At).ToList() : todo.OrderByDescending(e => e.Size).ToList();   // the longest first, so none is left for last
            int workers = Math.Min(todo.Count, spins ? 1 : Math.Max(2, Math.Min(Workers, Environment.ProcessorCount)));
            int taken = -1; bool bad = false; long done = at;
            int asked = Environment.TickCount;
            bool Halt()
            {
                if (Volatile.Read(ref bad)) return true;
                int was = Volatile.Read(ref asked), now = Environment.TickCount;
                if (now - was < 200 || Interlocked.CompareExchange(ref asked, now, was) != was) return false;
                if (stop != null && stop()) Volatile.Write(ref bad, true);
                return bad;
            }
            void Work()
            {
                try
                {
                    using (var from = open())
                    {
                        var buffer = new byte[1 << 18];
                        for (int i; !Halt() && (i = Interlocked.Increment(ref taken)) < todo.Count;)
                        {
                            var e = todo[i];
                            progress.Current = e.Name;
                            if (!one(from, e, buffer, Halt, n => progress.At(Interlocked.Add(ref done, n)))) { Volatile.Write(ref bad, true); return; }
                        }
                    }
                }
                catch (Exception ex) { Log.Write("fast unzip: " + ex.Message); Volatile.Write(ref bad, true); }
            }
            if (stop != null && stop()) return false;
            var all = new List<Task>();
            for (int i = 0; i < workers; i++) all.Add(Task.Factory.StartNew(Work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
            Task.WaitAll(all.ToArray());
            return !bad;
        }

        bool File1(Stream from, Entry e, string to, byte[] mark, byte[] buffer, Func<bool> halt, Action<int> wrote, bool flush = false)
        {
            var head = Bytes(from, e.At, 30);
            if (BitConverter.ToUInt32(head, 0) != 0x04034b50) return false;
            long at = e.At + 30 + BitConverter.ToUInt16(head, 26) + BitConverter.ToUInt16(head, 28);
            if (at + e.Packed > e.Limit) return false;
            from.Position = at;
            return Write(e, to, mark, into =>
            {
                var part = new Slice(from, e.Packed);
                using (var data = e.Deflated ? new DeflateStream(part, CompressionMode.Decompress, true) : (Stream)part)
                    return e.Size > 8 << 20 ? Big(data, into, e, halt, wrote) : Small(data, into, e, buffer, halt, wrote);
            }, flush);
        }

        bool Check1(Stream from, Entry e, byte[] buffer, Func<bool> halt, Action<int> wrote)
        {
            var head = Bytes(from, e.At, 30);
            if (BitConverter.ToUInt32(head, 0) != 0x04034b50 || BitConverter.ToUInt16(head, 8) != (e.Deflated ? 8 : 0)) return false;
            int flags = BitConverter.ToUInt16(head, 6), nameLen = BitConverter.ToUInt16(head, 26);
            if (Strict.GetString(Bytes(from, e.At + 30, nameLen)) != e.Name) return false;
            if ((flags & 8) == 0)   // sizes and checksum are written here too (FFFFFFFF: in the large-file field instead)
            {
                uint packed = BitConverter.ToUInt32(head, 18), size = BitConverter.ToUInt32(head, 22);
                if (BitConverter.ToUInt32(head, 14) != e.Crc || packed != 0xFFFFFFFF && packed != e.Packed || size != 0xFFFFFFFF && size != e.Size) return false;
            }
            long at = e.At + 30 + nameLen + BitConverter.ToUInt16(head, 28);
            if (at + e.Packed > e.Limit) return false;
            from.Position = at;
            var part = new Slice(from, e.Packed);
            using (var data = e.Deflated ? new DeflateStream(part, CompressionMode.Decompress, true) : (Stream)part)
                return e.Size > 8 << 20 ? Big(data, Stream.Null, e, halt, wrote) : Small(data, Stream.Null, e, buffer, halt, wrote);
        }

        static bool Small(Stream data, Stream into, Entry e, byte[] buffer, Func<bool> halt, Action<int> wrote)
        {
            uint crc = 0; long got = 0;
            for (int n; (n = data.Read(buffer, 0, buffer.Length)) > 0;)
            {
                if ((got += n) > e.Size || halt()) return false;
                crc = Crc.Add(crc, buffer, n);
                into.Write(buffer, 0, n);
                wrote(n);
            }
            return got == e.Size && crc == e.Crc;
        }

        // one thread unpacks while another checks and writes
        static bool Big(Stream data, Stream into, Entry e, Func<bool> halt, Action<int> wrote)
        {
            const int Piece = 1 << 20;
            using (var full = new System.Collections.Concurrent.BlockingCollection<(byte[] b, int n)>(4))
            using (var empty = new System.Collections.Concurrent.BlockingCollection<byte[]>())
            {
                for (int i = 0; i < 6; i++) empty.Add(new byte[Piece]);
                uint crc = 0; bool failed = false;
                var writer = Task.Factory.StartNew(() =>
                {
                    foreach (var x in full.GetConsumingEnumerable())
                    {
                        if (!failed)
                            try { crc = Crc.Add(crc, x.b, x.n); into.Write(x.b, 0, x.n); wrote(x.n); }
                            catch (Exception ex) { Log.Write("fast unzip: " + ex.Message); Volatile.Write(ref failed, true); }
                        empty.Add(x.b);   // always given back, so the other side never waits for ever
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                long got = 0; bool ok = true;
                try
                {
                    while (ok)
                    {
                        var b = empty.Take();
                        int n = 0;
                        for (int r; n < Piece && (r = data.Read(b, n, Piece - n)) > 0;) n += r;
                        if (n == 0) break;
                        ok = (got += n) <= e.Size && !Volatile.Read(ref failed) && !halt();
                        if (ok) full.Add((b, n));
                    }
                }
                finally { full.CompleteAdding(); writer.Wait(); }
                return ok && !failed && got == e.Size && crc == e.Crc;
            }
        }

        // the packed bytes of one entry and nothing after them
        sealed class Slice : Stream
        {
            readonly Stream s; long left;
            public Slice(Stream s, long length) { this.s = s; left = length; }
            public override int Read(byte[] b, int o, int n) { n = s.Read(b, o, (int)Math.Min(n, left)); left -= n; return n; }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long o, SeekOrigin w) => throw new NotSupportedException();
            public override void SetLength(long v) => throw new NotSupportedException();
            public override void Write(byte[] b, int o, int n) => throw new NotSupportedException();
        }

    }
}
