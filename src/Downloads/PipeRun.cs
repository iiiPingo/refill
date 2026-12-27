using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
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
}
