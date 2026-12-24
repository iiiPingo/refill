using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Refill;

// DrinkUIKit pass 3: motion sampled against the kit's own curves, glow seams checked in pixels, the kit's menu drawn.
static partial class Test
{
    static void Poke(Control c, string method, EventArgs e)
    {
        var m = typeof(Control).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { e.GetType() }, null);
        m?.Invoke(c, new object[] { e });
    }

    static int Diff(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    static void KitMotionTests()
    {
        string dir = Environment.GetEnvironmentVariable("REFILL_SHOTS") ?? Path.Combine(root, "kit-motion");
        Directory.CreateDirectory(dir);
        bool wasOff = Anim.Off;
        var keepMode = Theme.Mode;
        try
        {
            Anim.Off = false; Anim.SystemForTest = true;
            Anim.ResetForTest();

            // ---- the sidebar pill and the row hover, frame by frame against the kit's curves (Snappy 260 x .65, Smooth 140 x .65)
            var wst = new Settings { FilesRoot = Path.Combine(root, "Files"), WatchDownloads = false };
            var w = new MainWindow(wst, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true };
            try
            {
                w.StartPosition = FormStartPosition.Manual; w.Location = new Point(0, 0);
                w.Show(); Pump(100);
                w.ShowPageForTest(0);
                Anim.ResetForTest();
                Anim.NowForTest = 0;
                double from = w.PillForTest;
                w.ShowPageForTest(2);
                double to = w.NavSlotForTest(2);   // Folders, the first row inside Manage
                double worst = 0, ms = Kit.Slide * Kit.Scale;
                for (int f = 1; f <= 14; f++)
                {
                    Anim.AdvanceForTest(16);
                    double t = Math.Min(1, f * 16 / ms), want = from + (to - from) * Kit.Snappy(t);
                    worst = Math.Max(worst, Math.Abs(w.PillForTest - want));
                }
                Check(worst < .02 && Math.Abs(w.PillForTest - to) < 1e-6, "kit motion: the side menu's highlight follows the kit's Snappy curve over 169 ms, frame by frame", "worst gap " + worst.ToString("0.000") + " slots, ends at " + w.PillForTest);

                // hover: in over 91 ms on the kit's Smooth curve; leaving one row fades it out (240 x .65) while the next fades in
                var r1 = w.NavItemForTest(1); var r3 = w.NavItemForTest(3);
                var p1 = new Point(r1.X + r1.Width / 2, r1.Y + r1.Height / 2); var p3 = new Point(r3.X + r3.Width / 2, r3.Y + r3.Height / 2);
                w.NavMouseForTest(p1, 0);
                double hw = 0;
                for (int f = 1; f <= 8; f++)
                {
                    Anim.AdvanceForTest(16);
                    double t = Math.Min(1, f * 16 / (Kit.HoverIn * Kit.Scale));
                    hw = Math.Max(hw, Math.Abs(w.NavHoverForTest(1) - Kit.Smooth(t)));
                }
                Check(hw < .02 && w.NavHoverForTest(1) > .999, "kit motion: a side menu row lights on the kit's Smooth curve over 91 ms", "worst gap " + hw.ToString("0.000"));
                w.NavMouseForTest(p3, 0);
                Anim.AdvanceForTest(48);
                double out1 = w.NavHoverForTest(1), in3 = w.NavHoverForTest(3), wantOut = 1 - Kit.Smooth(48 / (Kit.HoverOut * Kit.Scale));
                Check(Math.Abs(out1 - wantOut) < .03 && in3 > .3 && in3 < 1, "kit motion: moving to another row fades the old one out (156 ms) while the new one fades in, as in the kit", "old " + out1.ToString("0.00") + " (want " + wantOut.ToString("0.00") + "), new " + in3.ToString("0.00"));
                Anim.AdvanceForTest(300);
                // press: the row springs in to 1 - .045 and back; a click bumps it a little past 1
                w.NavMouseForTest(p3, 1);
                Anim.AdvanceForTest(120);
                double pressedK = w.NavGrowForTest(3);
                w.NavMouseForTest(p3, 2);
                double peak = 0;
                for (int f = 0; f < 40; f++) { Anim.AdvanceForTest(16); peak = Math.Max(peak, w.NavGrowForTest(3)); }
                Check(pressedK < .965 && pressedK > .95 && peak > 1.002 && peak < 1.03, "kit motion: a pressed side menu row shrinks to about .955 and a click bumps it up to 1.02", "pressed " + pressedK.ToString("0.000") + ", peak after click " + peak.ToString("0.000"));
                Anim.AdvanceForTest(800);
                Check(Math.Abs(w.NavGrowForTest(3) - 1) < .002, "kit motion: the row settles back to its size after the click", w.NavGrowForTest(3).ToString("0.0000"));

                // Windows' animation effects off: everything lands at once
                Anim.SystemForTest = false;
                w.ShowPageForTest(6);
                w.NavMouseForTest(p1, 0);
                Check(Math.Abs(w.PillForTest - w.NavSlotForTest(6)) < 1e-6 && w.NavHoverForTest(1) == 1 && w.NavHoverForTest(3) == 0, "kit motion: with Windows' animation effects off the highlight and the hover land at once", "pill " + w.PillForTest + ", hover " + w.NavHoverForTest(1) + "/" + w.NavHoverForTest(3));
                Anim.SystemForTest = true;
                w.NavMouseForTest(Point.Empty, 3);
            }
            finally { Anim.ResetForTest(); w.Dispose(); }

            // ---- glow seams: no square round a switch or button. No straight seam along a glowing control's edges,
            // in every mode and state, on Settings (in a card) and on Folders (plain page)
            foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Oled })
            {
                Theme.SetMode(mode);
                var w2 = new MainWindow(new Settings { FilesRoot = Path.Combine(root, "Files"), WatchDownloads = false }, new History(Path.Combine(dir, "g.log")), new Snapshot(Path.Combine(dir, "g.txt"))) { forTest = true };
                try
                {
                    w2.StartPosition = FormStartPosition.Manual; w2.Location = new Point(0, 0); w2.ClientSize = new Size(1100, 900);
                    w2.Show(); Pump(100);
                    foreach (int pg in new[] { 9, 2 })
                    {
                        w2.ShowPageForTest(pg); Pump(250);
                        var page = w2.PageForTest(pg);
                        var glows = new List<Control>();
                        void Walk(Control c) { foreach (Control k in c.Controls) { if (k is IGlow && k.Visible) glows.Add(k); Walk(k); } }
                        Walk(page);
                        glows = glows.Where(c => { var r = w2.RectangleToClient(c.RectangleToScreen(c.ClientRectangle)); return r.Top > 4 && r.Bottom < w2.ClientSize.Height - 4 && r.Left > 4 && r.Right < w2.ClientSize.Width - 4; }).Take(4).ToList();
                        foreach (var c in glows)
                        {
                            Bitmap rest = null;   // the "off" shot: where the control's own drawing meets its edge, it isn't a seam
                            try
                            {
                            foreach (var state in new[] { "off", "on", "hover", "pressed", "disabled" })
                            {
                                if (c is Toggle tg) tg.On = state != "off";
                                if (state == "hover" || state == "pressed") Poke(c, "OnMouseEnter", EventArgs.Empty);
                                if (state == "pressed") Poke(c, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 2, 2, 0));
                                if (state == "disabled") c.Enabled = false;
                                Pump(320);
                                var r = w2.RectangleToClient(c.RectangleToScreen(c.ClientRectangle));
                                var shot = new Bitmap(w2.ClientSize.Width, w2.ClientSize.Height);
                                try
                                {
                                    try { using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(w2.PointToScreen(Point.Empty), Point.Empty, shot.Size); }
                                    catch (System.ComponentModel.Win32Exception) { Skipped("kit motion: glow stays unboxed", "no display"); return; }
                                    // A box is a straight seam: along an edge, the glow lights one side and leaves the other as it was at rest
                                    // (cut flat at the control's edge, or a hole where the control didn't repaint), many pixels in a row. The
                                    // glow's own rim is a curve, so it crosses an edge at a pixel or two (at 125% zoom it ran right through a
                                    // switch's corner, and the old corner probe called that a box on Windows, Dec 17); its rings run parallel to
                                    // an edge for a few pixels but light both sides. Only the stretch of each edge the glow can reach.
                                    // Only where the control at rest shows the page across its edge (a button's own capsule can touch it).
                                    if (rest == null) rest = (Bitmap)shot.Clone();
                                    var ga = ((IGlow)c).GlowArea; ga.Offset(r.Location);
                                    int worst = 0;
                                    void Edge(Point from, int ax, int ay, int nx, int ny, int len)
                                    {
                                        int run = 0;
                                        for (int i = 0; i < len; i++)
                                        {
                                            int x = from.X + ax * i, y = from.Y + ay * i;
                                            if (!ga.Contains(x, y) || x - 2 * Math.Abs(nx) < 0 || y - 2 * Math.Abs(ny) < 0 || x + 2 * Math.Abs(nx) >= shot.Width || y + 2 * Math.Abs(ny) >= shot.Height
                                                || Diff(rest.GetPixel(x, y), rest.GetPixel(x + nx, y + ny)) > 6) { run = 0; continue; }
                                            // what the state changed just inside and just outside the edge, against the control at rest
                                            int moveIn = Diff(shot.GetPixel(x, y), rest.GetPixel(x, y)), moveOut = Diff(shot.GetPixel(x + nx, y + ny), rest.GetPixel(x + nx, y + ny));
                                            bool cut = (moveIn > 12 && moveOut <= 3) || (moveOut > 12 && moveIn <= 3);   // glow stops dead at the box, or skips it
                                            run = cut ? run + 1 : 0;
                                            worst = Math.Max(worst, run);
                                        }
                                    }
                                    Edge(new Point(r.Left, r.Top), 1, 0, 0, -1, r.Width);            // top: outside is up
                                    Edge(new Point(r.Left, r.Bottom - 1), 1, 0, 0, 1, r.Width);      // bottom
                                    Edge(new Point(r.Left, r.Top), 0, 1, -1, 0, r.Height);           // left
                                    Edge(new Point(r.Right - 1, r.Top), 0, 1, 1, 0, r.Height);       // right
                                    if (worst > 3) shot.Save(Path.Combine(dir, "seam-" + mode + "-" + pg + "-" + c.GetType().Name + "-" + state + ".png"));
                                    Check(worst <= 3, "kit glow: " + mode + ", " + (pg == 9 ? "Settings card" : "Folders page") + ", " + c.GetType().Name + " " + (c.Text ?? "").Split('\n')[0] + " " + state + ": no box round it (no straight seam along its edges)", "a straight seam " + worst + " px long");
                                }
                                finally { shot.Dispose(); }
                                if (state == "pressed") { Poke(c, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 2, 2, 0)); Poke(c, "OnMouseLeave", EventArgs.Empty); }
                                if (state == "disabled") c.Enabled = true;
                            }
                            }
                            finally { rest?.Dispose(); }
                        }
                        Check(glows.Count > 0, "kit glow: " + mode + " page " + pg + " has glowing controls to check", glows.Count + " found");
                    }
                }
                finally { w2.Dispose(); }
            }
            Theme.SetMode(keepMode);

            // ---- the menu: compact rows of 28, separators of 9, rounded with a soft shadow on clear ground
            var m = Menus.Make(1f);
            m.Head("View", 1f);
            m.Item("Details", () => { }, 1f, true);
            m.Item("Big pictures", () => { }, 1f);
            m.Sep(1f);
            m.Item("Sort by date", () => { }, 1f);
            Menus.Even(m);
            Check(KitMenu.RowSizeForTest(m, 0).Height == 28 && KitMenu.RowSizeForTest(m, 1).Height == 28 && KitMenu.RowSizeForTest(m, 3).Height == 9, "kit menu: compact, a title row of 28, rows of 28 and separators of 9", string.Join(", ", Enumerable.Range(0, 5).Select(i => KitMenu.RowSizeForTest(m, i).ToString())));
            using (var open = KitMenu.RenderForTest(m, 1, 1))
            using (var half = KitMenu.RenderForTest(m, .3, -1))
            {
                open.Save(Path.Combine(dir, "menu-open.png")); half.Save(Path.Combine(dir, "menu-opening.png"));
                int margin = 12;
                var corner = open.GetPixel(margin + 1, margin + 1);   // just inside the panel's bounding box, outside its 14 px round corner
                var inside = open.GetPixel(margin + 30, margin + 30);
                var shadow = open.GetPixel(margin - 2, open.Height / 2);
                Check(corner.A < 160 && inside.A == 255, "kit menu: the panel's corners are round (clear outside the 14 px curve)", "corner alpha " + corner.A + ", inside " + inside.A);
                Check(shadow.A > 0 && shadow.A < 200, "kit menu: a soft shadow reaches past the panel's edge", "alpha 2 px outside " + shadow.A);
                // opening: smaller (from .96) and lower, so the top right of the full panel is still clear
                var tr = half.GetPixel(open.Width - margin - 4, margin + 4);
                Check(tr.A < 255, "kit menu: while it opens it's drawn smaller and rising into place", "alpha at the full panel's top right " + tr.A);
                // the highlight row is lit with the kit's Hover tinted by the accent
                var hl = open.GetPixel(margin + 10, margin + 6 + 28 + 14);   // the middle of the second row
                Check(Diff(hl, Theme.MenuHi) < 30, "kit menu: the hovered row is lit with the kit's menu highlight", "pixel " + hl + " want " + Theme.MenuHi);
            }
            Menus.Free(m);
        }
        finally { Anim.Off = wasOff; Anim.SystemForTest = null; Anim.ResetForTest(); Theme.SetMode(keepMode); }
    }
}
