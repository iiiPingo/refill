using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // Video links on the Downloads page: a pasted link to a page is looked at by yt-dlp (off the UI thread, cancellable), and the
    // menu then offers the video first, with its quality choices, before the older "pictures" and "file" choices.
    partial class MainWindow
    {
        Segmented dlVideoPick;

        internal Func<string, VideoGrab.Auth, CancellationToken, VideoInfo> VideoProbeForTest;   // tests: a saved answer instead of yt-dlp
        internal ToolStripDropDown PageMenuForTest;                                               // tests: the menu that would be on screen
        internal List<string> PageMenusSeenForTest = new List<string>();                          // tests: the first line of each menu, in order

        // a link to a page. Returns true when it was dealt with here (a menu is up, or the link went to Pour).
        // quality: "ask", or one he just picked; null = the one in Settings
        bool PageLink(DlRequest r, Action added, string quality = null)
        {
            string want = quality ?? st.VideoQuality;
            string link = r.Url;
            bool videoSite = Uri.TryCreate(link, UriKind.Absolute, out var u) && ClipCatch.IsVideoHost(u.Host);
            if (st.VideoLinks == "pour")
            {
                // Settings sends video links to Pour: the link goes there, the page choices stay for anything else
                string pour = videoSite ? (PourFindForTest != null ? PourFindForTest() : PourLink.Find()) : null;
                if (pour != null && !forTest && PourLink.Send(link, pour)) { DlFlash("Sent to Pour."); added?.Invoke(); return true; }
                if (pour != null && forTest) { PourSentForTest = link; added?.Invoke(); return true; }
                ShowMenu(BuildPageMenu(r, added, null, "", null), Cursor.Position);
                return true;
            }
            bool have = VideoGrab.Ready || VideoProbeForTest != null;
            var at = Cursor.Position;
            if (!have)
            {
                // no video engine yet: a known video site offers to get it (size and licence asked first); other pages keep the old menu
                ShowMenu(BuildPageMenu(r, added, null, videoSite ? "get" : "", null), at);
                return true;
            }
            // a known video site and a quality picked in Settings: nothing to ask. One video's own link starts at once; anything
            // that may hold several (a post, a playlist) is looked at first, without a menu
            bool quiet = videoSite && want != "ask";
            if (quiet && OneVideo(link))
            {
                r.Mode = "video"; r.Quality = VideoQ.Norm(want); r.Index = 0;
                StartAdds(new List<DlRequest> { r }, added);
                return true;
            }
            var cts = new CancellationTokenSource();
            var busy = BuildPageMenu(r, added, null, "busy", () => { try { cts.Cancel(); } catch (Exception hid) { Log.Hidden(hid); } });
            if (quiet) { DlFlash("Looking for the video…"); RefreshDownloads(true); }
            else ShowMenu(busy, at);
            if (!forTest && !quiet)
            {   // he closed the menu: nobody waits for the answer, so the check stops too
                var shut = new System.Windows.Forms.Timer { Interval = 500 };
                shut.Tick += (o, e) =>
                {
                    if (!IsDisposed && KitMenu.IsOpen(busy)) return;
                    shut.Dispose();
                    try { cts.Cancel(); } catch (Exception hid) { Log.Hidden(hid); }
                };
                shut.Start();
            }
            var auth = new VideoGrab.Auth { Cookie = r.Cookie ?? "", Referer = r.Referer ?? "", Agent = r.Agent ?? "" };
            Task.Run(() =>
            {
                try { return (VideoProbeForTest ?? ((a, b, c) => VideoGrab.Probe(a, b, c)))(link, auth, cts.Token); }
                catch (OperationCanceledException) { return null; }
                catch (Exception ex) { Log.Crash(ex); return new VideoInfo { Status = VideoInfo.Error, Message = "Couldn't check the page for a video." }; }
            }).ContinueWith(t =>
            {
                var info = t.Status == TaskStatus.RanToCompletion ? t.Result : null;
                if (info == null || cts.IsCancellationRequested || IsDisposed || !IsHandleCreated) return;
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (IsDisposed || cts.IsCancellationRequested) return;
                        if (!forTest && !quiet && !KitMenu.IsOpen(busy)) return;   // he closed the menu: nothing opens by itself
                        // a video, and Settings says which quality: it starts, nothing more to pick (a long playlist still asks)
                        if (info.Found && want != "ask")
                        {
                            if (!forTest) KitMenu.Shut(busy);
                            var all = info.Items.Where(i => !i.Picture).ToList();
                            if (all.Count > 0)
                            {
                                bool list = info.Status != VideoInfo.Single && info.Status != VideoInfo.Multi;
                                if (!list || AskMany(all.Count)) StartVideos(r, info, all, VideoQ.Norm(want), added);
                                return;
                            }
                        }
                        var final = BuildPageMenu(r, added, info, "", () => { try { cts.Cancel(); } catch (Exception hid) { Log.Hidden(hid); } });
                        ShowMenu(final, at);
                    }));
                }
                catch (Exception hid) { Log.Hidden(hid); }
            });
            return true;
        }

        // ------------------------------------------------------------ what to take from a video link, before anything starts
        // one link to a video site in the box, and Refill is the one to download it
        bool VideoInBox()
        {
            if (st.VideoLinks == "pour" || !(VideoGrab.Ready || VideoProbeForTest != null)) return false;
            var links = Downloads.LinksIn(dlBox.Box.Text);
            return links.Count == 1 && Downloads.LooksLikePage(links[0]) && !GalleryGrab.IsReddit(links[0]) && Uri.TryCreate(links[0], UriKind.Absolute, out var u) && ClipCatch.IsVideoHost(u.Host);
        }

        ToolStripDropDown dlPick;
        // the menu under the Download button: after a paste, and when the mouse rests on the button
        internal bool OfferQuality()
        {
            if (!VideoInBox()) return false;
            if (dlPick != null && KitMenu.IsOpen(dlPick)) return true;
            var m = Menus.Make(s);
            m.Head("Download as", s);
            string mine = VideoQ.Norm(st.VideoQuality);
            foreach (var id in VideoQ.Ids) { var q = id; m.Item(q == "best" ? "Video, best quality" : VideoQ.Height(q) > 0 ? "Video, " + VideoQ.Label(q) : VideoQ.Label(q), () => AddFromBox(q), s, q == mine); }
            m.Tag = (Action<Point>)(p => { if (OnAddBtn(p)) AddFromBox(); });   // Download itself was pressed, under the menu's shadow
            dlPick = m;
            ShowMenu(m, dlAddBtn.PointToScreen(new Point(dlAddBtn.Width - dlAddBtn.Inset, dlAddBtn.Height + S(6))));
            return true;
        }

        System.Windows.Forms.Timer dlPickT;
        int dlPickShut;
        bool OnAddBtn(Point p) => dlAddBtn.IsHandleCreated && dlAddBtn.Visible && dlAddBtn.RectangleToScreen(dlAddBtn.ClientRectangle).Contains(p);
        // runs only while the mouse is on the button or on the menu it opened
        void WatchQuality()
        {
            if (forTest || dlPickT != null || Form.ActiveForm != this || Environment.TickCount - dlPickShut < 700 || !VideoInBox()) return;
            int on = 0, off = 0; bool shown = false;
            var t = dlPickT = new System.Windows.Forms.Timer { Interval = 100 };
            void End() { t.Dispose(); if (ReferenceEquals(dlPickT, t)) dlPickT = null; if (shown) dlPickShut = Environment.TickCount; }
            t.Tick += (o, e) =>
            {
                try
                {
                    var p = Cursor.Position;
                    if (IsDisposed || page != PDownloads) { End(); return; }
                    if (!shown)
                    {
                        if (!OnAddBtn(p) || MouseButtons != MouseButtons.None || Form.ActiveForm != this) { End(); return; }
                        if (++on >= 3) { shown = OfferQuality(); if (!shown) End(); }
                        return;
                    }
                    if (!KitMenu.IsOpen(dlPick)) { End(); return; }
                    off = OnAddBtn(p) || KitMenu.Under(dlPick, p) ? 0 : off + 1;
                    if (off >= 5) { KitMenu.Shut(dlPick); End(); }
                }
                catch (Exception ex) { Log.Crash(ex); End(); }
            };
            t.Start();
        }

        // the link names exactly one YouTube video
        internal static bool OneVideo(string link)
        {
            if (!Uri.TryCreate(link, UriKind.Absolute, out var u)) return false;
            string h = u.Host.ToLowerInvariant(), p = u.AbsolutePath;
            if (h == "youtu.be") return p.Length > 1;
            if (h != "youtube.com" && !h.EndsWith(".youtube.com")) return false;
            return p == "/watch" && System.Text.RegularExpressions.Regex.IsMatch(u.Query, "[?&]v=[^&]") || p.StartsWith("/shorts/") && p.Length > 8 || p.StartsWith("/live/") && p.Length > 6;
        }

        internal string PourSentForTest;
        internal Func<string> PourFindForTest;
        public void AddLinksForTest(params string[] links) => AddLinks(links.ToList());
        public void QueueConvertForTest(List<ConvertJob> jobs, string target) => StartConvert(jobs, target, null);

        // opened from a popup ("21 files downloaded"): the Downloads page narrowed to what the popup was about
        HashSet<string> dlOnly;
        void TakeDlFocus()
        {
            var ids = DlFocus.Take();
            if (ids.Count == 0 || dlSearch == null) return;
            dlSearch.Box.Text = ""; if (dlFilter != null) dlFilter.Index = 0;
            dlFind = "";
            dlOnly = new HashSet<string>(ids);
            ShowPage(PDownloads);
            DlFlash("Showing the downloads from that popup. Search or pick a filter to see them all.");
            RefreshDownloads(true);
        }

        void ShowMenu(ToolStripDropDown m, Point at)
        {
            PageMenuForTest = m;
            var first = m.Items.Cast<ToolStripItem>().FirstOrDefault();
            PageMenusSeenForTest.Add(first?.Text ?? "");
            if (forTest) return;
            m.PopAt(at);
        }

        static string SizeNote(long b) => b > 0 ? " · " + Fmt.Bytes(b) : "";

        // state: "" the finished answer (info), "busy" still looking, "get" the engine is missing
        ToolStripDropDown BuildPageMenu(DlRequest r, Action added, VideoInfo info, string state, Action chose)
        {
            var m = Menus.Make(s);
            Func<Action, Action> pick = a => () => { chose?.Invoke(); a(); };
            string host = Downloads.HostOf(r.Url);
            if (info != null && info.Found)
            {
                var items = info.Items.Where(i => !i.Picture).ToList();
                if (info.Status == VideoInfo.Single)
                {
                    var one = items[0];
                    m.Head(info.Title.Length > 0 ? Cut(info.Title, 42) : "Video on this page", s);
                    m.Item("Download the video" + " · Best" + SizeNote(one.SizeFor("best")), pick(() => StartVideos(r, info, items, "best", added)), s, true);
                    int top = one.MaxHeight;
                    foreach (var q in new[] { "1080", "720", "480" })
                        if (top == 0 || top >= VideoQ.Height(q) || one.Formats.Count == 0)
                            m.Item(VideoQ.Label(q) + SizeNote(one.SizeFor(q)), pick(() => StartVideos(r, info, items, q, added)), s);
                    m.Item(VideoQ.Label("mp3") + SizeNote(one.SizeFor("mp3")), pick(() => StartVideos(r, info, items, "mp3", added)), s);
                }
                else if (info.Status == VideoInfo.Multi)
                {
                    m.Head(items.Count + " videos in this post", s);
                    m.Item("Download all " + items.Count + " videos", pick(() => StartVideos(r, info, items, "best", added)), s, true);
                    foreach (var it in items)
                    {
                        var one = it;
                        m.Item(one.Label + SizeNote(one.SizeFor("best")), pick(() => StartVideos(r, info, new List<VideoItem> { one }, "best", added)), s);
                    }
                    m.Item("All of them as audio (MP3)", pick(() => StartVideos(r, info, items, "mp3", added)), s);
                }
                else   // a playlist or a channel: many, so it asks before it queues them
                {
                    int n = items.Count;
                    m.Head((info.Title.Length > 0 ? Cut(info.Title, 36) + ": " : "Playlist: ") + n + " videos", s);
                    m.Item("Download all " + n + " videos…", pick(() => { if (AskMany(n)) StartVideos(r, info, items, "best", added); }), s, true);
                    m.Item("All of them as audio (MP3)…", pick(() => { if (AskMany(n)) StartVideos(r, info, items, "mp3", added); }), s);
                    var first = items[0];
                    m.Item("Just the first one", pick(() => StartVideos(r, info, new List<VideoItem> { first }, "best", added)), s);
                }
                m.Sep(s);
            }
            else
            {
                m.Head("That looks like a web page", s);
                if (state == "busy") { var it = m.Item("Looking for a video…", () => { }, s); it.Enabled = false; }
                else if (state == "get") m.Item("Get Video sites, to look for a video…", pick(() => GetEngineThen(EnginePacks.Get("video"), () => AddLinks(new List<string> { r.Url }, added))), s, true);
                else if (info != null && info.Message.Length > 0)
                {
                    var note = m.Item(info.Message, () => { }, s);   // "This post has no video", "wants you signed in", "protected (DRM)"
                    note.Enabled = false;
                }
                m.Sep(s);
            }
            m.Item("Get the pictures on it", pick(() => { r.Mode = "gallery"; StartAdds(new List<DlRequest> { r }, added); }), s, info == null && state != "get" ? true : false);
            m.Item("Download it as a file", pick(() => { r.Mode = "file"; StartAdds(new List<DlRequest> { r }, added); }), s);
            return m;
        }

        static string Cut(string t, int n) => t.Length <= n ? t : t.Substring(0, n - 1).TrimEnd() + "…";

        bool AskMany(int n)
        {
            if (forTest) return AskManyForTest != null ? AskManyForTest(n) : true;
            using (var d = new DarkConfirm("Queue " + n + " videos?", "This page is a playlist. Refill downloads all " + n + " of them, two at a time, into your Downloads. You can cancel any of them from the list.", "Queue them", s))
                return d.ShowDialog(this) == DialogResult.OK;
        }
        internal Func<int, bool> AskManyForTest;

        DlRequest VideoRequest(DlRequest page, VideoInfo info, VideoItem it, string quality, bool several)
        {
            bool own = it.Url.Length > 0 && !string.Equals(it.Url, page.Url, StringComparison.Ordinal) && Downloads.IsWebLink(it.Url) && info.Status != VideoInfo.Single;
            string title = it.Title.Length > 0 ? it.Title : info.Title;
            if (several && it.Index > 0 && info.Items.Count(x => x.Title == it.Title) > 1) title += " " + it.Index;
            return new DlRequest
            {
                Mode = "video", Quality = quality, Url = own ? it.Url : page.Url, Index = own ? 0 : it.Index, Title = title,
                Referer = page.Referer, Cookie = page.Cookie, Agent = page.Agent, Dir = page.Dir, Source = "",
            };
        }

        void StartVideos(DlRequest page, VideoInfo info, List<VideoItem> items, string quality, Action added)
        {
            var reqs = items.Select(i => VideoRequest(page, info, i, quality, items.Count > 1)).ToList();
            StartAdds(reqs, added);
        }

        // ------------------------------------------------------------ the engine
        void GetEngineThen(EnginePack pack, Action then)
        {
            if (pack == null) return;
            if (EnginePacks.Ready(pack)) { then?.Invoke(); return; }
            if (!forTest)
                using (var d = new DarkConfirm("Download " + pack.Name + "?", pack.What + " About " + pack.SizeMB + " MB, licence " + pack.Licence + ".", "Download", s))
                    if (d.ShowDialog(this) != DialogResult.OK) return;
            InstallPacks(new List<EnginePack> { pack }, () => { RefreshEngineRows(); then?.Invoke(); });
        }

        // a failed download row that only needs an engine: ask, get it, then try the row again
        void GetEngineForDownload(DlItem it)
        {
            var pack = EnginePacks.Get(it.Need);
            if (pack == null) return;
            GetEngineThen(pack, () => DlDo(() => Downloads.Retry(st, it.Id), "Couldn't start it"));
        }

        // the engine row's Update: yt-dlp checks and replaces itself
        void UpdateVideoEngine()
        {
            if (EnginePacks.Installed(EnginePacks.Get("video")) == null) { DarkDialog.Tell(this, "Video sites", "Refill's own copy isn't installed. Pick Download first.", s); return; }
            using (var d = new DarkConfirm("Update Video sites?", "yt-dlp looks for a newer version on its own page, checks it, and replaces itself. Sites change often, so an update fixes most 'couldn't get a video' errors.", "Update", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            Task.Run(() => VideoGrab.UpdateSelf(CancellationToken.None)).ContinueWith(t => Ui(() =>
            {
                RefreshEngineRows();
                DarkDialog.Tell(this, "Video sites", t.Status == TaskStatus.RanToCompletion ? t.Result : "Couldn't update just now. Try again later.", s);
            }));
        }
    }
}
