using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // The side menu's rows, top to bottom: the pages used every day, then Manage, a header that slides open over
    // Setup, Folders, Clean up, Left alone and History, then Settings.
    partial class MainWindow
    {
        const int ManageRow = 900;   // the header's place among the page numbers; it is no page
        static readonly int[] managed = { PSetup, PFolders, PCleanup, PLeft, PHistory, PEveryday };
        static readonly int[] daily = { 0, 1, PGallery, PStats, ConvertPage, OsuPage };
        static bool InManage(int i) => Array.IndexOf(managed, i) >= 0;
        Tween manageT;
        int manageTurns;   // a new number each time it opens or closes: the glass highlight then goes along with its row
        bool ManageOpen => st.NavManage;
        double ManageT => manageT == null ? (ManageOpen ? 1 : 0) : Math.Max(0, Math.Min(1, manageT.Value));   // 0 closed, 1 open

        // a page that is switched on (the rules live on Folders)
        bool NavShown(int i) => i != PRules && (i != ConvertPage || st.Cv.On) && (i != OsuPage || osuOn);
        int ManageAt => daily.Count(NavShown);

        // the row a page's highlight rests on once nothing moves: a page inside the closed Manage is on its header
        int NavSlot(int i)
        {
            if (i == ManageRow) return ManageAt;
            if (i == PRules) i = PFolders;
            int k = Array.IndexOf(managed, i);
            if (k >= 0) return ManageOpen ? ManageAt + 1 + k : ManageAt;
            if (i == SettingsPage) return ManageAt + 1 + (ManageOpen ? managed.Length : 0);
            return daily.TakeWhile(x => x != i).Count(NavShown);
        }

        // where a row is this moment, in rows: the group comes out from under its header like a drawer
        double NavAt(int i)
        {
            if (i == PRules) i = PFolders;
            int k = Array.IndexOf(managed, i);
            if (k >= 0) return ManageAt + 1 + k - managed.Length * (1 - ManageT);
            return i == SettingsPage ? ManageAt + 1 + managed.Length * ManageT : NavSlot(i);
        }
        double NavLensAt(int i) => InManage(i) || i == PRules ? Math.Max(ManageAt, NavAt(i)) : NavAt(i);
        // the highlight glides between resting rows; this is how far its row still is from resting
        bool lensRides;   // it moves with its row (a click on the header); on a jump it glides to where the row will be
        double NavDrift => !lensRides ? 0 : NavLensAt(page) - NavSlot(page);

        // the rows sit 40 apart, closer when a short window has every row to show
        double NavPitch
        {
            get
            {
                double room = Math.Max(1, ClientSize.Height - NavY - S(UpdateWanted ? 56 : 8)), closed = ManageAt + 2, all = closed + managed.Length;
                double Fit(double rows) => Math.Max(S(24), Math.Min(S(40), room / rows));
                return Ease.Lerp(Fit(closed), Fit(all), ManageT);
            }
        }
        int NavY => LogoY + S(56);   // where the rows start, under the logo
        int NavRowH => (int)Math.Min(S(34), NavPitch - S(2));
        Rectangle NavItem(int i)
        {
            int inset = InManage(i) ? (int)Math.Round(S(10) * NavOpen) : 0;   // the group's pages stand a little in
            return new Rectangle(NavPad + inset, NavY + (int)Math.Round(NavAt(i) * NavPitch), NavW - 2 * NavPad - inset, NavRowH);
        }
        RectangleF NavLens(double slot)
        {
            float inset = InManage(page) ? (float)(S(10) * NavOpen * Math.Max(0, Math.Min(1, slot - ManageAt))) : 0;
            return new RectangleF(NavPad + inset, (float)(NavY + slot * NavPitch), NavW - 2 * NavPad - inset, NavRowH);
        }
        // the part of the menu the drawer shows, under the header and above Settings
        Rectangle ManageDrawer
        {
            get
            {
                int top = NavItem(ManageRow).Bottom + 1, end = NavY + (int)Math.Round(NavAt(SettingsPage) * NavPitch);
                return new Rectangle(0, top, NavW, Math.Max(0, end - top));
            }
        }
        IEnumerable<int> NavRows()
        {
            foreach (int i in daily) if (NavShown(i)) yield return i;
            if (ManageT > 0) foreach (int i in managed) yield return i;
            yield return ManageRow;
            yield return SettingsPage;
        }
        int NavHit(Point p)
        {
            if (p.X >= NavW || !SetUp) return -1;
            foreach (int i in NavRows()) if (NavItem(i).Contains(p) && (!InManage(i) || ManageDrawer.Contains(p))) return i;
            return -1;
        }
        string NavName(int i) => i == ManageRow ? "Manage" : pages[i];
        string NavGlyph(int i) => i == ManageRow ? Glyphs.Manage : navGlyphs[i];
        // the header is lit while the page in view is tucked away inside it
        bool NavOn(int i) => i == ManageRow ? InManage(page) && !ManageOpen : i == page;

        // a chevron that turns from pointing right to pointing down as the group opens
        PointF[] ManageChevron(Rectangle r)
        {
            float cx = (float)(r.Right - S(14)), cy = r.Y + r.Height / 2f, a = (float)(ManageT * Math.PI / 2), u = 4 * s;
            PointF At(float x, float y) => new PointF(cx + (float)(x * Math.Cos(a) - y * Math.Sin(a)), cy + (float)(x * Math.Sin(a) + y * Math.Cos(a)));
            return new[] { At(-u / 2, -u), At(u / 2, 0), At(-u / 2, u) };
        }

        // keep = remembered for next time (a click); a jump to a page inside only opens it for now
        public void OpenManage(bool open, bool keep = true)
        {
            if (st.NavManage == open) return;
            double from = ManageT;
            st.NavManage = open; lensRides = keep;
            if (keep) { manageTurns++; Save(false); }
            if (manageT == null) { manageT = new Tween(from, ManageStep); }
            if (keep) pillT?.Snap(NavSlot(page));
            if (!Anim.Enabled || !Visible || forTest && !FadeForTest) manageT.Snap(open ? 1 : 0);
            else manageT.To(open ? 1 : 0, Kit.Slide);   // turned round half way, it goes back from where it is
            ManageStep();
        }
        void ManageStep() { if (!IsDisposed) Invalidate(new Rectangle(0, 0, NavW + 1, ClientSize.Height)); }
        public int PageNowForTest => page;
        public void osuForTest(bool on) { osuOn = on; Invalidate(); }
        public bool ManageOpenForTest => ManageOpen;
        public double ManageForTest => ManageT;
        public int NavHitForTest(Point p) => NavHit(p);

        // Ctrl+1 to Ctrl+9: the side menu's rows as they stand (Manage opens or closes)
        int PageAt(int slot)
        {
            foreach (int i in NavRows()) if ((!InManage(i) || ManageOpen) && NavSlot(i) == slot) return i;
            return -1;
        }
        void NavPress(int i) { if (i == ManageRow) OpenManage(!ManageOpen); else ShowPage(i); }

        public bool NavShownForTest(int i) => NavShown(i);
        public int NavSlotForTest(int i) => NavSlot(i);
    }
}
