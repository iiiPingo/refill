using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// 2.2.0: Settings in sections, the (i) tips, the engine list, the health card and linked folders
static partial class Test
{
    static readonly string[] SettingsKeys = { "general", "downloads", "speed", "browser", "convert", "gallery", "appearance", "updates" };

    // offscreen pictures of every Settings section (wide, then narrow with the drop-down)
    static int RenderSettings(string outDir)
    {
        Directory.CreateDirectory(outDir);
        dl = Path.Combine(root, "Downloads"); files = Path.Combine(root, "Files"); data = Path.Combine(root, "AppData");
        Directory.CreateDirectory(dl); Directory.CreateDirectory(files); Directory.CreateDirectory(data);
        Paths.DataDir = data;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            string rec = Path.Combine(root, "Videos", "Desktop recordings");
            Directory.CreateDirectory(rec);
            for (int i = 0; i < 4; i++) File.WriteAllText(Path.Combine(rec, "2026-12-1" + i + " 21-0" + i + "-11.mp4"), "x");
            var st = new Settings { FilesRoot = files, WatchDownloads = false };
            st.Linked.Add(new LinkedFolder { Id = "aaaa1111", Path = rec, Name = "Recordings", Videos = true, Images = true, Gallery = true, Subfolders = true });
            st.Linked.Add(new LinkedFolder { Id = "bbbb2222", Path = @"E:\Clips\OBS", Name = "OBS clips", Videos = true, Gallery = true });
            var w = new MainWindow(st, new History(Path.Combine(data, "h.log")), new Snapshot(Path.Combine(data, "s.txt"))) { forTest = true };
            w.ClientSize = new Size(1200, 820);
            Action settle = () => { for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(30); } };
            foreach (var key in new[] { "general", "downloads", "speed", "browser", "convert", "gallery", "appearance", "updates" })
                Shot(w, 9, Path.Combine(outDir, "s-" + key + ".png"), false, () => { w.SelectSectionForTest(key); settle(); });
            Shot(w, -2, Path.Combine(outDir, "s-convert-open.png"), false, () => { w.SelectSectionForTest("convert"); w.EnginesForTest.ClickRowForTest(1); w.EnginesForTest.ClickRowForTest(2); settle(); w.SectionForTest("convert").AutoScrollPosition = new Point(0, 400); settle(); });
            Shot(w, -2, Path.Combine(outDir, "s-search.png"), false, () => { w.SearchSettingsForTest("folder"); settle(); });
            w.SearchSettingsForTest("");
            w.ClientSize = new Size(880, 760);
            Shot(w, -2, Path.Combine(outDir, "s-narrow.png"), true, () => { w.SelectSectionForTest("downloads"); settle(); });
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
