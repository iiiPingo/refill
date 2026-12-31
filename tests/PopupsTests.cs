using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using Refill;
using K = System.Windows.Forms.Keys;

static partial class Test
{
    static void PopupsCardTests()
    {
        string f = Path.Combine(root, "popups.ini");
        // what an older Refill wrote
        File.WriteAllText(f, "popups=0\r\nundosec=3\r\ndlnotify=1\r\ndlnotifymode=each\r\ndlquickcorner=top-left\r\n");
        var old = Settings.Load(f);
        Check(!old.Popups && old.Pop["move"].Seconds == 3 && old.DlNotifyMode == "each" && old.DlNotifyAs == "each" && old.DlFailed && old.Pop["window"].Spot == "top-left", "popups: the older settings carry over");
        Check(old.Pop["failed"].Seconds == 0 && old.Pop["done"].Seconds == 4 && old.Pop["done"].Spot == "bottom-right", "popups: a failed download stays until closed at first, the rest where they were");
        File.WriteAllText(f, "dlnotify=0\r\ndlnotifymode=off\r\n");
        old = Settings.Load(f);
        Check(!old.DlNotify && !old.DlFailed, "popups: Off before means none for failed ones either");
        var st = new Settings { DlNotifyMode = "each" }; st.DlNotifyAs = "each"; st.DlNotify = false; st.DlFailed = true; st.PopSame = true;
        int n = 0; foreach (var k in PopStay.Kinds) { st.Pop[k].Spot = QuickDl.Corners[n]; st.Pop[k].Seconds = n * 3; n++; }
        st.Save(f);
        var back = Settings.Load(f);
        Check(PopStay.Kinds.All(k => back.Pop[k].Spot == st.Pop[k].Spot && back.Pop[k].Seconds == st.Pop[k].Seconds) && back.PopSame && back.DlFailed && !back.DlNotify, "popups: every spot, time and switch comes back");
        back.DlNotify = true;
        Check(back.DlNotifyMode == "each", "popups: Each file is kept while the popup is off");
        File.AppendAllText(f, "popup=move|nowhere|5\r\npopup=move|top\r\npopup=junk|top|5\r\npopup=done|top|900\r\n");
        back = Settings.Load(f);
        Check(back.Pop["move"].Spot == "top-left" && back.Pop["done"].Seconds == 15, "popups: broken lines are left out, a long time is held to 15");

        // six spots, and one that is taken
        var work = new Rectangle(0, 0, 1920, 1040); var size = new Size(480, 82);
        foreach (var spot in QuickDl.Corners)
        {
            var a = new Rectangle(PopupHost.Place(size, work, null, 14, 12, spot).Value, size);
            var b = new Rectangle(PopupHost.Place(size, work, new List<Rectangle> { a }, 14, 12, spot).Value, size);
            Check(work.Contains(a) && work.Contains(b) && !a.IntersectsWith(b) && a.X == b.X && (spot.StartsWith("top") ? a.Y == 14 && b.Y > a.Y : a.Bottom == 1026 && b.Y < a.Y), "popups: " + spot + ", and a second one beside it", a + " " + b);
        }

        // finished and failed each have their own switch
        var shown = new List<PopupItem>(); string mode = "off"; bool failed = true;
        var note = new Notifier { Show = shown.Add, Mode = () => mode, Failed = () => failed, As = () => "each" };
        note.Download(new DlItem { Id = "a", Name = "a.zip", State = "done", Dir = root }); note.Download(new DlItem { Id = "b", Name = "b.zip", State = "error", Error = "No.", Dir = root });
        Check(shown.Count == 1 && shown[0].Kind == "failed" && shown[0].Title == "Couldn't download b.zip", "popups: only failed ones when finished ones are off", shown.Count + "");
        shown.Clear(); mode = "each"; failed = false;
        note.Download(new DlItem { Id = "a", Name = "a.zip", State = "done", Dir = root }); note.Download(new DlItem { Id = "b", Name = "b.zip", State = "error", Dir = root });
        Check(shown.Count == 1 && shown[0].Kind == "done", "popups: only finished ones when failed ones are off");

        // one that stays holds nothing up, takes later ones in, and a long line is whole
        var stay = PopStay.Fresh(); foreach (var it in stay.Values) it.Spot = "top";
        var host = new PopupHost { Always = true, StayOf = k => stay[k], RemakeDownloads = note.Of };
        try
        {
            PopupItem Bad(string id) => note.Of(new List<DlItem> { new DlItem { Id = id, Name = id + ".jpg", State = "error", Error = "Couldn't reach pinterest.com. Check your connection, then Retry.", Dir = root } });
            host.Add(Bad("one")); Pump(700);
            var bad = host.OpenForTest.Single();
            Check(bad.Stays && !bad.CutForTest, "popups: a failed one stays, its whole sentence showing", bad.Bounds + "");
            host.Add(MainWindow.SamplePopup("done")); Pump(700);
            Check(host.OpenForTest.Count == 2 && !host.OpenForTest[0].Bounds.IntersectsWith(host.OpenForTest[1].Bounds), "popups: the next one opens beside it");
            host.Add(Bad("two")); Pump(100);
            Check(host.OpenForTest.Count == 2 && bad.Item.Title == "2 failed", "popups: a second failure joins the first", bad.Item.Title);
            bool gone = false; bad.Item.StillTrue = () => !gone; gone = true; Pump(3000);
            Check(bad.IsDisposed, "popups: tried again elsewhere, it goes by itself");
        }
        finally { host.Dispose(); }
    }

    // the countdown: it stands still under the mouse, goes on with two seconds at least, and new words start it over
    static void PopupHoverTests()
    {
        var host = new PopupHost { Always = true, StayOf = k => new PopStay { Seconds = 3 } };
        PopupItem Say(string t) => new PopupItem { Kind = "move", Title = t, Sub = "It's a picture." };
        var pop = new Popup(Say("Moved a.png to Images"), host) { StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(-20000, 0) };
        try
        {
            Popup.PointerForTest = new Point(5000, 5000);
            pop.Show(); pop.SetItem(pop.Item); Pump(900);
            double was = pop.LeftForTest;
            Check(pop.CountingForTest && was < .85 && was > .5, "popup hover: the ring runs down", was.ToString("0.00"));
            Popup.PointerForTest = new Point(pop.Left + 20, pop.Top + 20); Pump(600);
            double held = pop.LeftForTest;
            Check(pop.HeldForTest && !pop.CountingForTest && held <= was && held > was - .15, "popup hover: it stands where it was, nothing running", was.ToString("0.00") + " " + held.ToString("0.00"));
            Pump(2600); Check(pop.LeftForTest == held && !pop.Leaving, "popup hover: it stays as long as the mouse does");
            Popup.PointerForTest = new Point(5000, 5000); Pump(250);
            Check(!pop.HeldForTest && pop.CountingForTest && pop.LeftForTest <= held && pop.LeftForTest > held - .2 && pop.SecondsLeftForTest > 1.6, "popup hover: it goes on from there with two seconds at least", pop.LeftForTest.ToString("0.00") + " " + pop.SecondsLeftForTest.ToString("0.0"));
            pop.SetItem(Say("Moved b.png to Images"));
            Check(pop.LeftForTest > .95 && pop.SecondsLeftForTest > 2.8, "popup hover: new words start full", pop.LeftForTest.ToString("0.00"));
            pop.Hide();
            Check(!pop.CountingForTest, "popup hover: hidden, its ring stops at once");
        }
        finally { Popup.PointerForTest = null; if (!pop.IsDisposed) pop.Close(); pop.Dispose(); host.Dispose(); }
    }

    static void PopupsPageTests()
    {
        string was0 = Paths.DataDir, dir = Path.Combine(root, "popupspage"); Directory.CreateDirectory(dir); Paths.DataDir = dir;
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false }; st.Save();
        var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(0, 0), Text = "TEST" };
        try
        {
            w.Show(); w.ClientSize = new Size(1000, 660);
            w.ShowPageForTest(13); w.ManageLinesForTest.PressForTest("popups"); Pump(300);   // Manage, Setup
            w.PopSameForTest.Index = 0; Refill.Settings D() => w.SetupForTest.C.St;
            var card = w.PopCardForTest;
            void Key(System.Windows.Forms.Control c, K k) => typeof(System.Windows.Forms.Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(c, new object[] { new System.Windows.Forms.KeyEventArgs(k) });
            Key(card.Screen, K.Up); Key(card.Screen, K.Left);
            Check(D().Pop["move"].Spot == "top", "popups card: the arrow keys move the spot, and it is kept", D().Pop["move"].Spot);
            w.PopSlideForTest.Value = 0; Key(w.PopSlideForTest, K.Right);
            Check(D().Pop["move"].Seconds == 2, "popups card: the slider steps by a second");
            for (int i = 0; i < 20; i++) Key(w.PopSlideForTest, K.Right);
            Check(D().Pop["move"].Seconds == 0, "popups card: its end is Until closed");
            w.TryPopup(); Pump(400);
            var pop = w.TryHostForTest.OpenForTest.Single(); var area = Screens.Usable(System.Windows.Forms.Screen.PrimaryScreen.WorkingArea);
            Check(pop.Visible && pop.Stays && Math.Abs(pop.Left + pop.Width / 2 - (area.Left + area.Width / 2)) < 3 && pop.Top < area.Top + 40, "popups card: Try it shows the real popup in that spot", pop.Bounds + "");
            card.Screen.Pick(3); Pump(100);
            Check(pop.Left < area.Left + 40 && pop.Bottom > area.Bottom - 40, "popups card: it goes along when the spot is changed", pop.Bounds + "");
            Key(w.PopSameForTest, K.Right); w.PopKindsForTest.Pick(4); card.Screen.Pick(2);
            Check(!w.PopSlideForTest.Visible && D().DlQuickCorner == "top-right" && D().Pop["move"].Spot == "bottom-left", "popups card: the download window has a spot of its own and no time");
            bool asked = false; var was = QuickWindow.AddHook; QuickWindow.AddHook = (s, r) => { asked = true; return DlResult.Fail("no"); };
            try
            {
                w.TryPopup(); Pump(600);
                var q = w.TryWindowForTest;
                Check(q != null && q.Visible && q.Right > area.Right - 40 && q.Top < area.Top + 40, "popups card: Try it opens the download window there", q?.Bounds + " " + q?.Visible + " " + area);
                q.PressForTest("to:" + Downloads.Auto); Pump(500);
                Check(!asked && w.TryWindowForTest == null, "popups card: a press in it closes it and downloads nothing");
            }
            finally { QuickWindow.AddHook = was; }
            w.PopKindsForTest.Switches[2].FlipForTest();
            Check(!D().DlFailed && D().DlNotify, "popups card: each has its own switch");
            Check(Settings.Load().DlFailed && Settings.Load().Pop["move"].Spot == "bottom-right", "popups card: nothing is kept before Save");
            SetupPress(w, "Save");
            Check(!Settings.Load().DlFailed && Settings.Load().Pop["window"].Spot == "top-right" && !Settings.Load().PopSame, "popups card: Save keeps it all");
        }
        finally { w.Close(); w.Dispose(); Paths.DataDir = was0; }
    }
}
