using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    // Try a file name, Back up and Restore, Copy report, and "Start at…" for a download.
    partial class MainWindow
    {
        void TryName()
        {
            using (var d = new TryDialog(n => engine.Preview(n), s)) d.ShowDialog(this);
        }

        void BackUp()
        {
            using (var d = new SaveFileDialog { Title = "Back up Refill", Filter = "Refill backup (*.zip)|*.zip", FileName = "Refill backup " + DateTime.Now.ToString("yyyy-MM-dd") + ".zip" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                Save(false);
                string err = Backup.Save(d.FileName);
                DarkDialog.Tell(this, err == null ? "Backed up" : "Couldn't back up", err ?? "Your settings, rules and history are in " + Path.GetFileName(d.FileName) + ". Keys for TorBox or Real-Debrid don't carry to another PC.", s);
            }
        }

        void Restore()
        {
            using (var d = new OpenFileDialog { Title = "Restore a Refill backup", Filter = "Refill backup (*.zip)|*.zip" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                using (var c = new DarkConfirm("Restore this backup?", "It replaces your settings, rules and history. Refill closes now and uses them when you open it again. The current ones are kept beside them.", "Restore", s))
                    if (c.ShowDialog(this) != DialogResult.OK) return;
                string err = Backup.Prepare(d.FileName);
                if (err != null) { DarkDialog.Tell(this, "Couldn't restore", err, s); return; }
                try { Native.PostMessage(Native.HWND_BROADCAST, Native.WM_EXIT, IntPtr.Zero, IntPtr.Zero); } catch (Exception hid) { Log.Hidden(hid); }
            }
        }

        void CopyReport()
        {
            try
            {
                Clipboard.SetText(BugReport.Build(Application.ProductVersion));
                DarkDialog.Tell(this, "Report copied", "Paste it into a message. Keys, passwords, links and your Windows user name are left out. Folder and file names are in it, so read it first if that matters.", s);
            }
            catch (Exception ex) { DarkDialog.Tell(this, "Couldn't copy it", ex.Message, s); }
        }

        void StartAtPick(string id, string name)
        {
            using (var d = new DarkInput("Start at", "When should " + Clip(name) + " start? Type a time such as 02:00 or 11:30 pm. The PC needs to be on.", "02:00", "Set", s))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var when = Downloads.ParseStart(d.Value, DateTime.Now);
                if (when == null) { DarkDialog.Tell(this, "That isn't a time", "Type it like 02:00 or 11:30 pm.", s); return; }
                DlDo(() => Downloads.StartAt(id, when.Value.ToUniversalTime()));
                if (!forTest) Watcher.EnsureRunning();   // it is what starts the download at that time
            }
        }
    }

    // type a file name, see where Refill would put it
    class TryDialog : DarkDialog
    {
        public TryDialog(Func<string, string> answer, float s) : base("Try a file name", s, 250)
        {
            var box = new DarkBox(s) { Location = new Point(S(24), S(66)), Size = new Size(S(412), S(36)) };
            var says = new SLabel { Text = "", Font = Theme.Body(9.5f), ForeColor = Theme.Sub, Location = new Point(S(24), S(114)), Size = new Size(S(412), S(70)), BackColor = Theme.Bg, UseMnemonic = false };
            Controls.Add(box); Controls.Add(says);
            var done = new FlatBtn("Close", s, true) { Location = new Point(S(460 - 24 - 130), S(196)), Width = S(130) };
            done.Click += (o, e) => { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(done);
            box.Box.TextChanged += (o, e) => says.Text = answer(box.Box.Text.Trim());
            says.Text = answer("");
            Shown += (o, e) => box.Box.Focus();
        }
    }
}
