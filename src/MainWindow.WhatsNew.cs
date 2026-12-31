using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace Refill
{
    partial class MainWindow
    {
        // set by Program when he opened the window himself (not the watcher, not "Convert with Refill")
        public bool NewsOk;

        // once after an update; never over a full-screen app, and never on a first install (Setup.Finish marks it seen)
        void NewsAfterUpdate()
        {
            if (!NewsOk || !SetUp || IsDisposed || QuickWindow.FullScreen()) return;
            var pages = WhatsNew.Unseen(WhatsNew.All, Application.ProductVersion, st.NewsSeen);
            if (pages.Count == 0) return;
            string seen = pages[0].Version.ToString();
            st.NewsSeen = seen;   // seen from the moment it shows: the X counts
            try { Settings.Change(x => { x.NewsSeen = seen; return true; }); } catch (Exception ex) { Log.Crash(ex); }
            ShowNews(pages);
        }

        // Settings > Updates
        void OpenNews()
        {
            var pages = WhatsNew.Newest(WhatsNew.All, Application.ProductVersion);
            if (pages.Count == 0) OpenPath("https://github.com/iiiPingo/refill/releases");
            else ShowNews(pages);
        }

        void ShowNews(List<WhatsNew.Page> pages)
        {
            string go;
            using (var d = new WhatsNewWindow(pages, s)) { d.ShowDialog(this); go = d.Go; }
            if (!string.IsNullOrEmpty(go)) NewsGo(go);
        }

        // Try it: to the feature
        void NewsGo(string go)
        {
            var parts = go.Split(':');
            string what = parts.Length > 1 ? parts[1] : "";
            if (parts[0] == "gallery") { ShowPage(PGallery); galleryFilter = what.Length > 0 ? what : galleryFilter; RefreshGallery(); }
            else if (parts[0] == "history") ShowPage(PHistory);
            else if (parts[0] == "folders") ShowPage(PFolders);
            else if (parts[0] == "setup") ShowPage(PSetup);
            else if (parts[0] == "settings") { ShowPage(SettingsPage); SelectSection(what, true, true); }
        }
        public void NewsGoForTest(string go) => NewsGo(go);
        public string NewsAtForTest => page == SettingsPage ? "settings:" + secKey : page == PFolders ? "folders" : page == PSetup ? "setup" : page.ToString();
        public void NewsAfterUpdateForTest() => NewsAfterUpdate();
    }
}
