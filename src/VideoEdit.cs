using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Refill
{
    // The video and GIF editor's plain part: what a file is, what was asked for, and the one ffmpeg line that does it.
    // The screen is VideoEditView.cs, the moving preview VideoEditPlay.cs, the window's side MainWindow.VideoEdit.cs.
    sealed class ClipInfo
    {
        public int W, H;              // as it is seen: turned the way the phone says, with wide pixels made square
        public double Seconds, Fps;
        public bool Audio, Gif, Alpha, Stretched;
        public int Loop = 0;          // a GIF's: 0 for ever, -1 once, else that many more times

        static readonly Regex dur = new Regex(@"Duration: (\d+):(\d+):(\d+(?:\.\d+)?)");
        static readonly Regex size = new Regex(@", (\d{1,5})x(\d{1,5})");
        static readonly Regex sar = new Regex(@"\[SAR (\d+):(\d+)");
        static readonly Regex fps = new Regex(@", (\d+(?:\.\d+)?) (?:fps|tbr)");
        static readonly Regex turn = new Regex(@"rotation of (-?\d+(?:\.\d+)?) degrees|^\s*rotate\s*:\s*(-?\d+)", RegexOptions.Multiline);

        // what "ffmpeg -i file" says about it. Null: no picture in there
        public static ClipInfo Parse(string err)
        {
            var lines = (err ?? "").Replace("\r", "").Split('\n');
            int at = Array.FindIndex(lines, l => l.Contains("Stream #") && l.Contains(" Video: ") && !l.Contains("(attached pic)"));
            if (at < 0) return null;
            string video = lines[at];
            var m = size.Match(video, video.IndexOf(" Video: ", StringComparison.Ordinal));
            if (!m.Success) return null;
            var c = new ClipInfo { W = int.Parse(m.Groups[1].Value), H = int.Parse(m.Groups[2].Value) };
            var d = dur.Match(err);
            if (d.Success) c.Seconds = Secs(d);
            var f = fps.Match(video);
            c.Fps = f.Success ? double.Parse(f.Groups[1].Value, CultureInfo.InvariantCulture) : 30;
            if (c.Fps <= 0 || c.Fps > 240) c.Fps = 30;
            c.Gif = video.Contains(" Video: gif");
            c.Alpha = c.Gif && Regex.IsMatch(video, @"\b(bgra|rgba|ya8|yuva\w*)\b");
            c.Audio = lines.Any(l => l.Contains("Stream #") && l.Contains(" Audio: "));
            var s = sar.Match(video);
            if (s.Success && s.Groups[1].Value != s.Groups[2].Value && int.Parse(s.Groups[1].Value) > 0 && int.Parse(s.Groups[2].Value) > 0)
            {
                c.W = Math.Max(2, (int)Math.Round(c.W * double.Parse(s.Groups[1].Value) / double.Parse(s.Groups[2].Value)));
                c.Stretched = true;
            }
            // the turn belongs to the video stream: its own lines, up to the next stream
            var mine = new StringBuilder();
            for (int i = at + 1; i < lines.Length && !lines[i].Contains("Stream #"); i++) mine.Append(lines[i]).Append('\n');
            var r = turn.Match(mine.ToString());
            if (r.Success)
            {
                double deg = double.Parse(r.Groups[1].Success ? r.Groups[1].Value : r.Groups[2].Value, CultureInfo.InvariantCulture);
                if ((int)Math.Round(Math.Abs(deg) / 90.0) % 2 == 1) { int w = c.W; c.W = c.H; c.H = w; }
            }
            return c;
        }
        public static double Secs(Match m) => int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);

        // the loop a GIF asks for, from its own head
        public static int LoopOf(byte[] head)
        {
            var name = Encoding.ASCII.GetBytes("NETSCAPE2.0");
            for (int i = 0; i + name.Length + 4 < head.Length; i++)
            {
                int k = 0;
                while (k < name.Length && head[i + k] == name[k]) k++;
                if (k == name.Length && head[i + k] == 3 && head[i + k + 1] == 1) return head[i + k + 2] | head[i + k + 3] << 8;
            }
            return -1;   // no such block: it plays once
        }
    }

    enum ClipFormat { Mp4, Gif, Small }

    sealed class ClipPlan
    {
        public double Start, End;
        public int Turn;                                    // quarter turns to the right
        public RectangleF Crop = new RectangleF(0, 0, 1, 1); // of the turned picture, as fractions
        public double Speed = 1;
        public bool Sound = true;
        public int Size;                                    // the short side of an MP4: 0 as it is, else 1080, 720, 480
        public ClipFormat Format;
        public int GifFps = 15, GifWidth = 480;             // width 0: as it is

        public const double Least = 0.1;
        public static readonly double[] Speeds = { 0.5, 1, 1.5, 2 };
        public static readonly int[] Sizes = { 1080, 720, 480 }, GifWidths = { 640, 480, 320 }, GifRates = { 10, 15, 24 };
        public const int SmallMB = 10;
        public const long SmallBytes = SmallMB * 1024L * 1024;

        public ClipPlan Copy() => (ClipPlan)MemberwiseClone();
        public bool Same(ClipPlan o) => Math.Abs(Start - o.Start) < .001 && Math.Abs(End - o.End) < .001 && Turn == o.Turn && Crop == o.Crop
            && Speed == o.Speed && Sound == o.Sound && Size == o.Size && Format == o.Format && GifFps == o.GifFps && GifWidth == o.GifWidth;

        public double Kept => Math.Max(Least, End - Start);
        public double OutSeconds => Kept / Speed;
        public bool Heard(ClipInfo c) => c.Audio && Sound && Format != ClipFormat.Gif;

        public Size Turned(ClipInfo c) => Turn % 2 == 0 ? new Size(c.W, c.H) : new Size(c.H, c.W);

        // the crop in the turned picture's own pixels: even, and never outside it
        public Rectangle CropPixels(ClipInfo c)
        {
            var t = Turned(c);
            int w = Even(Crop.Width * t.Width, t.Width), h = Even(Crop.Height * t.Height, t.Height);
            int x = Math.Max(0, Math.Min(t.Width - w, (int)Math.Round(Crop.X * t.Width))), y = Math.Max(0, Math.Min(t.Height - h, (int)Math.Round(Crop.Y * t.Height)));
            return new Rectangle(x, y, w, h);
        }
        static int Even(double v, int most) => Math.Max(2, Math.Min(most & ~1, (int)Math.Round(v) & ~1));

        // a quarter turn to the right takes the crop with it
        public void TurnRight()
        {
            Turn = (Turn + 1) % 4;
            var r = Crop;
            Crop = new RectangleF(1 - r.Y - r.Height, r.X, r.Height, r.Width);
        }

        // the size of the file that is made: never bigger than what was kept
        public Size OutSize(ClipInfo c)
        {
            var r = CropPixels(c);
            double f = 1;
            if (Format == ClipFormat.Gif) { if (GifWidth > 0 && GifWidth < r.Width) f = GifWidth / (double)r.Width; }
            else
            {
                int most = Format == ClipFormat.Small ? (Size > 0 ? Math.Min(Size, 720) : 720) : Size;
                int side = Math.Min(r.Width, r.Height);
                if (most > 0 && most < side) f = most / (double)side;
            }
            if (f >= 1) return r.Size;
            return new Size(Math.Max(2, (int)Math.Round(r.Width * f / 2) * 2), Math.Max(2, (int)Math.Round(r.Height * f / 2) * 2));
        }

        // "Under 10 MB": the Discord preset's maths, with what is kept after the speed
        public int SmallKbps(ClipInfo c) => Presets.VideoKbps(Presets.Get("discord"), OutSeconds, Heard(c) ? 96 : 0);
        public bool TooLongForSmall() => SmallMB * 8.0 * 1024 * 1024 * 0.95 / OutSeconds / 1000.0 < 90;

        static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        static string Q(string s) => "\"" + s + "\"";

        public string Args(ClipInfo c, string input, string output, int videoKbps = 0)
        {
            var a = new StringBuilder("-hide_banner -nostdin -y");
            // cut before it is read: fast to get there, and exact because the picture is made again
            if (Start > .001) a.Append(" -ss ").Append(N(Start));
            if (Start > .001 || c.Seconds <= 0 || End < c.Seconds - .001) a.Append(" -t ").Append(N(Kept));
            a.Append(" -i ").Append(Q(input)).Append(" -sn -dn");

            var v = new List<string>();
            if (c.Stretched) v.Add("scale=" + c.W + ":" + c.H + ",setsar=1");
            if (Turn == 1) v.Add("transpose=1"); else if (Turn == 2) v.Add("hflip,vflip"); else if (Turn == 3) v.Add("transpose=2");
            var crop = CropPixels(c); var turned = Turned(c);
            if (crop.Size != turned) v.Add("crop=" + crop.Width + ":" + crop.Height + ":" + crop.X + ":" + crop.Y);
            var to = OutSize(c);
            if (to != crop.Size) v.Add("scale=" + to.Width + ":" + to.Height + ":flags=lanczos");
            if (Speed != 1) v.Add("setpts=PTS/" + N(Speed));

            if (Format == ClipFormat.Gif)
            {
                v.Add("fps=" + GifFps);
                string clear = c.Alpha ? "=reserve_transparent=1" : "", cut = c.Alpha ? "=alpha_threshold=128" : "";
                v.Add("split[a][b];[a]palettegen" + clear + "[p];[b][p]paletteuse" + cut);
                a.Append(" -an -vf ").Append(Q(string.Join(",", v)));
                if (c.Alpha) a.Append(" -gifflags -transdiff");   // or a see-through spot keeps the last frame's colour
                a.Append(" -loop ").Append(c.Gif ? c.Loop : 0).Append(" -f gif ").Append(Q(output));
                return a.ToString();
            }

            if (Speed > 1 && c.Fps * Speed > 60.5) v.Add("fps=60");
            a.Append(" -map 0:V:0");   // capital V: not the cover art
            if (Heard(c)) a.Append(" -map 0:a:0?");
            if (v.Count > 0) a.Append(" -vf ").Append(Q(string.Join(",", v)));
            a.Append(" -c:v libx264 -preset medium ");
            if (videoKbps > 0) a.Append("-b:v ").Append(videoKbps).Append("k -maxrate ").Append(videoKbps * 3 / 2).Append("k -bufsize ").Append(videoKbps * 2).Append('k');
            else a.Append("-crf 20");
            a.Append(" -pix_fmt yuv420p");
            if (Heard(c))
            {
                if (Speed != 1) a.Append(" -af atempo=").Append(N(Speed));   // faster or slower, the voice stays the voice
                a.Append(" -c:a aac -b:a ").Append(videoKbps > 0 ? videoKbps < 100 ? "48k" : "96k" : "160k");
            }
            else a.Append(" -an");
            a.Append(" -movflags +faststart -f mp4 ").Append(Q(output));
            return a.ToString();
        }

        // what Save will make, said before it is pressed. The size is a guess from the file it is made from
        public string Makes(ClipInfo c, long bytes)
        {
            string kind = Format == ClipFormat.Gif ? "GIF" : "MP4", head = kind + " \u00B7 " + Length(OutSeconds);
            if (Format == ClipFormat.Small) return head + " \u00B7 under " + SmallMB + " MB";
            var to = OutSize(c); double area = (double)to.Width * to.Height, from = Math.Max(1.0, (double)c.W * c.H), guess;
            if (Format == ClipFormat.Gif)
                guess = c.Gif && bytes > 0 && c.Seconds > 0 ? bytes * (area / from) * (Kept / c.Seconds) * Math.Min(1, GifFps / Math.Max(1, c.Fps)) / Speed
                    : area * GifFps * OutSeconds * 0.25;
            else
            {
                if (bytes <= 0 || c.Seconds <= 0 || c.Gif) return head;
                guess = bytes / c.Seconds * Kept * Math.Pow(area / from, .75);
            }
            double mb = guess / 1048576.0;
            return head + " \u00B7 about " + (mb < 0.95 ? Math.Max(10, Math.Round(mb * 102.4) * 10).ToString("0") + " KB" : mb < 10 ? mb.ToString("0.#", CultureInfo.InvariantCulture) + " MB" : mb.ToString("0") + " MB");
        }

        // ------------------------------------------------------------ times as they are shown and typed
        public static string Time(double s)
        {
            s = Math.Round(Math.Max(0, s), 2);
            int h = (int)(s / 3600), m = (int)(s / 60) % 60;
            double sec = s - h * 3600 - m * 60;
            string tail = Math.Abs(sec - Math.Round(sec)) < .005 ? ((int)Math.Round(sec)).ToString("00") : sec.ToString("00.0#", CultureInfo.InvariantCulture);
            return h > 0 ? h + ":" + m.ToString("00") + ":" + tail : m + ":" + tail;
        }
        public static string Length(double s) => s < 10 ? Math.Round(s, 1).ToString("0.#", CultureInfo.InvariantCulture) + " s" : s < 100 ? Math.Round(s).ToString("0") + " s" : Time(Math.Round(s));

        // "75", "1:15", "0:06.5", "1:02:03". False: not a time
        public static bool ReadTime(string text, out double seconds)
        {
            seconds = 0;
            var parts = (text ?? "").Trim().Replace(',', '.').Split(':');
            if (parts.Length > 3) return false;
            foreach (var p in parts)
            {
                if (!double.TryParse(p, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n)) return false;
                seconds = seconds * 60 + n;
            }
            return true;
        }

        // "name (edited).mp4" beside the original, never over a file
        public static string Name(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            return name.EndsWith("(edited)", StringComparison.OrdinalIgnoreCase) ? name : name + " (edited)";
        }
    }
}
