using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// quick look: closer with the wheel, and words picked and copied. Made-up files; the words are given, nothing is really read
static partial class Test
{
    static void LookZoomTests()
    {
        string d = Path.Combine(root, "lookzoom"); Directory.CreateDirectory(d);
        string big = MakePicture(Path.Combine(d, "big.png"), 4000, 2000, ImageFormat.Png), gif = MakeGif(Path.Combine(d, "g.gif"), 160, 90, LookOrange, Color.Lime);
        string txt = Path.Combine(d, "t.txt"); File.WriteAllText(txt, "alpha beta gamma\r\n" + string.Join(" ", Enumerable.Range(0, 400).Select(i => "word" + i)) + "\r\n\tlast line\r\n" + string.Join("\r\n", Enumerable.Range(0, 300).Select(i => "row " + i)));
        string pdf = MakePdf(Path.Combine(d, "p.pdf"), 2);
        int reads = 0; var wasRead = Ocr.Override; int wasAfter = QuickLookView.ReadAfter; bool wasOff = Anim.Off;
        // two lines: "Hello big world" near the top, "second line" under it
        Ocr.Override = (path, lang) =>
        {
            reads++; var p = new OcrPage { Width = 1000, Height = 500 };
            OcrLine Line(float y, params string[] w) { var l = new OcrLine(); for (int i = 0; i < w.Length; i++) l.Words.Add(new OcrWord { Text = w[i], X = 100 + i * 200, Y = y, W = 150, H = 40 }); return l; }
            p.Lines.Add(Line(100, "Hello", "big", "world")); p.Lines.Add(Line(200, "second", "line")); return p;
        };
        try
        {
            Anim.Off = true; QuickLookView.ReadAfter = 0;
            using (var host = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ClientSize = new Size(1200, 800) })
            {
                host.Show();
                QuickLookView q = null; bool closed = false;
                void Open(bool compare, params string[] files)
                {
                    if (q != null) { host.Controls.Remove(q); q.Dispose(); }
                    closed = false; var r = new QuickLookRequest { Compare = compare }; r.Files.AddRange(files);
                    q = new QuickLookView(r, new ConvertOptions(), 1f, (v, a, p) => { }) { Bounds = host.ClientRectangle };
                    q.Closed += () => closed = true; host.Controls.Add(q); q.Open();
                }
                LookPicture Pic() => q.ViewsForTest.OfType<LookPicture>().First();
                MouseEventArgs At(Control v, float x, float y, int delta = 0, int clicks = 1) => new MouseEventArgs(MouseButtons.Left, clicks, v.Left + (int)x, v.Top + (int)y, delta);
                void Draw(Control c) { using (var b = new Bitmap(c.Width, c.Height)) c.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); }
                PointF Word(LookPicture p, float x, float y) { var r = p.PlaceForTest; return new PointF(r.X + x / 1000 * r.Width, r.Y + y / 500 * r.Height); }

                // ---- a picture: the spot under the mouse stays, it gets sharper, and it can't be pulled off the pane
                Open(false, big); Till(() => !Pic().DotsForTest.IsEmpty && !Pic().Full.IsEmpty); var pic = Pic(); Draw(pic);
                var fit = pic.PlaceForTest; int dots = pic.DotsForTest.Width;
                float mx = fit.X + fit.Width * .25f, my = fit.Y + fit.Height * .75f;
                for (int i = 0; i < 6; i++) Raise(q, "OnMouseWheel", At(pic, mx, my, 120));
                var near = pic.PlaceForTest;
                Check(near.Width > fit.Width * 3 && Math.Abs((mx - near.X) / near.Width - (mx - fit.X) / fit.Width) < .003 && Math.Abs((my - near.Y) / near.Height - .75f) < .003, "zoom: the wheel brings the picture closer, at the mouse", fit + " -> " + near);
                Check(q.InfoForTest.Contains("%"), "zoom: and how close is told", q.InfoForTest);
                Check(Till(() => pic.DotsForTest.Width > dots * 1.5), "zoom: then it is drawn sharper", dots + " -> " + pic.DotsForTest.Width);
                Raise(q, "OnMouseDown", At(pic, 300, 300)); Raise(q, "OnMouseMove", At(pic, 340, 320)); Raise(q, "OnMouseUp", At(pic, 340, 320));
                Check(Math.Abs(pic.PlaceForTest.X - near.X - 40) < 1 && Math.Abs(pic.PlaceForTest.Y - near.Y - 20) < 1, "zoom: a drag moves it", near + " -> " + pic.PlaceForTest);
                Raise(q, "OnMouseDown", At(pic, 300, 300)); Raise(q, "OnMouseMove", At(pic, 9000, 9000)); Raise(q, "OnMouseUp", At(pic, 9000, 9000));
                Check(Math.Abs(pic.PlaceForTest.X) < 1 && Math.Abs(pic.PlaceForTest.Y) < 1, "zoom: never past its edge", pic.PlaceForTest.ToString());
                for (int i = 0; i < 60; i++) Raise(q, "OnMouseWheel", At(pic, 10, 10, 120));
                Check(pic.PlaceForTest.Width <= 4000 * 8.1f && pic.DotsForTest.Width <= 8192, "zoom: there is a closest", pic.PlaceForTest.Width + ", " + pic.DotsForTest);
                for (int i = 0; i < 80; i++) Raise(q, "OnMouseWheel", At(pic, 10, 10, -120));
                Check(pic.PlaceForTest == fit && !q.InfoForTest.Contains("%"), "zoom: and back to how it opened", pic.PlaceForTest + " " + fit);
                Raise(q, "OnMouseDown", At(pic, mx, my, 0, 2)); Raise(q, "OnMouseUp", At(pic, mx, my));
                Check(Math.Abs(pic.PlaceForTest.Width - 4000) < 2, "zoom: a double click shows it at its own size", pic.PlaceForTest.ToString());
                q.HandleKey(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.D0, false); bool back = pic.PlaceForTest == fit; q.HandleKey(System.Windows.Forms.Keys.Oemplus, false);
                Check(back && pic.ZoomForTest > 1.2f && !closed, "zoom: + and Ctrl+0 do it too", pic.ZoomForTest.ToString());
                for (int i = 0; i < 40; i++) Raise(q, "OnMouseWheel", At(pic, mx, my, 12));
                Check(pic.ZoomForTest > 2, "zoom: a touchpad's small steps count", pic.ZoomForTest.ToString());

                Open(false, gif); Till(() => Pic().FramesForTest > 0); Draw(Pic()); Raise(q, "OnMouseWheel", At(Pic(), 400, 300, 360)); int f0 = Pic().FramesForTest;
                Check(Pic().ZoomForTest > 1.5f && Till(() => { Draw(Pic()); return Pic().FramesForTest > f0 + 3; }), "zoom: a GIF goes on moving close up");
                Open(true, big, gif); Till(() => q.ViewsForTest.OfType<LookPicture>().All(p => p.HasPicture)); Raise(q, "OnMouseWheel", At(Pic(), 200, 200, 240));
                Check(q.ViewsForTest.OfType<LookPicture>().All(p => p.ZoomForTest > 1.4f), "zoom: two side by side come closer together");

                // ---- words on a picture
                QuickLookView.ReadAfter = 50; Open(false, big); pic = Pic();
                Check(Till(() => pic.Words.Any) && reads == 1 && q.InfoForTest.Contains("drag over words"), "words: a picture he stays on has its words read", reads + " " + q.InfoForTest);
                Draw(pic); var a = Word(pic, 350, 120); var b2 = Word(pic, 180, 220);
                Raise(q, "OnMouseDown", At(pic, a.X, a.Y)); bool none = pic.Picked == null; Raise(q, "OnMouseMove", At(pic, b2.X, b2.Y)); Raise(q, "OnMouseUp", At(pic, b2.X, b2.Y));
                Check(none && pic.Picked == "big world\r\nsecond", "words: a drag picks from one word to another", pic.Picked);
                Raise(q, "OnMouseWheel", At(pic, 300, 300, 240)); b2 = Word(pic, 180, 220);
                Check(pic.Picked == "big world\r\nsecond" && pic.OverWord(Point.Round(b2)), "words: they stay where they are close up");
                q.HandleKey(System.Windows.Forms.Keys.Escape, false); bool open = !closed && pic.Picked == null;
                Check(open, "words: Esc lets go of them first");
                a = Word(pic, 150, 120); Raise(q, "OnMouseDown", At(pic, a.X, a.Y, 0, 2)); Raise(q, "OnMouseUp", At(pic, a.X, a.Y));
                Check(pic.Picked == "Hello", "words: a double click picks one", pic.Picked);
                q.HandleKey(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.A, false);
                Check(pic.Picked == "Hello big world\r\nsecond line" && reads == 1, "words: Ctrl+A picks all, read only once", pic.Picked);
                Check(Free(big), "words: and the file isn't held");
                QuickLookView.ReadAfter = 0; Open(false, big, gif); Till(() => Pic().HasPicture); pic = Pic();
                q.HandleKey(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.A, false);
                Check(Till(() => pic.Picked != null), "words: Ctrl+A before they are read waits for them");

                // ---- a text file
                Open(false, txt); var t = q.ViewsForTest.OfType<LookText>().First(); Till(() => t.LinesForTest.Count > 3); Pump(30);
                MouseEventArgs In(int x, int y, int clicks = 1) => new MouseEventArgs(MouseButtons.Left, clicks, x, y, 0);
                float size = t.LetterForTest; int lh() => (int)Math.Ceiling(LineOf(t) * 1.12f);
                Raise(t, "OnMouseDown", In(18, 16)); Raise(t, "OnMouseMove", In(5000, 16)); Raise(t, "OnMouseUp", In(5000, 16));
                Check(t.Picked == "alpha beta gamma", "text: a drag picks the letters it passes", t.Picked);
                Raise(t, "OnMouseDown", In(18, 16)); Raise(t, "OnMouseMove", In(5000, 14 + lh() * 2 + 4)); Raise(t, "OnMouseUp", In(5000, 40));
                Check(t.Picked != null && t.Picked.StartsWith("alpha beta gamma\r\nword0 word1 ") && t.Picked.Count(c => c == '\n') == 1, "text: a line that only wraps on screen is copied as one", t.Picked?.Length + " letters");
                string had = t.Picked; int linesWere = t.LinesForTest.Count;
                q.HandleKey(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Oemplus, false); q.HandleKey(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Oemplus, false); q.HandleKey(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Oemplus, false);
                Check(t.LetterForTest > size * 1.3f && t.LinesForTest.Count > linesWere && t.Picked == had, "text: bigger letters wrap anew and the same words stay picked", size + " -> " + t.LetterForTest);
                for (int i = 0; i < 400; i++) t.Wheel(110, Point.Empty, false);
                Raise(t, "OnMouseDown", In(18 + (int)(t.LetterForTest * .55f * 8), 18, 2));
                Check(t.Picked == "beta", "text: a double click picks a word", t.Picked);
                q.HandleKey(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.A, false);
                Check(t.Picked != null && t.Picked.EndsWith("row 299") && t.Picked.Contains("    last line"), "text: Ctrl+A picks everything");
                Draw(t);

                // ---- a PDF (its pages are drawn by Windows' own reader)
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                {
                    QuickLookView.ReadAfter = 50; Open(false, pdf); var book = q.ViewsForTest.OfType<LookPages>().First();
                    if (!Till(() => book.PagesForTest == 2 && book.Words.Any, 40000)) { Check(false, "pdf: its pages come and their words are read", book.PagesForTest + " pages"); return; }
                    var page = book.PageForTest(0);
                    Point On(float x, float y) { var r = book.PageForTest(0); return new Point(r.X + (int)(x / 1000 * r.Width), r.Y + (int)(y / 500 * r.Height)); }
                    var s1 = On(150, 120); var s2 = On(600, 120);
                    Raise(book, "OnMouseDown", In(s1.X, s1.Y)); Raise(book, "OnMouseMove", In(s2.X, s2.Y)); Raise(book, "OnMouseUp", In(s2.X, s2.Y));
                    Check(book.Picked == "Hello big world", "pdf: words are picked off a page", book.Picked);
                    int dotsWere = book.DotsForTest(0); var hold = new Point(page.X + page.Width / 3, 300); float fy = (hold.Y - page.Y) / (float)page.Height;
                    book.Wheel(960, hold, true); var closer = book.PageForTest(0);
                    Check(closer.Width > page.Width * 3 && Math.Abs((hold.X - closer.X) / (float)closer.Width - 1 / 3f) < .01 && Math.Abs((hold.Y - closer.Y) / (float)closer.Height - fy) < .01, "pdf: Ctrl + scroll brings it closer, at the mouse", page + " -> " + closer);
                    Draw(book); Check(Till(() => { Draw(book); return book.DotsForTest(0) > dotsWere * 1.5; }, 30000), "pdf: and the page is drawn again finer", dotsWere + " -> " + book.DotsForTest(0));
                    int top = book.PageForTest(0).Y; book.Wheel(-120, hold, false); Check(Till(() => book.PageForTest(0).Y < top), "pdf: the plain wheel still scrolls");
                }
                host.Controls.Remove(q); q.Dispose();
            }
        }
        finally { Ocr.Override = wasRead; QuickLookView.ReadAfter = wasAfter; Anim.Off = wasOff; }
    }

    // on the glass, with Windows' own reading of the words. REFILL_LOOKSHOTS: a folder that gets a picture of each
    static void LookZoomOnGlass(MainWindow w, string d)
    {
        string to = Environment.GetEnvironmentVariable("REFILL_LOOKSHOTS");
        void Save(string name) { if (string.IsNullOrEmpty(to)) return; Directory.CreateDirectory(to); using (var b = GlassUi.Of(w)?.Shot()) b?.Save(Path.Combine(to, name + ".png"), ImageFormat.Png); }
        Color Dot(Control c, int x, int y) { var at = w.PointToClient(c.PointToScreen(new Point(x, y))); using (var b = GlassUi.Of(w)?.Shot()) return b == null || at.X < 0 || at.Y < 0 || at.X >= b.Width || at.Y >= b.Height ? Color.Empty : b.GetPixel(at.X, at.Y); }
        string sign = Path.Combine(d, "sign.png"), notes = Path.Combine(d, "notes.txt"), pdf = MakePdf(Path.Combine(d, "letter.pdf"), 2, "0 0 0 rg BT /F1 36 Tf 60 720 Td (Dear reader, this is page) Tj 0 -60 Td (The second line of words) Tj ET");
        using (var b = new Bitmap(1600, 900))
        {
            using (var g = Graphics.FromImage(b)) using (var f = new Font("Segoe UI", 60, GraphicsUnit.Pixel)) { g.Clear(Color.White); g.DrawString("The quick brown fox", f, Brushes.Black, 200, 200); g.DrawString("jumps over the lazy dog", f, Brushes.Black, 200, 340); }
            b.Save(sign, ImageFormat.Png);
        }
        File.WriteAllText(notes, "A short note to pick words from.\r\n\r\n" + string.Join("\r\n", Enumerable.Range(1, 60).Select(i => "Line " + i + " has a few plain words in it.")));
        int after = QuickLookView.ReadAfter; QuickLookView.ReadAfter = 100;
        try
        {
            void Show(string f) { var r = new QuickLookRequest(); r.Files.Add(f); w.OpenLookForTest(r); }
            Show(sign); var q = w.LookViewForTest; var pic = q.ViewsForTest.OfType<LookPicture>().Single();
            Check(Till(() => pic.Words.Any, 30000), "glass: the words on a picture are read");
            q.HandleKey(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.A, false); Pump(200); Save("picture-all");
            string said = pic.Picked ?? "";
            Check(said.Contains("quick brown fox") && said.Contains("lazy dog"), "glass: and Ctrl+A picks them", said);
            var at = new Point(pic.Left + pic.Width / 3, pic.Top + pic.Height / 3);
            for (int i = 0; i < 5; i++) { Raise(q, "OnMouseWheel", new MouseEventArgs(MouseButtons.None, 0, at.X, at.Y, 120)); Pump(30); }
            Pump(900); Save("picture-close");
            Check(pic.ZoomForTest > 2.5f && LookNear(Dot(pic, 3, pic.Height - 3), Color.White), "glass: close up it fills its place and stays inside it", pic.ZoomForTest + " " + Dot(pic, 3, pic.Height - 3));

            Show(notes); q = w.LookViewForTest; var text = q.ViewsForTest.OfType<LookText>().Single(); Till(() => text.LinesForTest.Count > 3); Pump(200);
            // how far the first line's letters really go
            int ink = 0; using (var b = GlassUi.Of(w).Shot()) { var o = w.PointToClient(text.PointToScreen(Point.Empty)); for (int x = 18; x < text.Width - 20; x++) for (int y = 16; y < 28; y++) if (b.GetPixel(o.X + x, o.Y + y).GetBrightness() > .4) ink = x; }
            var was = Dot(text, 24, 17);
            Raise(text, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 18, 20, 0)); Raise(text, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 1, 200, 90, 0)); Raise(text, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 200, 90, 0));
            Pump(250); Save("text"); var lit = Dot(text, 24, 17);
            Check(text.Picked != null && !LookNear(was, lit, 12) && LookNear(Dot(text, ink - 3, 17), lit, 12) && LookNear(Dot(text, ink + 8, 17), was, 12), "glass: picked letters light up, as far as they go", was + " -> " + lit);

            Show(pdf); q = w.LookViewForTest; var book = q.ViewsForTest.OfType<LookPages>().Single();
            Check(Till(() => book.Words.Any, 40000), "glass: the words on a PDF's pages are read");
            q.HandleKey(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.A, false); Pump(300); Save("pdf");
            Check((book.Picked ?? "").Contains("second line of words"), "glass: and can be picked", book.Picked);
            book.Wheel(480, new Point(book.Width / 2, 60), true); Pump(3500); Save("pdf-close");
            Check(book.ZoomForTest > 2, "glass: a PDF comes closer", book.ZoomForTest.ToString());
        }
        finally { QuickLookView.ReadAfter = after; }
    }

    static float LineOf(LookText t) { using (var f = new Font("Consolas", t.LetterForTest, GraphicsUnit.Pixel)) return f.GetHeight(96); }
    static bool Free(string path) { try { using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) return true; } catch { return false; } }
}
