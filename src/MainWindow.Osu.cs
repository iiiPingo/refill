using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // The osu! page (only with osu mode on): four tabs. Replays (MainWindow.OsuList.cs), Skins (the mixer), Practice
    // (MainWindow.OsuPractice.cs) and Downloads (MainWindow.OsuDownloads.cs). Each tab is a panel of its own, laid out by
    // PageKit, that the page scrolls.
    partial class MainWindow
    {
        const int OsuPage = 11;
        public const int OsuReplaysTab = 0, OsuSkinsTab = 1, OsuPracticeTab = 2, OsuDownloadsTab = 3;
        Panel osuPage, osuBody; Label osuSub; Segmented osuTabs; PageKit osuKit;
        int osuTab;
        bool osuOn;
        // his own types as shown in tiles, cards and menus: the osu! one only while osu mode is on (files still sort into it)
        IEnumerable<CustomType> MyTypes => st.Custom.Where(c => osuOn || !c.IsOsu);

        static readonly string[] OsuTabNames = { "Replays", "Skins", "Practice", "Downloads" };
        static readonly string[] OsuTabSubs =
        {
            "Pick a replay, set the look, render it.",
            "Mix a skin and see it move.",
            "Make a practice difficulty of any map.",
            "Paste a map or skin link. It's checked and handed to osu!.",
        };

        void BuildOsu()
        {
            osuOn = OsuSettings.Load().On;
            var p = NewPage("osu!", "", out osuSub);
            osuPage = p;
            Slim(p);
            p.Resize += (o, e) => SizeOsuBody();
            p.ClientSizeChanged += (o, e) => SizeOsuBody();
            p.VisibleChanged += (o, e) => { try { if (p.Visible) BsStart(); else BsStop(); } catch (Exception ex) { Log.Crash(ex); } };
            FillOsu();
        }

        void SizeOsuBody()
        {
            if (osuBody == null || osuBody.IsDisposed || osuPage.Width < S(200)) return;
            int w = PageRoom(osuPage);
            if (w > S(200) && osuBody.Width != w) osuBody.Width = w;
        }

        // builds the chosen tab again; the page stays where it was scrolled
        void FillOsu()
        {
            var p = osuPage;
            var keep = p.AutoScrollPosition;
            osuSub.Text = OsuTabSubs[osuTab];
            if (osuTab != OsuPracticeTab) BsStop();
            p.SuspendLayout();
            p.AutoScrollPosition = Point.Empty;
            foreach (var c in p.Controls.Cast<Control>().Skip(2).ToList()) { p.Controls.Remove(c); c.Dispose(); }
            osuList = null; osuHero = null; osuListRow = null; osuKit = null; osuQueue = null;
            osuTabs = new Segmented(s, OsuTabNames) { Location = new Point(0, S(72)) };
            osuTabs.Index = osuTab;
            osuTabs.Picked += i => OsuShowTab(i);
            p.Controls.Add(osuTabs);
            var body = osuBody = new SPanel { Location = new Point(0, osuTabs.Bottom + S(16)), Size = new Size(Math.Max(S(480), PageRoom(p)), S(120)), BackColor = Theme.Bg };
            p.Controls.Add(body);
            p.ResumeLayout();
            try
            {
                if (osuTab == OsuSkinsTab) BuildOsuMix(body);
                else if (osuTab == OsuPracticeTab) BuildOsuPractice(body);
                else if (osuTab == OsuDownloadsTab) BuildOsuDownloads(body);
                else BuildOsuReplays(body);
            }
            catch (Exception ex) { Log.Crash(ex); osuSub.Text = ex.Message; }
            HookDrop(p);
            try { p.AutoScrollPosition = new Point(-keep.X, -keep.Y); } catch (Exception hid) { Log.Hidden(hid); }
        }

        void OsuShowTab(int tab)
        {
            if (tab == osuTab) return;
            osuTab = tab;
            osuPage.AutoScrollPosition = Point.Empty;
            // after the click has finished with the control that asked (it is about to be disposed)
            if (IsHandleCreated && !forTest) BeginInvoke((Action)(() => { FillOsu(); osuPage.AutoScrollPosition = Point.Empty; }));
            else FillOsu();
        }

        PageKit NewOsuKit(Panel body)
        {
            var k = new PageKit(body, s, 0);
            k.LaidOut += () => { if (!body.IsDisposed) body.Height = k.Bottom + S(24); };
            return osuKit = k;
        }

        // a button on this page: a failure says why in the page's subtitle instead of vanishing
        FlatBtn OsuButton(PageKit k, string text, Action act, bool primary = false) =>
            k.Button(text, () => { try { act(); } catch (Exception ex) { Log.Crash(ex); OsuSay(ex.Message); } }, primary);

        void OsuSay(string text) { if (osuSub != null && !osuSub.IsDisposed) osuSub.Text = text; }

        // work from another thread lands on the window's
        void OsuPost(Action a)
        {
            try { if (!IsDisposed && IsHandleCreated) BeginInvoke(a); }
            catch (InvalidOperationException) { }
        }

        // ------------------------------------------------------------ drop a replay, a skin or (Practice) a map on the page
        // Always a copy: the file stays where it was, and it is never sorted away
        static bool OsuDroppable(string f, bool practice)
        {
            string ext = (Path.GetExtension(f) ?? "").ToLowerInvariant();
            if (ext == ".osr" || ext == ".osk") return File.Exists(f);
            return practice && BsDroppable(new[] { f }) != null;
        }

        string[] OsuDropFiles(IDataObject data) =>
            (data.GetData(DataFormats.FileDrop) as string[] ?? new string[0]).Where(f => OsuDroppable(f, osuTab == OsuPracticeTab && BsAddon.Installed)).ToArray();

        List<OsuLink> OsuDropLinks(IDataObject data) => data.GetDataPresent(DataFormats.FileDrop) ? new List<OsuLink>()
            : DroppedLinks(data).Select(u => OsuLink.Parse(u, osuTab == OsuDownloadsTab)).Where(l => l.Kind != OsuKind.None).ToList();

        DragDropEffects OsuDragEffect(DragEventArgs e) => OsuDropFiles(e.Data).Length > 0 || OsuDropLinks(e.Data).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;

        string OsuDropSay(IDataObject data)
        {
            var files = OsuDropFiles(data);
            if (files.Length == 0) return "Drop to download";
            return files.Any(f => f.EndsWith(".osr", StringComparison.OrdinalIgnoreCase)) ? "Drop to use this replay"
                : files.Any(f => f.EndsWith(".osk", StringComparison.OrdinalIgnoreCase)) ? "Drop to add this skin" : "Drop to open this map";
        }

        void OsuDrop(DragEventArgs e)
        {
            var files = OsuDropFiles(e.Data);
            var links = OsuDropLinks(e.Data);
            if (files.Length == 0 && links.Count == 0) { e.Effect = DragDropEffects.None; return; }
            e.Effect = DragDropEffects.Copy;
            Action run = () =>
            {
                try
                {
                    if (links.Count > 0) { OsuShowTab(OsuDownloadsTab); foreach (var l in links) OsuTakeLink(l); return; }
                    string skin = files.FirstOrDefault(f => f.EndsWith(".osk", StringComparison.OrdinalIgnoreCase));
                    var replays = files.Where(f => f.EndsWith(".osr", StringComparison.OrdinalIgnoreCase)).ToList();
                    if (skin != null) ImportOsk(skin);
                    if (replays.Count > 0) UseReplays(replays);
                    else if (skin == null && BsDroppable(files) is string map) BsOpen(map);
                }
                catch (Exception ex) { Log.Crash(ex); OsuSay(ex.Message); }
            };
            if (forTest) run(); else BeginInvoke(run);   // Explorer isn't kept waiting
        }

        // from the window's timer and when Refill is asked to show: the page comes and goes with osu mode,
        // and a popup's "Edit look" lands on its replay
        void TakeOsu()
        {
            bool on = OsuSettings.Load().On;
            if (on != osuOn)
                Behind(() => { osuOn = on; if (!on && page == OsuPage) ShowPage(0); if (SetUp) { RebuildFolders(); RefreshCards(); } Invalidate(); });
            TickKept();
            TickOsuQueue();
            // Practice follows osu! only while it is on screen
            if (BsOnScreen) BsStart(); else BsStop();
            string replay = OsuOpen.Take();
            if (replay == null || !osuOn || !SetUp) return;
            osuReplay = replay; osuPicked = true; osuHeroSays = "";
            osuTab = OsuReplaysTab;
            FillOsu();
            ShowPage(OsuPage);
        }

        public void OsuTabForTest(int tab) { osuTab = tab; FillOsu(); }
        public PageKit OsuKitForTest => osuKit;
    }
}
