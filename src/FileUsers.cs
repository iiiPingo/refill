using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Refill
{
    // "What's using this file?": asks Windows' Restart Manager, which needs no admin rights. It only reads the list:
    // Refill never closes or ends a program.
    static class FileUsers
    {
        [StructLayout(LayoutKind.Sequential)]
        struct UniqueProcess { public int Id; public uint Low, High; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ProcessInfo
        {
            public UniqueProcess Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
            public int AppType;
            public uint Status, Session;
            [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint session, int flags, StringBuilder key);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint session, uint files, string[] names, uint apps, IntPtr processes, uint services, IntPtr serviceNames);
        [DllImport("rstrtmgr.dll")] static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessInfo[] info, ref uint reasons);
        [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint session);

        // the programs holding a file (or a file in a folder), by name; empty when none or when Windows won't say
        public static List<string> Of(string path)
        {
            var names = new List<string>();
            if (Environment.OSVersion.Platform != PlatformID.Win32NT || string.IsNullOrEmpty(path)) return names;
            try
            {
                string[] files = File.Exists(path) ? new[] { Path.GetFullPath(path) } : Directory.Exists(path) ? FileOps.Tree(path).Take(500).ToArray() : new string[0];
                if (files.Length == 0 || RmStartSession(out uint session, 0, new StringBuilder(64)) != 0) return names;
                try
                {
                    if (RmRegisterResources(session, (uint)files.Length, files, 0, IntPtr.Zero, 0, IntPtr.Zero) != 0) return names;
                    uint needed, count = 0, reasons = 0;
                    int code = RmGetList(session, out needed, ref count, null, ref reasons);
                    if (code != 234 /* more data */ || needed == 0) return names;
                    var info = new ProcessInfo[needed + 4];
                    count = (uint)info.Length;
                    if (RmGetList(session, out needed, ref count, info, ref reasons) != 0) return names;
                    for (int i = 0; i < count; i++)
                    {
                        string n = info[i].AppName;
                        if (string.IsNullOrWhiteSpace(n)) try { n = Process.GetProcessById(info[i].Process.Id).ProcessName; } catch (Exception hid) { Log.Hidden(hid); }
                        if (!string.IsNullOrWhiteSpace(n) && !names.Contains(n)) names.Add(n);
                    }
                }
                finally { RmEndSession(session); }
            }
            catch (Exception ex) { Log.Hidden(ex); }
            return names;
        }

        // "Chrome", "Chrome and Word", "Chrome and 2 more"; null when nothing holds it
        public static string Who(string path) => Words(Of(path));

        public static string Words(List<string> names) =>
            names.Count == 0 ? null : names.Count == 1 ? names[0] : names.Count == 2 ? names[0] + " and " + names[1] : names[0] + " and " + (names.Count - 1) + " more";
    }
}
