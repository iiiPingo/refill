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
        OpResult Made(string path);
        OpResult Replaced(string made, string original);   // Replace: the original to the Recycle Bin, the edit takes its name
        void Kept(string made, string batch, bool replaced);
        IEnumerable<(string key, string label)> PicturePills();
        List<GalleryItem> Pictures(string pill);
        void QueueEdit(ConvertJob job);             // the video editor's save joins the converter's queue
        bool CancelEdit(ConvertJob job);            // false: it is running already, and only its own Cancel stops it
        void GetFfmpeg(Action<bool> done);
    }

    partial class MainWindow : ILookHost
    {
        bool ILookHost.SaveJob(string title, Func<OpControl, OpResult> job, Action<OpResult> done)
        {
            bool can = forTest || !busy;
            FileJobHere(title, job, done);
            return can;
        }
        // no folder rules on a save: he clicked it, so it goes beside the original wherever Windows lets it
        OpResult ILookHost.Made(string path) => Ops.Created(new[] { path });

        OpResult ILookHost.Replaced(string made, string original)
        {
            var gone = Ops.Recycle(new[] { original }, null, true);
            string why = gone.Errors.FirstOrDefault(), now = made;
            if (why == null)
                try
                {
                    string to = Converter.Unique(Path.Combine(Path.GetDirectoryName(original), Path.GetFileNameWithoutExtension(original)), Path.GetExtension(made));
                    File.Move(made, to);
                    now = to;
                    Ops.StaysPut(to);   // in a watched folder the sorter would carry it off, and Undo would miss it
                }
                catch (Exception ex)
                {
                    Log.Crash(ex); why = ex.Message;
                    var back = Ops.Undo(gone.Batch);   // the original comes out of the bin again: nothing took its place
                    if (!back.Ok) why += "\n" + back.Errors[0];
                }
            var r = Ops.Created(new[] { now }, why == null ? gone.Batch : null);
            r.KeptBoth = why != null;
            if (why != null && !forTest && IsHandleCreated)
                BeginInvoke((Action)(() => DarkDialog.Tell(this, "Not replaced", why + "\nThe edit was saved as " + Path.GetFileName(now) + ".", s)));
            return r;
        }

        // the editor's Save: editor and quick look close, the new picture is picked and in view, with a way back
        void ILookHost.Kept(string made, string batch, bool replaced)
        {
            Action close = () =>
            {
                var back = look?.Request.Back; string was = look?.Current;
                CloseLook(false);
                if (back != null) back(was);
                else if (gallery != null && !gallery.IsDisposed) { RefreshGallery(); gallery.Want(made); gallery.Focus(); }
                Offer((replaced ? "Replaced " : "Saved as ") + Path.GetFileName(made), () =>
                {
                    Action<OpResult> then = r =>
                    {
                        RefreshGallery(); BigChanged();
                        if (r.Errors.Count > 0 && !forTest) DarkDialog.Tell(this, "Couldn't undo it", Lines(r.Errors), s);
                        else Flash(replaced ? "The original is back." : "Removed " + Path.GetFileName(made));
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
        VideoEditView video;
        public bool Editing => edit != null || video != null;
        public LookEdit EditForTest => edit;
        public VideoEditView VideoForTest => video;
        // videos and GIFs go to the video editor, pictures to the picture editor
        public static bool IsClip(string path) => GalleryItem.IsVideo(path) || Formats.Ext(path) == "gif";
        public static bool MayEdit(string path) => IsClip(path) || GalleryItem.IsPicture(path) && Formats.Ext(path) != "svg";

        public void StartEdit()
        {
            if (Comparing || Editing || !MayEdit(Current)) return;
            if (IsClip(Current))
            {
                req.Video = new VideoEditState(Current);
                ShowEdit();
                req.Video.Load();
                return;
            }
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
            Control made;
            if (req.Video != null) { video = new VideoEditView(s, req); video.Left += StopEdit; video.Told += Tell; made = video; }
            else { edit = new LookEdit(s, req) { BackColor = BackColor }; edit.Left += StopEdit; edit.Told += Tell; made = edit; }
            shut.AccessibleName = "Stop editing";
            Dress();
            Controls.Add(made); made.SendToBack();
            Arrange(); video?.Changed(); Tell();
            made.Focus();
        }

        void StopEdit()
        {
            if (!Editing) return;
            shut.AccessibleName = "Close";
            Stop(); edit = null; video = null; req.EndEdit();
            if (req.Straight) { Close(); return; }   // it was opened from the page to edit: back there
            ShowFile(); Focus();
        }

        // the mouse's back button and the arrow in the title bar
        public void EditBack() { if (video != null) video.Leave(); else edit?.StepOut(); }
        // the window is closing. False: he wants to go on editing, or a copy is being saved first and `then` follows
        public bool MayLeave(Action then) => !Editing || (video != null ? video.MayGo(then) : edit.MayGo(then));
    }
}
