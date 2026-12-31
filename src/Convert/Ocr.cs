using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Refill
{
    // Reading text out of pictures. Windows 10 and 11 have their own OCR (Windows.Media.Ocr) in every language pack the PC
    // has, so nothing is downloaded: Refill asks it through a short PowerShell script (WinRT from .NET 4.8 without packages).
    // The optional OCR+ pack (Tesseract) adds languages Windows doesn't have.
    static class Ocr
    {
        public static Func<string, string, OcrPage> Override;   // tests

        // a language as it goes on a command line ("ar-SA", "ara+eng"); anything else counts as none picked
        internal static string LangOk(string lang) => System.Text.RegularExpressions.Regex.IsMatch(lang ?? "", @"^[A-Za-z0-9_][A-Za-z0-9_+-]*$") ? lang : "";

        public static OcrPage Read(string imagePath, Eng engine, string lang, CancellationToken ct)
        {
            if (Override != null) return Override(imagePath, lang);
            lang = LangOk(lang);
            string tmp = Path.Combine(Path.GetTempPath(), "Refill-ocr-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmp);
            try
            {
                // Windows OCR stops at 10000 px a side; it also reads best with text at least ~20 px tall, so small scans go up
                string input = Path.Combine(tmp, "page.png");
                int w, h;
                using (var src = ImageIo.Load(imagePath))
                {
                    w = src.Width; h = src.Height;
                    double k = Math.Max(src.Width, src.Height) > 9000 ? 9000.0 / Math.Max(src.Width, src.Height) : Math.Max(src.Width, src.Height) < 1200 ? 2.0 : 1.0;
                    if (k == 1.0) src.Save(input, System.Drawing.Imaging.ImageFormat.Png);
                    else using (var s = Scale(src, k)) s.Save(input, System.Drawing.Imaging.ImageFormat.Png);
                    var page = engine == Eng.Tesseract ? Tesseract(input, lang, tmp, ct) : Windows(input, lang, tmp, ct);
                    // boxes back in the original picture's pixels
                    if (k != 1.0) foreach (var l in page.Lines) foreach (var wd in l.Words) { wd.X = (float)(wd.X / k); wd.Y = (float)(wd.Y / k); wd.W = (float)(wd.W / k); wd.H = (float)(wd.H / k); }
                    page.Width = w; page.Height = h;
                    return page;
                }
            }
            finally { try { Directory.Delete(tmp, true); } catch (Exception hid) { Log.Hidden(hid); } }
        }

        static Bitmap Scale(Bitmap src, double k)
        {
            int w = Math.Max(1, (int)(src.Width * k)), h = Math.Max(1, (int)(src.Height * k));
            var b = new Bitmap(w, h);
            using (var g = Graphics.FromImage(b)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(src, 0, 0, w, h); }
            return b;
        }

        const string Script = @"param([string]$src, [string]$dst, [string]$lang, [switch]$list)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
$null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime]
$null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics, ContentType = WindowsRuntime]
$null = [Windows.Globalization.Language, Windows.Globalization, ContentType = WindowsRuntime]
$enc = New-Object System.Text.UTF8Encoding($false)
if ($list) {
  $langs = [Windows.Media.Ocr.OcrEngine]::AvailableRecognizerLanguages | ForEach-Object { $_.LanguageTag + [char]9 + $_.DisplayName }
  [IO.File]::WriteAllLines($dst, [string[]]@($langs), $enc); exit 0
}
$asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
function Await($op, [Type]$t) { $task = $asTask.MakeGenericMethod($t).Invoke($null, @($op)); $task.Wait(-1) | Out-Null; $task.Result }
$file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync($src)) ([Windows.Storage.StorageFile])
$stream = Await ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
$dec = Await ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
$bmp = Await ($dec.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
if ($lang) { $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage((New-Object Windows.Globalization.Language($lang))) }
else { $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages() }
if ($null -eq $engine) { [IO.File]::WriteAllText($dst, 'NOLANG', $enc); exit 3 }
$res = Await ($engine.RecognizeAsync($bmp)) ([Windows.Media.Ocr.OcrResult])
$rows = New-Object System.Collections.Generic.List[string]
foreach ($line in $res.Lines) {
  $rows.Add('L')
  foreach ($w in $line.Words) { $r = $w.BoundingRect; $rows.Add('W' + [char]9 + [int]$r.X + [char]9 + [int]$r.Y + [char]9 + [int]$r.Width + [char]9 + [int]$r.Height + [char]9 + $w.Text) }
}
[IO.File]::WriteAllLines($dst, $rows.ToArray(), $enc)
$stream.Dispose()
";

        static string ScriptFile(string dir)
        {
            string p = Path.Combine(dir, "ocr.ps1");
            // PowerShell 5.1 reads a script without a BOM as the PC's code page; the script itself is plain ASCII so that's fine
            File.WriteAllText(p, Script, new UTF8Encoding(false));
            return p;
        }

        static OcrPage Windows(string input, string lang, string tmp, CancellationToken ct)
        {
            string outFile = Path.Combine(tmp, "words.tsv");
            string args = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + EnginePacks.Q(ScriptFile(tmp)) + " -src " + EnginePacks.Q(input) + " -dst " + EnginePacks.Q(outFile) + (string.IsNullOrWhiteSpace(lang) ? "" : " -lang " + lang);
            var r = Proc.Run("powershell.exe", args, ct, null, 300000);
            string text = File.Exists(outFile) ? File.ReadAllText(outFile, Encoding.UTF8) : "";
            if (text.StartsWith("NOLANG"))
                throw new ConvertError(string.IsNullOrWhiteSpace(lang)
                    ? "Windows has no OCR for your languages. Add a language with OCR in Settings > Time & language > Language."
                    : "Windows has no OCR for " + lang + " yet. Add it in Settings > Time & language > Language, or use OCR+.");
            if (r.Exit != 0 && text.Length == 0)
            {
                Log.Write("windows ocr: " + r.Err);
                throw new ConvertError("Windows OCR didn't work on this picture.");
            }
            var page = new OcrPage();
            OcrLine cur = null;
            foreach (var row in text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                if (row == "L") { cur = new OcrLine(); page.Lines.Add(cur); continue; }
                if (!row.StartsWith("W\t") || cur == null) continue;
                var f = row.Split(new[] { '\t' }, 6);
                if (f.Length < 6) continue;
                cur.Words.Add(new OcrWord { X = N(f[1]), Y = N(f[2]), W = N(f[3]), H = N(f[4]), Text = f[5] });
            }
            return page;
        }

        static float N(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

        static OcrPage Tesseract(string input, string lang, string tmp, CancellationToken ct)
        {
            string exe = EnginePacks.Find(Eng.Tesseract);
            if (exe == null) throw new ConvertError("OCR+ isn't installed.");
            string l = string.IsNullOrWhiteSpace(lang) ? "eng" : lang;
            EnginePacks.RepairOcr(l, ct);
            string data = EnginePacks.TesseractDataDir();
            string args = EnginePacks.Q(input) + " " + EnginePacks.Q(Path.Combine(tmp, "out")) + " -l " + l + (data != null ? " --tessdata-dir " + EnginePacks.Q(data) : "") + " tsv";
            var r = Proc.Run(exe, args, ct, null, 600000);
            string tsv = Path.Combine(tmp, "out.tsv");
            if (!File.Exists(tsv)) { Log.Write("tesseract: " + r.Err); throw new ConvertError("OCR+ couldn't read this picture."); }
            var page = new OcrPage();
            var byLine = new Dictionary<string, OcrLine>();
            foreach (var row in File.ReadAllLines(tsv, Encoding.UTF8).Skip(1))
            {
                var f = row.Split('\t');
                if (f.Length < 12 || f[0] != "5" || string.IsNullOrWhiteSpace(f[11])) continue;
                string key = f[1] + "." + f[2] + "." + f[3] + "." + f[4];
                if (!byLine.TryGetValue(key, out var line)) { line = new OcrLine(); byLine[key] = line; page.Lines.Add(line); }
                line.Words.Add(new OcrWord { X = N(f[6]), Y = N(f[7]), W = N(f[8]), H = N(f[9]), Text = f[11] });
            }
            return page;
        }

        // the OCR languages Windows has on this PC: "en-US\tEnglish (United States)". Asked once, only when Settings opens the list.
        static List<KeyValuePair<string, string>> langs;
        public static List<KeyValuePair<string, string>> WindowsLanguages()
        {
            if (langs != null) return langs;
            var list = new List<KeyValuePair<string, string>>();
            string tmp = Path.Combine(Path.GetTempPath(), "Refill-ocr-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(tmp);
                string outFile = Path.Combine(tmp, "langs.txt");
                Proc.Run("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + EnginePacks.Q(ScriptFile(tmp)) + " -list -dst " + EnginePacks.Q(outFile), CancellationToken.None, null, 60000);
                if (File.Exists(outFile))
                    foreach (var row in File.ReadAllLines(outFile, Encoding.UTF8))
                    {
                        int t = row.IndexOf('\t');
                        if (t > 0) list.Add(new KeyValuePair<string, string>(row.Substring(0, t), row.Substring(t + 1)));
                    }
            }
            catch (Exception ex) { Log.Write("ocr languages: " + ex.Message); }
            finally { try { Directory.Delete(tmp, true); } catch (Exception hid) { Log.Hidden(hid); } }
            return langs = list;
        }
    }
}
