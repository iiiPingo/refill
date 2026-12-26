using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // what the picture editor asks of the window: its file jobs (so Undo works) and the Gallery's pills and cards
    interface ILookHost
    {
        bool SaveJob(string title, Func<OpControl, OpResult> job, Action<OpResult> done);
        bool MayPut(string folder, out string why);
        OpResult Made(string path);
        void Kept(string made, string batch);
        IEnumerable<(string key, string label)> PicturePills();
        List<GalleryItem> Pictures(string pill);
    }

    partial class MainWindow : ILookHost
    {
        bool ILookHost.SaveJob(string title, Func<OpControl, OpResult> job, Action<OpResult> done)
        {
            bool can = forTest || !busy;
            FileJobHere(title, job, done);
            return can;
        }
        bool ILookHost.MayPut(string folder, out string why) => !Ops.RefillLeaves(folder, out why) && Ops.MayPutInto(folder, out why);
        OpResult ILookHost.Made(string path) => Ops.Created(new[] { path });

        // the editor's Save: editor and quick look close, the new picture is picked and in view, with a way back
        void ILookHost.Kept(string made, string batch)
        {
            Action close = () =>
            {
                var back = look?.Request.Back; string was = look?.Current;
                CloseLook(false);
                if (back != null) back(was);
                else if (gallery != null && !gallery.IsDisposed) { RefreshGallery(); gallery.Want(made); gallery.Focus(); }
                Offer("Saved as " + Path.GetFileName(made), () =>
                {
                    Action<OpResult> then = r =>
                    {
                        RefreshGallery(); BigChanged();
                        if (r.Errors.Count > 0 && !forTest) DarkDialog.Tell(this, "Couldn't undo it", Lines(r.Errors), s);
                        else Flash("Removed " + Path.GetFileName(made));
                    };
                    if (forTest) then(Ops.Undo(batch)); else FileJob("Undo", c => Ops.Undo(batch), then);
                });
            };
            if (IsHandleCreated) BeginInvoke(close); else close();
        }

        // the Gallery's own pills, in its order, without the two that hold no pictures
        IEnumerable<(string key, string label)> ILookHost.PicturePills()
        {
            foreach (var c in Pills.Where(c => !Hidden(c)).ToList())
                if (KeyOf(c) != "videos" && KeyOf(c) != "audio" && KeyOf(c) != "pour") yield return (KeyOf(c), c.Text);
        }
        List<GalleryItem> ILookHost.Pictures(string pill)
        {
            if (!SetUp) return new List<GalleryItem>();
            // cards of its own: only what is needed to show and add them
            return GalleryItems(pill, null).Where(i => !i.Gone && !i.Folder && GalleryItem.IsPicture(i.Path) && Formats.Ext(i.Path) != "svg")
                .Select(i => new GalleryItem { Path = i.Path, Kind = i.Kind, When = i.When, Size = i.Size }).ToList();
        }
    }

    // quick look's side of it: a mode of the same pane, on the same file
    sealed partial class QuickLookView
    {
        LookEdit edit;
        public bool Editing => edit != null;
        public LookEdit EditForTest => edit;
        public static bool MayEdit(string path) => GalleryItem.IsPicture(path) && Formats.Ext(path) != "svg";

        public void StartEdit()
        {
            if (Comparing || Editing || !MayEdit(Current)) return;
            var pic = Views.OfType<LookPicture>().FirstOrDefault();
            string path = Current; bool moves = false;
            try { moves = LookIo.Moves(path); } catch (Exception hid) { Log.Hidden(hid); }
            var st = req.Edit = new LookEditState(path, pic?.Frame ?? 0, moves);
            ShowEdit();
            var ui = UiTasks.Here;
            Task.Run(() => EditPic.From(path, st.Frame)).ContinueWith(t =>
            {
                if (st.Gone) { if (t.Status == TaskStatus.RanToCompletion) t.Result.Dispose(); return; }
                if (t.IsFaulted)
                {
                    var why = t.Exception.GetBaseException(); Log.Hidden(why);
                    string say = why is IOException && why.Message.Length < 90 ? why.Message : why is OutOfMemoryException ? "There isn't enough memory to edit this picture." : "Refill couldn't open this picture to edit it.";
                    var on = st.View?.Parent as QuickLookView;
                    if (on != null) { on.req.Straight = false; on.StopEdit(); on.Say(say); }
                    return;
                }
                st.Start(t.Result);
                st.View?.Ready();
            }, ui);
        }

        // also when the window is built again: the edit lives in the request
        void ShowEdit()
        {
            Stop(); viewing = new System.Threading.CancellationTokenSource();
            req.Index = index; name = Path.GetFileName(Current); actions.Clear();
            edit = new LookEdit(s, req) { BackColor = BackColor };
            edit.Left += StopEdit; edit.Told += Tell;
            shut.AccessibleName = "Stop editing";
            Dress();
            Controls.Add(edit); edit.SendToBack();
            Arrange(); Tell();
            edit.Focus();
        }

        void StopEdit()
        {
            if (!Editing) return;
            shut.AccessibleName = "Close";
            Stop(); edit = null; req.EndEdit();
            if (req.Straight) { Close(); return; }   // it was opened from the page to edit: back there
            ShowFile(); Focus();
        }

        // the mouse's back button and the arrow in the title bar
        public void EditBack() => edit?.StepOut();
        // the window is closing. False: he wants to go on editing, or a copy is being saved first and `then` follows
        public bool MayLeave(Action then) => !Editing || edit.MayGo(then);
    }
}
