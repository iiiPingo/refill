using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;

namespace Refill
{
    // The converter's engines: plain command-line programs, never bundled in Refill.exe. Each comes as a "pack" downloaded
    // the first time a conversion needs it, checked against a pinned SHA-256 (like aria2), into %APPDATA%\Refill\engines\<id>.
    // A copy already on the PC (Pour's ffmpeg, 7-Zip, LibreOffice, Office...) is used first, so nothing is fetched twice.
    enum Eng { BuiltIn, Ffmpeg, Magick, Pandoc, Office, Soffice, Qpdf, Gs, SevenZip, Tesseract, WinOcr, YtDlp, Upscaler }

    enum PackKind { Zip, SevenZipBoot, Nsis, SevenZ, Msi, File, Exe }

    sealed class EnginePack
    {
        public string Id, Name, What, Licence, Url, Sha256, Url2, Sha2562, Exe, Into = "";
        public int SizeMB;
        public PackKind Kind;
        public string Needs;   // another pack this one's unpacking needs (7-Zip opens the Ghostscript and Tesseract installers)
        public Eng Engine;
    }

    static class EnginePacks
    {
        // Pinned downloads. The SHA-256 of each file is filled in on a Windows PC with tools\pin-engines.ps1 before a release:
        // a pack with no pin is never installed (Refill says so) so nothing unchecked ever runs.
        public static readonly List<EnginePack> All = new List<EnginePack>
        {
            new EnginePack { Id = "archives", Engine = Eng.SevenZip, Name = "Archives (7-Zip)", What = "zip, 7z, rar and tar. Also opens the installers of two other packs.", Licence = "LGPL",
                Kind = PackKind.SevenZipBoot, SizeMB = 2, Exe = "7z.exe",
                Url = "https://github.com/ip7z/7zip/releases/download/26.06/7zr.exe", Sha256 = "e80db2dad715a6c5adabe292d31ed54e11f4e9b99ca349827b50573b175891bc",
                Url2 = "https://github.com/ip7z/7zip/releases/download/26.06/7z2606-x64.exe", Sha2562 = "9b697f65ecc2d9b0152f5ee96d72dde522a7827690349d9307935dacf40f42ec" },
            new EnginePack { Id = "media", Engine = Eng.Ffmpeg, Name = "Media (ffmpeg)", What = "Video, audio, GIF and the Smaller, Discord and WhatsApp presets.", Licence = "GPL",
                Kind = PackKind.Zip, SizeMB = 90, Exe = "ffmpeg.exe",
                Url = "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip", Sha256 = "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd" },
            new EnginePack { Id = "images", Engine = Eng.Magick, Name = "Images (ImageMagick)", What = "WebP, AVIF and HEIC out, Photoshop, SVG and camera RAW in, and the scan clean-up extras.", Licence = "ImageMagick licence",
                Kind = PackKind.SevenZ, SizeMB = 12, Exe = "magick.exe", Needs = "archives",
                Url = "https://github.com/ImageMagick/ImageMagick/releases/download/7.1.2-38/ImageMagick-7.1.2-38-portable-Q16-x64.7z", Sha256 = "19fa9c5a02bbcb3f980f47b27d2fc3170dc94839dcd412661526676fd92b37a7" },
            new EnginePack { Id = "docs", Engine = Eng.Pandoc, Name = "Documents (pandoc)", What = "Markdown, Word, web pages, EPUB, LaTeX and plain text.", Licence = "GPL",
                Kind = PackKind.Zip, SizeMB = 35, Exe = "pandoc.exe",
                Url = "https://github.com/jgm/pandoc/releases/download/3.15/pandoc-3.15-windows-x86_64.zip", Sha256 = "e2a4ef90759932b574f4e4afcf624b7f8b9b14cbba8744e86266a9096d351247" },
            new EnginePack { Id = "pdf", Engine = Eng.Qpdf, Name = "PDF tools (qpdf)", What = "Merge, split, rotate, add or remove a password.", Licence = "Apache-2.0",
                Kind = PackKind.Zip, SizeMB = 8, Exe = "qpdf.exe",
                Url = "https://github.com/qpdf/qpdf/releases/download/v12.4.4/qpdf-12.4.4-msvc64.zip", Sha256 = "1923ff288877af3ed67dcf3cfa2ef17eebb7e7b230f6775beeb2aa85dbd6cdad" },
            new EnginePack { Id = "pdfpages", Engine = Eng.Gs, Name = "PDF pages (Ghostscript)", What = "PDF to pictures or text, compress a PDF, and scanned PDFs made searchable.", Licence = "AGPL",
                Kind = PackKind.Nsis, SizeMB = 55, Exe = "gswin64c.exe", Needs = "archives",
                Url = "https://github.com/ArtifexSoftware/ghostpdl-downloads/releases/download/gs10081/gs10081w64.exe", Sha256 = "e661bfbbbbbd3935a5b6f26dd5e5856e3b1434288178a1132be1cdd5fc28adb8" },
            new EnginePack { Id = "ocr", Engine = Eng.Tesseract, Name = "OCR+ (Tesseract)", What = "Optional. Windows' own OCR needs nothing; this adds more languages.", Licence = "Apache-2.0",
                Kind = PackKind.Nsis, SizeMB = 50, Exe = "tesseract.exe", Needs = "archives",
                Url = "https://github.com/tesseract-ocr/tesseract/releases/download/5.5.0/tesseract-ocr-w64-setup-5.5.0.20241111.exe", Sha256 = "f3fc4236425b690c8be756f35793f77394ee004be0a6460a440c754d892f68bc" },
            new EnginePack { Id = "ocr-ara", Engine = Eng.Tesseract, Name = "OCR+ Arabic", What = "Arabic for OCR+.", Licence = "Apache-2.0",
                Kind = PackKind.File, SizeMB = 2, Exe = "ara.traineddata", Needs = "ocr", Into = "tessdata",
                Url = "https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/4.1.0/ara.traineddata", Sha256 = "e3206d3dc87fd50c24a0fb9f01838615911d25168f4e64415244b67d2bb3e729" },
            // Video sites: yt-dlp, one program file. The pinned download is the first install; the row's Update then runs yt-dlp's own
            // "-U" (it checks its own download), because sites change and a pinned copy goes stale within weeks.
            new EnginePack { Id = "video", Engine = Eng.YtDlp, Name = "Video sites (yt-dlp)", What = "Downloads videos and audio from page links such as x.com and YouTube. Never saves copy-protected (DRM) videos.", Licence = "Unlicense",
                Kind = PackKind.Exe, SizeMB = 24, Exe = "yt-dlp.exe",
                Url = "https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp.exe", Sha256 = "4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6" },
            // Real-ESRGAN: the program is MIT, the models come with it (BSD 3-Clause project)
            new EnginePack { Id = Upscale.PackId, Engine = Eng.Upscaler, Name = "Upscaler (Real-ESRGAN)", What = "Makes pictures 2 or 4 times as big, or big enough for a 4K screen. Needs a graphics card with Vulkan.", Licence = "MIT and BSD",
                Kind = PackKind.Zip, SizeMB = 43, Exe = "realesrgan-ncnn-vulkan.exe",
                Url = "https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesrgan-ncnn-vulkan-20220424-windows.zip", Sha256 = "abc02804e17982a3be33675e4d471e91ea374e65b70167abc09e31acb412802d" },
            new EnginePack { Id = "office", Engine = Eng.Soffice, Name = "Office files (LibreOffice)", What = "Word, Excel and PowerPoint files when Microsoft Office isn't installed. Large.", Licence = "MPL",
                Kind = PackKind.Msi, SizeMB = 360, Exe = "soffice.exe",
                Url = "https://downloadarchive.documentfoundation.org/libreoffice/old/26.8.3.1/win/x86_64/LibreOffice_26.8.3.1_Win_x86-64.msi", Sha256 = "0e6918c273eabbdbbd800ee0dacbbf130a14c13c2e4cec861b06dd59e015bf94" },
        };

        // English comes with OCR+: Tesseract's installer fetches its languages while it installs, so unpacking it brings none.
        // Not a row of its own in the list: it is part of OCR+
        public static readonly EnginePack OcrEnglish = new EnginePack { Id = "ocr-eng", Engine = Eng.Tesseract, Name = "OCR+ English", What = "English for OCR+.", Licence = "Apache-2.0",
            Kind = PackKind.File, SizeMB = 4, Exe = "eng.traineddata", Needs = "ocr", Into = "tessdata",
            Url = "https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/4.1.0/eng.traineddata", Sha256 = "7d4322bd2a7749724879683fc3912cb542f19906c83bcc1a52132556427170b2" };
        static bool Wants(string lang, string one) => (string.IsNullOrWhiteSpace(lang) ? "eng" : lang).Split('+').Any(l => l.Trim() == one);

        // an OCR+ that Refill installed without English gets it the first time it is needed
        public static void RepairOcr(string lang, CancellationToken ct)
        {
            if (!Wants(lang, "eng") || Installed(Get("ocr")) == null || Ready(OcrEnglish)) return;
            string err = Install(OcrEnglish, null, ct);
            if (err != null) Log.Write("OCR+ English: " + err);
        }

        public static EnginePack Get(string id) => All.FirstOrDefault(p => p.Id == id);
        public static EnginePack For(Eng e) => All.FirstOrDefault(p => p.Engine == e && p.Kind != PackKind.File);
        public static string Root => Path.Combine(Paths.DataDir, "engines");
        public static string Dir(EnginePack p) => Path.Combine(Root, p.Id);
        public static bool Pinned(EnginePack p) => IsHash(p.Sha256) && (p.Url2 == null || IsHash(p.Sha2562));
        static bool IsHash(string h) => h != null && h.Length == 64 && h.All(Uri.IsHexDigit);

        // tests (and his own builds) point an engine at a file: REFILL_ENGINE_FFMPEG=C:\tools\ffmpeg.exe
        public static Func<Eng, string> Override;

        // where an engine's program is: an override, this pack, then a copy already on the PC; null when none
        public static string Find(Eng e)
        {
            if (e == Eng.BuiltIn || e == Eng.WinOcr) return "built-in";
            if (Override != null) { string o = Override(e); if (o != null) return o.Length == 0 ? null : o; }
            string env = Environment.GetEnvironmentVariable("REFILL_ENGINE_" + e.ToString().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
            if (e == Eng.Office) return OfficeApps.Any() ? "office" : null;
            var p = For(e);
            if (p != null) { string mine = Installed(p); if (mine != null) return mine; }
            return OnThePc(e);
        }

        public static bool Has(Eng e) => Find(e) != null;

        // a pack is in when its engine is found; a language pack (a file into tessdata) when that file is there
        public static bool Ready(EnginePack p)
        {
            if (p == null) return false;
            if (p.Kind == PackKind.File && p.Into == "tessdata") return TesseractLanguages().Contains(Path.GetFileNameWithoutExtension(p.Exe), StringComparer.OrdinalIgnoreCase);
            return Has(p.Engine);
        }

        // the packs OCR+ needs for a language setting like "ara+eng" (OCR+ itself, plus Arabic when it's asked for)
        public static List<EnginePack> ForOcr(string lang)
        {
            var list = new List<EnginePack>();
            if (!Has(Eng.Tesseract)) list.Add(Get("ocr"));
            else if (Wants(lang, "eng") && !Ready(OcrEnglish)) list.Add(OcrEnglish);
            if ((lang ?? "").Split('+').Any(l => l.Trim() == "ara") && !Ready(Get("ocr-ara"))) list.Add(Get("ocr-ara"));
            return list.Where(x => x != null).ToList();
        }

        // the pack's program, when the pack is installed (its path is noted at install: installers put it in different places)
        public static string Installed(EnginePack p)
        {
            try
            {
                string note = Path.Combine(Dir(p), "path.txt");
                if (File.Exists(note))
                {
                    string rel = File.ReadAllText(note).Trim();
                    string full = Path.Combine(Dir(p), rel);
                    if (File.Exists(full)) return full;
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return null;
        }

        static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";
        static IEnumerable<string> ProgramDirs()
        {
            foreach (var v in new[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)" })
            {
                string d = Env(v);
                if (d.Length > 0) yield return d;
            }
        }

        static string OnPath(string exe)
        {
            try
            {
                foreach (var d in Env("PATH").Split(';'))
                {
                    if (string.IsNullOrWhiteSpace(d)) continue;
                    string f = Path.Combine(d.Trim().Trim('"'), exe);
                    if (File.Exists(f)) return f;
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return null;
        }

        static string Under(string pattern, string exeRel)
        {
            foreach (var pf in ProgramDirs())
            {
                try
                {
                    if (!Directory.Exists(pf)) continue;
                    foreach (var d in Directory.GetDirectories(pf, pattern).OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        string f = Path.Combine(d, exeRel);
                        if (File.Exists(f)) return f;
                    }
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }
            return null;
        }

        static string FirstFile(params string[] files) => files.FirstOrDefault(f => !string.IsNullOrEmpty(f) && File.Exists(f));

        public static string OnThePc(Eng e)
        {
            string local = Env("LOCALAPPDATA");
            switch (e)
            {
                case Eng.Ffmpeg:   // Pour's copy first: ffmpeg is never downloaded twice
                    return FirstFile(local.Length > 0 ? Path.Combine(local, "Pour", "bin", "ffmpeg.exe") : null) ?? OnPath("ffmpeg.exe");
                case Eng.YtDlp: return FirstFile(local.Length > 0 ? Path.Combine(local, "Pour", "bin", "yt-dlp.exe") : null) ?? OnPath("yt-dlp.exe");   // Pour's copy first, like ffmpeg
                case Eng.SevenZip: return Under("7-Zip", "7z.exe") ?? OnPath("7z.exe");
                case Eng.Soffice: return Under("LibreOffice*", Path.Combine("program", "soffice.exe"));
                case Eng.Pandoc: return FirstFile(local.Length > 0 ? Path.Combine(local, "Pandoc", "pandoc.exe") : null) ?? Under("Pandoc", "pandoc.exe") ?? OnPath("pandoc.exe");
                case Eng.Magick: return Under("ImageMagick*", "magick.exe") ?? OnPath("magick.exe");
                case Eng.Gs:
                    foreach (var pf in ProgramDirs())
                        try { var d = Path.Combine(pf, "gs"); if (Directory.Exists(d)) foreach (var v in Directory.GetDirectories(d).OrderByDescending(x => x)) { var f = Path.Combine(v, "bin", "gswin64c.exe"); if (File.Exists(f)) return f; } } catch (Exception hid) { Log.Hidden(hid); }
                    return OnPath("gswin64c.exe");
                case Eng.Tesseract: return Under("Tesseract-OCR", "tesseract.exe") ?? OnPath("tesseract.exe");
                case Eng.Qpdf: return Under("qpdf*", Path.Combine("bin", "qpdf.exe")) ?? OnPath("qpdf.exe");
            }
            return null;
        }

        // Microsoft Office apps that can save as PDF and other formats (driven hidden through COM)
        public static Func<HashSet<string>> OfficeOverride;
        // asked on every mouse move over the engines, so the registry is only read every half a minute
        static HashSet<string> officeSeen; static DateTime officeAt;
        public static int OfficeReadsForTest;
        public static HashSet<string> OfficeApps
        {
            get
            {
                if (OfficeOverride != null) return OfficeOverride();
                var seen = officeSeen;
                if (seen != null && DateTime.UtcNow - officeAt < TimeSpan.FromSeconds(30)) return new HashSet<string>(seen);
                OfficeReadsForTest++;
                seen = ReadOffice(); officeSeen = seen; officeAt = DateTime.UtcNow;
                return new HashSet<string>(seen);
            }
        }
        static HashSet<string> ReadOffice()
        {
            var set = new HashSet<string>();
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return set;
            foreach (var app in new[] { "Word", "Excel", "PowerPoint" })
                try { using (var k = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(app + ".Application\\CLSID")) if (k != null) set.Add(app); } catch (Exception hid) { Log.Hidden(hid); }
            return set;
        }

        // ------------------------------------------------------------ install and remove
        public static string Install(EnginePack p, Action<string> progress, CancellationToken ct)
        {
            if (!Pinned(p)) return p.Name + " isn't ready in this version of Refill yet (its download hasn't been checked).";
            if (p.Needs != null && Installed(Get(p.Needs)) == null && !(Get(p.Needs).Engine == Eng.SevenZip && OnThePc(Eng.SevenZip) != null)
                && !(p.Kind == PackKind.File && OnThePc(p.Engine) != null))
            {
                string err = Install(Get(p.Needs), progress, ct);
                if (err != null) return err;
            }
            string dir = Dir(p);
            string tmp = Path.Combine(Root, "." + p.Id + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            try
            {
                Directory.CreateDirectory(tmp);
                foreach (var left in Directory.GetDirectories(Root, ".old-*")) try { Directory.Delete(left, true); } catch (Exception hid) { Log.Hidden(hid); }
                string file = Path.Combine(tmp, FileName(p.Url));
                string err = Fetch(p.Url, p.Sha256, file, p.Name, progress, ct);
                if (err != null) return err;
                string outDir = Path.Combine(tmp, "x");
                Directory.CreateDirectory(outDir);
                progress?.Invoke("Unpacking " + p.Name + "…");
                switch (p.Kind)
                {
                    case PackKind.Exe:
                        {
                            File.Move(file, Path.Combine(outDir, p.Exe));
                            return Swap(p, outDir, p.Exe);
                        }
                    case PackKind.File:
                        {
                            string target = p.Into.Length > 0 ? Path.Combine(TesseractDataDir() ?? Path.Combine(dir, p.Into), "") : dir;
                            Directory.CreateDirectory(target);
                            string to = Path.Combine(target, p.Exe);
                            if (File.Exists(to)) File.Delete(to);
                            File.Move(file, to);
                            Directory.CreateDirectory(dir);
                            File.WriteAllText(Path.Combine(dir, "path.txt"), "", new System.Text.UTF8Encoding(false));
                            return null;
                        }
                    case PackKind.Zip:
                        if (!Run("tar.exe", "-xf " + Q(file) + " -C " + Q(outDir), 600000, ct))
                            Run("powershell.exe", UnzipArgs(file, outDir), 600000, ct);
                        break;
                    case PackKind.SevenZipBoot:
                        {
                            string inst = Path.Combine(tmp, FileName(p.Url2));
                            err = Fetch(p.Url2, p.Sha2562, inst, p.Name, progress, ct);
                            if (err != null) return err;
                            Run(file, "x " + Q(inst) + " -o" + Q(outDir) + " -y", 120000, ct);
                            break;
                        }
                    case PackKind.Nsis:
                    case PackKind.SevenZ:
                        {
                            string sz = Find(Eng.SevenZip);
                            if (sz == null) return "Couldn't open the " + p.Name + " download: 7-Zip is missing.";
                            Run(sz, "x " + Q(file) + " -o" + Q(outDir) + " -y", 600000, ct);
                            break;
                        }
                    case PackKind.Msi:
                        // an administrative install only copies the files out (no admin rights, nothing registered with Windows)
                        Run("msiexec.exe", "/a " + Q(file) + " /qn TARGETDIR=" + Q(outDir), 1800000, ct);
                        break;
                }
                ct.ThrowIfCancellationRequested();
                string exe = Directory.EnumerateFiles(outDir, p.Exe, SearchOption.AllDirectories).OrderBy(f => f.Length).FirstOrDefault();
                if (exe == null) return "Couldn't unpack " + p.Name + ".";
                // the whole unpacked folder moves in (programs need their DLLs beside them)
                string failed = Swap(p, outDir, exe.Substring(outDir.Length).TrimStart('\\', '/'));
                return failed ?? (p.Id == "ocr" ? Install(OcrEnglish, progress, ct) : null);
            }
            catch (OperationCanceledException) { return "Stopped."; }
            catch (UnauthorizedAccessException) when (p.Kind == PackKind.File) { return "Tesseract is installed for all users, so Refill can't add a language to it. Add " + p.Name + " from Tesseract's own installer, or remove that copy and let Refill download its own."; }
            catch (Exception ex) { Log.Write("engine install " + p.Id + ": " + ex.Message); return "Couldn't install " + p.Name + ": " + ex.Message; }
            finally { try { Directory.Delete(tmp, true); } catch (Exception hid) { Log.Hidden(hid); } }
        }

        // an install from an older pin: Refill now pins a different download for this pack. A copy installed before pins
        // were recorded counts as current (no way to tell), so nobody is asked to fetch the same file twice.
        public static bool Outdated(EnginePack p)
        {
            try
            {
                if (p == null || p.Kind == PackKind.File || p.Engine == Eng.YtDlp || !Pinned(p) || Installed(p) == null) return false;   // yt-dlp updates itself
                string f = Path.Combine(Dir(p), "pin.txt");
                return File.Exists(f) && !string.Equals(File.ReadAllText(f).Trim(), p.Sha256, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // the new copy in, the old one out, in one step each: a program still running from the old folder keeps it whole
        static string Swap(EnginePack p, string fresh, string exeRel)
        {
            File.WriteAllText(Path.Combine(fresh, "path.txt"), exeRel, new System.Text.UTF8Encoding(false));
            File.WriteAllText(Path.Combine(fresh, "pin.txt"), p.Sha256 ?? "", new System.Text.UTF8Encoding(false));
            Directory.CreateDirectory(Root);
            if (!Aside(p, out string old)) return p.Name + " is in use right now. Try again when nothing is downloading or converting.";
            try { Directory.Move(fresh, Dir(p)); }
            catch { if (old != null) try { Directory.Move(old, Dir(p)); } catch (Exception hid) { Log.Hidden(hid); } throw; }
            if (old != null) try { Directory.Delete(old, true); } catch (Exception hid) { Log.Hidden(hid); }
            return null;
        }

        // the folder under another name. Windows refuses that while a program in it runs, and then nothing has changed
        static bool Aside(EnginePack p, out string old)
        {
            old = null;
            string dir = Dir(p);
            for (int n = 0; Directory.Exists(dir); n++)
            {
                string to = Path.Combine(Root, ".old-" + p.Id + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                try { Directory.Move(dir, to); old = to; return true; }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (n >= 4) { Log.Write("engine " + p.Id + " is in use: " + ex.Message); return false; }
                    Thread.Sleep(400);   // an antivirus looking at it, or a program just ending
                }
            }
            return true;
        }

        // false when it is in use: then it is still there, whole
        public static bool Remove(EnginePack p)
        {
            try
            {
                if (!Aside(p, out string old)) return false;
                if (old != null) Directory.Delete(old, true);
            }
            catch (Exception ex) { Log.Write("engine remove " + p.Id + ": " + ex.Message); }
            return true;
        }

        public static long SizeOnDisk(EnginePack p)
        {
            try { return Directory.Exists(Dir(p)) ? Directory.EnumerateFiles(Dir(p), "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0; }
            catch { return 0; }
        }

        // where Tesseract looks for languages (the pack's tessdata, else a copy on the PC)
        public static string TesseractDataDir()
        {
            string exe = Find(Eng.Tesseract);
            if (exe == null) return null;
            string d = Path.Combine(Path.GetDirectoryName(exe), "tessdata");
            return Directory.Exists(d) ? d : null;
        }

        public static string[] TesseractLanguages()
        {
            string d = TesseractDataDir();
            if (d == null) return new string[0];
            try { return Directory.GetFiles(d, "*.traineddata").Select(Path.GetFileNameWithoutExtension).Where(n => n != "osd").ToArray(); }
            catch { return new string[0]; }
        }

        static string FileName(string url)
        {
            string n = url.Substring(url.LastIndexOf('/') + 1);
            int q = n.IndexOf('?');
            return q >= 0 ? n.Substring(0, q) : n;
        }

        // one argument, as Windows programs take a command line apart: backslashes only count double in front of a quote mark
        public static string Q(string s) => "\"" + System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(s ?? "", "(\\\\*)\"", "$1$1\\\""), @"(\\+)$", "$1$1") + "\"";

        // download to a file and check its hash; a mismatch deletes it
        static string Fetch(string url, string sha, string file, string name, Action<string> progress, CancellationToken ct)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; } catch (Exception hid) { Log.Hidden(hid); }
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "Refill";
            req.Timeout = 30000;
            req.ReadWriteTimeout = 60000;
            req.AllowAutoRedirect = true;
            using (ct.Register(() => { try { req.Abort(); } catch (Exception hid) { Log.Hidden(hid); } }))
            using (var resp = req.GetResponse())
            using (var src = resp.GetResponseStream())
            using (var dst = File.Create(file))
            {
                long total = resp.ContentLength, done = 0;
                var buf = new byte[1 << 16];
                int n, lastPct = -1;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    dst.Write(buf, 0, n);
                    done += n;
                    int pct = total > 0 ? (int)(done * 100 / total) : -1;
                    if (pct != lastPct && progress != null) { lastPct = pct; progress("Downloading " + name + (pct >= 0 ? " " + pct + "%" : "") + "…"); }
                }
            }
            string hash;
            using (var h = SHA256.Create()) using (var f = File.OpenRead(file)) hash = string.Concat(h.ComputeHash(f).Select(b => b.ToString("x2")));
            if (!string.Equals(hash, sha, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(file); } catch (Exception hid) { Log.Hidden(hid); }
                Log.Write("engine " + name + ": hash " + hash + " didn't match");
                return "The " + name + " download didn't match the expected file, so Refill didn't use it.";
            }
            return null;
        }

        // Windows' own unzip through PowerShell, for a PC whose tar can't do it
        internal static string UnzipArgs(string zip, string to) =>
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"Expand-Archive -LiteralPath '" + zip.Replace("'", "''") + "' -DestinationPath '" + to.Replace("'", "''") + "' -Force\"";

        // a tool of Windows by its full path
        internal static string SystemTool(string exe)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || Path.IsPathRooted(exe)) return exe;
            string dir = Environment.SystemDirectory;
            if (exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) dir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (exe.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase)) dir = Path.Combine(dir, "WindowsPowerShell", "v1.0");
            string full = Path.Combine(dir, exe);
            return File.Exists(full) ? full : exe;
        }

        static bool Run(string exe, string args, int ms, CancellationToken ct)
        {
            exe = SystemTool(exe);
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden }))
                {
                    var end = DateTime.UtcNow.AddMilliseconds(ms);
                    while (!p.WaitForExit(250))
                    {
                        if (ct.IsCancellationRequested || DateTime.UtcNow > end) { try { p.Kill(); } catch (Exception hid) { Log.Hidden(hid); } return false; }
                    }
                    return p.ExitCode == 0;
                }
            }
            catch { return false; }
        }
    }
}
