using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Refill;

// Round 2: the page kit, the window glass, text size, the logo
static partial class Test
{
    static void PageKitTests()
    {
        using (var f = new Form { ClientSize = new Size(1400, 500) })
        {
            var p = new SPanel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            f.Controls.Add(p);
            var k = new PageKit(p, 1f, 0);
            int hits = 0;
            var pick = new Segmented(1f, "Small", "Normal", "Bigger", "Biggest");
            var a = k.Button("Render", () => hits++, primary: true);
            var b = k.Button("Open the folder it saved to", () => { });
            var sw = k.Switch(true, v => hits++);
            var list = new Panel { Height = 120 };
            k.Section("Theme");
            var r1 = k.Row("Style", "Dark or pure black", pick);
            var r2 = k.Row("Skin", null, a, b);
            var r3 = k.Row("Motion", "How lively everything moves", sw);
            k.Section(null);
            k.Wide(list);
            k.Done();
            f.Show(); Application.DoEvents();

            int Right(Control c) => c.Right;
            Check(k.Width == PageKit.MaxColumn, "page kit: the column stops at 1000", k.Width.ToString());
            Check(Right(pick) == Right(b) && Right(b) == Right(sw) && Right(sw) == list.Right, "page kit: every control ends on one right edge", pick.Right + " " + b.Right + " " + sw.Right + " " + list.Right);
            Check(a.Width == b.Width && a.Height == b.Height && a.Right < b.Left, "page kit: buttons in a set are one size, in order", a.Bounds + " " + b.Bounds);
            Check(r1.Text.Left == r2.Text.Left && r2.Text.Left == r3.Text.Left, "page kit: one left edge");
            int Mid(Control c) => c.Top + c.Height / 2;
            Check(Math.Abs((Mid(r2.Text) - Mid(r1.Text)) - (Mid(r3.Text) - Mid(r2.Text))) <= 1, "page kit: rows of a card are equally high");
            Check(Math.Abs(Mid(pick) - Mid(r1.Text)) <= 1, "page kit: a control sits level with its row's words");
            Check(sw.Bare && sw.Width < 60, "page kit: a switch in a row is only the switch");
            sw.ClickForTest();
            Check(hits == 1, "page kit: the switch still calls its action");
            var cards = k.CardsForTest;
            Check(cards.Count == 2 && cards[0].Bottom < cards[1].Top && cards[0].Width == cards[1].Width, "page kit: two cards, apart and equally wide");

            f.ClientSize = new Size(360, 500); Application.DoEvents();
            Check(k.Width <= 360 && p.Controls.Cast<Control>().Where(c => c.Visible).All(c => c.Right <= k.Width), "page kit: a narrow window keeps everything inside the column", k.Width + " " + string.Join(",", p.Controls.Cast<Control>().Select(c => c.Right)));
            Check(pick.Top >= r1.Text.Bottom, "page kit: with no room beside the words the control drops under them");
            int before = k.Bottom;
            r2.Visible = false; Application.DoEvents();
            Check(!a.Visible && !r2.Text.Visible && k.Bottom < before, "page kit: a hidden row closes up");
        }
    }
}
