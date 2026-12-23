using System.Drawing;
using System.Windows.Forms;

namespace Refill
{
    // Settings > Search: the search key, searching inside files, and the Shelf
    partial class MainWindow
    {
        Panel SecSearch()
        {
            var p = BeginSection("search");
            int y = S(2), w = p.Width - S(14);
            var cfg = FindSettings.Load();
            // find.ini is the watcher's to read: tell it (and make sure it runs)
            void Keep() { cfg.Save(); if (!forTest) { Watcher.EnsureRunning(); Native.PostMessage(Native.HWND_BROADCAST, Native.WM_CHANGED, System.IntPtr.Zero, System.IntPtr.Zero); } }

            Card(y);
            var key = Sw(p, y, w, "Search from anywhere", "Press the search key in any app to find a file in your sorted, watched and linked folders.", cfg.Hotkey);
            y += S(58);
            FL(p, "Search key", y, 36, "The keys that open search from any app.");
            var pick = new Segmented(s, HotKey.Choices) { Location = new Point(FieldX, y) };
            pick.Size = new Size(S(118) * HotKey.Choices.Length + S(8), S(36));
            pick.Index = System.Math.Max(0, System.Array.IndexOf(HotKey.Choices, cfg.Key));
            pick.Enabled = cfg.Hotkey;
            p.Controls.Add(pick);
            pick.BringToFront();
            y += S(46);
            var taken = Lbl(p, HotKey.Taken(cfg.Key) && cfg.Hotkey ? cfg.Key + " is used by another app. Pick another key." : "", 0, y, w, S(20), Theme.Red, fSmall);
            key.Changed += () => { cfg.Hotkey = key.On; pick.Enabled = key.On; taken.Text = ""; Keep(); };
            pick.Picked += i => { cfg.Key = HotKey.Choices[i]; taken.Text = ""; Keep(); };
            y += S(24);
            Btn(p, "Search now", 0, y, S(130), () => FindMessages.AskFind());
            y += S(56);

            Card(y);
            var inside = Sw(p, y, w, "Search inside files", "Reads the text in your sorted, watched and linked files in the background and keeps the words on this PC only. It stops while a game is full screen.", cfg.Content);
            y += S(58);
            var photos = Sw(p, y, w, "Read the words in photos", "Uses Windows' own text recognition on pictures and screenshots. Slower than documents.", cfg.Photos);
            photos.Enabled = cfg.Content;
            y += S(58);
            var count = Lbl(p, Indexed(cfg), 0, y, w, S(20), Theme.Dim, fSmall);
            y += S(28);
            Btn(p, "Clear what it read", 0, y, S(170), () =>
            {
                ContentIndex.Delete();
                cfg.Cleared = System.DateTime.UtcNow.Ticks;
                cfg.Content = false; inside.On = false; photos.Enabled = false;
                Keep();
                count.Text = "Cleared. Search inside files is off.";
            });
            inside.Changed += () => { cfg.Content = inside.On; photos.Enabled = inside.On; Keep(); count.Text = Indexed(cfg); };
            photos.Changed += () => { cfg.Photos = photos.On; Keep(); };
            y += S(56);

            Card(y);
            Head(p, y, w, "Shelf", "Park files from different folders, then drop them all in one place. It only remembers where they are.", 40);
            y += S(74);
            Btn(p, "Open the Shelf", 0, y, S(150), () => ShelfStore.Show());
            return p;
        }

        static string Indexed(FindSettings cfg)
        {
            if (!cfg.Content) return "Off";
            int n = ContentIndex.SavedCount();
            return n == 0 ? "Reading starts in the background in a moment" : n.ToString("N0") + (n == 1 ? " file can be searched by its words" : " files can be searched by their words");
        }
    }
}
