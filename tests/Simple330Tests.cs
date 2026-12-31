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
    }

    static void SimpleViewTests()
    {
        string once = ListViews.Tidy("gallery images:details|downloads:tiles|gallery link bbbb2222:list");
        Check(once == "downloads:tiles|gallery:list" && ListViews.Tidy(once) == once, "one gallery view: the pill changed last is kept, once", once);
        Check(ListViews.Tidy("gallery:tiles|gallery images:list") == "gallery:tiles", "one gallery view: the new one already there wins");
    }
}
