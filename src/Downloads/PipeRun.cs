using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Refill
{
    // A hidden program whose output comes through a 1 MB pipe. .NET's own pipe holds a few KB, and 7-Zip then waits on it
    // for most of the time (measured: 2.5 s instead of 0.3 s for 420 MB). It gets those handles and no others of Refill's.
    sealed class PipeRun : IDisposable
    {
        readonly SafeFileHandle process;
        public readonly FileStream Output;

        public PipeRun(string exe, string args)
        {
            var share = new Security { Size = Marshal.SizeOf(typeof(Security)), Inherit = 1 };
            if (!CreatePipe(out var read, out var write, ref share, 1 << 20)) throw new Win32Exception();
            IntPtr list = IntPtr.Zero, handles = IntPtr.Zero; bool listed = false;
            using (write)
            using (var nul = CreateFile("NUL", 0xC0000000, 3, ref share, 3, 0, IntPtr.Zero))
                try
                {
                    if (nul.IsInvalid || !SetHandleInformation(read, 1, 0)) throw new Win32Exception();
                    handles = Marshal.AllocHGlobal(2 * IntPtr.Size);
                    Marshal.WriteIntPtr(handles, 0, write.DangerousGetHandle());
                    Marshal.WriteIntPtr(handles, IntPtr.Size, nul.DangerousGetHandle());
                    IntPtr size = IntPtr.Zero;
                    InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                    list = Marshal.AllocHGlobal(size);
                    if (!(listed = InitializeProcThreadAttributeList(list, 1, 0, ref size))
                        || !UpdateProcThreadAttribute(list, 0, (IntPtr)0x20002, handles, (IntPtr)(2 * IntPtr.Size), IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();
                    var start = new Startup { Flags = 0x100, Input = nul.DangerousGetHandle(), Output = write.DangerousGetHandle(), Error = nul.DangerousGetHandle(), List = list };
                    start.Size = Marshal.SizeOf(typeof(Startup));
                    if (!CreateProcess(exe, new StringBuilder("\"" + exe + "\" " + args), IntPtr.Zero, IntPtr.Zero, true, 0x08080000, IntPtr.Zero, null, ref start, out var made)) throw new Win32Exception();
                    CloseHandle(made.Thread);
                    process = new SafeFileHandle(made.Process, true);
                    Kids.Tie(made.Process);
                    Output = new FileStream(read, FileAccess.Read, 1);
                }
                catch { read.Dispose(); throw; }
                finally
                {
                    if (listed) DeleteProcThreadAttributeList(list);
                    Marshal.FreeHGlobal(list); Marshal.FreeHGlobal(handles);
                }
        }

        public void Kill() => TerminateProcess(process, 1);

        // its exit code, or -1 when it hasn't ended by then
        public int Wait(int ms) => WaitForSingleObject(process, ms) == 0 && GetExitCodeProcess(process, out int code) ? code : -1;

        public void Dispose() { Output.Dispose(); process.Dispose(); }

        // Runs a hidden program on Windows with clean pipes (no .NET StreamWriter UTF-8 BOM on stdin under CP65001).
        // Returns the exit code, -2 on timeout, or -3 when stop() asks to halt.
        public static int Exec(string exe, string args, int timeoutMinutes, Encoding outputEncoding, string stdinUtf8, Func<bool> stop, Action<string> onOut, Action<string> onErr)
        {
            var share = new Security { Size = Marshal.SizeOf(typeof(Security)), Inherit = 1 };
            SafeFileHandle inRead = null, inWrite = null, outRead = null, outWrite = null, errRead = null, errWrite = null, proc = null;
            IntPtr list = IntPtr.Zero, handles = IntPtr.Zero;
            bool listed = false;
            try
            {
                if (!CreatePipe(out outRead, out outWrite, ref share, 65536)) throw new Win32Exception();
                if (!CreatePipe(out errRead, out errWrite, ref share, 65536)) throw new Win32Exception();
                if (stdinUtf8 != null)
                {
                    if (!CreatePipe(out inRead, out inWrite, ref share, 4096)) throw new Win32Exception();
                    if (!SetHandleInformation(inWrite, 1, 0)) throw new Win32Exception();
                }
                else
                {
                    inRead = CreateFile("NUL", 0xC0000000, 3, ref share, 3, 0, IntPtr.Zero);
                    if (inRead.IsInvalid) throw new Win32Exception();
                }
                if (!SetHandleInformation(outRead, 1, 0) || !SetHandleInformation(errRead, 1, 0)) throw new Win32Exception();

                handles = Marshal.AllocHGlobal(3 * IntPtr.Size);
                Marshal.WriteIntPtr(handles, 0, inRead.DangerousGetHandle());
                Marshal.WriteIntPtr(handles, IntPtr.Size, outWrite.DangerousGetHandle());
                Marshal.WriteIntPtr(handles, 2 * IntPtr.Size, errWrite.DangerousGetHandle());
                IntPtr size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                list = Marshal.AllocHGlobal(size);
                if (!(listed = InitializeProcThreadAttributeList(list, 1, 0, ref size))
                    || !UpdateProcThreadAttribute(list, 0, (IntPtr)0x20002, handles, (IntPtr)(3 * IntPtr.Size), IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();

                var start = new Startup { Flags = 0x100, Input = inRead.DangerousGetHandle(), Output = outWrite.DangerousGetHandle(), Error = errWrite.DangerousGetHandle(), List = list };
                start.Size = Marshal.SizeOf(typeof(Startup));
                string app = Path.IsPathRooted(exe) ? exe : null;
                if (!CreateProcess(app, new StringBuilder("\"" + exe + "\" " + args), IntPtr.Zero, IntPtr.Zero, true, 0x08080000, IntPtr.Zero, null, ref start, out var made)) throw new Win32Exception();
                CloseHandle(made.Thread);
                proc = new SafeFileHandle(made.Process, true);
                Kids.Tie(made.Process);

                // Close child-side handles in parent before reading so readers see EOF when child exits
                inRead.Dispose(); inRead = null;
                outWrite.Dispose(); outWrite = null;
                errWrite.Dispose(); errWrite = null;

                if (inWrite != null)
                {
                    try
                    {
                        var bytes = new UTF8Encoding(false).GetBytes(stdinUtf8);
                        using (var fs = new FileStream(inWrite, FileAccess.Write, 256)) { fs.Write(bytes, 0, bytes.Length); fs.Flush(); }
                    }
                    catch (Exception hid) { Log.Hidden(hid); }   // child ended without asking
                    finally { inWrite.Dispose(); inWrite = null; }
                }

                var oRead = outRead; outRead = null;
                var eRead = errRead; errRead = null;
                var enc = outputEncoding ?? Console.OutputEncoding;
                var tOut = Task.Run(() =>
                {
                    try { using (var sr = new StreamReader(new FileStream(oRead, FileAccess.Read, 4096), enc, false)) for (string line; (line = sr.ReadLine()) != null;) onOut(line); }
                    catch (Exception hid) { Log.Hidden(hid); }
                });
                var tErr = Task.Run(() =>
                {
                    try { using (var sr = new StreamReader(new FileStream(eRead, FileAccess.Read, 4096), enc, false)) for (string line; (line = sr.ReadLine()) != null;) onErr(line); }
                    catch (Exception hid) { Log.Hidden(hid); }
                });

                var end = DateTime.UtcNow.AddMinutes(timeoutMinutes);
                while (WaitForSingleObject(proc, 250) != 0)
                {
                    int why = DateTime.UtcNow > end ? -2 : stop != null && stop() ? -3 : 0;
                    if (why == 0) continue;
                    try { TerminateProcess(proc, 1); WaitForSingleObject(proc, 5000); } catch (Exception hid) { Log.Hidden(hid); }
                    try { Task.WaitAll(new[] { tOut, tErr }, 1000); } catch (Exception hid) { Log.Hidden(hid); }
                    return why;
                }
                Task.WaitAll(tOut, tErr);
                return GetExitCodeProcess(proc, out int code) ? code : -1;
            }
            finally
            {
                if (listed) DeleteProcThreadAttributeList(list);
                Marshal.FreeHGlobal(list); Marshal.FreeHGlobal(handles);
                inRead?.Dispose(); inWrite?.Dispose();
                outRead?.Dispose(); outWrite?.Dispose();
                errRead?.Dispose(); errWrite?.Dispose();
                proc?.Dispose();
            }
        }

        [StructLayout(LayoutKind.Sequential)] struct Security { public int Size; public IntPtr Descriptor; public int Inherit; }
        [StructLayout(LayoutKind.Sequential)]
        struct Startup
        {
            public int Size; public IntPtr Reserved, Desktop, Title;
            public int X, Y, XSize, YSize, XChars, YChars, Fill, Flags; public short Show, More; public IntPtr MoreBytes, Input, Output, Error, List;
        }
        [StructLayout(LayoutKind.Sequential)] struct Made { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

        [DllImport("kernel32.dll", SetLastError = true)] static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref Security share, int size);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetHandleInformation(SafeFileHandle h, int mask, int flags);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFile(string name, uint access, uint share, ref Security sec, uint how, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr what, IntPtr value, IntPtr size, IntPtr was, IntPtr got);
        [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateProcess(string exe, StringBuilder line, IntPtr ps, IntPtr ts, bool inherit, uint flags, IntPtr env, string dir, ref Startup start, out Made made);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool TerminateProcess(SafeFileHandle h, int code);
        [DllImport("kernel32.dll")] static extern int WaitForSingleObject(SafeFileHandle h, int ms);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(SafeFileHandle h, out int code);
    }

    // Hidden programs that work for Refill (7-Zip, the converters) end when it does, however it ends: Windows closes the
    // group with the process that holds it. Programs opened for him, aria2 and installers aren't put in it.
    sealed class Kids : IDisposable
    {
        static readonly Lazy<Kids> all = new Lazy<Kids>(() => new Kids());
        public static void Tie(IntPtr process) { try { all.Value.Add(process); } catch (Exception hid) { Log.Hidden(hid); } }

        readonly IntPtr group;
        public Kids()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            group = CreateJobObject(IntPtr.Zero, null);
            var how = new Limits { Flags = 0x2000 };   // KILL_ON_JOB_CLOSE
            if (group != IntPtr.Zero && !SetInformationJobObject(group, 9, ref how, Marshal.SizeOf(typeof(Limits)))) { CloseHandle(group); group = IntPtr.Zero; }
        }
        public bool Add(IntPtr process) => group != IntPtr.Zero && AssignProcessToJobObject(group, process);
        public void Dispose() { if (group != IntPtr.Zero) CloseHandle(group); }

        [StructLayout(LayoutKind.Sequential)]
        struct Limits   // JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public long ProcessTime, JobTime; public uint Flags; public UIntPtr Least, Most; public uint Active; public UIntPtr Affinity; public uint Priority, Schedule;
            public ulong R, W, O, RB, WB, OB; public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr sec, string name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int kind, ref Limits what, int size);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    }
}
