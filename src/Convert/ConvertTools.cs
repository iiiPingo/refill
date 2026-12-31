using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Refill
{
    // The PDF tools menu: join, split, turn, add or remove a password (qpdf), and pictures into one PDF (built in).
    static class PdfTools
    {
        static string Q(string s) => EnginePacks.Q(s);

        // written under an unfinished name and renamed when it is whole: Refill ending halfway leaves no cut off PDF that looks done
        internal static string Whole(string output, Action<string> write)
        {
            string part = output + Mover.PartialSuffix;
            try
            {
                write(part);
                if (File.Exists(output)) File.Delete(output);
                File.Move(part, output);
                return output;
            }
            catch { try { File.Delete(part); } catch (Exception hid) { Log.Hidden(hid); } throw; }
        }

        public static string Run(string tool, string[] files, string password, CancellationToken ct)
        {
            if (files == null || files.Length == 0) throw new ConvertError("Pick a file first.");
            string first = files[0], dir = Path.GetDirectoryName(first), name = Path.GetFileNameWithoutExtension(first);
            if (tool == "images") return Pictures(files, Converter.Unique(Path.Combine(dir, name), ".pdf"));

            string qpdf = EnginePacks.Find(Eng.Qpdf) ?? throw new ConvertError("The PDF tools engine isn't installed yet.");
            string output;
            var args = new List<string>();
            switch (tool)
            {
                case "merge":
                    if (files.Length < 2) throw new ConvertError("Pick two or more PDFs to join.");
                    output = Converter.Unique(Path.Combine(dir, name + " (joined)"), ".pdf");
                    args.Add("--empty"); args.Add("--pages"); args.AddRange(files); args.Add("--"); args.Add(output);
                    break;
                case "split":
                    string folder = Converter.Unique(Path.Combine(dir, name + " (pages)"), "");
                    Directory.CreateDirectory(folder);
                    args.Add(first); args.Add("--split-pages"); args.Add(Path.Combine(folder, name.Replace("%d", "% d") + ".pdf"));   // %d is where qpdf puts the page number
                    string af1 = null;
                    try { Check(Proc.Run(qpdf, ArgFile(args, out af1), ct), af1, null); }
                    catch
                    {
                        try { if (af1 != null) File.Delete(af1); Directory.Delete(folder, true); } catch (Exception hid) { Log.Hidden(hid); }
                        throw;
                    }
                    return folder;
                case "rotate": case "rotate-left": case "rotate-180":
                    output = Converter.Unique(Path.Combine(dir, name + " (turned)"), ".pdf");
                    args.Add(first); args.Add(tool == "rotate-left" ? "--rotate=-90" : tool == "rotate-180" ? "--rotate=+180" : "--rotate=+90"); args.Add(output);
                    break;
                case "lock":
                    if (string.IsNullOrEmpty(password)) throw new ConvertError("Type a password first.");
                    output = Converter.Unique(Path.Combine(dir, name + " (locked)"), ".pdf");
                    // the same password opens it and lets it be changed: one thing to remember
                    args.Add(first); args.Add("--encrypt"); args.Add(password); args.Add(password); args.Add("256"); args.Add("--"); args.Add(output);
                    break;
                case "unlock":
                    output = Converter.Unique(Path.Combine(dir, name + " (unlocked)"), ".pdf");
                    args.Add("--password=" + (password ?? "")); args.Add("--decrypt"); args.Add(first); args.Add(output);
                    break;
                default: throw new ConvertError("Refill doesn't know that tool.");
            }
            // arguments go through a file so a password never shows in the process list
            return Whole(output, part =>
            {
                args[args.Count - 1] = part;   // every tool above names its output last
                string at = ArgFile(args, out string af);
                Proc.Result r;
                try { r = Proc.Run(qpdf, at, ct); }
                finally { try { File.Delete(af); } catch (Exception hid) { Log.Hidden(hid); } }   // it holds the password: gone even when the job is stopped
                Check(r, af, part);
            });
        }

        // qpdf reads @file as one argument per line
        static string ArgFile(List<string> args, out string file)
        {
            file = Path.Combine(Path.GetTempPath(), "Refill-qpdf-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(file, string.Join("\n", args) + "\n", new UTF8Encoding(false));
            return "@" + Q(file);
        }

        static void Check(Proc.Result r, string argFile, string output)
        {
            try { File.Delete(argFile); } catch (Exception hid) { Log.Hidden(hid); }
            // 0 = fine, 3 = fine with warnings
            if (r.Exit == 0 || r.Exit == 3) return;
            if (output != null) try { File.Delete(output); } catch (Exception hid) { Log.Hidden(hid); }
            string err = (r.Err ?? "").Trim();
            if (err.IndexOf("invalid password", StringComparison.OrdinalIgnoreCase) >= 0) throw new ConvertError("That password isn't right.");
            if (err.IndexOf("not encrypted", StringComparison.OrdinalIgnoreCase) >= 0) throw new ConvertError("That PDF has no password.");
            string last = err.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
            throw new ConvertError("That didn't work" + (last != null ? ": " + last : "."));
        }

        public static string Pictures(IEnumerable<string> files, string output)
        {
            return Whole(output, part =>
            {
                using (var fs = File.Create(part))
                using (var pdf = new PdfWriter(fs))
                    foreach (var f in files) Converter.AddPicturePage(pdf, f, null);
            });
        }
    }

    // one photo of a page and where its corners are (in the photo's own upright pixels)
    sealed class ScanPage
    {
        public string File;
        public PointF[] Corners;
    }

    // Straightens each photo, cleans it up, reads its text if asked, and writes one PDF.
    static class ScanWriter
    {
        public static string Write(IList<ScanPage> pages, ScanMode mode, bool ocr, ConvertOptions opt, string output, Action<double, string> progress, CancellationToken ct)
        {
            string note = null;
            string tmp = Path.Combine(Path.GetTempPath(), "Refill-scan-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmp);
            try
            {
                PdfTools.Whole(output, part =>
                {
                    using (var fs = File.Create(part))
                    using (var pdf = new PdfWriter(fs))
                    for (int i = 0; i < pages.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        progress?.Invoke((double)i / pages.Count, "Page " + (i + 1) + " of " + pages.Count);
                        byte[] jpeg; int w, h; OcrPage text = null;
                        using (var photo = ImageIo.Load(pages[i].File))
                        {
                            var q = pages[i].Corners ?? Scan.FindCorners(photo);
                            using (var flat = Scan.Warp(photo, q))
                            using (var clean = Scan.Clean(flat, mode))
                            {
                                w = clean.Width; h = clean.Height;
                                jpeg = ImageIo.JpegBytes(clean, mode == ScanMode.BlackWhite ? 70 : opt.JpgQuality);
                                if (ocr)
                                {
                                    string png = Path.Combine(tmp, i + ".png");
                                    clean.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                                    try
                                    {
                                        var eng = opt.UseTesseract && EnginePacks.Has(Eng.Tesseract) ? Eng.Tesseract : Eng.WinOcr;
                                        text = Ocr.Read(png, eng, opt.OcrLang, ct);
                                    }
                                    catch (OperationCanceledException) { throw; }
                                    catch (ConvertError ex) { note = ex.Message; }
                                    catch (Exception ex) { Log.Crash(ex); note = "The text couldn't be read."; }
                                    try { File.Delete(png); } catch (Exception hid) { Log.Hidden(hid); }
                                }
                            }
                        }
                        PdfWriter.PageSize(w, h, out double pw, out double ph);
                        pdf.AddPage(jpeg, w, h, pw, ph, text, Converter.JpegIsGrey(jpeg));
                    }
                });
                progress?.Invoke(1, "Done");
                return note;
            }
            finally { try { Directory.Delete(tmp, true); } catch (Exception hid) { Log.Hidden(hid); } }
        }
    }
}
