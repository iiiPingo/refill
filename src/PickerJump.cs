using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Refill
{
    enum PickerKind { None, Open, Save, Folder }

    // The file picker bar, the parts that need no window: what kind of file window it is, which files fit it, where the bar goes
    static class PickerRules
    {
        public const int LongestPath = 259, LongestName = 18;

        // From the class and control id of everything inside a #32770 window. The new style has the name box at a place of its own
        // for each kind: Open 1148, Save 1001, Pick a folder 1152. The old style has the same box for Open and Save, so it counts as Save:
        // when it can't be told, no file is ever put in. A message box has none of these.
        public static PickerKind KindOf(IEnumerable<(string cls, int id)> inside)
        {
            var all = inside.ToList();
            int Count(string cls, int id) => all.Count(x => x.id == id && x.cls == cls);
            bool Any(string cls) => all.Any(x => x.cls == cls);
            if (Count("Button", 1) != 1 || Count("Button", 2) != 1) return PickerKind.None;
            int open = Count("Edit", 1148), save = Count("Edit", 1001), folder = Count("Edit", 1152);
            if (Any("DUIViewWndClassName") && Any("DirectUIHWND"))
            {
                if (save == 1) return PickerKind.Save;
                if (save > 1) return PickerKind.None;
                if (open == 1 && folder == 0) return Count("ComboBoxEx32", 1148) == 1 ? PickerKind.Open : PickerKind.None;
                return folder == 1 && open == 0 ? PickerKind.Folder : PickerKind.None;
            }
            return open == 1 && Any("SHELLDLL_DefView") && Any("SysListView32") && Any("ToolbarWindow32") ? PickerKind.Save : PickerKind.None;
        }
        // the name box of that kind (the old style's is where Open has it)
        public static bool IsBox(PickerKind kind, string cls, int id, bool old) => cls == "Edit" && id == (kind == PickerKind.Folder ? 1152 : kind == PickerKind.Open || old ? 1148 : 1001);

        // "Pictures (*.jpg;*.png)": its endings as one test, or null when it shows none, all of them, or a cut off list
        public static Regex Types(string text)
        {
            text = text ?? "";
            if (text.Contains("...") || text.Contains("\u2026")) return null;
            int a = text.LastIndexOf('('), b = text.LastIndexOf(')');
            if (a >= 0 && b > a) text = text.Substring(a + 1, b - a - 1);
            var parts = text.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(p => p.IndexOf('*') >= 0).ToList();
            if (parts.Count == 0 || parts.Any(p => p == "*" || p == "*.*")) return null;
            return new Regex("^(" + string.Join("|", parts.Select(p => Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", "."))) + ")$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        // Windows reads %NAME% in the box as something else, and follows a shortcut to wherever it goes
        public static bool CanGoIn(string path) => !string.IsNullOrEmpty(path) && path.Length <= LongestPath && Rooted(path) && path.Count(c => c == '%') < 2;
        static bool Rooted(string p) => p.Length > 2 && (p[1] == ':' && p[2] == '\\' && char.IsLetter(p[0]) || p.StartsWith("\\\\") && p[2] != '?' && p[2] != '.');
        public static bool Offer(string path, Regex types)
        {
            if (!CanGoIn(path)) return false;
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            return ext != ".lnk" && ext != ".url" && (types == null || types.IsMatch(Path.GetFileName(path)));
        }

        public static string Short(string name)
        {
            // the middle goes: the ends of long names are where they differ
            var e = new System.Globalization.StringInfo(name ?? "");
            int all = e.LengthInTextElements, head = (LongestName - 1) / 2, tail = LongestName - 1 - head;
            return all <= LongestName ? name ?? "" : e.SubstringByTextElements(0, head).TrimEnd() + "\u2026" + e.SubstringByTextElements(all - tail).TrimStart();
        }

        // Under the window, as wide as it is; else over it; else nowhere. Always wholly on that screen
        public static Rectangle? Spot(Rectangle window, Rectangle work, int height, int least, int gap)
        {
            int w = Math.Max(window.Width, least);
            if (w > work.Width || window.Width <= 0) return null;
            int x = Math.Max(work.Left, Math.Min(window.Left + (window.Width - w) / 2, work.Right - w));
            int y = window.Bottom + gap;
            if (y + height > work.Bottom || y < work.Top) y = window.Top - gap - height;
            if (y < work.Top || y + height > work.Bottom) return null;
            return new Rectangle(x, y, w, height);
        }

        public static Screens.Info ScreenOf(Rectangle window, IEnumerable<Screens.Info> screens)
        {
            Screens.Info best = null; long most = 0;
            foreach (var x in screens) { var r = Rectangle.Intersect(x.Bounds, window); long n = (long)r.Width * r.Height; if (n > most) { most = n; best = x; } }
            return best;
        }
    }

    // One file window of another program, looked at and talked to from outside with ordinary window messages. Nothing here may run on the
    // window's thread of the watcher: each message waits up to 200 ms for a program that is slow.
    sealed class PickerTarget
    {
        public IntPtr Window, Box, Ok;
        public PickerKind Kind;
        public uint Pid, Thread;
        public string Exe = "", Types = "";

        public enum End { Done, Closed, Stopped }
        internal string Why = "";   // tests: where it stopped
        End Stop(string why) { Why = why; return End.Stopped; }

        public static string ClassOf(IntPtr h) { var b = new StringBuilder(80); return Native.GetClassName(h, b, 80) > 0 ? b.ToString() : ""; }

        // null: not a file window (yet), or one that is left alone. final: no use looking again
        public static PickerTarget Read(IntPtr h, bool mine, out bool final)
        {
            final = true;
            if (ClassOf(h) != "#32770") return null;
            if (!Native.IsWindowVisible(h)) { final = false; return null; }   // Windows can say it is in front a moment before it shows (Notepad): look again
            var t = new PickerTarget { Window = h };
            t.Thread = Native.GetWindowThreadProcessId(h, out t.Pid);
            if (t.Pid == 0 || t.Pid == Process.GetCurrentProcess().Id) return null;
            string exe = PathOf(t.Pid);
            if (exe == null || !Reachable(t.Pid)) return null;
            if (!mine && string.Equals(exe, System.Windows.Forms.Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)) return null;   // Refill's own window
            t.Exe = Path.GetFileNameWithoutExtension(exe);
            final = false;
            var inside = new List<(string cls, int id, IntPtr h)>();
            Native.EnumProc each = (c, l) => { inside.Add((ClassOf(c), GetDlgCtrlID(c), c)); return inside.Count < 2000; };
            EnumChildWindows(h, each, IntPtr.Zero);
            GC.KeepAlive(each);
            t.Kind = PickerRules.KindOf(inside.Select(x => (x.cls, x.id)));
            if (t.Kind == PickerKind.None) return null;
            bool old = inside.All(x => x.cls != "DUIViewWndClassName");
            t.Box = inside.First(x => PickerRules.IsBox(t.Kind, x.cls, x.id, old)).h;
            t.Ok = inside.First(x => x.cls == "Button" && x.id == 1).h;
            if (GetParent(t.Ok) != h || !Native.IsWindowVisible(t.Box) || !Native.IsWindowVisible(t.Ok)) return null;
            var types = inside.FirstOrDefault(x => x.cls == "ComboBox" && x.id == 1136).h;
            if (t.Kind == PickerKind.Open && types != IntPtr.Zero && !t.Patient(() => Text(types, out t.Types))) return null;
            return t;
        }

        // A folder: the window goes there and what he typed stays. A file: only in an Open window, which then takes it
        public End Go(string path, bool file, bool mine)
        {
            if (file && Kind != PickerKind.Open || !PickerRules.CanGoIn(path) || !(file ? File.Exists(path) : Directory.Exists(path))) return Stop("not that");
            PickerTarget now = null;   // still the same window, of the same kind?
            if (!Patient(() => (now = Read(Window, mine, out _)) != null) || now.Kind != Kind || now.Box != Box || now.Ok != Ok || now.Pid != Pid || !Native.IsWindowEnabled(Ok) || !Native.IsWindowEnabled(Window)) return Stop("the window changed: " + now?.Kind);
            string typed = "", got = "";
            if (!Patient(() => Text(Box, out typed))) return Stop("no answer");
            string put = file ? path : path.TrimEnd('\\') + "\\";
            Put(put);   // too slow to say so is not a no: what the box holds is what counts
            if (!Patient(() => Text(Box, out got) && got == put)) { Put(typed); return Stop("read back " + got); }
            // a window still filling itself in can write its own name there again, and the press would then save or open that one
            System.Threading.Thread.Sleep(80);
            if (!Patient(() => Text(Box, out got)) || got != put) return Stop("changed again: " + got);
            // posted, not sent: while it handles another program's sent message, a file window can't make some of the calls it needs
            if (!Native.PostMessage(Window, 0x111, (IntPtr)1, Ok)) { Put(typed); return Stop("no press"); }
            for (var w = Stopwatch.StartNew(); w.ElapsedMilliseconds < 4000; System.Threading.Thread.Sleep(15))
            {
                if (!IsWindow(Window) || !Native.IsWindowVisible(Window)) return End.Closed;
                if (file || !Text(Box, out got) || got == put) continue;
                // it has gone there. A window on its way out empties the box too, so a moment more
                System.Threading.Thread.Sleep(60);
                if (!IsWindow(Window) || !Native.IsWindowVisible(Window)) return End.Closed;
                if (Kind != PickerKind.Folder && typed.Length > 0 && got != typed) Put(typed);   // a folder window names the folder it is in now by itself
                return End.Done;
            }
            // Never put the typed name back here: the press may still be waiting, and it would then save or open that name
            return Stop("still there: " + got);
        }

        // a file window that is still filling its list can be slower than one message waits. It is asked again for a moment, always off the watcher's own thread
        bool Patient(Func<bool> ask)
        {
            for (var w = Stopwatch.StartNew(); ; System.Threading.Thread.Sleep(20))
            {
                if (ask()) return true;
                if (w.ElapsedMilliseconds > 1500 || !IsWindow(Window)) return false;
            }
        }
        // the way typing does it (EM_SETSEL all, EM_REPLACESEL). With WM_SETTEXT Notepad's Save as kept its old name in mind, and the press saved that
        bool Put(string text) => SendMessageTimeout(Box, 0xB1, IntPtr.Zero, (IntPtr)(-1), 2, 200, out _) != IntPtr.Zero && SendMessageTimeout(Box, 0xC2, (IntPtr)1, text, 2, 200, out _) != IntPtr.Zero;
        static bool Text(IntPtr h, out string text)
        {
            var b = new StringBuilder(4096);
            bool ok = SendMessageTimeout(h, 0xD, (IntPtr)b.Capacity, b, 2, 200, out _) != IntPtr.Zero;
            text = b.ToString(); return ok;
        }

        static string PathOf(uint pid)
        {
            var p = Native.OpenProcess(0x1000, false, (int)pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (p == IntPtr.Zero) return null;
            try { var b = new StringBuilder(1024); int n = b.Capacity; return Native.QueryFullProcessImageName(p, 0, b, ref n) ? b.ToString() : null; }
            finally { Native.CloseHandle(p); }
        }
        // Windows drops messages to a program that runs as admin: it must not stand higher than Refill does
        static bool Reachable(uint pid) { int his = Level(pid), ours = Level((uint)Process.GetCurrentProcess().Id); return his >= 0 && his <= ours; }
        static int Level(uint pid)
        {
            IntPtr p = Native.OpenProcess(0x1000, false, (int)pid), token = IntPtr.Zero, mem = IntPtr.Zero;
            if (p == IntPtr.Zero) return -1;
            try
            {
                if (!OpenProcessToken(p, 8, out token)) return -1;
                GetTokenInformation(token, 25, IntPtr.Zero, 0, out int size);   // TokenIntegrityLevel
                if (size <= 0) return -1;
                mem = Marshal.AllocHGlobal(size);
                if (!GetTokenInformation(token, 25, mem, size, out size)) return -1;
                var sid = Marshal.ReadIntPtr(mem);
                return Marshal.ReadInt32(sid, 8 + 4 * (Marshal.ReadByte(sid, 1) - 1));
            }
            finally { if (mem != IntPtr.Zero) Marshal.FreeHGlobal(mem); if (token != IntPtr.Zero) Native.CloseHandle(token); Native.CloseHandle(p); }
        }

        [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, Native.EnumProc f, IntPtr l);
        [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, int m, IntPtr w, string l, int flags, int ms, out IntPtr r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, int m, IntPtr w, IntPtr l, int flags, int ms, out IntPtr r);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr h, int m, IntPtr w, StringBuilder l, int flags, int ms, out IntPtr r);
        [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int what, IntPtr mem, int size, out int needed);
    }

    // Lives in the hidden watcher beside FindHost. Off: no hook, no timer, no window. On: Windows says which window comes to the front;
    // only when that is a file window is it looked at, followed and given a bar, and all of that ends with it.
    sealed class PickerJump : IDisposable
    {
        readonly History hist;
        readonly SynchronizationContext ui;
        readonly WinEvent front, moved;          // kept here: Windows calls them for as long as the hooks are up
        IntPtr hookFront, hookMove, hookGone;
        HashSet<string> off = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> odd = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // a folder press closed its window: left alone until Refill restarts
        readonly System.Windows.Forms.Timer again = new System.Windows.Forms.Timer(), follow = new System.Windows.Forms.Timer { Interval = 15 }, check = new System.Windows.Forms.Timer { Interval = 1000 };
        static readonly int[] Waits = { 50, 100, 250, 600 };   // looked at at once, and 50, 150, 400 ms and 1 s later: what is inside can come after the window
        int tries, look;
        IntPtr looking;
        PickerTarget at;
        PickerBar bar;
        bool busy;

        internal Func<IntPtr> InFront = Native.Foreground;
        internal Func<bool> FullScreen = () => Native.SomethingFullScreen(false);   // a file window over a maximized window is no game
        internal bool Mine;                      // tests: the file window belongs to a copy of the tests
        internal Func<List<string>> NewFiles;
        const int MostFiles = 20;                // the wheel goes through this many
        Dictionary<string, DateTime> came = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        internal Func<List<string>> StarredFolders = () => Stars.All().Where(p => PickerRules.CanGoIn(p) && Directory.Exists(p)).ToList();
        internal PickerBar BarForTest => bar;
        internal PickerTarget AtForTest => at;
        internal bool BusyForTest => busy;
        internal int HooksForTest => new[] { hookFront, hookMove, hookGone }.Count(h => h != IntPtr.Zero);
        internal bool TickingForTest => again.Enabled || follow.Enabled || check.Enabled;

        public PickerJump(History history)
        {
            hist = history;
            ui = SynchronizationContext.Current;
            NewFiles = () =>
            {
                var latest = LatestFiles.List(DlStore.Load(), hist.All, 120);   // more than it shows: the file window may only take some types
                came = latest.GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(f => f.Key, f => f.First().When, StringComparer.OrdinalIgnoreCase);
                return latest.Select(f => f.Path).Where(p => File.Exists(p) && !FileOps.OnlineOnly(File.GetAttributes(p))).ToList();
            };
            front = (k, e, h, obj, child, thread, time) => Later(() => Front(h));
            moved = (k, e, h, obj, child, thread, time) => { if (obj == 0 && child == 0 && h == at?.Window) Later(() => Moved(e, h)); };
            again.Tick += (o, e) => Safe(() => { again.Stop(); Look(); });
            follow.Tick += (o, e) => Safe(() => { follow.Stop(); Place(); });
            check.Tick += (o, e) => Safe(Check);
        }

        public bool On { get; private set; }
        public void Set(bool on, IEnumerable<string> notIn)
        {
            off = new HashSet<string>(notIn ?? new string[0], StringComparer.OrdinalIgnoreCase);
            if (at != null && off.Contains(at.Exe)) Hide();
            if (on == On) return;
            On = on;
            if (!on) { Hide(); Unhook(ref hookFront); return; }
            hookFront = Hook(3, 3, front, 0, 0);   // EVENT_SYSTEM_FOREGROUND
            if (hookFront == IntPtr.Zero) Log.Write("file picker bar: Windows gave no hook");
        }

        void Later(Action a) { try { ui?.Post(_ => Safe(a), null); } catch (Exception hid) { Log.Hidden(hid); } }
        void Safe(Action a) { try { a(); } catch (Exception ex) { Log.Crash(ex); try { Hide(); } catch (Exception hid) { Log.Hidden(hid); } } }

        internal void Front(IntPtr h)
        {
            if (!On || h == IntPtr.Zero || bar != null && bar.IsHandleCreated && h == bar.Handle) return;
            if (at != null && h == at.Window && bar != null) return;
            Hide();
            if (PickerTarget.ClassOf(h) != "#32770" || FullScreen()) return;
            looking = h; tries = 0;
            Look();
        }

        void Look()
        {
            var h = looking;
            if (!On || h == IntPtr.Zero || InFront() != h) return;
            int mine = ++look;
            var skip = new HashSet<string>(off.Concat(odd), StringComparer.OrdinalIgnoreCase);
            Task.Run(() =>
            {
                PickerTarget t = null; bool final = true; List<string> files = new List<string>(), folders = new List<string>();
                try
                {
                    t = PickerTarget.Read(h, Mine, out final);
                    if (t != null && skip.Contains(t.Exe)) { t = null; final = true; }
                    if (t != null)
                    {
                        folders = StarredFolders();
                        var types = PickerRules.Types(t.Types);
                        if (t.Kind == PickerKind.Open)
                            try { files = NewFiles().Where(p => PickerRules.Offer(p, types)).Take(MostFiles).ToList(); }
                            catch (Exception ex) { Log.Hidden(ex); }   // one bad file: the folders still show
                    }
                }
                catch (Exception ex) { Log.Hidden(ex); t = null; final = true; }
                Later(() =>
                {
                    if (mine != look || !On || looking != h || InFront() != h) return;
                    if (t != null) Show(t, files, folders);
                    else if (!final && tries < Waits.Length) { again.Interval = Waits[tries++]; again.Start(); }
                });
            });
        }

        void Show(PickerTarget t, List<string> files, List<string> folders)
        {
            Hide(); looking = t.Window;
            at = t;
            if (!Place(files, folders)) { at = null; return; }
            hookMove = Hook(0x800B, 0x800B, moved, t.Pid, t.Thread);   // EVENT_OBJECT_LOCATIONCHANGE
            hookGone = Hook(0x8001, 0x8003, moved, t.Pid, t.Thread);   // DESTROY, SHOW, HIDE
            check.Start();
        }

        void Moved(uint e, IntPtr h)
        {
            if (at == null || h != at.Window) return;
            if (e == 0x8001 || e == 0x8003) Hide();
            else if (e == 0x800B && !follow.Enabled) follow.Start();
        }
        // the hooks say all of this; a program that crashed may not
        void Check() { if (at == null || !PickerTarget.IsWindow(at.Window) || !Native.IsWindowVisible(at.Window) || InFront() != at.Window) Hide(); else if (bar != null && bar.Behind(at.Window)) Place(); }

        void Place() { if (at != null && bar != null && !Place(bar.Files, bar.Folders)) Hide(); }
        bool Place(List<string> files, List<string> folders)
        {
            Rectangle window;
            using (Screens.Real())
            {
                if (DwmGetWindowAttribute(at.Window, 9, out var r, 16) != 0) return false;   // the edge he sees, without the shadow
                window = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            }
            var on = PickerRules.ScreenOf(window, Screens.All());
            if (on == null) return false;
            float s = on.Dpi / 96f;
            var spot = PickerRules.Spot(window, Screens.Usable(on.Work), (int)(PickerBar.Tall * s), (int)(420 * s), (int)(8 * s));
            if (spot == null) return false;
            if (bar != null && bar.GlassScale != s) { bool stars = bar.StarsOn; Drop(); Make(on, files, folders); bar.StarsOn = stars || at.Kind != PickerKind.Open; }
            if (bar == null) Make(on, files, folders);
            bar.PutAt(spot.Value, at.Window);
            return true;
        }
        void Make(Screens.Info on, List<string> files, List<string> folders)
        {
            bar = PickerBar.On(on, at.Kind == PickerKind.Open, at.Exe, files, folders);
            bar.When = p => came.TryGetValue(p, out var when) ? when : (DateTime?)null;
            bar.Pick += Press; bar.NotHere += NotHere;
        }

        internal void Press(string path, bool file)
        {
            if (busy || at == null) return;
            busy = true; var t = at;
            Task.Run(() =>
            {
                var end = PickerTarget.End.Stopped;
                try { end = t.Go(path, file, Mine); } catch (Exception ex) { Log.Hidden(ex); }
                Later(() =>
                {
                    busy = false;
                    if (!file && end == PickerTarget.End.Closed) { odd.Add(t.Exe); Log.Write("file picker bar: a folder closed the window of " + t.Exe + ", left alone until Refill restarts"); }
                    if (at == t && (file || end != PickerTarget.End.Done)) Hide();
                });
            });
        }

        void NotHere()
        {
            string exe = at?.Exe;
            Hide();
            if (string.IsNullOrEmpty(exe)) return;
            off.Add(exe);
            FindSettings.Change(f => { if (!f.PickerOff.Contains(exe, StringComparer.OrdinalIgnoreCase)) f.PickerOff.Add(exe); });
        }

        void Drop() { var b = bar; bar = null; if (b != null) { b.Hide(); b.Dispose(); } }
        void Hide()
        {
            look++; looking = IntPtr.Zero; at = null;
            again.Stop(); follow.Stop(); check.Stop();
            Unhook(ref hookMove); Unhook(ref hookGone);
            Drop();
        }

        public void Dispose() { Set(false, null); Hide(); again.Dispose(); follow.Dispose(); check.Dispose(); }

        delegate void WinEvent(IntPtr hook, uint e, IntPtr h, int obj, int child, uint thread, uint time);
        static IntPtr Hook(uint from, uint to, WinEvent f, uint pid, uint thread) => SetWinEventHook(from, to, IntPtr.Zero, f, pid, thread, 0);   // WINEVENT_OUTOFCONTEXT: nothing goes into the other program
        static void Unhook(ref IntPtr h) { if (h != IntPtr.Zero) UnhookWinEvent(h); h = IntPtr.Zero; }
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint from, uint to, IntPtr module, WinEvent f, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int what, out Native.Rect r, int size);
    }
}
