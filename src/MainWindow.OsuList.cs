using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // "Your replays" on the osu! page: every export, kept. One click renders it, even weeks later; then it opens.
    partial class MainWindow
    {
        RowList osuList;
        string osuListStamp = "";
        const int OsuRowsShown = 6;   // more than this and the list scrolls on its own

        void BuildKeptList(Panel p, int y, int w)
        {
            osuList = new RowList(s) { Location = new Point(0, y), Width = w, Empty = "Export a replay in osu! (F2 on the results screen) and it stays here." };
            osuList.Act += OnKeptAct;
            osuList.FileKeys += ListFileKeys;
            p.Controls.Add(osuList);
            FillKept();
        }

        static List<DlItem> Renders() => DlStore.Load().Where(x => x.Kind == "osu" && OsuQueue.IsRender(x)).ToList();

        static string KeptStamp(List<DlItem> renders) =>
            OsuKept.Stamp() + "|" + string.Join(";", renders.Where(x => x.Unfinished).Select(x => x.Id + x.State + x.Note));

        void FillKept()
        {
            var renders = Renders();
            osuListStamp = KeptStamp(renders);
            var rows = OsuKept.List().Select(k =>
            {
                var job = renders.LastOrDefault(x => x.Unfinished && Paths.Same(OsuQueue.ReplayOf(x), k.Path));
                string video = k.Video.Length > 0 && File.Exists(k.Video) ? k.Video : null;
                var r = k.Replay;
                string state = job != null ? (job.State == "paused" ? "Paused, see Downloads" : job.Note.Length > 0 ? job.Note : job.State == "active" ? "Rendering" : "Waiting to render")
                    : k.Error.Length > 0 ? k.Error : video != null ? "Rendered" : "";
                var row = new RowItem
                {
                    Key = k.File, Tag = k, Title = OsuKept.MapName(k.File, r.PlayerName), Right = Glyphs.When(k.When),
                    Sub = r.Accuracy.ToString("0.00") + "% · " + r.MaxCombo + "x · " + r.ModsText + (state.Length > 0 ? " · " + state : ""),
                    Glyph = Glyphs.Of(Kind.Videos), Tint = Theme.KindTint(Kind.Videos),
                    Thumb = video, DragPath = video,
                    SubColor = job == null && k.Error.Length > 0 ? Theme.Red : Color.Empty,
                };
                if (job == null)
                {
                    row.Buttons.Add(("remove", Glyphs.Remove, "Take it off this list"));
                    if (video != null) { row.Buttons.Add(("show", Glyphs.Show, "Show in folder")); row.Buttons.Add(("open", Glyphs.Open, "Open the video")); }
                    else row.Buttons.Add(("render", Glyphs.Play, "Render it to a video"));
                    row.Buttons.Add(("look", Glyphs.Info, "Preview it above"));
                }
                return row;
            }).ToList();
            osuList.SetRows(rows);
            osuList.Height = S(58) * Math.Max(1, Math.Min(OsuRowsShown, rows.Count));
            osuList.Scrolls = rows.Count > OsuRowsShown;
        }

        // the window's timer: a new export, or a render that moved on, shows without rebuilding the rest of the page
        void TickKept()
        {
            if (page != OsuPage || osuList == null || osuList.IsDisposed) return;
            if (KeptStamp(Renders()) == osuListStamp) return;
            int was = osuList.Bottom;
            FillKept();
            int moved = osuList.Bottom - was;
            if (moved != 0)
                foreach (Control c in osuList.Parent.Controls)
                    if (c != osuList && c.Top >= was) c.Top += moved;
        }

        void OnKeptAct(RowItem row, string act)
        {
            if (!(row.Tag is OsuKept.Item k)) return;
            string video = k.Video.Length > 0 && File.Exists(k.Video) ? k.Video : null;
            if (act == "open" && video != null) { if (!forTest) OpenPath(video); return; }
            if (act == "show" && video != null) { if (!forTest) ShowInFolder(video); return; }
            if (act == "look") { osuReplay = k.Path; FillOsu(); return; }
            if (act == "remove") OsuKept.Remove(k.Path);
            else if (act == "render" || act == "open")   // a double-click on one that isn't rendered yet renders it
            {
                OsuKept.Add(k.Path, true);   // an old error clears
                OsuQueue.AddRender(st, k.Path);
            }
            TickKept();
        }

        public void KeptActForTest(string act) => OnKeptAct(osuList.Rows[0], act);
        public IReadOnlyList<RowItem> KeptRowsForTest => osuList.Rows;
    }
}
