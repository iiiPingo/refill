using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Refill
{
    // Clipboard and drag, in one place so every page does them the same way (copy, cut and drag to and from Explorer, chat
    // apps and browsers). The file work behind them is FileOps: nothing is overwritten, everything is in History for Undo,
    // and it says what may be changed (in a linked folder Refill itself sorts nothing unless "Let Refill organise this" is on).
    static class FileActions
    {
        // ------------------------------------------------------------ clipboard
        const string DropEffectName = "Preferred DropEffect";

        // files for the clipboard or a drag, the way Explorer packs them (cut keeps its meaning: whoever pastes, moves)
        public static DataObject Data(IList<string> files, bool cut)
        {
            var list = new StringCollection();
            list.AddRange(files.ToArray());
            var data = new DataObject();
            data.SetFileDropList(list);
            data.SetData(DropEffectName, false, new MemoryStream(BitConverter.GetBytes((int)(cut ? DragDropEffects.Move : DragDropEffects.Copy | DragDropEffects.Link))));
            return data;
        }

        public static bool ToClipboard(IList<string> files, bool cut)
        {
            if (files == null || files.Count == 0) return false;
            try
            {
                var data = Data(files, cut);
                // one picture also goes on as a picture, so Paint and chat apps paste it straight in
                if (!cut && files.Count == 1 && GalleryItem.IsPicture(files[0]) && File.Exists(files[0])) AddPicture(data, files[0]);
                Clipboard.SetDataObject(data, true);
                return true;
            }
            catch (Exception ex) { Log.Crash(ex); return false; }
        }

        static void AddPicture(DataObject data, string path)
        {
            try
            {
                if (new FileInfo(path).Length > 30L << 20) return;   // a huge picture: the file alone
                Bitmap bmp = null;
                try { using (var fs = File.OpenRead(path)) using (var img = Image.FromStream(fs)) bmp = new Bitmap(img); }
                catch { bmp = ImageProbe.Thumb(path, 4096); }   // webp and friends: Windows' own decoder
                if (bmp == null) return;
                data.SetImage(bmp);
                var png = new MemoryStream();
                bmp.Save(png, ImageFormat.Png);
                data.SetData("PNG", false, png);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        public static List<string> FilesOn(IDataObject d)
        {
            try { if (d != null && d.GetDataPresent(DataFormats.FileDrop) && d.GetData(DataFormats.FileDrop) is string[] f) return f.ToList(); }
            catch (Exception hid) { Log.Hidden(hid); }
            return new List<string>();
        }

        // was it cut (so pasting moves)?
        public static bool IsCut(IDataObject d)
        {
            try
            {
                if (d != null && d.GetDataPresent(DropEffectName) && d.GetData(DropEffectName) is MemoryStream m)
                {
                    var b = m.ToArray();
                    if (b.Length < 4) return false;
                    var e = (DragDropEffects)BitConverter.ToInt32(b, 0);
                    return (e & DragDropEffects.Move) != 0 && (e & DragDropEffects.Copy) == 0;
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return false;
        }

        // ------------------------------------------------------------ drag
        // a drag that started in Refill: the window must not treat it as new files to sort
        public static List<string> Dragging { get; private set; }

        // copies by default (as before); Shift moves, only when allowMove says these files may move
        public static DragDropEffects DragOut(Control from, IList<string> files, bool allowMove)
        {
            var there = files.Where(Paths.Exists).ToList();
            if (there.Count == 0) return DragDropEffects.None;
            Dragging = there;
            try { return from.DoDragDrop(Data(there, false), DragDropEffects.Copy | DragDropEffects.Link | (allowMove ? DragDropEffects.Move : 0)); }
            catch (Exception ex) { Log.Crash(ex); return DragDropEffects.None; }
            finally { Dragging = null; }
        }

        // Explorer's rule for a drop on a folder: Ctrl copies, Shift moves, else move on the same drive and copy across drives
        public static DragDropEffects EffectFor(IList<string> files, DragDropEffects allowed, int keyState, string targetDir, bool preferCopy = false)
        {
            if (files == null || files.Count == 0 || string.IsNullOrEmpty(targetDir)) return DragDropEffects.None;
            // into itself or a folder inside itself: no
            foreach (var f in files) if (Directory.Exists(f) && Paths.Under(targetDir, f)) return DragDropEffects.None;
            bool ctrl = (keyState & 8) != 0, shift = (keyState & 4) != 0;
            bool move = shift || !ctrl && !preferCopy && files.All(f => SameDrive(f, targetDir));
            if (move && files.All(f => Paths.Same(Path.GetDirectoryName(f) ?? "", targetDir))) return DragDropEffects.None;   // already there
            var want = move ? DragDropEffects.Move : DragDropEffects.Copy;
            return (allowed & want) != 0 ? want : (allowed & DragDropEffects.Copy);
        }

        static bool SameDrive(string a, string b)
        {
            try { return string.Equals(Path.GetPathRoot(Paths.Full(a)), Path.GetPathRoot(Paths.Full(b)), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        // names that are already taken in dir (the caller asks first: keep both is the default, or skip them)
        public static List<string> Taken(IEnumerable<string> files, string dir) =>
            files.Where(f => !Paths.Same(Path.GetDirectoryName(f) ?? "", dir) && Paths.Exists(Path.Combine(dir, Path.GetFileName(f.TrimEnd('\\', '/'))))).ToList();

        // ------------------------------------------------------------ paste a picture or text as a file
        public static string SavePicture(Image img, string dir)
        {
            Directory.CreateDirectory(dir);
            string f = Mover.FreeName(dir, "Pasted picture " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".png");
            img.Save(f, ImageFormat.Png);
            return f;
        }

        public static string SaveText(string text, string dir)
        {
            Directory.CreateDirectory(dir);
            string f = Mover.FreeName(dir, "Pasted text " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".txt");
            File.WriteAllText(f, text, new UTF8Encoding(false));
            return f;
        }
    }
}
