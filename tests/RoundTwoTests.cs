using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Refill;

// Round 2: the page kit, the window glass, text size, the logo
static partial class Test
{
    static void PageKitTests()
    {
        using (var f = new Form { ClientSize = new Size(1400, 500) })
        {
            var p = new SPanel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            f.Controls.Add(p);
            var k = new PageKit(p, 1f, 0);
            int hits = 0;
            var pick = new Segmented(1f, "Small", "Normal", "Bigger", "Biggest");
            var a = k.Button("Render", () => hits++, primary: true);
            var b = k.Button("Open the folder it saved to", () => { });
            var sw = k.Switch(true, v => hits++);
            var list = new Panel { Height = 120 };
            k.Section("Theme");
            var r1 = k.Row("Style", "Dark or pure black", pick);
            var r2 = k.Row("Skin", null, a, b);
            var r3 = k.Row("Motion", "How lively everything moves", sw);
            k.Section(null);
            k.Wide(list);
            k.Done();
            f.Show(); Application.DoEvents();

            int Right(Control c) => c.Right - (c is FlatBtn fb ? fb.Inset : 0);   // a button's capsule stands inside its box: its edge counts
            Check(k.Width == PageKit.MaxColumn, "page kit: the column stops at 1000", k.Width.ToString());
            Check(Right(pick) == Right(b) && Right(b) == Right(sw) && Right(sw) == list.Right, "page kit: every control ends on one right edge", pick.Right + " " + b.Right + " " + sw.Right + " " + list.Right);
            Check(a.Width == b.Width && a.Height == b.Height && a.Right < b.Left, "page kit: buttons in a set are one size, in order", a.Bounds + " " + b.Bounds);
            Check(r1.Text.Left == r2.Text.Left && r2.Text.Left == r3.Text.Left, "page kit: one left edge");
            int Mid(Control c) => c.Top + c.Height / 2;
            Check(Math.Abs((Mid(r2.Text) - Mid(r1.Text)) - (Mid(r3.Text) - Mid(r2.Text))) <= 1, "page kit: rows of a card are equally high");
            Check(Math.Abs(Mid(pick) - Mid(r1.Text)) <= 1, "page kit: a control sits level with its row's words");
            Check(sw.Bare && sw.Width < 60, "page kit: a switch in a row is only the switch");
            sw.ClickForTest();
            Check(hits == 1, "page kit: the switch still calls its action");
            var cards = k.CardsForTest;
            Check(cards.Count == 2 && cards[0].Bottom < cards[1].Top && cards[0].Width == cards[1].Width, "page kit: two cards, apart and equally wide");

            f.ClientSize = new Size(360, 500); Application.DoEvents();
            Check(k.Width <= 360 && p.Controls.Cast<Control>().Where(c => c.Visible).All(c => c.Right <= k.Width), "page kit: a narrow window keeps everything inside the column", k.Width + " " + string.Join(",", p.Controls.Cast<Control>().Select(c => c.Right)));
            Check(pick.Top >= r1.Text.Bottom, "page kit: with no room beside the words the control drops under them");
            int before = k.Bottom;
            r2.Visible = false; Application.DoEvents();
            Check(!a.Visible && !r2.Text.Visible && k.Bottom < before, "page kit: a hidden row closes up");
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")] static extern IntPtr SendSizeLoop(IntPtr h, int msg, IntPtr w, IntPtr l);

    // only on Windows: the "great bug" (resizing froze, moving flashed white edges, a square black corner)
    static void GlassWindowTests()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (Windows only)"); return; }
        string dir = System.IO.Path.Combine(root, "glass-window");
        System.IO.Directory.CreateDirectory(dir);
        var mode = Theme.Mode;
        bool anim = Anim.Off;
        MainWindow w = null;
        try
        {
            Anim.Off = false;
            GlassUi.ResetForTest(); GlassUi.ForTest = true; GlassUi.Allow = true;
            var st = new Settings { FilesRoot = System.IO.Path.Combine(root, "Files"), WatchDownloads = false, SettingsSection = "appearance" };
            st.ToGlass();
            if (!GlassUi.Start()) { Check(false, "window glass: the graphics device starts", GlassUi.Why); return; }
            Theme.SetMode(ThemeMode.Dark);
            w = new MainWindow(st, new History(System.IO.Path.Combine(dir, "h.log")), new Snapshot(System.IO.Path.Combine(dir, "s.txt"))) { forTest = true };
            w.Show();
            w.SyncGlass();
            w.ShowPageForTest(9);
            Pump(700);
            var host = GlassUi.Of(w);
            Check(host != null && host.OnOwnWindow && host.SecondWindowForTest == IntPtr.Zero, "window glass: it is composed on the window itself, with no second window to trail behind or cover its corners", GlassUi.Why);
            if (host == null) return;

            var start = w.Size;
            SendSizeLoop(w.Handle, 0x0231, IntPtr.Zero, IntPtr.Zero);   // WM_ENTERSIZEMOVE: an edge is being dragged
            int before = host.Draws;
            var sw = new System.Diagnostics.Stopwatch();
            double worst = 0;
            for (int i = 1; i <= 30; i++)
            {
                sw.Restart();
                w.Size = new Size(start.Width + 6 * i, start.Height + 3 * i);
                worst = Math.Max(worst, sw.Elapsed.TotalMilliseconds);
            }
            Check(host.Draws == before, "window glass: a step of a drag draws nothing by itself", (host.Draws - before) + " pictures");
            Console.WriteLine("        worst resize step " + worst.ToString("0") + " ms");
            Check(worst < 1000, "window glass: a resize step stays short", worst.ToString("0") + " ms");
            Pump(300);
            Check(host.Draws > before && GlassUi.Losses == 0, "window glass: the picture catches up while the edge is still held", GlassUi.Why);
            SendSizeLoop(w.Handle, 0x0232, IntPtr.Zero, IntPtr.Zero);
            w.Size = start;
            Pump(300);
            int still = host.Draws;
            var at = w.Location;
            for (int i = 1; i <= 20; i++) { w.Location = new Point(at.X + 5 * i, at.Y); Application.DoEvents(); }
            Check(GlassUi.Of(w) == host && host.SecondWindowForTest == IntPtr.Zero, "window glass: moving the window moves nothing but the window", (host.Draws - still) + " pictures");

            var dlg = new DarkConfirm("Delete this file?", "It goes to the Recycle Bin.", "Delete", 1f);
            using (dlg) { dlg.Show(w); Pump(500); var sheet = GlassUi.Of(dlg); Check(sheet != null && !sheet.OnOwnWindow && sheet.SecondWindowForTest != IntPtr.Zero, "window glass: a sheet still floats in its own shape", GlassUi.Why); dlg.Close(); }

            st.Glass = false; st.ToGlass(); w.GlassSwitched(); Pump(300);
            Check(GlassUi.Of(w) == null, "window glass: off takes it away");
            st.Glass = true; st.ToGlass(); w.GlassSwitched(); Pump(500);
            host = GlassUi.Of(w);
            Check(host != null && host.OnOwnWindow && GlassHasPicture(host) && GlassUi.Losses == 0, "window glass: and it comes back on the same window", GlassUi.Why);
        }
        finally
        {
            try { w?.Close(); w?.Dispose(); } catch { }
            GlassUi.ResetForTest(); GlassUi.Allow = GlassUi.ForTest = false; GlassUi.Want = true;
            Theme.SetMode(mode); Anim.Off = anim;
        }
    }
}
