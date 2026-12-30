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
        const string ConvertSub = "New files land beside the originals, which stay as they are.";
        RowList cvList;
        ConvertFlow cvChips;
        ConvertDrop cvDrop;
        ConvertFlow cvTools;
        SPanel cvBar;
        SLabel cvBarText;
        FlatBtn cvRetry, cvStopAll, cvClear;
        string cvChipKey;
        Panel cvPage;
        int cvTop;
        Label cvHint;
        readonly List<ConvertJob> cvJobs = new List<ConvertJob>();
        readonly List<Toggle> cvToggles = new List<Toggle>();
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
        public string ConvertBarTextForTest => cvBarText.Text;
        public void StopAllForTest() => StopAllConverts();
        public void ClearFinishedForTest() => ClearFinished();

        void BuildConvert()
        {
            var p = NewPage("Convert", ConvertSub, out cvHint);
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
            LooksAt(() => cvList, r => r.Tag is ConvertJob j ? (j.Done && j.Out != null && File.Exists(j.Out) ? j.Out : j.Src) : null);
            cvList.SelectionChanged += RefreshConvertChips;
            cvList.Menu += (row, pt) => ConvertRowMenu(row);
            cvList.DeleteKey += () => { foreach (var r in cvList.Selected.ToList()) if (r.Tag is ConvertJob j) RemoveJob(j, false); RefreshConvert(); };
            p.Controls.Add(cvList);

            // the queue's summary and what can be done to all of it at once
            cvBar = new SPanel { Location = new Point(0, cvTop), Size = new Size(w, S(40)), BackColor = Theme.Bg, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Visible = false };
            cvBarText = new SLabel { Font = fSmall, ForeColor = Theme.Sub, BackColor = Theme.Bg, AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, Location = new Point(0, 0), Size = new Size(w, S(36)) };
            cvBar.Controls.Add(cvBarText);
            FlatBtn BarBtn(string text, Action click)
            {
                var b = new FlatBtn(text, s) { Width = Ux.Wide(text, fWord, TextFormatFlags.Default) + S(28), Visible = false };
                b.Click += (o, e) => { try { click(); } catch (Exception ex) { Log.Crash(ex); } };
                cvBar.Controls.Add(b);
                return b;
            }
            cvRetry = BarBtn("Retry failed", RetryFailed);
            cvStopAll = BarBtn("Stop all", StopAllConverts);
            cvClear = BarBtn("Clear finished", ClearFinished);
            cvBar.Resize += (o, e) => LayoutConvertBar();
            p.Controls.Add(cvBar);

            // drops are handled by the window (HookDrop), by the page under the cursor: here they join the queue
            p.Resize += (o, e) => LayoutConvert();
            p.PreviewKeyDown += (o, e) => { if (e.KeyData == (Keys.Control | Keys.V)) e.IsInputKey = true; };
            cvList.KeyDown += (o, e) => { if (e.KeyData == (Keys.Control | Keys.V)) { PasteToConvert(); e.Handled = true; } };
            cvDrop.KeyDown += (o, e) => { if (e.KeyData == (Keys.Control | Keys.V)) { PasteToConvert(); e.Handled = true; } };
            cvPage = p;
            RefreshConvert();
        }

        // ---------------------------------------------------------------- adding files
        public string DropNoteForTest;
        // files (and the files in folders) dropped on the Convert page join the queue; what can't be converted is left out and named
        void DropOnConvert(string[] dropped)
        {
            var all = new List<string>();
            foreach (var f in dropped ?? new string[0])
            {
                if (Directory.Exists(f)) all.AddRange(SafeFiles(f));
                else if (File.Exists(f)) all.Add(f);
            }
            all = all.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var ok = all.Where(Formats.CanConvert).ToList();
            var skipped = all.Except(ok, StringComparer.OrdinalIgnoreCase).ToList();
            if (ok.Count > 0) ConvertFiles(ok);
            string note = null;
            if (skipped.Count > 0)
                note = "Left out " + skipped.Count + ": " + string.Join(", ", skipped.Take(3).Select(Path.GetFileName)) + (skipped.Count > 3 ? " and " + (skipped.Count - 3) + " more" : "") + ". Refill can't convert " + (skipped.Count == 1 ? "that" : "those") + ".";
            else if (ok.Count == 0 && dropped != null && dropped.Length > 0) note = "Nothing to convert in what you dropped.";
            DropNoteForTest = note;
            if (note != null) { if (banner == null) { banner = new DropBanner(s); Controls.Add(banner); } banner.Say(note, 6000); }
        }

        void TakeConvertInbox()
        {
            if (!SetUp) return;   // "Convert with Refill" came before Setup: the files wait in the inbox until Finish
            var files = ConvertInbox.Take();
            if (files.Count == 0) return;
            if (!st.Cv.On) { st.Cv.On = true; Save(); Invalidate(); }   // he picked "Convert with Refill" in Explorer
            ConvertFiles(files);
        }

        // lists the files (a folder adds what's in it) and picks them, so the format buttons are about them. Returns the rows
        // for these files: new ones, or the ones already waiting in the list.
        public List<ConvertJob> ConvertFiles(IEnumerable<string> files)
        {
            var list = new List<string>();
            foreach (var f in files ?? new string[0])
            {
                if (Directory.Exists(f)) list.AddRange(SafeFiles(f));
                else if (File.Exists(f)) list.Add(f);
            }
            var mine = new List<ConvertJob>();
            foreach (var f in list.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var had = cvJobs.FirstOrDefault(j => !j.Done && !j.Running && string.Equals(j.Src, f, StringComparison.OrdinalIgnoreCase));
                if (had != null) { mine.Add(had); continue; }
                var job = new ConvertJob { Src = f, Status = Formats.CanConvert(f) ? "Pick what it becomes" : Formats.WhyNot(f) };
                lock (cvJobs) cvJobs.Add(job);
                mine.Add(job);
            }
            if (page != ConvertPage && st.Cv.On) ShowPage(ConvertPage);
            RefreshConvert();
            var rows = cvList.Rows.Where(r => mine.Contains(r.Tag as ConvertJob)).ToList();
            if (rows.Count > 0)
            {
                cvList.ClearSelection();
                foreach (var r in rows) cvList.Select(r, true);
            }
            RefreshConvertChips();
            return mine;
        }

        // right-click Compress…: the file goes on the list and its "make it smaller" choice starts (asking first if that needs a download)
        void CompressFile(string path)
        {
            var preset = Presets.Smaller(Formats.Ext(path));
            if (preset == null) return;
            var jobs = ConvertFiles(new[] { path }).Where(j => !j.Running).ToList();
            StartConvert(jobs, null, preset);
        }

        static IEnumerable<string> SafeFiles(string dir)
        {
            try { return Directory.GetFiles(dir).Where(Formats.CanConvert).Take(500).ToList(); } catch { return new string[0]; }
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
                    Sub = j.Tool != null ? j.Tool + ". " + j.Status : j.Target == null ? Formats.Label(from) + ". " + j.Status : Formats.Label(from) + " to " + (j.Preset?.Name ?? Formats.TargetLabel(j.Target, from)) + ". " + j.Status,
                    Progress = j.Running ? (float)Math.Max(0, j.Progress) : -1,
                    SubColor = j.Error != null ? Theme.Red : Color.Empty,
                };
                var b = new List<(string, string, string)>();
                if (j.Done && j.Out != null) { b.Add(("open", Glyphs.Open, "Open")); b.Add(("show", Glyphs.Folder, "Show in folder")); }
                if (j.Running) b.Add(("stop", Glyphs.Remove, "Stop"));
                if (Failed(j) && !j.Running) b.Add(("retry", DlGlyph.Retry, "Try again"));
                if (Failed(j) && !j.Running && MissingEngineOf(j) != null) b.Add(("engine", DlGlyph.Down, "Get the engine"));
                if (!j.Running) b.Add(("remove", Glyphs.Remove, "Remove from the list"));
                r.Buttons = b;
                if (j.Done && j.Out != null) r.DragPath = j.Out;
                rows.Add(r);
            }
            cvList.SetRows(rows);
            RefreshConvertChips();
            RefreshConvertBar();
            LayoutConvert();
        }

        // empty: only the drop zone. Otherwise the format buttons (when there's something to pick for), then the queue.
        void LayoutConvert()
        {
            if (cvPage == null || cvList == null || cvTools == null || cvBar == null) return;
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
                cvBar.Visible = false;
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
            cvBar.Visible = true;
            cvBar.SetBounds(0, y, Math.Max(S(60), w - S(14)), S(40));   // ends where the rows end (the list keeps a scrollbar gutter)
            LayoutConvertBar();
            y += S(44);
            cvList.SetBounds(0, y, w, Math.Max(S(60), cvPage.Height - y));
        }

        // the summary on the left, the buttons that apply right now on the right
        void LayoutConvertBar()
        {
            if (cvBar == null) return;
            int x = cvBar.Width, top = (cvBar.Height - S(32)) / 2;
            foreach (var b in new[] { cvClear, cvStopAll, cvRetry })
            {
                if (!b.Visible) continue;
                x -= b.Width;
                b.Location = new Point(x, top);
                x -= S(8);
            }
            cvBarText.SetBounds(0, 0, Math.Max(S(40), x - S(8)), cvBar.Height);
        }

        bool Failed(ConvertJob j) => j.Done && j.Error != null && j.Tool == null && (j.Target != null || j.Preset != null);
        static bool Waiting(ConvertJob j) => !j.Done && !j.Running && j.Target != null;

        void RefreshConvertBar()
        {
            if (cvBar == null) return;
            List<ConvertJob> all;
            lock (cvJobs) all = cvJobs.ToList();
            int running = all.Count(j => j.Running), waiting = all.Count(Waiting), failed = all.Count(j => j.Done && j.Error != null),
                done = all.Count(j => j.Done && j.Error == null && !j.Stopped && j.Out != null), stopped = all.Count(j => j.Done && j.Stopped);
            var parts = new List<string>();
            if (running > 0) parts.Add(running + " converting");
            if (waiting > 0) parts.Add(waiting + " waiting");
            if (done > 0) parts.Add(done + " done");
            if (failed > 0) parts.Add(failed + " failed");
            if (stopped > 0) parts.Add(stopped + " stopped");
            string head = all.Count == 1 ? "1 file" : all.Count + " files";
            cvBarText.Text = parts.Count == 0 ? head + "." : head + ": " + string.Join(", ", parts) + ".";
            cvBarText.ForeColor = failed > 0 && running == 0 && waiting == 0 ? Theme.Red : Theme.Sub;
            cvRetry.Visible = all.Any(Failed) || all.Any(j => j.Done && j.Stopped && j.Tool == null && j.Target != null);
            cvStopAll.Visible = running > 0 || waiting > 0;
            cvClear.Visible = all.Any(j => j.Done && !j.Running && (j.Error == null || j.Stopped));
            LayoutConvertBar();
        }

        // failed or stopped files run again with what was picked for them (asking first if an engine is still missing)
        void RetryFailed()
        {
            var again = cvJobs.Where(j => !j.Running && (Failed(j) || (j.Done && j.Stopped && j.Tool == null && j.Target != null))).ToList();
            foreach (var g in again.GroupBy(j => (j.Preset?.Id ?? "") + "|" + (j.Preset == null ? j.Target : "")).ToList())
            {
                var first = g.First();
                var list = g.ToList();
                foreach (var j in list) { j.Error = null; j.Stopped = false; }
                StartConvert(list, first.Preset == null ? first.Target : null, first.Preset);
            }
        }

        void StopAllConverts()
        {
            foreach (var j in cvJobs.ToList())
            {
                if (j.Running) { try { j.Cts?.Cancel(); } catch (Exception hid) { Log.Hidden(hid); } }
                else if (Waiting(j)) { lock (cvJobs) { if (j.Running) continue; j.Done = true; j.Stopped = true; j.Status = "Stopped"; } if (j.Work != null) j.End(); }
            }
            RefreshConvert();
        }

        void ClearFinished()
        {
            lock (cvJobs) cvJobs.RemoveAll(j => j.Done && !j.Running && (j.Error == null || j.Stopped));
            RefreshConvert();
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
            var picked = cvList.Selected.Select(r => r.Tag as ConvertJob).Where(j => j != null && !j.Running && Formats.CanConvert(j.Src)).ToList();
            if (picked.Count == 0) picked = cvJobs.Where(j => !j.Running && !j.Done && j.Target == null && Formats.CanConvert(j.Src)).ToList();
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
                int leadW = Math.Min(Math.Max(S(60), cvChips.Width - S(8)), Ux.Wide(leadText, fSmall) + S(10));
                var lead = new SLabel { Text = leadText, Font = fSmall, ForeColor = Theme.Sub, BackColor = Theme.Bg, AutoSize = false, AutoEllipsis = true, Size = new Size(leadW, S(32)), TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, Margin = new Padding(0, 0, S(4), S(6)) };
                cvChips.Controls.Add(lead);
                var presets = Presets.For(first).Where(pr => jobs.All(j => Formats.FamilyOf(Formats.Ext(j.Src)) == pr.For)).ToList();
                // what this kind of file was turned into last time comes first (a ready-made choice gets its own button)
                string last = st.Cv.LastFor(first);
                var lastPreset = last != null && last.StartsWith("@") ? presets.FirstOrDefault(pr => "@" + pr.Id == last) : null;
                if (lastPreset != null) Chip(lastPreset.Name, true, () => StartConvert(jobs, null, lastPreset), lastPreset.Hint);
                else if (last != null && common.Contains(last)) { common.Remove(last); common.Insert(0, last); }
                int shown = 0;
                foreach (var t in common)
                {
                    if (shown++ >= 6) break;
                    string target = t;
                    Chip(Formats.TargetLabel(t, first), shown == 1 && lastPreset == null, () => StartConvert(jobs, target, null));
                }
                if (common.Count > 6)
                    Chip("More…", false, () =>
                    {
                        var m = Menus.Make(s);
                        foreach (var t in common.Skip(6)) { string target = t; m.Item(Formats.TargetLabel(t, first), () => StartConvert(jobs, target, null), s); }
                        m.Pop();
                    });
                if (presets.Count > 0)
                    Chip("Ready-made…", false, () =>
                    {
                        var m = Menus.Make(s);
                        foreach (var pr in presets) { var p = pr; m.Item(p.Name + ": " + p.Hint, () => StartConvert(jobs, null, p), s); }
                        m.Pop();
                    });
            }
            HookDrop(cvChips);   // buttons made later take drops too (a drop on them is a drop on the page)
            cvChips.ResumeLayout();
            LayoutConvert();
        }

        void Chip(string text, bool primary, Action click, string tip = null)
        {
            int wd = Math.Max(S(72), Ux.Wide(text, fWord, TextFormatFlags.Default) + S(28));
            var b = new FlatBtn(text, s, primary) { Width = wd, Margin = new Padding(0, 0, S(6), S(6)) };
            if (tip != null) b.AccessibleDescription = tip;
            b.Click += (o, e) => { try { click(); } catch (Exception ex) { Log.Crash(ex); } };
            cvChips.Controls.Add(b);
        }

        void ToolBtn(string text, int width, Action click, bool primary = false)
        {
            var b = new FlatBtn(text, s, primary) { Width = Math.Max(width, Ux.Wide(text, fWord, TextFormatFlags.Default) + S(28)), Margin = new Padding(0, 0, S(10), S(8)) };
            b.Click += (o, e) => { try { click(); } catch (Exception ex) { Log.Crash(ex); } };
            cvTools.Controls.Add(b);
        }

        // ---------------------------------------------------------------- running
        void StartConvert(List<ConvertJob> jobs, string target, Preset preset)
        {
            if (jobs.Count == 0) return;
            foreach (var ext in jobs.Select(j => Formats.Ext(j.Src)).Distinct()) st.Cv.Remember(ext, target, preset?.Id);
            Save(false);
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
                foreach (var j in jobs) { j.Target = target ?? preset?.To; j.Preset = preset; j.Status = "Waiting for the download"; j.Error = null; j.Done = false; j.Stopped = false; j.Out = null; }
                RefreshConvert();
                // files stopped or taken off the list while the download ran stay as they are
                InstallPacks(packs, () => Queue(jobs.Where(j => !j.Stopped && !j.Done && cvJobs.Contains(j)).ToList(), target, preset));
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
                    lock (cvJobs)
                    {
                        // picked and marked running in one go, so a Cancel finds it either waiting or stoppable, never between
                        j = cvJobs.FirstOrDefault(x => !x.Done && !x.Running && x.Target != null && x.Status == "Waiting");
                        if (j != null) { j.Cts = new CancellationTokenSource(); j.Running = true; j.Status = "Starting…"; }
                    }
                    if (j == null) break;
                    if (j.Removed) j.Cts.Cancel();
                    Ui(RefreshConvert);
                    int lastPct = -2;
                    var cts = j.Cts; var beat = new Beat();
                    // the guard keeps one stuck file from holding the queue: a helper that goes quiet is stopped and the file fails with
                    // a plain reason; Stop or Remove frees the slot at once, even when the helper itself never answers
                    var end = Guard.Run(beat, cts, ct =>
                    {
                        Action<double, string> told = (f, msg) =>
                        {
                            beat.Pulse();
                            if (j.Removed) return;
                            j.Progress = f; j.Status = msg;
                            int pct = f < 0 ? -1 : (int)(f * 100);
                            if (pct != lastPct) { lastPct = pct; Ui(RefreshConvert); }
                        };
                        j.Out = j.Work != null ? j.Work(told, ct) : Converter.Run(j, opt, told, ct);
                    });
                    j.Running = false; j.Done = true;
                    if (end.Finished) j.Status = "Done: " + Path.GetFileName(j.Out) + SizeNote(j);
                    else if (end.Stalled) { j.Out = null; j.Error = end.StalledText; j.Status = j.Error; }
                    else if (end.Cancelled) { j.Out = null; j.Status = "Stopped"; j.Stopped = true; }
                    else if (end.Error is ConvertError ce) { j.Error = ce.Message; j.Status = ce.Message; }
                    else { Log.Crash(end.Error); j.Error = "Something went wrong converting it (" + end.Error.Message.TrimEnd('.') + "). Pick Retry failed to try again."; j.Status = j.Error; }
                    try { cts.Dispose(); } catch (Exception hid) { Log.Hidden(hid); }
                    j.Cts = null;
                    Ui(RefreshConvert);
                    if (j.Ended != null) Ui(j.End);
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
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)(() => { try { a(); } catch (Exception ex) { Log.Crash(ex); } })); } catch (Exception hid) { Log.Hidden(hid); }
        }

        void OnConvertAct(RowItem row, string act)
        {
            if (!(row.Tag is ConvertJob j)) return;
            switch (act)
            {
                case "open": if (j.Out != null) OpenPath(j.Out); break;
                case "show": if (j.Out != null) ShowInFolder(j.Out); break;
                case "stop": try { j.Cts?.Cancel(); } catch (Exception hid) { Log.Hidden(hid); } break;
                case "retry": j.Error = null; j.Stopped = false; StartConvert(new List<ConvertJob> { j }, j.Preset == null ? j.Target : null, j.Preset); break;
                case "engine": GetEngineFor(j); break;
                case "remove": RemoveJob(j); break;
            }
        }

        // takes a file off the list. A running one is stopped first: its helpers are killed and the queue moves on at once.
        public void RemoveJob(ConvertJob j, bool refresh = true)
        {
            bool running;
            lock (cvJobs) { running = j.Running; if (running) j.Removed = true; cvJobs.Remove(j); }
            if (running) { try { j.Cts?.Cancel(); } catch (Exception hid) { Log.Hidden(hid); } }
            else if (j.Work != null && !j.Done) j.End();   // taken off while it waited: the editor hears of it
            if (refresh) RefreshConvert();
        }

        // a failed file that only needs an engine: the packs that would fix it (null = something else went wrong)
        List<Eng> MissingEngineOf(ConvertJob j)
        {
            if (j.Target == null && j.Preset == null) return null;
            try
            {
                var plan = Planner.Make(Formats.Ext(j.Src), j.Preset?.To ?? j.Target, j.Preset, st.Cv.UseTesseract);
                return plan.Ok && plan.Missing.Count > 0 ? plan.Missing : null;
            }
            catch { return null; }
        }

        // "Get the engine": the same ask as a first conversion (what, how big, which licence), then it runs
        void GetEngineFor(ConvertJob j)
        {
            if (MissingEngineOf(j) == null) return;
            j.Error = null; j.Stopped = false;
            StartConvert(new List<ConvertJob> { j }, j.Preset == null ? j.Target : null, j.Preset);
        }

        void ConvertRowMenu(RowItem row)
        {
            if (!(row.Tag is ConvertJob j)) return;
            var m = Menus.Make(s);
            // the file the row is about: what was made, else the one waiting to be converted
            bool made = j.Done && j.Out != null && File.Exists(j.Out);
            string file = made ? j.Out : j.Src;
            string name = Path.GetFileName(file);
            m.Head(name.Length > 48 ? name.Substring(0, 45) + "…" : name, s);
            if (File.Exists(file))
            {
                var paths = new List<string> { file };
                var icons = IconsFor(m, paths,
                    rename: () => RenamePath(file, null, r => { if (r == null) return; if (made) j.Out = r.To; else j.Src = r.To; RefreshConvert(); }),
                    delete: () => DeleteFilesAsk(paths, r => { if (r.Paths.Count > 0) RemoveJob(j); }));
                if (j.Running)   // the converter is reading it
                    foreach (var what in new[] { FileMenu.CutName, FileMenu.RenameName, FileMenu.DeleteName }) { var a = icons.Act(what); a.Run = null; a.Hint = "Stop the conversion first"; }
                m.Item("Show in folder", () => ShowInFolder(file), s);
                LookItems(m, file, () => LookRow(() => cvList, file, false));
                m.StarItem(paths, s);
                m.SendToPhone(paths, s);
            }
            if (made && File.Exists(j.Src)) m.Item("Open the original", () => OpenPath(j.Src), s);
            if (j.Done && j.Tool == null && Formats.CanConvert(j.Src)) m.Item("Convert again…", () => { j.Done = false; j.Target = null; j.Preset = null; j.Error = null; j.Stopped = false; j.Out = null; j.Status = "Pick what it becomes"; RefreshConvert(); }, s);
            if (Failed(j) && !j.Running) m.Item("Try again", () => { j.Error = null; j.Stopped = false; StartConvert(new List<ConvertJob> { j }, j.Preset == null ? j.Target : null, j.Preset); }, s);
            m.Sep(s);
            if (j.Running) m.Item("Stop", () => { try { j.Cts?.Cancel(); } catch (Exception hid) { Log.Hidden(hid); } }, s);
            m.Item(j.Running ? "Remove (stops it)" : "Remove from the list", () => RemoveJob(j), s);
            m.Item("Clear finished", ClearFinished, s);
            m.Pop();
        }

        // ---------------------------------------------------------------- engines
        // one download at a time; a second ask waits its turn instead of being turned away (its files used to sit at
        // "Waiting for the download" for good)
        readonly Queue<(List<EnginePack> packs, Action then, bool force, Action failed)> cvInstallQueue = new Queue<(List<EnginePack>, Action, bool, Action)>();

        // force: fetch again even when it's in (an update to the version this Refill pins)
        void InstallPacks(List<EnginePack> packs, Action then, bool force = false, Action failed_ = null)
        {
            if (cvBusyInstall) { cvInstallQueue.Enqueue((packs, then, force, failed_)); return; }
            cvBusyInstall = true;
            var todo = packs.Where(p => force || !EnginePacks.Ready(p)).ToList();
            string latest = null;   // a fast download says more than can be shown: the window takes the newest and skips the rest
            Task.Run(() =>
            {
                string err = null, failed = null;
                foreach (var p in todo)
                {
                    err = (InstallForTest ?? EnginePacks.Install)(p, news => { if (Interlocked.Exchange(ref latest, news) == null) Ui(() =>
                    {
                        string msg = Interlocked.Exchange(ref latest, null);
                        if (msg == null || !cvBusyInstall) return;
                        foreach (var j in cvJobs.Where(x => !x.Running && !x.Done && (x.Status.StartsWith("Waiting for") || x.Status.StartsWith("Downloading") || x.Status.StartsWith("Unpacking") || x.Status.StartsWith("Checking")))) j.Status = msg;
                        if (cvHint != null) cvHint.Text = msg;
                        RefreshConvert();
                        if (engineList != null) engineList.Doing = msg;
                    }); }, CancellationToken.None);
                    if (err != null) { failed = p.Name; break; }
                    Ui(RefreshEngineRows);   // one is in: its row says so
                }
                Ui(() =>
                {
                    cvBusyInstall = false; if (engineList != null) engineList.Doing = null;
                    if (cvHint != null) cvHint.Text = ConvertSub;
                    RefreshEngineRows();
                    if (err != null)
                    {
                        string msg = err.TrimEnd() + (err.EndsWith(".") ? " " : ". ") + (err.Contains("didn't match") ? "Try again later. If it keeps happening, Refill needs an update for this engine." : err.Contains("isn't ready") ? "A later Refill update adds it." : "Check the internet connection, then pick Retry failed.");
                        foreach (var j in cvJobs.Where(x => !x.Running && !x.Done && x.Target != null && x.Status != "Waiting")) { j.Done = true; j.Error = msg; j.Status = msg; }
                        RefreshConvert();
                        DarkDialog.Tell(this, "Couldn't get " + failed, msg, s);
                        failed_?.Invoke();
                    }
                    else then?.Invoke();
                    if (cvInstallQueue.Count > 0) { var next = cvInstallQueue.Dequeue(); InstallPacks(next.packs, next.then, next.force, next.failed); }
                });
            });
        }

        // 2.2.0: the engine list (Settings > Convert & Engines) asks for these; each confirms before it downloads or deletes anything
        void RefreshEngineRows() { engineList?.ReloadSoon(); engineList?.Invalidate(); }
        internal static Func<EnginePack, Action<string>, CancellationToken, string> InstallForTest;
        internal void InstallPacksForTest(List<EnginePack> packs, Action then) => InstallPacks(packs, then, true);

        bool EngineBusyWarn(string what, EnginePack pack)
        {
            bool busy; lock (cvJobs) busy = cvJobs.Any(j => j.Running) || cvBusyInstall;
            if (busy) DarkDialog.Tell(this, "A conversion is running", what + " " + pack.Name + " once the list has finished, or pick Stop all first.", s);
            return busy;
        }

        void EngineGet(EnginePack pack)
        {
            using (var d = new DarkConfirm("Download " + pack.Name + "?", pack.What + " About " + pack.SizeMB + " MB, licence " + pack.Licence + ".", "Download", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            InstallPacks(new List<EnginePack> { pack }, RefreshEngineRows);
        }

        void EngineUpdateAll(List<EnginePack> packs)
        {
            if (packs.Count == 0 || EngineBusyWarn("Update", packs[0])) return;
            string names = string.Join(", ", packs.Select(p => p.Name));
            using (var d = new DarkConfirm(packs.Count == 1 ? "Update " + packs[0].Name + "?" : "Update " + packs.Count + " engines?", names + ". About " + packs.Sum(p => p.SizeMB) + " MB, checked like the first download.", "Update", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            InstallPacks(packs, RefreshEngineRows, true);
        }

        void EngineUpdate(EnginePack pack)
        {
            if (pack.Id == "video") { UpdateVideoEngine(); return; }
            if (EngineBusyWarn("Update", pack)) return;
            using (var d = new DarkConfirm("Update " + pack.Name + "?", "This version of Refill comes with a newer " + pack.Name + ". About " + pack.SizeMB + " MB, checked like the first download.", "Update", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            InstallPacks(new List<EnginePack> { pack }, RefreshEngineRows, true);
        }

        // only an engine Refill downloaded itself can be removed, and only from inside its opened row: it deletes the downloaded files
        void EngineRemove(EnginePack pack)
        {
            if (EnginePacks.Installed(pack) == null) return;
            if (EngineBusyWarn("Remove", pack)) return;
            using (var d = new DarkConfirm("Remove " + pack.Name + "?", "This deletes the copy Refill downloaded (" + Cleanup.Size(EnginePacks.SizeOnDisk(pack)) + "). Conversions that need it will offer to download it again. Your own files are never touched.", "Remove", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            bool gone = EnginePacks.Remove(pack);
            RefreshEngineRows();
            if (!gone) DarkDialog.Tell(this, pack.Name + " is in use", "It wasn't removed. Try again when nothing is downloading or converting.", s);
        }

        void EngineGetAll()
        {
            var need = engineList?.Needed();
            if (need == null || need.Count == 0) return;
            int mb = need.Sum(x => x.SizeMB);
            using (var d = new DarkConfirm("Get " + need.Count + (need.Count == 1 ? " engine?" : " engines?"), string.Join(", ", need.Select(x => x.Name)) + ". About " + mb + " MB in all, each checked as it arrives.", "Download", s))
                if (d.ShowDialog(this) != DialogResult.OK) return;
            InstallPacks(need, RefreshEngineRows);
        }

        // ---------------------------------------------------------------- text from a picture (OCR), PDF tools, scans
        // a picture's text, shown to copy. A copied picture is offered first (asked, not taken silently); OCR+ and its
        // Arabic pack are asked about once before they download, and the same picture is read once they're in.
        void TextFromPicture()
        {
            bool clip = false;
            try { clip = Clipboard.ContainsImage(); } catch (Exception hid) { Log.Hidden(hid); }
            if (!clip) { PickPictureForText(); return; }
            var m = Menus.Make(s);
            m.Item("The picture you copied", () => ReadTextFrom(ClipToTemp(), true), s);
            m.Item("Pick a picture…", PickPictureForText, s);
            m.Pop();
        }

        void PickPictureForText()
        {
            var f = PickFiles("Pick a picture with text", "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic;*.heif|All files|*.*");
            if (f != null && f.Length > 0) ReadTextFrom(f[0], false);
        }

        static string ClipToTemp()
        {
            try
            {
                using (var img = Clipboard.GetImage())
                {
                    if (img == null) return null;
                    string file = Path.Combine(Path.GetTempPath(), "Refill-clip-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".png");
                    img.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                    return file;
                }
            }
            catch (Exception ex) { Log.Crash(ex); return null; }
        }

        void ReadTextFrom(string file, bool temp)
        {
            if (file == null) { DarkDialog.Tell(this, "Nothing to read", "The copied picture couldn't be read. Copy it again, or pick the picture's file.", s); return; }
            var opt = st.Cv;
            if (opt.UseTesseract)
            {
                var need = EnginePacks.ForOcr(opt.OcrLang);
                if (need.Count > 0)
                {
                    string what = string.Join(" and ", need.Select(p => p.Name)) + ", about " + need.Sum(p => p.SizeMB) + " MB";
                    using (var d = new DarkConfirm("Download what this needs?", "Reading text with OCR+ needs " + what + ". Refill downloads it once, checks it, and keeps it in its own folder.\n\nTo skip the download, turn off OCR+ in Settings and Windows reads the text instead.", "Download", s))
                        if (d.ShowDialog(this) != DialogResult.OK) { if (temp) TryDelete(file); return; }
                    InstallPacks(need, () => ReadTextFrom(file, temp));
                    return;
                }
            }
            cvHint.Text = "Reading the text…";
            Task.Run(() =>
            {
                string text = null, err = null;
                try { text = Ocr.Read(file, opt.UseTesseract ? Eng.Tesseract : Eng.WinOcr, opt.OcrLang, CancellationToken.None).Text; }
                catch (ConvertError ex) { err = ex.Message; }
                catch (Exception ex) { Log.Crash(ex); err = "Something went wrong reading it (" + ex.Message.TrimEnd('.') + "). Try again, or try a sharper picture."; }
                Ui(() =>
                {
                    cvHint.Text = ConvertSub;
                    try
                    {
                        if (err != null) { DarkDialog.Tell(this, "Couldn't read the text", err, s); return; }
                        if (string.IsNullOrWhiteSpace(text)) { DarkDialog.Tell(this, "No text found", "Refill didn't find any text in that picture. A sharper or larger picture helps" + (opt.UseTesseract ? "." : ", or turn on OCR+ in Settings for more languages."), s); return; }
                        using (var d = new OcrTextDialog(text, file, s)) d.ShowDialog(this);
                    }
                    finally { if (temp) TryDelete(file); }
                });
            });
        }

        static void TryDelete(string f) { try { if (f != null && File.Exists(f)) File.Delete(f); } catch (Exception hid) { Log.Hidden(hid); } }

        void PdfToolsMenu()
        {
            var m = Menus.Make(s);
            m.Item("Pictures into one PDF…", () => RunPdfTool("images"), s);
            m.Item("Join PDFs…", () => RunPdfTool("merge"), s);
            m.Item("Split into single pages…", () => RunPdfTool("split"), s);
            m.Item("Turn pages right…", () => RunPdfTool("rotate"), s);
            m.Item("Turn pages left…", () => RunPdfTool("rotate-left"), s);
            m.Item("Turn pages upside down…", () => RunPdfTool("rotate-180"), s);
            m.Item("Add a password…", () => RunPdfTool("lock"), s);
            m.Item("Remove a password…", () => RunPdfTool("unlock"), s);
            m.Sep(s);
            // these go through the list like any conversion, and act on the PDFs picked here only
            m.Item("Make smaller…", () => { var f = PickFiles("Pick PDFs to make smaller", "PDF|*.pdf"); if (f != null) StartConvert(ConvertFiles(f).Where(j => !j.Running).ToList(), null, Presets.Get("pdfsmall")); }, s);
            m.Item("Make searchable (OCR)…", () => { var f = PickFiles("Pick scanned PDFs", "PDF|*.pdf"); if (f != null) StartConvert(ConvertFiles(f).Where(j => !j.Running).ToList(), Planner.Searchable, null); }, s);
            m.Pop();
        }

        static string PdfToolName(string tool)
        {
            switch (tool)
            {
                case "images": return "Pictures into a PDF";
                case "merge": return "Join";
                case "split": return "Split into pages";
                case "rotate": case "rotate-left": case "rotate-180": return "Turn pages";
                case "lock": return "Add a password";
                case "unlock": return "Remove the password";
            }
            return "PDF tools";
        }

        void RunPdfTool(string tool)
        {
            bool pictures = tool == "images";
            var files = PickFiles(pictures ? "Pick the pictures, in order" : tool == "merge" ? "Pick the PDFs to join" : "Pick a PDF",
                pictures ? "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic|All files|*.*" : "PDF|*.pdf");
            if (files == null || files.Length == 0) return;
            if (tool == "merge" && files.Length < 2) { DarkDialog.Tell(this, "Pick two or more PDFs", "Joining needs at least two PDFs. Pick them together in the window (hold Ctrl to pick more than one).", s); return; }
            if (!pictures && !EnginePacks.Has(Eng.Qpdf))
            {
                var pack = EnginePacks.For(Eng.Qpdf);
                using (var d = new DarkConfirm("Download what this needs?", "This needs " + pack.Name + ", about " + pack.SizeMB + " MB (" + pack.Licence + "). Refill downloads it once, checks it, and keeps it in its own folder.", "Download", s))
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                // once it's in, carry on where this left off (the password is asked for after the download, not skipped)
                InstallPacks(new List<EnginePack> { pack }, () => PdfToolAsk(tool, files));
                return;
            }
            PdfToolAsk(tool, files);
        }

        void PdfToolAsk(string tool, string[] files)
        {
            string pw = null;
            if (tool == "lock" || tool == "unlock")
                using (var d = new PasswordDialog(tool == "lock" ? "Add a password" : "Remove the password", tool == "lock" ? "Anyone opening the PDF will need it. Refill doesn't keep it." : "Type the PDF's current password.", s, tool == "lock"))
                {
                    if (d.ShowDialog(this) != DialogResult.OK || string.IsNullOrEmpty(d.Password)) return;
                    pw = d.Password;
                }
            PdfToolOn(tool, files, pw);
        }

        // the work shows as a row while it runs (with Stop), then as a finished row to open
        void PdfToolOn(string tool, string[] files, string pw)
        {
            var job = new ConvertJob { Src = files[0], Target = "pdf", Running = true, Progress = -1, Status = PdfToolName(tool) + "…", Cts = new CancellationTokenSource(), Tool = PdfToolName(tool) };
            lock (cvJobs) cvJobs.Add(job);
            RefreshConvert();
            var ct = job.Cts.Token;
            Task.Run(() =>
            {
                string result = null, err = null; bool stopped = false;
                try { result = PdfTools.Run(tool, files, pw, ct); }
                catch (OperationCanceledException) { stopped = true; }
                catch (ConvertError ex) { err = ex.Message; }
                catch (Exception ex) { Log.Crash(ex); err = "Something went wrong: " + ex.Message; }
                Ui(() =>
                {
                    job.Running = false; job.Done = true; job.Progress = -1;
                    try { job.Cts?.Dispose(); } catch (Exception hid) { Log.Hidden(hid); } job.Cts = null;
                    if (stopped) { job.Stopped = true; job.Status = "Stopped"; }
                    else if (err != null) { job.Error = err; job.Status = err; }
                    else { job.Out = result; job.Status = "Done: " + Path.GetFileName(result); }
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
                    catch (OperationCanceledException) { job.Status = "Stopped"; try { File.Delete(outPdf); } catch (Exception hid) { Log.Hidden(hid); } }
                    catch (ConvertError ex) { job.Error = ex.Message; job.Status = ex.Message; }
                    catch (Exception ex) { Log.Crash(ex); job.Error = ex.Message; job.Status = "Couldn't make the PDF: " + ex.Message; }
                    finally { job.Running = false; job.Done = true; }
                    Ui(RefreshConvert);
                });
            }
        }
    }
}
