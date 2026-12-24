using System;
using System.Drawing;
using System.Windows.Forms;

namespace Refill
{
    // 2.0.2: Refill's icon by the clock, only while Settings > "Show Refill in the tray" is on. It lives in the hidden watcher,
    // so it stays while the window is closed. Click: open Refill. Right-click: a dark menu (Open, Pause / Resume, Exit).
    // Turned off, or Refill exits: the icon is taken away at once, so Windows never keeps a dead one by the clock.
    sealed class TrayIcon : IDisposable
    {
        NotifyIcon icon;
        readonly Action open, exit;
        readonly Func<Settings> current;
        readonly Action<Action<Settings>> edit;
        public bool Shown => icon != null && icon.Visible;
        public string TipForTest => icon?.Text;
        public ToolStripDropDown LastMenuForTest;

        public TrayIcon(Action open, Action exit, Func<Settings> current, Action<Action<Settings>> edit)
        {
            this.open = open; this.exit = exit; this.current = current; this.edit = edit;
        }

        // show or hide it to match the setting; also picks up a new accent (the icon follows it) and the paused state
        public void Sync(Settings st)
        {
            if (st == null || !st.Tray) { Remove(); return; }
            if (icon == null)
            {
                icon = new NotifyIcon();
                icon.MouseClick += (o, e) =>
                {
                    try
                    {
                        if (e.Button == MouseButtons.Left) open();
                        else if (e.Button == MouseButtons.Right) ShowMenu();
                    }
                    catch (Exception ex) { Log.Crash(ex); }
                };
            }
            try { icon.Icon = Theme.AppIcon; } catch (Exception hid) { Log.Hidden(hid); }
            icon.Text = Tip(st);
            icon.Visible = true;
        }

        public static string Tip(Settings st)
        {
            string t = "Refill";
            if (st == null) return t;
            if (!st.On) t += ": sorting is off";
            else if (st.PausedUntil > DateTime.UtcNow) t += st.PausedUntil == DateTime.MaxValue ? ": paused" : ": paused until " + st.PausedUntil.ToLocalTime().ToString("t");
            return t.Length > 63 ? t.Substring(0, 63) : t;   // Windows keeps 63 characters
        }

        static float Scale() { try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f; } catch { return 1f; } }

        public ToolStripDropDown BuildMenu()
        {
            float s = Scale();
            var st = current() ?? new Settings();
            var m = Menus.Make(s);
            m.Item("Open Refill", open, s, true);
            m.Item("Search files", () => FindMessages.AskFind(), s);
            m.Item("Shelf", () => ShelfStore.Show(), s);
            m.Sep(s);
            bool paused = st.PausedUntil > DateTime.UtcNow;
            if (paused) m.Item("Resume sorting", () => edit(x => x.PausedUntil = DateTime.MinValue), s);
            else
            {
                m.Item("Pause 1 hour", () => edit(x => x.PausedUntil = DateTime.UtcNow.AddHours(1)), s);
                m.Item("Pause until I resume", () => edit(x => x.PausedUntil = DateTime.MaxValue), s);
            }
            m.Sep(s);
            m.Item("Hide this icon", () => edit(x => x.Tray = false), s);
            m.Item("Exit Refill", exit, s);
            LastMenuForTest = m;
            return m;
        }

        void ShowMenu()
        {
            var m = BuildMenu();
            Menus.Even(m);
            KitMenu.Open(m, Cursor.Position, aboveLeft: true);   // brings itself to the front, so a click anywhere else closes it
        }

        void Remove()
        {
            if (icon == null) return;
            try { icon.Visible = false; icon.Dispose(); } catch (Exception hid) { Log.Hidden(hid); }
            icon = null;
        }

        public void Dispose() => Remove();
    }
}
