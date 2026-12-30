using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // Home: the switch with Sort now beside it, a tile for every type that holds something (a click opens its folder),
    // and the newest moves by day. It fills the window at any size.
    partial class MainWindow
    {
        BigSwitch power; Label homeSub, recentLbl; FolderCards cards; MoveList recent; FlatBtn resumeBtn, sortBtn, homeViewBtn, clearBtn;
        public FlatBtn SortNowForTest => sortBtn;
        public FolderCards HomeTilesForTest => cards;
        public MoveList HomeMovesForTest => recent;

        void BuildHome()
        {
            var p = NewPage("Home", "", out homeSub);
            power = new BigSwitch(s) { Location = new Point(0, S(72)), Width = p.Width, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            power.Changed += () =>
            {
                if (st.Paused(DateTime.UtcNow)) { st.PausedUntil = DateTime.MinValue; st.On = true; }
                else st.On = power.On;
                Save();
                RefreshStatus();
            };
            p.Controls.Add(power);
            sortBtn = Btn(power, "Sort now", 0, 0, S(120), SortAllNow, true);
            sortBtn.MouseUp += (o, e) => { if (e.Button == MouseButtons.Right) try { SortMenu().Pop(); } catch (Exception ex) { Log.Crash(ex); } };
            Hints.Set(navTip, sortBtn, "Sort every watched folder. Right-click for one folder");
            resumeBtn = Btn(power, "Resume", 0, 0, S(100), Resume);
            resumeBtn.Visible = false;
            cards = new FolderCards(s) { Location = new Point(0, power.Bottom + S(16)), Width = p.Width, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            cards.Open += c => { if (Directory.Exists(c.Path)) OpenPath(c.Path); };
            p.Controls.Add(cards);
            recentLbl = Lbl(p, "Recent moves", 0, 0, p.Width - S(180), S(24), Theme.Text, fH2);
            ((SLabel)recentLbl).Flush = true;
            recent = new MoveList(s) { ByDay = true, Location = new Point(0, 0), Width = p.Width, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, Empty = "New downloads you get from now on show up here." };
            recent.FolderName = k => st.Types.ContainsKey(k) ? st.Name(k) : "";
            recent.Act += (m, a) => { if (a == "remove") TakeOff(recent, new List<MoveRecord> { m }); else OnMoveAct(m, a); };
            recent.FileKeys += ListFileKeys;
            LooksAt(() => recent, r => (r.Tag as MoveRecord)?.Now);
            recent.Menu += (it, pt) => { if (it.Tag is MoveRecord mr) MovesMenu(recent, mr); };
            p.Controls.Add(recent);
            homeViewBtn = ViewBtn(p, recent, "home", p.Width - S(166), 0);
            clearBtn = Btn(p, "Clear", 0, 0, Ux.Wide("Clear", Theme.Word(10f)) + S(34), ClearRecent, false, true);
            clearBtn.Height = S(36); clearBtn.Visible = false;
            p.Resize += (o, e) => LayoutHome();
            LayoutHome();
        }

        void LayoutHome()
        {
            if (cards?.Parent == null || homeViewBtn == null) return;   // also while the page is being built again
            var p = cards.Parent;
            // the buttons at the switch's right end; its words get what is left
            int x = power.Width - S(16);
            foreach (var b in new[] { sortBtn, resumeBtn })
            {
                if (b == resumeBtn && !power.Paused) continue;
                b.SetBounds(x - (Ux.Wide(b.Text, b.Font) + S(44)), (power.Height - b.Height) / 2, Ux.Wide(b.Text, b.Font) + S(44), b.Height);
                x = b.Left - S(8);
            }
            power.WordsEnd = x - S(8);
            bool tight = false;
            for (int i = 0; i < 2; i++, tight = true)
            {
                cards.Tight = tight;
                cards.Height = cards.NeededHeight(p.ClientSize.Width);
                if (p.ClientSize.Height - cards.Bottom - S(50) >= S(170)) break;   // the moves have room for a day and two rows
            }
            cards.Invalidate();
            recentLbl.Top = cards.Bottom + S(18);
            homeViewBtn.Location = new Point(p.ClientSize.Width - homeViewBtn.Width, recentLbl.Top + (recentLbl.Height - homeViewBtn.Height) / 2);
            clearBtn.Location = new Point(homeViewBtn.Left - S(8) - clearBtn.Width, homeViewBtn.Top);
            recent.Top = recentLbl.Bottom + S(8);
            recent.Height = Math.Max(S(60), p.ClientSize.Height - recent.Top);
        }

        void ShowClearBtn(bool any) { if (clearBtn != null) clearBtn.Visible = any; }
        public FlatBtn ClearBtnForTest => clearBtn;

        // ------------------------------------------------------------ Sort now
        // a right click on Sort now: one watched folder, any other folder, or the page where sorting is set up
        internal ToolStripDropDown SortMenu()
        {
            var m = Menus.Make(s);
            m.Head("Sort now", s);
            foreach (var f in st.WatchedFolders()) { var one = f; m.Item(FolderLabel(one), () => SortThese(new[] { one }), s); }
            m.Item("Another folder…", SortAFolder, s);
            m.Sep(s);
            m.Item("Sorting folders", () => ShowPage(PFolders), s);
            return m;
        }

        void SortAllNow()
        {
            var all = st.WatchedFolders().Where(Directory.Exists).ToList();
            if (all.Count == 0) { SortAFolder(); return; }   // nothing is watched: he picks one
            SortThese(all);
        }

        // sorts what is in these folders as one job: the line at the bottom says what went where, and its Undo puts all of it back
        public void SortThese(IList<string> folders)
        {
            if (!SetUp || busy) return;
            sortBtn.Enabled = false;
            string batch = "now-" + History.NewId();
            var moved = new List<MoveRecord>(); int waiting = 0;
            Func<string> job = () =>
            {
                var errors = new List<string>();
                foreach (var f in folders)
                    try { engine.SortFolderNow(f, out var some, out int wait, batch); moved.AddRange(some); waiting += wait; }
                    catch (Exception ex) { Log.Crash(ex); errors.Add(FolderLabel(f) + ": " + ex.Message); }
                return errors.Count == 0 ? null : string.Join("\n", errors);
            };
            Action<string> done = err =>
            {
                sortBtn.Enabled = true;
                if (moved.Count > 0) Offer(SortedWords(moved, waiting, m => st.FolderName(m.Kind, m.Custom)), () => UndoSort(batch));
                else Flash(SortedWords(moved, waiting, null));
                if (err != null && !forTest) DarkDialog.Tell(this, "Couldn't read every folder", err, s);
            };
            if (forTest) { string e = job(); RefreshMoves(true); RefreshCards(); done(e); }
            else Work(job, done);
        }

        // "12 files sorted: 8 to Images, 3 to Videos and 1 to Documents"
        internal static string SortedWords(List<MoveRecord> moved, int waiting, Func<MoveRecord, string> folder)
        {
            string wait = waiting == 0 ? "" : waiting == 1 ? ". One is still downloading or open" : ". " + waiting + " are still downloading or open";
            if (moved.Count == 0) return "Nothing to sort" + wait;
            var to = moved.GroupBy(folder).OrderByDescending(g => g.Count()).Select(g => (name: g.Key, n: g.Count())).ToList();
            string head = moved.Count == 1 ? "1 file sorted" : moved.Count + " files sorted";
            if (to.Count == 1) return head + " into " + to[0].name + wait;
            var parts = to.Take(3).Select(x => x.n + " to " + x.name).ToList();
            if (to.Count > 3) parts.Add(to.Skip(3).Sum(x => x.n) + " elsewhere");
            return head + ": " + string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts.Last() + wait;
        }

        void UndoSort(string batch)
        {
            var errs = new List<string>(); int n = 0;
            Func<string> job = () => { n = engine.UndoBatch(batch, out errs); return null; };
            Action<string> done = _ =>
            {
                Flash(n == 1 ? "1 file is back where it was" : n + " files are back where they were");
                if (errs.Count > 0 && !forTest) DarkDialog.Tell(this, "Some files couldn't go back", string.Join("\n", errs.Distinct().Take(5)), s);
            };
            if (forTest) { job(); RefreshMoves(true); RefreshCards(); done(null); }
            else Work(job, done);
        }
    }
}
