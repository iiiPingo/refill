using System;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Refill;

// 3.2.1. Made-up files only.
static partial class Test
{
    static void Fixes321ReadOnlyFolder()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("  (Windows only)"); return; }
        // his Videos folder has the read-only mark, and Windows hands it on to every folder made inside
        string dir = Path.Combine(root, "ro321"); Directory.CreateDirectory(dir);
        File.SetAttributes(dir, FileAttributes.Directory | FileAttributes.ReadOnly);
        Func<string> left = () => string.Join(" ", Directory.GetDirectories(dir, Unpack.TempPrefix + "*").Select(Path.GetFileName));
        Func<string, bool> marked = p => (File.GetAttributes(p) & FileAttributes.ReadOnly) != 0;

        string empty = Path.Combine(dir, Unpack.TempPrefix + "aaaa1111"); Directory.CreateDirectory(empty);
        File.SetAttributes(empty, FileAttributes.Directory | FileAttributes.ReadOnly);
        Unpack.RemoveTemp(empty);
        Check(!Directory.Exists(empty), "read-only: an empty working folder with the mark is removed");

        // one left by 3.2.0, still on the list: the next start takes it
        string old = Path.Combine(dir, Unpack.TempPrefix + "bbbb2222"); Directory.CreateDirectory(old);
        File.SetAttributes(old, FileAttributes.Directory | FileAttributes.ReadOnly);
        UnpackLeft.Begin(old)?.Dispose();
        UnpackLeft.Sweep();
        Check(!Directory.Exists(old), "read-only: the start-up sweep takes a leftover with the mark");
        Check(!File.ReadAllText(Path.Combine(Paths.DataDir, "unpacking.txt")).Contains("bbbb2222"), "read-only: and it is off the list");

        string made = Path.Combine(root, "made321"); Directory.CreateDirectory(Path.Combine(made, "loose")); Directory.CreateDirectory(Path.Combine(made, "one", "Album", "in"));
        File.WriteAllText(Path.Combine(made, "loose", "a.txt"), "a"); File.WriteAllText(Path.Combine(made, "loose", "b.txt"), "b");
        File.WriteAllText(Path.Combine(made, "one", "Album", "in", "c.txt"), "c");
        foreach (var kind in new[] { "loose", "one" })
        {
            string zip = Path.Combine(dir, kind + ".zip");
            ZipFile.CreateFromDirectory(Path.Combine(made, kind), zip);
            string got = Unpack.Run(zip, out string error);
            Check(got != null && left() == "", "read-only: unpacking (" + kind + ") leaves no working folder", error + " " + left());
            Check(got != null && !marked(got) && Directory.GetDirectories(got, "*", SearchOption.AllDirectories).All(x => !marked(x)), "read-only: the new folder (" + kind + ") doesn't carry the mark", got);
        }
        string single = Unpack.ExtractOne(Path.Combine(dir, "loose.zip"), "a.txt", dir, out string e2);
        Check(single != null && left() == "", "read-only: taking one file out leaves no working folder", e2 + " " + left());
        if (Unpack.IsSevenZip(Unpack.Tool()))
        {
            var packed = Archives.Compress(new PackAsk { Paths = new[] { Path.Combine(made, "loose") }.ToList(), Folder = dir, Name = "packed", Type = "zip" });
            Check(packed.File != null && left() == "", "read-only: compressing leaves no working folder", packed.Error + " " + left());
        }
        else Skipped("read-only: compressing", "no 7-Zip");
        Check(marked(dir), "read-only: his own folder keeps its mark");
        File.SetAttributes(dir, FileAttributes.Directory);
    }
}

static partial class Test
{
    // the Unselect bar sits evenly round its button, and the tick on a card can be read when the accent is white (glass)
    static void Fixes321SelectionLook()
    {
        using (var f = Theme.Body(8.5f))
            foreach (float s in new[] { 1f, 1.5f })
            {
                PickBar.Layout(new Rectangle(0, 0, 900, 600), 3, f, s, out var bar, out var button);
                Check(button.Y - bar.Y == bar.Bottom - button.Bottom && bar.Right - button.Right == button.Y - bar.Y, "bar: the button sits the same way in from three sides (" + s + ")", bar + " " + button);
                Check(Math.Abs((bar.X + bar.Width / 2) - 450) <= 1, "bar: in the middle (" + s + ")", bar.ToString());
            }
        var was = Theme.Accent;
        try
        {
            Theme.SetAccent(Color.White);
            using (var v = new GalleryView(1f) { Size = new Size(400, 300) })
            {
                string path = Path.Combine(root, "tick321.png");
                v.SetItems(new[] { new GalleryItem { Path = path, Gone = true, Status = "" } });
                v.CreateControl(); var h = v.Handle;
                v.Pick(path);
                using (var b = new Bitmap(400, 300))
                {
                    v.DrawToBitmap(b, new Rectangle(0, 0, 400, 300));
                    var t = v.TickForTest(v.CellRectForTest(0));
                    int dark = 0;
                    for (int y = t.Top + 5; y < t.Bottom - 5; y++) for (int x = t.Left + 5; x < t.Right - 5; x++) if (b.GetPixel(x, y).GetBrightness() < .5f) dark++;
                    Check(dark >= 4, "tick: the check shows on a white circle", dark + " dark pixels in " + t);
                }
            }
        }
        finally { Theme.SetAccent(was); }
    }
}
