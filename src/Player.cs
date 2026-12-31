using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // The Gallery's quick video player: a dark overlay over the window, played by Media Foundation's MFPlay
    // (mfplay.dll, part of Windows; plays what the Films & TV / Media Player codecs play).
    // Closing it shuts the player down and releases the file at once, so the clip can be moved or recycled right after.
    partial class VideoPlayer : MbControl, ICovers
    {
        bool ICovers.Covers => !Bare;
        public event Action Closed;
        public event Action<string> OpenOutside;   // "open in your video app"
        public event Action<string> EditAsked;     // the pencil: only where there is an editor to go to
        public readonly string Path;

        static float volume = 1f;   // kept between clips while Refill is open
        static bool muted;

        IMFPMediaPlayer mp;
        MfpCallback cb;
        bool mfStarted, ready, hasVideo, ended, closed;
        long duration, position;   // 100 ns units
        int state;                 // MFP_MEDIAPLAYER_STATE
        string error;
        enum Drag { None, Seek, Volume }
        Drag drag;
        string hot;                // the button under the mouse
        long seekPreview = -1;
        readonly VideoSurface surface;
        readonly Timer tick = new Timer { Interval = 200 };
        Font fName, fTime, fIcon, fIconBig, fMsg;

        const int VT_I8 = 20, VT_UI8 = 21;
        const int EV_PLAY = 0, EV_PAUSE = 1, EV_STOP = 2, EV_ITEM_CREATED = 5, EV_ITEM_SET = 6, EV_ERROR = 10, EV_ENDED = 11;

        public VideoPlayer(string path, float scale) : base(scale)
        {
            Path = path;
            BackColor = Theme.Bg;
            SetStyle(ControlStyles.Selectable, true);
            MakeFonts();
            surface = new VideoSurface { BackColor = Color.Black, Cursor = Cursors.Hand };
            surface.PaintVideo = () => { if (mp != null && hasVideo) try { mp.UpdateVideo(); } catch (Exception hid) { Log.Hidden(hid); } };
            surface.HasVideo = () => mp != null && hasVideo && error == null;
            surface.MouseClick += (o, e) => { if (e.Button == MouseButtons.Left) Toggle(); };
            // the double-click's first click already toggled play / pause: toggle back, so maximizing doesn't pause
            surface.MouseDoubleClick += (o, e) => { if (e.Button == MouseButtons.Left) Toggle(); var f = FindForm(); if (f != null) f.WindowState = f.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; };
            Controls.Add(surface);
            tick.Tick += (o, e) => { try { Poll(); } catch (Exception ex) { Log.Crash(ex); } };
        }

        void MakeFonts() { fName = Theme.UiSemi(10.5f); fTime = Theme.Body(9f); fIcon = Theme.SymbolFont(11f); fIconBig = Theme.SymbolFont(13f); fMsg = Theme.Body(10.5f); }

        // the window's zoom changed while playing: new sizes, same playback
        public void Rescale(float scale)
        {
            var old = new[] { fName, fTime, fIcon, fIconBig, fMsg };
            s = scale;
            MakeFonts();
            foreach (var f in old) f.Dispose();
            if (surface != null) surface.Bounds = VideoRect;
            PlaceBar();
            Invalidate(true);
        }

        public bool Ready => ready;
        public string Error => error;
        public long Duration => duration;

        public bool Bare;          // inside quick look, whose title bar has the name: the picture fills it, the bar floats (PlayerBar.cs)
        int TopH => Bare ? 0 : S(52);
        int BottomH => Bare ? 0 : S(78);
        bool AudioOnlyNow => ready && !hasVideo;
        Rectangle VideoRect => new Rectangle(0, TopH, Width, Math.Max(1, Height - TopH - BottomH));
        Rectangle CloseBtn => Bare ? Rectangle.Empty : new Rectangle(Width - S(48), S(8), S(36), S(36));
        Rectangle OpenBtn => Bare ? Rectangle.Empty : new Rectangle(Width - S(90), S(8), S(36), S(36));
        Rectangle EditBtn => Bare || EditAsked == null ? Rectangle.Empty : new Rectangle(Width - S(132), S(8), S(36), S(36));
        Rectangle SeekRect => new Rectangle(S(20), Height - BottomH + S(8), Width - S(40), S(20));
        Rectangle PlayBtn => new Rectangle(S(18), Height - S(46), S(38), S(38));
        Rectangle MuteBtn => new Rectangle(Width - S(160), Height - S(44), S(34), S(34));
        Rectangle VolRect => new Rectangle(Width - S(120), Height - S(42), S(100), S(30));
        Rectangle OutsidePill { get { var v = VideoRect; return new Rectangle(v.X + (v.Width - S(220)) / 2, v.Y + v.Height / 2 + S(20), S(220), S(36)); } }

        // ------------------------------------------------------------ start / stop
        public void Start()
        {
            surface.Bounds = VideoRect;
            MakeBar();
            try
            {
                if (MfStartup(0x20070, 0) >= 0) mfStarted = true;   // MF_VERSION, MFSTARTUP_FULL
                cb = new MfpCallback { Event = OnEvent };
                int hr = MFPCreateMediaPlayer(Path, 0, 0, cb, surface.Handle, out mp);   // paused until the clip is ready, so the volume is set first
                if (hr < 0 || mp == null) Fail(hr);
                else
                {
                    try { mp.SetBorderColor(0); } catch (Exception hid) { Log.Hidden(hid); }   // black bars around the picture
                    tick.Start();
                }
            }
            catch (Exception ex) { Log.Crash(ex); Fail(ex.HResult); }
            Focus();
        }

        // shut down and let go of the file (safe to call twice)
        public void Stop()
        {
            if (closed) return;
            closed = true;
            tick.Stop();
            var m = mp; mp = null;
            if (m != null)
            {
                try { m.Stop(); } catch (Exception hid) { Log.Hidden(hid); }
                try { m.Shutdown(); } catch (Exception hid) { Log.Hidden(hid); }
                try { Marshal.FinalReleaseComObject(m); } catch (Exception hid) { Log.Hidden(hid); }
            }
            if (cb != null) { cb.Event = null; cb = null; }
            if (mfStarted) { try { MFShutdown(); } catch (Exception hid) { Log.Hidden(hid); } mfStarted = false; }
        }

        public void Close()
        {
            if (closed) return;
            Stop();
            Closed?.Invoke();
        }

        void Fail(int hr)
        {
            error = "Windows can't play this file here" + (hr != 0 ? " (0x" + hr.ToString("X8") + ")" : "") + ".";
            Log.Write("player: " + System.IO.Path.GetFileName(Path) + ": " + error);
            hasVideo = false;
            surface.Visible = false;
            bar?.Sync();
            Invalidate();
        }

        // MFPlay events come on this (the window's) thread, through its own messages
        void OnEvent(int type, int hr)
        {
            if (mp == null) return;
            try
            {
                if (type == EV_ERROR || (hr < 0 && (type == EV_ITEM_CREATED || type == EV_ITEM_SET || type == EV_PLAY))) { Fail(hr); return; }
                if (type == EV_ITEM_SET)
                {
                    ready = true;
                    try { mp.SetVolume(volume); mp.SetMute(muted ? 1 : 0); } catch (Exception hid) { Log.Hidden(hid); }
                    var sz = new NativeSize(); var ar = new NativeSize();
                    hasVideo = mp.GetNativeVideoSize(ref sz, ref ar) >= 0 && sz.cx > 0;
                    surface.AudioOnly = !hasVideo;   // a song: a big note instead of a black box
                    ReadDuration();
                    mp.Play();
                    surface.Invalidate();
                }
                else if (type == EV_ENDED) { ended = true; position = duration; }
                else if (type == EV_PLAY) ended = false;
                Poll();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void ReadDuration()
        {
            var g = Guid.Empty; var pv = new PropVariant();
            if (mp.GetDuration(ref g, ref pv) >= 0 && (pv.vt == VT_I8 || pv.vt == VT_UI8)) duration = pv.hVal;   // MFPlay gives the length as VT_UI8
        }

        void Poll()
        {
            if (mp == null || !ready) { InvalidateBars(); return; }
            mp.GetState(out state);
            if (duration <= 0) ReadDuration();
            if (!ended)
            {
                var g = Guid.Empty; var pv = new PropVariant();
                if (mp.GetPosition(ref g, ref pv) >= 0 && (pv.vt == VT_I8 || pv.vt == VT_UI8)) position = pv.hVal;
            }
            InvalidateBars();
        }

        // plain rectangles: no Region object made (and left for the GC) five times a second
        void InvalidateBars()
        {
            if (Bare) bar?.Sync();
            else Invalidate(new Rectangle(0, Height - BottomH, Width, BottomH));
            if (error != null) Invalidate(VideoRect);
        }

        // ------------------------------------------------------------ controls
        bool Playing => state == 2 && !ended;

        public void Toggle()
        {
            if (mp == null || !ready) return;
            try
            {
                if (Playing) mp.Pause();
                else
                {
                    if (ended) { SeekTo(0); ended = false; }
                    mp.Play();
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
            Poll();
        }

        void SeekTo(long t)
        {
            if (mp == null || !ready) return;
            t = Math.Max(0, duration > 0 ? Math.Min(t, duration - 1) : t);
            var g = Guid.Empty; var pv = new PropVariant { vt = VT_I8, hVal = t };
            try { if (mp.SetPosition(ref g, ref pv) >= 0) { position = t; ended = false; } } catch (Exception hid) { Log.Hidden(hid); }
            InvalidateBars();
        }

        void SetVolume(float v)
        {
            volume = Math.Max(0f, Math.Min(1f, v));
            if (volume > 0) muted = false;
            ApplyVolume();
        }

        void ApplyVolume()
        {
            if (mp != null && ready) try { mp.SetVolume(volume); mp.SetMute(muted ? 1 : 0); } catch (Exception hid) { Log.Hidden(hid); }
            InvalidateBars();
        }

        // keys while the player is open (the window sends them here first)
        public bool HandleKey(Keys k)
        {
            // Tab / Enter would reach (and click) the buttons hidden behind the player
            var code = k & Keys.KeyCode;
            if (code == Keys.Tab || code == Keys.Enter) return true;
            switch (k)
            {
                case Keys.Space: case Keys.K: Toggle(); return true;
                case Keys.Escape: Close(); return true;
                case Keys.Left: SeekTo(position - 50_000_000); return true;    // 5 s
                case Keys.Right: SeekTo(position + 50_000_000); return true;
                case Keys.Up: SetVolume(volume + 0.1f); return true;
                case Keys.Down: SetVolume(volume - 0.1f); return true;
                case Keys.M: muted = !muted; ApplyVolume(); return true;
                case Keys.Home: SeekTo(0); return true;
            }
            return false;
        }

        // ------------------------------------------------------------ mouse
        string HitBtn(Point p)
        {
            if (CloseBtn.Contains(p)) return "close";
            if (OpenBtn.Contains(p)) return "open";
            if (EditBtn.Contains(p)) return "edit";
            if (error != null) return OutsidePill.Contains(p) ? "outside" : null;
            if (Bare) return null;   // the floating bar takes its own clicks
            if (PlayBtn.Contains(p)) return "play";
            if (MuteBtn.Contains(p)) return "mute";
            if (Rectangle.Inflate(SeekRect, 0, S(4)).Contains(p)) return "seek";
            if (VolRect.Contains(p)) return "vol";
            return null;
        }

        long SeekAt(int x) => SeekAt(x, SeekRect);
        long SeekAt(int x, Rectangle r) { double f = Math.Max(0, Math.Min(1, (x - r.X) / (double)Math.Max(1, r.Width))); return (long)(f * duration); }
        float VolAt(int x) { var r = VolRect; return (float)Math.Max(0, Math.Min(1, (x - r.X - S(6)) / (double)Math.Max(1, r.Width - S(12)))); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button != MouseButtons.Left) return;
            string h = HitBtn(e.Location);
            if (h == "seek" && duration > 0) { drag = Drag.Seek; seekPreview = SeekAt(e.X); InvalidateBars(); }
            else if (h == "vol") { drag = Drag.Volume; SetVolume(VolAt(e.X)); }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (drag == Drag.Seek) { seekPreview = SeekAt(e.X); InvalidateBars(); return; }
            if (drag == Drag.Volume) { SetVolume(VolAt(e.X)); return; }
            string h = HitBtn(e.Location);
            if (h != hot) { hot = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (drag == Drag.Seek) { drag = Drag.None; if (seekPreview >= 0) SeekTo(seekPreview); seekPreview = -1; return; }
            if (drag == Drag.Volume) { drag = Drag.None; return; }
            if (e.Button != MouseButtons.Left) return;
            switch (HitBtn(e.Location))
            {
                case "close": Close(); break;
                case "open": case "outside": { string p = Path; Close(); OpenOutside?.Invoke(p); break; }
                case "play": Toggle(); break;
                case "edit": EditAsked?.Invoke(Path); break;
                case "mute": muted = !muted; ApplyVolume(); break;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            SetVolume(volume + (e.Delta > 0 ? 0.05f : -0.05f));
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hot != null) { hot = null; Invalidate(); } }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (surface != null) surface.Bounds = VideoRect;
            PlaceBar();
            Invalidate();
        }

        // ------------------------------------------------------------ drawing
        static string Time(long t)
        {
            var ts = TimeSpan.FromTicks(Math.Max(0, t));
            return ts.TotalHours >= 1 ? ((int)ts.TotalHours) + ":" + ts.Minutes.ToString("00") + ":" + ts.Seconds.ToString("00") : ts.Minutes + ":" + ts.Seconds.ToString("00");
        }

        void IconBtn(Graphics g, Rectangle r, string glyph, string id, Font f = null)
        {
            if (hot == id) Theme.Fill(g, r, Theme.CardHover, r.Height / 2f);
            Kit.Hover(g, r, r.Height / 2f, hot == id, id);
            Icons.Glyph(g, glyph, f ?? fIcon, r, hot == id ? Theme.Text : Theme.Sub);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.Back(g, this);

            // top: name, open in app, close
            if (!Bare)
            {
                Ux.Text(g, System.IO.Path.GetFileName(Path), fName, new Rectangle(S(20), 0, Width - S(EditAsked == null ? 130 : 172), TopH), Theme.Text, Ux.L);
                IconBtn(g, OpenBtn, "", "open");    // OpenInNewWindow
                if (EditAsked != null) IconBtn(g, EditBtn, VideoGlyphs.Edit, "edit");
                IconBtn(g, CloseBtn, "", "close");  // ChromeClose
            }

            if (error != null)
            {
                var v = VideoRect;
                Kit.Box(g, Color.Black, v);
                Ux.Text(g, error, fMsg, new Rectangle(v.X, v.Y + v.Height / 2 - S(30), v.Width, S(30)), Theme.Sub, Ux.C);
                var pill = OutsidePill;
                Theme.AccentFill(g, pill, pill.Height / 2f, hot == "outside" ? 1 : 0);
                Kit.Hover(g, pill, pill.Height / 2f, hot == "outside", "outside");
                Ux.Text(g, "Open in your usual app", fTime, pill, Theme.Ink, Ux.C);
                return;
            }
            if (Bare) return;

            // seek bar: thin track, accent fill, a knob on hover / drag
            var sr = SeekRect;
            float cy = sr.Y + sr.Height / 2f, th = S(4);
            long shown = seekPreview >= 0 ? seekPreview : position;
            float frac = duration > 0 ? Math.Max(0, Math.Min(1, shown / (float)duration)) : 0;
            Theme.Fill(g, new RectangleF(sr.X, cy - th / 2, sr.Width, th), Theme.Border, th / 2);
            if (frac > 0) Theme.AccentFill(g, new RectangleF(sr.X, cy - th / 2, Math.Max(th, sr.Width * frac), th), th / 2);
            if (hot == "seek" || drag == Drag.Seek)
            {
                float d = S(14);
                Kit.Dot(g, Theme.Accent, sr.X + sr.Width * frac - d / 2, cy - d / 2, d, d);
            }

            // play / pause: accent circle
            var pb = PlayBtn;
            if (!Theme.IsLight) Theme.Halo(g, pb, pb.Height / 2f, Theme.Accent, S(4), hot == "play" ? 150 : 90);
            Theme.AccentFill(g, pb, pb.Height / 2f, hot == "play" ? 1 : 0);
            Kit.Hover(g, pb, pb.Height / 2f, hot == "play", "play");
            var glyphR = Playing ? pb : new Rectangle(pb.X + S(2), pb.Y, pb.Width, pb.Height);   // the play triangle looks centred a little to the right
            Icons.Glyph(g, Playing ? "" : "", fIconBig, glyphR, Theme.Ink);

            string t = Time(shown) + "  /  " + (duration > 0 ? Time(duration) : "-:--");
            Ux.Text(g, ready ? t : "Loading…", fTime, new Rectangle(pb.Right + S(14), pb.Y, S(220), pb.Height), Theme.Sub, Ux.L);

            // volume
            bool silent = muted || volume <= 0.001f;
            IconBtn(g, MuteBtn, silent ? "" : volume < 0.5f ? "" : "", "mute");
            var vr = VolRect;
            float vy = vr.Y + vr.Height / 2f, vx = vr.X + S(6), vw = vr.Width - S(12);
            float vf = silent ? 0 : volume;
            Theme.Fill(g, new RectangleF(vx, vy - th / 2, vw, th), Theme.Border, th / 2);
            if (vf > 0) Theme.AccentFill(g, new RectangleF(vx, vy - th / 2, Math.Max(th, vw * vf), th), th / 2);
            float kd = S(12);
            Kit.Dot(g, hot == "vol" || drag == Drag.Volume ? Theme.AccentHover : Theme.Text, vx + vw * vf - kd / 2, vy - kd / 2, kd, kd);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Stop(); tick.Dispose(); fName.Dispose(); fTime.Dispose(); fIcon.Dispose(); fIconBig.Dispose(); fMsg.Dispose(); }
            base.Dispose(disposing);
        }

        [DllImport("mfplay.dll")]
        static extern int MFPCreateMediaPlayer([MarshalAs(UnmanagedType.LPWStr)] string url, int startPlayback, int options, IMFPMediaPlayerCallback callback, IntPtr hwnd, out IMFPMediaPlayer player);
        [DllImport("mfplat.dll", EntryPoint = "MFStartup")]
        static extern int MfStartup(int version, int flags);
        [DllImport("mfplat.dll")]
        static extern int MFShutdown();
    }

    // the black area MFPlay draws the picture into; it only needs to be told to redraw
    class VideoSurface : Control
    {
        public Action PaintVideo;
        public Func<bool> HasVideo;
        public bool AudioOnly;
        public VideoSurface() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (HasVideo == null || !HasVideo())
            {
                e.Graphics.Clear(AudioOnly ? Theme.Bg : Color.Black);
                if (AudioOnly)
                {
                    int d = Math.Min(Width, Height) * 2 / 5;
                    var r = new Rectangle((Width - d) / 2, (Height - d) / 2, d, d);
                    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (var b = new SolidBrush(Theme.Card)) e.Graphics.FillEllipse(b, r);
                    using (var f = new Font(Theme.IconFont, Math.Max(12f, d / 4f), GraphicsUnit.Pixel)) Ux.Text(e.Graphics, "", f, r, Theme.Accent, Ux.C);   // Audio
                }
            }
            PaintVideo?.Invoke();
        }
    }

    // ---------------------------------------------------------------- MFPlay COM (mfplay.h; vtable order matters)
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public long hVal;
    }

    [ComImport, Guid("A714590A-58AF-430a-85BF-44F5EC838D85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFPMediaPlayer
    {
        [PreserveSig] int Play();
        [PreserveSig] int Pause();
        [PreserveSig] int Stop();
        [PreserveSig] int FrameStep();
        [PreserveSig] int SetPosition(ref Guid positionType, ref PropVariant position);
        [PreserveSig] int GetPosition(ref Guid positionType, ref PropVariant position);
        [PreserveSig] int GetDuration(ref Guid positionType, ref PropVariant duration);
        [PreserveSig] int SetRate(float rate);
        [PreserveSig] int GetRate(out float rate);
        [PreserveSig] int GetSupportedRates(int forward, out float slowest, out float fastest);
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int CreateMediaItemFromURL();
        [PreserveSig] int CreateMediaItemFromObject();
        [PreserveSig] int SetMediaItem();
        [PreserveSig] int ClearMediaItem();
        [PreserveSig] int GetMediaItem();
        [PreserveSig] int GetVolume(out float volume);
        [PreserveSig] int SetVolume(float volume);
        [PreserveSig] int GetBalance(out float balance);
        [PreserveSig] int SetBalance(float balance);
        [PreserveSig] int GetMute(out int mute);
        [PreserveSig] int SetMute(int mute);
        [PreserveSig] int GetNativeVideoSize(ref NativeSize video, ref NativeSize arVideo);
        [PreserveSig] int GetIdealVideoSize(ref NativeSize min, ref NativeSize max);
        [PreserveSig] int SetVideoSourceRect();
        [PreserveSig] int GetVideoSourceRect();
        [PreserveSig] int SetAspectRatioMode(int mode);
        [PreserveSig] int GetAspectRatioMode(out int mode);
        [PreserveSig] int GetVideoWindow(out IntPtr hwnd);
        [PreserveSig] int UpdateVideo();
        [PreserveSig] int SetBorderColor(int color);
        [PreserveSig] int GetBorderColor(out int color);
        [PreserveSig] int InsertEffect();
        [PreserveSig] int RemoveEffect();
        [PreserveSig] int RemoveAllEffects();
        [PreserveSig] int Shutdown();
    }

    [ComVisible(true), Guid("766C8FFB-5FDB-4fea-A28D-B912996F51BD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFPMediaPlayerCallback
    {
        [PreserveSig] void OnMediaPlayerEvent(IntPtr header);   // MFP_EVENT_HEADER*: eEventType, hrEvent, ...
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public class MfpCallback : IMFPMediaPlayerCallback
    {
        internal Action<int, int> Event;
        public void OnMediaPlayerEvent(IntPtr header)
        {
            try { if (header != IntPtr.Zero) Event?.Invoke(Marshal.ReadInt32(header), Marshal.ReadInt32(header, 4)); }
            catch (Exception ex) { Log.Crash(ex); }
        }
    }
}
