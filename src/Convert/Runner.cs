using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Refill
{
    // A hidden command-line run: output collected, Stop kills it (and everything it started), a timeout too. One runner for every
    // helper (ffmpeg, Ghostscript, yt-dlp, 7-Zip...): besides the hard cap, a helper that goes quiet (no output, no growing
    // file, no progress) for too long is stopped with a plain reason, so nothing hangs on "Starting..." for good.
    static class Proc
    {
        public sealed class Result { public int Exit = -1; public string Out = "", Err = ""; }

        public static Func<string, string, Result> Override;   // tests

        // how a helper is named to the user
        public static string Nice(string exe)
        {
            string n = Path.GetFileNameWithoutExtension(exe ?? "").ToLowerInvariant();
            if (n.StartsWith("gswin") || n == "gs") return "Ghostscript";
            switch (n)
            {
                case "soffice": return "LibreOffice";
                case "ffmpeg": return "ffmpeg";
                case "yt-dlp": return "yt-dlp";
                case "magick": return "ImageMagick";
                case "pandoc": return "Pandoc";
                case "7z": case "7za": case "7zr": return "7-Zip";
                case "tesseract": return "Tesseract";
                case "realesrgan-ncnn-vulkan": return "The upscaler";
            }
            return n.Length > 0 ? char.ToUpperInvariant(n[0]) + n.Substring(1) : "A helper";
        }

        // stops a program and every program it started (a helper's own helpers must not outlive it)
        public static Action<int> TreeKill = DefaultTreeKill;
        public static void KillTree(int pid) { try { TreeKill(pid); } catch (Exception hid) { Log.Hidden(hid); } }
        static void DefaultTreeKill(int pid)
        {
            try
            {
                using (var k = Process.Start(new ProcessStartInfo(EnginePacks.SystemTool("taskkill.exe"), "/PID " + pid + " /T /F") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden }))
                    if (k != null && !k.WaitForExit(8000)) { try { k.Kill(); } catch (Exception hid) { Log.Hidden(hid); } }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            try { using (var p = Process.GetProcessById(pid)) { if (!p.HasExited) p.Kill(); } } catch (Exception hid) { Log.Hidden(hid); }
        }

        // idleSec: how long it may stay silent (-1 = the guard's setting, 0 = no limit). watchPath: a file or folder whose growth counts as life.
        public static Result Run(string exe, string args, CancellationToken ct, Action<string> onErrLine = null, int timeoutMs = 3600000, string workDir = null,
            Action<string> onOutLine = null, double idleSec = -1, string watchPath = null)
        {
            if (Override != null) return Override(exe, args);
            var r = new Result();
            var psi = new ProcessStartInfo(EnginePacks.SystemTool(exe), args)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            if (workDir != null) psi.WorkingDirectory = workDir;
            var beat = Beat.Current;
            string nice = Nice(exe);
            if (beat != null) { beat.Tool = nice; beat.Pulse(); }
            long lastLife = Ms();
            var outSb = new StringBuilder(); var errSb = new StringBuilder();
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (s, e) =>
                {
                    if (e.Data == null) return;
                    Interlocked.Exchange(ref lastLife, Ms()); beat?.Pulse();
                    lock (outSb) if (outSb.Length < 4 << 20) outSb.AppendLine(e.Data);
                    try { onOutLine?.Invoke(e.Data); } catch (Exception hid) { Log.Hidden(hid); }
                };
                p.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data == null) return;
                    Interlocked.Exchange(ref lastLife, Ms()); beat?.Pulse();
                    lock (errSb) if (errSb.Length < 1 << 20) errSb.AppendLine(e.Data);
                    try { onErrLine?.Invoke(e.Data); } catch (Exception hid) { Log.Hidden(hid); }
                };
                try { p.Start(); Kids.Tie(p.Handle); Converter.Track(p.Id); beat?.Add(p.Id); }
                catch (Exception ex) { throw new ConvertError("Couldn't start " + Path.GetFileName(exe) + ": " + ex.Message); }
                int myPid = p.Id;
                try
                {
                    try { p.StandardInput.Close(); } catch (Exception hid) { Log.Hidden(hid); }   // nothing to type into: a helper that asks a question ends instead of waiting
                    p.BeginOutputReadLine(); p.BeginErrorReadLine();
                    var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                    double idle = idleSec < 0 ? Guard.IdleSeconds : idleSec;
                    long watched = -1;
                    double cpu = 0; int ticks = 0;
                    while (!p.WaitForExit(200))
                    {
                        if (++ticks % 25 == 0)   // every 5 s: Ghostscript, 7-Zip, LibreOffice and ImageMagick print nothing while they work
                        {
                            double used = CpuSeconds(p, nice);
                            if (used - cpu >= 0.5) { Interlocked.Exchange(ref lastLife, Ms()); beat?.Pulse(); }
                            cpu = used;
                        }
                        if (watchPath != null)
                        {
                            long now = SizeOf(watchPath);
                            if (now != watched) { watched = now; Interlocked.Exchange(ref lastLife, Ms()); beat?.Pulse(); }
                        }
                        if (ct.IsCancellationRequested || DateTime.UtcNow > end)
                        {
                            KillTree(myPid);
                            p.WaitForExit(5000);
                            ct.ThrowIfCancellationRequested();
                            throw new ConvertError(nice + " took too long and was stopped.");
                        }
                        if (idle > 0 && (Ms() - Interlocked.Read(ref lastLife)) / 1000.0 > idle)
                        {
                            KillTree(myPid);
                            p.WaitForExit(5000);
                            Log.Write(nice + " showed no sign of life for " + (int)idle + " s and was stopped");
                            throw new ConvertError(nice + " stopped responding, so Refill stopped it. Pick Try again.");
                        }
                    }
                    p.WaitForExit();
                    r.Exit = p.ExitCode;
                }
                finally { Converter.Untrack(myPid); beat?.Remove(myPid); }
            }
            lock (outSb) r.Out = outSb.ToString();
            lock (errSb) r.Err = errSb.ToString();
            return r;
        }

        static double CpuSeconds(Process p, string nice)
        {
            double s = 0;
            try { p.Refresh(); s = p.TotalProcessorTime.TotalSeconds; } catch (Exception hid) { Log.Hidden(hid); }
            if (nice == "LibreOffice")   // soffice.exe only starts soffice.bin, which does the work
                try { foreach (var x in Process.GetProcessesByName("soffice.bin")) using (x) s += x.TotalProcessorTime.TotalSeconds; } catch (Exception hid) { Log.Hidden(hid); }
            return s;
        }

        static long Ms() => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

        static long SizeOf(string path)
        {
            try
            {
                if (File.Exists(path)) return new FileInfo(path).Length;
                if (!Directory.Exists(path)) return -1;
                long n = 0; int c = 0;
                foreach (var f in new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories)) { n += f.Length; if (++c > 500) break; }
                return n + c;
            }
            catch { return -1; }
        }
    }

    sealed class ConvertJob
    {
        public string Src, Target, Out, Error, Status = "";
        public Preset Preset;
        public double Progress;   // 0..1, or -1 when unknown
        public bool Done, Running, Stopped, Removed;
        public string Tool;       // a PDF tools job (join, split...): shown by name, not offered again as a conversion
        public CancellationTokenSource Cts;
        public Func<Action<double, string>, CancellationToken, string> Work;   // the video editor's save: its own run, in the same queue
        public Action Ended;      // on the window's thread, however it ended
        int ended;
        public void End() { if (System.Threading.Interlocked.Exchange(ref ended, 1) == 0) Ended?.Invoke(); }   // said once
    }

    // Runs one conversion end to end. The original is never touched: the result lands beside it under a new name.
    static class Converter
    {
        public static string Run(ConvertJob job, ConvertOptions opt, Action<double, string> progress, CancellationToken ct)
        {
            string from = Formats.Ext(job.Src);
            var plan = Planner.Make(from, job.Target, job.Preset, opt.UseTesseract);
            if (!plan.Ok) throw new ConvertError(plan.Error);
            var missing = plan.Missing;
            if (missing.Count > 0) throw new ConvertError("Needs " + (Planner.NeedsText(plan) ?? "an engine that isn't installed") + ".");

            string finalOut = ClaimOutput(job.Src, plan, out var claim);
            string tmp = Path.Combine(Path.GetTempPath(), "Refill-cv-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmp);
            try
            {
                string input = job.Src;
                for (int i = 0; i < plan.Steps.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var step = plan.Steps[i];
                    bool last = i == plan.Steps.Count - 1;
                    string output = last ? finalOut : Path.Combine(tmp, "step" + i + "." + step.To);
                    double lo = (double)i / plan.Steps.Count, span = 1.0 / plan.Steps.Count;
                    Action<double, string> p = (f, s) => progress?.Invoke(f < 0 ? -1 : lo + f * span, s);
                    input = RunStep(step, plan, input, output, tmp, opt, p, ct);
                }
                Marked(job.Src, input);
                return input;
            }
            catch
            {
                try { if (File.Exists(finalOut)) File.Delete(finalOut); } catch (Exception hid) { Log.Hidden(hid); }
                // a stopped "pages" job: its folder is new (the name was free when it began), so it goes too
                try { if (Directory.Exists(finalOut)) Directory.Delete(finalOut, true); } catch (Exception hid) { Log.Hidden(hid); }
                throw;
            }
            finally
            {
                claim?.Dispose();
                try { Directory.Delete(tmp, true); } catch (Exception hid) { Log.Hidden(hid); }
            }
        }

        // made from a download, so it counts as one too
        internal static void Marked(string from, string made)
        {
            var mark = WebMark.Read(from);
            if (mark == null) return;
            if (Directory.Exists(made) ? WebMark.PutAll(made, mark) > 0 : !WebMark.Put(made, mark)) Log.Write("couldn't mark " + Path.GetFileName(made) + " as downloaded");
        }

        // OutputPath, with the name held until the file is made: two conversions starting together never pick the same one
        internal static string ClaimOutput(string src, Plan plan, out IDisposable claim)
        {
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < 100; i++)
            {
                string p = OutputPath(src, plan, taken);
                claim = Claim.Try(p);
                if (claim != null)
                {
                    if (!File.Exists(p) && !Directory.Exists(p)) return p;
                    claim.Dispose();   // made between the look and the claim
                }
                taken.Add(p);
            }
            claim = null;
            return OutputPath(src, plan);
        }

        // "Report.docx" -> "Report.pdf"; "Clip.mp4" with the Discord preset -> "Clip (Discord).mp4"; never overwrites
        public static string OutputPath(string src, Plan plan, ICollection<string> taken = null)
        {
            string dir = Path.GetDirectoryName(src), name = Path.GetFileNameWithoutExtension(src);
            string to = plan.To == Planner.Searchable ? "pdf" : plan.To;
            string suffix = plan.Preset?.Suffix ?? "";
            if (plan.To == Planner.Searchable) suffix = " (searchable)";
            if (suffix.Length == 0 && Formats.Same(Formats.Ext(src), to)) suffix = " (converted)";
            // a multi-page PDF to pictures makes a folder
            var pages = plan.Steps.Last();
            if (pages.Op == "pages") return Unique(Path.Combine(dir, name + " (pages)"), "", taken);
            return Unique(Path.Combine(dir, name + suffix), "." + to, taken);
        }

        public static string Unique(string pathNoExt, string ext, ICollection<string> taken = null)
        {
            string p = pathNoExt + ext;
            for (int n = 2; File.Exists(p) || Directory.Exists(p) || taken != null && taken.Contains(p); n++) p = pathNoExt + " (" + n + ")" + ext;
            return p;
        }

        static string Exe(Eng e) => EnginePacks.Find(e) ?? throw new ConvertError("An engine is missing.");
        static string Q(string s) => EnginePacks.Q(s);

        static string RunStep(Step s, Plan plan, string input, string output, string tmp, ConvertOptions opt, Action<double, string> progress, CancellationToken ct)
        {
            switch (s.Engine)
            {
                case Eng.Ffmpeg: Ffmpeg(input, output, s, plan.Preset, progress, ct); return output;
                case Eng.Magick: Magick(input, output, plan.Preset, opt, tmp, ct); return output;
                case Eng.Pandoc: Pandoc(input, output, s, tmp, ct); return output;
                case Eng.Gs:
                    {
                        string made = Ghostscript(input, output, s, plan.Preset, tmp, progress, ct);
                        if (s.From == "pdf" && s.To == "txt") NeedPdfText(made, output);   // a scanned PDF has no text to take: never an empty file
                        return made;
                    }
                case Eng.SevenZip: Repack(input, output, s, tmp, ct); return output;
                case Eng.Soffice: Soffice(input, output, s, tmp, ct); return output;
                case Eng.Office: Office(input, output, s, tmp, progress, ct); return output;
                case Eng.WinOcr: case Eng.Tesseract: OcrStep(input, output, s, opt, progress, ct); return output;
                case Eng.BuiltIn: BuiltIn(input, output, s, plan.Preset, opt); return output;
            }
            throw new ConvertError("Refill doesn't know how to do that yet.");
        }

        static void Must(Proc.Result r, string what, string output)
        {
            if (r.Exit == 0 && (File.Exists(output) || Directory.Exists(output))) return;
            string tail = string.Join(" ", (r.Err + r.Out).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Reverse().Take(3).Reverse());
            Log.Write(what + " failed (" + r.Exit + "): " + tail);
            throw new ConvertError(Explain(what, tail));
        }

        // an engine's last words, turned into what went wrong and what to do next (the raw lines go to the log)
        public static string Explain(string what, string tail)
        {
            string t = tail ?? "";
            bool has(string x) => t.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0;
            if (has("Permission denied") || has("Access is denied") || has("access denied"))
                return what + " couldn't save the new file next to the original. Move the file to a folder you can save in, then pick Retry failed.";
            if (has("No space left") || has("not enough space") || has("disk full"))
                return "The drive is full, so " + what + " couldn't save the new file. Free some space, then pick Retry failed.";
            if (has("password") || has("encrypted"))
                return "The file has a password. Remove it first (PDF tools > Remove a password), then try again.";
            if (has("Invalid data") || has("moov atom not found") || has("corrupt") || has("damaged") || has("truncated") || has("not a valid"))
                return what + " couldn't read this file. It looks damaged or not fully downloaded. Check that it opens, then try again.";
            string brief = t.Length > 90 ? t.Substring(t.Length - 90).TrimStart() : t;
            return what + " couldn't convert this file. Check that it opens, then try another format." + (brief.Length > 0 ? " (" + brief + ")" : "");
        }

        // ---------------------------------------------------------------- ffmpeg
        static readonly Regex durRx = new Regex(@"Duration: (\d+):(\d+):(\d+(?:\.\d+)?)"), timeRx = new Regex(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)");
        static readonly Regex vRx = new Regex(@"Stream #[^:]+:\d+[^:]*: Video: (\w+)"), aRx = new Regex(@"Stream #[^:]+:\d+[^:]*: Audio: (\w+)");
        static double Secs(Match m) => m.Success ? int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : 0;

        public sealed class Probe { public double Seconds; public string Video, Audio; }
        public static Probe ProbeFile(string ffmpeg, string input, CancellationToken ct)
        {
            var r = Proc.Run(ffmpeg, "-hide_banner -i " + Q(input), ct, null, 60000);
            return new Probe { Seconds = Secs(durRx.Match(r.Err)), Video = vRx.Match(r.Err).Groups[1].Value, Audio = aRx.Match(r.Err).Groups[1].Value };
        }

        public static string FfmpegArgs(string from, string to, Preset preset, Probe probe)
        {
            string a;
            string scale = preset?.MaxHeight > 0 ? " -vf \"scale=-2:'min(" + preset.MaxHeight + ",ih)'\"" : "";
            switch (to)
            {
                case "mp3": a = "-vn -c:a libmp3lame " + (preset?.Id == "asmall" ? "-b:a 128k" : preset?.Id == "audio" || preset?.Id == "mp3" ? "-b:a 192k" : "-q:a 2"); break;
                case "m4a": case "aac": a = "-vn -c:a aac -b:a 192k"; break;
                case "wav": a = "-vn -c:a pcm_s16le"; break;
                case "flac": a = "-vn -c:a flac"; break;
                case "ogg": a = "-vn -c:a libvorbis -q:a 5"; break;
                case "opus": a = "-vn -c:a libopus -b:a 128k"; break;
                case "gif": a = "-vf \"fps=12,scale='min(480,iw)':-2:flags=lanczos,split[a][b];[a]palettegen[p];[b][p]paletteuse\" -loop 0"; break;
                case "webm": a = "-c:v libvpx-vp9 -crf 32 -b:v 0 -row-mt 1 -c:a libopus -b:a 128k" + scale; break;
                case "avi": a = "-c:v mpeg4 -q:v 3 -c:a libmp3lame -q:a 3" + scale; break;
                case "srt": case "vtt": case "ass": a = ""; break;
                case "mkv":
                    // picture, sound and subtitles only: a phone's or camera's extra data tracks don't fit in an MKV, and neither do MP4 subtitles as they are
                    a = preset == null ? "-map 0:V? -map 0:a? -map 0:s? -c copy" + (from == "mp4" || from == "mov" || from == "m4v" || from == "3gp" ? " -c:s srt" : "") : "-c:v libx264 -preset medium -crf 23 -c:a aac -b:a 160k" + scale;
                    break;
                default:   // mp4, mov
                    {
                        bool h26x = probe != null && (probe.Video == "h264" || probe.Video == "hevc");
                        bool aOk = probe != null && (probe.Audio == "" || probe.Audio == "aac" || probe.Audio == "mp3");
                        if (preset == null && h26x && aOk && from != "gif")
                        { a = "-map 0:V:0 -map 0:a? -c copy -movflags +faststart"; break; }   // just a new wrapper: takes seconds, no quality lost
                        int kbps = preset != null && probe != null ? Presets.VideoKbps(preset, probe.Seconds) : 0;
                        string v = kbps > 0 ? "-b:v " + kbps + "k -maxrate " + (kbps * 3 / 2) + "k -bufsize " + (kbps * 2) + "k" : "-crf " + (preset?.Quality > 0 ? preset.Quality : 23);
                        string ab = kbps > 0 ? (kbps < 100 ? "48k" : "96k") : preset != null ? "128k" : "160k";
                        a = "-c:v libx264 -preset medium " + v + " -pix_fmt yuv420p -c:a aac -b:a " + ab + " -movflags +faststart" + scale;
                        if (from == "gif") a += " -an";
                        break;
                    }
            }
            return a;
        }

        static void Ffmpeg(string input, string output, Step s, Preset preset, Action<double, string> progress, CancellationToken ct)
        {
            string exe = Exe(Eng.Ffmpeg);
            var probe = ProbeFile(exe, input, ct);
            if (preset?.TargetMB > 0 && probe.Seconds > 0 && preset.TargetMB * 8.0 * 1024 * 1024 * 0.95 / probe.Seconds / 1000.0 < 90)
                throw new ConvertError("This video is too long to fit under " + preset.TargetMB + " MB. Cut it shorter or pick a bigger size.");
            string args = "-hide_banner -y -i " + Q(input) + " " + FfmpegArgs(s.From, s.To, preset, probe) + " " + Q(output);
            progress(probe.Seconds > 0 ? 0 : -1, "Converting…");
            var r = Proc.Run(exe, args, ct, line =>
            {
                var m = timeRx.Match(line);
                if (m.Success && probe.Seconds > 0) progress(Math.Min(1, Secs(m) / probe.Seconds), "Converting…");
            }, 24 * 3600 * 1000);
            Must(r, "ffmpeg", output);
        }

        // ---------------------------------------------------------------- ImageMagick
        static void Magick(string input, string output, Preset preset, ConvertOptions opt, string tmp, CancellationToken ct)
        {
            string from = Formats.Ext(input), src = Q(input);
            if (from == "psd" || from == "gif" || from == "tif" || from == "tiff") src = Q(input + "[0]");   // first layer or frame only
            string pre = from == "svg" ? "-density 192 -background none " : "";
            string to = Formats.Ext(output);
            string q = to == "jpg" || to == "webp" || to == "avif" || to == "heic" ? " -quality " + (preset?.Quality > 0 ? preset.Quality : opt.JpgQuality) : "";
            string resize = preset?.MaxHeight > 0 ? " -resize \"" + preset.MaxHeight + "x" + preset.MaxHeight + ">\"" : "";
            // it reads %d in an output name as a number to fill in, so a name with a % is made under a plain one first
            string made = output.IndexOf('%') >= 0 ? Path.Combine(tmp, "picture." + to) : output;
            var r = Proc.Run(Exe(Eng.Magick), pre + src + " -auto-orient" + resize + q + " " + Q(made), ct);
            Must(r, "ImageMagick", made);
            if (made != output) File.Move(made, output);
        }

        // ---------------------------------------------------------------- pandoc
        // --sandbox keeps a hostile document from pulling other files into the result. It also hides the user's own pictures,
        // so this filter hands back the ones beside the document (or in a folder under it): nothing above, elsewhere or online.
        // An EPUB cover, style sheet or font named inside the document would fail a sandboxed run, so those are left out.
        public const string PandocFilter = @"
local kinds = { png='image/png', jpg='image/jpeg', jpeg='image/jpeg', gif='image/gif', bmp='image/bmp', svg='image/svg+xml', webp='image/webp', tif='image/tiff', tiff='image/tiff' }
function Image(img)
  local path = img.src:gsub('%%(%x%x)', function(h) return string.char(tonumber(h, 16)) end)
  if path == '' or path:match('^[/\\]') or path:find(':', 1, true) then return nil end
  for part in path:gmatch('[^/\\]+') do if part:match('^%.%.[%. ]*$') then return nil end end
  local mime = kinds[(path:match('%.(%w+)$') or ''):lower()]
  if not mime or pandoc.mediabag.lookup(img.src) then return nil end
  local ok, _, data = pcall(pandoc.mediabag.fetch, img.src)
  if ok and data then pandoc.mediabag.insert(img.src, mime, data) end
  return nil
end
function Meta(meta)
  if not FORMAT:match('epub') then return nil end
  meta['cover-image'], meta['css'], meta['stylesheet'], meta['epub-fonts'] = nil, nil, nil, nil
  return meta
end
";

        static void Pandoc(string input, string output, Step s, string tmp, CancellationToken ct)
        {
            string f = s.From == "txt" ? " -f markdown" : s.From == "htm" ? " -f html" : s.From == "markdown" ? " -f markdown" : "";
            string t = s.To == "txt" ? " -t plain" : s.To == "md" ? " -t gfm" : "";
            string extra = " -s --wrap=none", media = null;
            if (s.To == "md" || s.To == "html")
            {
                media = Unique(Path.Combine(Path.GetDirectoryName(output), Path.GetFileNameWithoutExtension(output) + " files"), "");   // never into one that is there
                extra += " --extract-media=" + Q(media);
            }
            if (s.To == "epub" || s.To == "html") extra += " --metadata title=" + Q(Path.GetFileNameWithoutExtension(input).Replace("\"", "'"));
            string filter = Path.Combine(tmp, "pictures.lua");
            File.WriteAllText(filter, PandocFilter, new UTF8Encoding(false));
            try
            {
                var r = Proc.Run(Exe(Eng.Pandoc), Q(input) + f + t + extra + " --sandbox --lua-filter=" + Q(filter) + " -o " + Q(output), ct, null, 600000, Path.GetDirectoryName(input));
                if (r.Exit != 0 && r.Err.Contains("--sandbox")) throw new ConvertError("This Pandoc is too old to convert files safely. Update it to 2.15 or newer.");
                Must(r, "pandoc", output);
            }
            catch
            {
                if (media != null) try { if (Directory.Exists(media)) Directory.Delete(media, true); } catch (Exception hid) { Log.Hidden(hid); }
                throw;
            }
        }

        // ---------------------------------------------------------------- Ghostscript
        // a % in an output name stands for a page number there, so one that is really in the name is doubled
        internal static string GsOut(string path) => " -sOutputFile=" + Q(path.Replace("%", "%%"));
        internal static string GsPages(string dir, string ext) => " -sOutputFile=" + Q(Path.Combine(dir.Replace("%", "%%"), "page-%03d." + ext));

        static string Ghostscript(string input, string output, Step s, Preset preset, string tmp, Action<double, string> progress, CancellationToken ct)
        {
            string exe = Exe(Eng.Gs);
            const string safe = "-dSAFER -dBATCH -dNOPAUSE -dQUIET ";
            if (preset?.Pdf != null)
            {
                var r = Proc.Run(exe, safe + "-sDEVICE=pdfwrite -dCompatibilityLevel=1.5 -dPDFSETTINGS=" + preset.Pdf + " -dDetectDuplicateImages=true" + GsOut(output) + " " + Q(input), ct);
                Must(r, "Ghostscript", output);
                if (new FileInfo(output).Length >= new FileInfo(input).Length) progress(1, "Already as small as it gets");
                return output;
            }
            if (s.To == "txt")
            {
                var r = Proc.Run(exe, safe + "-sDEVICE=txtwrite" + GsOut(output) + " " + Q(input), ct);
                Must(r, "Ghostscript", output);
                return output;
            }
            // pages to pictures: into a folder; for OCR into the temp folder at 300 dpi
            bool forOcr = s.Op == "pages" && output.StartsWith(tmp, StringComparison.OrdinalIgnoreCase);
            string dir = forOcr ? Path.Combine(tmp, "pages") : output;
            Directory.CreateDirectory(dir);
            string dev = s.To == "png" ? "-sDEVICE=png16m -r150" : forOcr ? "-sDEVICE=jpeg -dJPEGQ=85 -r300" : "-sDEVICE=jpeg -dJPEGQ=90 -r150";
            progress(-1, "Making pages…");
            var rr = Proc.Run(exe, safe + dev + GsPages(dir, s.To) + " " + Q(input), ct);
            if (rr.Exit != 0 || Directory.GetFiles(dir).Length == 0) { try { if (!forOcr) Directory.Delete(dir, true); } catch (Exception hid) { Log.Hidden(hid); } Must(rr, "Ghostscript", "?"); }
            if (!forOcr)
            {
                var files = Directory.GetFiles(dir);
                if (files.Length == 1)   // one page: just a picture, not a folder
                {
                    // only off the file's own name: a folder of his can have " (pages)" in it too
                    string one = Unique(Path.Combine(Path.GetDirectoryName(output), Path.GetFileName(output).Replace(" (pages)", "")), "." + s.To);
                    File.Move(files[0], one);
                    Directory.Delete(dir);
                    return one;
                }
            }
            return dir;
        }

        // ---------------------------------------------------------------- 7-Zip
        static void Repack(string input, string output, Step s, string tmp, CancellationToken ct)
        {
            string exe = Exe(Eng.SevenZip);
            string x = Path.Combine(tmp, "x");
            Directory.CreateDirectory(x);
            var mark = WebMark.Read(input);
            long packed = new FileInfo(input).Length;
            var r = Extract(exe, input, x, " -p-", packed, ct);
            if (r.Exit != 0) throw new ConvertError(r.Err.Contains("password") || r.Err.Contains("Wrong password") ? "This archive has a password." : "7-Zip couldn't open this archive.");
            // .tar.gz and friends: one .tar inside
            var inner = Directory.GetFiles(x);
            if (inner.Length == 1 && Directory.GetDirectories(x).Length == 0 && Formats.Ext(inner[0]) == "tar")
            {
                string x2 = Path.Combine(tmp, "x2"); Directory.CreateDirectory(x2);
                if (Extract(exe, inner[0], x2, "", packed, ct).Exit != 0) throw new ConvertError("This archive is damaged: the .tar inside it couldn't be read to the end.");
                x = x2;
            }
            if (!Unpack.DropLinks(x, out int links)) throw new ConvertError("This archive has links in it that couldn't be taken out.");
            if (links > 0) Log.Write(links + " link(s) in " + Path.GetFileName(input) + " left out");
            string type = s.To == "7z" ? "-t7z -mx=7" : s.To == "tar" ? "-ttar" : "-tzip -mx=7 -mcu=on";   // Arabic names read the same on every PC
            var a = Watched(exe, "a " + type + " " + Q(output) + " " + Q(Path.Combine(x, "*")) + " -r", Path.GetDirectoryName(output), ct, x);
            Must(a, "7-Zip", output);
            // made from a download, so it counts as one: Windows still warns about what comes out of it
            if (mark != null && !WebMark.Put(output, mark)) Log.Write("couldn't mark " + Path.GetFileName(output) + " as downloaded");
        }

        // one archive into a folder, unless it wouldn't fit or swells enormously. Links stay out (-snl-)
        static Proc.Result Extract(string exe, string archive, string to, string more, long packed, CancellationToken ct)
        {
            string no = Unpack.WhyNotConvert(exe, archive, to, packed);
            if (no != null) throw new ConvertError("Not converted: " + no + ".");
            return Watched(exe, "x " + Q(archive) + " -o" + Q(to) + " -y -snl-" + more, to, ct);
        }

        // 7-Zip, stopped when the drive it writes to is nearly full
        static Proc.Result Watched(string exe, string args, string dir, CancellationToken ct, string workDir = null)
        {
            bool full = false;
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (new Timer(_ =>
            {
                try { if (Unpack.Full(dir)) { full = true; stop.Cancel(); } }
                catch (Exception hid) { Log.Hidden(hid); }   // it ended meanwhile
            }, null, 500, 500))
                try { return Proc.Run(exe, args, stop.Token, null, 3600000, workDir); }
                catch (OperationCanceledException) when (full && !ct.IsCancellationRequested) { throw new ConvertError("Not converted: not enough disk space."); }
        }

        // ---------------------------------------------------------------- LibreOffice
        static string SofficeFilter(string to, string app)
        {
            switch (to)
            {
                case "docx": return "docx:\"MS Word 2007 XML\"";
                case "xlsx": return "xlsx:\"Calc MS Excel 2007 XML\"";
                case "pptx": return "pptx:\"Impress MS PowerPoint 2007 XML\"";
                case "csv": return "csv:\"Text - txt - csv (StarCalc)\":44,34,76";
                case "pdf": return app == "Excel" ? "pdf:calc_pdf_Export" : app == "PowerPoint" ? "pdf:impress_pdf_Export" : "pdf:writer_pdf_Export";
                default: return to;
            }
        }

        static void Soffice(string input, string output, Step s, string tmp, CancellationToken ct)
        {
            string exe = Exe(Eng.Soffice);
            string outDir = Path.Combine(tmp, "lo-out"), profile = Path.Combine(tmp, "lo-profile");
            Directory.CreateDirectory(outDir);
            string profUrl = "file:///" + profile.Replace('\\', '/').Replace(" ", "%20");
            // a PDF opens in Draw unless told otherwise; a web page opens in Writer/Web, which can't save Word files
            string infilter = s.From == "pdf" ? " --infilter=\"writer_pdf_import\"" : s.From == "html" || s.From == "htm" ? " --infilter=\"HTML (StarWriter)\"" : "";
            var r = Proc.Run(exe, "-env:UserInstallation=" + profUrl + " --headless --norestore --nolockcheck" + infilter + " --convert-to " + SofficeFilter(s.To, s.App) + " --outdir " + Q(outDir) + " " + Q(input), ct, null, 900000);
            string made = Directory.GetFiles(outDir).FirstOrDefault();
            if (made == null) Must(r, "LibreOffice", "?");
            File.Move(made, output);
        }

        // ---------------------------------------------------------------- Microsoft Office (Word, Excel, PowerPoint, hidden)
        public static Action<string, string, string> OfficeOverride;   // tests: replaces the whole step
        // tests: stand in for Word on the worker thread (it gets the process id to report), for looking at its windows and for killing it
        public static Action<string, string, string, Action<int>> OfficeWork;
        public static Func<int, IntPtr> OfficeAsks = pid => OfficeDialogOf(pid);
        public static Action<int> OfficeKill = pid => KillTree(pid);
        public static Func<string, object> OfficeStart = app => StartOffice(app);   // tests: a stand-in Word, Excel or PowerPoint
        public static Func<bool> PowerPointRunning = () => IsRunning("POWERPNT");
        public static Func<int, bool> UsersPowerPoint = pid => HasPowerPointWindow(pid);
        public static double OfficeAnswerSeconds = 120, OfficeTotalSeconds = 900;   // how long an unanswered Word message, and a whole step, may take

        static void Office(string input, string output, Step s, string tmp, Action<double, string> progress, CancellationToken ct)
        {
            if (OfficeOverride != null) { OfficeOverride(s.App, input, output); return; }
            // PowerPoint may be the user's own, which is never stopped. So it saves into the temp folder, and a job that was
            // stopped can't leave a file beside the original later on.
            string made = s.App == "PowerPoint" ? Path.Combine(tmp, "office." + s.To) : output;
            Exception err = null;
            int pid = 0;
            var t = new Thread(() =>
            {
                try
                {
                    if (OfficeWork != null) OfficeWork(s.App, input, made, p => pid = p);
                    else OfficeSta(s.App, input, made, s.To, tmp, p => pid = p);
                }
                catch (Exception ex) { err = ex; }
            }) { IsBackground = true, Name = "Refill Office" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            var started = DateTime.UtcNow; DateTime? asked = null;
            // A hidden Word or Excel can stop on a message of its own (the PDF conversion notice is one) however alerts are set,
            // and then never answers. So: look for such a message, bring it to the front so it can be answered, give it a
            // while, and then stop that Word and say why. It is never waited on for ever.
            while (!t.Join(250))
            {
                Beat.Current?.Pulse();   // Office keeps its own limits (an unanswered message, a whole-step cap), so the guard leaves it alone
                if (ct.IsCancellationRequested) { KillOffice(pid); ct.ThrowIfCancellationRequested(); }
                if ((DateTime.UtcNow - started).TotalSeconds > OfficeTotalSeconds)
                {
                    KillOffice(pid);
                    throw new ConvertError(s.App + " took too long, so the conversion was stopped. Try it again.");
                }
                if (pid == 0) continue;
                IntPtr dlg = IntPtr.Zero;
                try { dlg = OfficeAsks(pid); } catch (Exception hid) { Log.Hidden(hid); }
                if (dlg == IntPtr.Zero) { asked = null; continue; }
                if (asked == null)
                {
                    asked = DateTime.UtcNow;
                    try { Native.SetForegroundWindow(dlg); } catch (Exception hid) { Log.Hidden(hid); }
                    progress?.Invoke(-1, s.App + " is asking something. Click OK in its message.");
                }
                else if ((DateTime.UtcNow - asked.Value).TotalSeconds > OfficeAnswerSeconds)
                {
                    KillOffice(pid);
                    throw new ConvertError(s.App + " showed a message that wasn't answered, so the conversion was stopped. Open the file once in " + s.App + ", tick \"Don't show this message again\" and try again.");
                }
            }
            if (err != null)
            {
                Log.Write("office " + s.App + ": " + err);
                var inner = err is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : err;
                if (inner is ConvertError) throw inner;
                throw new ConvertError(s.App + " couldn't convert this file. " + inner.Message);
            }
            if (!File.Exists(made)) throw new ConvertError(s.App + " didn't save the file.");
            if (made != output) File.Copy(made, output);
        }

        // never a PowerPoint the user has a window open in (they can join the hidden one by opening a file while it works)
        static void KillOffice(int pid) { if (pid != 0) try { if (!UsersPowerPoint(pid)) OfficeKill(pid); } catch (Exception hid) { Log.Hidden(hid); } }

        // every program Refill started for a conversion, so closing Refill (or Stop) never leaves one running
        static readonly HashSet<int> children = new HashSet<int>();
        public static void Track(int pid) { lock (children) children.Add(pid); }
        public static void Untrack(int pid) { lock (children) children.Remove(pid); }
        public static void KillAllChildren() { int[] all; lock (children) { all = children.ToArray(); children.Clear(); } foreach (var p in all) if (!UsersPowerPoint(p)) KillTree(p); }
        public static void KillTree(int pid) => Proc.KillTree(pid);

        // a visible message window (the kind Word and Excel show) that belongs to that process
        static IntPtr OfficeDialogOf(int pid)
        {
            IntPtr found = IntPtr.Zero;
            Native.EnumWindows((h, l) =>
            {
                Native.GetWindowThreadProcessId(h, out uint owner);
                if (owner != (uint)pid || !Native.IsWindowVisible(h)) return true;
                var cls = new StringBuilder(64); Native.GetClassName(h, cls, 64);
                string c = cls.ToString();
                if (c == "NUIDialog" || c == "#32770") { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        static object Call(object o, string name, params object[] args) => o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, args);
        static object Get(object o, string name) => o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null);
        static void Set(object o, string name, object v) { try { o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new[] { v }); } catch (Exception hid) { Log.Hidden(hid); } }
        static void Free(object o) { if (o != null && Marshal.IsComObject(o)) try { Marshal.FinalReleaseComObject(o); } catch (Exception hid) { Log.Hidden(hid); } }

        static object StartOffice(string app)
        {
            var type = Type.GetTypeFromProgID(app + ".Application");
            if (type == null) throw new ConvertError(app + " isn't installed.");
            return Activator.CreateInstance(type);
        }

        static bool IsRunning(string name)
        {
            try
            {
                int session; using (var me = Process.GetCurrentProcess()) session = me.SessionId;
                bool found = false;
                foreach (var p in Process.GetProcessesByName(name)) using (p) if (p.SessionId == session) found = true;
                return found;
            }
            catch { return true; }   // can't tell: assume it is, so it is never closed by mistake
        }

        static bool HasPowerPointWindow(int pid)
        {
            bool found = false;
            try
            {
                Native.EnumWindows((h, l) =>
                {
                    Native.GetWindowThreadProcessId(h, out uint owner);
                    if (owner != (uint)pid || !Native.IsWindowVisible(h)) return true;
                    var cls = new StringBuilder(64); Native.GetClassName(h, cls, 64);
                    if (cls.ToString() == "PPTFrameClass") { found = true; return false; }
                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return found;
        }

        // macros never run in a file Refill opens (3 = msoAutomationSecurityForceDisable). If that can't be set, the file stays shut.
        static void NoMacros(object a, string app)
        {
            try { a.GetType().InvokeMember("AutomationSecurity", BindingFlags.SetProperty, null, a, new object[] { 3 }); }
            catch (Exception ex)
            {
                Log.Write("office " + app + ": macros couldn't be turned off: " + ex);
                throw new ConvertError("Refill couldn't turn off macros in " + app + ", so it didn't open the file.");
            }
        }

        static object TryGet(object o, string name) { try { return Get(o, name); } catch { return null; } }

        // PowerPoint runs one copy only, so starting it can hand back the one the user is working in
        static bool InUse(object a, object docs)
        {
            try { return Convert.ToInt32(Get(a, "Visible")) != 0 || Convert.ToInt32(Get(docs, "Count")) > 0; }
            catch { return true; }
        }

        static bool IsOpen(object docs, string fileName)
        {
            int n = Convert.ToInt32(Get(docs, "Count"));
            for (int i = 1; i <= n; i++)
            {
                var d = Call(docs, "Item", i);
                try { if (string.Equals(Get(d, "Name") as string, fileName, StringComparison.OrdinalIgnoreCase)) return true; }
                finally { Free(d); }
            }
            return false;
        }

        static void OfficeSta(string app, string input, string output, string to, string tmp, Action<int> reportPid)
        {
            bool powerPoint = app == "PowerPoint", theirs = powerPoint && PowerPointRunning();
            object a = null, docs = null, doc = null, security = null, alerts = null;
            int pid = 0;
            try
            {
                a = OfficeStart(app);
                if (powerPoint)
                {
                    docs = Get(a, "Presentations");
                    theirs = theirs || InUse(a, docs);
                    security = TryGet(a, "AutomationSecurity"); alerts = TryGet(a, "DisplayAlerts");
                }
                // the user's own PowerPoint is never reported, so Stop, a timeout or closing Refill can't end it
                if (!theirs) try { int hwnd = Convert.ToInt32(Get(a, "Hwnd")); if (hwnd != 0 && Native.GetWindowThreadProcessId((IntPtr)hwnd, out uint owner) != 0) { pid = (int)owner; reportPid(pid); Track(pid); } } catch (Exception hid) { Log.Hidden(hid); }
                NoMacros(a, app);
                if (app == "Word")
                {
                    Set(a, "Visible", false); Set(a, "DisplayAlerts", 0);
                    docs = Get(a, "Documents");
                    doc = Call(docs, "Open", input, false, true, false);   // FileName, ConfirmConversions, ReadOnly, AddToRecentFiles
                    int fmt = to == "pdf" ? 17 : to == "docx" ? 16 : to == "rtf" ? 6 : to == "odt" ? 23 : to == "html" ? 10 : to == "txt" ? 7 : -1;
                    if (fmt < 0) throw new ConvertError("Word can't save ." + to);
                    Call(doc, "SaveAs2", output, fmt);
                    Call(doc, "Close", 0);
                    Free(doc); doc = null;
                }
                else if (app == "Excel")
                {
                    Set(a, "Visible", false); Set(a, "DisplayAlerts", false);
                    docs = Get(a, "Workbooks");
                    doc = Call(docs, "Open", input, 0, true);   // FileName, UpdateLinks, ReadOnly
                    if (to == "pdf") Call(doc, "ExportAsFixedFormat", 0, output);
                    else Call(doc, "SaveAs", output, to == "xlsx" ? 51 : to == "ods" ? 60 : to == "csv" ? 62 : to == "xls" ? 56 : throw new ConvertError("Excel can't save ." + to));
                    Call(doc, "Close", false);
                    Free(doc); doc = null;
                }
                else
                {
                    Set(a, "DisplayAlerts", 1);   // ppAlertsNone
                    // a file of that name already open in PowerPoint is left alone: a copy is converted instead
                    if (theirs && IsOpen(docs, Path.GetFileName(input)))
                    {
                        string copy = Path.Combine(tmp, "refill-copy" + Path.GetExtension(input));
                        File.Copy(input, copy, true);
                        input = copy;
                    }
                    doc = Call(docs, "Open", input, -1, 0, 0);   // FileName, ReadOnly, Untitled, WithWindow
                    Call(doc, "SaveAs", output, to == "pdf" ? 32 : to == "pptx" ? 24 : to == "odp" ? 35 : throw new ConvertError("PowerPoint can't save ." + to));
                    Call(doc, "Close");
                    Free(doc); doc = null;
                }
            }
            finally
            {
                if (doc != null) { try { Call(doc, "Close", app == "Excel" ? new object[] { false } : app == "Word" ? new object[] { 0 } : new object[0]); } catch (Exception hid) { Log.Hidden(hid); } Free(doc); }
                bool quit = true;
                if (powerPoint && a != null)
                {
                    if (security != null) Set(a, "AutomationSecurity", security);
                    if (alerts != null) Set(a, "DisplayAlerts", alerts);
                    // quit only a PowerPoint Refill started itself, and only if the user hasn't opened anything in it since
                    quit = !theirs && docs != null && !InUse(a, docs);
                    if (!quit && pid != 0) Untrack(pid);
                }
                Free(docs);
                if (a != null) { if (quit) try { Call(a, "Quit"); } catch (Exception hid) { Log.Hidden(hid); } Free(a); }
                GC.Collect(); GC.WaitForPendingFinalizers();
            }
        }

        // ---------------------------------------------------------------- OCR (Windows or Tesseract)
        // "page-999" comes before "page-1000"
        internal static string[] PageOrder(IEnumerable<string> files) => files.OrderBy(f => f.Length).ThenBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();

        static void OcrStep(string input, string output, Step s, ConvertOptions opt, Action<double, string> progress, CancellationToken ct)
        {
            // input: one picture, or a folder of page pictures (from a PDF)
            var files = Directory.Exists(input) ? PageOrder(Directory.GetFiles(input)) : new[] { input };
            var pages = new List<OcrPage>();
            if (s.Op == "ocrpdf")
            {
                using (var fs = File.Create(output))
                using (var pdf = new PdfWriter(fs))
                    for (int i = 0; i < files.Length; i++)
                    {
                        progress((double)i / files.Length, files.Length > 1 ? "Reading page " + (i + 1) + " of " + files.Length + "…" : "Reading the text…");
                        var page = Ocr.Read(files[i], s.Engine, opt.OcrLang, ct);
                        AddPicturePage(pdf, files[i], page);
                    }
                return;
            }
            for (int i = 0; i < files.Length; i++)
            {
                progress((double)i / files.Length, "Reading the text…");
                pages.Add(Ocr.Read(files[i], s.Engine, opt.OcrLang, ct));
            }
            var lines = pages.SelectMany(p => p.Lines.Select(l => l.Text).Concat(new[] { "" })).ToList();
            if (lines.Count > 0) lines.RemoveAt(lines.Count - 1);
            if (lines.All(string.IsNullOrWhiteSpace)) throw new ConvertError("No text was found in this picture.");
            if (s.To == "docx") DocxWriter.Write(output, lines);
            else if (s.To == "md") File.WriteAllText(output, Markdown.FromText(lines), new UTF8Encoding(false));
            else File.WriteAllLines(output, lines, new UTF8Encoding(true));   // a BOM so Notepad and Excel open Arabic right
        }

        // a picture as a PDF page (JPEG inside), with an optional hidden text layer
        public static void AddPicturePage(PdfWriter pdf, string file, OcrPage text, int quality = 85)
        {
            var extra = TiffPages(file);
            if (extra.Count > 0)
                try
                {
                    for (int i = 0; i < extra.Count; i++) AddPicturePage(pdf, extra[i], i == 0 ? text : null, quality);
                    return;
                }
                finally { foreach (var p in extra) try { File.Delete(p); } catch (Exception hid) { Log.Hidden(hid); } }
            using (var bmp = ImageIo.Load(file))
            {
                string ext = Formats.Ext(file);
                bool asIs = (ext == "jpg" || ext == "jpeg") && Math.Max(bmp.Width, bmp.Height) <= 5000 && !HasOrientation(file);
                byte[] jpeg; int w, h;
                if (asIs) { jpeg = File.ReadAllBytes(file); w = bmp.Width; h = bmp.Height; }
                else
                {
                    var fit = ImageIo.Fit(bmp, 5000);
                    try { using (var flat = ImageIo.OnWhite(fit)) jpeg = ImageIo.JpegBytes(flat, quality); w = fit.Width; h = fit.Height; }
                    finally { if (!ReferenceEquals(fit, bmp)) fit.Dispose(); }
                }
                PdfWriter.PageSize(w, h, out double pw, out double ph);
                pdf.AddPage(jpeg, w, h, pw, ph, text, JpegIsGrey(jpeg));
            }
        }

        // a multi-page TIFF as one temporary picture per page; empty for anything else
        static List<string> TiffPages(string file)
        {
            var made = new List<string>();
            string ext = Formats.Ext(file);
            if (ext != "tif" && ext != "tiff") return made;
            try
            {
                using (var img = System.Drawing.Image.FromFile(file))
                {
                    var dim = new System.Drawing.Imaging.FrameDimension(img.FrameDimensionsList[0]);
                    int n = img.GetFrameCount(dim);
                    for (int i = 0; n > 1 && i < n; i++)
                    {
                        img.SelectActiveFrame(dim, i);
                        string p = Path.Combine(Path.GetTempPath(), "Refill-tiff-" + Guid.NewGuid().ToString("N") + ".png");
                        img.Save(p, System.Drawing.Imaging.ImageFormat.Png);
                        made.Add(p);
                    }
                }
            }
            catch (Exception ex) { Log.Write("tiff pages: " + ex.Message); }
            return made;
        }

        static bool HasOrientation(string file)
        {
            try { using (var fs = File.OpenRead(file)) using (var img = System.Drawing.Image.FromStream(fs, false, false)) return img.PropertyIdList.Contains(0x0112) && img.GetPropertyItem(0x0112).Value[0] > 1; }
            catch { return true; }
        }

        // a 1-component JPEG (from a black and white scan) needs DeviceGray
        public static bool JpegIsGrey(byte[] j)
        {
            for (int i = 2; i + 9 < j.Length;)
            {
                if (j[i] != 0xFF) return false;
                byte m = j[i + 1];
                int len = (j[i + 2] << 8) | j[i + 3];
                if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC) return j[i + 9] == 1;
                i += 2 + len;
            }
            return false;
        }

        // ---------------------------------------------------------------- no engine at all
        static void BuiltIn(string input, string output, Step s, Preset preset, ConvertOptions opt)
        {
            switch (s.Op)
            {
                case "imgpdf":
                    using (var fs = File.Create(output)) using (var pdf = new PdfWriter(fs)) AddPicturePage(pdf, input, null, opt.JpgQuality);
                    return;
                case "txtdocx":
                    DocxWriter.Write(output, ReadText(input).Replace("\r\n", "\n").Split('\n'));
                    return;
                case "pdfdocx":
                    {
                        // Word's own PDF import stops on a notice a hidden Word never answers, so the text goes into a plain Word file Refill writes itself
                        var lines = PdfLines(input);
                        if (lines.All(string.IsNullOrWhiteSpace)) throw new ConvertError(ScannedPdf);
                        DocxWriter.Write(output, lines);
                        return;
                    }
                case "data": Data(input, output); return;
                case "mdhtml": File.WriteAllText(output, Markdown.ToHtml(ReadText(input), Path.GetFileNameWithoutExtension(input), Path.GetDirectoryName(Path.GetFullPath(input))), new UTF8Encoding(false)); return;
                case "mdtxt": File.WriteAllText(output, Markdown.ToText(ReadText(input)), new UTF8Encoding(true)); return;
                case "txthtml": File.WriteAllText(output, Markdown.ToHtml(Markdown.FromText(ReadText(input).Replace("\r\n", "\n").Split('\n')), Path.GetFileNameWithoutExtension(input), Path.GetDirectoryName(Path.GetFullPath(input))), new UTF8Encoding(false)); return;
                case "txtmd": File.WriteAllText(output, Markdown.FromText(ReadText(input).Replace("\r\n", "\n").Split('\n')), new UTF8Encoding(false)); return;
                // the text of a PDF: the padding that Ghostscript puts in front of a line is where it sat on the page, not an indent
                // (four spaces would turn the line into a code block), so it goes
                case "pdfmd": File.WriteAllText(output, Markdown.FromText(PdfLines(input)), new UTF8Encoding(false)); return;
                case "pdfhtml": File.WriteAllText(output, Markdown.ToHtml(Markdown.FromText(PdfLines(input)), Path.GetFileNameWithoutExtension(input), Path.GetDirectoryName(Path.GetFullPath(input))), new UTF8Encoding(false)); return;
                case "subs": Subs(input, output); return;
                default:   // picture to picture (and the Smaller preset)
                    using (var bmp = ImageIo.Load(input))
                    {
                        var fit = ImageIo.Fit(bmp, preset?.MaxHeight ?? 0);
                        try { ImageIo.Save(fit, output, preset?.Quality > 0 ? preset.Quality : opt.JpgQuality); }
                        finally { if (!ReferenceEquals(fit, bmp)) fit.Dispose(); }
                    }
                    return;
            }
        }

        // a PDF made of page pictures gives Ghostscript nothing to write. Say so, and leave no empty file behind.
        public const string ScannedPdf = "This PDF is scanned images, no text found. Pick Make searchable (OCR) first, then try again.";
        static void NeedPdfText(string textFile, string output)
        {
            bool empty;
            try { empty = !File.Exists(textFile) || ReadText(textFile).All(c => char.IsWhiteSpace(c) || c == '\f' || c == '\uFEFF'); }
            catch { empty = false; }
            if (!empty) return;
            try { if (File.Exists(textFile)) File.Delete(textFile); } catch (Exception hid) { Log.Hidden(hid); }
            try { if (File.Exists(output)) File.Delete(output); } catch (Exception hid) { Log.Hidden(hid); }
            throw new ConvertError(ScannedPdf);
        }

        static string[] PdfLines(string input) => ReadText(input).Replace("\r\n", "\n").Split('\n').Select(l => l.Trim()).ToArray();

        static string ReadText(string path)
        {
            var bytes = File.ReadAllBytes(path);
            try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException) { return Encoding.Default.GetString(bytes); }
        }

        // ---------------------------------------------------------------- tables: CSV, TSV, JSON
        public static List<List<string>> ReadDelimited(string text, char sep)
        {
            var rows = new List<List<string>>();
            var row = new List<string>(); var cell = new StringBuilder();
            bool q = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (q)
                {
                    if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; } else q = false; }
                    else cell.Append(c);
                }
                else if (c == '"' && cell.Length == 0) q = true;
                else if (c == sep) { row.Add(cell.ToString()); cell.Clear(); }
                else if (c == '\n' || c == '\r')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    row.Add(cell.ToString()); cell.Clear(); rows.Add(row); row = new List<string>();
                }
                else cell.Append(c);
            }
            if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row); }
            return rows;
        }

        static string Cell(string v, char sep) => v.IndexOfAny(new[] { sep, '"', '\n', '\r' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;

        public static void Data(string input, string output)
        {
            string from = Formats.Ext(input), to = Formats.Ext(output);
            string text = ReadText(input);
            List<List<string>> rows;
            if (from == "json")
            {
                if (!MiniJson.Whole(text)) throw new ConvertError("This JSON file isn't valid: it ends too early or has a bracket or quote too few.");
                object root = MiniJson.ParseDigits(text);
                if (root is Dictionary<string, object> one) root = (one.Values.FirstOrDefault(v => v is List<object>)) ?? new List<object> { one };
                if (!(root is List<object> list)) throw new ConvertError("This JSON isn't a list of rows.");
                var cols = new List<string>();
                foreach (var item in list.OfType<Dictionary<string, object>>()) foreach (var k in item.Keys) if (!cols.Contains(k)) cols.Add(k);
                rows = new List<List<string>> { cols };
                foreach (var item in list)
                {
                    if (item is Dictionary<string, object> d) rows.Add(cols.Select(c => d.TryGetValue(c, out var v) ? Plain(v) : "").ToList());
                    else if (item is List<object> arr) rows.Add(arr.Select(Plain).ToList());
                    else rows.Add(new List<string> { Plain(item) });
                }
            }
            else rows = ReadDelimited(text, from == "tsv" ? '\t' : Sniff(text));

            var sb = new StringBuilder();
            if (to == "json")
            {
                var head = rows.Count > 0 ? rows[0] : new List<string>();
                var outList = new List<object>();
                foreach (var r in rows.Skip(1))
                {
                    var d = new Dictionary<string, object>();
                    for (int i = 0; i < head.Count; i++) d[head[i].Length > 0 ? head[i] : "column" + (i + 1)] = i < r.Count ? Typed(r[i]) : null;
                    outList.Add(d);
                }
                File.WriteAllText(output, JsonOut.Write(outList), new UTF8Encoding(false));
                return;
            }
            char sep = to == "tsv" ? '\t' : ',';
            foreach (var r in rows) sb.Append(string.Join(sep.ToString(), r.Select(v => Cell(v, sep)))).Append("\r\n");
            File.WriteAllText(output, sb.ToString(), new UTF8Encoding(true));   // BOM: Excel opens UTF-8 CSV right only with one
        }

        // CSV files from Europe use semicolons
        static char Sniff(string text)
        {
            string first = text.Split('\n')[0];
            return first.Count(c => c == ';') > first.Count(c => c == ',') ? ';' : ',';
        }

        static string Plain(object v) => v == null ? "" : v is string s ? s : v is bool b ? (b ? "true" : "false") : v is double d ? d.ToString(CultureInfo.InvariantCulture) : v is MiniJson.Digits n ? n.Raw : JsonOut.Write(v);

        static readonly Regex plainNumber = new Regex(@"^-?(0|[1-9]\d*)(\.\d+)?$", RegexOptions.CultureInvariant);
        // only a plain short number becomes one. A phone number, an id of 16 digits or more, "1e5" and "1.10" would come back
        // as something else, so those stay the text they are
        static object Typed(string v)
        {
            if (v.Length <= 16 && plainNumber.IsMatch(v) && v.Count(char.IsDigit) <= 15 && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                && d.ToString("R", CultureInfo.InvariantCulture) == v) return d;
            if (v == "true") return true;
            if (v == "false") return false;
            return v;
        }

        // ---------------------------------------------------------------- subtitles: SRT and WebVTT
        public static void Subs(string input, string output)
        {
            string text = ReadText(input).Replace("\r\n", "\n");
            var sb = new StringBuilder();
            if (Formats.Ext(output) == "vtt")
            {
                sb.Append("WEBVTT\n\n");
                foreach (var line in text.Split('\n'))
                    sb.Append(Regex.IsMatch(line, @"^\d+:\d\d:\d\d,\d+ --> ") ? line.Replace(',', '.') : line).Append('\n');
            }
            else
            {
                int n = 0;
                var blocks = Regex.Split(text.Trim(), @"\n\s*\n");
                foreach (var b in blocks)
                {
                    var lines = b.Split('\n').ToList();
                    int t = lines.FindIndex(l => l.Contains("-->"));
                    if (t < 0) continue;   // WEBVTT header, NOTE, STYLE
                    string cue = Regex.Replace(lines[t], @"(\d+:)?(\d\d):(\d\d)\.(\d+)", m => (m.Groups[1].Success ? m.Groups[1].Value.PadLeft(3, '0') : "00:") + m.Groups[2].Value + ":" + m.Groups[3].Value + "," + m.Groups[4].Value);
                    cue = Regex.Replace(cue, @"(-->\s*\S+).*$", "$1");   // VTT cue settings (align:start ...) don't exist in SRT
                    sb.Append(++n).Append('\n').Append(cue).Append('\n');
                    foreach (var l in lines.Skip(t + 1)) sb.Append(Regex.Replace(l, @"</?c[^>]*>|</?v[^>]*>", "")).Append('\n');
                    sb.Append('\n');
                }
            }
            File.WriteAllText(output, sb.ToString().Replace("\n", "\r\n"), new UTF8Encoding(false));
        }
    }
}
