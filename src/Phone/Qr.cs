using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Text;

namespace Refill
{
    // A small QR code maker: plain bytes, medium error correction, up to 213 characters (sizes 1 to 10). Written for Refill from the standard's tables.
    sealed class Qr
    {
        public readonly int Size;
        public readonly bool[,] Dark;      // [row, column]
        readonly bool[,] kept;             // squares the pattern itself needs: no data, no mask

        // per size: all bytes, check bytes in a block, blocks, and where the small squares sit
        static readonly int[][] Sizes =
        {
            null, new[] { 26, 10, 1 }, new[] { 44, 16, 1, 6, 18 }, new[] { 70, 26, 1, 6, 22 }, new[] { 100, 18, 2, 6, 26 }, new[] { 134, 24, 2, 6, 30 },
            new[] { 172, 16, 4, 6, 34 }, new[] { 196, 18, 4, 6, 22, 38 }, new[] { 242, 22, 4, 6, 24, 42 }, new[] { 292, 22, 5, 6, 26, 46 }, new[] { 346, 26, 5, 6, 28, 50 },
        };

        static readonly byte[] exp = new byte[512], log = new byte[256];
        static Qr()
        {
            int x = 1;
            for (int i = 0; i < 255; i++) { exp[i] = exp[i + 255] = (byte)x; log[x] = (byte)i; x <<= 1; if (x > 255) x ^= 0x11D; }
        }
        static byte Times(int a, int b) => a == 0 || b == 0 ? (byte)0 : exp[log[a] + log[b]];

        static byte[] Check(byte[] data, int n)
        {
            var gen = new byte[] { 1 };   // the product of (x + 2^i), highest power first
            for (int i = 0; i < n; i++)
            {
                var next = new byte[gen.Length + 1];
                for (int j = 0; j < gen.Length; j++) { next[j] ^= gen[j]; next[j + 1] ^= Times(gen[j], exp[i]); }
                gen = next;
            }
            var work = new byte[data.Length + n];
            data.CopyTo(work, 0);
            for (int i = 0; i < data.Length; i++)
                if (work[i] != 0) { int f = work[i]; for (int j = 0; j < gen.Length; j++) work[i + j] ^= Times(gen[j], f); }
            return work.Skip(data.Length).ToArray();
        }

        public Qr(string text)
        {
            var words = Encoding.UTF8.GetBytes(text ?? "");
            int v = 1;
            while (v < Sizes.Length && Room(v) * 8 < 4 + Count(v) + words.Length * 8) v++;
            if (v == Sizes.Length) throw new ArgumentException("too long for a QR code");
            Size = 17 + 4 * v; Dark = new bool[Size, Size]; kept = new bool[Size, Size];

            // the bytes: what kind, how many, the text, then filling
            var data = new byte[Room(v)]; int at = 0;
            void Put(int value, int bits) { for (int i = bits - 1; i >= 0; i--, at++) if ((value >> i & 1) != 0) data[at / 8] |= (byte)(128 >> at % 8); }
            Put(4, 4); Put(words.Length, Count(v));
            foreach (var b in words) Put(b, 8);
            bool first = true;
            for (int i = (Math.Min(data.Length * 8, at + 4) + 7) / 8; i < data.Length; i++, first = !first) data[i] = (byte)(first ? 0xEC : 0x11);

            // cut into blocks (the later ones may be a byte longer), each with its check bytes, then dealt out one byte at a time
            int blocks = Sizes[v][2], small = data.Length / blocks, longer = data.Length % blocks, from = 0;
            var part = new byte[blocks][]; var check = new byte[blocks][];
            for (int i = 0; i < blocks; i++) { int n = small + (i >= blocks - longer ? 1 : 0); part[i] = data.Skip(from).Take(n).ToArray(); from += n; check[i] = Check(part[i], Sizes[v][1]); }
            var all = Enumerable.Range(0, small + 1).SelectMany(i => part.Where(p => i < p.Length).Select(p => p[i]))
                .Concat(Enumerable.Range(0, Sizes[v][1]).SelectMany(i => check.Select(c => c[i]))).ToArray();

            Frame(v);
            Lay(all);
            int best = 0, least = int.MaxValue;
            for (int m = 0; m < 8; m++) { Mask(m); Format(m); int bad = Bad(); if (bad < least) { least = bad; best = m; } Mask(m); }
            Mask(best); Format(best);
        }
        static int Room(int v) => Sizes[v][0] - Sizes[v][1] * Sizes[v][2];
        static int Count(int v) => v < 10 ? 8 : 16;

        void Set(int row, int col, bool dark) { if (row < 0 || col < 0 || row >= Size || col >= Size) return; Dark[row, col] = dark; kept[row, col] = true; }

        void Frame(int v)
        {
            for (int i = 0; i < Size; i++) { Set(6, i, i % 2 == 0); Set(i, 6, i % 2 == 0); }
            foreach (var (r, c) in new[] { (3, 3), (3, Size - 4), (Size - 4, 3) })
                for (int y = -4; y <= 4; y++) for (int x = -4; x <= 4; x++) { int d = Math.Max(Math.Abs(x), Math.Abs(y)); Set(r + y, c + x, d < 2 || d == 3); }
            var mid = Sizes[v].Skip(3).ToArray();
            foreach (int r in mid)
                foreach (int c in mid)
                    if (!(r == 6 && c == 6 || r == 6 && c == mid.Last() || r == mid.Last() && c == 6))
                        for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++) Set(r + y, c + x, Math.Max(Math.Abs(x), Math.Abs(y)) != 1);
            Format(0);
            if (v < 7) return;
            int bits = v << 12 | Rest(v << 12, 0x1F25, 12);
            for (int i = 0; i < 18; i++) { bool on = (bits >> i & 1) != 0; Set(i / 3, Size - 11 + i % 3, on); Set(Size - 11 + i % 3, i / 3, on); }
        }

        static int Rest(int value, int by, int n) { for (int i = 30; i >= n; i--) if ((value >> i & 1) != 0) value ^= by << i - n; return value; }

        // which mask was used, written twice (medium correction is 00)
        void Format(int mask)
        {
            int bits = (mask << 10 | Rest(mask << 10, 0x537, 10)) ^ 0x5412;
            for (int i = 0; i < 15; i++)
            {
                bool on = (bits >> i & 1) != 0;
                if (i < 8) { Set(i < 6 ? i : i + 1, 8, on); Set(8, Size - 1 - i, on); }
                else { Set(8, i == 8 ? 7 : 14 - i, on); Set(Size - 15 + i, 8, on); }
            }
            Set(Size - 8, 8, true);
        }

        void Lay(byte[] all)
        {
            int at = 0; bool up = true;
            for (int col = Size - 1; col > 0; col -= 2, up = !up)
            {
                if (col == 6) col--;
                for (int i = 0; i < Size; i++)
                    for (int c = col; c > col - 2; c--)
                    {
                        int row = up ? Size - 1 - i : i;
                        if (kept[row, c]) continue;
                        if (at < all.Length * 8) Dark[row, c] = (all[at / 8] >> 7 - at % 8 & 1) != 0;
                        at++;
                    }
            }
        }

        void Mask(int m)
        {
            for (int r = 0; r < Size; r++)
                for (int c = 0; c < Size; c++)
                {
                    if (kept[r, c]) continue;
                    int p = r * c;
                    bool flip = m == 0 ? (r + c) % 2 == 0 : m == 1 ? r % 2 == 0 : m == 2 ? c % 3 == 0 : m == 3 ? (r + c) % 3 == 0 : m == 4 ? (r / 2 + c / 3) % 2 == 0
                        : m == 5 ? p % 2 + p % 3 == 0 : m == 6 ? (p % 2 + p % 3) % 2 == 0 : ((r + c) % 2 + p % 3) % 2 == 0;
                    if (flip) Dark[r, c] = !Dark[r, c];
                }
        }

        // how hard it would be to read: long runs, solid squares, shapes like a corner, too dark or too light
        int Bad()
        {
            int bad = 0, dark = 0;
            for (int way = 0; way < 2; way++)
                for (int a = 0; a < Size; a++)
                {
                    int run = 0, last = 0; bool was = false;
                    for (int b = 0; b < Size; b++)
                    {
                        bool on = way == 0 ? Dark[a, b] : Dark[b, a];
                        if (way == 0 && on) dark++;
                        if (b > 0 && on == was) run++; else run = 1;
                        was = on;
                        if (run == 5) bad += 3; else if (run > 5) bad++;
                        last = (last << 1 | (on ? 1 : 0)) & 0x7FF;
                        if (b >= 10 && (last == 0x5D0 || last == 0x05D)) bad += 40;
                    }
                }
            for (int r = 1; r < Size; r++) for (int c = 1; c < Size; c++) if (Dark[r, c] == Dark[r - 1, c] && Dark[r, c] == Dark[r, c - 1] && Dark[r, c] == Dark[r - 1, c - 1]) bad += 3;
            return bad + Math.Abs(dark * 20 / (Size * Size) - 10) * 10;
        }

        // black on a white card with the empty edge a camera needs. Whole pixels only: a blurred square reads badly
        public void Draw(Graphics g, Rectangle card, float radius)
        {
            var smooth = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Fill(g, card, Color.White, radius);
            int px = Math.Max(1, Math.Min(card.Width, card.Height) / (Size + 7)), x0 = card.X + (card.Width - px * Size) / 2, y0 = card.Y + (card.Height - px * Size) / 2;
            g.SmoothingMode = SmoothingMode.None;
            for (int r = 0; r < Size; r++)
                for (int c = 0; c < Size; c++)
                {
                    int n = 0; while (c + n < Size && Dark[r, c + n]) n++;
                    if (n > 0) { Theme.Fill(g, new RectangleF(x0 + c * px, y0 + r * px, n * px, px), Color.Black, 0); c += n; }
                }
            g.SmoothingMode = smooth;
        }
    }
}
