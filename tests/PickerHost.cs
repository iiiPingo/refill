using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Refill;

// The made-up "other program" for the file picker bar: one real Windows file window over a made-up folder, in a process of its own.
//   RefillTests --picker-host <open|many|save|folder|oldopen|oldsave|message|stuck> <start folder> <state file> [types] [typed name]
// The state file always holds what that window has now: "folder <path>", then "result <path>" or "closed".
//   RefillTests --picker-probe <folder>   lists what is inside each of those windows
static partial class Test
{
    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] class OpenDialogCo { }
    [ComImport, Guid("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B")] class SaveDialogCo { }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct FileSpec { public string Name, Spec; }
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IItem
    {
        void BindToHandler(IntPtr a, ref Guid b, ref Guid c, out IntPtr d); void GetParent(out IItem p);
        void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }
    [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes(uint n, [MarshalAs(UnmanagedType.LPArray)] FileSpec[] types); void SetFileTypeIndex(uint i); void GetFileTypeIndex(out uint i);
        void Advise(IntPtr a, out uint b); void Unadvise(uint a);
        void SetOptions(uint o); void GetOptions(out uint o);
        void SetDefaultFolder(IItem i); void SetFolder(IItem i); void GetFolder(out IItem i); void GetCurrentSelection(out IItem i);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string n); void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string n);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string n); void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string n); void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string n);
        void GetResult(out IItem i);
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)] static extern void SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid iid, out IItem item);

    static int PickerHost(string kind, string dir, string state, string types, string name)
    {
        void Say(string line) { for (int i = 0; i < 20; i++) try { File.WriteAllText(state, line, new UTF8Encoding(false)); return; } catch (IOException) { System.Threading.Thread.Sleep(5); } }
        Application.EnableVisualStyles();
        try
        {
            if (kind == "message") { MessageBox.Show("A made-up question", "Open", MessageBoxButtons.OKCancel); Say("closed"); return 0; }
            if (kind == "oldopen" || kind == "oldsave")
            {
                FileDialog d = kind == "oldopen" ? new OpenFileDialog() : (FileDialog)new SaveFileDialog();
                d.AutoUpgradeEnabled = false; d.InitialDirectory = dir; d.FileName = name; d.Filter = types.Length > 0 ? types + "|" + types : "All files|*.*";
                Say(d.ShowDialog() == DialogResult.OK ? "result " + d.FileName : "closed"); return 0;
            }
            var w = (IDialog)(kind == "save" ? (object)new SaveDialogCo() : new OpenDialogCo());
            w.GetOptions(out uint o);
            o |= 0x02000000 | 0x40;                      // FOS_DONTADDTORECENT, FOS_FORCEFILESYSTEM
            if (kind == "folder") o |= 0x20;             // FOS_PICKFOLDERS
            if (kind == "many") o |= 0x200;              // FOS_ALLOWMULTISELECT
            w.SetOptions(o);
            if (kind != "folder") w.SetFileTypes(1, new[] { types.Length > 0 ? new FileSpec { Name = "Made-up kinds", Spec = types } : new FileSpec { Name = "All files", Spec = "*.*" } });
            var iid = typeof(IItem).GUID; SHCreateItemFromParsingName(dir, IntPtr.Zero, ref iid, out var start); w.SetFolder(start);
            if (name.Length > 0) w.SetFileName(name);
            string last = null;
            var t = new Timer { Interval = 40 };
            t.Tick += (s, e) =>
            {
                try { w.GetFolder(out var f); f.GetDisplayName(0x80058000, out string p); if (p != last) Say("folder " + (last = p)); } catch { }
                if (kind == "stuck" && last != null) { t.Stop(); System.Threading.Thread.Sleep(6000); }
            };
            t.Start();
            int hr = w.Show(IntPtr.Zero);
            t.Stop();
            if (hr != 0) { Say("closed"); return 0; }
            w.GetResult(out var got); got.GetDisplayName(0x80058000, out string path); Say("result " + path);
            return 0;
        }
        catch (Exception ex) { Say("broke " + ex); return 1; }
    }

    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, Native.EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
    static string PickClass(IntPtr h) { var b = new StringBuilder(80); Native.GetClassName(h, b, 80); return b.ToString(); }

    static Process PickerStart(string kind, string dir, string state, string types = "", string name = "")
        => Process.Start(new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location, "--picker-host " + string.Join(" ", new[] { kind, dir, state, types, name }.Select(EnginePacks.Q))) { UseShellExecute = false });
    static IntPtr PickerWindow(Process p, int ms = 8000)
    {
        for (var w = Stopwatch.StartNew(); w.ElapsedMilliseconds < ms && !p.HasExited; System.Threading.Thread.Sleep(30))
        {
            IntPtr found = IntPtr.Zero;
            Native.EnumWindows((h, l) => { Native.GetWindowThreadProcessId(h, out uint pid); if (pid != p.Id || !Native.IsWindowVisible(h) || PickClass(h) != "#32770") return true; found = h; return false; }, IntPtr.Zero);
            if (found != IntPtr.Zero) return found;
        }
        return IntPtr.Zero;
    }

    static int PickerProbe(string dir)
    {
        Directory.CreateDirectory(Path.Combine(dir, "Sub"));
        foreach (var kind in new[] { "open", "many", "save", "folder", "oldopen", "oldsave", "message" })
        {
            string state = Path.Combine(dir, kind + ".state");
            using (var p = PickerStart(kind, dir, state, kind.StartsWith("old") ? "*.txt" : "*.jpg;*.png", kind.Contains("save") ? "typed.txt" : ""))
            {
                var h = PickerWindow(p); System.Threading.Thread.Sleep(1200);
                Console.WriteLine("== " + kind + " " + PickClass(h));
                EnumChildWindows(h, (c, l) =>
                {
                    int depth = 0; for (var q = GetParent(c); q != h && q != IntPtr.Zero && depth < 12; q = GetParent(q)) depth++;
                    var text = new StringBuilder(200); SendMessageTimeout(c, 0xD, (IntPtr)200, text, 2, 300, out _);
                    Console.WriteLine(new string(' ', 2 + depth * 2) + PickClass(c) + " id=" + GetDlgCtrlID(c) + (Native.IsWindowVisible(c) ? "" : " hidden") + (Native.IsWindowEnabled(c) ? "" : " disabled") + " '" + text + "'");
                    return true;
                }, IntPtr.Zero);
                try { p.Kill(); p.WaitForExit(3000); } catch { }
            }
        }
        return 0;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, int m, IntPtr w, StringBuilder l, int flags, int ms, out IntPtr r);
}
