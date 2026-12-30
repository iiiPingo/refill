using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Refill
{
    // One button for the update, at the bottom of the side menu and in Settings > Updates: Update, then the percent while it
    // comes in, then Restart. Refill never restarts by itself unless he asked it to do that when its work is done.
    partial class MainWindow
    {
        internal enum Up { None, Offer, Getting, Ready, Waiting }
        Up upState; string upVersion, upWhy; int upPct; bool upOver, upDown, upChecking, upMine;
        CancellationTokenSource upCts;
        FlatBtn upBtn; Label upNote;
        internal Up UpForTest => upState;
        internal string UpNoteForTest => upNote?.Text;
        internal string UpButtonForTest => upBtn?.Text;
        internal Rectangle UpRectForTest => UpdateShown ? UpdateRect : Rectangle.Empty;
        internal Func<string, string, string> UpBeginForTest;             // (mode, page) -> error: a test never starts a helper
        internal Func<List<string>, bool> UpAskForTest;
        internal string UpExeForTest;
        string UpExe => UpExeForTest ?? Application.ExecutablePath;

        // a page asked for by the restart after an update
        public void ReturnTo(int i) { if (SetUp && i >= 0 && i < pagePanels.Count) ShowPage(i); }

        bool UpdateWanted => SetUp && upState != Up.None;
        Rectangle UpdateRect => new Rectangle(NavPad, ClientSize.Height - S(18) - S(34), NavW - 2 * NavPad, S(34));
        bool UpdateShown => UpdateWanted && NavItem(SettingsPage).Bottom <= UpdateRect.Top;   // too short a window: Settings has it too

        // what is known right now: from the notes both halves of Refill keep. asked: the popup's "Update now" may be waiting
        void LookUpdate(bool asked)
        {
            if (forTest && UpExeForTest == null || IsDisposed) return;
            try
            {
                string mine = Application.ProductVersion, known = UpdateCheck.Known(mine), ready = Updater.Ready(mine);
                if (upState == Up.Waiting && ready != null) { WaitedEnough(); return; }
                if (upMine) return;   // it is coming in here
                Up now; string v = known ?? ready;
                if (ready != null && (known == null || !UpdateCheck.Newer(known, ready))) { now = Up.Ready; v = ready; }
                else if (known == null || known == Updater.Note("failed")) now = Up.None;
                else now = Updater.Getting ? Up.Getting : Up.Offer;
                if (now == Up.Getting && upState != Up.Getting) upPct = -1;   // the hidden half is getting it
                SetUpdate(now, v);
                string want = asked ? Updater.Note("now") : "";
                if (want.Length > 0) { Updater.SetNote("now", null); if (now == Up.Offer && SetUp) BeginInvoke((Action)StartGet); }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void SetUpdate(Up now, string version)
        {
            bool same = now == upState && version == upVersion;
            if (now != upState && now != Up.Offer) upWhy = null;
            upState = now; upVersion = version;
            if (same) return;
            Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height));
            ShowUpdate();
        }

        // the words and the button in Settings
        void ShowUpdate()
        {
            if (upNote == null || upBtn == null || upBtn.IsDisposed) return;
            string failed = Updater.Note("failed"), known = UpdateCheck.Known(Application.ProductVersion), name = "Refill " + upVersion;
            string say, press;
            switch (upState)
            {
                case Up.Offer: say = upWhy ?? name + " is ready to download."; press = "Update"; break;
                case Up.Getting: say = upPct < 0 ? "Getting " + name + "." : "Getting " + name + ", " + upPct + "%."; press = upMine ? "Cancel" : "Getting it"; break;
                case Up.Ready: say = upWhy ?? name + " is downloaded. It opens after a restart."; press = "Restart"; break;
                case Up.Waiting: say = "Restarts by itself when this is done: " + Updater.List(UpBusy()) + "."; press = "Don't wait"; break;
                default:
                    if (upChecking) { say = "Asking GitHub."; press = "Check now"; }
                    else if (failed.Length > 0 && failed == known) { say = "Refill " + failed + " didn't open on this PC, so this one came back."; press = "Try again"; }
                    else { say = upWhy ?? "This button updates Refill when there is a new version."; press = "Check now"; }
                    break;
            }
            if (upNote.Text != say) upNote.Text = say;
            if (upBtn.Text != press)
            {
                int right = upBtn.Right;
                upBtn.Text = press; upBtn.Width = Math.Max(S(96), Ux.Wide(press, upBtn.Font) + S(32)); upBtn.Left = right - upBtn.Width;
                upBtn.Parent?.PerformLayout(); upBtn.Invalidate();
            }
            upBtn.Enabled = !upChecking && !(upState == Up.Getting && !upMine);
        }

        internal void UpdatePress()
        {
            switch (upState)
            {
                case Up.Offer: StartGet(); break;
                case Up.Getting: if (upMine) upCts?.Cancel(); break;
                case Up.Ready: Restart(); break;
                case Up.Waiting: SetUpdate(Up.Ready, upVersion); break;
                default:
                    string failed = Updater.Note("failed");
                    if (failed.Length > 0 && failed == UpdateCheck.Known(Application.ProductVersion)) { Updater.SetNote("failed", null); LookUpdate(false); if (upState == Up.Offer) StartGet(); }
                    else CheckNow();
                    break;
            }
        }

        internal Func<string> UpCheckForTest;
        void CheckNow()
        {
            if (upChecking || forTest && UpCheckForTest == null) return;
            upChecking = true; upWhy = null; ShowUpdate();
            var ui = UiTasks.Here;
            Task.Run(() => UpdateCheck.Now(DateTime.UtcNow, UpCheckForTest)).ContinueWith(t =>
            {
                upChecking = false; if (IsDisposed) return;
                LookUpdate(false);
                upWhy = t.Result ?? (upState == Up.None ? "You have the newest version." : null);
                ShowUpdate();
            }, ui);
        }

        void StartGet()
        {
            if (upMine || upState != Up.Offer) return;
            var no = Updater.Blocked(UpExe);
            if (no != null) { TellBlocked(no); return; }
            string v = upVersion, mine = Application.ProductVersion, exe = UpExe; upMine = true; upPct = 0; upWhy = null;
            var cts = upCts = new CancellationTokenSource(); var ui = UiTasks.Here;
            SetUpdate(Up.Getting, v);
            Task.Run(() => Updater.Get(v, mine, exe, pct => { upPct = pct; Ui(UpdateMoved); }, cts.Token)).ContinueWith(t =>
            {
                upMine = false; upCts = null; cts.Dispose();
                if (IsDisposed) return;
                string err = t.Result;
                if (err == null) { SetUpdate(Up.Ready, v); return; }
                upState = Up.Offer; upWhy = err.Length == 0 ? null : err;
                Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height)); ShowUpdate();
                if (err.Length > 0) Flash(err);
            }, ui);
        }
        void UpdateMoved()
        {
            if (IsDisposed || upState != Up.Getting) return;
            if (UpdateShown) Invalidate(UpdateRect);
            ShowUpdate();
        }
        void TellBlocked(Updater.No no)
        {
            upWhy = no.Title + "."; ShowUpdate();
            if (forTest) return;
            using (var d = new DarkConfirm(no.Title, no.Why, "Open GitHub", s)) if (d.ShowDialog(this) == DialogResult.OK) OpenPath(UpdateCheck.Page);
        }

        List<string> UpBusy()
        {
            int converting; lock (cvJobs) converting = cvJobs.Count(j => j.Running);
            if (UpscaleWindow.Working) converting++;
            var res = Updater.Busy(DlStore.LoadOrNull(), converting, busy);
            if (cvBusyInstall) res.Add("an engine download");
            if (PhoneWindow.Current != null) res.Add("files going to your phone");
            if (ArchiveWindow.Open.Any(a => a.Running)) res.Add("an archive");
            return res;
        }

        void Restart()
        {
            // an edited picture that isn't saved: asked about first, as when the window is closed
            if (look != null && !look.MayLeave(() => BeginInvoke((Action)Restart))) return;
            var wait = UpBusy();
            if (wait.Count == 0) { GoRestart(); return; }
            bool yes;
            if (UpAskForTest != null) yes = UpAskForTest(wait);
            else if (forTest) yes = false;
            else using (var d = new DarkConfirm("Refill is still working", "It waits for this: " + Updater.List(wait) + ".\n\nIt can update and restart by itself when that is done. You can keep using it.", "Update when it's done", s, "Not now")) yes = d.ShowDialog(this) == DialogResult.OK;
            if (yes) SetUpdate(Up.Waiting, upVersion);
        }

        // looked at every ten seconds while it waits
        void WaitedEnough()
        {
            if (UpBusy().Count > 0 || look != null || OwnedForms.Any(f => f.Visible && f.Modal)) { ShowUpdate(); return; }
            GoRestart();
        }

        void GoRestart()
        {
            Save(false);
            string err = UpBeginForTest != null ? UpBeginForTest("window", page.ToString()) : forTest ? "" : Updater.Begin(Application.ExecutablePath, Application.ProductVersion, "window", page);
            if (string.IsNullOrEmpty(err)) return;   // the helper closes Refill in a moment
            upWhy = err; upState = Up.Ready; ShowUpdate(); Flash(err);
        }

        // ------------------------------------------------------------ the button in the side menu
        void DrawUpdate(Graphics g)
        {
            if (!UpdateShown) return;
            var r = (RectangleF)UpdateRect; float round = r.Height / 2;
            bool ready = upState == Up.Ready, getting = upState == Up.Getting;
            Color fill = ready ? Theme.Accent : getting ? Theme.Track : Theme.Inner, ink = ready ? Theme.Ink : Theme.Text;
            if (upOver) fill = Kit.Mix(fill, ready ? Theme.Bg : Theme.Text, .10);
            string say = upOver && getting && upMine ? "Cancel" : getting ? upPct < 0 ? "Getting it" : upPct + "%" : ready ? "Restart" : upState == Up.Waiting ? "Waiting" : "Update";
            string glyph = ready || upState == Up.Waiting ? "\uF729" : "\uE898";
            Kit.Fill(g, r, round, fill);
            Words(ink);
            if (getting && upPct > 0)
            {
                // the white comes in from the left, and the words turn dark where it covers them
                var keep = g.Save();
                g.SetClip(new RectangleF(r.X, r.Y, r.Width * upPct / 100f, r.Height), System.Drawing.Drawing2D.CombineMode.Intersect);
                Kit.Fill(g, r, round, Theme.Accent);
                Words(Theme.Ink);
                g.Restore(keep);
            }
            void Words(Color c)
            {
                double open = NavOpen; int box = S(16);
                var ib = new Rectangle((int)Math.Round(r.X + (r.Width - box) / 2.0 * (1 - open) + S(12) * open), (int)(r.Y + (r.Height - box) / 2), box, box);
                Icons.Draw(g, glyph, ib, c, box, 0.1f, 1.6f * s);
                if (open > .08) Kit.Label(g, say, fNav, new RectangleF(r.X + S(36), r.Y, Math.Max(0, r.Width - S(42)), r.Height), c, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }

        bool UpdateHover(Point p)
        {
            bool on = UpdateShown && UpdateRect.Contains(p);
            if (on != upOver)
            {
                upOver = on; Invalidate(UpdateRect); navTip.Hide(this);
                Hints.Set(navTip, this, !on ? "" : upState == Up.Offer ? "Refill " + upVersion : upState == Up.Ready ? "Refill " + upVersion + " opens after a restart" : upState == Up.Waiting ? "Restarts when Refill is done. Press to stop waiting" : "");
            }
            return on;
        }
        internal void UpPctForTest(int pct) { upMine = true; upPct = pct; SetUpdate(Up.Getting, "3.4"); }
        internal void UpStateForTest(Up now, string v) { upMine = false; SetUpdate(now, v); }
        internal void LookUpdateForTest(bool asked) => LookUpdate(asked);
    }
}
