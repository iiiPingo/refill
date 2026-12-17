using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // The Convert page: drop files, pick what they become, and they come out beside the originals.
    // Off until turned on in Settings > Converter (then the page shows above Settings, and right-click menus get Convert…).
    partial class MainWindow
    {
        const int SettingsPage = 9, ConvertPage = 10;
        bool NavShown(int i) => i != ConvertPage || st.Cv.On;
        // the sidebar's slot for a page: Convert sits where Settings was, and Settings moves one down
        int NavSlot(int i) => i == ConvertPage ? SettingsPage : i == SettingsPage && st.Cv.On ? SettingsPage + 1 : i;

        public bool NavShownForTest(int i) => NavShown(i);
        public int NavSlotForTest(int i) => NavSlot(i);

        RowList cvList;
        ConvertFlow cvChips;
        ConvertDrop cvDrop;
        ConvertFlow cvTools;
        string cvChipKey;
        Panel cvPage;
        int cvTop;
        Label cvHint;
        readonly List<ConvertJob> cvJobs = new List<ConvertJob>();
        readonly List<Toggle> cvToggles = new List<Toggle>();
        readonly List<(EnginePack pack, Label lbl, FlatBtn btn)> cvEngineRows = new List<(EnginePack, Label, FlatBtn)>();
        Task cvWorker;
        volatile bool cvBusyInstall;
        public IReadOnlyList<ConvertJob> ConvertJobsForTest => cvJobs;
        public FlowLayoutPanel ConvertChipsForTest => cvChips;
        public ConvertDrop ConvertDropForTest => cvDrop;
        public void RefreshConvertForTest() => RefreshConvert();
        // what the page means to show (Visible reads false while the window itself is hidden)
        public bool ConvertShowsDropForTest => cvShow.drop;
        public bool ConvertShowsChipsForTest => cvShow.chips;
        public bool ConvertShowsListForTest => cvShow.list;
        (bool drop, bool chips, bool list) cvShow;
        public RowList ConvertListForTest => cvList;

        void BuildConvert()
        {
            var p = NewPage("Convert", "Drop files here or paste them. What you make lands beside the original; the original stays as it is.", out cvHint);
            Ux.Dark(p);
            int w = p.Width - S(14);
            // the four ways in, in a row that wraps when the window is narrow or zoomed in (a fixed row ran off the edge at 150%)
            cvTools = new ConvertFlow { Location = new Point(0, S(72)), Size = new Size(w, S(40)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, WrapContents = true, AutoScroll = false };
            ToolBtn("Add files…", S(130), () => { var f = PickFiles("Add files to convert", null); if (f != null) ConvertFiles(f); }, true);
            ToolBtn("Scan pages…", S(130), ScanPages);
            ToolBtn("Text from a picture…", S(170), TextFromPicture);
            ToolBtn("PDF tools", S(110), PdfToolsMenu);
            p.Controls.Add(cvTools);

            // empty: the drop zone is the page's content. Files added: the format buttons, then the queue, take its place.
            cvTop = S(116);   // set again by LayoutConvert under the row of buttons
            cvDrop = new ConvertDrop(s) { Location = new Point(0, cvTop), Size = new Size(w, S(240)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            cvDrop.Pick += () => { var f = PickFiles("Add files to convert", null); if (f != null) ConvertFiles(f); };
            p.Controls.Add(cvDrop);

            cvChips = new ConvertFlow { Location = new Point(0, cvTop), Size = new Size(w, S(40)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, WrapContents = true, AutoScroll = false, Visible = false };
            p.Controls.Add(cvChips);

            cvList = new RowList(s)
            {
                Location = new Point(0, cvTop), Size = new Size(w, p.Height - cvTop), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Empty = "Nothing to convert yet.", Visible = false,
            };
            cvList.Act += OnConvertAct;
            cvList.SelectionChanged += RefreshConvertChips;
            cvList.Menu += (row, pt) => ConvertRowMenu(row);
            cvList.DeleteKey += () => { foreach (var r in cvList.Selected.ToList()) if (r.Tag is ConvertJob j && !j.Running) lock (cvJobs) cvJobs.Remove(j); RefreshConvert(); };
            p.Controls.Add(cvList);

            foreach (Control c in new Control[] { p, cvList, cvDrop, cvChips })
            {
                c.AllowDrop = true;
                c.DragEnter += (o, e) =>
                {
                    var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    e.Effect = files != null ? DragDropEffects.Copy : DragDropEffects.None;
                    if (files != null) cvDrop.Over(true, files.Length);
                };
                c.DragLeave += (o, e) => cvDrop.Over(false);
                c.DragDrop += (o, e) => { cvDrop.Over(false); if (e.Data.GetData(DataFormats.FileDrop) is string[] files) ConvertFiles(files); };
            }
            p.Resize += (o, e) => LayoutConvert();
            p.PreviewKeyDown += (o, e) => { if (e.KeyData == (Keys.Control | Keys.V)) e.IsInputKey = true; };
            cvList.KeyDown += (o, e) => { if (e.KeyData == (Keys.Control | Keys.V)) { PasteToConvert(); e.Handled = true; } };
            cvDrop.KeyDown += (o, e) => { if (e.KeyData == (Keys.Control | Keys.V)) { PasteToConvert(); e.Handled = true; } };
            cvPage = p;
            RefreshConvert();
        }

        // ---------------------------------------------------------------- adding files
        void ConvertItems(ToolStrip m, string path)
        {
            if (!st.Cv.On || string.IsNullOrEmpty(path) || !File.Exists(path) || !Formats.Known(path)) return;
            m.Item("Convert…", () => ConvertFiles(new[] { path }), s);
        }

        void TakeConvertInbox()
        {
            var files = ConvertInbox.Take();
            if (files.Count == 0) return;
            if (!st.Cv.On) { st.Cv.On = true; Save(); Invalidate(); }   // he picked "Convert with Refill" in Explorer
            ConvertFiles(files);
        }

        public void ConvertFiles(IEnumerable<string> files)
        {
            var list = new List<string>();
            foreach (var f in files ?? new string[0])
            {
                if (Directory.Exists(f)) list.AddRange(SafeFiles(f));
                else if (File.Exists(f)) list.Add(f);
            }
            var added = new List<ConvertJob>();
            foreach (var f in list.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (cvJobs.Any(j => !j.Done && !j.Running && string.Equals(j.Src, f, StringComparison.OrdinalIgnoreCase))) continue;
                var job = new ConvertJob { Src = f, Status = Formats.Known(f) ? "Pick what it becomes" : "Refill doesn't know this kind of file yet" };
                lock (cvJobs) cvJobs.Add(job);
                added.Add(job);
            }
            if (page != ConvertPage && st.Cv.On) ShowPage(ConvertPage);
            RefreshConvert();
            // the new files are picked, so the format buttons are about them
            var rows = cvList.Rows.Where(r => added.Contains(r.Tag as ConvertJob)).ToList();
            cvList.ClearSelection();
            foreach (var r in rows) cvList.Select(r, true);
            RefreshConvertChips();
        }

        static IEnumerable<string> SafeFiles(string dir)
        {
            try { return Directory.GetFiles(dir).Where(Formats.Known).Take(500).ToList(); } catch { return new string[0]; }
        }

        string[] PickFiles(string title, string filter)
        {
            using (var d = new OpenFileDialog { Title = title, Multiselect = true, Filter = filter ?? "All files|*.*" })
                return d.ShowDialog(this) == DialogResult.OK ? d.FileNames : null;
        }

        void PasteToConvert()
        {
            try
            {
                if (Clipboard.ContainsFileDropList()) { ConvertFiles(Clipboard.GetFileDropList().Cast<string>()); return; }
                if (Clipboard.ContainsImage())
                {
                    using (var img = Clipboard.GetImage())
                    {
                        if (img == null) return;
                        string dir = st.DownloadDir;
                        Directory.CreateDirectory(dir);
                        string f = Converter.Unique(Path.Combine(dir, "Pasted picture " + DateTime.Now.ToString("yyyy-MM-dd HHmmss")), ".png");
                        img.Save(f, System.Drawing.Imaging.ImageFormat.Png);
                        ConvertFiles(new[] { f });
                    }
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // ---------------------------------------------------------------- the list and the format buttons
        void RefreshConvert()
        {
            if (cvList == null) return;
            var rows = new List<RowItem>();
            foreach (var j in cvJobs)
            {
                string from = Formats.Ext(j.Src);
                var r = new RowItem
                {
                    Key = j.GetHashCode().ToString(), Tag = j, Title = Path.GetFileName(j.Src),
                    Glyph = GlyphFor(from), Thumb = Formats.FamilyOf(from) == Family.Image ? j.Src : null,
                    Sub = j.Target == null ? Formats.Label(from) + ". " + j.Status : Formats.Label(from) + " to " + (j.Preset?.Name ?? Formats.TargetLabel(j.Target, from)) + ". " + j.Status,
                    Progress = j.Running ? (float)Math.Max(0, j.Progress) : -1,
                    SubColor = j.Error != null ? Theme.Red : Color.Empty,
                };
                var b = new List<(string, string, string)>();
                if (j.Done && j.Out != null) { b.Add(("open", Glyphs.Open, "Open")); b.Add(("show", Glyphs.Folder, "Show in folder")); }
                if (j.Running) b.Add(("stop", Glyphs.Remove, "Stop"));
                else b.Add(("remove", Glyphs.Remove, "Remove from the list"));
                r.Buttons = b;
                if (j.Done && j.Out != null) r.DragPath = j.Out;
                rows.Add(r);
            }
            cvList.SetRows(rows);
            RefreshConvertChips();
            LayoutConvert();
        }

        // empty: only the drop zone. Otherwise the format buttons (when there's something to pick for), then the queue.
        void LayoutConvert()
        {
            if (cvPage == null || cvList == null || cvTools == null) return;
            int w = Math.Max(S(200), cvPage.Width - S(14));
            bool any = cvJobs.Count > 0;
            int th = FlowHeight(cvTools, w);
            cvTools.SetBounds(0, S(72), w, th);
            int y = cvTop = S(72) + th + S(4);
            cvDrop.Visible = !any;
            cvList.Visible = any;
            cvShow = (!any, any && cvChips.Controls.Count > 0, any);
            if (!any)
            {
                cvChips.Visible = false;
                cvDrop.SetBounds(-cvDrop.Pad, y - cvDrop.Pad, w + cvDrop.Pad * 2, Math.Max(S(170), Math.Min(S(300), cvPage.Height - y - S(12))));
                return;
            }
            cvDrop.Over(false);
            bool chips = cvChips.Controls.Count > 0;
            cvChips.Visible = chips;
            if (chips)
            {
                int h = FlowHeight(cvChips, w);
                cvChips.SetBounds(0, y, w, h);
                y += h + S(2);
            }
            cvList.SetBounds(0, y, w, Math.Max(S(60), cvPage.Height - y));
        }

        // how tall a wrapping row of buttons is at this width (worked out here, the same on Windows and Mono)
        static int FlowHeight(Control flow, int width)
        {
            int x = 0, rowH = 0, h = 0;
            foreach (Control c in flow.Controls)
            {
                int cw = c.Width + c.Margin.Horizontal, ch = c.Height + c.Margin.Vertical;
                if (x > 0 && x + cw > width) { h += rowH; x = 0; rowH = 0; }
                x += cw; rowH = Math.Max(rowH, ch);
            }
            return h + rowH;
        }

        static string GlyphFor(string ext)
        {
            switch (Formats.FamilyOf(ext))
            {
                case Family.Video: return Glyphs.Of(Kind.Videos);
                case Family.Audio: return Glyphs.Of(Kind.Audio);
                case Family.Image: return Glyphs.Of(Kind.Images);
                case Family.Archive: return Glyphs.Of(Kind.Installers);
                default: return Glyphs.Of(Kind.Documents);
            }
        }

        // the files the buttons act on: the picked rows still waiting, else every row still waiting
        List<ConvertJob> ChipJobs()
        {
            var picked = cvList.Selected.Select(r => r.Tag as ConvertJob).Where(j => j != null && !j.Running && Formats.Known(j.Src)).ToList();
            if (picked.Count == 0) picked = cvJobs.Where(j => !j.Running && !j.Done && j.Target == null && Formats.Known(j.Src)).ToList();
            return picked;
        }

        void RefreshConvertChips()
        {
            if (cvChips == null) return;
            var jobs = ChipJobs();
            // progress ticks call this many times a second; the buttons only change when the files they act on do
            string key = string.Join(",", jobs.Select(j => j.GetHashCode() + ":" + j.Target + ":" + j.Done));
            if (key == cvChipKey) return;
            cvChipKey = key;
            cvChips.SuspendLayout();
            foreach (Control c in cvChips.Controls.Cast<Control>().ToList()) { cvChips.Controls.Remove(c); c.Dispose(); }
            if (jobs.Count > 0)
            {
                // formats every picked file can become, the likely one first (they're usually the same kind)
                string first = Formats.Ext(jobs[0].Src);
                bool? text = Formats.FamilyOf(first) == Family.Pdf ? Formats.PdfHasText(jobs[0].Src) : null;
                var common = Formats.Ordered(first, text);
                foreach (var j in jobs.Skip(1)) { var t = Formats.Ordered(Formats.Ext(j.Src)); common = common.Where(x => t.Contains(x)).ToList(); }
                string leadText = common.Count == 0 ? "These are different kinds of file. Click one in the list to see what it can become." : jobs.Count == 1 ? "Turn it into" : "Turn " + jobs.Count + " files into";
                int leadW = Math.Min(Math.Max(S(60), cvChips.Width - S(8)), TextRenderer.MeasureText(leadText, fSmall, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(10));
                var lead = new SLabel { Text = leadText, Font = fSmall, ForeColor = Theme.Sub, BackColor = Theme.Bg, AutoSize = false, AutoEllipsis = true, Size = new Size(leadW, S(32)), TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, Margin = new Padding(0, 0, S(4), S(6)) };
                cvChips.Controls.Add(lead);
                int shown = 0;
                foreach (var t in common)
                {
                    if (shown++ >= 6) break;
                    string target = t;
                    Chip(Formats.TargetLabel(t, first), shown == 1, () => StartConvert(jobs, target, null));
                }
                if (common.Count > 6)
                    Chip("More…", false, () =>
                    {
                        var m = Menus.Make(s);
                        foreach (var t in common.Skip(6)) { string target = t; m.Item(Formats.TargetLabel(t, first), () => StartConvert(jobs, target, null), s); }
                        m.Pop();
                    });
                var presets = Presets.For(first).Where(pr => jobs.All(j => Formats.FamilyOf(Formats.Ext(j.Src)) == pr.For)).ToList();
                if (presets.Count > 0)
                    Chip("Ready-made…", false, () =>
                    {
                        var m = Menus.Make(s);
                        foreach (var pr in presets) { var p = pr; m.Item(p.Name + ": " + p.Hint, () => StartConvert(jobs, null, p), s); }
                        m.Pop();
                    });
            }
            cvChips.ResumeLayout();
            LayoutConvert();
        }

        void Chip(string text, bool primary, Action click)
        {
            int wd = Math.Max(S(72), TextRenderer.MeasureText(text, fBody).Width + S(28));
            var b = new FlatBtn(text, s, primary) { Width = wd, Margin = new Padding(0, 0, S(6), S(6)) };
            b.Click += (o, e) => { try { click(); } catch (Exception ex) { Log.Crash(ex); } };
            cvChips.Controls.Add(b);
        }

        void ToolBtn(string text, int width, Action click, bool primary = false)
        {
            var b = new FlatBtn(text, s, primary) { Width = Math.Max(width, TextRenderer.MeasureText(text, fBody).Width + S(28)), Margin = new Padding(0, 0, S(10), S(8)) };
            b.Click += (o, e) => { try { click(); } catch (Exception ex) { Log.Crash(ex); } };
            cvTools.Controls.Add(b);
        }

        // ---------------------------------------------------------------- running
        void StartConvert(List<ConvertJob> jobs, string target, Preset preset)
        {
            if (jobs.Count == 0) return;
            // what's missing for all of them, asked once
            var plans = jobs.Select(j => Planner.Make(Formats.Ext(j.Src), target, preset, st.Cv.UseTesseract)).ToList();
            var bad = plans.FirstOrDefault(p => !p.Ok);
            if (bad != null && plans.All(p => !p.Ok)) { DarkDialog.Tell(this, "Can't convert that", bad.Error, s); return; }
            var missing = plans.Where(p => p.Ok).SelectMany(p => p.Missing).Distinct().ToList();
            if (missing.Count > 0)
            {
                var need = plans.First(p => p.Ok && p.Missing.Count > 0);
                if (missing.Contains(Eng.Office) || missing.All(m => EnginePacks.For(m) == null))
                { DarkDialog.Tell(this, "Can't convert that yet", "This needs Microsoft Office or LibreOffice.", s); return; }
                var packs = missing.Select(EnginePacks.For).Where(p => p != null).Distinct().ToList();
                string what = Planner.NeedsText(new Plan { Steps = missing.Select(m => new Step(m, "", "")).ToList() }) ?? need.ToString();
                string licence = string.Join(", ", packs.Select(p => p.Name + " (" + p.Licence + ")"));
                using (var d = new DarkConfirm("Download what this needs?", "Converting this needs " + what + ". Refill downloads it once, checks it, and keeps it in its own folder. You can remove it in Settings.\n\n" + licence, "Download", s))
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                foreach (var j in jobs) { j.Target = target ?? preset?.To; j.Preset = preset; j.Status = "Waiting for the download"; j.Error = null; j.Done = false; }
                RefreshConvert();
                InstallPacks(packs, () => Queue(jobs, target, preset));
                return;
            }
            Queue(jobs, target, preset);
        }

        void Queue(List<ConvertJob> jobs, string target, Preset preset)
        {
            foreach (var j in jobs)
            {
                if (j.Running) continue;
                j.Target = preset?.To ?? target; j.Preset = preset;
                j.Done = false; j.Error = null; j.Out = null; j.Stopped = false; j.Progress = 0; j.Status = "Waiting";
                var plan = Planner.Make(Formats.Ext(j.Src), j.Target, preset, st.Cv.UseTesseract);
                if (!plan.Ok) { j.Done = true; j.Error = plan.Error; j.Status = plan.Error; }
            }
            RefreshConvert();
            RunQueue();
        }

        // one file at a time on a worker; nothing runs (and no timer ticks) once the queue is empty
        void RunQueue()
        {
            if (cvWorker != null && !cvWorker.IsCompleted) return;
            var opt = st.Cv;
            cvWorker = Task.Run(() =>
            {
                while (true)
                {
                    ConvertJob j;
                    lock (cvJobs) j = cvJobs.FirstOrDefault(x => !x.Done && !x.Running && x.Target != null && x.Status == "Waiting");
                    if (j == null) break;
                    j.Running = true; j.Cts = new CancellationTokenSource(); j.Status = "Starting…";
                    Ui(RefreshConvert);
                    int lastPct = -2;
                    try
                    {
                        j.Out = Converter.Run(j, opt, (f, msg) =>
                        {
                            j.Progress = f; j.Status = msg;
                            int pct = f < 0 ? -1 : (int)(f * 100);
                            if (pct != lastPct) { lastPct = pct; Ui(RefreshConvert); }
                        }, j.Cts.Token);
                        j.Status = "Done: " + Path.GetFileName(j.Out) + SizeNote(j);
                    }
                    catch (OperationCanceledException) { j.Status = "Stopped"; j.Stopped = true; }
                    catch (ConvertError ex) { j.Error = ex.Message; j.Status = ex.Message; }
                    catch (Exception ex) { Log.Crash(ex); j.Error = ex.Message; j.Status = "Couldn't convert it: " + ex.Message; }
                    finally { j.Running = false; j.Done = true; try { j.Cts.Dispose(); } catch { } j.Cts = null; }
                    Ui(RefreshConvert);
                }
            });
        }

        static string SizeNote(ConvertJob j)
        {
            try
            {
                if (!File.Exists(j.Out) || !File.Exists(j.Src)) return "";
                long a = new FileInfo(j.Src).Length, b = new FileInfo(j.Out).Length;
                return " (" + Cleanup.Size(a) + " to " + Cleanup.Size(b) + ")";
            }
            catch { return ""; }
        }

        void Ui(Action a)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)(() => { try { a(); } catch (Exception ex) { Log.Crash(ex); } })); } catch { }
        }

        void OnConvertAct(RowItem row, string act)
        {
            if (!(row.Tag is ConvertJob j)) return;
            switch (act)
            {
                case "open": if (j.Out != null) OpenPath(j.Out); break;
                case "show": if (j.Out != null) ShowInFolder(j.Out); break;
                case "stop": try { j.Cts?.Cancel(); } catch { } break;
                case "remove": lock (cvJobs) cvJobs.Remove(j); RefreshConvert(); break;
            }
        }

        void ConvertRowMenu(RowItem row)
        {
            if (!(row.Tag is ConvertJob j)) return;
            var m = Menus.Make(s);
            if (j.Done && j.Out != null) { m.Item("Open", () => OpenPath(j.Out), s, true); m.Item("Show in folder", () => ShowInFolder(j.Out), s); }
            m.Item("Open the original", () => OpenPath(j.Src), s);
            if (j.Done) m.Item("Convert again…", () => { j.Done = false; j.Target = null; j.Status = "Pick what it becomes"; RefreshConvert(); }, s);
            m.Sep(s);
            if (j.Running) m.Item("Stop", () => { try { j.Cts?.Cancel(); } catch { } }, s);
            else m.Item("Remove from the list", () => { lock (cvJobs) cvJobs.Remove(j); RefreshConvert(); }, s);
            m.Item("Clear finished", () => { lock (cvJobs) cvJobs.RemoveAll(x => x.Done); RefreshConvert(); }, s);
            m.Pop();
        }

        // ---------------------------------------------------------------- engines
        void InstallPacks(List<EnginePack> packs, Action then)
        {
            if (cvBusyInstall) { DarkDialog.Tell(this, "One moment", "Refill is already downloading an engine.", s); return; }
            cvBusyInstall = true;
            Task.Run(() =>
            {
                string err = null;
                foreach (var p in packs)
                {
                    err = EnginePacks.Install(p, msg => Ui(() => { foreach (var j in cvJobs.Where(x => x.Status.StartsWith("Waiting for") || x.Status.StartsWith("Downloading") || x.Status.StartsWith("Unpacking"))) j.Status = msg; if (cvHint != null) cvHint.Text = msg; RefreshConvert(); RefreshEngineRows(); }), CancellationToken.None);
                    if (err != null) break;
                }
                Ui(() =>
                {
                    cvBusyInstall = false;
                    if (cvHint != null) cvHint.Text = "Drop files here or paste them. What you make lands beside the original; the original stays as it is.";
                    RefreshEngineRows();
                    if (err != null)
                    {
                        foreach (var j in cvJobs.Where(x => !x.Running && !x.Done && x.Target != null)) { j.Done = true; j.Error = err; j.Status = err; }
                        RefreshConvert();
                        DarkDialog.Tell(this, "Couldn't get the engine", err, s);
                    }
                    else then?.Invoke();
                });
            });
        }

        int BuildConvertSettings(Panel p, int y, int w)
        {
            cvToggles.Clear();
            cvEngineRows.Clear();
            Toggle T(string text, string hint, bool on, Action<bool> set)
            {
                var t = new Toggle(text, s) { Location = new Point(0, y), Width = w, Height = S(50), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Hint = hint };
                t.On = on;
                t.Changed += () => { set(t.On); Save(); };
                p.Controls.Add(t);
                cvToggles.Add(t);
                y += S(58);
                return t;
            }

            Card(y);
            Lbl(p, "Converter", 0, y, w, S(24), Theme.Text, fH2);
            y += S(32);
            T("Convert files", "Adds a Convert page and Convert… to right-click menus: pictures, video, audio, documents, PDFs, sheets, archives, OCR and scans. Engines download only when a conversion needs one.",
                st.Cv.On, v =>
                {
                    st.Cv.On = v;
                    if (!v && st.Cv.Explorer) { st.Cv.Explorer = false; ExplorerMenu.Set(false, Application.ExecutablePath); foreach (var t in cvToggles.Where(x => x.Text.StartsWith("Convert with Refill"))) t.On = false; }
                    if (!v && page == ConvertPage) ShowPage(SettingsPage);
                    pillT?.Snap(NavSlot(page));
                    Invalidate();
                });
            T("Convert with Refill in Explorer", "Adds it to every file's right-click menu (on Windows 11, under Show more options). Only for you, no admin rights.",
                st.Cv.Explorer && st.Cv.On, v =>
                {
                    if (v && !st.Cv.On) { st.Cv.On = true; foreach (var t in cvToggles.Where(x => x.Text == "Convert files")) t.On = true; Invalidate(); }
                    st.Cv.Explorer = v;
                    if (!forTest) ExplorerMenu.Set(v, Application.ExecutablePath);
                });
            T("Use OCR+ for text in pictures", "Tesseract instead of Windows' own OCR: more languages, a 50 MB download. Off: Windows reads the text, nothing to download.",
                st.Cv.UseTesseract, v => st.Cv.UseTesseract = v);
            var langL = Lbl(p, "", 0, y, w - S(170), S(36), Theme.Text, fBody);
            langL.TextAlign = ContentAlignment.MiddleLeft;
            Action showLang = () => langL.Text = "OCR language: " + (st.Cv.OcrLang.Length == 0 ? "the ones Windows uses" : st.Cv.OcrLang);
            showLang();
            Btn(p, "Change…", w - S(160), y, S(150), () =>
            {
                var m = Menus.Make(s);
                m.Item("The ones Windows uses", () => { st.Cv.OcrLang = ""; Save(); showLang(); }, s, st.Cv.OcrLang.Length == 0);
                if (st.Cv.UseTesseract)
                {
                    foreach (var l in EnginePacks.TesseractLanguages()) { string tag = l; m.Item(tag, () => { st.Cv.OcrLang = tag; Save(); showLang(); }, s, st.Cv.OcrLang == tag); }
                    m.Item("Arabic and English", () => { st.Cv.OcrLang = "ara+eng"; Save(); showLang(); }, s, st.Cv.OcrLang == "ara+eng");
                }
                else foreach (var kv in Ocr.WindowsLanguages()) { string tag = kv.Key; m.Item(kv.Value, () => { st.Cv.OcrLang = tag; Save(); showLang(); }, s, st.Cv.OcrLang == tag); }
                m.Pop();
            }, false, true);
            y += S(46);
            Lbl(p, "Engines: each downloads once, when a conversion first needs it. A copy already on this PC (like Pour's ffmpeg or 7-Zip) is used instead.", 0, y, w, S(40), Theme.Dim, fSmall);
            y += S(44);
            foreach (var pack in EnginePacks.All)
            {
                var pk = pack;
                var l = Lbl(p, "", 0, y, w - S(150), S(36), Theme.Text, fSmall);
                l.TextAlign = ContentAlignment.MiddleLeft;
                var b = Btn(p, "", w - S(140), y + S(2), S(130), () => EngineButton(pk), false, true);
                cvEngineRows.Add((pk, l, b));
                y += S(40);
            }
            RefreshEngineRows();
            y += S(14);
            return y;
        }

        void RefreshEngineRows()
        {
            foreach (var (pack, lbl, btn) in cvEngineRows)
            {
                string mine = EnginePacks.Installed(pack);
                string pc = mine == null && pack.Kind != PackKind.File ? EnginePacks.OnThePc(pack.Engine) : null;
                long size = mine != null ? EnginePacks.SizeOnDisk(pack) : 0;
                lbl.Text = pack.Name + ": " + (mine != null ? "installed, " + Cleanup.Size(size) : pc != null ? "using the copy on this PC" : "not installed, about " + pack.SizeMB + " MB");
                btn.Text = mine != null ? "Remove" : pc != null ? "Not needed" : "Get it";
                btn.Enabled = !cvBusyInstall && pc == null;
            }
        }

        void EngineButton(EnginePack pack)
        {
            if (EnginePacks.Installed(pack) != null)
            {
                using (var d = new DarkConfirm("Remove " + pack.Name + "?", "Conversions that need it will offer to download it again.", "Remove", s))
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                EnginePacks.Remove(pack);
                RefreshEngineRows();
                return;
            }
            using (var d = new DarkConfirm("Download " + pack.Name + "?", pack.What + " About " + pack.SizeMB + " MB, licence " + pack.Licence + ".", "Download", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            InstallPacks(new List<EnginePack> { pack }, null);
        }

        // ---------------------------------------------------------------- text from a picture (OCR), PDF tools, scans
        void TextFromPicture()
        {
            string file = null;
            try
            {
                if (Clipboard.ContainsImage())
                    using (var img = Clipboard.GetImage())
                        if (img != null) { file = Path.Combine(Path.GetTempPath(), "Refill-clip-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".png"); img.Save(file, System.Drawing.Imaging.ImageFormat.Png); }
            }
            catch { }
            if (file == null)
            {
                var f = PickFiles("Pick a picture with text", "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic;*.heif|All files|*.*");
                if (f == null || f.Length == 0) return;
                file = f[0];
            }
            var opt = st.Cv;
            if (opt.UseTesseract && !EnginePacks.Has(Eng.Tesseract)) { InstallPacks(new List<EnginePack> { EnginePacks.Get("ocr") }, TextFromPicture); return; }
            cvHint.Text = "Reading the text…";
            string src = file;
            Task.Run(() =>
            {
                string text = null, err = null;
                try { text = Ocr.Read(src, opt.UseTesseract ? Eng.Tesseract : Eng.WinOcr, opt.OcrLang, CancellationToken.None).Text; }
                catch (ConvertError ex) { err = ex.Message; }
                catch (Exception ex) { Log.Crash(ex); err = "Couldn't read it: " + ex.Message; }
                Ui(() =>
                {
                    cvHint.Text = "Drop files here or paste them. What you make lands beside the original; the original stays as it is.";
                    if (err != null) { DarkDialog.Tell(this, "Couldn't read the text", err, s); return; }
                    using (var d = new OcrTextDialog(text, src, s)) d.ShowDialog(this);
                });
            });
        }

        void PdfToolsMenu()
        {
            var m = Menus.Make(s);
            m.Item("Pictures into one PDF…", () => RunPdfTool("images"), s);
            m.Item("Join PDFs…", () => RunPdfTool("merge"), s);
            m.Item("Split into single pages…", () => RunPdfTool("split"), s);
            m.Item("Turn all pages a quarter right…", () => RunPdfTool("rotate"), s);
            m.Item("Add a password…", () => RunPdfTool("lock"), s);
            m.Item("Remove a password…", () => RunPdfTool("unlock"), s);
            m.Sep(s);
            m.Item("Make smaller…", () => { var f = PickFiles("Pick PDFs to make smaller", "PDF|*.pdf"); if (f != null) { ConvertFiles(f); StartConvert(ChipJobs(), null, Presets.Get("pdfsmall")); } }, s);
            m.Item("Make searchable (OCR)…", () => { var f = PickFiles("Pick scanned PDFs", "PDF|*.pdf"); if (f != null) { ConvertFiles(f); StartConvert(ChipJobs(), Planner.Searchable, null); } }, s);
            m.Pop();
        }

        void RunPdfTool(string tool)
        {
            bool pictures = tool == "images";
            var files = PickFiles(pictures ? "Pick the pictures, in order" : tool == "merge" ? "Pick the PDFs to join" : "Pick a PDF",
                pictures ? "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic|All files|*.*" : "PDF|*.pdf");
            if (files == null || files.Length == 0) return;
            if (!pictures && !EnginePacks.Has(Eng.Qpdf))
            {
                var pack = EnginePacks.For(Eng.Qpdf);
                using (var d = new DarkConfirm("Download what this needs?", "This needs " + pack.Name + ", about " + pack.SizeMB + " MB (" + pack.Licence + ").", "Download", s))
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                InstallPacks(new List<EnginePack> { pack }, () => PdfToolOn(tool, files, null));
                return;
            }
            string pw = null;
            if (tool == "lock" || tool == "unlock")
                using (var d = new PasswordDialog(tool == "lock" ? "Add a password" : "Remove the password", tool == "lock" ? "Anyone opening the PDF will need it. Refill doesn't keep it." : "Type the PDF's current password.", s, tool == "lock"))
                {
                    if (d.ShowDialog(this) != DialogResult.OK || string.IsNullOrEmpty(d.Password)) return;
                    pw = d.Password;
                }
            PdfToolOn(tool, files, pw);
        }

        void PdfToolOn(string tool, string[] files, string pw)
        {
            cvHint.Text = "Working on it…";
            Task.Run(() =>
            {
                string result = null, err = null;
                try { result = PdfTools.Run(tool, files, pw, CancellationToken.None); }
                catch (ConvertError ex) { err = ex.Message; }
                catch (Exception ex) { Log.Crash(ex); err = ex.Message; }
                Ui(() =>
                {
                    cvHint.Text = "Drop files here or paste them. What you make lands beside the original; the original stays as it is.";
                    if (err != null) { DarkDialog.Tell(this, "That didn't work", err, s); return; }
                    var job = new ConvertJob { Src = files[0], Target = "pdf", Done = true, Out = result, Status = "Done: " + Path.GetFileName(result) };
                    lock (cvJobs) cvJobs.Add(job);
                    RefreshConvert();
                });
            });
        }

        void ScanPages()
        {
            var files = PickFiles("Pick photos of the pages, in order", "Photos|*.jpg;*.jpeg;*.png;*.heic;*.heif;*.webp;*.bmp;*.tif;*.tiff|All files|*.*");
            if (files == null || files.Length == 0) return;
            var opt = st.Cv;
            using (var d = new ScanDialog(files, opt, s))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                st.Cv.ScanMode = d.Mode; st.Cv.ScanOcr = d.Ocr; Save();
                var pages = d.Pages;
                string outPdf = Converter.Unique(Path.Combine(Path.GetDirectoryName(files[0]), "Scan " + DateTime.Now.ToString("yyyy-MM-dd HHmm")), ".pdf");
                var job = new ConvertJob { Src = files[0], Target = "pdf", Running = true, Status = "Straightening the pages…", Cts = new CancellationTokenSource() };
                lock (cvJobs) cvJobs.Add(job);
                RefreshConvert();
                var ct = job.Cts.Token;
                Task.Run(() =>
                {
                    try
                    {
                        ScanWriter.Write(pages, d.Mode, d.Ocr, opt, outPdf, (f, msg) => { job.Progress = f; job.Status = msg; Ui(RefreshConvert); }, ct);
                        job.Out = outPdf; job.Status = "Done: " + Path.GetFileName(outPdf);
                    }
                    catch (OperationCanceledException) { job.Status = "Stopped"; try { File.Delete(outPdf); } catch { } }
                    catch (ConvertError ex) { job.Error = ex.Message; job.Status = ex.Message; }
                    catch (Exception ex) { Log.Crash(ex); job.Error = ex.Message; job.Status = "Couldn't make the PDF: " + ex.Message; }
                    finally { job.Running = false; job.Done = true; }
                    Ui(RefreshConvert);
                });
            }
        }
    }
}
