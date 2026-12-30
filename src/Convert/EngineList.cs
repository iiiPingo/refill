using System.Threading;
using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // 2.2.0: Settings > Convert & Engines. One line for each engine: its plain name first ("Archives", with "7-Zip" muted),
    // a pill that says where it is (Installed, From Pour, From this PC, Not installed), an (i) that says what it unlocks, and a
    // Get button with its size. A row opens (the kit's slide) to show which conversions it powers, its version, where it
    // lives, and Update and Remove. Remove is only inside the opened row.
    sealed class EngineList : MbControl
    {
        public sealed class Row
        {
            public EnginePack Pack;
            public string Plain, Tech, Info, Pill, Version = "", Where = "";
            public string[] Powers;
            public int Kind;                  // 0 installed, 1 from Pour, 2 from this PC, 3 not installed
            public bool Old;                  // a newer build of the pack ships with this Refill
            public long Size;
            public Tween Open, Hover;
            public bool Opened => Open.Target > .5;
            public bool Has => Kind != 3;
        }

        // what each pack is called in plain words, what it unlocks, and which conversions it powers
        static readonly Dictionary<string, (string plain, string info, string[] powers)> Words = new Dictionary<string, (string, string, string[])>
        {
            ["archives"] = ("Archives", "Unlocks ZIP, 7z and RAR files.", new[] { "ZIP, 7z and RAR to a folder", "A folder to ZIP or 7z", "Installing the other engines" }),
            ["media"] = ("Media", "Unlocks video, audio and GIF conversions, and the Smaller, Discord and WhatsApp presets.", new[] { "Video to MP4, MKV and WebM", "Audio to MP3, M4A and FLAC", "Video to GIF", "Smaller, Discord and WhatsApp presets" }),
            ["images"] = ("Images", "Unlocks HEIC to JPG, WebP and resizing.", new[] { "HEIC to JPG", "WebP and AVIF", "Resizing", "Photoshop, SVG and camera files" }),
            ["docs"] = ("Documents", "Unlocks Markdown and Word to PDF, and web pages, EPUB and text.", new[] { "Markdown to PDF", "Word to PDF", "Web pages and EPUB", "Plain text" }),
            ["pdf"] = ("PDF tools", "Unlocks merging, splitting and locking PDFs.", new[] { "Merge PDFs", "Split a PDF", "Lock or unlock a PDF", "Rotate pages" }),
            ["pdfpages"] = ("PDF pages", "Unlocks PDF pages to pictures, and shrinking PDFs.", new[] { "PDF pages to pictures", "Shrink a PDF", "PDF to text", "Scanned PDFs made searchable" }),
            ["ocr"] = ("Scan reading", "Unlocks reading text from scans, with more languages than Windows' own reader.", new[] { "Text from pictures and scans", "More languages than Windows" }),
            ["ocr-ara"] = ("Arabic for scans", "Unlocks Arabic when reading text from scans.", new[] { "Arabic text from pictures and scans" }),
            ["video"] = ("Video sites", "Unlocks downloading videos and audio from page links, such as x.com and YouTube.", new[] { "Videos from post and page links", "Quality choices up to the best", "Audio only (MP3)", "Playlists, after asking" }),
            [Upscale.PackId] = ("Upscaler", "Unlocks Upscale in a picture's right-click menu and in the picture editor.", new[] { "Pictures 2x and 4x as big", "Pictures big enough for 4K", "Photos and drawings" }),
            ["office"] = ("Office files", "Unlocks Office files to PDF and back, when Microsoft Office isn't installed.", new[] { "Word, Excel and PowerPoint to PDF", "PDF to Word", "Office files to other formats" }),
        };

        public readonly List<Row> Rows = new List<Row>();
        public Func<bool> Busy = () => false;
        public event Action<EnginePack> Get, Update, Remove;
        public event Action GetAll;
        public event Action<List<EnginePack>> UpdateAll;
        // installed engines that have a newer build waiting
        public List<EnginePack> Waiting() => Rows.Where(r => r.Kind == 0 && r.Old).Select(r => r.Pack).ToList();
        public string HeadText
        {
            get
            {
                if (Needed().Count > 0) return "Get all I need";
                int n = Waiting().Count;
                return n == 0 ? "All set" : n == 1 ? "1 update waiting" : n + " updates waiting";
            }
        }
        readonly Font fName, fTech, fHead, fSmall, fBtn, fPill;
        readonly Dictionary<string, KitFeel> feel = new Dictionary<string, KitFeel>();
        int hoverRow = -1; string hoverPart = "";
        public string Summary { get; private set; } = "";

        public EngineList(float scale) : base(scale)
        {
            fName = Theme.UiSemi(10.5f); fTech = Theme.Body(9.5f); fHead = Theme.UiSemi(11f); fSmall = Theme.Body(9f); fBtn = Theme.UiSemi(9.5f); fPill = Theme.UiSemi(8.5f);
            TakesFocus = false;
            Reload();
        }

        // ------------------------------------------------------------ what is where (nothing here changes a file)
        // The look reads the disk (every engine's files, the PATH): seconds while engines are being unpacked, so it isn't done
        // on the window's own thread while it is up.
        sealed class Seen { public string Mine, Pc, Version = ""; public bool Old; public long Size; }
        internal static int LooksForTest;
        static Dictionary<string, Seen> Look()
        {
            Interlocked.Increment(ref LooksForTest);
            var all = new Dictionary<string, Seen>();
            foreach (var pack in EnginePacks.All)
            {
                var w = new Seen { Mine = SafeInstalled(pack) };
                w.Pc = w.Mine == null && pack.Kind != PackKind.File ? SafeOnPc(pack.Engine) : null;
                w.Old = w.Mine != null && SafeOutdated(pack);
                if ((w.Mine ?? w.Pc) != null) w.Version = VersionOf(w.Mine ?? w.Pc, pack);
                if (w.Mine != null) w.Size = SafeSize(pack);
                all[pack.Id] = w;
            }
            return all;
        }

        public void Reload() { asked++; Put(Look()); }

        int asked;   // only the newest look counts
        public void ReloadSoon()
        {
            if (!IsHandleCreated) { Reload(); return; }
            int mine = ++asked;
            Task.Run(() => Look()).ContinueWith(t =>
            {
                if (t.Status != TaskStatus.RanToCompletion || IsDisposed || !IsHandleCreated) return;
                try { BeginInvoke((Action)(() => { if (!IsDisposed && mine == asked) Put(t.Result); })); } catch (InvalidOperationException hid) { Log.Hidden(hid); }
            });
        }

        // what is being fetched right now, in place of the summary; null = nothing
        string doing;
        public string Doing { get => doing; set { if (doing == value) return; doing = value; Invalidate(); } }

        void Put(Dictionary<string, Seen> seen)
        {
            var old = Rows.ToDictionary(r => r.Pack.Id, r => r);
            Rows.Clear();
            foreach (var pack in EnginePacks.All)
            {
                var found = seen[pack.Id];
                string mine = found.Mine, pc = found.Pc;
                bool oldBuild = found.Old;
                var w = Words.TryGetValue(pack.Id, out var ww) ? ww : (plain: pack.Name, info: pack.What, powers: new string[0]);
                int kind = mine != null ? 0 : pc != null ? (IsPour(pc) ? 1 : 2) : 3;
                string tech = TechName(pack);
                var r = new Row
                {
                    Pack = pack, Plain = w.plain, Tech = tech, Info = w.info, Powers = w.powers, Kind = kind, Old = oldBuild,
                    Pill = oldBuild ? "Update ready" : kind == 0 ? "Installed" : kind == 1 ? "From Pour" : kind == 2 ? "From this PC" : "Not installed",
                };
                if (old.TryGetValue(pack.Id, out var prev)) { r.Open = prev.Open; r.Hover = prev.Hover; }
                else { r.Open = Tween.For(this); r.Hover = Tween.For(this); }
                string path = mine ?? pc;
                if (path != null)
                {
                    r.Where = kind == 0 ? EnginePacks.Dir(pack) : Path.GetDirectoryName(path) ?? path;
                    r.Version = found.Version; r.Size = found.Size;
                }
                Rows.Add(r);
            }
            int have = Rows.Count(r => r.Kind == 0), pcn = Rows.Count(r => r.Kind == 1 || r.Kind == 2);
            var parts = new List<string>();
            if (have > 0) parts.Add(have + " installed");
            if (pcn > 0) parts.Add(pcn + " from this PC");
            int waiting = Waiting().Count;
            if (waiting > 0) parts.Add(waiting == 1 ? "1 update waiting" : waiting + " updates waiting");
            Summary = parts.Count == 0 ? "none installed yet" : string.Join(" · ", parts);
            FitHeight();
            Invalidate();
        }

        // yt-dlp can always be asked to update itself (sites change faster than Refill ships); the others only when a newer build is pinned
        static bool CanUpdate(Row r) => r.Old || r.Pack.Id == "video";

        static string SafeInstalled(EnginePack p) { try { return EnginePacks.Installed(p); } catch { return null; } }
        static string SafeOnPc(Eng e) { try { return EnginePacks.OnThePc(e); } catch { return null; } }
        static bool SafeOutdated(EnginePack p) { try { return EnginePacks.Outdated(p); } catch { return false; } }
        static long SafeSize(EnginePack p) { try { return EnginePacks.SizeOnDisk(p); } catch { return 0; } }
        static bool IsPour(string path) => path != null && path.IndexOf("\\Pour\\", StringComparison.OrdinalIgnoreCase) >= 0;
        static string TechName(EnginePack p)
        {
            int a = p.Name.IndexOf('('), b = p.Name.IndexOf(')');
            if (a >= 0 && b > a) return p.Name.Substring(a + 1, b - a - 1);
            return p.Id == "ocr-ara" ? "Tesseract pack" : "";
        }
        static string VersionOf(string path, EnginePack pack)
        {
            try
            {
                if (pack.Kind == PackKind.File || !File.Exists(path)) return "";
                var vi = FileVersionInfo.GetVersionInfo(path);
                string v = !string.IsNullOrWhiteSpace(vi.ProductVersion) ? vi.ProductVersion : vi.FileVersion;
                v = (v ?? "").Split(' ', ',')[0].Trim();
                return v.Length > 24 ? v.Substring(0, 24) : v;
            }
            catch { return ""; }
        }

        // the engines "Get all I need" fetches: every one that is missing, except the ones that are only for people who want more
        // (OCR+ and its Arabic pack: Windows reads text on its own; LibreOffice when Microsoft Office is there)
        public List<EnginePack> Needed() => Rows.Where(r => r.Kind == 3 && r.Pack.Id != "ocr" && r.Pack.Id != "ocr-ara" && r.Pack.Id != "video" && r.Pack.Id != Upscale.PackId && !(r.Pack.Id == "office" && SafeOffice())).Select(r => r.Pack).ToList();
        static bool SafeOffice() { try { return EnginePacks.OfficeApps.Count > 0; } catch { return false; } }

        // ------------------------------------------------------------ geometry
        int HeadH => S(60);
        int RowH => S(52);
        int DetailH => S(174);   // room for three lines of details with the buttons under them
        internal int LinesEnd, ButtonsTopForTest;   // tests: where the details end and the buttons begin, from the last paint
        int Pad => S(4);

        int RowTop(int i)
        {
            double y = HeadH;
            for (int k = 0; k < i; k++) y += RowH + Ease.Clamp01(Rows[k].Open.Value) * DetailH;
            return (int)Math.Round(y);
        }
        int FullHeight() => RowTop(Rows.Count) + S(8);
        void FitHeight() { int h = Math.Max(HeadH, FullHeight()); if (Height != h) Height = h; }

        Rectangle HeadBtn() { int w = Math.Max(S(150), BtnW(HeadText)); return new Rectangle(Width - w, (HeadH - S(34)) / 2 - S(4), w, S(34)); }
        int BtnW(string t) => Math.Max(S(76), Ux.Wide(t, fBtn) + S(30));
        string GetText(Row r) => "Get · " + r.Pack.SizeMB + " MB";
        int PillW(Row r) => Ux.Wide(r.Pill, fPill) + S(26);
        Rectangle PillRect(int i)
        {
            var r = Rows[i]; int top = RowTop(i);
            int right = Width - Pad;
            if (r.Kind == 3) right -= BtnW(GetText(r)) + S(10);
            int w = PillW(r);
            return new Rectangle(right - w, top + (RowH - S(24)) / 2, w, S(24));
        }
        Rectangle GetRect(int i) { var r = Rows[i]; int w = BtnW(GetText(r)); return new Rectangle(Width - Pad - w, RowTop(i) + (RowH - S(32)) / 2, w, S(32)); }
        Rectangle UpdateRect(int i) { var r = Rows[i]; int top = RowTop(i) + RowH; return new Rectangle(Width - Pad - S(96) * 2 - S(8), top + DetailH - S(46), S(96), S(32)); }
        Rectangle RemoveRect(int i) { int top = RowTop(i) + RowH; return new Rectangle(Width - Pad - S(96), top + DetailH - S(46), S(96), S(32)); }
        public void ClickRowForTest(int i) => Flip(i);
        public bool RemoveShownForTest(int i) => Rows[i].Kind == 0 && Rows[i].Open.Value > .5;

        // ------------------------------------------------------------ mouse
        KitFeel Feel(string key)
        {
            if (!feel.TryGetValue(key, out var f)) feel[key] = f = new KitFeel(this, () => { if (!IsDisposed && IsHandleCreated) Invalidate(); });
            return f;
        }

        (int row, string part) HitAt(Point p)
        {
            if (HeadBtn().Contains(p)) return (-1, "all");
            for (int i = 0; i < Rows.Count; i++)
            {
                int top = RowTop(i);
                if (p.Y < top || p.Y >= top + RowH + (int)(Ease.Clamp01(Rows[i].Open.Value) * DetailH)) continue;
                var r = Rows[i];
                if (p.Y < top + RowH)
                {
                    if (r.Kind == 3 && GetRect(i).Contains(p)) return (i, "get");
                    return (i, "row");
                }
                if (r.Open.Value > .98)
                {
                    if (r.Kind == 0 && RemoveRect(i).Contains(p)) return (i, "remove");
                    if (r.Kind == 0 && CanUpdate(r) && UpdateRect(i).Contains(p)) return (i, "update");
                }
                return (i, "details");
            }
            return (-1, "");
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var h = HitAt(e.Location);
            if (h.row != hoverRow || h.part != hoverPart)
            {
                if (hoverRow >= 0 && hoverRow < Rows.Count && h.row != hoverRow) Rows[hoverRow].Hover.Hover(false);
                if (hoverPart.Length > 0) Feel(hoverRow + ":" + hoverPart).Leave();
                hoverRow = h.row; hoverPart = h.part;
                if (hoverRow >= 0 && hoverRow < Rows.Count) Rows[hoverRow].Hover.Hover(true);
                if (hoverPart.Length > 0 && hoverPart != "row" && hoverPart != "details") Feel(hoverRow + ":" + hoverPart).Enter();
                Cursor = h.part == "row" || h.part == "get" || h.part == "all" || h.part == "remove" || h.part == "update" ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverRow >= 0 && hoverRow < Rows.Count) Rows[hoverRow].Hover.Hover(false);
            if (hoverPart.Length > 0) Feel(hoverRow + ":" + hoverPart).Leave();
            hoverRow = -1; hoverPart = "";
            Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            var h = HitAt(e.Location);
            if (h.part == "get" || h.part == "all" || h.part == "remove" || h.part == "update") Feel(h.row + ":" + h.part).Down();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            foreach (var f in feel.Values) f.Up();
            if (e.Button != MouseButtons.Left) return;
            var h = HitAt(e.Location);
            Act(h.row, h.part);
        }

        // what a click on a part does (also called by tests)
        public void Act(int row, string part)
        {
            if (part == "all")
            {
                Feel("-1:all").Fire();
                if (Busy()) return;
                if (Needed().Count > 0) GetAll?.Invoke();
                else if (Waiting().Count > 0) UpdateAll?.Invoke(Waiting());
                return;
            }
            if (row < 0 || row >= Rows.Count) return;
            var r = Rows[row];
            switch (part)
            {
                case "get": Feel(row + ":get").Fire(); if (!Busy()) Get?.Invoke(r.Pack); break;
                case "update": Feel(row + ":update").Fire(); if (!Busy()) Update?.Invoke(r.Pack); break;
                case "remove": Feel(row + ":remove").Fire(); if (!Busy()) Remove?.Invoke(r.Pack); break;
                case "row": case "details": if (part == "row") Flip(row); break;
            }
        }

        // a row opens (the kit's slide) or shuts; opening one leaves the others as they are
        void Flip(int i)
        {
            var r = Rows[i];
            r.Open.To(r.Opened ? 0 : 1, Kit.Slide, Kit.Smooth);
            FitHeight();
            if (Rows.Any(x => x.Open.Running)) StartFit();   // the card follows the row while it slides, then the clock stops
            Invalidate();
        }
        System.Windows.Forms.Timer fit;
        void StartFit()
        {
            if (fit == null) { fit = new System.Windows.Forms.Timer { Interval = 15 }; fit.Tick += (o, e) => { FitHeight(); if (!Rows.Any(r => r.Open.Running)) { fit.Stop(); FitHeight(); } }; }
            if (!fit.Enabled) fit.Start();
        }

        // ------------------------------------------------------------ painting
        protected override void OnPaint(PaintEventArgs e)
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            try { Paint(e.Graphics); }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void Paint(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);
            var fl = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
            // the head: "9 engines", what is in, and Get all I need
            var hb = HeadBtn();
            string title = Rows.Count + " engines";
            int tw = Ux.Wide(title, fHead);
            Kit.Label(g, title, fHead, new RectangleF(0, 0, tw + S(4), HeadH - S(8)), Theme.Text, fl);
            Kit.Label(g, (doing ?? Summary), fSmall, new RectangleF(tw + S(14), 0, Math.Max(0, hb.X - tw - S(24)), HeadH - S(8)), Theme.Dim, fl);
            bool can = Needed().Count > 0 || Waiting().Count > 0;
            DrawButton(g, hb, HeadText, can, "-1:all", !Busy() && can);
            Kit.Line(g, Theme.Border, 1, 0, HeadH - S(4), Width, HeadH - S(4));
            for (int i = 0; i < Rows.Count; i++)
            {
                var r = Rows[i];
                int top = RowTop(i);
                double open = Ease.Clamp01(r.Open.Value);
                int total = RowH + (int)Math.Round(open * DetailH);
                var full = new Rectangle(0, top, Width, total);
                if (full.Bottom < 0 || full.Top > Height) continue;
                double h = r.Hover.Value;
                Kit.Hover(g, new RectangleF(0, top + 1, Width - 1, RowH - 2), S(12), i == hoverRow && hoverPart == "row", i);
                if (h > 0) Kit.Fill(g, new RectangleF(-S(18), top, Width + S(36), RowH), 0, Kit.Alpha(Theme.Accent, .06 * h));
                // the chevron turns a quarter as the row opens
                DrawChevron(g, new Rectangle(S(6), top + (RowH - S(14)) / 2, S(14), S(14)), open, Kit.Mix(Theme.Dim, Theme.AccentText, Math.Max(open, h * .5)));
                int x = S(34);
                int pw = Ux.Wide(r.Plain, fName);
                Kit.Label(g, r.Plain, fName, new RectangleF(x, top, pw + S(4), RowH), Theme.Text, fl);
                x += pw + S(8);
                if (r.Tech.Length > 0)
                {
                    int tw2 = Ux.Wide(r.Tech, fTech);
                    Kit.Label(g, r.Tech, fTech, new RectangleF(x, top, tw2 + S(4), RowH), Theme.Dim, fl);
                }
                DrawPill(g, PillRect(i), r);
                if (r.Kind == 3) DrawButton(g, GetRect(i), GetText(r), false, i + ":get", !Busy());   // quiet: the head button is the page's one bright one
                if (i < Rows.Count - 1 || open > 0) Kit.Line(g, Kit.Alpha(Theme.Border, .7), 1, S(34), top + total - 1, Width, top + total - 1);
                if (open > .02) PaintDetails(g, i, open);
            }
        }

        void DrawChevron(Graphics g, Rectangle r, double open, Color c)
        {
            var state = KitFeel.ScaleAbout(g, r, 1);
            g.TranslateTransform(r.X + r.Width / 2f, r.Y + r.Height / 2f);
            g.RotateTransform((float)(90 * open));
            float a = S(3.5f);
            Kit.Lines(g, c, Math.Max(1.5f, 1.7f * s), new[] { new PointF(-a / 2, -a), new PointF(a / 2, 0), new PointF(-a / 2, a) });
            g.Restore(state);
        }

        void DrawPill(Graphics g, Rectangle r, Row row)
        {
            Color c = row.Old ? Theme.AccentText : row.Kind == 0 ? Theme.Green : row.Kind == 3 ? Theme.Dim : Theme.Sub;
            Kit.Fill(g, r, r.Height / 2, row.Kind == 3 ? Theme.Inner : Kit.Alpha(c, .14));
            float cy = r.Y + r.Height / 2f, dx = r.X + S(11);
            if (row.Kind == 3) Kit.Stroke(g, new RectangleF(dx - S(3), cy - S(3), S(6), S(6)), S(3), c, Math.Max(1, s));
            else Kit.Dot(g, c, dx - S(3), cy - S(3), S(6), S(6));
            Kit.Label(g, row.Pill, fPill, new RectangleF(r.X + S(20), r.Y, r.Width - S(24), r.Height), c, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        // a capsule button in the kit's look (primary: the accent; the rest: Inner with an edge that warms on hover)
        void DrawButton(Graphics g, Rectangle r, string text, bool primary, string key, bool enabled)
        {
            var f = Feel(key);
            double h = enabled ? f.Hover.Value : 0, press = enabled ? f.Press.Value : 0;
            var rf = new RectangleF(r.X + .5f, r.Y + .5f, r.Width - 1.5f, r.Height - 1.5f);
            float rad = rf.Height / 2;
            var state = KitFeel.ScaleAbout(g, rf, 1 - .055 * press + .024 * f.BumpNow);
            Color fill, edge, fg;
            if (!enabled) { fill = Theme.Inner; edge = Theme.Border; fg = Theme.Dim; }
            else if (primary) { fill = Kit.Mix(Theme.Accent, Color.White, .14 * h); edge = Color.Transparent; fg = Kit.Ink(Theme.Accent); }
            else { fill = Kit.Mix(Theme.Inner, Theme.Accent, .14 * h); edge = Kit.Mix(Theme.Border, Theme.Accent, .65 * h); fg = Theme.Text; }
            if (enabled) fill = Kit.Mix(fill, Color.Black, .1 * Math.Max(0, press));
            if (enabled && primary && h > .01) Kit.Halo(g, rf, rad, Theme.Accent, h * .45, s);
            Kit.Fill(g, rf, rad, fill);
            Kit.Hover(g, rf, rad, enabled && f.Hover.Target > .5, key);
            if (edge.A > 0) Kit.Stroke(g, rf, rad, edge);
            f.DrawRipple(g, rf, rad, s);
            Kit.Label(g, text, fBtn, new RectangleF(rf.X + S(6), rf.Y, rf.Width - S(12), rf.Height), fg, Ux.C | TextFormatFlags.EndEllipsis);
            g.Restore(state);
        }

        void PaintDetails(Graphics g, int i, double open)
        {
            var r = Rows[i];
            int top = RowTop(i) + RowH;
            var kept = g.Save();   // (reading g.Clip makes a new region each time)
            g.SetClip(new Rectangle(0, top, Width, (int)Math.Round(open * DetailH)), CombineMode.Intersect);
            double a = Ease.Clamp01((open - .25) / .75);
            int colW = (Width - S(34)) / 2;
            int x = S(34), y = top + S(6) - (int)((1 - a) * S(8));
            Kit.Label(g, r.Info, fSmall, new RectangleF(x, y, Width - x - Pad, S(20)), Kit.Alpha(Theme.Sub, a), Ux.L);
            y += S(24);
            Kit.Label(g, "Powers", fSmall, new RectangleF(x, y, colW, S(20)), Kit.Alpha(Theme.Dim, a), Ux.L);
            int cx = x, cy = y + S(26);
            foreach (var p in r.Powers)
            {
                int w = Ux.Wide(p, fSmall) + S(22);
                if (cx + w > x + colW - S(8) && cx > x) { cx = x; cy += S(30); }
                if (cy + S(26) > top + DetailH - S(6)) break;
                var cr = new RectangleF(cx, cy, w, S(26));
                Kit.Fill(g, cr, S(13), Kit.Alpha(Theme.Inner, a));
                Kit.Stroke(g, cr, S(13), Kit.Alpha(Theme.Border, a));
                Kit.Label(g, p, fSmall, cr, Kit.Alpha(Theme.Sub, a), Ux.C);
                cx += w + S(6);
            }
            int rx = x + colW + S(8);
            var kv = new List<(string, string)>();
            if (r.Version.Length > 0) kv.Add(("Version", r.Version));
            if (r.Kind == 0 && r.Size > 0) kv.Add(("Size", Cleanup.Size(r.Size)));
            kv.Add(("Stored in", r.Where.Length > 0 ? r.Where : "Not downloaded yet, about " + r.Pack.SizeMB + " MB"));
            Kit.Label(g, "Details", fSmall, new RectangleF(rx, y, colW, S(20)), Kit.Alpha(Theme.Dim, a), Ux.L);
            int ky = y + S(24);
            foreach (var (k, v) in kv)
            {
                Kit.Label(g, k, fSmall, new RectangleF(rx, ky, S(70), S(20)), Kit.Alpha(Theme.Dim, a), Ux.L);
                Kit.Label(g, v, fSmall, new RectangleF(rx + S(72), ky, Math.Max(0, Width - rx - S(72) - Pad), S(20)), Kit.Alpha(Theme.Sub, a), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PathEllipsis);
                ky += S(22);
            }
            LinesEnd = ky - S(2); ButtonsTopForTest = UpdateRect(i).Top;
            if (r.Kind == 0)
            {
                DrawButton(g, UpdateRect(i), CanUpdate(r) ? "Update" : "Up to date", false, i + ":update", CanUpdate(r) && !Busy());
                DrawButton(g, RemoveRect(i), "Remove", false, i + ":remove", !Busy());
            }
            else if (r.Kind == 3) { }
            else Kit.Label(g, "Refill uses this copy. It isn't Refill's to remove.", fSmall, new RectangleF(rx, top + DetailH - S(46), Width - rx - Pad, S(32)), Kit.Alpha(Theme.Dim, a), Ux.L);
            g.Restore(kept);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                InfoTip.Leave(this);
                fit?.Dispose();
                foreach (var f in feel.Values) f.Dispose();
                fName.Dispose(); fTech.Dispose(); fHead.Dispose(); fSmall.Dispose(); fBtn.Dispose(); fPill.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
