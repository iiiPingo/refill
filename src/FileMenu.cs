using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // one icon at the top of a file menu. Run == null: greyed, and the hint says why
    sealed class IconAct
    {
        public string Name, Glyph, Hint;
        public char Key;               // the letter that picks it while the menu is open
        public Keys Shortcut;          // and the key that does the same everywhere else in Refill
        public Action Run;
        public bool Red;
        public bool On => Run != null;
    }

    // the row of icons (Open, Copy, Cut, Rename, Delete). KitMenu draws it; see KitMenu.cs
    sealed class IconStrip : ToolStripItem
    {
        public readonly List<IconAct> Acts = new List<IconAct>();
        public IconAct Act(string name) => Acts.FirstOrDefault(a => a.Name == name);
    }

    // a slider in a menu: what it sets changes while it is dragged, and the menu stays open
    sealed class SliderStrip : ToolStripItem
    {
        public float Value;
        public Action<float> Moved, Set;   // while it moves; once it is let go
    }

    // What every menu about files is built from, so they all read the same: the name, the five icons, a few rows,
    // side menus ("Move to", "Convert to") and "More" for the rest.
    static class FileMenu
    {
        public const string OpenName = "Open", CopyName = "Copy", CutName = "Cut", RenameName = "Rename", DeleteName = "Delete file";

        // every list gets the same five in the same places; one that can't be done there is greyed and says why
        public static IconStrip Icons(this ToolStrip m, float s, Action open, Action copy, Action cut, Action rename, Action delete, string whyNot = null, string openName = OpenName)
        {
            var strip = new IconStrip { AutoSize = false, Margin = Padding.Empty, Padding = Padding.Empty, Text = "" };
            void Add(string name, string glyph, char key, Keys shortcut, string keys, Action run, bool red = false) =>
                strip.Acts.Add(new IconAct
                {
                    Name = name, Glyph = glyph, Key = key, Shortcut = shortcut, Run = run == null ? null : Guard(run), Red = red,
                    Hint = run != null ? name + (keys.Length > 0 ? "  (" + keys + ")" : "") : whyNot ?? "Can't " + name.ToLowerInvariant() + " this",
                });
            Add(openName, openName == "Play" ? Glyphs.Play : OpenGlyph, openName[0], Keys.Enter, "Enter", open);
            Add(CopyName, Glyphs.Copy, 'C', Keys.Control | Keys.C, "Ctrl+C", copy);
            Add(CutName, CutGlyph, 'T', Keys.Control | Keys.X, "Ctrl+X", cut);
            Add(RenameName, RenameGlyph, 'M', Keys.F2, "", rename);
            Add(DeleteName, Glyphs.Recycle, 'D', Keys.Delete, "", delete, true);
            strip.Size = new Size((int)(5 * 36 * s), (int)(36 * s));
            m.Items.Add(strip);
            return strip;
        }

        public static SliderStrip Slide(this ToolStrip m, string text, float value, float s, Action<float> moved, Action<float> set)
        {
            var it = new SliderStrip { AutoSize = false, Margin = Padding.Empty, Padding = Padding.Empty, Text = text, Value = (float)Ease.Clamp01(value), Moved = moved, Set = set };
            it.Size = new Size((int)(232 * s), (int)(40 * s));
            m.Items.Add(it);
            return it;
        }

        public const string OpenGlyph = "\uE8A7", CutGlyph = "\uE8C6", RenameGlyph = "\uE8AC";

        static Action Guard(Action a) => () => { try { a(); } catch (Exception ex) { Log.Crash(ex); } };

        // a row that opens a side menu: add its rows to the returned item's DropDown
        public static ToolStripMenuItem Sub(this ToolStrip m, string text, float s)
        {
            var it = m.Item(text, () => { }, s);
            return it;
        }

        // a side menu with nothing in it goes away again
        public static void DropIfEmpty(this ToolStrip m, ToolStripMenuItem sub)
        {
            if (sub.HasDropDownItems) return;
            m.Items.Remove(sub);
            sub.Dispose();
        }
    }
}
