using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Refill;

// The simple fixes of 3.3.0
static partial class Test
{
    static void SimpleFixTests()
    {
        SimpleViewTests();
        SimpleBinTests();
    }

    static void SimpleBinTests()
    {
        string dir = Path.Combine(root, "bin"), bin = Path.Combine(dir, "$Recycle.Bin", "S-1-5-21-1"), book = Path.Combine(dir, "landed.jsonl");
        Directory.CreateDirectory(bin);
        string file = Path.Combine(dir, "made up.zip"), binned = Path.Combine(bin, "$RLI1GJD.zip"); File.WriteAllText(file, "x");
        DlHistory.Note(file, DateTime.UtcNow, book);
        var f = DlHistory.Load(book).Single();
        File.Move(file, binned);
        bool changed = DlHistory.Follow(f, (p, s) => binned);
        Check(changed && f.Gone && DlHistory.Status(f) == "Deleted" && Path.GetFileName(f.Path) == "made up.zip", "recycle bin: a file thrown away says Deleted and keeps its name", f.Gone + " " + f.Path);
        f.Path = binned; f.Gone = false;
        Check(DlHistory.Follow(f, null) && f.Gone && f.Path == file, "recycle bin: a row saved with the bin's path heals", f.Path);
        File.Move(binned, file);
        Check(DlHistory.Follow(f, null) && !f.Gone && f.Path == file, "recycle bin: restored, it is there again", f.Gone + " " + f.Path);
    }

    static void SimpleViewTests()
    {
        string once = ListViews.Tidy("gallery images:details|downloads:tiles|gallery link bbbb2222:list");
        Check(once == "downloads:tiles|gallery:list" && ListViews.Tidy(once) == once, "one gallery view: the pill changed last is kept, once", once);
        Check(ListViews.Tidy("gallery:tiles|gallery images:list") == "gallery:tiles", "one gallery view: the new one already there wins");
    }
}
