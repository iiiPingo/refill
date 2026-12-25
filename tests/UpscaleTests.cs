using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using Refill;
using ToolStripMenuItemAlias = System.Windows.Forms.ToolStripMenuItem;

static partial class Test
{
    // With REFILL_UPSCALER set to the real engine's exe: the pictures in REFILL_UPSCALE_IN, for real, into REFILL_UPSCALE_OUT
    static void UpscaleReal()
    {
        string exe = Environment.GetEnvironmentVariable("REFILL_UPSCALER"), from = Environment.GetEnvironmentVariable("REFILL_UPSCALE_IN"), to = Environment.GetEnvironmentVariable("REFILL_UPSCALE_OUT");
        if (string.IsNullOrEmpty(exe)) { Console.WriteLine("  (no real engine given)"); return; }
        Upscale.ExeForTest = exe;
        Directory.CreateDirectory(to);
        try
        {
            foreach (var f in Directory.GetFiles(from))
                using (var b = ImageIo.Load(f))
                {
                    Console.WriteLine("  " + Path.GetFileName(f) + " " + b.Width + "x" + b.Height + " drawn " + Upscale.LooksDrawn(b));
                    foreach (UpSize z in Enum.GetValues(typeof(UpSize)))
                    {
                        string only = Environment.GetEnvironmentVariable("REFILL_UPSCALE_SIZE");
                        if (only == "none" || only != null && only != Upscale.Name(z)) continue;
                        string copy = Path.Combine(to, Path.GetFileName(f)); File.Copy(f, copy, true);
                        var hash = File.ReadAllBytes(copy); var w = System.Diagnostics.Stopwatch.StartNew(); int steps = 0; double last = -1; bool back = false;
                        try
                        {
                            string made = Upscale.File_(copy, z, UpStyle.Auto, p => { steps++; if (p < last - 1e-6) back = true; last = p; }, CancellationToken.None);
                            Console.WriteLine("    " + Path.GetFileName(made) + " " + w.Elapsed.TotalSeconds.ToString("0.0") + " s, " + steps + " steps to " + last.ToString("0.00"));
                            using (var m = ImageIo.Load(made)) Check(m.Size == Upscale.Target(b.Size, z) && Upscale.SameColours(b, m) && !back, "upscale for real: " + Path.GetFileName(made));
                        }
                        catch (Exception ex) { Check(false, "upscale for real: " + Path.GetFileName(f) + " " + Upscale.Name(z), Upscale.Explain(ex)); }
                        Check(hash.SequenceEqual(File.ReadAllBytes(copy)), "upscale for real: the original is as it was");
                        File.Delete(copy);
                    }
                }
        }
        finally { Upscale.ExeForTest = null; }
    }

    // ---------------------------------------------------------------- with a made-up engine
    static int upRuns; static List<string> upArgs = new List<string>();
    static Proc.Result FakeUp(string args, string mode)
    {
        lock (upArgs) upArgs.Add(args);
        const string cards = "[0 Intel(R) UHD Graphics]  queueC=0\n[1 NVIDIA GeForce RTX 4070 Laptop GPU]  queueC=2\n";
        if (args.Contains("-g 99")) return new Proc.Result { Exit = 255, Err = mode == "novulkan" ? "vkCreateInstance failed -9\n" : cards + "invalid gpu device" };
        upRuns++;
        if (mode == "novulkan") return new Proc.Result { Exit = -1, Err = "vkCreateInstance failed -9\ninvalid gpu device" };
        if (mode == "memory") return new Proc.Result { Exit = 0, Err = cards + "vkAllocateMemory failed -2" };
        var q = System.Text.RegularExpressions.Regex.Matches(args, "\"([^\"]+)\"");
        bool black = mode == "black" || mode == "blackonce" && !args.Contains("-t 64");
        using (var a = new Bitmap(q[0].Groups[1].Value)) using (var b = new Bitmap(a.Width * 4, a.Height * 4, PixelFormat.Format24bppRgb))
        {
            if (!black)
                for (int y = 0; y < b.Height; y++) for (int x = 0; x < b.Width; x++) b.SetPixel(x, y, a.GetPixel(x / 4, y / 4));
            b.Save(q[1].Groups[1].Value, ImageFormat.Png);
        }
        return new Proc.Result { Exit = 0, Err = cards + "0.00%\n50.00%" };
    }
    static void FakeEngine(string mode, Action act)
    {
        var was = Proc.Override; Upscale.ForgetCardForTest(); upRuns = 0; upArgs.Clear();
        Proc.Override = (exe, args) => FakeUp(args, mode); Upscale.ExeForTest = "fake.exe";
        try { act(); } finally { Proc.Override = was; Upscale.ExeForTest = null; Upscale.ForgetCardForTest(); }
    }
    static string UpFail(Action a) { try { a(); return null; } catch (Exception ex) { return Upscale.Explain(ex); } }
    static int UpTemps() => Directory.GetDirectories(Path.GetTempPath(), "Refill-up-*").Length;
    static Bitmap Shades(int w, int h, bool clear)
    {
        var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b))
        {
            if (!clear) using (var l = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(40, 120, 200), Color.FromArgb(230, 180, 60), 30f)) g.FillRectangle(l, 0, 0, w, h);
            else { g.SmoothingMode = SmoothingMode.AntiAlias; g.FillEllipse(Brushes.Crimson, w * .2f, h * .2f, w * .6f, h * .6f); }
        }
        return b;
    }

    static void UpscaleCore()
    {
        // sizes
        Check(Upscale.Target(new Size(1920, 1080), UpSize.Fit4K) == new Size(3840, 2160) && Upscale.Target(new Size(1000, 1000), UpSize.Fit4K) == new Size(3840, 3840)
            && Upscale.Target(new Size(1080, 1920), UpSize.Fit4K) == new Size(2160, 3840) && Upscale.Target(new Size(1600, 1200), UpSize.Fit4K) == new Size(3840, 2880), "upscale: 4K covers the screen, also standing up");
        Check(Upscale.WhyNot(new Size(4000, 3000), UpSize.Fit4K) == "It is already 4K or bigger." && Upscale.WhyNot(new Size(100, 60), UpSize.Fit4K) != null && Upscale.WhyNot(new Size(300, 200), UpSize.Fit4K) == null, "upscale: 4K is off for a picture that is already that big, or far too small");
        Check(Upscale.WhyNot(new Size(6000, 4000), UpSize.Twice) == null && Upscale.WhyNot(new Size(6000, 4000), UpSize.Four) == Upscale.TooBig, "upscale: nothing over 100 megapixels");
        Check(Upscale.PickCard("[0 Intel(R) UHD Graphics] a\n[1 NVIDIA GeForce RTX 4070] b") == 1 && Upscale.PickCard("[0 AMD Radeon(TM) 880M Graphics] a\n[1 AMD Radeon RX 7600M] b") == 1
            && Upscale.PickCard("[0 NVIDIA GeForce RTX 4070 Laptop GPU] a\n[1 AMD Radeon(TM) 880M Graphics] b") == 0 && Upscale.PickCard("") == 0, "upscale: the stronger of two graphics cards");
        using (var smooth = Shades(400, 300, false)) using (var logo = Shades(400, 300, true)) Check(!Upscale.LooksDrawn(smooth) && Upscale.LooksDrawn(logo), "upscale: a logo is a drawing, a soft picture a photo");

        int temps = UpTemps();
        FakeEngine("good", () =>
        {
            using (var a = Shades(200, 120, false)) using (var b = Upscale.Run(a, UpSize.Twice, UpStyle.Photo, null, CancellationToken.None))
            {
                Check(b.Size == new Size(400, 240) && Upscale.SameColours(a, b), "upscale: 2x, the colours stay");
                Check(upArgs.Any(x => x.Contains("-g 1 ") && x.Contains("-s 4") && x.Contains("-n realesrgan-x4plus ")) || upArgs.Any(x => x.Contains("-g 1 ") && x.EndsWith("-n realesrgan-x4plus")), "upscale: always four times in the engine, on the strong card", string.Join("|", upArgs));
            }
            upRuns = 0;
            // over one piece: no seam where they meet
            using (var a = Shades(1500, 40, false)) using (var b = Upscale.Run(a, UpSize.Twice, UpStyle.Drawing, null, CancellationToken.None))
            {
                int worst = 0; for (int x = 1400; x < 1600; x++) worst = Math.Max(worst, Math.Abs(b.GetPixel(x, 40).G - b.GetPixel(x - 1, 40).G));
                Check(upRuns == 2 && worst <= 3 && Upscale.SameColours(a, b), "upscale: a big picture goes through in pieces, without a seam", upRuns + " " + worst);
            }
            using (var a = Shades(200, 200, true)) using (var b = Upscale.Run(a, UpSize.Four, UpStyle.Auto, null, CancellationToken.None))
            {
                var edge = Enumerable.Range(0, 800).Select(x => b.GetPixel(x, 400)).Where(c => c.A > 20).ToList();
                Check(b.GetPixel(2, 2).A == 0 && b.GetPixel(400, 400).A == 255 && edge.All(c => c.R > 200 && c.G < 60), "upscale: a clear PNG stays clear, with no dark edge");
            }
            using (var a = Shades(480, 270, false)) { double last = 0; bool back = false; using (var b = Upscale.Run(a, UpSize.Fit4K, UpStyle.Photo, p => { back |= p < last - 1e-9; last = p; }, CancellationToken.None)) Check(b.Size == new Size(3840, 2160) && upRuns >= 4 && !back && last > .99, "upscale: a small picture gets to 4K in two rounds, the progress only goes up"); }
        });
        using (var a = Shades(120, 90, false))
        {
            FakeEngine("blackonce", () => { using (var b = Upscale.Run(a, UpSize.Twice, UpStyle.Photo, null, CancellationToken.None)) Check(Upscale.SameColours(a, b) && upRuns == 2, "upscale: a black result gets one more try, with small tiles"); });
            FakeEngine("black", () => { string why = UpFail(() => Upscale.Run(a, UpSize.Twice, UpStyle.Photo, null, CancellationToken.None)); Check(why != null && why.Contains("good picture") && upRuns == 2, "upscale: black twice says so", why); });
            FakeEngine("novulkan", () => { string why = UpFail(() => Upscale.Run(a, UpSize.Twice, UpStyle.Photo, null, CancellationToken.None)); Check(why != null && why.Contains("can't run the upscaler"), "upscale: no Vulkan says so", why); });
            FakeEngine("memory", () => { string why = UpFail(() => Upscale.Run(a, UpSize.Twice, UpStyle.Photo, null, CancellationToken.None)); Check(why != null && why.Contains("out of memory"), "upscale: a full graphics card says so", why); });
        }
        Upscale.ExeForTest = @"C:\nothing\up.exe";
        try { using (var a = Shades(60, 40, false)) { string why = UpFail(() => Upscale.Run(a, UpSize.Twice, UpStyle.Photo, null, CancellationToken.None)); Check(why != null && why.Contains("antivirus") && !why.Contains(".exe"), "upscale: an engine that won't start is said in plain words", why); } }
        finally { Upscale.ExeForTest = null; }
        Check(UpTemps() == temps, "upscale: nothing is left in the temp folder");
        Check(EnginePacks.Get("upscale").Sha256.Length == 64 && !new EngineList(1f).Needed().Any(p => p.Id == "upscale"), "upscale: its engine is only fetched when asked for");
    }

    static void UpscaleWindowTests()
    {
        string dir = Path.Combine(root, "upwin"); Directory.CreateDirectory(dir);
        string a = Path.Combine(dir, "beach.jpg"), b = Path.Combine(dir, "logo.png"), gone = Path.Combine(dir, "gone.png");
        using (var x = Shades(120, 90, false)) x.Save(a, ImageFormat.Jpeg);
        using (var x = Shades(120, 90, true)) x.Save(b, ImageFormat.Png);
        var was = File.ReadAllBytes(a); var made = new List<string>(); string undid = null, compared = null;
        var links = new UpscaleWindow.Links { MayPut = d => null, Made = f => { made.AddRange(f); return "batch"; }, Undo = s => undid = s, Compare = (p, q) => compared = Path.GetFileName(p) + "|" + Path.GetFileName(q), Show = p => { } };
        void Wait(Func<bool> till, int ms = 15000) { var w = System.Diagnostics.Stopwatch.StartNew(); while (!till() && w.ElapsedMilliseconds < ms) Pump(30); }
        FakeEngine("good", () =>
        {
            UpscaleWindow.Start(null, new List<string> { a }, UpSize.Twice, UpStyle.Auto, 1f, links);
            var w = UpscaleWindow.Current;
            Check(w.WorkingForTest && w.OtherForTest.Text == "Cancel" && !w.MainForTest.Visible, "upscale window: Cancel while it works");
            Wait(() => !w.WorkingForTest);
            Check(w.SaysForTest.StartsWith("Done / beach (2x).jpg") && File.Exists(Path.Combine(dir, "beach (2x).jpg")) && was.SequenceEqual(File.ReadAllBytes(a)), "upscale window: the copy is beside the original, which is as it was", w.SaysForTest);
            w.PressForTest(true);
            Check(compared == "beach.jpg|beach (2x).jpg" && UpscaleWindow.Current == null, "upscale window: Compare shows both", compared);

            made.Clear();
            UpscaleWindow.Start(null, new List<string> { a, gone, b }, UpSize.Four, UpStyle.Auto, 1f, links); w = UpscaleWindow.Current;
            Wait(() => !w.WorkingForTest);
            Check(made.Count == 2 && w.SaysForTest.Contains("2 of 3 are done") && w.SaysForTest.Contains("gone.png") && w.SaysForTest.Contains("isn't there"), "upscale window: one that fails doesn't stop the others", w.SaysForTest);
            using (var x = Shades(50, 50, true)) x.Save(gone, ImageFormat.Png);
            made.Clear(); w.PressForTest(true); Wait(() => !w.WorkingForTest);
            Check(made.Count == 1 && w.SaysForTest.StartsWith("Done"), "upscale window: Try again does only the one that failed", w.SaysForTest);
            w.PressForTest(false);
            Check(undid == "batch" && UpscaleWindow.Current == null, "upscale window: Undo");
        });
        // stopped in the middle
        int files = Directory.GetFiles(dir).Length, temps = UpTemps();
        FakeEngine("good", () =>
        {
            var inside = new ManualResetEventSlim();
            Proc.Override = (e, args) => { if (args.Contains("-g 99")) return FakeUp(args, "good"); inside.Set(); Thread.Sleep(400); return FakeUp(args, "good"); };
            UpscaleWindow.Start(null, new List<string> { a }, UpSize.Fit4K, UpStyle.Auto, 1f, links); var w = UpscaleWindow.Current;
            Wait(() => inside.IsSet); made.Clear(); w.Close(); Wait(() => !Upscale.Busy);
            Check(made.Count == 0 && Directory.GetFiles(dir).Length == files && UpTemps() == temps, "upscale window: stopping leaves nothing behind");
        });
        // the first time, without internet
        UpscaleEngine.InstallForTest = (say, ct) => { say("Downloading Upscaler 40%…"); return "Couldn't install Upscaler: no such host"; };
        try
        {
            UpscaleWindow.Start(null, new List<string> { a }, UpSize.Twice, UpStyle.Auto, 1f, links); var w = UpscaleWindow.Current;
            Wait(() => !w.WorkingForTest);
            Check(w.SaysForTest.Contains("Check your connection") && w.MainForTest.Text == "Try again", "upscale window: no internet the first time", w.SaysForTest);
            w.Close();
        }
        finally { UpscaleEngine.InstallForTest = null; }

        // the menu
        var m = Menus.Make(1f); UpSize? z = null; UpStyle style = UpStyle.Auto;
        UpscaleMenu.Fill(m, 1f, new[] { new Size(4000, 2400) }, (q, y) => { z = q; style = y; });
        var items = m.Items.OfType<ToolStripMenuItemAlias>().ToList();
        Check(items.Count == 6 && items[0].Text == "2x" && items[2].Text.StartsWith("Fit 4K") && !items[2].Enabled && items[2].Text.Contains("already"), "upscale menu: a size that makes no sense is grey and says why");
        items[5].PerformClick(); items[0].PerformClick();
        Check(z == UpSize.Twice && style == UpStyle.Drawing && ReferenceEquals(items[5].Tag, KitMenu.Stays), "upscale menu: a style, then a size");
        m.Dispose();
    }

    static void UpscaleEditorTests()
    {
        // the sums: bigger, turned, mirrored, cropped, drawn on, and back
        foreach (int turns in new[] { 0, 1, 3 }) foreach (bool flip in new[] { false, true })
            {
                var p = EditPic.From(new Bitmap(200, 100)); var q = EditPic.From(new Bitmap(240, 160));
                var d = new EditDoc { W = 200, H = 100, Crop = new RectangleF(0, 0, 200, 100), Pic = p };
                d.Things.Add(new EditThing { Id = 1, Kind = EditKind.Box, X = 70, Y = 50, W = 20, H = 10, Thick = 2 });
                d.Things.Add(new EditThing { Id = 2, Kind = EditKind.Arrow, X = 90, Y = 40, W = 30, H = 10, Thick = 3, A = 20 });
                var same = d.Copy();
                d.Crop = new RectangleF(40, 20, 60, 40); same.Crop = d.Crop;
                EditDocTools.Bigger(d, q, new Rectangle(40, 20, 60, 40));
                bool grew = d.W == 240 && d.H == 160 && d.Things[0].X == 120 && d.Things[0].Y == 120 && d.Things[0].Thick == 8;
                foreach (var x in new[] { d, same }) { if (flip) x.Flip(); for (int i = 0; i < turns; i++) x.Rotate(); }
                EditDocTools.Smaller(d);
                bool back = d.Pic == p && d.W == same.W && d.H == same.H && d.Base == same.Base && Near2(d.Crop.X, same.Crop.X) && Near2(d.Crop.Y, same.Crop.Y) && Near2(d.Crop.Width, same.Crop.Width)
                    && d.Things.Zip(same.Things, (x, y) => Near2(x.X, y.X) && Near2(x.Y, y.Y) && Near2(x.W, y.W) && Near2(x.Thick, y.Thick) && Near2(x.A, y.A)).All(v => v);
                Check(grew && back, "upscale in the editor: undone after " + turns + " turns" + (flip ? " and a mirror" : "") + " it is where it belongs");
                p.Dispose(); q.Dispose();
            }
        string f = Path.Combine(root, "upedit.png"); using (var x = Shades(200, 120, false)) x.Save(f, ImageFormat.Png);
        FakeEngine("good", () =>
        {
            var req = new QuickLookRequest(); req.Files.Add(f);
            using (var st = req.Edit = new LookEditState(f, 0, false))
            using (var form = new System.Windows.Forms.Form { Text = "TEST", Size = new Size(900, 600) })
            using (var ed = new LookEdit(1f, req) { Dock = System.Windows.Forms.DockStyle.Fill })
            {
                st.Start(EditPic.From(f)); form.Controls.Add(ed); form.Show(); ed.Ready();
                st.Mark(); st.Doc.Things.Add(new EditThing { Id = st.NewId(), Kind = EditKind.Text, Text = "Hi", X = 100, Y = 60, W = 40, H = 20, Thick = 16 });
                ed.StartUpscale(UpSize.Four, UpStyle.Photo);
                Check(st.Work != null, "upscale in the editor: it has begun");
                ed.Press("rotate"); Check(st.Doc.Turn == 0, "upscale in the editor: the shape waits until it is done");
                var w = System.Diagnostics.Stopwatch.StartNew(); while (st.Work != null && w.ElapsedMilliseconds < 15000) Pump(30);
                Check(st.Doc.W == 800 && st.Doc.Things[0].Kind == EditKind.Text && st.Doc.Things[0].Thick == 64 && st.Doc.Up != null, "upscale in the editor: only the photo went through, the words are still words");
                using (var full = LookEditArt.Full(st.Doc, st.Doc.Pic)) Check(full.Size == new Size(800, 480), "upscale in the editor: saved at the new size");
                ed.Press("upscale"); Check(st.Doc.W == 200 && st.Doc.Things[0].Thick == 16 && st.Doc.Up == null, "upscale in the editor: Undo upscale, the words stay");
                ed.Press("undo"); Check(st.Doc.W == 800, "upscale in the editor: and Undo brings it back");
                Proc.Override = (e, args) => FakeUp(args, "novulkan"); Upscale.ForgetCardForTest();
                ed.Press("upscale"); ed.StartUpscale(UpSize.Twice, UpStyle.Photo);
                w.Restart(); while (st.Work != null && st.Work.Failed == null && w.ElapsedMilliseconds < 15000) Pump(30);
                Check(st.Work?.Failed != null && st.Doc.W == 200, "upscale in the editor: a failure says why", st.Work?.Failed);
                ed.Press("upstop"); Check(st.Work == null, "upscale in the editor: and goes away");
            }
        });
    }
    static bool Near2(float a, float b) => Math.Abs(a - b) < .02f;
}
