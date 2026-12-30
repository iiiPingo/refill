using System;
using System.Drawing;
using System.IO;
using System.Linq;
using Refill;

// 3.2.2: the low items of the 3.1.0 audit. Made-up files only, nothing online.
static partial class Test
{
    static void Open322Low()
    {
        string dir = Path.Combine(root, "low322"), was = Paths.DataDir; Directory.CreateDirectory(dir);
        try
        {
            Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
            // L-03
            Check(EnginePacks.Q(@"C:\a b") == "\"C:\\a b\"" && EnginePacks.Q(@"C:\") == "\"C:\\\\\"" && EnginePacks.Q(@"C:\x\\") == "\"C:\\x\\\\\\\\\"" && EnginePacks.Q("a\"b") == "\"a\\\"b\"", "arguments: backslashes at the end and quote marks stay inside", EnginePacks.Q(@"C:\") + " " + EnginePacks.Q("a\"b"));
            Check(Downloads.CleanName("CON.txt") == "_CON.txt" && Downloads.CleanName("nul") == "_nul" && Downloads.CleanName("Console.txt") == "Console.txt" && Downloads.CleanName("com10.zip") == "com10.zip", "downloads: a name Windows keeps for itself gets a mark in front", Downloads.CleanName("CON.txt"));
            Check(Ocr.LangOk("ara+eng") == "ara+eng" && Ocr.LangOk("ar-SA") == "ar-SA" && Ocr.LangOk("eng -c x") == "" && Ocr.LangOk("-x") == "" && Ocr.LangOk(null) == "", "text reading: only a language goes on the command line");
            var args = DanserConfig.BuildArgs(@"C:\my -record -replays\a.osr", "s", "out", null, 5);
            Check(args[0] == @"-replay=C:\my -record -replays\a.osr" && args.Contains("-ss=5") && !args.Contains("-record") && DanserConfig.BuildArgs("a", "s", "out").Contains("-record"), "osu!: one picture is asked for without touching the replay's path");
            // L-09
            Check(UpdateCheck.Newer("v3.2.1.1", "3.2.1") && !UpdateCheck.Newer("3.2.1.0", "3.2.1") && !UpdateCheck.Newer("3.2.1", "3.2.1.4"), "updates: a fourth number counts");
            string tell = UpdateCheck.Due("3.2.1", DateTime.UtcNow, () => "v9.0.0|\r\n");
            Check(tell == "9.0.0" && UpdateCheck.Known("3.2.1") == "9.0.0", "updates: a strange name doesn't break what is remembered", tell + " " + UpdateCheck.Known("3.2.1"));
            // L-12
            string pic = MakePicture(Path.Combine(dir, "new.png"), 300, 200, System.Drawing.Imaging.ImageFormat.Png);
            using (var host = new System.Windows.Forms.Form { ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(-20000, 0), ClientSize = new Size(900, 600) })
            {
                host.Show();
                string trip = null;
                try { using (var none = new QuickLookView(new QuickLookRequest(), new ConvertOptions(), 1f, (v, a, p) => { }) { Bounds = host.ClientRectangle }) { host.Controls.Add(none); none.Open(); none.HandleKey(System.Windows.Forms.Keys.Right, false); Pump(50); host.Controls.Remove(none); } } catch (Exception ex) { trip = ex.GetType().Name; }
                Check(trip == null, "quick look: with nothing to show it doesn't trip", trip);
                string old = MakePicture(Path.Combine(dir, "old.png"), 150, 100, System.Drawing.Imaging.ImageFormat.Png); var req = new QuickLookRequest { MadeFrom = old }; req.Files.Add(pic);
                using (var q = new QuickLookView(req, new ConvertOptions(), 1f, (v, a, p) => { }) { Bounds = host.ClientRectangle })
                {
                    host.Controls.Add(q); q.Open(); Till(() => q.ViewsForTest.OfType<LookPicture>().Any(x => x.HasPicture)); File.Delete(old);   // it goes while the picture is open
                    q.ViewsForTest.OfType<LookPicture>().First().Peek(true); Till(() => q.InfoForTest.Contains("original isn't"), 3000);
                    Check(q.ViewsForTest.Single() is LookPicture && q.InfoForTest.Contains("original isn't there"), "quick look: with the original gone, the picture stays and it says so", q.InfoForTest);
                    host.Controls.Remove(q);
                }
            }
        }
        finally { Paths.DataDir = was; }
    }
}
