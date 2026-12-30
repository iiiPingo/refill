// Ported from Pour (the same author's video app): a rendered video uploaded as a link. Only ever from his own press on
// "Share link", after being told that anyone with the link can see it. Videos over 25 MB are made smaller first.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    static class OsuUpload
    {
        public const long CatboxMaxBytes = 200L * 1024L * 1024L;
        public const string CatboxApiUrl = "https://catbox.moe/user/api.php";
        public const string LitterboxApiUrl = "https://litterbox.catbox.moe/resources/internals/api.php";
        public const long DiscordProxySafeMaxBytes = 25L * 1024L * 1024L;
        public const long UploadTargetMaxBytes = 22L * 1024L * 1024L;
        public const int UploadHostStallTimeoutMs = 25000;

        sealed class UploadHostSpec
        {
            public string Name;
            public string Endpoint;
            public string FileField;
            public long MaxBytes;
            public Dictionary<string, string> ExtraFields;
        }

        static readonly UploadHostSpec[] UploadHosts =
        {
            new UploadHostSpec
            {
                Name = "Catbox",
                Endpoint = CatboxApiUrl,
                FileField = "fileToUpload",
                MaxBytes = CatboxMaxBytes,
                ExtraFields = new Dictionary<string, string> { { "reqtype", "fileupload" } }
            },
            new UploadHostSpec
            {
                Name = "Litterbox",
                Endpoint = LitterboxApiUrl,
                FileField = "fileToUpload",
                MaxBytes = 1024L * 1024L * 1024L,
                ExtraFields = new Dictionary<string, string> { { "reqtype", "fileupload" }, { "time", "72h" } }
            }
        };

        public static bool IsDirectMp4Url(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim();
            if (!Uri.TryCreate(t, UriKind.Absolute, out var u)) return false;
            // only where these two hosts keep their files: the link is opened and put on the clipboard
            if (u.Scheme != "https" || !(u.Host.Equals("catbox.moe", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".catbox.moe", StringComparison.OrdinalIgnoreCase))) return false;
            return u.AbsolutePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
        }

        public static string ParseUploadUrlFromResponse(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            string trimmed = body.Trim();
            return IsDirectMp4Url(trimmed) ? trimmed : null;
        }

        public static string FormatUploadProgress(long sentBytes, long totalBytes)
        {
            if (totalBytes <= 0) return "Uploading…";
            int pct = Math.Max(0, Math.Min(100, (int)(sentBytes * 100 / totalBytes)));
            return "Uploading " + OsuHost.Size(totalBytes) + "… " + pct + "%";
        }

        public static async Task<bool> VerifyVideoEmbedUrlAsync(HttpClient http, string url, CancellationToken ct)
        {
            if (!IsDirectMp4Url(url)) return false;
            using (var req = new HttpRequestMessage(HttpMethod.Head, url))
            using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode) return false;
                string media = resp.Content?.Headers?.ContentType?.MediaType;
                if (string.IsNullOrEmpty(media) && resp.Content?.Headers != null && resp.Content.Headers.TryGetValues("Content-Type", out var vals))
                    media = vals.FirstOrDefault()?.Split(';')[0].Trim();
                return !string.IsNullOrEmpty(media) && media.StartsWith("video/", StringComparison.OrdinalIgnoreCase);
            }
        }

        public static string ToAsciiSafeMp4HeaderName(string filePath)
        {
            string stem = Path.GetFileNameWithoutExtension(filePath ?? "") ?? "";
            var sb = new StringBuilder(stem.Length);
            foreach (char c in stem)
            {
                if (c >= 32 && c < 127 && c != '"' && c != '\\' && c != '/' && c != ';' && c != ':')
                    sb.Append(c);
            }
            string clean = sb.ToString().Trim();
            return (clean.Length > 0 ? clean : "replay") + ".mp4";
        }

        public static async Task<string> UploadVideoAsync(
            string filePath,
            Action<string, double> progress,
            CancellationToken ct,
            HttpMessageHandler httpHandler = null,
            Func<string, string, CancellationToken, Task<string>> compressForUpload = null,
            int? stallTimeoutMsOverride = null)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("Rendered MP4 file not found.", filePath);

            OsuEngine.EnsureNetworkDefaults();
            string tempUploadFile = null;
            try
            {
                string uploadPath = filePath;
                long origSize = new FileInfo(filePath).Length;
                if (origSize > DiscordProxySafeMaxBytes)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Invoke("Optimizing for Discord…", -1);
                    tempUploadFile = Path.Combine(Path.GetTempPath(), "Refill-upload-" + Guid.NewGuid().ToString("N") + ".mp4");
                    uploadPath = await (compressForUpload ?? DefaultCompressForUploadAsync)(filePath, tempUploadFile, ct).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(uploadPath) || !File.Exists(uploadPath))
                        uploadPath = filePath;
                }

                long uploadSize = new FileInfo(uploadPath).Length;
                int stallTimeoutMs = stallTimeoutMsOverride ?? UploadHostStallTimeoutMs;

                using (var http = OsuEngine.CreateHttpClient(httpHandler, 300))
                {
                    foreach (var host in UploadHosts)
                    {
                        if (uploadSize > host.MaxBytes) continue;
                        ct.ThrowIfCancellationRequested();
                        progress?.Invoke("Uploading " + OsuHost.Size(uploadSize) + "… 0%", 0);

                        try
                        {
                            string verified = await TryUploadToHostAsync(http, host, uploadPath, uploadSize, stallTimeoutMs, progress, ct).ConfigureAwait(false);
                            if (!string.IsNullOrEmpty(verified)) return verified;
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (OperationCanceledException) { /* the host stalled: try the next one */ }
                        catch (Exception ex) { Log.Crash(ex); }
                    }
                }

                throw new Exception("Upload failed on all hosts or returned a non-video link.");
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempUploadFile))
                    try { if (File.Exists(tempUploadFile)) File.Delete(tempUploadFile); } catch (Exception hid) { Log.Hidden(hid); }
            }
        }

        static async Task<string> TryUploadToHostAsync(
            HttpClient http,
            UploadHostSpec host,
            string filePath,
            long fileSize,
            int stallTimeoutMs,
            Action<string, double> progress,
            CancellationToken outerCt)
        {
            long lastActivity = Stopwatch.GetTimestamp();
            using (var hostCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt))
            using (var watchdog = new System.Threading.Timer(_ =>
            {
                long elapsedMs = (Stopwatch.GetTimestamp() - Interlocked.Read(ref lastActivity)) * 1000 / Stopwatch.Frequency;
                if (elapsedMs >= stallTimeoutMs)
                    try { hostCts.Cancel(); } catch (Exception hid) { Log.Hidden(hid); }
            }, null, Math.Min(1000, Math.Max(50, stallTimeoutMs / 4)), Math.Min(1000, Math.Max(50, stallTimeoutMs / 4))))
            {
                void Touch() => Interlocked.Exchange(ref lastActivity, Stopwatch.GetTimestamp());
                string safeName = ToAsciiSafeMp4HeaderName(filePath);

                using (var form = new MultipartFormDataContent("----RefillUpload" + Guid.NewGuid().ToString("N")))
                {
                    if (host.ExtraFields != null)
                    {
                        foreach (var kv in host.ExtraFields)
                        {
                            var sc = new StringContent(kv.Value, Encoding.UTF8);
                            sc.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"" + kv.Key + "\"" };
                            form.Add(sc);
                        }
                    }

                    var fileContent = new ProgressStreamContent(
                        filePath,
                        (sent, total) =>
                        {
                            double frac = total > 0 ? Math.Max(0, Math.Min(1, (double)sent / total)) : -1;
                            progress?.Invoke(FormatUploadProgress(sent, total), frac);
                        },
                        Touch,
                        hostCts.Token);
                    fileContent.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
                    {
                        Name = "\"" + host.FileField + "\"",
                        FileName = "\"" + safeName + "\""
                    };
                    form.Add(fileContent);

                    using (var req = new HttpRequestMessage(HttpMethod.Post, host.Endpoint) { Content = form })
                    using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, hostCts.Token).ConfigureAwait(false))
                    {
                        Touch();
                        if (!resp.IsSuccessStatusCode) return null;
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        Touch();
                        string candidateUrl = ParseUploadUrlFromResponse(body);
                        if (!IsDirectMp4Url(candidateUrl)) return null;
                        if (!await VerifyVideoEmbedUrlAsync(http, candidateUrl, hostCts.Token).ConfigureAwait(false)) return null;
                        return candidateUrl;
                    }
                }
            }
        }

        static async Task<string> DefaultCompressForUploadAsync(string sourcePath, string destPath, CancellationToken ct)
        {
            if (!OsuHost.FfmpegReady) throw new InvalidOperationException(OsuHost.NeedMedia);
            string ffmpegExe = Path.Combine(OsuHost.FfmpegDir, "ffmpeg.exe");
            if (!File.Exists(ffmpegExe)) throw new FileNotFoundException("ffmpeg.exe not found.", ffmpegExe);

            double durationSec = await ProbeVideoDurationSecondsAsync(ffmpegExe, sourcePath, ct).ConfigureAwait(false);
            // Aim for 20.5 MB on pass 1 to leave safe container overhead under 22 MB
            DanserConfig.ComputeUploadBitrates(durationSec, (long)(20.5 * 1024 * 1024), out int videoKbps, out int audioKbps);
            await RunFfmpegArgsAsync(ffmpegExe, DanserConfig.BuildUploadCompressArgs(sourcePath, destPath, videoKbps, audioKbps), ct).ConfigureAwait(false);

            if (File.Exists(destPath) && new FileInfo(destPath).Length > UploadTargetMaxBytes)
            {
                ct.ThrowIfCancellationRequested();
                int tighterVideo = Math.Max(120, (int)(videoKbps * 0.72));
                await RunFfmpegArgsAsync(ffmpegExe, DanserConfig.BuildUploadCompressArgs(sourcePath, destPath, tighterVideo, Math.Min(audioKbps, 64)), ct).ConfigureAwait(false);
            }
            return destPath;
        }

        static async Task<double> ProbeVideoDurationSecondsAsync(string ffmpegExe, string videoPath, CancellationToken ct)
        {
            try
            {
                string ffprobeExe = Path.Combine(Path.GetDirectoryName(ffmpegExe) ?? "", "ffprobe.exe");
                if (File.Exists(ffprobeExe))
                {
                    var outText = await RunToolCaptureAsync(ffprobeExe,
                        "-v error -show_entries format=duration -of default=noprint_wrappers=1:nokey=1 \"" + videoPath + "\"", ct).ConfigureAwait(false);
                    if (double.TryParse((outText ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0)
                        return d;
                }
                string probeErr = await RunToolCaptureAsync(ffmpegExe, "-hide_banner -i \"" + videoPath + "\"", ct).ConfigureAwait(false);
                var m = Regex.Match(probeErr ?? "", @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
                if (m.Success)
                {
                    double hrs = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    double mins = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                    double secs = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                    return hrs * 3600.0 + mins * 60.0 + secs;
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return 180.0;
        }

        static async Task<string> RunToolCaptureAsync(string exe, string args, CancellationToken ct)
        {
            return await Task.Run(() =>
            {
                var sb = new StringBuilder();
                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                using (var p = Process.Start(psi))
                {
                    var oTask = p.StandardOutput.ReadToEndAsync();
                    var eTask = p.StandardError.ReadToEndAsync();
                    while (!p.WaitForExit(100))
                    {
                        if (ct.IsCancellationRequested) { OsuHost.KillTree(p); ct.ThrowIfCancellationRequested(); }
                    }
                    try { sb.Append(oTask.Result).Append('\n').Append(eTask.Result); } catch (Exception hid) { Log.Hidden(hid); }
                }
                return sb.ToString();
            }, ct);
        }

        static Task RunFfmpegArgsAsync(string ffmpegExe, string args, CancellationToken ct) => Task.Run(() =>
        {
            using (var p = Process.Start(new ProcessStartInfo(ffmpegExe, args) { UseShellExecute = false, CreateNoWindow = true }))
            {
                while (!p.WaitForExit(100))
                    if (ct.IsCancellationRequested) { OsuHost.KillTree(p); ct.ThrowIfCancellationRequested(); }
                if (p.ExitCode != 0) throw new Exception("ffmpeg exited with code " + p.ExitCode);
            }
        }, ct);
    }

    sealed class ProgressStreamContent : HttpContent
    {
        readonly string filePath;
        readonly long totalBytes;
        readonly Action<long, long> onProgress;
        readonly Action onActivity;
        readonly CancellationToken ct;
        readonly int bufferSize;

        public ProgressStreamContent(string filePath, Action<long, long> onProgress, Action onActivity, CancellationToken ct, int bufferSize = 65536)
        {
            this.filePath = filePath;
            this.totalBytes = new FileInfo(filePath).Length;
            this.onProgress = onProgress;
            this.onActivity = onActivity;
            this.ct = ct;
            this.bufferSize = bufferSize;
            Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        }

        protected override bool TryComputeLength(out long length)
        {
            length = totalBytes;
            return true;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context)
        {
            byte[] buf = new byte[bufferSize];
            long sent = 0;
            onActivity?.Invoke();
            onProgress?.Invoke(0, totalBytes);
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, true))
            {
                int n;
                while ((n = await fs.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    await stream.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                    sent += n;
                    onActivity?.Invoke();
                    onProgress?.Invoke(sent, totalBytes);
                }
            }
            await stream.FlushAsync(ct).ConfigureAwait(false);
            onActivity?.Invoke();
        }

        protected override Task<Stream> CreateContentReadStreamAsync() =>
            Task.FromResult<Stream>(new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, true));
    }
}
