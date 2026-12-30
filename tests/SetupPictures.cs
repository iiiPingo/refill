using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Refill;

// Pictures of the Setup screens planned for 3.3.0, for him to say yes or no to. Nothing here is in the app: the look tool's
// order "setup 1..7" lays Refill's own controls over the test window, and none of them do anything.
static partial class Test
{
    static Panel setupPic;

    static void SetupPicture(MainWindow w, int n)
    {
        float s = w.ScaleForTest; int S(float v) => (int)Math.Round(v * s);
        if (setupPic != null) { w.Controls.Remove(setupPic); setupPic.Dispose(); }
        foreach (Control c in w.Controls) c.Visible = false;
        w.NoMenu = true;
        int top = S(38);
        var p = setupPic = new SPanel { BackColor = Theme.Bg, Bounds = new Rectangle(0, top, w.ClientSize.Width, w.ClientSize.Height - top) };
        int col = Math.Min(S(780), p.Width - S(48)), x = (p.Width - col) / 2, foot = p.Height - S(66);
        SLabel Words(string t, Font f, Color c, int y, int h, bool middle = false)
        {
            var l = new SLabel { Text = t, Font = f, ForeColor = c, BackColor = Theme.Bg, AutoSize = false, UseMnemonic = false, Flush = !middle, Bounds = new Rectangle(x, y, col, h), TextAlign = middle ? ContentAlignment.MiddleCenter : ContentAlignment.TopLeft };
            p.Controls.Add(l); return l;
        }
        var body = new SPanel { BackColor = Theme.Bg };
        var k = new PageKit(body, s, S(2));
        Segmented Pick(int at, params string[] items) => new Segmented(s, items) { Index = at };
        void Sw(string name, string note, bool on) => k.Row(name, note, k.Switch(on, null));
        void Head(string title, string sub) { Words(title, Theme.UiTitle(18f), Theme.Text, S(8), S(38)); Words(sub, Theme.Body(10f), Theme.Sub, S(47), S(26)); body.Bounds = new Rectangle(x, S(84), col + S(2), foot - S(84)); }
        p.Controls.Add(body);

        switch (n)
        {
            case 1:
                p.Controls.Add(new SetupArt(s, "logo") { Bounds = new Rectangle((p.Width - S(92)) / 2, S(40), S(92), S(92)) });
                Words("Welcome to Refill", Theme.UiTitle(24f), Theme.Text, S(146), S(46), true);
                Words("New downloads go into the right folder by themselves, and you can undo every move.", Theme.Body(10.5f), Theme.Sub, S(196), S(28), true);
                body.Bounds = new Rectangle(x, S(252), col + S(2), foot - S(252));
                k.Section(null);
                k.Row("Quick setup", "The usual settings. You can change them later.", k.Button("Set it up", null, true));
                k.Row("Step by step", "Six short pages. You can skip any of them.", k.Button("Choose", null));
                k.Row("Restore a backup", "Brings back your settings, rules and history.", k.Button("Pick a file", null));
                Words("Nothing is sorted or changed on this PC until you press Finish.", Theme.Body(9.5f), Theme.Dim, S(500), S(26), true);
                break;
            case 2:
                Head("Sorting", "Where your files go, and when.");
                k.Section(null); k.Wide(new SetupArt(s, "flow") { Height = S(118) });
                k.Section(null);
                k.Row("Files folder", @"C:\Users\You\Refill", k.Button("Change", null));
                var types = new MultiPick(s, "Images", "Videos", "Audio", "Documents", "Archives", "Installers"); for (int i = 0; i < 6; i++) types.Flip(i);
                k.Wide(new SetupArt(s, "label") { Text = "What to sort", Height = S(24) }); k.Wide(types);
                Sw("Sort new downloads by itself", "Files already in Downloads stay where they are.", true);
                k.Row("Wait after a download finishes", "A file has to stop changing for this long first.", Pick(1, "None", "2 min", "10 min", "1 hour"));
                Sw("Start with Windows", "Sorts even with this window closed.", true);
                break;
            case 3:
                Head("Downloads", "Refill can download files, videos and torrents too.");
                k.Section("Saving");
                k.Row("Download folder", "Your Downloads folder, so finished files get sorted.", k.Button("Change", null));
                Sw("Ask where each time", "A small window opens for every new download.", true);
                k.Row("Unzip archives", "Into a folder beside the archive.", Pick(0, "Ask", "Always", "Never"));
                k.Row("Video quality", "What a video link downloads as.", Pick(0, "Best", "1080p", "720p", "Audio", "Ask"));
                k.Section("Faster links");
                k.Row("I use TorBox or Real-Debrid", "Fetches magnets and file-host links faster. Needs your API key.", k.Button("Add a key", null));
                Sw("Catch copied links", "Copy a download link and Refill offers to get it.", false);
                break;
            case 4:
                Head("Popups", "Pick a spot, then press Try it to see a real one.");
                k.Section(null);
                var kinds = new PopupKinds(s, new[] { true, true, true, false, true }) { Says = i => i == 4 ? "Bottom right" : i == 2 ? "Bottom right, until closed" : "Bottom right, " + (i == 0 ? 5 : 8) + " seconds" };
                var screen = new SpotScreen(s); screen.Set("bottom-right", false);
                k.Wide(new PopupsCard(s, screen, kinds));
                k.Section(null);
                k.Row("How long it stays", "Slide to the end to keep it until you close it.", new StayRing(s, 5), new Slider(s, 5 / 15f) { Size = new Size(S(190), S(32)) }, k.Button("Try it", null, true));
                k.Row("Where they go", "One spot for all, or one for each.", Pick(0, "Same for all", "Each its own"));
                break;
            case 5:
                Head("More features", "Turn on what you want. The rest stays off, and Settings has it later.");
                k.Section(null);
                Sw("Converter", "Changes a file's type. Adds Convert with Refill to Explorer's right-click menu.", true);
                Sw("Open zip, 7z and rar", "Double-click to look inside or unpack. Windows asks you to confirm.", true);
                Sw("Open torrents and magnets", "Refill downloads them. Windows asks you to confirm.", false);
                Sw("osu! mode", "Found on this PC. Gets maps and skins, and turns replays into videos.", false);
                Sw("Claude", "Found on this PC. Lets Claude start and check downloads in Refill.", false);
                Sw("Tray icon", "Closing the window keeps Refill by the clock.", false);
                break;
            case 6:
                Head("Look", "This window changes as you pick.");
                k.Section(null);
                k.Row("Theme", "Dark grey, or pure black.", Pick(0, "Dark", "OLED"));
                k.Row("Text size", "How big words and controls are.", Pick(1, "Small", "Normal", "Bigger", "Biggest"));
                k.Section("Glass");
                Sw("Liquid glass", "Clear menus and controls. Off: the flat look.", true);
                k.Row("Motion", "Lively springs into place, Calm slides.", Pick(0, "Lively", "Calm"));
                Sw("Accent colour on the glass", "Off: buttons and switches are off-white.", false);
                var sw = new SwatchRow(s); sw.Width = sw.PreferredWidth;
                k.Row("Accent colour", "For the logo and the glass.", sw);
                break;
            default:
                Head("Ready", "Check your choices, then press Finish.");
                k.Section("Your setup"); k.Wide(new SetupArt(s, "sum") { Height = S(180) });
                k.Section("Last step: your browser");
                k.Wide(new SetupArt(s, "ext") { Height = S(104) });
                k.Row("Browser extension", "Not connected yet. This line changes by itself when it is.", k.Button("Get the extension", null));
                break;
        }
        k.Done();

        if (n > 1)
        {
            FlatBtn B(string t, bool main, int width) { var b = new FlatBtn(t, s, main) { Size = new Size(S(width), S(36)) }; p.Controls.Add(b); return b; }
            var back = B("Back", false, 104); back.Location = new Point(x - back.Inset, foot + S(14));
            var next = B(n == 7 ? "Finish" : "Next", true, 116); next.Location = new Point(x + col - next.Width + next.Inset, foot + S(14));
            if (n < 7) { var skip = B("Skip", false, 92); skip.Location = new Point(next.Left - S(8) - skip.Width, foot + S(14)); }
            p.Controls.Add(new SetupArt(s, "dots") { Step = n - 2, Bounds = new Rectangle((p.Width - S(140)) / 2, foot + S(18), S(140), S(28)) });
        }
        w.Controls.Add(p); p.BringToFront(); k.Layout(); w.SyncGlass(); GlassUi.WakeAll(); Pump(700);
        Console.WriteLine("  setup " + n + ": cards end " + k.Bottom + " of " + body.Height + (k.Bottom - S(16) > body.Height ? "  TOO LONG" : ""));
    }

    // the drawn parts of those pictures
    sealed class SetupArt : MbControl
    {
        readonly string what; public int Step;
        public SetupArt(float scale, string what) : base(scale) { this.what = what; TakesFocus = false; BackColor = Theme.Bg; }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 4 || Height < 4) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; Theme.Back(g, this);
            float one = Math.Max(1, s);
            using (Font name = Theme.Word(10.5f), note = Theme.Body(9f), small = Theme.UiSemi(9f))
                switch (what)
                {
                    case "logo": Theme.DrawGlyphLogo(g, new RectangleF(0, 0, Width, Height), Color.White); break;
                    case "label": Kit.Label(g, Text, name, new RectangleF(0, 0, Width, Height), Theme.Text, Ux.L); break;
                    case "dots":
                        {
                            float d = S(7), gap = S(9), wide = S(20), x = (Width - (5 * d + wide + 5 * gap)) / 2;
                            for (int i = 0; i < 6; i++) { float w = i == Step ? wide : d; Kit.Fill(g, new RectangleF(x, (Height - d) / 2, w, d), d / 2, i == Step ? Theme.Accent : i < Step ? Theme.Sub : Theme.Track); x += w + gap; }
                            break;
                        }
                    case "flow":
                        {
                            // a file in Downloads, and the folder it goes to
                            float bw = S(200), bh = S(76), y = (Height - bh) / 2f; var a = new RectangleF(S(8), y, bw, bh); var b = new RectangleF(Width - bw - S(8), y, bw, bh);
                            Box(g, a, Glyphs.Of(Kind.Images), "Holiday photo.jpg", "In Downloads", name, note, one);
                            Box(g, b, Glyphs.Folder, "Images", @"C:\Users\You\Refill", name, note, one);
                            float cy = Height / 2f, x1 = a.Right + S(20), x2 = b.X - S(20);
                            for (float x = x1; x < x2 - S(16); x += S(14)) Kit.Fill(g, new RectangleF(x, cy - one, S(7), 2 * one), one, Theme.Track);
                            Kit.Lines(g, Theme.Sub, 2 * one, new[] { new PointF(x2 - S(7), cy - S(6)), new PointF(x2, cy), new PointF(x2 - S(7), cy + S(6)) });
                            string t = "after 2 minutes"; float tw = Ux.Wide(t, note) + S(24); var pill = new RectangleF((x1 + x2 - tw) / 2, cy - S(14), tw, S(28));
                            Kit.Fill(g, pill, S(14), Theme.Card); Kit.Stroke(g, pill, S(14), Theme.Border, one); Kit.Label(g, t, note, pill, Theme.Sub, Ux.C);
                            break;
                        }
                    case "sum":
                        {
                            var rows = new[] { new[] { "Sorting", @"Into C:\Users\You\Refill, 2 minutes after a download" }, new[] { "Downloads", "Asks where each time, best video quality" }, new[] { "Popups", "Bottom right, copied links off" }, new[] { "More features", "Converter, archives" }, new[] { "Look", "Dark, normal text, liquid glass" } };
                            float h = Height / 5f;
                            for (int i = 0; i < 5; i++)
                            {
                                float y = i * h;
                                if (i > 0) Kit.Line(g, Theme.Border, one, 0, y, Width, y);
                                Kit.Label(g, rows[i][0], name, new RectangleF(0, y, S(140), h), Theme.Text, Ux.L);
                                Kit.Label(g, rows[i][1], note, new RectangleF(S(150), y, Width - S(230), h), Theme.Sub, Ux.L);
                                Kit.Label(g, "Change", small, new RectangleF(Width - S(70), y, S(66), h), Theme.AccentText, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                            }
                            break;
                        }
                    case "ext":
                        {
                            var t = new[] { new[] { "Get the extension", "Refill opens its folder and your browser's extensions page." }, new[] { "Turn on Developer mode", "The switch in a corner of that page." }, new[] { "Press Load unpacked", "Pick the folder Refill opened." } };
                            float gap = S(12), w = (Width - 2 * gap) / 3;
                            for (int i = 0; i < 3; i++)
                            {
                                var r = new RectangleF(i * (w + gap) + .5f, .5f, w - 1, Height - 1);
                                Kit.Fill(g, r, S(12), Theme.Inner); Kit.Stroke(g, r, S(12), Theme.Border, one);
                                var dot = new RectangleF(r.X + S(12), r.Y + S(11), S(22), S(22));
                                Kit.Fill(g, dot, S(11), Theme.Accent); Kit.Label(g, (i + 1).ToString(), small, dot, Theme.Ink, Ux.C);
                                Kit.Label(g, t[i][0], small, new RectangleF(dot.Right + S(8), dot.Y, r.Right - dot.Right - S(14), dot.Height), Theme.Text, Ux.L);
                                Kit.Label(g, t[i][1], note, new RectangleF(r.X + S(12), dot.Bottom + S(8), r.Width - S(22), r.Bottom - dot.Bottom - S(12)), Theme.Sub, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                            }
                            break;
                        }
                }
        }
        void Box(Graphics g, RectangleF r, string glyph, string t, string sub, Font name, Font note, float one)
        {
            Kit.Fill(g, r, S(14), Theme.Inner); Kit.Stroke(g, r, S(14), Theme.Border, one);
            Icons.Draw(g, glyph, new RectangleF(r.X + S(12), r.Y, S(28), r.Height), Theme.Text, S(24));
            Kit.Label(g, t, name, new RectangleF(r.X + S(50), r.Y + S(16), r.Width - S(56), S(22)), Theme.Text, Ux.L);
            Kit.Label(g, sub, note, new RectangleF(r.X + S(50), r.Y + S(38), r.Width - S(56), S(20)), Theme.Dim, Ux.L);
        }
    }
}
