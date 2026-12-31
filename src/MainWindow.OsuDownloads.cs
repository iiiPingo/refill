using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Refill
{
    // The Downloads tab: paste a beatmap or skin link, say where it goes, and watch the queue. The same jobs also show on
    // the Downloads page.
    partial class MainWindow
    {
        RowList osuQueue;
        DarkBox osuLinkBox;
        string osuQueueStamp = "";
        static readonly string[] OsuTargetKeys = { "auto", "lazer", "stable", "both" };

        void BuildOsuDownloads(Panel body)
        {
            var o = OsuSettings.Load(st.DownloadDir);
            var k = NewOsuKit(body);

            k.Section("Get a map or skin");
            osuLinkBox = new DarkBox(s) { Size = new Size(S(230), S(34)) };
            osuLinkBox.Box.KeyDown += (x, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; AddOsuLinks(); } };
            k.Row("Link", "A beatmap page, an .osk file or a skin's release page", osuLinkBox, OsuButton(k, "Download", AddOsuLinks, true));
            var target = new Segmented(s, "Auto", "Lazer", "Stable", "Both");
            target.Index = Math.Max(0, Array.IndexOf(OsuTargetKeys, o.Get("osutarget", "auto")));
            target.Picked += i => OsuSettings.Load().Set("osutarget", OsuTargetKeys[i]);
            k.Row("Import into", "Auto picks the osu! that is open", target);
            k.Row("Maps with video", "Bigger downloads", k.Switch(o.Flag("osumapvideo", false), on => OsuSettings.Load().Set("osumapvideo", on)));
            k.Row("Open osu! when done", "Off: the file waits until you open osu!", k.Switch(o.Flag("osulaunch", false), on => OsuSettings.Load().Set("osulaunch", on)));

            k.Section("Queue");
            osuClearBtn = OsuButton(k, "Clear finished", ClearOsuFinished);
            k.Aside(osuClearBtn, false);
            k.Row("Download maps automatically", "Off: a map waits here until you tick it", k.Switch(o.Flag(OsuQueue.AutoKey, false), on =>
            {
                OsuSettings.Load().Set(OsuQueue.AutoKey, on);
                if (on) { OsuQueue.Download(null); if (!forTest) Watcher.EnsureRunning(); }   // what was waiting starts too
                TickOsuQueue();
            }));
            osuGetBtn = OsuButton(k, "Download selected", DownloadTicked, true);
            osuGetBtn.Width = S(180);
            osuGetRow = k.Row("Waiting", "", osuGetBtn);
            osuQueue = new RowList(s) { Width = body.Width, Empty = "Nothing yet. Paste a link above, or drop one here.", Scrolls = false };
            osuQueue.Act += OnOsuQueueAct;
            osuQueue.Menu += (r, at) => OsuQueueMenu(r)?.Pop();
            osuQueue.DeleteKey += RemoveOsuPicked;
            osuQueue.Checked += () =>
            {
                osuTicked.Clear();
                foreach (var r in osuQueue.Rows) if (r.Checkable && r.Check) osuTicked.Add(r.Key);
                ShowOsuWaiting();
            };
            FillOsuQueue();
            k.Wide(osuQueue);
            k.Done();
        }

        readonly HashSet<string> osuTicked = new HashSet<string>();   // ticked rows, kept while the list is read again
        FlatBtn osuGetBtn, osuClearBtn;
        PageRow osuGetRow;

        void ShowOsuWaiting()
        {
            int waiting = osuQueue.Rows.Count(r => r.Checkable);
            osuTicked.IntersectWith(osuQueue.Rows.Where(r => r.Checkable).Select(r => r.Key));
            osuGetBtn.Enabled = osuTicked.Count > 0;
            osuGetRow.Note = waiting == 0 ? "No maps are waiting" : (waiting == 1 ? "1 map is waiting" : waiting + " maps are waiting") + (osuTicked.Count > 0 ? ", " + osuTicked.Count + " ticked" : ". Tick the ones you want");
        }

        void DownloadTicked()
        {
            int n = OsuQueue.Download(osuTicked.ToList());
            osuTicked.Clear();
            if (n > 0) { if (!forTest) Watcher.EnsureRunning(); OsuSay(n == 1 ? "Downloading 1 map." : "Downloading " + n + " maps."); }
            FillOsuQueue();
        }

        // the newest 30 that are over, and every one that isn't: a waiting map must stay where it can be ticked
        internal static List<DlItem> OsuGets()
        {
            int over = 0;
            return DlStore.Load().Where(x => x.Kind == "osu" && !OsuQueue.IsRender(x)).OrderByDescending(x => x.Added).Where(x => x.Unfinished || over++ < 30).ToList();
        }
        static string QueueStamp(List<DlItem> items) => string.Join(";", items.Select(x => x.Id + x.State + x.Name + x.Note + x.Error + x.JobPct));

        void FillOsuQueue()
        {
            var items = OsuGets();
            osuQueueStamp = QueueStamp(items);
            if (osuClearBtn != null) osuClearBtn.Visible = DlStore.Load().Any(x => x.Kind == "osu" && !OsuQueue.IsRender(x) && x.State == "done" && !x.Unfinished);
            var rows = items.Select(x =>
            {
                var row = new RowItem
                {
                    Key = x.Id, Tag = x, Title = x.Name, Right = Glyphs.When(x.Added),
                    Sub = x.State == "error" ? x.Error : x.State == "done" ? x.Note : Downloads.Describe(x),
                    Glyph = Glyphs.Of(Kind.Archives), Tint = Theme.KindTint(Kind.Archives),
                    Progress = x.State == "active" && x.JobPct >= 0 ? x.JobPct / 100f : -1,
                    SubColor = x.State == "error" ? Theme.Red : Color.Empty,
                    Checkable = OsuQueue.Waits(x), Check = OsuQueue.Waits(x) && osuTicked.Contains(x.Id),
                };
                row.Buttons.Add(("remove", Glyphs.Remove, x.Unfinished ? "Cancel it" : "Take it off this list"));
                if (x.State == "error") row.Buttons.Add(("retry", Glyphs.Play, "Try again"));
                return row;
            }).ToList();
            osuQueue.SetRows(rows);
            osuQueue.Height = S(58) * Math.Max(1, rows.Count);
            ShowOsuWaiting();
        }

        void TickOsuQueue()
        {
            if (page != OsuPage || osuQueue == null || osuQueue.IsDisposed) return;
            if (QueueStamp(OsuGets()) != osuQueueStamp) FillOsuQueue();
        }

        void OnOsuQueueAct(RowItem row, string act)
        {
            if (!(row.Tag is DlItem x)) return;
            if (act == "remove") { if (x.Unfinished) Downloads.Cancel(x.Id); else Downloads.Forget(x.Id); }
            else if (act == "retry") Downloads.Retry(st, x.Id);
            else return;
            TickOsuQueue();
        }

        void ClearOsuFinished() { Downloads.ClearFinishedOsu(); FillOsuQueue(); }

        // the picked rows if the clicked one is among them, else the clicked one
        ToolStripDropDown OsuQueueMenu(RowItem row)
        {
            if (!(row.Tag is DlItem x)) return null;
            var picked = OsuPicked(row);
            var m = Menus.Make(s);
            m.Head(picked.Count > 1 ? picked.Count + " selected" : Clip(x.Name), s);
            var item = m.Item("Remove from list", () => ForgetOsu(picked), s);
            item.Enabled = picked.Any(i => !i.Unfinished);
            return m;
        }
        List<DlItem> OsuPicked(RowItem row) =>
            (osuQueue.Selected.Count > 1 && osuQueue.IsSelected(row) ? osuQueue.Selected : (IReadOnlyList<RowItem>)new[] { row }).Select(r => r.Tag).OfType<DlItem>().ToList();

        void RemoveOsuPicked() => ForgetOsu(osuQueue.Selected.Select(r => r.Tag).OfType<DlItem>().ToList());

        // only rows that are over come off; the files stay
        void ForgetOsu(List<DlItem> items)
        {
            var gone = items.Where(x => !x.Unfinished && Downloads.Forget(x.Id) == null).ToList();
            if (gone.Count == 0) return;
            FillOsuQueue();
            OsuSay(gone.Count == 1 ? "Removed " + gone[0].Name + " from the list. The file is still there." : "Removed " + gone.Count + " from the list. The files are still there.");
        }

        void AddOsuLinks()
        {
            var links = Regex.Split(osuLinkBox.Box.Text ?? "", @"\s+").Where(t => t.Length > 0).Select(t => OsuLink.Parse(t, true)).ToList();
            var good = links.Where(l => l.Kind != OsuKind.None).ToList();
            if (good.Count == 0) { OsuSay(links.Count == 0 ? "Paste a link first." : "That isn't a beatmap or skin link."); return; }
            osuLinkBox.Box.Text = "";
            foreach (var l in good) OsuTakeLink(l);
        }

        // Mega and MediaFire have no direct file: the page opens in the browser, and the .osk can be dropped here after
        void OsuTakeLink(OsuLink l)
        {
            if (l.Kind == OsuKind.Browser)
            {
                OsuSay("This one opens in your browser. Drop the .osk on this page once it's downloaded.");
                if (!forTest) OpenPath(l.Url);
                return;
            }
            var added = OsuQueue.AddLink(st, l);
            if (added != null && !OsuQueue.Waits(added) && !forTest) Watcher.EnsureRunning();   // it does the downloading
            OsuSay(added == null ? "That one is already in the queue." : OsuQueue.Waits(added) ? "Added to the queue. Tick it and press Download selected." : "Added to the queue.");
            TickOsuQueue();
        }

        public IReadOnlyList<RowItem> OsuQueueRowsForTest => osuQueue.Rows;
        public RowList OsuQueueForTest => osuQueue;
        public FlatBtn OsuGetButtonForTest => osuGetBtn;
        public void OsuDownloadTickedForTest() => DownloadTicked();
        public FlatBtn OsuClearForTest => osuClearBtn;
        public void OsuClearFinishedForTest() => ClearOsuFinished();
        public ToolStripDropDown OsuQueueMenuForTest(RowItem r) => OsuQueueMenu(r);
        public void OsuDeleteKeyForTest() => RemoveOsuPicked();
        public void OsuAddForTest(string text) { osuLinkBox.Box.Text = text; AddOsuLinks(); }
    }
}
