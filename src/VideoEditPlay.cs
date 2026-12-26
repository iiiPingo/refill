using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    // The editor's pictures come from ffmpeg (turned the way the phone says, at any frame rate, whatever Windows can play);
    // the sound comes from Windows' own player. Nothing here holds the file once it is disposed.
    static class ClipFrames
    {
        static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        static Process Open(string exe, string args)
        {
            var p = new Process
            {
                StartInfo = new ProcessStartInfo(EnginePacks.SystemTool(exe), args)
                { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true },
            };
            p.ErrorDataReceived += (o, e) => { };
            p.Start();
            Converter.Track(p.Id);
            p.BeginErrorReadLine();
            try { p.StandardInput.Close(); } catch (Exception hid) { Log.Hidden(hid); }
            return p;
        }

        static void Kill(Process p)
        {
            try { if (!p.HasExited) p.Kill(); p.WaitForExit(2000); } catch (Exception hid) { Log.Hidden(hid); }
        }

        static void Shut(Process p)
        {
            Kill(p);
            try { Converter.Untrack(p.Id); } catch (Exception hid) { Log.Hidden(hid); }
            p.Dispose();
        }

        static bool Fill(Stream from, byte[] into)
        {
            for (int got = 0; got < into.Length;)
            {
                int n = from.Read(into, got, into.Length - got);
                if (n <= 0) return false;
                got += n;
            }
            return true;
        }

        public static Bitmap ToBitmap(byte[] bgra, Size z)
        {
            var b = new Bitmap(z.Width, z.Height, PixelFormat.Format32bppArgb);
            var d = b.LockBits(new Rectangle(0, 0, z.Width, z.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { for (int y = 0; y < z.Height; y++) Marshal.Copy(bgra, y * z.Width * 4, d.Scan0 + y * d.Stride, z.Width * 4); }
            finally { b.UnlockBits(d); }
            return b;
        }

        static string Head(string path, double at, double length) => "-hide_banner -nostdin -loglevel error" + (at > .001 ? " -ss " + N(at) : "") + (length > 0 ? " -t " + N(length) : "") + " -i \"" + path + "\" -map 0:V:0 -an -sn -dn";
        static string Tail => " -f rawvideo -pix_fmt bgra pipe:1";

        // one frame at a time of the file, sized. Null: none there, or cancelled
        public static Bitmap Still(string exe, string path, double at, Size z, CancellationToken ct)
        {
            for (int go = 0; go < 2; go++)
            {
                if (ct.IsCancellationRequested) return null;
                var p = Open(exe, Head(path, at, 0) + " -frames:v 1 -vf scale=" + z.Width + ":" + z.Height + Tail);
                try
                {
                    var buf = new byte[z.Width * z.Height * 4];
                    var kill = ct.Register(() => Kill(p));
                    bool ok;
                    var watch = new Timer(_ => Kill(p), null, 20000, Timeout.Infinite);   // one that hangs is given up on
                    try { ok = Fill(p.StandardOutput.BaseStream, buf); }
                    finally { watch.Dispose(); kill.Dispose(); }
                    if (ct.IsCancellationRequested) return null;
                    if (ok) return ToBitmap(buf, z);
                }
                catch (IOException hid) { Log.Hidden(hid); }
                finally { Shut(p); }
                at = Math.Max(0, at - .4);   // right at the end there can be none left: a little earlier
            }
            return null;
        }

        // the kept part, frame after frame, a few ahead of what is shown
        public sealed class Stream_ : IDisposable
        {
            readonly Process p;
            readonly BlockingCollection<byte[]> ready = new BlockingCollection<byte[]>(16);
            readonly CancellationTokenSource stop = new CancellationTokenSource();
            readonly Size size;
            int taken;

            public Stream_(string exe, string path, double at, double length, Size z, double fps)
            {
                size = z;
                p = Open(exe, Head(path, at, length) + " -vf fps=" + N(fps) + ",scale=" + z.Width + ":" + z.Height + Tail);
                var from = p.StandardOutput.BaseStream;
                var ct = stop.Token;
                Task.Factory.StartNew(() =>
                {
                    try
                    {
                        while (!ct.IsCancellationRequested)
                        {
                            var buf = new byte[z.Width * z.Height * 4];
                            if (!Fill(from, buf)) break;
                            ready.Add(buf, ct);
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception hid) { Log.Hidden(hid); }
                    finally { try { ready.CompleteAdding(); } catch (Exception hid) { Log.Hidden(hid); } }
                }, TaskCreationOptions.LongRunning);
            }

            public bool Any => ready.Count > 0 || taken > 0;
            public bool Over => ready.IsAddingCompleted && ready.Count == 0;

            // the newest frame that is due (number `index` from the start), or null when the one shown still stands
            public Bitmap Due(int index)
            {
                byte[] last = null;
                while (taken <= index && ready.TryTake(out var b)) { last = b; taken++; }
                return last == null ? null : ToBitmap(last, size);
            }

            public void Dispose()
            {
                stop.Cancel();
                Shut(p);
            }
        }
    }

    // sound only: MFPlay with no window draws nothing
    sealed class ClipSound : IDisposable
    {
        IMFPMediaPlayer mp;
        MfpCallback cb;
        bool mf;
        public bool Ready { get; private set; }
        public bool Dead { get; private set; }
        const int EV_ITEM_SET = 6, EV_ERROR = 10;

        // on the window's thread: its events come back through that thread's messages
        public ClipSound(string path)
        {
            try
            {
                mf = MfStartup(0x20070, 0) >= 0;
                cb = new MfpCallback { Event = (type, hr) => { if (type == EV_ERROR || hr < 0 && type == EV_ITEM_SET) Dead = true; else if (type == EV_ITEM_SET) Ready = true; } };
                if (MFPCreateMediaPlayer(path, 0, 0, cb, IntPtr.Zero, out mp) < 0 || mp == null) Dead = true;
            }
            catch (Exception hid) { Log.Hidden(hid); Dead = true; }
        }

        public void Play(double at, double rate)
        {
            if (mp == null || !Ready) return;
            try
            {
                var g = Guid.Empty; var pv = new PropVariant { vt = 20, hVal = (long)(at * 10_000_000) };   // VT_I8
                mp.SetPosition(ref g, ref pv);
                mp.SetRate((float)rate);
                mp.Play();
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }
        public void Pause() { if (mp != null && Ready) try { mp.Pause(); } catch (Exception hid) { Log.Hidden(hid); } }

        public void Dispose()
        {
            var m = mp; mp = null;
            if (m != null)
            {
                try { m.Stop(); } catch (Exception hid) { Log.Hidden(hid); }
                try { m.Shutdown(); } catch (Exception hid) { Log.Hidden(hid); }
                try { Marshal.FinalReleaseComObject(m); } catch (Exception hid) { Log.Hidden(hid); }
            }
            if (cb != null) { cb.Event = null; cb = null; }
            if (mf) { try { MFShutdown(); } catch (Exception hid) { Log.Hidden(hid); } mf = false; }
        }

        [DllImport("mfplay.dll")]
        static extern int MFPCreateMediaPlayer([MarshalAs(UnmanagedType.LPWStr)] string url, int startPlayback, int options, IMFPMediaPlayerCallback callback, IntPtr hwnd, out IMFPMediaPlayer player);
        [DllImport("mfplat.dll", EntryPoint = "MFStartup")]
        static extern int MfStartup(int version, int flags);
        [DllImport("mfplat.dll")]
        static extern int MFShutdown();
    }

    // the one ffmpeg run that makes the new file
    static class ClipSave
    {
        public static string Make(string exe, ClipPlan plan, ClipInfo info, string source, string dir, string name, string ext, Action<double, string> progress, CancellationToken ct)
        {
            string temp = Path.Combine(dir, ".refill-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                int kbps = plan.Format == ClipFormat.Small ? plan.SmallKbps(info) : 0;
                Run(exe, plan, info, source, temp, kbps, progress, ct);
                if (plan.Format == ClipFormat.Small && new FileInfo(temp).Length > ClipPlan.SmallBytes)
                {
                    // one more try, lower by as much as it went over
                    kbps = Math.Max(40, (int)(kbps * (ClipPlan.SmallBytes * .93 / new FileInfo(temp).Length)));
                    Run(exe, plan, info, source, temp, kbps, progress, ct);
                    if (new FileInfo(temp).Length > ClipPlan.SmallBytes) throw new ConvertError("It won't fit under 10 MB. Keep a shorter part and save again.");
                }
                ct.ThrowIfCancellationRequested();
                string made = Converter.Unique(Path.Combine(dir, name), ext);   // never over a file that is there
                File.Move(temp, made);
                return made;
            }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception hid) { Log.Hidden(hid); } }
        }

        static void Run(string exe, ClipPlan plan, ClipInfo info, string source, string temp, int kbps, Action<double, string> progress, CancellationToken ct)
        {
            double all = plan.OutSeconds;
            progress(0, "Saving…");
            var r = Proc.Run(exe, plan.Args(info, source, temp, kbps), ct, line =>
            {
                var m = System.Text.RegularExpressions.Regex.Match(line, @"time=(\d+):(\d+):(\d+(?:\.\d+)?)");
                if (m.Success) progress(Math.Min(1, ClipInfo.Secs(m) / all), "Saving…");
            }, 24 * 3600 * 1000, watchPath: temp);
            if (r.Exit == 0 && File.Exists(temp) && new FileInfo(temp).Length > 0) return;
            var lines = r.Err.Split('\n');
            string tail = string.Join(" ", lines, Math.Max(0, lines.Length - 4), Math.Min(4, lines.Length)).Trim();
            Log.Write("video editor: ffmpeg failed (" + r.Exit + "): " + tail);
            throw new ConvertError(Converter.Explain("ffmpeg", tail));
        }
    }
}
