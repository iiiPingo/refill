using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Refill;

// quick look: a pane inside the window. Every file here is made up.
static partial class Test
{
    static readonly Color LookOrange = Color.FromArgb(240, 120, 20);

    // a picture with an orange middle and blue edges
    static string MakePicture(string path, int w, int h, ImageFormat f)
    {
        using (var b = new Bitmap(w, h, PixelFormat.Format24bppRgb))
        {
            using (var g = Graphics.FromImage(b)) { g.Clear(Color.RoyalBlue); using (var br = new SolidBrush(LookOrange)) g.FillRectangle(br, w / 5, h / 5, w * 3 / 5, h * 3 / 5); }
            b.Save(path, f);
        }
        return path;
    }

    // a GIF of plain colours, one a frame, 10 a second (GDI+ can't write a moving one)
    static string MakeGif(string path, int w, int h, params Color[] frames)
    {
        using (var o = new BinaryWriter(File.Create(path)))
        {
            void Short(int v) => o.Write((ushort)v);
            o.Write(Encoding.ASCII.GetBytes("GIF89a")); Short(w); Short(h); o.Write((byte)0xF6); o.Write((byte)0); o.Write((byte)0);
            for (int i = 0; i < 128; i++) { var c = i < frames.Length ? frames[i] : Color.Black; o.Write(c.R); o.Write(c.G); o.Write(c.B); }
            o.Write(new byte[] { 0x21, 0xFF, 11 }); o.Write(Encoding.ASCII.GetBytes("NETSCAPE2.0")); o.Write(new byte[] { 3, 1, 0, 0, 0 });
            for (int f = 0; f < frames.Length; f++)
            {
                o.Write(new byte[] { 0x21, 0xF9, 4, 4 }); Short(10); o.Write((byte)0); o.Write((byte)0);
                o.Write((byte)0x2C); Short(0); Short(0); Short(w); Short(h); o.Write((byte)0);
                o.Write((byte)7);
                var data = new List<byte>();
                for (int i = 0; i < w * h; i++) { if (i % 100 == 0) data.Add(128); data.Add((byte)f); }   // starting over before the codes grow keeps each one a byte
                data.Add(129);
                for (int i = 0; i < data.Count; i += 255) { var part = data.Skip(i).Take(255).ToArray(); o.Write((byte)part.Length); o.Write(part); }
                o.Write((byte)0);
            }
            o.Write((byte)0x3B);
        }
        return path;
    }

    // a PDF of a few pages, an orange block on each
    static string MakePdf(string path, int pages, string draw = "0.94 0.47 0.08 rg 60 60 480 720 re f")
    {
        var parts = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Count " + pages + " /Kids [" + string.Join(" ", Enumerable.Range(0, pages).Select(i => 3 + 2 * i + " 0 R")) + "] >>" };
        for (int i = 0; i < pages; i++)
        {
            parts.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 840] /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> /Contents " + (4 + 2 * i) + " 0 R >>");
            parts.Add("<< /Length " + draw.Length + " >>\nstream\n" + draw + "\nendstream");
        }
        var sb = new StringBuilder("%PDF-1.4\n"); var at = new List<int>();
        for (int i = 0; i < parts.Count; i++) { at.Add(sb.Length); sb.Append(i + 1).Append(" 0 obj\n").Append(parts[i]).Append("\nendobj\n"); }
        int x = sb.Length;
        sb.Append("xref\n0 ").Append(parts.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (int a in at) sb.Append(a.ToString("0000000000")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size ").Append(parts.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(x).Append("\n%%EOF\n");
        File.WriteAllText(path, sb.ToString(), Encoding.ASCII);
        return path;
    }

    static bool Till(Func<bool> yes, int ms = 6000)
    {
        var sw = Stopwatch.StartNew();
        while (!yes()) { if (sw.ElapsedMilliseconds > ms) return false; Pump(10); }
        return true;
    }
    static bool LookNear(Color a, Color b, int by = 40) => Math.Abs(a.R - b.R) <= by && Math.Abs(a.G - b.G) <= by && Math.Abs(a.B - b.B) <= by;

    static void QuickLookTests()
    {
        string d = Path.Combine(root, "look"); Directory.CreateDirectory(d);
        string jpg = MakePicture(Path.Combine(d, "a.jpg"), 1600, 900, ImageFormat.Jpeg), png = MakePicture(Path.Combine(d, "b.png"), 500, 900, ImageFormat.Png);
        string gif = MakeGif(Path.Combine(d, "c.gif"), 160, 90, LookOrange, Color.Lime, Color.Red);
        string txt = Path.Combine(d, "d.txt"); File.WriteAllText(txt, "first line\r\n" + new string('w', 3000) + "\r\nlast line");
        string broken = Path.Combine(d, "e.jpg"); File.WriteAllText(broken, "not a picture");
        string odd = Path.Combine(d, "f.xyz"); File.WriteAllBytes(odd, new byte[] { 1, 0, 2, 0, 3 });
        string plainOdd = Path.Combine(d, "g.words"); File.WriteAllText(plainOdd, "only words");
        var acts = new List<string>();
        using (var host = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ClientSize = new Size(1200, 800) })
        {
            host.Show();
            QuickLookView q = null; bool closed = false;
            QuickLookView Open(QuickLookRequest r, float scale = 1f)
            {
                if (q != null) { host.Controls.Remove(q); q.Dispose(); }
                closed = false;
                q = new QuickLookView(r, new ConvertOptions(), scale, (v, a, p) => acts.Add(v + "|" + a + "|" + Path.GetFileName(p))) { Bounds = host.ClientRectangle, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
                q.Closed += () => closed = true;
                host.Controls.Add(q); q.BringToFront(); q.Open();
                return q;
            }
            QuickLookRequest Ask(params string[] files) { var r = new QuickLookRequest(); r.Files.AddRange(files); return r; }
            LookPicture Pic() => q.ViewsForTest.OfType<LookPicture>().FirstOrDefault();
            Color Middle(Control c) { using (var b = new Bitmap(c.Width, c.Height)) { c.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); return b.GetPixel(b.Width / 2, b.Height / 2); } }

            // the window stands off the screen, where Windows paints nothing: each look draws it
            bool Sharp(Control c) { if (!(c is LookPicture p) || !p.HasPicture) return false; Middle(p); return p.SharpMs >= 0; }

            // ---- the menu's names, in the menu's order
            Open(Ask(jpg, png, gif, txt));
            Check(q.ButtonsForTest.SequenceEqual(new[] { "Open", "Copy", "Cut", "Rename", "Delete file", "Move to", "Star", "Copy text" }), "quick look: the same actions as the menu, in its order", string.Join(",", q.ButtonsForTest));

            // ---- never an empty pane where the picture should be
            Check(Till(() => Sharp(Pic())) && LookNear(Middle(Pic()), LookOrange), "quick look: the picture is really there", Pic() == null ? "no view" : "shown after " + Pic().SharpMs + " ms, middle " + Middle(Pic()));
            Check(q.InfoForTest.StartsWith("1600 × 900 · ") && q.InfoForTest.EndsWith("1 of 4"), "and its size, date and place in the list are told", q.InfoForTest);
            bool free = true; try { using (File.Open(jpg, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } } catch { free = false; }
            Check(free, "and the file is not held while it is shown");

            // ---- the arrows
            q.HandleKey(System.Windows.Forms.Keys.Right, false);
            Check(q.NameForTest == "b.png" && Till(() => Sharp(Pic())) && LookNear(Middle(Pic()), LookOrange), "quick look: Right shows the next one", q.NameForTest);
            q.HandleKey(System.Windows.Forms.Keys.Left, false); q.HandleKey(System.Windows.Forms.Keys.Left, false);
            Check(q.NameForTest == "d.txt", "and Left from the first goes round to the last", q.NameForTest);
            var words = q.ViewsForTest.OfType<LookText>().First();
            Check(Till(() => words.LinesForTest.Count > 3) && words.LinesForTest[0] == "first line" && words.LinesForTest.Last() == "last line" && words.LinesForTest.All(l => l.Length < 400), "a text file shows its words, long lines wrapped", words.LinesForTest.Count + " lines");
            for (int i = 0; i < 40; i++) q.HandleKey(System.Windows.Forms.Keys.Right, true);
            Check(q.NameForTest == "d.txt" && Till(() => words.IsDisposed), "quick look: a held arrow runs through the list without tripping", q.NameForTest);
            q.HandleKey(System.Windows.Forms.Keys.Left, false);
            Check(Till(() => Sharp(Pic()) && Pic().FramesForTest > 4), "quick look: a GIF moves", Pic()?.FramesForTest + " frames");

            // ---- the small preview first
            var with = Ask(jpg); with.Thumb = p => { var b = new Bitmap(116, 65); using (var g = Graphics.FromImage(b)) g.Clear(Color.Lime); return b; };
            Open(with);
            Check(Pic().HasPicture, "quick look: the Gallery's small preview is there at once");
            Middle(Pic()); double first = Pic().FirstMs;
            Check(first >= 0 && Pic().SharpMs < 0 && Till(() => Sharp(Pic()) && Pic().SharpMs > first) && LookNear(Middle(Pic()), LookOrange), "and the full picture takes its place", first + " then " + Pic().SharpMs + " ms");

            // ---- what can't be shown says so
            Open(Ask(broken));
            Check(Till(() => q.ViewsForTest.OfType<LookCard>().Any()) && q.ViewsForTest.OfType<LookCard>().First().WhyForTest != null && q.ButtonsForTest.First() == "Open", "quick look: a broken picture says so and can still be opened");
            Open(Ask(odd)); Pump(200);
            Check(q.ViewsForTest.Single() is LookCard, "an unknown file gets a card");
            Open(Ask(plainOdd));
            Check(Till(() => q.ViewsForTest.OfType<LookText>().Any(v => v.LinesForTest.Contains("only words"))), "an unknown ending with words in it shows the words");
            Open(Ask(Path.Combine(d, "gone.jpg")));
            Check(Till(() => q.ViewsForTest.OfType<LookCard>().Any(c => c.WhyForTest == "It isn't there any more.")), "a file that went away says so");

            // ---- look only
            var locked = Ask(jpg); locked.MayChange = p => false; Open(locked);
            Check(q.ButtonsForTest.SequenceEqual(new[] { "Open", "Copy", "Delete file", "Star", "Copy text" }), "quick look: look only has no Cut, Rename or Move", string.Join(",", q.ButtonsForTest));

            // ---- two side by side
            var two = Ask(jpg, png); two.Compare = true; Open(two);
            var both = q.ViewsForTest;
            Check(both.Count == 2 && both[0].Right < both[1].Left && both[0].Top == both[1].Top && both[0].Width == both[1].Width && !q.ButtonsForTest.Any(), "quick look: two files stand side by side");
            Check(Till(() => both.All(Sharp)) && both.All(v => LookNear(Middle(v), LookOrange)), "and both are shown");

            // ---- keys and actions; the file is free the moment it closes
            Open(Ask(jpg, png)); Till(() => Sharp(Pic()));
            q.HandleKey(System.Windows.Forms.Keys.Space, true);
            Check(!closed, "quick look: the Space still held from opening it doesn't close it");
            q.HandleKey(System.Windows.Forms.Keys.F2, false);
            Check(closed && acts.LastOrDefault() == "rename||a.jpg", "F2 closes it and asks for the new name", acts.LastOrDefault());
            string moved = Path.Combine(d, "moved.jpg"); bool went = true; try { File.Move(jpg, moved); File.Move(moved, jpg); } catch { went = false; }
            Check(went, "and the file can be moved straight away");
            Open(Ask(jpg)); q.HandleKey(System.Windows.Forms.Keys.Space, false);
            Check(closed, "Space closes it");

            // ---- the pane at every size: nothing over anything
            foreach (var (size, scale) in new[] { (new Size(1200, 800), 1f), (new Size(975, 650), 1f), (new Size(1460, 975), 1.5f) })
            {
                host.ClientSize = size;
                var r = Ask(jpg, txt); r.Converter = true; Open(r, scale); Pump(30);
                var rects = q.RectsForTest.ToList(); var view = q.ViewsForTest.Single().Bounds;
                Check(q.PanelForTest.Contains(view) && rects.All(b => q.PanelForTest.Contains(b) && !b.IntersectsWith(view)) && rects.All(a => rects.Count(b => b.IntersectsWith(a)) == 1) && view.Height > size.Height / 3,
                    "quick look: picture and buttons have room of their own at " + size.Width + " × " + size.Height + ", " + scale * 100 + "%", view + " " + string.Join(" ", rects));
            }

            // ---- a video plays on the same pane, with the actions on its own bar
            string clip = Path.Combine(d, "look.mp4"); File.Copy(Fixture("clip.mp4"), clip, true);
            host.ClientSize = new Size(1200, 800);
            Open(Ask(clip)); Pump(100);
            var pl = q.PlayerForTest;
            Check(pl != null && pl.Bare && !q.RectsForTest.Any() && q.NameForTest == "look.mp4" && q.PanelForTest.Contains(pl.Bounds), "quick look: a video plays on the pane under its name");
            Check(pl != null && pl.Actions.Select(a => a.Name).SequenceEqual(new[] { "Open", "Copy", "Cut", "Rename", "Delete file", "Move to", "Star" }), "with the menu's actions on its bar", string.Join(",", pl.Actions.Select(a => a.Name)));
            var bar = pl.BarForTest;
            Check(Environment.OSVersion.Platform != PlatformID.Win32NT || !bar.IsEmpty && bar.Bottom < pl.Height && bar.Left > 0 && bar.Right < pl.Width, "and the bar floats over its bottom", bar.ToString());
            host.ClientSize = new Size(700, 480); Pump(60);
            var keys = pl.BarButtonsForTest.ToArray();
            Check(keys.Contains("play") && keys.Contains("full") && (keys.Contains("more") || keys.Count(k => k.StartsWith("act")) == pl.Actions.Count), "in a small window every action is still reachable", string.Join(",", keys));
            q.HandleKey(System.Windows.Forms.Keys.Escape, false);
            bool let = true; try { File.Delete(clip); } catch { let = false; }
            Check(closed && let, "Esc closes it and lets go of the video");
            host.Controls.Remove(q); q.Dispose();
        }
    }

    // on the glass: the pixels the window shows, not only what the controls think (Windows only; from the live glass test)
    static void QuickLookOnGlass(MainWindow w)
    {
        string d = Path.Combine(root, "look-glass"); Directory.CreateDirectory(d);
        var made = new[] { MakePicture(Path.Combine(d, "a.jpg"), 2400, 1350, ImageFormat.Jpeg), MakePicture(Path.Combine(d, "b.png"), 1200, 900, ImageFormat.Png), MakeGif(Path.Combine(d, "c.gif"), 320, 180, LookOrange, Color.FromArgb(230, 130, 30)), MakePdf(Path.Combine(d, "d.pdf"), 3) };
        Color Middle(Control c)
        {
            var at = w.PointToClient(c.PointToScreen(new Point(c.Width / 2, c.Height / 2)));
            using (var b = GlassUi.Of(w)?.Shot()) return b == null ? Color.Empty : b.GetPixel(at.X, at.Y);
        }
        var req = new QuickLookRequest(); req.Files.AddRange(made);
        w.OpenLookForTest(req);
        foreach (var f in made)
        {
            var v = w.LookViewForTest.ViewsForTest.Single();
            var sw = Stopwatch.StartNew(); Color seen = Color.Empty;
            bool there = Till(() => (v is LookPicture lp ? lp.SharpMs >= 0 : !(v is LookPages pages) || pages.ShowsForTest) && LookNear(seen = Middle(v), LookOrange, 55), f.EndsWith("pdf") ? 40000 : 6000);
            Check(there, "glass: quick look shows " + Path.GetFileName(f) + ", never an empty pane", "middle " + seen + " after " + sw.ElapsedMilliseconds + " ms");
            Console.WriteLine("        " + Path.GetFileName(f) + ": " + (v is LookPicture p ? p.FirstMs.ToString("0") + " ms to a picture, " + p.SharpMs.ToString("0") + " to the sharp one" : sw.ElapsedMilliseconds + " ms"));
            w.LookViewForTest.Step(1);
        }
        // a dark document, light words on a full black page: as it is, never a white sheet; and light words on no background say so
        const string words = " 1 1 1 rg BT /F1 40 Tf 80 600 Td (Hardest first) Tj ET";
        var night = MakePdf(Path.Combine(d, "dark.pdf"), 6, "0.05 0.05 0.07 rg 0 0 600 840 re f" + words); var ghost = MakePdf(Path.Combine(d, "white words.pdf"), 1, words.Trim());
        foreach (var f in new[] { night, ghost })
        {
            var one = new QuickLookRequest(); one.Files.Add(f); w.OpenLookForTest(one);
            var v = (LookPages)w.LookViewForTest.ViewsForTest.Single();
            Till(() => v.FirstMs >= 0, 40000); Pump(200);
            var mid = Middle(v);
            Console.WriteLine("        " + Path.GetFileName(f) + ": first page after " + v.FirstMs.ToString("0") + " ms");
            if (f == night)
            {
                Check(LookNear(mid, Color.FromArgb(13, 13, 18), 25), "glass: a dark PDF looks as it is, not white", mid.ToString());
                Till(() => v.PagesForTest == 6, 20000);
                for (int i = 0; i < 12; i++) { w.LookViewForTest.HandleKey(System.Windows.Forms.Keys.PageDown, false); Pump(120); }
                Pump(500); mid = Middle(v);
                Check(v.PagesForTest == 6 && LookNear(mid, Color.FromArgb(13, 13, 18), 25), "glass: and its last page is there too after scrolling down", v.PagesForTest + " pages, " + mid);
            }
            else Check(v.EmptyForTest != null, "glass: a page with nothing to see on it says so", mid.ToString());
        }
        LookZoomOnGlass(w, d);
        w.LookViewForTest.HandleKey(System.Windows.Forms.Keys.Space, false); Pump(200);
        Check(w.LookViewForTest == null, "glass: and Space takes the pane away");
    }
}
