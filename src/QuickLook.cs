using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Refill
{
    // Quick look runs as its own process (Refill.exe --quicklook <list>), so a heavy or broken file can't freeze Refill.
    // It only reads. Rename, Move, Delete and Convert are asked for on its output and done by the Refill window, where
    // Undo, History and the converter are.
    sealed class QuickLookRequest
    {
        public readonly List<(string path, bool canChange)> Files = new List<(string, bool)>();
        public int Index, Parent;
        public bool Compare, Converter;
        public float Scale = 1f;
        public Rectangle Screen;

        public string Pack()
        {
            var sb = new StringBuilder();
            sb.AppendLine("index=" + Index);
            sb.AppendLine("compare=" + (Compare ? 1 : 0));
            sb.AppendLine("converter=" + (Converter ? 1 : 0));
            sb.AppendLine("parent=" + Parent);
            sb.AppendLine("scale=" + Scale.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("screen=" + Screen.X + "," + Screen.Y + "," + Screen.Width + "," + Screen.Height);
            foreach (var (path, can) in Files) sb.AppendLine("file=" + (can ? 1 : 0) + "|" + path);
            return sb.ToString();
        }

        public static QuickLookRequest Unpack(string text)
        {
            var r = new QuickLookRequest();
            foreach (var line in (text ?? "").Split('\n').Select(l => l.TrimEnd('\r')))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq), v = line.Substring(eq + 1);
                if (k == "index") int.TryParse(v, out r.Index);
                else if (k == "parent") int.TryParse(v, out r.Parent);
                else if (k == "compare") r.Compare = v == "1";
                else if (k == "converter") r.Converter = v == "1";
                else if (k == "scale") { if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f > 0.5f && f < 6) r.Scale = f; }
                else if (k == "screen") { var p = v.Split(','); if (p.Length == 4 && p.All(x => int.TryParse(x, out _))) r.Screen = new Rectangle(int.Parse(p[0]), int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3])); }
                else if (k == "file" && v.Length > 2) r.Files.Add((v.Substring(2), v[0] == '1'));
            }
            r.Index = Math.Max(0, Math.Min(r.Index, r.Files.Count - 1));
            return r;
        }
    }

    static class QuickLook
    {
        static Process open;

        // from the window: start the viewer; did(verb, argument, path) arrives on a background thread
        public static void Open(QuickLookRequest req, Action<string, string, string> did)
        {
            try
            {
                Close();
                req.Parent = Process.GetCurrentProcess().Id;
                req.Screen = System.Windows.Forms.Screen.FromPoint(Cursor.Position).WorkingArea;
                string list = Path.Combine(Path.GetTempPath(), "Refill-look-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt");
                File.WriteAllText(list, req.Pack(), new UTF8Encoding(false));
                var psi = new ProcessStartInfo(Application.ExecutablePath, "--quicklook \"" + list + "\"")
                { UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
                var p = Process.Start(psi);
                open = p;
                var reader = new Thread(() =>
                {
                    try
                    {
                        string line;
                        while ((line = p.StandardOutput.ReadLine()) != null)
                        {
                            var f = line.Split('\t');
                            if (f.Length == 4 && f[0] == "act") did(f[1], f[2], f[3]);
                        }
                    }
                    catch (Exception hid) { Log.Hidden(hid); }
                }) { IsBackground = true, Name = "Refill quick look" };
                reader.Start();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        public static void Close()
        {
            var p = open; open = null;
            if (p == null) return;
            try { if (!p.HasExited) p.CloseMainWindow(); } catch (Exception hid) { Log.Hidden(hid); }
        }

        // the viewer process
        public static int Run(string[] args)
        {
            try
            {
                int at = Array.FindIndex(args, a => string.Equals(a, "--quicklook", StringComparison.OrdinalIgnoreCase));
                if (at < 0 || at + 1 >= args.Length || !File.Exists(args[at + 1])) return 1;
                string list = args[at + 1];
                var req = QuickLookRequest.Unpack(File.ReadAllText(list, Encoding.UTF8));
                try { if (Path.GetFileName(list).StartsWith("Refill-look-", StringComparison.Ordinal)) File.Delete(list); } catch (Exception hid) { Log.Hidden(hid); }   // only our own list
                if (req.Files.Count == 0) return 1;

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (o, e) => Log.Crash(e.Exception);
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                FocusRing.Install();
                // the same look as the main window: glass, font, colours and text size
                GlassUi.Allow = Environment.OSVersion.Platform == PlatformID.Win32NT;
                var st = Settings.Load();
                Dress(st);
                if (Environment.OSVersion.Platform == PlatformID.Win32NT) Native.PerMonitorThread();
                var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
                using (var form = new QuickLookForm(req, st.Cv, line => { try { output.WriteLine(line); } catch (Exception hid) { Log.Hidden(hid); } }))
                {
                    Watch(req.Parent, form);
                    Application.Run(form);
                }
                return 0;
            }
            catch (Exception ex) { Log.Crash(ex); return 1; }
        }

        public static void Dress(Settings st)
        {
            st.ToGlass();
            if (GlassUi.Wanted) GlassUi.Start();   // no graphics card for it: the flat look
            if (st.Accent.Length > 0 && Theme.TryHex(st.Accent, out var c)) Theme.SetAccent(c);
            Theme.SetMode(Theme.ParseMode(st.Theme));
            Theme.Zoom = st.Zoom / 100f;
        }

        // Refill closed: the viewer goes too
        static void Watch(int parent, Form form)
        {
            if (parent <= 0) return;
            var t = new Thread(() =>
            {
                try
                {
                    Process.GetProcessById(parent).WaitForExit();
                    form.BeginInvoke((Action)form.Close);
                }
                catch (Exception hid) { Log.Hidden(hid); }
            }) { IsBackground = true };
            t.Start();
        }
    }
}
