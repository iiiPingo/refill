using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // what a picture was before it was made bigger, so "Undo upscale" can go back and keep what was drawn since
    sealed class EditUp
    {
        public EditPic Pic; public int Turn; public bool Mirror; public int W, H;
        public RectangleF Part;      // the part that went through, in that picture's pixels
        public float Times;
    }

    static class EditDocTools
    {
        // the bigger picture takes the place of `part`. Words, lines and shapes only move and grow with it, and stay sharp
        public static void Bigger(EditDoc d, EditPic pic, Rectangle part)
        {
            float f = pic.Size.Width / (float)part.Width;
            d.Up = new EditUp { Pic = d.Pic, Turn = d.Turn, Mirror = d.Mirror, W = d.W, H = d.H, Part = part, Times = f };
            foreach (var t in d.Things) Move(t, f, -part.X * f, -part.Y * f);
            d.Pic = pic; d.Turn = 0; d.Mirror = false; d.W = pic.Size.Width; d.H = pic.Size.Height;
            d.Crop = new RectangleF(0, 0, d.W, d.H);
        }

        // back to the picture as it was, with everything done since: turned, mirrored, cropped, drawn on
        public static void Smaller(EditDoc d)
        {
            var u = d.Up; if (u == null) return;
            var was = new EditDoc { W = u.W, H = u.H, Turn = u.Turn, Mirror = u.Mirror, Crop = u.Part };
            var now = new EditDoc { W = 1, H = 1 };
            if (d.Mirror) { was.Flip(); now.Flip(); }
            for (int i = 0; i < 4 && now.Turn != d.Turn; i++) { was.Rotate(); now.Rotate(); }
            float f = 1 / u.Times, x = was.Crop.X, y = was.Crop.Y;
            foreach (var t in d.Things) Move(t, f, x, y);
            d.Crop = new RectangleF(d.Crop.X * f + x, d.Crop.Y * f + y, d.Crop.Width * f, d.Crop.Height * f);
            d.Crop.Intersect(new RectangleF(0, 0, was.W, was.H));
            d.Pic = u.Pic; d.Turn = was.Turn; d.Mirror = was.Mirror; d.W = was.W; d.H = was.H; d.Up = null;
        }

        static void Move(EditThing t, float f, float x, float y) { t.X = t.X * f + x; t.Y = t.Y * f + y; t.W *= f; t.H *= f; t.Thick *= f; }
    }

    // an upscale on its way. It belongs to the edit, so a new window size or theme doesn't lose it
    sealed class EditUpWork
    {
        public readonly CancellationTokenSource Stop = new CancellationTokenSource();
        public string Say = "Getting ready…", Failed; public double Part;
        public UpSize Size; public UpStyle Style;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
    }

    sealed partial class LookEdit
    {
        RectangleF upb;       // the bar at the top while a picture is being upscaled, or when that failed
        bool Upping => st.Work != null && st.Work.Failed == null;
        // the picture's shape stays as it is until the bigger one is there
        bool Locked(string n) => Upping && (n == "crop" || n == "rotate" || n == "flip" || n == "undo" || n == "redo" || n == "upscale");

        void ArrangeUp()
        {
            upb = RectangleF.Empty;
            var w = st.Work; if (w == null || st.Doc == null) return;
            bool bad = w.Failed != null;
            float stopW = Wide(bad ? "Close" : "Cancel", fWord) + S(26), againW = bad ? Wide("Try again", fBold) + S(30) + S(4) : 0;
            float words = bad ? Wide(w.Failed, fSmall) + S(8) : S(270), room = Width - S(16), need = S(18) + words + S(12) + againW + stopW + S(6);
            float h = need > room ? S(60) : S(46);
            upb = new RectangleF((float)Math.Round((Width - Math.Min(room, need)) / 2), S(8), Math.Min(room, need), h);
            hits["upstop"] = new RectangleF(upb.Right - S(6) - stopW, upb.Y + (h - S(34)) / 2, stopW, S(34));
            if (bad) hits["upagain"] = new RectangleF(upb.Right - S(6) - stopW - againW, upb.Y + (h - S(34)) / 2, againW - S(4), S(34));
        }

        void PaintUp(Graphics g)
        {
            var w = st.Work; if (w == null || upb.IsEmpty) return;
            float x = upb.X + S(18), end = (hits.TryGetValue("upagain", out var a) ? a.X : hits["upstop"].X) - S(12);
            if (w.Failed != null)
            {
                Ux.Text(g, w.Failed, fSmall, Rectangle.Round(new RectangleF(x, upb.Y + (upb.Height > S(50) ? S(10) : 0), end - x, upb.Height > S(50) ? S(42) : upb.Height)), Theme.Text,
                    upb.Height > S(50) ? TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding : Ux.L);
                return;
            }
            Ux.Text(g, w.Say, fSmall, Rectangle.Round(new RectangleF(x, upb.Y + S(8), end - x, S(18))), Theme.Text, Ux.L | TextFormatFlags.EndEllipsis);
            var bar = new RectangleF(x, upb.Bottom - S(14), end - x, S(4));
            Kit.Fill(g, bar, bar.Height / 2, Kit.Alpha(Color.White, .16));
            if (w.Part > 0) Kit.Fill(g, new RectangleF(bar.X, bar.Y, Math.Max(bar.Height, (float)(bar.Width * Math.Min(1, w.Part))), bar.Height), bar.Height / 2, Theme.Accent);
        }

        void UpscaleButton()
        {
            if (st.Doc.Up != null) { st.Mark(); EditDocTools.Smaller(st.Doc); Tell("Back to the picture's own size"); return; }
            var m = Menus.Make(s);
            UpscaleMenu.Fill(m, s, new[] { st.Doc.Out }, StartUpscale);
            var r = hits["upscale"];
            m.PopAt(PointToScreen(new Point((int)r.X, (int)bar.Y - S(12) - S(200))));
        }

        public void StartUpscale(UpSize z, UpStyle y)
        {
            if (st.Doc == null || Upping) return;
            EndTyping(); if (cropOn) EndCrop(true);
            var state = st; var from = st.Doc.Copy(); var work = st.Work = new EditUpWork { Size = z, Style = y };
            var ui = UiTasks.Here; var ct = work.Stop.Token;
            var part = Rectangle.Intersect(Rectangle.Round(from.Crop), new Rectangle(0, 0, from.W, from.H));
            Action<string, double> say = (text, f) => Task.Factory.StartNew(() =>
            {
                if (state.Work != work) return;
                if (text != null) work.Say = text; else { work.Say = UpscaleWindow.Left(f, work.Clock, "Upscaling · "); }
                work.Part = f; state.View?.Redo(false);
            }, CancellationToken.None, TaskCreationOptions.None, ui);
            st.Tool = null; Redo(true);
            Task.Run(() =>
            {
                UpscaleEngine.Get((text, f) => say(text, f), ct);
                work.Clock.Restart(); say("Getting ready…", 0);
                using (var whole = from.Pic.Open())
                {
                    if (from.Base != RotateFlipType.RotateNoneFlipNone) whole.RotateFlip(from.Base);
                    using (var kept = whole.Clone(part, PixelFormat.Format32bppArgb))
                    using (var big = Upscale.Run(kept, z, y, f => say(null, f), ct)) return EditPic.From(EditPic.Plain(big));
                }
            }).ContinueWith(t =>
            {
                if (state.Work != work || state.Gone || ct.IsCancellationRequested) { if (t.Status == TaskStatus.RanToCompletion) t.Result.Dispose(); else if (t.Exception != null) Log.Hidden(t.Exception); return; }
                if (t.IsFaulted) { Log.Hidden(t.Exception.GetBaseException()); work.Failed = Upscale.Explain(t.Exception); state.View?.Redo(false); return; }
                state.Work = null; state.Keep(t.Result);
                if (state.View != null) state.View.EndTyping();
                state.Mark();
                EditDocTools.Bigger(state.Doc, t.Result, part);
                TellOn(state, "Now " + state.Doc.W + " × " + state.Doc.H);
                state.View?.Redo(true);
            }, ui);
        }

        void StopUpscale() { st.Work?.Stop.Cancel(); st.Work = null; Redo(true); }
    }
}
