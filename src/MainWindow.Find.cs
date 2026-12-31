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
            var cfg = FindSettings.Load(); var was = cfg.Copy();
            // find.ini is the watcher's to read: tell it (and make sure it runs)
            void Keep(bool forget = false) { FindSettings.Change(now => { if (forget) now.PickerOff = cfg.PickerOff; else cfg.PickerOff = now.PickerOff; now.Take(cfg, was); }); was = cfg.Copy(); if (!forTest) { Watcher.EnsureRunning(); Native.PostMessage(Native.HWND_BROADCAST, Native.WM_CHANGED, System.IntPtr.Zero, System.IntPtr.Zero); } }

            kit.Section("Search");
            var key = Sw("Search from anywhere", "A key that finds your files from any app.", cfg.Hotkey, null);
            var pick = new Segmented(s, HotKey.Choices);
            pick.Index = System.Math.Max(0, System.Array.IndexOf(HotKey.Choices, cfg.Key));
            pick.Enabled = cfg.Hotkey;
            const string Opens = "Opens search from any app.";
            var keys = R("Search key", HotKey.Taken(cfg.Key) && cfg.Hotkey ? cfg.Key + " is used by another app. Pick another key." : Opens, pick);
            key.Changed += () => { cfg.Hotkey = key.On; pick.Enabled = key.On; keys.Note = Opens; Keep(); };
            pick.Picked += i => { cfg.Key = HotKey.Choices[i]; keys.Note = Opens; Keep(); };
            R("Try it", "Opens the search window.", kit.Button("Search now", () => FindMessages.AskFind()));

            kit.Section("Latest files");
            var latest = Sw("Latest files strip", "A key that shows your newest files at the mouse.", cfg.Latest, null);
            var lpick = new Segmented(s, HotKey.LatestChoices);
            lpick.Index = System.Math.Max(0, System.Array.IndexOf(HotKey.LatestChoices, cfg.LatestKey));
            lpick.Enabled = cfg.Latest;
            const string Shows = "Drag a file out of it, or open it.";
            var lkeys = R("Latest files key", HotKey.Taken(cfg.LatestKey, HotKey.LatestStateFile) && cfg.Latest ? cfg.LatestKey + " is used by another app. Pick another key." : Shows, lpick);
            latest.Changed += () => { cfg.Latest = latest.On; lpick.Enabled = latest.On; lkeys.Note = Shows; Keep(); };
            lpick.Picked += i => { cfg.LatestKey = HotKey.LatestChoices[i]; lkeys.Note = Shows; Keep(); };

            kit.Section("File windows");
            var bar = Sw("Bar under file windows", "Your newest files and starred folders, under the Open and Save windows of other apps.", cfg.Picker, null);
            bar.Changed += () => { cfg.Picker = bar.On; Keep(); };
            if (cfg.PickerOff.Count > 0)
            {
                PageRow away = null;
                away = R("Not shown in", string.Join(", ", cfg.PickerOff), kit.Button("Show in all apps", () => { cfg.PickerOff.Clear(); Keep(true); away.Note = "Shown in every app"; }));
            }

            kit.Section("Inside files");
            var inside = Sw("Search inside files", "Reads their words in the background, kept on this PC.", cfg.Content, null);
            var photos = Sw("Read the words in photos", "Windows reads pictures and screenshots. Slower.", cfg.Photos, null);
            photos.Enabled = cfg.Content;
            PageRow count = null;
            count = R("What it has read", Indexed(cfg), kit.Button("Clear what it read", () =>
            {
                ContentIndex.Delete();
                cfg.Cleared = System.DateTime.UtcNow.Ticks;
                cfg.Content = false; inside.On = false; photos.Enabled = false;
                Keep();
                count.Note = "Cleared. Search inside files is off.";
            }));
            inside.Changed += () => { cfg.Content = inside.On; photos.Enabled = inside.On; Keep(); count.Note = Indexed(cfg); };
            photos.Changed += () => { cfg.Photos = photos.On; Keep(); };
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
