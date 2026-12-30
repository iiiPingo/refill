using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Com = System.Runtime.InteropServices.ComTypes;

namespace Refill
{
    // The picture editor's way in and out: saving a copy, the clipboard, and pictures added to the picture.
    sealed partial class LookEdit
    {
        public string Info
        {
            get
            {
                if (st.Doc == null) return "Opening the picture…";
                var z = st.Doc.Out;
                return z.Width + " × " + z.Height + (st.Moving ? " · a GIF: you are editing the frame that was showing, saved as a still PNG" : " · the original stays unless you press Replace");
            }
        }
        readonly Timer quiet = new Timer { Interval = 4000 };
        void Tell(string text, bool stay = false)
        {
            st.Said = text;
            quiet.Stop();
            if (text != null && !stay) { quiet.Tick -= Hush; quiet.Tick += Hush; quiet.Start(); }
            Told?.Invoke();
        }
        void Hush(object o, EventArgs e) { quiet.Stop(); st.Said = null; Told?.Invoke(); }
        static void TellOn(LookEditState st, string text) { if (st.View != null) st.View.Tell(text); else st.Said = null; }

        // the picture has been read
        public void Ready() { Redo(true); Told?.Invoke(); }

        // ------------------------------------------------------------ leaving
        public void Leave() { if (MayGo(() => Left?.Invoke())) Left?.Invoke(); }

        public static Func<DialogResult> AnswerForTest;
        public bool MayGo(Action then)
        {
            EndTyping(); if (cropOn) EndCrop(true);
            if (!st.Dirty) return true;
            DialogResult say;
            if (AnswerForTest != null) say = AnswerForTest();
            else using (var d = new LookLeave(s)) say = d.ShowDialog(FindForm());
            if (say == DialogResult.No) return true;
            if (say == DialogResult.OK) SaveCopy(then);
            return false;
        }

        internal sealed class LookLeave : DarkDialog
        {
            public LookLeave(float s, string words = "Save them as a new picture, or leave without them. The original stays as it is either way.") : base("Save your changes?", s, 176)
            {
                Controls.Add(new SLabel { Text = words, Font = Theme.Body(10f), ForeColor = Theme.Sub, Location = new Point(S(24), S(58)), Size = new Size(S(412), S(44)), BackColor = Theme.Bg, UseMnemonic = false });
                int x = S(460 - 24);
                FlatBtn Add(string text, DialogResult gives, bool main)
                {
                    var b = new FlatBtn(text, s, main); b.Width = Ux.Wide(text, b.Font, TextFormatFlags.Default) + S(34);
                    x -= b.Width; b.Location = new Point(x, S(122)); x -= S(10);
                    b.Click += (o, e) => { DialogResult = gives; Close(); };
                    Controls.Add(b); return b;
                }
                Add("Save copy", DialogResult.OK, true); Add("Discard", DialogResult.No, false); Add("Keep editing", DialogResult.Cancel, false);
            }
        }

        // ------------------------------------------------------------ save a copy
        public static Func<string, string> AskForTest;   // the suggested name in, a path out
        internal static bool CanWrite(string dir)
        {
            try
            {
                string probe = Path.Combine(dir, ".refill-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch (Exception hid) { Log.Hidden(hid); return false; }
        }

        public void SaveCopy(Action then, bool replace = false)
        {
            if (st.Busy || st.Doc == null) return;
            EndTyping(); if (cropOn) EndCrop(true);
            string ext = (Path.GetExtension(st.Path) ?? "").ToLowerInvariant();
            if (ext != ".jpg" && ext != ".jpeg" && ext != ".jfif") ext = ".png";   // PNG keeps what is see-through; anything else becomes one
            string dir = Path.GetDirectoryName(st.Path), name = Path.GetFileNameWithoutExtension(st.Path);
            if (!name.EndsWith("(edited)", StringComparison.OrdinalIgnoreCase)) name += " (edited)";
            if (!CanWrite(dir))
            {
                replace = false;
                string to;
                if (AskForTest != null) to = AskForTest(name + ext);
                else using (var d = new SaveFileDialog { Title = "Save the edited picture", FileName = name + ext, DefaultExt = ext.Substring(1), OverwritePrompt = false, Filter = ext == ".png" ? "PNG picture (*.png)|*.png" : "JPG picture (*.jpg)|*.jpg;*.jpeg;*.jfif", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) })
                        to = d.ShowDialog(FindForm()) == DialogResult.OK ? d.FileName : null;
                if (string.IsNullOrEmpty(to)) return;
                dir = Path.GetDirectoryName(to); name = Path.GetFileNameWithoutExtension(to);
            }
            var doc = st.Doc.Copy(); var state = st; var host = req.Host; string made = null, original = st.Path;
            st.Busy = true; Tell("Saving…", true); Invalidate();
            bool began = host.SaveJob("Save a copy", c =>
            {
                string temp = Path.Combine(dir, ".refill-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (var full = LookEditArt.Full(doc, doc.Pic))
                    using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    {
                        if (ext == ".png") using (var ms = new MemoryStream()) { full.Save(ms, ImageFormat.Png); ms.WriteTo(f); }
                        else using (var flat = OnWhite(full, true)) { var jpg = ImageIo.JpegBytes(flat, 92); f.Write(jpg, 0, jpg.Length); }
                    }
                    made = Converter.Unique(Path.Combine(dir, name), ext);   // never over a file that is there
                    File.Move(temp, made);
                    if (!replace) return host.Made(made);
                    var done = host.Replaced(made, original);
                    made = done.Paths.LastOrDefault() ?? made;
                    return done;
                }
                finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception hid) { Log.Hidden(hid); } }
            }, r =>
            {
                state.Busy = false;
                if (!r.Ok || made == null)
                {
                    TellOn(state, "Couldn't save it. " + (r.Errors.FirstOrDefault() ?? ""));
                    state.View?.Invalidate(); return;
                }
                state.Saved(doc.Rev);
                TellOn(state, "Saved as " + Path.GetFileName(made));
                state.View?.Invalidate();
                if (then != null) then(); else host.Kept(made, r.Batch, replace && !r.KeptBoth);   // Save and Ctrl+S: done, back to the pictures
            });
            if (!began) { state.Busy = false; Tell(null); }   // another file job is still running, and the window has said so
        }

        // a JPG and the plain clipboard picture have nothing see-through: white there, not black
        static Bitmap OnWhite(Bitmap b, bool reuse)
        {
            using (var data = new Bitmap(b)) return ImageIo.OnWhite(data);
        }

        // the finished picture, for a chat or a document
        void CopyResult()
        {
            if (st.Busy) return;
            var doc = st.Doc.Copy(); var state = st;
            st.Busy = true; Tell("Copying…", true);
            var ui = UiTasks.Here;
            Task.Run(() =>
            {
                using (var full = LookEditArt.Full(doc, doc.Pic))
                {
                    var png = new MemoryStream(); full.Save(png, ImageFormat.Png);
                    return (png, flat: OnWhite(full, false));
                }
            }).ContinueWith(t =>
            {
                state.Busy = false;
                try
                {
                    if (t.IsFaulted) throw t.Exception.GetBaseException();
                    var data = new DataObject();
                    data.SetData("PNG", false, t.Result.png);
                    data.SetImage(t.Result.flat);
                    Clipboard.SetDataObject(data, true);
                    t.Result.flat.Dispose();
                    TellOn(state, "Copied the picture");
                }
                catch (Exception ex) { Log.Crash(ex); TellOn(state, "Couldn't copy it."); }
                state.View?.Invalidate();
            }, ui);
        }

        // ------------------------------------------------------------ add pictures
        static string lastDir;
        void AddMenu()
        {
            var m = Menus.Make(s);
            m.Item("From Gallery", OpenPicker, s);
            m.Item("From files", FromFiles, s);
            var r = hits["add"];
            m.PopAt(PointToScreen(new Point((int)r.X, (int)bar.Y - S(12) - S(66))));
        }
        void FromFiles()
        {
            string all = string.Join(";", Classifier.ImageExt.Concat(Classifier.LogoExt).Where(x => x != ".svg").Distinct().Select(x => "*" + x));
            using (var d = new OpenFileDialog { Title = "Add pictures", Filter = "Pictures|" + all, Multiselect = true, CheckFileExists = true, InitialDirectory = lastDir ?? Path.GetDirectoryName(st.Path) })
            {
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                lastDir = Path.GetDirectoryName(d.FileName);
                AddFiles(d.FileNames);
            }
        }

        public void AddFiles(IEnumerable<string> files)
        {
            var list = files.Where(f => GalleryItem.IsPicture(f) && Formats.Ext(f) != "svg" && File.Exists(f)).Take(20).ToList();
            if (list.Count == 0) { Tell("That isn't a picture."); return; }
            Add(list.Select(f => (Func<EditPic>)(() => EditPic.From(f))).ToList());
        }

        // read one after another off the window's thread, then put on together
        void Add(List<Func<EditPic>> open)
        {
            if (st.Doc == null || open.Count == 0) return;
            var state = st; var ui = UiTasks.Here;
            Tell(open.Count == 1 ? "Adding the picture…" : "Adding " + open.Count + " pictures…", true);
            Task.Run(() =>
            {
                var got = new List<EditPic>(); string why = null;
                foreach (var o in open)
                    try { got.Add(o()); }
                    catch (Exception ex) { Log.Hidden(ex); why = ex is IOException && ex.Message.Length < 90 ? ex.Message : "Refill couldn't open that picture."; }
                return (got, why);
            }).ContinueWith(t =>
            {
                if (state.Gone) { foreach (var p in t.Result.got) p.Dispose(); return; }
                if (t.Result.got.Count > 0)
                {
                    if (state.View != null) { state.View.EndTyping(); if (state.View.cropOn) state.View.EndCrop(true); }
                    Put(state, t.Result.got);
                }
                TellOn(state, t.Result.why);
                state.View?.Redo(true);
            }, ui);
        }

        // in the middle, at up to 60% of the picture, the last one selected; several lie a little apart
        static void Put(LookEditState st, List<EditPic> pics)
        {
            st.Mark(); st.Tool = null;
            var c = st.Doc.Crop; float step = (float)Math.Round(Math.Min(c.Width, c.Height) * .04f);
            for (int i = 0; i < pics.Count; i++)
            {
                var p = pics[i]; st.Keep(p);
                float f = Math.Min(1, Math.Min(c.Width * .6f / p.Size.Width, c.Height * .6f / p.Size.Height)), by = (i - (pics.Count - 1) / 2f) * step;
                var t = new EditThing { Id = st.NewId(), Kind = EditKind.Picture, Pic = p, W = Math.Max(1, (float)Math.Round(p.Size.Width * f)), H = Math.Max(1, (float)Math.Round(p.Size.Height * f)), X = c.X + c.Width / 2 + by, Y = c.Y + c.Height / 2 + by };
                t.Settle();
                st.Doc.Things.Add(t); st.Picked = t.Id;
            }
        }

        // ------------------------------------------------------------ paste and drop
        void Paste()
        {
            IDataObject d = null;
            try { d = Clipboard.GetDataObject(); } catch (Exception hid) { Log.Hidden(hid); }
            if (!Take(d)) Tell("There is no picture on the clipboard.");
        }

        static bool Takes(IDataObject d)
        {
            if (d == null) return false;
            var files = FileActions.FilesOn(d);
            if (files.Count > 0) return files.Any(GalleryItem.IsPicture);
            return d.GetDataPresent("PNG") || d.GetDataPresent(DataFormats.Bitmap) || d.GetDataPresent("FileGroupDescriptorW") || Address(d) != null;
        }
        protected override void OnDragEnter(DragEventArgs e) { base.OnDragEnter(e); e.Effect = st.Doc != null && picker == null && Takes(e.Data) ? DragDropEffects.Copy & e.AllowedEffect : DragDropEffects.None; }
        protected override void OnDragOver(DragEventArgs e) { base.OnDragOver(e); OnDragEnter(e); }
        protected override void OnDragDrop(DragEventArgs e) { base.OnDragDrop(e); if (st.Doc != null && picker == null && !Take(e.Data)) Tell("That isn't a picture."); }

        // files first, then the picture itself, then a browser's file, then its address
        public bool Take(IDataObject d)
        {
            if (d == null) return false;
            try
            {
                var files = FileActions.FilesOn(d);
                if (files.Count > 0) { if (!files.Any(GalleryItem.IsPicture)) return false; AddFiles(files); return true; }
                byte[] bytes = d.GetDataPresent("PNG") && d.GetData("PNG") is MemoryStream m ? m.ToArray() : Virtual(d);
                if (bytes != null) { Add(new List<Func<EditPic>> { () => Decode(bytes) }); return true; }
                if (d.GetDataPresent(DataFormats.Bitmap) && d.GetData(DataFormats.Bitmap) is Bitmap b) { var mine = EditPic.Plain(b); b.Dispose(); Add(new List<Func<EditPic>> { () => EditPic.From(mine) }); return true; }
                string url = Address(d);
                if (url != null) { Add(new List<Func<EditPic>> { () => Decode(Fetch(url)) }); return true; }
            }
            catch (Exception ex) { Log.Crash(ex); }
            return false;
        }

        // any kind Windows can read; it wants a file, so it gets one for a moment
        static EditPic Decode(byte[] bytes)
        {
            string temp = Path.Combine(Path.GetTempPath(), "refill-" + Guid.NewGuid().ToString("N") + ".img");
            try
            {
                File.WriteAllBytes(temp, bytes);
                ImageProbe.Fit(temp, 1, 1, out var z);
                if ((long)z.Width * z.Height > EditPic.MostPixels) throw new IOException(EditPic.TooBig);
                using (var b = ImageIo.Load(temp)) return EditPic.From(EditPic.Plain(b));
            }
            finally { try { File.Delete(temp); } catch (Exception hid) { Log.Hidden(hid); } }
        }

        const int MostBytes = 60 << 20;
        // the file a browser carries inside the drag itself
        static byte[] Virtual(IDataObject d)
        {
            if (!d.GetDataPresent("FileGroupDescriptorW") || !(d is Com.IDataObject com)) return null;
            var f = new Com.FORMATETC { cfFormat = (short)DataFormats.GetFormat("FileContents").Id, dwAspect = Com.DVASPECT.DVASPECT_CONTENT, lindex = 0, tymed = Com.TYMED.TYMED_ISTREAM | Com.TYMED.TYMED_HGLOBAL };
            Com.STGMEDIUM got;
            try { com.GetData(ref f, out got); } catch (Exception hid) { Log.Hidden(hid); return null; }
            try
            {
                if (got.tymed == Com.TYMED.TYMED_ISTREAM)
                {
                    var from = (Com.IStream)Marshal.GetObjectForIUnknown(got.unionmember);
                    var all = new MemoryStream(); var buf = new byte[65536]; IntPtr n = Marshal.AllocHGlobal(4);
                    try { while (true) { from.Read(buf, buf.Length, n); int read = Marshal.ReadInt32(n); if (read <= 0) break; all.Write(buf, 0, read); if (all.Length > MostBytes) return null; } }
                    finally { Marshal.FreeHGlobal(n); Marshal.ReleaseComObject(from); }
                    return all.Length > 0 ? all.ToArray() : null;
                }
                if (got.tymed == Com.TYMED.TYMED_HGLOBAL)
                {
                    long size = (long)GlobalSize(got.unionmember); if (size <= 0 || size > MostBytes) return null;
                    IntPtr p = GlobalLock(got.unionmember); if (p == IntPtr.Zero) return null;
                    try { var b = new byte[size]; Marshal.Copy(p, b, 0, b.Length); return b; } finally { GlobalUnlock(got.unionmember); }
                }
            }
            finally { ReleaseStgMedium(ref got); }
            return null;
        }
        [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref Com.STGMEDIUM m);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
        [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr h);

        // the picture's own address in what a web page puts on a drag: its <img>, or a link that ends like a picture
        static string Address(IDataObject d)
        {
            try
            {
                if (d.GetDataPresent(DataFormats.Html) && d.GetData(DataFormats.Html) is string html)
                {
                    var m = Regex.Match(html, "<img[^>]+?src\\s*=\\s*[\"']([^\"']+)", RegexOptions.IgnoreCase);
                    if (m.Success) { string a = WebUtility.HtmlDecode(m.Groups[1].Value); if (a.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) || a.StartsWith("http://") || a.StartsWith("https://")) return a; }
                }
                if (d.GetDataPresent(DataFormats.UnicodeText) && d.GetData(DataFormats.UnicodeText) is string t && Uri.TryCreate(t.Trim(), UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https") && GalleryItem.IsPicture(u.AbsolutePath)) return u.AbsoluteUri;
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return null;
        }
        // every hop is checked: a web page may not point Refill at this PC or the home network
        static WebResponse Ask(Uri at)
        {
            for (int hop = 0; hop < 6; hop++)
            {
                if (!Outside(at)) throw new IOException("That picture is on this PC or your own network, so Refill won't fetch it. Save it first, then add it.");
                var q = (HttpWebRequest)WebRequest.Create(at); q.UserAgent = "Refill"; q.Timeout = 15000; q.ReadWriteTimeout = 15000; q.AllowAutoRedirect = false;
                var r = (HttpWebResponse)q.GetResponse();
                string next = (int)r.StatusCode >= 300 && (int)r.StatusCode < 400 ? r.Headers["Location"] : null;
                if (next == null) return r;
                r.Dispose();
                at = new Uri(at, next);
            }
            throw new IOException("The website wouldn't give Refill that picture. Save it first, then add it.");
        }
        internal static bool Outside(Uri u)
        {
            if (u.Scheme != "http" && u.Scheme != "https") return false;
            if (u.IsLoopback) return false;
            IPAddress[] all;
            if (IPAddress.TryParse(u.DnsSafeHost, out var one)) all = new[] { one };
            else try { all = Dns.GetHostAddresses(u.DnsSafeHost); } catch (Exception hid) { Log.Hidden(hid); return true; }   // no such site: the request says so itself
            return all.All(Public);
        }
        static bool Public(IPAddress a)
        {
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            if (IPAddress.IsLoopback(a)) return false;
            var b = a.GetAddressBytes();
            if (b.Length == 16) return !(a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || a.IsIPv6Multicast || (b[0] & 0xfe) == 0xfc || a.Equals(IPAddress.IPv6Any));
            return !(b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224 || b[0] == 169 && b[1] == 254 || b[0] == 192 && b[1] == 168
                || b[0] == 172 && b[1] >= 16 && b[1] < 32 || b[0] == 100 && b[1] >= 64 && b[1] < 128);
        }
        static byte[] Fetch(string url)
        {
            if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int at = url.IndexOf(','); if (at < 0 || url.IndexOf("base64", 0, at, StringComparison.OrdinalIgnoreCase) < 0) throw new IOException("Refill couldn't open that picture.");
                return Convert.FromBase64String(url.Substring(at + 1));
            }
            try
            {
                using (var r = Ask(new Uri(url))) using (var from = r.GetResponseStream())
                {
                    var all = new MemoryStream(); var buf = new byte[65536]; int n;
                    while ((n = from.Read(buf, 0, buf.Length)) > 0) { all.Write(buf, 0, n); if (all.Length > MostBytes) throw new IOException("That picture is too big to add."); }
                    return all.ToArray();
                }
            }
            catch (WebException ex) { Log.Hidden(ex); throw new IOException("The website wouldn't give Refill that picture. Save it first, then add it."); }
        }
    }
}
