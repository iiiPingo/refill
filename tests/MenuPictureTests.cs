using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Refill;

// menus over pictures: readable at any glass clarity, and their tips never lie over what they are about
static partial class Test
{
    static void MenuOverPictureTests()
    {
        Check(KitMenu.MenuShade(0) == 0 && KitMenu.MenuShade(1) > .7f && KitMenu.MenuShade(1) < 1, "menus: the clearer the glass, the more shade under the words, none when milky");

        var wa = new Rectangle(0, 0, 1920, 1040); var z = new Size(260, 60);
        foreach (var menu in new[] { new Rectangle(400, 200, 280, 400), new Rectangle(1630, 600, 280, 420), new Rectangle(10, 40, 1900, 300) })
        {
            var row = new Rectangle(menu.X, menu.Bottom - 40, menu.Width, 28);
            var tip = new Rectangle(SideTip.Beside(z, menu, row, wa, 6), z);
            Check(wa.Contains(tip) && !tip.IntersectsWith(menu), "menus: a row's tip is on screen and beside the menu", menu + " -> " + tip);
        }

        var m = new ContextMenuStrip();
        m.Items.Add(new ToolStripMenuItem("Upscale") { ToolTipText = "This picture is already as large as it can get" });
        m.Items.Add("Copy");
        KitMenu.Open(m, new Point(300, 200));
        var open = KitMenu.Current; Pump(400);
        open.RowTipForTest(0); Pump(200);
        Check(open.SideTipForTest != null && !open.SideTipForTest.Bounds.IntersectsWith(open.PanelForTest), "menus: a greyed row's reason shows beside the menu", open.SideTipForTest?.Bounds.ToString());
        m.Close(); open.Close(); Pump(300);

        // the Gallery: no sentence over the tiles
        using (var f = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), Size = new Size(700, 500), ShowInTaskbar = false, Text = "TEST" })
        {
            var view = new GalleryView(1f) { Dock = DockStyle.Fill };
            f.Controls.Add(view); f.Show();
            view.SetItems(new[] { new GalleryItem { Path = System.IO.Path.Combine(root, "a.png") }, new GalleryItem { Path = System.IO.Path.Combine(root, "b.png") } }); Pump(200);
            var cell = view.EditRectForTest(0);
            typeof(Control).GetMethod("OnMouseMove", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(view, new object[] { new MouseEventArgs(MouseButtons.None, 0, 40, 40, 0) });
            Check(view.TileHintForTest == "", "gallery: resting on a picture brings no sentence over its neighbours", view.TileHintForTest);
            f.Close();
        }
    }
}
