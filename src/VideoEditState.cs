using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // An edit in progress. It outlives the screen: a new size or theme builds the screen again and the edit goes on.
    sealed class VideoEditState : IDisposable
    {
        public readonly string Path;
        public string Exe;
        public ClipInfo Info;
        public ClipPlan Plan, First;              // First: as it was opened (or last saved)
        public double Head;                       // the playhead
        public int Ratio;                         // of the crop: 0 free, 1 1:1, 2 16:9, 3 9:16
        public bool Cropping, Busy, Getting, Gone, Missing;
        public double Progress;
        public string Said, Problem;              // Problem: why it can't be edited at all
        public ConvertJob Job;
        public long Bytes;                        // the file's size, for the guess at what Save makes
        public readonly System.Collections.Generic.Stack<Tuple<ClipPlan, int>> Steps = new System.Collections.Generic.Stack<Tuple<ClipPlan, int>>();   // what Undo goes back through
        public VideoEditView View;
        public readonly Bitmap[] Thumbs = new Bitmap[12];
        public Bitmap Still; double stillAt = -1; bool fetching;
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        const int Longest = 960;                  // the preview's long side

        public VideoEditState(string path) { Path = path; }
        public bool Dirty => Plan != null && !Plan.Same(First);
        public Size PreviewSize
        {
            get
            {
                double f = Math.Min(1.0, Longest / (double)Math.Max(Info.W, Info.H));
                return new Size(Math.Max(2, (int)Math.Round(Info.W * f / 2) * 2), Math.Max(2, (int)Math.Round(Info.H * f / 2) * 2));
            }
        }
        // the last frame that can be asked for
        public double LastAt => Math.Max(0, Info.Seconds - 1 / Info.Fps);

        void Changed() => View?.Changed();

        // reads what the file is, then a dozen small frames; all off the window's thread
        public void Load()
        {
            if (Info != null) return;
            Problem = null; Missing = false;
            Exe = EnginePacks.Find(Eng.Ffmpeg);
            if (Exe == null) { Missing = true; Changed(); return; }
            var ui = UiTasks.Here; var ct = stop.Token; string exe = Exe;
            Task.Run(() =>
            {
                var r = Proc.Run(exe, "-hide_banner -nostdin -i \"" + Path + "\"", ct, null, 60000);
                var info = ClipInfo.Parse(r.Err);
                if (info == null) return null;
                if (info.Gif || info.Seconds <= 0)
                {
                    // a GIF's length is only known once it has been gone through
                    var all = Proc.Run(exe, "-hide_banner -nostdin -i \"" + Path + "\" -map 0:V:0 -f null -", ct, null, 180000);
                    var times = System.Text.RegularExpressions.Regex.Matches(all.Err, @"time=(\d+):(\d+):(\d+(?:\.\d+)?)");
                    if (times.Count > 0) info.Seconds = Math.Max(info.Seconds, ClipInfo.Secs(times[times.Count - 1]));
                }
                if (info.Gif)
                    using (var f = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        var head = new byte[Math.Min(f.Length, 1 << 16)];
                        int n = f.Read(head, 0, head.Length);
                        if (n > 0) info.Loop = ClipInfo.LoopOf(head);
                    }
                if (info.Seconds <= 0) info.Seconds = 1 / info.Fps;
                return info;
            }, ct).ContinueWith(t =>
            {
                if (Gone) return;
                if (t.IsFaulted || t.IsCanceled || t.Result == null)
                {
                    if (t.IsFaulted) Log.Hidden(t.Exception.GetBaseException());
                    Problem = "Refill couldn't read this video. It looks damaged or not fully downloaded."; Changed(); return;
                }
                Begin(t.Result);
                Want(ui);
                Thumbnails(ui);
            }, ui);
        }

        // also for tests: what the file is, known
        public void Begin(ClipInfo info)
        {
            Info = info;
            try { var f = new FileInfo(Path); if (f.Exists) Bytes = f.Length; } catch (Exception hid) { Log.Hidden(hid); }
            Steps.Clear();
            var p = new ClipPlan { End = info.Seconds, Format = info.Gif ? ClipFormat.Gif : ClipFormat.Mp4 };
            if (info.Gif)
            {
                p.GifWidth = 0;
                foreach (var f in ClipPlan.GifRates) if (Math.Abs(f - info.Fps) < Math.Abs(p.GifFps - info.Fps)) p.GifFps = f;
            }
            Plan = p; First = p.Copy();
            Changed();
        }

        void Thumbnails(TaskScheduler ui)
        {
            var ct = stop.Token; string exe = Exe; var info = Info;
            var z = new Size(Math.Max(2, (int)Math.Round(96.0 * info.W / info.H / 2) * 2), 96);
            if (z.Width > 320) z = new Size(320, Math.Max(2, (int)Math.Round(320.0 * info.H / info.W / 2) * 2));
            Task.Run(() =>
            {
                for (int i = 0; i < Thumbs.Length && !ct.IsCancellationRequested; i++)
                {
                    int at = i;
                    Bitmap b = null;
                    try { b = ClipFrames.Still(exe, Path, Math.Min(LastAt, info.Seconds * (at + .5) / Thumbs.Length), z, ct); }
                    catch (Exception hid) { Log.Hidden(hid); }
                    if (b == null) continue;
                    new Task(() => { if (Gone) b.Dispose(); else { Thumbs[at] = b; Changed(); } }).Start(ui);
                }
            }, ct);
        }

        // the frame at the playhead. One at a time: while one is read the playhead may move on, and only where it is then is read next
        public void Want(TaskScheduler ui = null)
        {
            if (Info == null || Gone || fetching) return;
            // at the end of the kept part the last frame that is kept shows, not the first that is cut
            double at = Math.Abs(Head - Plan.End) < .001 ? Head - 1 / Info.Fps : Head;
            at = Math.Max(0, Math.Min(LastAt, at));
            if (Still != null && Math.Abs(at - stillAt) < .001) return;
            fetching = true;
            ui = ui ?? UiTasks.Here;
            var ct = stop.Token; var z = PreviewSize; string exe = Exe;
            Task.Run(() =>
            {
                try { return ClipFrames.Still(exe, Path, at, z, ct); }
                catch (Exception hid) { Log.Hidden(hid); return null; }
            }).ContinueWith(t =>
            {
                fetching = false;
                if (Gone) { t.Result?.Dispose(); return; }
                stillAt = at;
                if (t.Result == null) return;
                var old = Still; Still = t.Result; old?.Dispose();
                Changed();
                Want(ui);
            }, ui);
        }
        // playback left another frame up: the next ask reads again
        public void Shown(Bitmap frame) { var old = Still; Still = frame; stillAt = -1; old?.Dispose(); }

        public void Dispose()
        {
            if (Gone) return;
            Gone = true;
            stop.Cancel();   // ends every ffmpeg that was reading it
            Still?.Dispose(); Still = null;
            for (int i = 0; i < Thumbs.Length; i++) { Thumbs[i]?.Dispose(); Thumbs[i] = null; }
        }
    }
}
