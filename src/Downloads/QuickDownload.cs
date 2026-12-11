using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // The Quick Download window's thinking, kept apart from the window so the tests can check it.
    static class QuickDl
    {
        public const int MaxRecent = 5;

        // galleries go straight in (they have their own picker on the page); single files, hoster links and torrents ask
        public static bool Worth(Settings st, DlRequest r)
        {
            if (!st.DlQuick || r == null || r.Mode == "gallery") return false;
            string u = (r.Url ?? "").Trim();
            return Downloads.IsTorrent(u) || Downloads.IsWebLink(u);
        }

        public static bool IsTorrent(DlRequest r) => Downloads.IsTorrent((r.Url ?? "").Trim());

        // the name the box starts with
        public static string StartName(DlRequest r)
        {
            string n = Downloads.CleanName(r.Name ?? "");
            if (n.Length > 0) return n;
            string u = (r.Url ?? "").Trim();
            if (Downloads.IsMagnet(u)) return Downloads.MagnetName(u);
            if (File.Exists(u)) return Path.GetFileNameWithoutExtension(u);
            return Downloads.NameFromUrl(u);
        }

        // where it comes from, in a few words: "Browser · example.com"
        public static string Source(DlRequest r)
        {
            string u = (r.Url ?? "").Trim();
            string where = Downloads.IsMagnet(u) ? "Magnet link" : File.Exists(u) ? "Torrent file" : Downloads.HostOf(u);
            string from = (r.Source ?? "").Trim();
            return from.Length > 0 && !string.Equals(from, where, StringComparison.OrdinalIgnoreCase) ? from + " · " + where : where;
        }

        // how it will be fetched: through the debrid service, on this PC, or straight from the site
        public static string Route(Settings st, DlRequest r)
        {
            string u = (r.Url ?? "").Trim();
            bool torrent = Downloads.IsTorrent(u);
            if (torrent && st.HasDebrid && r.Mode != "torrent") return "Through " + DebridClient.ProviderDisplayName(st.Debrid);
            if (torrent) return "Torrent on this PC, the people sharing it can see your IP";
            if (st.HasDebrid && st.DlHosters && r.Mode != "file" && DebridClient.IsHoster(u, st.Debrid)) return "Unlocked with " + DebridClient.ProviderDisplayName(st.Debrid);
            return "";
        }

        public static List<string> Recent(Settings st) =>
            (st.DlRecent ?? "").Split('|').Select(x => x.Trim()).Where(x => x.Length > 0).Take(MaxRecent).ToList();

        // the folder buttons: the downloads folder first, then recent folders that still exist (no repeats)
        public static List<string> Folders(Settings st, int max = 4)
        {
            var list = new List<string> { st.DownloadDir };
            foreach (var d in Recent(st))
            {
                if (list.Count >= max) break;
                if (list.Any(x => Paths.Same(x, d))) continue;
                try { if (!Directory.Exists(d)) continue; } catch { continue; }
                list.Add(d);
            }
            return list;
        }

        // the recent list with this folder at the front (the downloads folder itself isn't "recent")
        public static string Remember(string recent, string dir, string downloads)
        {
            var list = (recent ?? "").Split('|').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            dir = (dir ?? "").Trim().Replace("|", "");
            if (dir.Length == 0 || Paths.Same(dir, downloads)) return string.Join("|", list.Take(MaxRecent));
            list.RemoveAll(x => Paths.Same(x, dir));
            list.Insert(0, dir);
            return string.Join("|", list.Take(MaxRecent));
        }

        public static bool Watched(Settings st, string dir) => st.WatchedFolders().Any(w => Paths.Same(w, dir));

        public static string Short(string dir)
        {
            string n = Path.GetFileName((dir ?? "").TrimEnd('\\', '/'));
            return n.Length > 0 ? n : dir;
        }

        // the request as the window leaves it
        public static DlRequest Build(DlRequest r, string name, string dir, bool sort, bool paused, Settings st)
        {
            var o = new DlRequest
            {
                Url = r.Url, Referer = r.Referer, Cookie = r.Cookie, Agent = r.Agent, Source = r.Source, Mode = r.Mode, Title = r.Title,
                Images = r.Images, Paused = paused, NoSort = !sort, SizeHint = r.SizeHint,
                Dir = Paths.Same(dir, st.DownloadDir) ? "" : dir,
            };
            string clean = Downloads.CleanName(name ?? "");
            // a file keeps its type when only the name part was changed
            string ext = Path.GetExtension(StartName(r));
            if (clean.Length > 0 && ext.Length > 0 && !IsTorrent(r) && !clean.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && Path.GetExtension(clean).Length == 0) clean += ext;
            o.Name = IsTorrent(r) ? (r.Name ?? "") : clean;
            return o;
        }

        // saves the folder as recent (another window or the watcher may have saved settings since)
        public static void SaveRecent(string dir)
        {
            try
            {
                var st = Settings.Load();
                string next = Remember(st.DlRecent, dir, st.DownloadDir);
                if (next == st.DlRecent) return;
                st.DlRecent = next;
                st.Save();
                Native.PostMessage(Native.HWND_BROADCAST, Native.WM_CHANGED, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        public static void TurnOff()
        {
            try
            {
                var st = Settings.Load();
                st.DlQuick = false;
                st.Save();
                Native.PostMessage(Native.HWND_BROADCAST, Native.WM_CHANGED, IntPtr.Zero, IntPtr.Zero);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // the size (and the site's own file name) without downloading it: a HEAD, then a one-byte GET for sites that refuse HEAD
        public static (long size, string name) Probe(DlRequest r, int timeoutMs = 6000)
        {
            string u = (r.Url ?? "").Trim();
            if (!u.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return (-1, "");
            foreach (bool head in new[] { true, false })
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(u);
                    req.Method = head ? "HEAD" : "GET";
                    if (!head) req.AddRange(0, 0);
                    req.Timeout = req.ReadWriteTimeout = timeoutMs;
                    req.AllowAutoRedirect = true;
                    req.UserAgent = (r.Agent ?? "").Length > 0 ? r.Agent : "Refill";
                    if ((r.Referer ?? "").Length > 0) req.Referer = r.Referer;
                    if ((r.Cookie ?? "").Length > 0) req.Headers["Cookie"] = r.Cookie.Replace("\r", "").Replace("\n", "");
                    using (var res = (HttpWebResponse)req.GetResponse())
                    {
                        long size = res.ContentLength;
                        string range = res.Headers["Content-Range"] ?? "";
                        int slash = range.LastIndexOf('/');
                        if (!head) size = slash > 0 && long.TryParse(range.Substring(slash + 1), out long all) ? all : res.StatusCode == HttpStatusCode.OK ? res.ContentLength : -1;
                        string name = NameFromDisposition(res.Headers["Content-Disposition"]);
                        if (size > 0 || name.Length > 0) return (size, name);
                    }
                }
                catch { }
            }
            return (-1, "");
        }

        public static string NameFromDisposition(string cd)
        {
            if (string.IsNullOrEmpty(cd)) return "";
            var m = System.Text.RegularExpressions.Regex.Match(cd, @"filename\*\s*=\s*(?:UTF-8|utf-8)''([^;]+)");
            if (m.Success) { try { return Downloads.CleanName(Uri.UnescapeDataString(m.Groups[1].Value.Trim().Trim('"'))); } catch { } }
            m = System.Text.RegularExpressions.Regex.Match(cd, @"filename\s*=\s*""?([^"";]+)""?");
            return m.Success ? Downloads.CleanName(m.Groups[1].Value.Trim()) : "";
        }

        public static string Size(long b) => b > 0 ? Fmt.Bytes(b) : "";
    }

    // A small window for one new download: name, where it goes, whether Refill sorts it, then Download or Add paused.
    // From the browser it opens on its own (no main window needed); from the Downloads page it opens over the window.
    sealed class QuickWindow : Form
    {
        readonly float s;
        readonly Settings st;
        readonly DlRequest req;
        readonly DarkBox name;
        readonly FolderChips chips;
        readonly Toggle sort;
        readonly FlatBtn go, paused;
        readonly Label off;
        readonly Font fTitle, fSub, fLabel, fX;
        string sub = "", route = "";
        Point drag;
        bool dragging;
        public DlRequest Result { get; private set; }
        public event Action<DlRequest> Chosen;     // fired once, when Download or Add paused is pressed
        int S(float v) => (int)Math.Round(v * s);

        public QuickWindow(Settings settings, DlRequest r, float scale)
        {
            st = settings; req = r; s = scale;
            Text = "New download";
            Icon = Theme.AppIcon;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = true;          // it waits for an answer, so it can be found again with Alt+Tab
            TopMost = true;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            ClientSize = new Size(S(460), S(330));
            fTitle = Theme.UiTitle(12.5f); fSub = Theme.Ui(9f); fLabel = Theme.UiSemi(9f); fX = null;

            name = new DarkBox(s) { Location = new Point(S(20), S(100)), Size = new Size(S(420), S(36)) };
            name.Box.Text = QuickDl.StartName(r);
            if (QuickDl.IsTorrent(r)) { name.Box.ReadOnly = true; name.Box.ForeColor = Theme.Sub; name.Box.TabStop = false; }
            Controls.Add(name);

            chips = new FolderChips(s, QuickDl.Folders(st)) { Location = new Point(S(20), S(170)), Size = new Size(S(420), S(32)) };
            chips.Browse += BrowseFolder;
            chips.Changed += FolderChanged;
            Controls.Add(chips);

            sort = new Toggle("Sort it when done", s) { Location = new Point(S(20), S(232)), Size = new Size(S(420), S(28)), BackColor = Theme.Bg, On = true };
            Controls.Add(sort);

            go = new FlatBtn("Download", s, true) { Location = new Point(S(460 - 20 - 120), S(278)), Width = S(120) };
            paused = new FlatBtn("Add paused", s) { Location = new Point(S(460 - 20 - 120 - 10 - 116), S(278)), Width = S(116) };
            go.Click += (o, e) => Finish(false);
            paused.Click += (o, e) => Finish(true);
            Controls.Add(go); Controls.Add(paused);

            off = new Label { Text = "Don't ask again", Font = Theme.Ui(8.75f), ForeColor = Theme.Dim, BackColor = Theme.Bg, AutoSize = true, Cursor = Cursors.Hand, UseMnemonic = false, Location = new Point(S(20), S(286)) };
            off.MouseEnter += (o, e) => off.ForeColor = Theme.Text;
            off.MouseLeave += (o, e) => off.ForeColor = Theme.Dim;
            off.Click += (o, e) => { QuickDl.TurnOff(); st.DlQuick = false; off.Text = "Downloads will start straight away"; off.Enabled = false; };
            Controls.Add(off);

            route = QuickDl.Route(st, r);
            SetSub(QuickDl.Size(r.SizeHint));
            FolderChanged();
            KeyDown += (o, e) =>
            {
                if (e.KeyCode == Keys.Escape) { e.Handled = true; Close(); }
                else if (e.KeyCode == Keys.Enter && !e.Shift) { e.Handled = e.SuppressKeyPress = true; Finish(false); }
            };
            Shown += (o, e) => { if (name.Box.ReadOnly) go.Focus(); else { name.Box.Focus(); name.Box.SelectionStart = name.Box.Text.Length; } ProbeSize(); };
        }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ClassStyle |= 0x00020000; return cp; }   // CS_DROPSHADOW
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dark = Theme.IsLight ? 0 : 1; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);   // rounded corners (Windows 11)
                int border = Theme.Border.R | (Theme.Border.G << 8) | (Theme.Border.B << 16); Native.DwmSetWindowAttribute(Handle, 34, ref border, 4);
            }
            catch { }
        }

        // bottom right like Refill's popups, above any others already there
        public void ShowNearCorner(int stack)
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - S(14) - stack * S(24), wa.Bottom - Height - S(14) - stack * S(24));
            Show();
            Activate();
        }

        public void CenterOn(Form owner)
        {
            var b = owner.Bounds;
            Location = new Point(b.Left + (b.Width - Width) / 2, b.Top + (b.Height - Height) / 2);
        }

        void SetSub(string size)
        {
            string src = QuickDl.Source(req);
            sub = string.Join(" · ", new[] { src, size }.Where(x => !string.IsNullOrEmpty(x)));
            Invalidate(new Rectangle(0, 0, ClientSize.Width, S(84)));
        }

        void ProbeSize()
        {
            if (req.SizeHint > 0 || QuickDl.IsTorrent(req)) return;
            var r = req;
            Task.Run(() => QuickDl.Probe(r)).ContinueWith(t =>
            {
                if (IsDisposed || t.IsFaulted) return;
                var (size, n) = t.Result;
                if (size > 0) SetSub(QuickDl.Size(size));
                // the site's own name beats a guess from the link, unless it was already typed over
                if (n.Length > 0 && string.IsNullOrEmpty(r.Name) && name.Box.Text == QuickDl.StartName(r)) { name.Box.Text = n; name.Box.SelectionStart = n.Length; }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void BrowseFolder()
        {
            string picked = FolderPicker.Pick(this, "Save the download in", chips.Folder);
            if (string.IsNullOrEmpty(picked)) return;
            chips.Add(picked);
        }

        void FolderChanged()
        {
            bool watched = QuickDl.Watched(st, chips.Folder);
            sort.Enabled = watched && st.On;
            sort.Text = !st.On ? "Sort it when done (sorting is off)" : watched ? "Sort it when done" : "Sort it when done (Refill doesn't watch this folder)";
            Invalidate(new Rectangle(0, S(200), ClientSize.Width, S(30)));
        }

        void Finish(bool pause)
        {
            if (Result != null) return;
            if (!QuickDl.IsTorrent(req) && Downloads.CleanName(name.Box.Text).Length == 0) { name.Box.Focus(); return; }
            Result = QuickDl.Build(req, name.Box.Text, chips.Folder, !sort.Enabled || sort.On, pause, st);
            if (!Paths.Same(chips.Folder, st.DownloadDir)) QuickDl.SaveRecent(chips.Folder);
            DialogResult = DialogResult.OK;
            try { Chosen?.Invoke(Result); } catch (Exception ex) { Log.Crash(ex); }
            Close();
        }

        Rectangle CloseBox => new Rectangle(ClientSize.Width - S(40), S(12), S(28), S(28));

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            Theme.DrawLogo(g, new RectangleF(S(20), S(20), S(36), S(36)));
            TextRenderer.DrawText(g, "New download", fTitle, new Rectangle(S(68), S(16), ClientSize.Width - S(120), S(28)), Theme.Text, Ux.L);
            TextRenderer.DrawText(g, sub, fSub, new Rectangle(S(68), S(42), ClientSize.Width - S(88), S(20)), Theme.Sub, Ux.L);
            if (route.Length > 0)
                TextRenderer.DrawText(g, route, fSub, new Rectangle(S(68), S(60), ClientSize.Width - S(88), S(20)), route.StartsWith("Torrent") ? Theme.Dim : Theme.Accent, Ux.L);
            Icons.Draw(g, "\uE711", CloseBox, closeHover ? Theme.Text : Theme.Dim, S(14));
            TextRenderer.DrawText(g, "Name", fLabel, new Rectangle(S(20), S(80), S(200), S(18)), Theme.Sub, Ux.L);
            TextRenderer.DrawText(g, "Save to", fLabel, new Rectangle(S(20), S(148), S(200), S(18)), Theme.Sub, Ux.L);
            TextRenderer.DrawText(g, chips.Folder, fSub, new Rectangle(S(20), S(206), ClientSize.Width - S(40), S(20)), Theme.Dim,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PathEllipsis | TextFormatFlags.NoPadding);
        }

        bool closeHover;
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool h = CloseBox.Contains(e.Location);
            if (h != closeHover) { closeHover = h; Invalidate(CloseBox); }
            if (dragging) Location = new Point(Location.X + e.X - drag.X, Location.Y + e.Y - drag.Y);
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (closeHover) { closeHover = false; Invalidate(CloseBox); } }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && !CloseBox.Contains(e.Location)) { dragging = true; drag = e.Location; }   // move it by its background
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            dragging = false;
            if (e.Button == MouseButtons.Left && CloseBox.Contains(e.Location)) Close();
        }
    }

    // one-click folder buttons: Downloads, recent folders, Browse…
    sealed class FolderChips : MbControl
    {
        readonly List<string> folders;
        int index, hover = -1;
        readonly List<Rectangle> cells = new List<Rectangle>();
        public event Action Changed, Browse;
        public string Folder => folders[index];

        public FolderChips(float scale, List<string> list) : base(scale)
        {
            folders = list.Count > 0 ? list : new List<string> { Paths.Downloads };
            Font = Theme.Ui(9.5f);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
        }

        public void Add(string dir)
        {
            int at = folders.FindIndex(x => Paths.Same(x, dir));
            if (at < 0) { folders.Insert(Math.Min(1, folders.Count), dir); at = Math.Min(1, folders.Count - 1); while (folders.Count > 5) folders.RemoveAt(folders.Count - 1); }
            index = at;
            Layout2(); Invalidate(); Changed?.Invoke();
        }

        string Label(int i) => i == folders.Count ? "Browse…" : i == 0 && Paths.Same(folders[0], Paths.Downloads) ? "Downloads" : QuickDl.Short(folders[i]);

        void Layout2()
        {
            cells.Clear();
            int x = 0;
            for (int i = 0; i <= folders.Count; i++)
            {
                int w = TextRenderer.MeasureText(Label(i), Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(24);
                w = Math.Min(w, S(150));
                if (x + w > Width && i < folders.Count) continue;   // no room: the folder still sits in the recent list
                cells.Add(new Rectangle(x, 0, w, Height - 1));
                x += w + S(6);
            }
        }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Layout2(); }

        int Hit(Point p)
        {
            for (int i = 0; i < cells.Count; i++) if (cells[i].Contains(p)) return i == cells.Count - 1 ? folders.Count : i;
            return -1;
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = Hit(e.Location); if (h != hover) { hover = h; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            Pick(Hit(e.Location));
        }
        void Pick(int h)
        {
            if (h < 0) return;
            if (h == folders.Count) { Browse?.Invoke(); return; }
            if (h != index) { index = h; Invalidate(); Changed?.Invoke(); }
        }
        protected override bool IsInputKey(Keys k) => k == Keys.Left || k == Keys.Right || base.IsInputKey(k);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int shown = cells.Count - 1;
            if (e.KeyCode == Keys.Left && index > 0) { Pick(index - 1); e.Handled = true; }
            else if (e.KeyCode == Keys.Right && index < shown - 1) { Pick(index + 1); e.Handled = true; }
            else if (e.KeyCode == Keys.Space) { Browse?.Invoke(); e.Handled = true; }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            if (cells.Count == 0) Layout2();
            for (int c = 0; c < cells.Count; c++)
            {
                int i = c == cells.Count - 1 ? folders.Count : c;
                var r = cells[c];
                bool sel = i == index;
                if (sel) Theme.Fill(g, r, Theme.Accent, r.Height / 2f);
                else
                {
                    Theme.Fill(g, r, i == hover ? Theme.CardHi : Theme.Card, r.Height / 2f);
                    if (Theme.Hairline != Color.Empty) Theme.Stroke(g, r, Theme.Hairline, r.Height / 2f, Math.Max(1, s));
                }
                if (sel && Focused) Theme.Stroke(g, new RectangleF(r.X + 1.5f, r.Y + 1.5f, r.Width - 3, r.Height - 3), Theme.Ink, r.Height / 2f, Math.Max(1, s));
                TextRenderer.DrawText(g, Label(i), Font, new Rectangle(r.X + S(10), r.Y, r.Width - S(20), r.Height), sel ? Theme.Ink : Theme.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
        }
    }
}
