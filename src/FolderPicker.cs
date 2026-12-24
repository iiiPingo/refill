using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Refill
{
    // The modern Windows folder picker (IFileOpenDialog with FOS_PICKFOLDERS), not the old tree-view FolderBrowserDialog.
    static class FolderPicker
    {
        public static string Pick(IWin32Window owner, string title, string start)
        {
            IFileOpenDialog dlg = null;
            try
            {
                dlg = (IFileOpenDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")));
                dlg.GetOptions(out uint opt);
                dlg.SetOptions(opt | 0x20 | 0x40 | 0x800);   // PICKFOLDERS, FORCEFILESYSTEM, PATHMUSTEXIST
                dlg.SetTitle(title);
                if (!string.IsNullOrEmpty(start) && System.IO.Directory.Exists(start))
                {
                    var iid = typeof(IShellItem).GUID;
                    if (SHCreateItemFromParsingName(start, IntPtr.Zero, ref iid, out IShellItem si) == 0) { dlg.SetFolder(si); Marshal.ReleaseComObject(si); }
                }
                dlg.SetFileName("");   // not the name picked last time: with that left in the box, Select gives the old folder back instead of the one he is standing in
                if (dlg.Show(owner?.Handle ?? IntPtr.Zero) != 0) return null;   // cancelled
                dlg.GetResult(out IShellItem item);
                item.GetDisplayName(0x80058000, out IntPtr p);                  // SIGDN_FILESYSPATH
                try { return Marshal.PtrToStringUni(p); }
                finally { Marshal.FreeCoTaskMem(p); Marshal.ReleaseComObject(item); }
            }
            catch (Exception ex) { Log.Crash(ex); return null; }
            finally { if (dlg != null) Marshal.ReleaseComObject(dlg); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid riid, out IShellItem item);
    }

    [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOpenDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes();
        void SetFileTypeIndex();
        void GetFileTypeIndex();
        void Advise();
        void Unadvise();
        void SetOptions(uint fos);
        void GetOptions(out uint fos);
        void SetDefaultFolder(IShellItem si);
        void SetFolder(IShellItem si);
        void GetFolder();
        void GetCurrentSelection();
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetResult(out IShellItem si);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItem
    {
        void BindToHandler();
        void GetParent();
        void GetDisplayName(uint sigdn, out IntPtr name);
        void GetAttributes();
        void Compare();
    }
}
