using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Refill
{
    // The mixed skin's hitsounds with as little delay as Windows gives: decoded ahead, mixed here, sent straight to
    // waveOut. A few voices, so a quick run of clicks overlaps as it does in the game.
    sealed class MixSound : IDisposable
    {
        const int Rate = 44100, Voices = 4;
        static readonly Dictionary<string, short[]> decoded = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase);

        static string Key(MixFile f) => f.Source != null ? f.Source + "|" + File.GetLastWriteTimeUtc(f.Source).Ticks : null;

        // stereo 16-bit samples at 44.1 kHz; null when it can't be read (ogg and mp3 need the Media engine)
        public static short[] Decode(MixFile f, string ffmpegExe)
        {
            string key = Key(f);
            if (key != null) lock (decoded) if (decoded.TryGetValue(key, out var had)) return had;
            short[] s = null;
            try
            {
                if (f.Length <= 8 * 1024 * 1024)
                {
                    var data = f.Read();
                    s = Wav(data);
                    if (s == null && data.Length > 44 && f.Source != null && !string.IsNullOrEmpty(ffmpegExe) && File.Exists(ffmpegExe))
                    {
                        string work = MixStore.NewWork(), wav = Path.Combine(work, "s.wav");
                        try
                        {
                            if (MixStore.Run(ffmpegExe, "-hide_banner -loglevel error -y -t 6 -i \"" + f.Source + "\" -c:a pcm_s16le -ar 44100 -ac 2 \"" + wav + "\"", work, CancellationToken.None, out _, 15000) == 0)
                                s = Wav(File.ReadAllBytes(wav));
                        }
                        finally { MixStore.Delete(work); }
                    }
                }
            }
            catch (Exception ex) { Log.Hidden(ex); }
            if (key != null && s != null) lock (decoded) { if (decoded.Count > 300) decoded.Clear(); decoded[key] = s; }
            return s;
        }

        // plain wav files: 8, 16, 24 or 32 bit, or float
        public static short[] Wav(byte[] d)
        {
            if (d.Length < 44 || Encoding.ASCII.GetString(d, 0, 4) != "RIFF" || Encoding.ASCII.GetString(d, 8, 4) != "WAVE") return null;
            int format = 0, channels = 0, rate = 0, bits = 0, at = 12;
            while (at + 8 <= d.Length)
            {
                string id = Encoding.ASCII.GetString(d, at, 4);
                int size = BitConverter.ToInt32(d, at + 4);
                if (size < 0) return null;
                int body = at + 8;
                if (id == "fmt " && body + 16 <= d.Length)
                {
                    format = BitConverter.ToUInt16(d, body); channels = BitConverter.ToUInt16(d, body + 2);
                    rate = BitConverter.ToInt32(d, body + 4); bits = BitConverter.ToUInt16(d, body + 14);
                    if (format == 0xFFFE && size >= 26 && body + 26 <= d.Length) format = BitConverter.ToUInt16(d, body + 24);
                }
                else if (id == "data")
                {
                    int bytes = bits / 8;
                    if (channels < 1 || channels > 8 || rate < 4000 || rate > 384000) return null;
                    if (!(format == 1 && bytes >= 1 && bytes <= 4 || format == 3 && bytes == 4)) return null;
                    int frames = Math.Min(size, d.Length - body) / (bytes * channels);
                    frames = Math.Min(frames, rate * 8);
                    var src = new float[frames * 2];
                    for (int i = 0; i < frames; i++)
                        for (int c = 0; c < 2; c++)
                        {
                            int p = body + (i * channels + Math.Min(c, channels - 1)) * bytes;
                            src[i * 2 + c] = format == 3 ? BitConverter.ToSingle(d, p)
                                : bytes == 1 ? (d[p] - 128) / 128f
                                : bytes == 2 ? BitConverter.ToInt16(d, p) / 32768f
                                : bytes == 3 ? ((d[p] << 8 | d[p + 1] << 16 | d[p + 2] << 24) >> 8) / 8388608f
                                : BitConverter.ToInt32(d, p) / 2147483648f;
                        }
                    int outFrames = (int)((long)frames * Rate / rate);
                    var to = new short[outFrames * 2];
                    for (int i = 0; i < outFrames; i++)
                    {
                        double from = (double)i * rate / Rate;
                        int j = (int)from, k = Math.Min(frames - 1, j + 1);
                        float t = (float)(from - j);
                        for (int c = 0; c < 2; c++)
                            to[i * 2 + c] = (short)Math.Max(-32768, Math.Min(32767, (src[j * 2 + c] * (1 - t) + src[k * 2 + c] * t) * 32767));
                    }
                    return to;
                }
                long next = (long)body + size + (size & 1);
                if (next > d.Length) break;
                at = (int)next;
            }
            return null;
        }

        // several sounds at once, at a volume from 0 to 100 and a gain in decibels
        public static short[] Blend(IEnumerable<short[]> sounds, int volume, float gainDb)
        {
            var list = sounds.Where(s => s != null && s.Length > 0).ToList();
            if (list.Count == 0) return null;
            double gain = Math.Max(0, Math.Min(100, volume)) / 100.0 * Math.Pow(10, gainDb / 20);
            var to = new short[list.Max(s => s.Length)];
            for (int i = 0; i < to.Length; i++)
            {
                double v = 0;
                foreach (var s in list) if (i < s.Length) v += s[i];
                to[i] = (short)Math.Max(-32768, Math.Min(32767, v * gain));
            }
            return to;
        }

        // ------------------------------------------------------------ waveOut
        [StructLayout(LayoutKind.Sequential)]
        struct Format { public ushort Tag, Channels; public int Rate, BytesPerSecond; public ushort Align, Bits, Extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct Header { public IntPtr Data; public int Length, Recorded; public IntPtr User; public int Flags, Loops; public IntPtr Next, Reserved; }

        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, int device, ref Format f, IntPtr callback, IntPtr instance, int flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);

        sealed class Voice { public IntPtr Out, Header, Data; }
        readonly Voice[] voices = new Voice[Voices];
        int next;
        bool failed;

        // called from worker threads
        public void Play(short[] samples)
        {
            lock (voices) Send(samples);
        }

        bool gone;

        void Send(short[] samples)
        {
            if (gone) return;
            if (failed || samples == null || samples.Length == 0 || Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            try
            {
                var v = voices[next] ?? (voices[next] = Open());
                next = (next + 1) % Voices;
                if (v == null) { failed = true; return; }
                Free(v);
                v.Data = Marshal.AllocHGlobal(samples.Length * 2);
                Marshal.Copy(samples, 0, v.Data, samples.Length);
                v.Header = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Header)));
                Marshal.StructureToPtr(new Header { Data = v.Data, Length = samples.Length * 2 }, v.Header, false);
                if (waveOutPrepareHeader(v.Out, v.Header, Marshal.SizeOf(typeof(Header))) == 0)
                    waveOutWrite(v.Out, v.Header, Marshal.SizeOf(typeof(Header)));
            }
            catch (Exception ex) { failed = true; Log.Crash(ex); }
        }

        static Voice Open()
        {
            var f = new Format { Tag = 1, Channels = 2, Rate = Rate, Bits = 16, Align = 4, BytesPerSecond = Rate * 4 };
            return waveOutOpen(out var h, -1, ref f, IntPtr.Zero, IntPtr.Zero, 0) == 0 ? new Voice { Out = h } : null;
        }

        static void Free(Voice v)
        {
            if (v.Header == IntPtr.Zero) return;
            waveOutReset(v.Out);
            waveOutUnprepareHeader(v.Out, v.Header, Marshal.SizeOf(typeof(Header)));
            Marshal.FreeHGlobal(v.Header);
            Marshal.FreeHGlobal(v.Data);
            v.Header = v.Data = IntPtr.Zero;
        }

        public void Dispose()
        {
            lock (voices)
            {
                gone = true;
                for (int i = 0; i < Voices; i++)
                {
                    var v = voices[i];
                    if (v == null) continue;
                    voices[i] = null;
                    try { Free(v); waveOutClose(v.Out); } catch (Exception ex) { Log.Hidden(ex); }
                }
            }
        }
    }
}
