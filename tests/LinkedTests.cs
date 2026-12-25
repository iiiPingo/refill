using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Refill;

// 2.2.0: linked folders. The rule that matters most: Refill only looks. A linked folder is indexed in place, and nothing in it
// is ever moved, renamed, copied, written or deleted (also not when the folder is taken off the list).
static partial class Test
{
    // names, sizes, times and a hash of every file under a folder: any change at all shows
    static string TreeSnapshot(string dir)
    {
        var sb = new StringBuilder();
        using (var sha = SHA1.Create())
            foreach (var f in Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                sb.Append(f).Append('|');
                if (File.Exists(f)) sb.Append(new FileInfo(f).Length).Append('|').Append(File.GetLastWriteTimeUtc(f).Ticks).Append('|').Append(BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(f)))).Append('|').Append(File.GetAttributes(f));
                sb.AppendLine();
            }
        return sb.ToString();
    }

    static LinkedIndex MakeIndex(List<LinkedFolder> list, DateTime now)
    {
        var ix = new LinkedIndex(() => list, a => a()) { Sync = true, UseWatchers = false, Now = () => now, CanOpen = p => true };
        return ix;
    }

    static void LinkedFolderTests()
    {
        string dir = Path.Combine(root, "linked"); Directory.CreateDirectory(dir);
        string rec = Path.Combine(dir, "Recordings"); Directory.CreateDirectory(Path.Combine(rec, "nested"));
        File.WriteAllBytes(Path.Combine(rec, "a.mp4"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(rec, "b.jpg"), new byte[] { 4, 5 });
        File.WriteAllBytes(Path.Combine(rec, "song.mp3"), new byte[] { 6 });
        File.WriteAllText(Path.Combine(rec, "notes.txt"), "text");
        File.WriteAllText(Path.Combine(rec, "half.mp4.part"), "partial");
        File.WriteAllBytes(Path.Combine(rec, "nested", "c.mkv"), new byte[] { 7, 8 });
        var old = DateTime.UtcNow.AddDays(-2);
        foreach (var f in Directory.GetFiles(rec, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(f, old);
        var now = DateTime.UtcNow;

        // ---- the format of the list in settings.ini
        var lf = new LinkedFolder { Id = "abc123", Name = "My | clips", Path = @"E:\Clips\OBS", Subfolders = false, Videos = true, Images = false, Audio = true, Other = false, Gallery = true, History = true };
        var back = LinkedFolder.Unpack(lf.Pack());
        Check(back != null && back.Id == "abc123" && back.Path == @"E:\Clips\OBS" && back.Name == "My  clips" && !back.Subfolders && back.Videos && !back.Images && back.Audio && !back.Other && back.Gallery && back.History, "linked: a folder survives pack and unpack, a | in its name is dropped", back?.Pack());
        Check(LinkedFolder.Unpack("nonsense") == null && LinkedFolder.Unpack("a|S|n|") == null, "linked: a broken line is ignored");
        var st = new Settings { FilesRoot = Path.Combine(dir, "Files") };
        st.Linked.Add(lf); st.Linked.Add(new LinkedFolder { Id = "zzz999", Path = rec, Name = "Recordings" });
        Directory.CreateDirectory(Paths.DataDir);
        string ini = Path.Combine(dir, "set.ini");
        var sbi = new StringBuilder(); foreach (var l in st.Linked) sbi.AppendLine("linked=" + l.Pack());
        Check(sbi.ToString().Split('\n').Count(x => x.StartsWith("linked=")) == 2, "linked: each folder is one line in the settings");
        var st2 = new Settings();
        foreach (var l in sbi.ToString().Split('\n')) if (l.StartsWith("linked=")) { var u = LinkedFolder.Unpack(l.Substring(7).TrimEnd('\r')); if (u != null) st2.Linked.Add(u); }
        Check(st2.Linked.Count == 2 && st2.Linked[1].Path == rec, "linked: the list comes back from the settings");

        // ---- indexed in place: every file stays exactly as it was
        string before = TreeSnapshot(dir);
        var list = new List<LinkedFolder> { new LinkedFolder { Id = "rec001", Path = rec, Name = "Recordings" } };   // videos + pictures, subfolders
        using (var ix = MakeIndex(list, now))
        {
            ix.Refresh();
            var cards = ix.Cards("rec001");
            var names = cards.Select(c => Path.GetFileName(c.Path)).OrderBy(x => x).ToList();
            Check(names.SequenceEqual(new[] { "a.mp4", "b.jpg", "c.mkv" }), "linked: videos and pictures show, in the folder and under it", string.Join(",", names));
            Check(cards.All(c => c.Linked && c.Path.StartsWith(rec)), "linked: the cards point at the files where they are");
            Check(cards.All(c => !c.Path.Contains("part")) && !names.Contains("notes.txt") && !names.Contains("song.mp3"), "linked: half-written files, text and music stay out by default");
            Check(ix.StateOf("rec001") == LinkedIndex.State.Watching, "linked: the folder is watched");
            // thumbnails/cards ask nothing of the files: after reading them the folder is bit for bit the same
            foreach (var c in cards) { var fi = new FileInfo(c.Path); var _ = fi.Length; }
            Check(TreeSnapshot(dir) == before, "linked: indexing changed nothing in the folder (names, sizes, times, bytes)");

            // kinds: music on, pictures off
            list[0].Audio = true; list[0].Images = false;
            ix.Refresh();
            names = ix.Cards("rec001").Select(c => Path.GetFileName(c.Path)).OrderBy(x => x).ToList();
            Check(names.SequenceEqual(new[] { "a.mp4", "c.mkv", "song.mp3" }), "linked: the kinds switches decide what shows", string.Join(",", names));
            list[0].Audio = false; list[0].Images = true;

            // subfolders off
            list[0].Subfolders = false; ix.Refresh();
            names = ix.Cards("rec001").Select(c => Path.GetFileName(c.Path)).OrderBy(x => x).ToList();
            Check(names.SequenceEqual(new[] { "a.mp4", "b.jpg" }), "linked: without subfolders only the folder itself shows", string.Join(",", names));
            list[0].Subfolders = true; ix.Refresh();

            // taking it off the list: nothing in the folder changes
            list.Clear(); ix.Refresh();
            Check(!ix.Known("rec001") && ix.Cards("rec001").Count == 0 && ix.WatcherCount == 0, "linked: taken off the list, the index forgets it");
            Check(TreeSnapshot(dir) == before, "linked: taking a folder off the list touches nothing in it");
        }

        // ---- a file still being written waits until it has settled
        string live = Path.Combine(dir, "Live"); Directory.CreateDirectory(live);
        string rf = Path.Combine(live, "OBS 2026.mkv");
        File.WriteAllBytes(rf, new byte[100]);
        var clock = DateTime.UtcNow; bool open = true;
        var l2 = new List<LinkedFolder> { new LinkedFolder { Id = "live01", Path = live } };
        var ixl = new LinkedIndex(() => l2, a => a()) { Sync = true, UseWatchers = false, Now = () => clock, CanOpen = p => open };
        File.SetLastWriteTimeUtc(rf, clock);   // written just now
        ixl.Refresh();
        Check(ixl.Cards("live01").Count == 0, "linked: a recording being written is not added yet");
        clock = clock.AddSeconds(4); File.SetLastWriteTimeUtc(rf, clock.AddSeconds(-3)); ixl.Settle();
        Check(ixl.Cards("live01").Count == 0, "linked: still too fresh a few seconds later");
        clock = clock.AddSeconds(10); File.SetLastWriteTimeUtc(rf, clock.AddSeconds(-8)); open = false; ixl.Settle();
        Check(ixl.Cards("live01").Count == 0, "linked: old enough but another program still holds it: wait");
        clock = clock.AddSeconds(4); open = true; ixl.Settle();
        Check(ixl.Cards("live01").Count == 1, "linked: once it has settled and is free, it is added");
        // a second recording that keeps growing: not added while it is written to, added once it has been still for a while
        string second = Path.Combine(live, "OBS 2.mkv");
        File.WriteAllBytes(second, new byte[50]); File.SetLastWriteTimeUtc(second, clock);
        ixl.Note("live01", second); clock = clock.AddSeconds(2); ixl.Settle();
        File.WriteAllBytes(second, new byte[80]); File.SetLastWriteTimeUtc(second, clock);
        ixl.Note("live01", second); clock = clock.AddSeconds(2); ixl.Settle();
        Check(ixl.Cards("live01").Count == 1, "linked: a recording that keeps growing is not added", ixl.Cards("live01").Count.ToString());
        clock = clock.AddSeconds(10); ixl.Note("live01", second); clock = clock.AddSeconds(2); ixl.Settle();
        Check(ixl.Cards("live01").Count == 2, "linked: after it has been still for a while it joins", ixl.Cards("live01").Count.ToString());
        ixl.Dispose();

        // ---- a folder that isn't there: greyed with a reason, no error, and it comes back
        string gone = Path.Combine(dir, "Unplugged");
        var l3 = new List<LinkedFolder> { new LinkedFolder { Id = "gone01", Path = gone } };
        bool exists = false;
        var ixg = new LinkedIndex(() => l3, a => a()) { Sync = true, UseWatchers = false, FolderExists = p => exists };
        int raised = 0; ixg.Changed += () => raised++;
        ixg.Refresh();
        Check(ixg.StateOf("gone01") == LinkedIndex.State.Missing && ixg.Cards("gone01").Count == 0 && ixg.AnyMissing, "linked: a missing folder is marked missing, with no cards and no error");
        Check(LinkedFolders.WhyMissing(gone).Contains("isn't there any more") && LinkedFolders.WhyMissing(@"\\nas\share\clips").Contains("network") && LinkedFolders.WhyMissing(@"Q:\Clips").Contains("Drive Q:"), "linked: plain reasons for a removed folder, a network share and an unplugged drive", LinkedFolders.WhyMissing(@"Q:\Clips"));
        Directory.CreateDirectory(gone); File.WriteAllBytes(Path.Combine(gone, "x.mp4"), new byte[3]); File.SetLastWriteTimeUtc(Path.Combine(gone, "x.mp4"), old);
        exists = true; ixg.Refresh();
        Check(ixg.StateOf("gone01") == LinkedIndex.State.Watching && ixg.Cards("gone01").Count == 1, "linked: when the drive comes back the folder fills in again");
        Check(raised >= 2, "linked: the page is told when a folder goes and when it comes back", raised.ToString());
        ixg.Dispose();

        // ---- overlaps and duplicates
        var all = new List<LinkedFolder> { new LinkedFolder { Id = "outer", Path = rec }, new LinkedFolder { Id = "inner", Path = Path.Combine(rec, "nested") } };
        Check(LinkedFolders.Owner(Path.Combine(rec, "nested", "c.mkv"), all).Id == "inner" && LinkedFolders.Owner(Path.Combine(rec, "a.mp4"), all).Id == "outer", "linked: a file belongs to the deepest folder that holds it");
        all[0].Subfolders = false;
        Check(LinkedFolders.Owner(Path.Combine(rec, "nested", "deeper", "d.mp4"), all)?.Id == "inner" && LinkedFolders.Owner(Path.Combine(rec, "nested", "c.mkv"), new List<LinkedFolder> { all[0] }) == null, "linked: without subfolders a folder holds only what sits in it");
        Check(LinkedFolders.AddProblem(all, rec) != null && LinkedFolders.AddProblem(all, rec + "\\") != null && LinkedFolders.AddProblem(all, Path.Combine(dir, "Other")) == null && LinkedFolders.AddProblem(all, "  ") != null, "linked: the same folder twice is refused, a different one is fine");
        var both = new List<LinkedFolder> { new LinkedFolder { Id = "outer", Path = rec }, new LinkedFolder { Id = "inner", Path = Path.Combine(rec, "nested") } };
        using (var ixo = MakeIndex(both, now))
        {
            ixo.Refresh();
            var o = ixo.Cards("outer").Select(c => Path.GetFileName(c.Path)).ToList(); var i2 = ixo.Cards("inner").Select(c => Path.GetFileName(c.Path)).ToList();
            Check(o.Contains("c.mkv") && i2.Contains("c.mkv") && o.Contains("a.mp4") && !i2.Contains("a.mp4"), "linked: one folder inside another: each shows everything that is in it", string.Join(",", o) + " / " + string.Join(",", i2));
            both[0].History = both[1].History = true;
            Check(ixo.HistoryCards().GroupBy(c => c.Path).All(g => g.Count() == 1), "linked: and a list made of both shows a file once");
            string late = Path.Combine(rec, "nested", "late.mp4"); File.WriteAllBytes(late, new byte[4]); File.SetLastWriteTimeUtc(late, old);
            ixo.Note("outer", late); ixo.Note("inner", late); System.Threading.Thread.Sleep(5); ixo.Now = () => DateTime.UtcNow.AddMinutes(5); ixo.Settle();
            Check(ixo.Cards("outer").Any(c => c.Path == late) && ixo.Cards("inner").Any(c => c.Path == late), "linked: a new file in both is seen by both");
            File.Delete(late);
        }

        // ---- 5,000 files stay quick
        string big = Path.Combine(dir, "Big"); Directory.CreateDirectory(big);
        for (int i = 0; i < 5000; i++) File.WriteAllBytes(Path.Combine(big, "v" + i.ToString("D4") + ".mp4"), new byte[1]);
        foreach (var f in Directory.GetFiles(big)) File.SetLastWriteTimeUtc(f, old);
        var l5 = new List<LinkedFolder> { new LinkedFolder { Id = "big001", Path = big } };
        using (var ix5 = MakeIndex(l5, now))
        {
            var sw = Stopwatch.StartNew(); ix5.Refresh(); sw.Stop();
            int n = ix5.Cards("big001").Count;
            var sw2 = Stopwatch.StartNew(); for (int i = 0; i < 20; i++) ix5.Cards("big001"); sw2.Stop();
            Check(n == 5000 && sw.ElapsedMilliseconds < 8000, "linked: 5,000 files index in a few seconds (" + sw.ElapsedMilliseconds + " ms)", n.ToString());
            Check(sw2.ElapsedMilliseconds < 2500, "linked: reading 5,000 cards again is quick (" + sw2.ElapsedMilliseconds / 20 + " ms each)");
        }

        // ---- real watchers: a new file turns up on its own, the event comes on the posting thread, and watchers go when unlinked
        string wd = Path.Combine(dir, "Watched"); Directory.CreateDirectory(wd);
        var l6 = new List<LinkedFolder> { new LinkedFolder { Id = "wat001", Path = wd } };
        int posts = 0; var postThreads = new HashSet<int>(); int mainThread = Thread.CurrentThread.ManagedThreadId;
        var ixw = new LinkedIndex(() => l6, a => { posts++; a(); }) { DebounceMs = 150, Now = () => DateTime.UtcNow.AddMinutes(10) };   // pretend the clock is ahead so a new file counts as settled
        ixw.CanOpen = p => true;
        int changes = 0; ixw.Changed += () => { Interlocked.Increment(ref changes); lock (postThreads) postThreads.Add(Thread.CurrentThread.ManagedThreadId); };
        ixw.Refresh();
        for (int i = 0; i < 40 && ixw.WatcherCount == 0; i++) Thread.Sleep(50);
        Check(ixw.WatcherCount == 1, "linked: a watching folder has one watcher", ixw.WatcherCount.ToString());
        int before2 = changes;
        for (int i = 0; i < 6; i++) File.WriteAllBytes(Path.Combine(wd, "burst" + i + ".mp4"), new byte[10]);   // a burst of events
        for (int i = 0; i < 80 && ixw.Cards("wat001").Count < 6; i++) { Thread.Sleep(100); try { ixw.Settle(); } catch { } }
        Check(ixw.Cards("wat001").Count == 6, "linked: files that appear are picked up without a rescan", ixw.Cards("wat001").Count.ToString());
        Check(changes - before2 >= 1 && changes - before2 <= 4, "linked: a burst of events makes a few updates, not one each (" + (changes - before2) + ")");
        Check(posts > 0, "linked: the update goes through the window's post (the UI thread), not straight from the watcher");
        l6.Clear(); ixw.Refresh();
        Check(ixw.WatcherCount == 0, "linked: unlinking drops the watcher");
        SectionTests();
        l6.Add(new LinkedFolder { Id = "wat002", Path = wd }); ixw.Refresh();
        for (int i = 0; i < 40 && ixw.WatcherCount == 0; i++) Thread.Sleep(50);
        ixw.Dispose();
        Check(ixw.WatcherCount == 0, "linked: closing the app disposes every watcher");
        try { Directory.Delete(wd, true); Check(true, "linked: and the folder can be deleted (nothing holds it)"); } catch (Exception ex) { Check(false, "linked: and the folder can be deleted (nothing holds it)", ex.Message); }
    }

    // the window side: chips, the default player, no Recycle on a linked card, + Folder on the Folders page, the Downloads chip dedupe
    static void LinkedWindowTests()
    {
        string dir = Path.Combine(root, "linked-win"); Directory.CreateDirectory(dir);
        string clips = Path.Combine(dir, "Clips"); Directory.CreateDirectory(clips);
        string v = Path.Combine(clips, "clip.mp4"); File.WriteAllBytes(v, new byte[] { 1, 2, 3 });
        string im = Path.Combine(clips, "shot.png"); File.WriteAllBytes(im, new byte[] { 1, 2, 3 });
        foreach (var f in Directory.GetFiles(clips)) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-1));
        string before = TreeSnapshot(clips);
        ExplorerMenu.FakeForTest = () => false;
        var wst = new Settings { FilesRoot = Path.Combine(dir, "Files"), WatchDownloads = false };
        var w = new MainWindow(wst, new History(Path.Combine(dir, "h.log")), new Snapshot(Path.Combine(dir, "s.txt"))) { forTest = true };
        try
        {
            w.StartPosition = FormStartPosition.Manual; w.Location = new System.Drawing.Point(-20000, 0); w.Show();
            w.LinkedIndexForTest.Sync = true; w.LinkedIndexForTest.UseWatchers = false;
            int chips0 = w.LinkChipsForTest.Count;
            Check(w.AddLinkedFolder(clips) == null && wst.Linked.Count == 1, "window: linking a folder adds it to the list");
            Check(w.AddLinkedFolder(clips) != null && wst.Linked.Count == 1, "window: the same folder again is refused");
            w.LinkedIndexForTest.Refresh();
            Check(w.LinkChipsForTest.Count == chips0 + 1, "window: the Gallery gets a chip for the folder", chips0 + " -> " + w.LinkChipsForTest.Count);
            w.ShowPageForTest(3);
            string key = wst.Linked[0].ChipKey;
            w.GalleryFilterForTest(key);
            Check(w.GalleryItemsForTest(key).Select(i => Path.GetFileName(i.Path)).OrderBy(x => x).SequenceEqual(new[] { "clip.mp4", "shot.png" }), "window: its chip shows the files where they are");
            Check(!w.GalleryItemsForTest("all").Any(i => i.Path == v) , "window: linked files stay off the All chip");
            Check(!w.GalleryItemsForTest("downloads").Any(i => i.Path == v), "window: and off the Downloads chip (until that is turned on)");
            wst.Linked[0].History = true;
            Check(w.GalleryItemsForTest("downloads").Count(i => i.Path == v) == 1, "window: with 'show in Downloads' on it shows there once");
            wst.Linked[0].History = false;

            // the player: his default player when that switch is on, Refill's own when off
            wst.ExtPlayer = true; w.GalleryOpenForTest(v);
            Check(w.GalleryRouteForTest == "default", "window: with the default-player switch on, a click opens his player", w.GalleryRouteForTest);
            wst.ExtPlayer = false; w.GalleryOpenForTest(v);
            Check(w.GalleryRouteForTest == "player", "window: with it off, Refill's player", w.GalleryRouteForTest);

            // + Folder on the Folders page
            w.ShowPageForTest(2);
            var btn = AllControls(w).OfType<FlatBtn>().FirstOrDefault(b => b.Text == "+ Folder");
            Check(btn != null && AllControls(w).OfType<FlatBtn>().Any(b => b.Text == "+ Type"), "window: + Folder sits beside + Type on the Folders page");

            // the Settings card lists the same folder
            w.ShowPageForTest(9); w.SelectSectionForTest("gallery");
            Check(AllControls(w.SectionForTest("gallery")).OfType<Control>().Any(c => (c.Text ?? "").Contains("Clips")), "window: the Gallery & Player card lists the linked folder");

            // taking it off: the chip goes, the folder and files stay
            w.RemoveLinkedFolder(wst.Linked[0]);
            w.LinkedIndexForTest.Refresh();
            Check(wst.Linked.Count == 0 && w.LinkChipsForTest.Count == chips0, "window: removing it removes the chip");
            Check(TreeSnapshot(clips) == before, "window: and the folder and its files are exactly as they were");
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }

    // 3.0.0: several folders in one Gallery section
    static void SectionTests()
    {
        string home = Path.Combine(root, "sections"), a = Path.Combine(home, "Snips"), b = Path.Combine(home, "Shots"), inB = Path.Combine(b, "Old"); Directory.CreateDirectory(a); Directory.CreateDirectory(inB);
        void Pic(string dir, string name, int daysAgo) { string p = Path.Combine(dir, name); Paint(p, 60, 40, daysAgo); File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddDays(-daysAgo)); File.SetCreationTimeUtc(p, DateTime.UtcNow.AddDays(-daysAgo)); }
        Pic(a, "a1.png", 1); Pic(b, "b2.png", 2); Pic(a, "a3.png", 3); Pic(inB, "b4.png", 4);
        var st = new Settings { FilesRoot = Path.Combine(home, "Files") };
        var one = new LinkedFolder { Id = "one", Path = a, Name = "Screens" }; st.Linked.Add(one); st.Linked.Add(new LinkedFolder { Id = "two", Path = b, In = "one", Images = false }); st.Linked.Add(new LinkedFolder { Id = "lost", Path = inB, In = "nobody" });
        string ini = Path.Combine(home, "s.ini"); st.Save(ini); var back = Settings.Load(ini);
        Check(back.Linked.Count == 3 && back.Linked[1].In == "one" && LinkedFolders.Heads(back.Linked).Count == 2, "section: kept in the settings, and one whose first folder is gone stands alone");
        File.WriteAllText(ini, "files=C:\\x\nlinked=old1|SVIG|Clips|" + a + "\n"); var old = Settings.Load(ini); Check(old.Linked.Count == 1 && old.Linked[0].In == "" && old.Linked[0].Label == "Clips", "section: settings from before still load");
        LinkedFolders.Follow(st.Linked, st.OrganiseIds); Check(st.Linked[1].Images && st.Linked[2].In == "", "section: its switches are for all its folders");
        using (var ix = new LinkedIndex(() => st.Linked.ToList(), x => x()) { Sync = true, UseWatchers = false })
        {
            ix.Refresh(); var cards = ix.Cards(st.Linked);
            Check(string.Join(",", cards.Select(c => Path.GetFileName(c.Path))) == "a1.png,b2.png,a3.png,b4.png", "section: mixed by date, each file once", string.Join(",", cards.Select(c => Path.GetFileName(c.Path))));
        }
        var w = SettingsWindow("sections", 1200, 800);
        try
        {
            var s2 = w.StateForTest; s2.Linked.Clear(); w.LinkedFoldersChangedForTest();
            w.AddLinkedFolder(a, false); w.SelectSectionForTest("gallery"); Application.DoEvents();
            var first = s2.Linked[0]; Check(w.LinkOpenForTest == first.Id, "section: a new folder's card stands open");
            w.AddLinkedFolder(b, false); Application.DoEvents(); var second = s2.Linked[1];
            var rows = w.LinkRowsForTest.ToList(); var kit = w.KitForTest("gallery");
            int Shown() => kit.Rows.Count(r => r.Visible && r.In > 0);
            Check(rows.Count == 2 && w.LinkOpenForTest == second.Id && Shown() == 7, "settings: one linked folder open at a time", Shown().ToString());
            w.PressLinkForTest(second.Id); Application.DoEvents(); Check(Shown() == 0 && rows[0].Text.Height == rows[1].Text.Height, "settings: pressed again it closes, and the rows are equally high");
            w.SearchSettingsForTest("Shots"); Application.DoEvents(); Check(w.LinkOpenForTest == second.Id, "settings: a folder the search leads to opens itself"); w.SearchSettingsForTest("");
            Check(w.AddToSection(first, b) == null && LinkedFolders.Heads(s2.Linked).Count == 1 && w.GalleryItems(first.ChipKey, null) != null && !w.GalleryChipsForTest.Any(c => (c.Tag as string) == second.ChipKey), "section: a folder that was linked by itself moves in, its pill goes");
            Check(w.AddToSection(first, b).Contains("already"), "section: the same folder twice is said");
            w.TakeFromSection(first); Check(s2.Linked.Count == 1 && Paths.Same(s2.Linked[0].Path, b) && s2.Linked[0].Label == "Snips" && s2.Linked[0].Id == first.Id, "section: its first folder taken out, the next one carries the name", s2.Linked[0].Label);
            Check(Directory.GetFiles(home, "*.png", SearchOption.AllDirectories).Length == 4, "section: the files never moved");
        }
        finally { try { w.Close(); w.Dispose(); } catch { } }
    }
}
