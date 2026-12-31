using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// 3.2.0: the Compress window and the progress window. Made-up files only.
static partial class Test
{
    static void ArchiveWindowsTests()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (Windows only)"); return; }
        string d = Path.Combine(root, "arcwin"); Directory.CreateDirectory(d);
        string a = Path.Combine(d, "notes.txt"); File.WriteAllText(a, new string('a', 4000));

        using (var c = new CompressDialog(new[] { a }, 1f))
        {
            Check(c.TakeForTest() && c.Ask.Type == "zip" && c.Ask.Password == null && c.Ask.Name == "notes", "compress window: a plain zip to begin with", c.Ask?.Type + " " + c.Ask?.Name);
            c.SetForTest("s\u00e9cret", 0, true);
            Check(!c.TakeForTest() && c.WhyForTest.Length > 0, "compress window: a password a zip can't take is said", c.WhyForTest);
            c.SetForTest("secret", 1, true);
            Check(c.TakeForTest() && c.Ask.Type == "7z" && c.Ask.HideNames && c.Ask.Password == "secret", "compress window: 7z can hide the names");
            c.SetForTest("", 1, true);
            Check(c.TakeForTest() && !c.Ask.HideNames && c.Ask.Password == null, "compress window: nothing to hide without a password");
        }
        string seven = SevenZipCopy(Path.Combine(d, "7z"));
        if (seven == null) { Skipped("progress window", "no 7-Zip on this PC"); return; }
        string was = Environment.GetEnvironmentVariable("REFILL_UNPACK");
        Environment.SetEnvironmentVariable("REFILL_UNPACK", seven);
        try { ProgressWindowTries(d, a); } finally { Environment.SetEnvironmentVariable("REFILL_UNPACK", was); }
    }

    static void ProgressWindowTries(string d, string a)
    {

        string Wait(ArchiveWindow w) { w.Show(); for (int i = 0; i < 1500 && (w.Running || w.SaidForTest.Length == 0 || w.SaidForTest == "Starting..."); i++) Pump(20); return w.SaidForTest; }
        string made = null;
        using (var w = new ArchiveWindow(new[] { ArchiveWindow.CompressJob(new PackAsk { Paths = { a }, Type = "7z", Password = "secret" }) }, 1f))
        {
            w.Made += p => made = p;
            string said = Wait(w);
            Check(made != null && File.Exists(made) && said.StartsWith("Made "), "progress window: compresses and says so", said);
        }
        if (made == null) return;
        File.Delete(a);
        int asked = 0; string folder = null;
        using (var w = new ArchiveWindow(new[] { ArchiveWindow.ExtractJob(made, null) }, 1f))
        {
            w.AskPassword = (f, wrong) => { asked++; return asked == 1 ? "nope" : "secret"; };
            w.Made += p => folder = p;
            string said = Wait(w);
            Check(asked == 2 && folder != null && File.Exists(folder) && Path.GetFileName(folder).StartsWith("notes"), "progress window: asks again after a wrong password, then extracts the one file", asked + " " + said + " " + folder);
        }
    }
}
