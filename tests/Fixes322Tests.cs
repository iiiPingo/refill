using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using Refill;

// 3.2.2: regression tests for all 13 confirmed findings in refill-audit-3.2.1. Made-up files only.
static partial class Test
{
    static void Fixes322ConfirmedAudit()
    {
        Fixes322Paths();
        Fixes322PageKitLeak();
        Fixes322OrganiseRename();
        Fixes322FastZipOverlap();
        Fixes322MoverAndPartial();
        Fixes322ArabicAndRowList();
        Fixes322CompressDialog();
        Fixes322ArchiveMenusAndLinked();
        Fixes322LinkedStress();
        Fixes322SevenZipUtf8AndView();
        ArabicFace322();
        Audit322Small();
        Audit322Lists();
    }

    // osu! skins: lazer is on by itself when it's there, and every pick says where it comes from
    static void OsuMixPage322()
    {
        string dir = Path.Combine(root, "mixpage"), was = Paths.DataDir;
        Directory.CreateDirectory(dir);
        try
        {
            Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
            OsuAway(dir);
            string a = MixSkin(dir, "Mine", "[General]\nName: Mine\n", Color.Red, "cursor.png", "hitcircle.png"), b = MixSkin(dir, "Theirs", "[General]\nName: Theirs\n", Color.Blue, "cursor.png", "hitcircle.png");
            var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), DlFolder = Path.Combine(dir, "Dl"), WatchDownloads = false };
            using (var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, Text = "TEST", StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(-20000, 0), MixLazerForTest = dir })
            {
                w.Show(); w.ClientSize = new Size(1200, 760); w.ShowPageForTest(11); w.OsuTabForTest(MainWindow.OsuSkinsTab);
                for (int i = 0; i < 10; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); }
                w.MixPickForTest(MixSkinEntry.From(a, "Lazer"), MixPart.Circles, MixSkinEntry.From(b, "Downloaded"));
                Application.DoEvents();
                IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => new[] { x }.Concat(All(x)));
                string pic = Environment.GetEnvironmentVariable("REFILL_MIX_PIC");
                if (pic != null) using (var bmp = new Bitmap(w.MixPageForTest.Width, w.MixPageForTest.Height)) { w.MixPageForTest.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size)); bmp.Save(pic); }
                Check(w.MixAskForTest().ToOsk, "mixer: with lazer there, the .osk it needs is made without asking");
                OsuSettings.Load().Set("mix.lazer", false); OsuSettings.Load().Set("mix.stable", true);
                w.MixLazerForTest = null;
                Check(w.MixAskForTest().ToOsk, "mixer: without stable the .osk is still made");
            }
            Check(MixSkinEntry.From(a, "Lazer").Badge != MixSkinEntry.From(a, "Downloaded").Badge && MixSkinEntry.From(a, "Made").Badge == "Made by you", "mixer: each source has its own label");

            // lazer's exports carry the creator in the file name; made skins piled them up: "Main 3 [Main 3 sound2 (x)] (x)"
            string Export(string name, string by)
            {
                string from = MixSkin(dir, name, "[General]\nName: " + name + "\nAuthor: " + by + "\n", Color.Green, "cursor.png", "hitcircle.png"), osk = Path.Combine(dir, "exports", name + " (" + by.Replace('?', '_') + ").osk");
                MixStore.Pack(from, osk); return osk;
            }
            string exports = Path.Combine(dir, "exports"), made = Path.Combine(dir, "made"), one = Export("Main 3", "dizzy (alt)?"); string stamp = MixSkinEntry.Stamp(exports, made);
            Directory.SetLastWriteTimeUtc(exports, DateTime.UtcNow.AddMinutes(-5)); stamp = MixSkinEntry.Stamp(exports, made);
            string two = Export("Sounds", "dizzy");
            Check(MixSkinEntry.Stamp(exports, made) != stamp && MixSkinEntry.Stamp(exports, made) == MixSkinEntry.Stamp(exports, made), "mixer: a new export is noticed");
            var e1 = MixSkinEntry.From(one, "Lazer"); var e2 = MixSkinEntry.From(two, "Lazer");
            Check(e1.Title == "Main 3" && e1.Author == "dizzy (alt)?" && e1.Name == "Main 3 (dizzy (alt)_)", "mixer: a lazer export shows its name, the creator apart", e1.Title + " / " + e1.Name);
            Check(MixSkinEntry.Plain("Main (v2)", "dizzy") == "Main (v2)" && MixSkinEntry.Plain("(dizzy)", "dizzy") == "(dizzy)", "mixer: other brackets in a name stay");
            var ask = new MixRequest { ToOsk = true, OskDir = made }; ask.Targets.Add(one); ask.Slots[MixPart.Circles] = new MixSlot(two, e2.Title);
            var got = MixConvert.Run(ask, null, System.Threading.CancellationToken.None)[0];
            Check(got.Ok && got.Name == "Main 3 [Sounds]" && MixIni.FromOsk(got.OskPath).Name == "Main 3 [Sounds]", "mixer: the made skin's name has no creators in it", got.Name + " " + got.Error);
        }
        finally { Paths.DataDir = was; }
    }

    // M-14, M-15
    static void Audit322Lists()
    {
        string dir = Path.Combine(root, "lists322"), was = Paths.DataDir; Directory.CreateDirectory(dir);
        try
        {
            Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
            DlStore.Update(l =>
            {
                for (int i = 0; i < 40; i++) l.Add(new DlItem { Id = "w" + i, Kind = "osu", State = "paused", Name = "m" + i, Added = DateTime.UtcNow.AddDays(-1).AddMinutes(i) });
                for (int i = 0; i < 35; i++) l.Add(new DlItem { Id = "d" + i, Kind = "osu", State = "done", Name = "d" + i, Added = DateTime.UtcNow.AddMinutes(i) });
                return true;
            });
            var rows = MainWindow.OsuGets();
            Check(rows.Count(x => x.Id[0] == 'w') == 40 && rows.Count(x => x.Id[0] == 'd') == 30, "osu queue: every waiting map is listed, however many are done", rows.Count.ToString());

            string watched = Path.Combine(dir, "Dl"); Directory.CreateDirectory(watched);
            var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), DlFolder = watched, WatchDownloads = false }; st.Watch.Add(watched);
            FileOps ops;
            using (var w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true }) ops = w.Ops;
            string zip = Path.Combine(watched, "mine.zip"); File.WriteAllText(zip, "x");
            var r = ops.Archived(zip, true);   // the window is gone by now
            Check(r.Ok && DlKeep.Has(zip) && ops.LastBatch() == r.Batch, "compress in Downloads: stays there, and can be undone after the window closed", string.Join(" ", r.Errors));
        }
        finally { Paths.DataDir = was; }
    }

    sealed class PaintSpy : NativeWindow { public int N; protected override void WndProc(ref Message m) { if (m.Msg == 0xF) N++; base.WndProc(ref m); } }
    // the flat themes move too: a real window, the real clock, how many different places a pixel row was painted in
    static void FlatMotion322()
    {
        string dir = Path.Combine(root, "flat322"); Directory.CreateDirectory(dir);
        bool anim = Anim.Off; var mode = Theme.Mode; MainWindow w = null;
        try
        {
            Anim.Off = false; GlassUi.ResetForTest();
            var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false }; st.Glass = false; st.ToGlass();
            foreach (string look in new[] { "Dark", "Oled", "Oled after liquid" })
            {
                bool after = look.Length > 4; var m = look == "Dark" ? ThemeMode.Dark : ThemeMode.Oled;
                if (after) { GlassUi.ForTest = true; GlassUi.Allow = true; st.Glass = true; st.ToGlass(); if (!GlassUi.Start()) break; }
                Theme.SetMode(m);
                w = new MainWindow(st, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, FadeForTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
                w.Show(); w.ClientSize = new Size(1800, 1000); w.ShowPageForTest(0); Pump(300);
                if (after) { w.SyncGlass(); Pump(500); Check(GlassUi.Of(w) != null, "flat: liquid was on"); st.Glass = false; w.GlassSwitched(); Pump(600); Check(!GlassUi.On && GlassUi.Of(w) == null, "flat: liquid is off again"); w.ShowPageForTest(0); Pump(300); }
                int Count(Control c, Action act)
                {
                    var spy = new PaintSpy(); spy.AssignHandle(c.Handle); Pacer.Work = new List<double>(); act();
                    for (var sw = Stopwatch.StartNew(); sw.ElapsedMilliseconds < 500;) { Application.DoEvents(); System.Threading.Thread.Sleep(1); }
                    spy.ReleaseHandle(); Console.WriteLine("        clock steps " + Pacer.Work.Count + ", painted " + spy.N + ", motion " + Anim.Enabled + ", windows " + Anim.SystemAllows); Pacer.Work = null; return spy.N;
                }
                using (var t = new Toggle("x", 1f) { Location = new Point(400, 300), Size = new Size(300, 28) })
                {
                    w.Controls.Add(t); t.BringToFront(); Pump(50);
                    int knob = Count(t, () => t.FlipForTest()), pages = Count(w, () => w.ShowPageForTest(2));
                    Check(knob > 5 && pages > 5, "flat " + look + ": a switch and the menu's highlight glide", "switch " + knob + " frames, menu " + pages);
                }
                w.Close(); w.Dispose(); w = null;
            }
        }
        finally { try { w?.Dispose(); } catch { } GlassUi.ResetForTest(); Theme.SetMode(mode); Anim.Off = anim; }
    }

    // M-10, M-17, L-02
    static void Audit322Small()
    {
        string f = Path.Combine(root, "bin322.txt"); File.WriteAllText(f, "x");
        var was = DeleteFiles.RoomForTest;
        try
        {
            DeleteFiles.RoomForTest = d => throw new IOException("no answer");
            Check(!new BinRoom().Fits(f), "delete: when the bin's room can't be read, the file stays");
        }
        finally { DeleteFiles.RoomForTest = was; }
        Check(new[] { "a/disk.iso", "look.theme", "macro.docm", "d.vhdx. " }.All(ClaudeGuard.Runs) && ClaudeGuard.IsProgram("fix.diagcab") && !ClaudeGuard.Runs("notes.docx") && !ClaudeGuard.IsProgram("linux.iso"), "view: disk images and macros aren't opened out of an archive");
        using (var font = Theme.Body(8.5f))
        {
            PickBar.Layout(new Rectangle(0, 0, 150, 300), 12345, font, 1f, out var bar, out var button);
            Check(bar.Left >= 0 && bar.Right <= 150 && button.Right <= bar.Right && button.Left >= bar.Left, "Unselect: whole in a narrow window", bar + " " + button);
        }
    }

    // Arabic typed in the quick search box came out in a face that doesn't belong
    static void ArabicFace322()
    {
        string ar = "\u064A\u0627\u062E\u064A";
        using (var box = new DarkBox(1f) { Size = new Size(400, 40) })
        {
            box.CreateControl(); _ = box.Box.Handle;
            string own = box.Box.Font.Name;
            box.Box.Text = ar;
            Check(box.Box.Font.Name == "Segoe UI" && box.Box.Top >= 0 && box.Box.Bottom <= box.Height, "Arabic in a text box: Segoe UI, whole line in sight", box.Box.Font.Name + " " + box.Box.Bounds);
            box.Box.Text = "notes";
            Check(box.Box.Font.Name == own && own != "Segoe UI", "...and Refill's own font again for Latin letters", box.Box.Font.Name);
        }
        using (var f = Theme.Ui(10f))
            Check(Ux.For(ar + ".pdf", f).Name == "Segoe UI" && ReferenceEquals(Ux.For("a.pdf", f), f) && Ux.For(ar, f).Size == f.Size, "Arabic names: the same face, the same size");
    }

    // H-05: Paths.Full keeps the trailing backslash on drive roots
    static void Fixes322Paths()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
        Check(Paths.Full(@"D:\") == @"D:\", "H-05: Paths.Full keeps drive root backslash", Paths.Full(@"D:\"));
        Check(Paths.Same(@"D:\", @"d:\"), "H-05: Paths.Same matches drive roots");
        Check(Paths.Under(@"D:\foo", @"D:\"), "H-05: Paths.Under matches child under drive root");
        Check(!Paths.Under(@"D:\foo", @"D:\f"), "H-05: Paths.Under doesn't confuse prefix");
        Check(Path.Combine(Paths.Full(@"D:\"), "~refill-unpack-1234") == @"D:\~refill-unpack-1234", "H-05: Path.Combine on drive root is rooted", Path.Combine(Paths.Full(@"D:\"), "~refill-unpack-1234"));
    }

    // H-06: PageKit.Dispose unsubscribes all 4 panel event handlers
    static void Fixes322PageKitLeak()
    {
        using (var host = new Panel { Size = new Size(800, 600) })
        {
            for (int i = 0; i < 5; i++)
            {
                var k = new PageKit(host, 1f, 0);
                k.Section("S" + i);
                k.Row("Row", "Note", k.Button("Ok", null));
                k.Done();
                k.Dispose();
                foreach (var c in host.Controls.Cast<Control>().ToList()) { host.Controls.Remove(c); c.Dispose(); }
            }
            var evProp = typeof(Component).GetProperty("Events", BindingFlags.Instance | BindingFlags.NonPublic);
            var list = (EventHandlerList)evProp.GetValue(host);
            int CountHandlers(Type t, string field)
            {
                var key = t.GetField(field, BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                var d = list[key];
                return d == null ? 0 : d.GetInvocationList().Length;
            }
            int r = CountHandlers(typeof(Control), "EventResize");
            int cs = CountHandlers(typeof(Control), "EventClientSize");
            int v = CountHandlers(typeof(Control), "EventVisible");
            int dp = CountHandlers(typeof(Component), "EventDisposed");
            Check(r == 0 && cs == 0 && v == 0 && dp == 0, "H-06: PageKit.Dispose leaves 0 handlers on host panel", $"Resize={r} ClientSize={cs} Visible={v} Disposed={dp}");
        }
    }

    // H-03: Organise.Rename never loops endlessly on blocked chains or locked swaps
    static void Fixes322OrganiseRename()
    {
        string dir = Path.Combine(root, "ren322");
        Directory.CreateDirectory(dir);
        string a = Path.Combine(dir, "a.txt"), b = Path.Combine(dir, "b.txt"), c = Path.Combine(dir, "c.txt");
        File.WriteAllText(a, "A"); File.WriteAllText(b, "B"); File.WriteAllText(c, "C");
        var st = new Settings { FilesRoot = Path.Combine(root, "Files322"), WatchDownloads = false };
        var hist = new History(Path.Combine(dir, "h.log"));
        var ops = new FileOps(new Engine(st, hist, new Snapshot(Path.Combine(dir, "s.txt"))));

        // Blocked chain: a -> b, b -> c while c already exists
        int histBefore = hist.Everything.Count;
        var blocked = Organise.Rename(ops, new[]
        {
            new PlanStep { From = a, Folder = dir, Name = "b.txt" },
            new PlanStep { From = b, Folder = dir, Name = "c.txt" },
        });
        Check(File.Exists(a) && File.Exists(b) && File.Exists(c), "H-03: blocked chain leaves original files intact");
        Check(!Directory.GetFiles(dir, "*(renaming *").Any(), "H-03: blocked chain leaves no stray temp names");
        Check(hist.Everything.Count == histBefore && blocked.Errors.Count > 0, "H-03: blocked chain writes no bogus history records", "added=" + (hist.Everything.Count - histBefore));

        // Locked swap: a <-> b while b is held open exclusively
        string s1 = Path.Combine(dir, "s1.txt"), s2 = Path.Combine(dir, "s2.txt");
        File.WriteAllText(s1, "one"); File.WriteAllText(s2, "two");
        using (new FileStream(s2, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var locked = Organise.Rename(ops, new[]
            {
                new PlanStep { From = s1, Folder = dir, Name = "s2.txt" },
                new PlanStep { From = s2, Folder = dir, Name = "s1.txt" },
            });
            Check(locked.Errors.Count > 0, "H-03: locked swap reports error");
        }
        Check(File.Exists(s1) && File.ReadAllText(s1) == "one" && File.Exists(s2) && File.ReadAllText(s2) == "two", "H-03: locked swap rolls back s1 to original name");
        Check(!Directory.GetFiles(dir, "*(renaming *").Any(), "H-03: locked swap leaves no stray temp names");

        // Unlocked swap still works
        var ok = Organise.Rename(ops, new[]
        {
            new PlanStep { From = s1, Folder = dir, Name = "s2.txt" },
            new PlanStep { From = s2, Folder = dir, Name = "s1.txt" },
        });
        Check(ok.Ok && File.ReadAllText(s1) == "two" && File.ReadAllText(s2) == "one", "H-03: unlocked swap still succeeds", string.Join("; ", ok.Errors));
    }

    // M-06: FastZip rejects overlapping-entry ZIPs (both tight overlap at Read and extraLen overlap at Extract/Test)
    static void Fixes322FastZipOverlap()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
        string dir = Path.Combine(root, "fz322");
        Directory.CreateDirectory(dir);
        byte[] MakeOverlapZip(int bAt)
        {
            byte[] data = Encoding.ASCII.GetBytes("HELLO");
            uint crc = 0x363A3020; // CRC32("HELLO") = 0x363A3020
            // Compute actual CRC32 via FastArchive's helper? Use exact bytes: "HELLO" CRC32 is 0x363A3020? Let's compute standard IEEE CRC32
            uint Crc32(byte[] buf)
            {
                uint r = 0xFFFFFFFF;
                foreach (byte x in buf) { r ^= x; for (int k = 0; k < 8; k++) r = (r & 1) != 0 ? (r >> 1) ^ 0xEDB88320u : r >> 1; }
                return ~r;
            }
            crc = Crc32(data);
            byte[] nA = Encoding.ASCII.GetBytes("a.txt"), nB = Encoding.ASCII.GetBytes("b.txt");
            int dataAt = 435;
            int exA = dataAt - 30 - nA.Length;
            int exB = dataAt - bAt - 30 - nB.Length;
            var buf2 = new byte[dataAt + data.Length];
            void WriteLocal(int at, byte[] name, int exLen)
            {
                BitConverter.GetBytes(0x04034b50u).CopyTo(buf2, at);
                BitConverter.GetBytes((ushort)20).CopyTo(buf2, at + 4);
                BitConverter.GetBytes(crc).CopyTo(buf2, at + 14);
                BitConverter.GetBytes((uint)data.Length).CopyTo(buf2, at + 18);
                BitConverter.GetBytes((uint)data.Length).CopyTo(buf2, at + 22);
                BitConverter.GetBytes((ushort)name.Length).CopyTo(buf2, at + 26);
                BitConverter.GetBytes((ushort)exLen).CopyTo(buf2, at + 28);
                name.CopyTo(buf2, at + 30);
            }
            WriteLocal(0, nA, exA);
            WriteLocal(bAt, nB, exB);
            data.CopyTo(buf2, dataAt);
            using (var ms = new MemoryStream())
            {
                ms.Write(buf2, 0, buf2.Length);
                long cdStart = ms.Position;
                void WriteCd(int localAt, byte[] name)
                {
                    var cd = new byte[46 + name.Length];
                    BitConverter.GetBytes(0x02014b50u).CopyTo(cd, 0);
                    BitConverter.GetBytes((ushort)20).CopyTo(cd, 4);
                    BitConverter.GetBytes((ushort)20).CopyTo(cd, 6);
                    BitConverter.GetBytes(crc).CopyTo(cd, 16);
                    BitConverter.GetBytes((uint)data.Length).CopyTo(cd, 20);
                    BitConverter.GetBytes((uint)data.Length).CopyTo(cd, 24);
                    BitConverter.GetBytes((ushort)name.Length).CopyTo(cd, 28);
                    BitConverter.GetBytes((uint)localAt).CopyTo(cd, 42);
                    name.CopyTo(cd, 46);
                    ms.Write(cd, 0, cd.Length);
                }
                WriteCd(0, nA);
                WriteCd(bAt, nB);
                long cdSize = ms.Position - cdStart;
                var eocd = new byte[22];
                BitConverter.GetBytes(0x06054b50u).CopyTo(eocd, 0);
                BitConverter.GetBytes((ushort)2).CopyTo(eocd, 8);
                BitConverter.GetBytes((ushort)2).CopyTo(eocd, 10);
                BitConverter.GetBytes((uint)cdSize).CopyTo(eocd, 12);
                BitConverter.GetBytes((uint)cdStart).CopyTo(eocd, 16);
                ms.Write(eocd, 0, eocd.Length);
                return ms.ToArray();
            }
        }
        // Tight overlap: b.At = 35 < 0 + 30 + 5 + 5 = 40 -> rejected right in FastZip.Read
        string z1 = Path.Combine(dir, "overlap1.zip");
        File.WriteAllBytes(z1, MakeOverlapZip(35));
        Check(FastZip.Read(z1) == null, "M-06: FastZip.Read rejects tight overlapping entries");

        // Padded overlap: b.At = 40, a.extraLen jumps past b -> rejected by Extract & Test
        string z2 = Path.Combine(dir, "overlap2.zip");
        File.WriteAllBytes(z2, MakeOverlapZip(40));
        var fz = FastZip.Read(z2);
        string outDir = Path.Combine(dir, "out"); Directory.CreateDirectory(outDir);
        bool extracted = fz != null && fz.Extract(outDir, null, null, new ArchiveProgress());
        bool tested = fz != null && fz.Test(null, new ArchiveProgress());
        Check(!extracted && !tested, "M-06: FastZip Extract and Test reject extraLen-overlapping entries");
    }

    // M-09: RemovePartial clears ReadOnly subdirs; CopyAcross preserves src attributes on failure; CopyZone works on ReadOnly dst
    static void Fixes322MoverAndPartial()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
        string dir = Path.Combine(root, "m09_322");
        Directory.CreateDirectory(dir);

        // RemovePartial on ReadOnly subdir
        string part = Path.Combine(dir, "dir" + Mover.PartialSuffix);
        string sub = Path.Combine(part, "rosub");
        Directory.CreateDirectory(sub);
        string f1 = Path.Combine(sub, "f.txt");
        File.WriteAllText(f1, "x");
        File.SetAttributes(f1, FileAttributes.ReadOnly);
        File.SetAttributes(sub, FileAttributes.Directory | FileAttributes.ReadOnly);
        File.SetAttributes(part, FileAttributes.Directory | FileAttributes.ReadOnly);
        typeof(FileOps).GetMethod("RemovePartial", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { part });
        Check(!Directory.Exists(part), "M-09: FileOps.RemovePartial deletes ReadOnly directories");

        // CopyAcross restores ReadOnly on src when src is locked
        string src = Path.Combine(dir, "locked.txt"), dst = Path.Combine(dir, "locked-dst.txt");
        File.WriteAllText(src, "hello");
        File.SetAttributes(src, FileAttributes.ReadOnly);
        bool oldForce = Mover.ForceCopy;
        Mover.ForceCopy = true;
        try
        {
            using (new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                bool threw = false;
                try { Mover.MoveExact(src, dst); } catch { threw = true; }
                Check(threw && !File.Exists(dst), "M-09: CopyAcross fails and removes dst when src is locked");
            }
            Check((File.GetAttributes(src) & FileAttributes.ReadOnly) != 0, "M-09: CopyAcross restores ReadOnly attribute on src after failure");
        }
        finally
        {
            Mover.ForceCopy = oldForce;
            File.SetAttributes(src, FileAttributes.Normal);
        }

        // CopyZone onto ReadOnly dst preserves Zone.Identifier and ReadOnly
        string zSrc = Path.Combine(dir, "zsrc.txt"), zDst = Path.Combine(dir, "zdst.txt");
        File.WriteAllText(zSrc, "web"); File.WriteAllText(zDst, "web");
        var mark = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
        WebMark.Put(zSrc, mark);
        File.SetAttributes(zDst, FileAttributes.ReadOnly);
        typeof(Mover).GetMethod("CopyZone", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { zSrc, zDst });
        var gotMark = WebMark.Read(zDst);
        Check(gotMark != null && gotMark.SequenceEqual(mark), "M-09: CopyZone preserves Zone.Identifier onto ReadOnly dst");
        Check((File.GetAttributes(zDst) & FileAttributes.ReadOnly) != 0, "M-09: CopyZone keeps ReadOnly attribute on dst");
        File.SetAttributes(zDst, FileAttributes.Normal);
    }

    // M-04 & M-12: GlassPen.Wide for Arabic + RowList O(1) Checky & O(log N) HitRow
    static void Fixes322ArabicAndRowList()
    {
        // M-04: GlassPen.Wide matches GdiSize for Arabic
        using (var f = Theme.Word(10f))
        {
            string ar = "\u062A\u0642\u0631\u064A\u0631 \u0627\u0644\u0645\u0634\u0631\u0648\u0639 \u0627\u0644\u0646\u0647\u0627\u0626\u064A.pdf";
            float wide = GlassPen.Wide(ar, f);
            var gdiMethod = typeof(GlassPen).GetMethod("GdiSize", BindingFlags.Static | BindingFlags.NonPublic);
            int gdi = ((Size)gdiMethod.Invoke(null, new object[] { ar, f, Ux.L })).Width;
            Check(Math.Abs(wide - gdi) <= 1f, "M-04: GlassPen.Wide matches GDI width for Arabic text", $"Wide={wide} Gdi={gdi}");
        }

        // M-12: RowList Checky O(1) and HitRow O(log N) across all 4 views
        using (var rl = new RowList(1f) { Size = new Size(700, 400) })
        {
            var items = new List<RowItem>(20000);
            for (int i = 0; i < 20000; i++)
                items.Add(new RowItem { Key = "k" + i, Title = "File " + i + ".txt", Compact = true });
            rl.SetRows(items);
            rl.Select(items[0]);
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 2000; i++) { var _ = rl.PickButtonForTest; }
            sw.Stop();
            Check(sw.ElapsedMilliseconds < 250, "M-12: PickButtonForTest is O(1) on 20k rows", sw.ElapsedMilliseconds + "ms");

            // HitRow accuracy on all 4 views with headers and scrolling
            var mixed = new List<RowItem> { new RowItem { Header = true, Title = "Group 1" } };
            for (int i = 0; i < 40; i++) mixed.Add(new RowItem { Key = "a" + i, Title = "Item " + i });
            mixed.Add(new RowItem { Header = true, Title = "Group 2" });
            for (int i = 0; i < 40; i++) mixed.Add(new RowItem { Key = "b" + i, Title = "Item " + i });
            rl.SetRows(mixed);
            foreach (var v in new[] { RowView.Details, RowView.List, RowView.Tiles, RowView.Icons })
            {
                rl.View = v;
                rl.Down = 120;
                bool allMatch = true;
                for (int i = 0; i < mixed.Count; i++)
                {
                    var r = rl.RectForTest(i);
                    var pt = new Point(r.X + r.Width / 2, r.Y + r.Height / 2 - rl.Down);
                    if (rl.HitRowForTest(pt) != i) { allMatch = false; break; }
                }
                Check(allMatch && rl.HitRowForTest(new Point(-10, -10)) == -1, "M-12: HitRow binary search matches every row in " + v);
            }
        }
    }

    // L-01: CompressDialog fits 91-char ZIP password error and rejects CON/NUL
    static void Fixes322CompressDialog()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
        string dir = Path.Combine(root, "cmp322"); Directory.CreateDirectory(dir);
        string a = Path.Combine(dir, "notes.txt"); File.WriteAllText(a, "hi");
        foreach (float k in new[] { 1f, 1.5f })
        {
            using (var c = new CompressDialog(new[] { a }, k))
            {
                c.SetForTest("\u0633\u0631", 0, false);
                var lbl = c.WhyLabelForTest;
                var needed = TextRenderer.MeasureText(c.WhyForTest, lbl.Font, new Size(lbl.Width, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                Check(lbl.Height >= needed.Height, "L-01: CompressDialog error label fits full ZIP password error (" + k + ")", $"Height={lbl.Height} Needed={needed.Height}");
            }
        }
        using (var c = new CompressDialog(new[] { a }, 1f))
        {
            c.SetNameForTest("CON");
            Check(!c.TakeForTest() && c.WhyForTest.Contains("CON"), "L-01: CompressDialog rejects reserved name CON", c.WhyForTest);
            c.SetNameForTest("NUL");
            Check(!c.TakeForTest() && c.WhyForTest.Contains("NUL"), "L-01: CompressDialog rejects reserved name NUL", c.WhyForTest);
        }
    }

    // M-01 & M-02: split-archive right-click menu on later parts + manual extract in browse-only linked folder
    static void Fixes322ArchiveMenusAndLinked()
    {
        string dir = Path.Combine(root, "m01_322"), linked = Path.Combine(dir, "LinkedBox");
        Directory.CreateDirectory(linked);
        string p1 = Path.Combine(linked, "show.part1.rar"), p2 = Path.Combine(linked, "show.part2.rar");
        File.WriteAllText(p1, "1"); File.WriteAllText(p2, "2");
        Check(ArchiveSet.IsAnyPart(p2) && ArchiveSet.IsAnyPart("game.7z.002") && ArchiveSet.IsAnyPart("pack.r00") && ArchiveSet.IsAnyPart("pack.z01") && !ArchiveSet.IsAnyPart("note.txt"), "M-01: ArchiveSet.IsAnyPart recognizes all split parts");

        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        var hist = new History(Path.Combine(dir, "h.log"));
        var w = new MainWindow(st, hist, new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ShowInTaskbar = false };
        try
        {
            w.Show();
            w.AddLinkedFolder(linked, false);
            using (var m1 = w.ArchiveMenuForTest(new List<string> { p2 }))
            {
                var texts = m1.Items.Cast<ToolStripItem>().Select(i => i.Text).ToList();
                Check(texts.Contains("Extract to a new folder") && texts.Contains("Extract to...") && texts.Contains(ArchiveShell.CheckWords), "M-01: later split part shows Extract and Check menu items", string.Join(", ", texts));
            }
            using (var m2 = w.ArchiveMenuForTest(new List<string> { p1, p2 }))
            {
                var texts = m2.Items.Cast<ToolStripItem>().Select(i => i.Text).ToList();
                Check(texts.Contains("Extract to a new folder") && texts.Contains(ArchiveShell.CheckWords), "M-01: selecting all split parts shows Extract and Check menu items", string.Join(", ", texts));
            }
            Check(w.CanExtractHereForTest(linked, out string why), "M-02: manual extract allowed inside browse-only linked folder", why);
            var ops = new FileOps(new Engine(st, hist, new Snapshot(Path.Combine(dir, "s2.txt"))));
            Check(ops.RefillLeaves(p1, out string leaves) && leaves.Contains("Folders") && !leaves.Contains("Gallery & Player"), "M-02: RefillLeaves points to Folders instead of removed Settings, Gallery & Player", leaves);
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }

    // H-02: rapid linked-folder mutations with real ThreadPool workers never race UI or crash
    static void Fixes322LinkedStress()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
        string dir = Path.Combine(root, "h02_322");
        Directory.CreateDirectory(dir);
        var folders = new List<string>();
        for (int i = 0; i < 6; i++)
        {
            string f = Path.Combine(dir, "Box" + i);
            Directory.CreateDirectory(f);
            File.WriteAllText(Path.Combine(f, "file.txt"), "data" + i);
            folders.Add(f);
        }
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        var hist = new History(Path.Combine(dir, "h.log"));
        string crashBefore = File.Exists(Paths.CrashLog) ? File.ReadAllText(Paths.CrashLog) : "";
        var w = new MainWindow(st, hist, new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ShowInTaskbar = false };
        try
        {
            w.Show(); w.ClientSize = new Size(1100, 700); w.ShowPageForTest(3); Pump(50);
            for (int round = 0; round < 15; round++)
            {
                string f = folders[round % folders.Count];
                w.ShowFolderInGallery(f);
                if (st.Linked.Count > 2) w.RemoveLinkedFolder(st.Linked[0]);
                Pump(15);
            }
            Pump(150);
            string crashAfter = File.Exists(Paths.CrashLog) ? File.ReadAllText(Paths.CrashLog) : "";
            Check(crashAfter == crashBefore, "H-02: concurrent LinkedIndex scans with Gallery/Folders produce zero crashes", crashAfter.Length > crashBefore.Length ? crashAfter.Substring(crashBefore.Length) : "");
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }

    // H-01 & M-03: BOM-free stdin passwords (ZIP & 7z), Arabic password ExtractOne, Peek UTF-8 Arabic names, bounded ArchiveView retries
    static void Fixes322SevenZipUtf8AndView()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
        string dir = Path.Combine(root, "h01_322"); Directory.CreateDirectory(dir);
        string seven = SevenZipCopy(Path.Combine(dir, "7z"));
        if (seven == null) { Skipped("H-01 / M-03 7-Zip tests", "no 7-Zip on this PC"); return; }
        string was = Environment.GetEnvironmentVariable("REFILL_UNPACK");
        Environment.SetEnvironmentVariable("REFILL_UNPACK", seven);
        try
        {
            string arFile = Path.Combine(dir, "\u062A\u0642\u0631\u064A\u0631.txt");
            File.WriteAllText(arFile, "Arabic content");

            // M-03: Unpack.Peek reads Arabic filenames cleanly
            var plain7z = Archives.Compress(new PackAsk { Paths = { arFile }, Folder = dir, Name = "plain", Type = "7z" });
            Check(plain7z.File != null, "M-03: created plain 7z with Arabic file", plain7z.Error);
            var peeked = Unpack.Peek(plain7z.File, out string peekErr);
            Check(peekErr == null && peeked.Any(x => x.name == "\u062A\u0642\u0631\u064A\u0631.txt"), "M-03: Unpack.Peek preserves Arabic filename", peekErr + " " + string.Join(",", peeked.Select(x => x.name)));

            // H-01: ExtractOne works with Arabic password + Arabic filename on first try
            string arPass = "\u0633\u0631 123";
            var locked7z = Archives.Compress(new PackAsk { Paths = { arFile }, Folder = dir, Name = "locked", Type = "7z", Password = arPass });
            Check(locked7z.File != null, "H-01: created 7z with Arabic password", locked7z.Error);
            string outDir = Path.Combine(dir, "out"); Directory.CreateDirectory(outDir);
            string got = Unpack.ExtractOne(locked7z.File, "\u062A\u0642\u0631\u064A\u0631.txt", outDir, out string extErr, arPass);
            Check(got != null && File.Exists(got) && File.ReadAllText(got) == "Arabic content", "H-01: ExtractOne opens Arabic file with Arabic password", extErr);

            // H-01: ArchiveViewWindow caps wrong password retries and resets busy
            int asks = 0;
            using (var v = new ArchiveViewWindow(locked7z.File, 1f) { AskPassword = (n, wrong) => { asks++; return "wrong-pw"; }, Start = _ => { } })
            {
                v.Show();
                for (int i = 0; i < 200 && v.BusyForTest; i++) Pump(20);
                v.OpenForTest("\u062A\u0642\u0631\u064A\u0631.txt");
                for (int i = 0; i < 200 && v.BusyForTest; i++) Pump(20);
                Check(!v.BusyForTest && asks <= 6, "H-01: ArchiveViewWindow stops retrying wrong password and clears busy", $"busy={v.BusyForTest} asks={asks}");
            }
        }
        finally { Environment.SetEnvironmentVariable("REFILL_UNPACK", was); }
    }
}
