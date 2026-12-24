using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // One line of a text box as Windows itself lays it out (Uniscribe, which the edit control uses), so the letters the glass
    // draws, the marked part, the caret and the letter a click lands on all come from one measure. Any other way of measuring
    // comes out a few pixels wider or narrower, and Arabic runs the other way.
    sealed class EditLine
    {
        static readonly ConditionalWeakTable<TextBoxBase, EditLine> last = new ConditionalWeakTable<TextBoxBase, EditLine>();
        readonly string text;
        readonly IntPtr font;
        readonly int[] near, far;   // where each letter starts and ends; in Arabic the end is left of the start
        public readonly int Width, Height;

        public static EditLine Of(TextBoxBase box, string text)
        {
            var hf = SendMessage(box.Handle, 0x31, IntPtr.Zero, IntPtr.Zero);   // WM_GETFONT: the very font the control has
            if (last.TryGetValue(box, out var had))
            {
                if (had.text == text && had.font == hf) return had;
                last.Remove(box);
            }
            var l = new EditLine(text, hf);
            last.Add(box, l);
            return l;
        }

        EditLine(string text, IntPtr font)
        {
            this.text = text; this.font = font; near = new int[text.Length]; far = new int[text.Length];
            int w = 0, h = 0;
            On(1, 1, (dc, _) =>
            {
                h = GetTextMetrics(dc, out var tm) ? tm.Height : 0;
                With(dc, ssa =>
                {
                    for (int i = 0; i < text.Length; i++) { ScriptStringCPtoX(ssa, i, false, out near[i]); ScriptStringCPtoX(ssa, i, true, out far[i]); }
                    var size = ScriptString_pSize(ssa);
                    if (size != IntPtr.Zero) w = Marshal.ReadInt32(size);
                });
            });
            Width = w; Height = h;
        }

        // where the line starts in the text box, from where Windows has the first letter (left of the box once it has scrolled)
        public int From(TextBoxBase box) => text.Length == 0 ? 0 : box.GetPositionFromCharIndex(0).X - near[0];

        // the marked letters as pieces from left to right: one, or a few where Arabic and Latin letters meet
        public List<(int l, int r)> Marked(int at, int count)
        {
            var bits = new List<(int l, int r)>();
            foreach (var b in Enumerable.Range(at, Math.Max(0, Math.Min(count, text.Length - at))).Select(i => (l: Math.Min(near[i], far[i]), r: Math.Max(near[i], far[i]))).Where(b => b.r > b.l).OrderBy(b => b.l))
            {
                if (bits.Count > 0 && b.l <= bits[bits.Count - 1].r + 1) bits[bits.Count - 1] = (bits[bits.Count - 1].l, Math.Max(bits[bits.Count - 1].r, b.r));
                else bits.Add(b);
            }
            return bits;
        }

        // the letters, white on black, for the part of the line that shows
        public Bitmap Letters(int from, int w, int h)
        {
            Bitmap b = null;
            On(w, h, (dc, bmp) =>
            {
                SetTextColor(dc, 0xFFFFFF); SetBkMode(dc, 1);
                With(dc, ssa => ScriptStringOut(ssa, from, 0, 0, IntPtr.Zero, 0, 0, false));
                GdiFlush();
                b = Image.FromHbitmap(bmp);
            });
            return b;
        }

        // the height of a line in this font as a text box has it (its caret is as tall)
        static readonly Dictionary<(string, float, FontStyle), int> tall = new Dictionary<(string, float, FontStyle), int>();
        public static int LineHeight(Font f)
        {
            var key = (f.Name, f.SizeInPoints, f.Style);
            lock (tall) if (tall.TryGetValue(key, out int had)) return had;
            int h = f.Height;
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                var hf = f.ToHfont(); var dc = CreateCompatibleDC(IntPtr.Zero); var old = SelectObject(dc, hf);
                if (GetTextMetrics(dc, out var tm)) h = tm.Height;
                SelectObject(dc, old); DeleteDC(dc); DeleteObject(hf);
            }
            lock (tall) tall[key] = h;
            return h;
        }

        void On(int w, int h, Action<IntPtr, IntPtr> draw)
        {
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero), bmp = IntPtr.Zero, oldB = IntPtr.Zero, oldF = IntPtr.Zero;
            try
            {
                using (var b = new Bitmap(w, h, PixelFormat.Format32bppRgb)) bmp = b.GetHbitmap(Color.Black);
                oldB = SelectObject(dc, bmp); oldF = SelectObject(dc, font);
                draw(dc, bmp);
            }
            finally { if (oldF != IntPtr.Zero) SelectObject(dc, oldF); if (oldB != IntPtr.Zero) SelectObject(dc, oldB); DeleteDC(dc); if (bmp != IntPtr.Zero) DeleteObject(bmp); }
        }

        void With(IntPtr dc, Action<IntPtr> use)
        {
            if (text.Length == 0) return;
            IntPtr ssa = IntPtr.Zero;
            // fMergeNeutralItems: a dot or a dash stays with the word beside it, so the two are fitted to each other ("W.")
            int control = 1 << 24;
            // SSA_GLYPHS | SSA_FALLBACK | SSA_LINK: letters the font doesn't have come from another one, as in the control
            if (ScriptStringAnalyse(dc, text, text.Length, text.Length * 3 / 2 + 16, -1, 0x80 | 0x20 | 0x1000, 0, ref control, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref ssa) != 0) return;
            try { use(ssa); } finally { ScriptStringFree(ref ssa); }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct TM { public int Height, Ascent, Descent, Internal, External, Ave, Max, Weight, Overhang, AspectX, AspectY; public char First, Last, Default, Break; public byte Italic, Under, Struck, Pitch, Charset; }
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern bool GetTextMetrics(IntPtr dc, out TM tm);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr dc, int c);
        [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] static extern bool GdiFlush();
        [DllImport("usp10.dll", CharSet = CharSet.Unicode)] static extern int ScriptStringAnalyse(IntPtr dc, string s, int len, int glyphs, int charset, int flags, int width, ref int control, IntPtr state, IntPtr dx, IntPtr tab, IntPtr inClass, ref IntPtr ssa);
        [DllImport("usp10.dll")] static extern int ScriptStringCPtoX(IntPtr ssa, int at, bool trailing, out int x);
        [DllImport("usp10.dll")] static extern int ScriptStringOut(IntPtr ssa, int x, int y, int options, IntPtr rect, int selMin, int selMax, bool disabled);
        [DllImport("usp10.dll")] static extern IntPtr ScriptString_pSize(IntPtr ssa);
        [DllImport("usp10.dll")] static extern int ScriptStringFree(ref IntPtr ssa);
    }
}
