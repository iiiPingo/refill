using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Refill
{
    // Unpacks a finished zip / 7z / rar next to itself. Uses 7-Zip when it's installed (it reads everything), else the
    // tar.exe that comes with Windows 10 / 11 (zip, 7z and most rar). The archive itself stays; the files go in a new folder
    // named after it (or the archive's own single top folder). Nothing is unpacked outside that folder.
    static class Unpack
    {
        public const string TempPrefix = "~refill-unpack-";

        static readonly Regex LaterPart = new Regex(@"\.(part0*([2-9]\d*|1\d+)\.rar|r\d\d|(7z|zip)\.0*([2-9]\d*|1\d+)|z\d\d)$", RegexOptions.IgnoreCase);
        static readonly Regex FirstPart = new Regex(@"(\.part0*1\.rar|\.(7z|zip)\.0*1)$", RegexOptions.IgnoreCase);

        // the file a download should be unpacked from (later parts of a split archive are opened through their first part)
        public static bool IsArchive(string path)
        {
            string n = Path.GetFileName(path ?? "");
            if (n.Length == 0 || LaterPart.IsMatch(n)) return false;
            if (FirstPart.IsMatch(n)) return true;
            string e = Path.GetExtension(n).ToLowerInvariant();
            return e == ".zip" || e == ".7z" || e == ".rar";
        }

        // "Show S01.part1.rar" -> "Show S01"
        public static string BaseName(string path)
        {
            string n = Path.GetFileName(path ?? "");
            n = FirstPart.IsMatch(n) ? FirstPart.Replace(n, "") : Path.GetFileNameWithoutExtension(n);
            n = Downloads.CleanName(n);
            return n.Length > 0 ? n : "Unpacked";
        }

        // the program that unpacks: REFILL_UNPACK (tests), 7-Zip, then Windows' own tar.exe
        public static string Tool()
        {
            string env = Environment.GetEnvironmentVariable("REFILL_UNPACK");
            if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
            foreach (var root in new[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)") })
            {
                if (string.IsNullOrEmpty(root)) continue;
                string z = Path.Combine(root, "7-Zip", "7z.exe");
                if (File.Exists(z)) return z;
            }
            // 7-Zip put somewhere else: its installer writes where in the registry (both views)
            foreach (var view in new[] { Microsoft.Win32.RegistryView.Registry64, Microsoft.Win32.RegistryView.Registry32 })
                try
                {
                    using (var hk = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, view))
                    using (var k = hk.OpenSubKey(@"SOFTWARE\7-Zip"))
                    {
                        string dir = k?.GetValue("Path64") as string ?? k?.GetValue("Path") as string;
                        if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "7z.exe"))) return Path.Combine(dir, "7z.exe");
                    }
                }
                catch (Exception hid) { Log.Hidden(hid); }
            string win = Environment.GetEnvironmentVariable("SystemRoot");
            if (!string.IsNullOrEmpty(win) && File.Exists(Path.Combine(win, "System32", "tar.exe"))) return Path.Combine(win, "System32", "tar.exe");
            foreach (var p in new[] { "/usr/bin/7z", "/usr/bin/bsdtar" }) if (File.Exists(p)) return p;
            return null;
        }

        static bool IsSevenZip(string tool) => Path.GetFileNameWithoutExtension(tool).StartsWith("7z", StringComparison.OrdinalIgnoreCase);

        static string Q(string s) => "\"" + s.Replace("\"", "") + "\"";

        // unpacks it; returns the new folder, or null with the reason in plain words
        public static string Run(string archive, out string error, int timeoutMinutes = 60)
        {
            error = null;
            if (!File.Exists(archive)) { error = "the file isn't there any more"; return null; }
            string tool = Tool();
            if (tool == null) { error = "nothing on this PC can unpack it (install 7-Zip)"; return null; }
            string dir = Path.GetDirectoryName(Paths.Full(archive));
            string tmp = Path.Combine(dir, TempPrefix + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(tmp);
                string output;
                int code;
                if (IsSevenZip(tool))
                    // -p with a made-up password: a locked archive fails right away instead of asking
                    code = Exec(tool, "x -y -bd -bb0 -prefill-no-password -o" + Q(tmp) + " " + Q(archive), timeoutMinutes, out output);
                else
                {
                    code = Exec(tool, "-x -f " + Q(archive) + " -C " + Q(tmp) + " --passphrase refill-no-password", timeoutMinutes, out output);
                    if (code != 0 && Regex.IsMatch(output, "passphrase", RegexOptions.IgnoreCase) && Regex.IsMatch(output, "not supported|unrecognized|unknown|usage", RegexOptions.IgnoreCase))
                        code = Exec(tool, "-x -f " + Q(archive) + " -C " + Q(tmp), timeoutMinutes, out output);
                }
                if (code != 0)
                {
                    error = code == -2 ? "it took too long"
                        : Regex.IsMatch(output, "password|passphrase|encrypted", RegexOptions.IgnoreCase) ? "it needs a password"
                        : Regex.IsMatch(output, "space|ENOSPC", RegexOptions.IgnoreCase) ? "not enough disk space"
                        : Regex.IsMatch(output, @"volume|part\d|missing|unexpected end|truncated", RegexOptions.IgnoreCase) ? "a part is missing or it isn't complete"
                        : "it looks broken or the format isn't supported";
                    return null;
                }
                var entries = Directory.GetFileSystemEntries(tmp);
                if (entries.Length == 0) { error = "it was empty"; return null; }
                string target;
                if (entries.Length == 1 && Directory.Exists(entries[0]))
                {
                    // the archive holds one folder: use that folder rather than a folder inside a folder
                    target = Unique(dir, Path.GetFileName(entries[0]));
                    Directory.Move(entries[0], target);
                }
                else
                {
                    target = Unique(dir, BaseName(archive));
                    Directory.Move(tmp, target);
                }
                return target;
            }
            catch (Exception ex) { error = ex.Message; return null; }
            finally { try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch (Exception hid) { Log.Hidden(hid); } }
        }

        // "Name", "Name (2)", "Name (3)"... never an existing file or folder
        public static string Unique(string dir, string name)
        {
            string p = Path.Combine(dir, name);
            for (int i = 2; File.Exists(p) || Directory.Exists(p); i++) p = Path.Combine(dir, name + " (" + i + ")");
            return p;
        }

        // "What's inside" (power-up): the files in an archive without unpacking it. Size is -1 when the tool doesn't say.
        public static List<(string name, long size)> Peek(string archive, out string error)
        {
            error = null;
            var list = new List<(string, long)>();
            string tool = Tool();
            if (tool == null) { error = "Windows' unpacker (tar.exe) isn't there, and 7-Zip isn't installed."; return list; }
            if (!File.Exists(archive)) { error = "The archive isn't there any more."; return list; }
            bool seven = IsSevenZip(tool);
            // a made-up password: an archive with locked names fails right away instead of waiting for one
            int code = Exec(tool, seven ? "l -ba -slt -prefill-no-password -- " + Q(archive) : "-tf " + Q(archive), 2, out string output);
            if (code != 0)
            {
                error = code == -2 ? "Listing it took too long."
                    : Regex.IsMatch(output, "password|passphrase|encrypted", RegexOptions.IgnoreCase) ? "It's locked with a password, so Refill can't see inside."
                    : !seven && Path.GetExtension(archive).Equals(".rar", StringComparison.OrdinalIgnoreCase) ? "Windows' own unpacker can't read this kind of RAR. Installing 7-Zip lets Refill look inside."
                    : "Couldn't read it. It may be damaged or need a password.";
                return list;
            }
            if (seven)
            {
                string name = null; long size = -1; bool folder = false;
                void Flush() { if (name != null && !folder) list.Add((name.Replace('\\', '/'), size)); name = null; size = -1; folder = false; }
                foreach (var raw in output.Split('\n'))
                {
                    string line = raw.TrimEnd('\r');
                    if (line.StartsWith("Path = ")) { Flush(); name = line.Substring(7); }
                    else if (line.StartsWith("Size = ")) long.TryParse(line.Substring(7), out size);
                    else if (line.StartsWith("Folder = +") || line.StartsWith("Attributes = D")) folder = true;
                }
                Flush();
            }
            else
                foreach (var raw in output.Split('\n'))
                {
                    string line = raw.TrimEnd('\r');
                    if (line.Length == 0 || line.EndsWith("/") || line.StartsWith("tar:") || line.StartsWith("bsdtar:")) continue;
                    list.Add((line, -1));
                }
            return list;
        }

        // a few lines for a message box: the first files, how many more, the total
        public static string PeekText(List<(string name, long size)> files, int show = 12)
        {
            if (files.Count == 0) return "It's empty.";
            var sb = new StringBuilder();
            foreach (var f in files.Take(show)) sb.AppendLine(f.name + (f.size >= 0 ? "  (" + Fmt.Bytes(f.size) + ")" : ""));
            if (files.Count > show) sb.AppendLine("and " + (files.Count - show) + " more");
            long total = files.Where(x => x.size > 0).Sum(x => x.size);
            sb.Append(files.Count + (files.Count == 1 ? " file" : " files") + (total > 0 ? ", " + Fmt.Bytes(total) + " unpacked" : "") + ".");
            return sb.ToString();
        }

        // runs it hidden with nothing to type into; -2 = timed out (killed)
        static int Exec(string exe, string args, int timeoutMinutes, out string output)
        {
            var sb = new StringBuilder();
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true, WindowStyle = ProcessWindowStyle.Hidden,
            };
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (o, e) => { if (e.Data != null) lock (sb) if (sb.Length < 20000) sb.AppendLine(e.Data); };
                p.ErrorDataReceived += (o, e) => { if (e.Data != null) lock (sb) if (sb.Length < 20000) sb.AppendLine(e.Data); };
                p.Start();
                try { p.StandardInput.Close(); } catch (Exception hid) { Log.Hidden(hid); }
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMinutes * 60 * 1000))
                {
                    try { p.Kill(); } catch (Exception hid) { Log.Hidden(hid); }
                    lock (sb) output = sb.ToString();
                    return -2;
                }
                p.WaitForExit();
                lock (sb) output = sb.ToString();
                return p.ExitCode;
            }
        }
    }
}
