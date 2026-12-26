using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // "Send to phone": a code to scan, and how far it is. The door (PhoneServer) is open exactly as long as this window.
    sealed class PhoneWindow : Form, IScaled
    {
        public const string Name_ = "Send to phone";
        public static PhoneWindow Current { get; private set; }
        public static Action ShowShelf = ShelfStore.Show;          // tests: nothing
        public static Func<string> SaveDir = () => { var st = Settings.Load(); return string.IsNullOrEmpty(st.DownloadDir) ? Paths.Downloads : st.DownloadDir; };
        const int MostFiles = 500;

        // from any menu: opens it for these files (none: only for what the phone sends). A second one takes the first one's place
        public static void Send(IEnumerable<string> paths, float scale)
        {
            Current?.Close();
            var w = new PhoneWindow(paths.ToList(), scale);
            Current = w;
            w.Show(); w.Activate();
            try { Native.SetForegroundWindow(w.Handle); } catch (Exception hid) { Log.Hidden(hid); }
        }

        enum Step { Starting, Code, NoNetwork, NoFiles, Asking, Blocked, Public, Failed }
        readonly float s;
        public float GlassScale => s;
        int S(float v) => (int)Math.Round(v * s);
        readonly List<string> wanted;
        List<string> files = new List<string>();
        readonly FlatBtn done, again, open, net;
        readonly Font fTitle, fSub, fBig;
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 250 };
        PhoneServer server; Qr qr; NetCard card; List<NetCard> cards = new List<NetCard>();
        string picked;             // the network he chose, by its card's name
        Step step = Step.Starting; int turn;
        string sub = "", line1 = "", line2 = "", shown = "";
        double part = -1, speed; long lastMoved; readonly Stopwatch clock = Stopwatch.StartNew();
        DateTime shownAt, askedAt, gotAt; int gotTold; bool checking, more;

        public PhoneServer ServerForTest => server;
        public string SaysForTest => step == Step.Code ? line1 + " / " + line2 : Sentence;
        public bool HasCodeForTest => step == Step.Code && qr != null;
        public FlatBtn DoneForTest => done; public FlatBtn AgainForTest => again; public FlatBtn OpenForTest => open; public FlatBtn NetForTest => net;

        PhoneWindow(List<string> paths, float scale)
        {
            wanted = paths; s = scale;
            Text = Name_;
            Icon = Theme.AppIcon;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;   // a widget, like the New download card
            KeyPreview = true; MaximizeBox = false;   // Esc closes it, whatever has the focus
            AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            fTitle = Theme.UiTitle(12.5f); fSub = Theme.Body(9.5f); fBig = Theme.UiSemi(11.5f);
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Size = new Size(S(360), Math.Min(wa.Height, S(516)));
            Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + (wa.Height - Height) / 2);
            WindowRise.Ready(this);

            done = Add("Done", true, Close);
            again = Add("Try again", true, Restart);
            open = Add("", false, OpenWindows);
            net = Add("", false, PickNet); net.Drop = true;
            tick.Tick += (o, e) => { try { Look(); } catch (Exception ex) { Log.Crash(ex); } };
            KeyDown += (o, e) => { if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Close(); } };
            Arrange();
        }

        FlatBtn Add(string text, bool primary, Action click)
        {
            var b = new FlatBtn(text, s, primary) { Height = S(38), Visible = false };
            b.Click += (o, e) => { try { click(); } catch (Exception ex) { Log.Crash(ex); } };
            Controls.Add(b);
            return b;
        }

        protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ClassStyle |= 0x00020000; cp.ExStyle |= 0x80; return cp; } }   // CS_DROPSHADOW; a tool window (no Alt+Tab)
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dark = 1; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                int round = 2; Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
                int edge = Theme.EdgeRef(Theme.Bg); Native.DwmSetWindowAttribute(Handle, 34, ref edge, 4);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }
        protected override void OnLoad(EventArgs e) { base.OnLoad(e); GlassUi.Wear(this); NetworkChange.NetworkAddressChanged += Moved; Restart(); }
        protected override void OnShown(EventArgs e) { base.OnShown(e); WindowRise.In(this, s, 10, 180); }
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            NetworkChange.NetworkAddressChanged -= Moved;
            tick.Stop(); turn++; server?.Dispose();
            if (Current == this) Current = null;
            base.OnFormClosed(e);
        }
        protected override void Dispose(bool disposing) { if (disposing) { tick.Dispose(); server?.Dispose(); fTitle?.Dispose(); fSub?.Dispose(); fBig?.Dispose(); } base.Dispose(disposing); }

        // the Wi-Fi went, or changed: a code for an address that is gone would be a dead one
        void Moved(object o, EventArgs e)
        {
            try { BeginInvoke((Action)(() => { if (step == Step.NoNetwork || card != null && server != null) Task.Run(() => PhoneNet.Cards()).ContinueWith(t => { if (!IsDisposed && !t.IsFaulted && (card == null ? t.Result.Count > 0 : !t.Result.Any(c => c.Ip.Equals(card.Ip)))) Restart(); }, UiTasks.Here); })); }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // ------------------------------------------------------------ opening the door
        static List<string> Spread(List<string> paths, out bool more)
        {
            var list = new List<string>(); more = false;
            foreach (var p in paths)
            {
                if (File.Exists(p)) list.Add(p);
                else if (Directory.Exists(p))
                    try { list.AddRange(Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Where(f => (File.GetAttributes(f) & (FileAttributes.Hidden | FileAttributes.System)) == 0).Take(MostFiles + 1)); } catch (Exception hid) { Log.Hidden(hid); }
                if (list.Count > MostFiles) { more = true; return list.Take(MostFiles).ToList(); }
            }
            return list;
        }

        void Restart()
        {
            server?.Dispose(); server = null; qr = null; part = -1; speed = 0; lastMoved = 0; gotTold = 0;
            int mine = ++turn; Go(Step.Starting);
            string want = picked;
            Task.Run(() =>
            {
                var found = Spread(wanted, out bool many);
                var all = PhoneNet.Cards();
                var c = all.FirstOrDefault(x => x.Name == want) ?? all.FirstOrDefault();
                PhoneServer srv = null; var door = PhoneDoor.Open; bool failed = false;
                if (c != null && (found.Count > 0 || wanted.Count == 0))
                {
                    door = PhoneNet.Door(c);
                    // it has to be listening for Windows to ask about it
                    if (door == PhoneDoor.Open || door == PhoneDoor.Asking)
                        try { srv = new PhoneServer(found, SaveDir()); srv.Saved = p => ShelfStore.Add(new[] { p }); srv.Open(c.Ip); }
                        catch (Exception ex) { Log.Write("phone: couldn't listen: " + ex.Message); srv?.Dispose(); srv = null; failed = true; }
                }
                return (found, many, all, c, srv, door, failed);
            }).ContinueWith(t =>
            {
                if (t.IsFaulted) { Log.Crash(t.Exception); if (!IsDisposed && mine == turn) Go(Step.Failed); return; }
                var r = t.Result;
                if (IsDisposed || mine != turn) { r.srv?.Dispose(); return; }
                files = r.found; more = r.many; cards = r.all; card = r.c; server = r.srv;
                if (server != null) qr = new Qr(server.Url);
                long size = server?.Files.Sum(f => f.Size) ?? 0;
                sub = wanted.Count == 0 ? "Pick files on your phone" : files.Count == 1 ? Path.GetFileName(files[0]) : (more ? "The first " : "") + files.Count + " files" + (size > 0 ? " · " + Fmt.Bytes(size) : "");
                askedAt = DateTime.UtcNow;
                Go(wanted.Count > 0 && files.Count == 0 ? Step.NoFiles : card == null ? Step.NoNetwork : r.failed ? Step.Failed
                    : r.door == PhoneDoor.Asking ? Step.Asking : r.door == PhoneDoor.Blocked ? Step.Blocked : r.door == PhoneDoor.PublicOnly ? Step.Public : Step.Code);
            }, UiTasks.Here);
        }

        string Sentence
        {
            get
            {
                switch (step)
                {
                    case Step.Starting: return "Getting ready…";
                    case Step.NoFiles: return wanted.Count == 1 ? "That file isn't there any more." : "Those files aren't there any more.";
                    case Step.NoNetwork: return "This PC isn't on a home network. Connect it to the same Wi-Fi as your phone, then try again.";
                    case Step.Asking: return "Windows is asking whether Refill may use your network. Press Allow there, and the code shows up here.";
                    case Step.Blocked: return "Windows Firewall keeps your phone out. In its list, tick Refill for private and public networks, then try again.";
                    case Step.Public: return (card != null && card.Network.Length > 0 ? card.Network : "This network") + " is set to Public, so Windows keeps your phone out. If it's your own Wi-Fi, set it to Private, then try again.";
                    default: return "Refill couldn't open a way in for your phone. Try again.";
                }
            }
        }

        void Go(Step to)
        {
            step = to; shownAt = DateTime.UtcNow;
            bool code = step == Step.Code;
            again.Visible = step == Step.NoNetwork || step == Step.Blocked || step == Step.Public || step == Step.Failed;
            open.Visible = step == Step.Blocked || step == Step.Public || step == Step.NoNetwork || step == Step.Asking;
            open.Text = step == Step.Blocked ? "Open Windows Firewall" : step == Step.Asking ? "Show the code anyway" : "Open network settings";
            done.Visible = !again.Visible;
            net.Visible = cards.Count > 1 && (code || step == Step.Blocked || step == Step.Public) && !(server?.Seen ?? false);
            // the next step is the main button: Windows' own page first, then Try again
            open.Primary = open.Visible && again.Visible; again.Primary = !open.Primary; done.Primary = code; done.Text = code || step == Step.NoFiles ? "Done" : "Cancel";
            if (step == Step.NoFiles) done.Primary = true;
            foreach (var b in new[] { open, again, done }) b.Invalidate();
            if (step != Step.Starting) Height = Math.Min(Screen.FromControl(this).WorkingArea.Height, S(code ? 516 : step == Step.NoFiles ? 210 : 312));
            Look(); Arrange(); Invalidate();
            tick.Enabled = code || step == Step.Asking;
            if (open.Primary) open.Focus(); else if (!done.Visible) again.Focus(); else done.Focus();
        }

        void OpenWindows()
        {
            if (step == Step.Asking) { Go(Step.Code); return; }
            var how = step == Step.Blocked ? new ProcessStartInfo("control.exe", "/name Microsoft.WindowsFirewall /page pageConfigureApps") : new ProcessStartInfo("ms-settings:network");
            how.UseShellExecute = true;
            // out of the way of Windows' page, into the corner: with no taskbar button, behind it would be lost
            var wa = Screen.FromControl(this).WorkingArea;
            Location = new Point(wa.Right - Width - S(14), wa.Bottom - Height - S(14));
            open.Primary = false; again.Primary = true; open.Invalidate(); again.Invalidate(); again.Focus();
            try { Process.Start(how)?.Dispose(); } catch (Exception ex) { Log.Write("phone: " + ex.Message); }
        }

        void PickNet()
        {
            var m = Menus.Make(s);
            m.Head("Which network is your phone on?", s);
            foreach (var c in cards) { var one = c; var it = m.Item(c.Label, () => { picked = one.Name; Restart(); }, s); it.Checked = one.Name == card?.Name; }
            KitMenu.Open(m, net.PointToScreen(new Point(0, net.Height + S(4))));
        }

        // ------------------------------------------------------------ how it goes
        void Look()
        {
            if (step == Step.Asking)
            {
                // once he has pressed Allow (or not), Windows' list says so
                if (checking || (DateTime.UtcNow - askedAt).TotalSeconds < 1.5) return;
                checking = true; int mine = turn; var c = card;
                Task.Run(() => PhoneNet.Door(c)).ContinueWith(t =>
                {
                    checking = false; askedAt = DateTime.UtcNow;
                    if (IsDisposed || mine != turn || step != Step.Asking || t.IsFaulted || t.Result == PhoneDoor.Asking) return;
                    if (t.Result == PhoneDoor.Open) Go(Step.Code); else { server?.Dispose(); server = null; Go(t.Result == PhoneDoor.PublicOnly ? Step.Public : Step.Blocked); }
                }, UiTasks.Here);
                return;
            }
            if (step != Step.Code || server == null) return;
            var srv = server;
            long moved = Interlocked.Read(ref srv.Moved); double ms = clock.Elapsed.TotalMilliseconds; clock.Restart();
            if (ms > 50) speed = moved == lastMoved ? speed * .6 : speed * .7 + (moved - lastMoved) / ms * 1000 * .3;
            lastMoved = moved;
            string rate = speed > 50000 ? " · " + Fmt.Bytes((long)speed) + "/s" : "";
            int all = srv.Files.Count, sent = srv.Files.Count(f => f.Done), got; lock (srv.Got) got = srv.Got.Count;
            if (got > gotTold && !srv.Busy) { if (gotAt == DateTime.MinValue) gotAt = DateTime.UtcNow; if ((DateTime.UtcNow - gotAt).TotalSeconds > 1) { gotTold = got; gotAt = DateTime.MinValue; try { ShowShelf(); } catch (Exception hid) { Log.Hidden(hid); } } }
            string saved = got == 0 ? "" : got == 1 ? Path.GetFileName(srv.Got[0]) + " is in Downloads and on the Shelf" : got + " files are in Downloads and on the Shelf";
            var now = srv.Now; string coming = srv.Coming;
            part = -1;
            if (coming.Length > 0) { part = srv.ComingSize > 0 ? Math.Min(1, Interlocked.Read(ref srv.ComingHave) / (double)srv.ComingSize) : 0; line1 = "Getting " + coming; line2 = (int)(part * 100) + "%" + rate; }
            else if (srv.Busy && now != null)
            {
                part = now.Size > 0 ? Math.Min(1, now.Have / (double)now.Size) : 1;
                line1 = "Sending " + now.Name; line2 = (all > 1 ? sent + " of " + all + " sent" : (int)(part * 100) + "%") + rate;
                if (all > 1) { long size = srv.Files.Sum(f => f.Size); part = size > 0 ? Math.Min(1, srv.Files.Sum(f => f.Have) / (double)size) : part; }
            }
            else if (srv.Trouble.Length > 0) { line1 = "That didn't work"; line2 = srv.Trouble; }
            else if (got > 0) { line1 = "Saved"; line2 = saved; }
            else if (all > 0 && sent == all) { line1 = "Sent"; line2 = all == 1 ? srv.Files[0].Name + " is on your phone" : "All " + all + " files are on your phone"; }
            else if (sent > 0) { line1 = sent + " of " + all + " sent"; line2 = "Tap the rest on your phone"; }
            else if (srv.Seen) { line1 = "Your phone is here"; line2 = all == 0 ? "Pick files there to send them" : all == 1 ? "Open it there to save it" : "Tap a file there, or Save all"; }
            else if ((DateTime.UtcNow - shownAt).TotalSeconds > 30) { line1 = "Scan it with your camera"; line2 = "Page won't open? Put your phone on the same Wi-Fi."; }
            else { line1 = "Scan it with your camera"; line2 = cards.Count > 1 ? "Your phone has to be on the same Wi-Fi" : "Same Wi-Fi" + (card != null && card.Network.Length > 0 ? ": " + card.Network : ""); }
            string say = line1 + "|" + line2 + "|" + part;
            if (say != shown) { shown = say; Invalidate(); }
            string b = srv.Busy ? "Stop" : "Done";
            if (done.Text != b) { done.Text = b; done.Primary = b == "Done"; done.Invalidate(); }
            bool n = cards.Count > 1 && !srv.Seen;
            if (net.Visible != n) { net.Visible = n; Arrange(); }
        }

        const int Pad = 24, Card = 264;
        Rectangle CloseBox => new Rectangle(ClientSize.Width - S(14) - S(30), S(14), S(30), S(30));
        Rectangle CardBox => new Rectangle((ClientSize.Width - S(Card)) / 2, S(82), S(Card), S(Card));
        void Arrange()
        {
            if (done == null) return;
            int w = ClientSize.Width - 2 * S(Pad), y = ClientSize.Height - S(20) - S(38);
            done.SetBounds(S(Pad), y, w, S(38)); again.SetBounds(S(Pad), y, w, S(38));
            open.SetBounds(S(Pad), y - (again.Visible || done.Visible ? S(46) : 0), w, S(38));
            if (card != null) net.Text = card.Label;
            int nw = Math.Min(w, Ux.Wide(net.Text, net.Font) + S(52));
            net.SetBounds((ClientSize.Width - nw) / 2, step == Step.Code ? S(82 + Card + 60) : open.Top - S(48), nw, S(34));
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Arrange(); }

        protected override void OnPaintBackground(PaintEventArgs e) => Theme.Back(e.Graphics, this);
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int w = ClientSize.Width; if (w <= 0 || ClientSize.Height <= 0) return;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int tw = CloseBox.X - S(8) - S(Pad);
            Ux.Text(g, wanted.Count == 0 ? "Get files from your phone" : Name_, fTitle, new Rectangle(S(Pad), S(18), tw, S(28)), Theme.Text, Ux.L);
            Ux.Text(g, sub, fSub, new Rectangle(S(Pad), S(45), w - 2 * S(Pad), S(20)), Theme.Sub, Ux.L);
            RoundButton.Draw(g, CloseBox, "\uE711", s, 1, closeHover, closeHover && pressed);
            if (step != Step.Code || qr == null)
            {
                int bottom = (net.Visible ? net.Top : open.Visible ? open.Top : done.Top) - S(16);
                Ux.Text(g, Sentence, fBig, new Rectangle(S(Pad), S(82), w - 2 * S(Pad), bottom - S(82)), Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                return;
            }
            qr.Draw(g, CardBox, S(18));
            int y = CardBox.Bottom + S(12);
            var mid = Ux.C | TextFormatFlags.EndEllipsis;
            Ux.Text(g, line1, fBig, new Rectangle(S(Pad), y, w - 2 * S(Pad), S(24)), Theme.Text, mid);
            // a longer sentence takes a second line rather than being cut
            Ux.Text(g, line2, fSub, new Rectangle(S(Pad), y + S(25), w - 2 * S(Pad), S(38)), Theme.Sub, TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            if (part >= 0)
            {
                var bar = new RectangleF(S(Pad), y + S(54), w - 2 * S(Pad), S(4));
                Theme.Fill(g, bar, Theme.Raised, bar.Height / 2);
                if (part > 0) Theme.Fill(g, new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, (float)(bar.Width * part)), bar.Height), Theme.Accent, bar.Height / 2);
            }
        }

        // ------------------------------------------------------------ moved by any empty part, closed by its cross
        bool closeHover, pressed;
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) { long l = m.LParam.ToInt64(); var p = PointToClient(new Point(unchecked((short)(l & 0xffff)), unchecked((short)(l >> 16 & 0xffff)))); m.Result = (IntPtr)(CloseBox.Contains(p) ? 1 : 2); return; }
            base.WndProc(ref m);
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); bool h = CloseBox.Contains(e.Location); if (h != closeHover) { closeHover = h; Invalidate(CloseBox); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (closeHover) { closeHover = false; Invalidate(CloseBox); } }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left && closeHover) { pressed = true; Invalidate(CloseBox); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); bool go = pressed && CloseBox.Contains(e.Location); pressed = false; if (go) Close(); else Invalidate(CloseBox); }
    }

    static class PhoneMenu
    {
        // "Send to phone" in a file's menu; folders send what is in them
        public static void SendToPhone(this ToolStrip m, IList<string> paths, float s)
        {
            var list = paths.ToList();
            if (list.Count > 0) m.Item(PhoneWindow.Name_, () => PhoneWindow.Send(list, s), s);
        }
    }
}
