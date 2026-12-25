using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Refill
{
    static partial class Theme
    {
        // ---------------------------------------------------------------- palettes: Dark (default), OLED (theme= in settings.ini)
        static Palette p;
        public static Palette P { get => p ?? (p = Palette.For(ThemeMode.Dark)); private set => p = value; }
        public static ThemeMode Mode => P.Mode;
        // there is no light theme any more: kept (always false) so code written against it still builds
        public static bool IsLight => false;

        public static Color Bg => P.Bg;               // page canvas
        public static Color Nav => P.Nav;             // left side menu
        public static Color Card => P.Card;           // cards, buttons, active nav pill
        public static Color CardSoft => P.CardSoft;   // disabled button, dim icon tile
        public static Color CardHi => P.CardHi;       // button hover
        public static Color CardHover => P.CardHover; // card hover, button pressed
        public static Color Field => P.Field;         // inputs
        public static Color Border => P.Border;
        public static Color Hairline => P.Hairline;   // 1px edge round cards and buttons (OLED, Light); empty = none (Dark)
        public static Color Text => P.Text;
        public static Color Sub => P.Sub;
        public static Color Dim => P.Dim;
        public static Color Track => P.Track;
        public static Color Red => P.Red;
        public static Color NavHover => P.NavHover;
        public static Color Btn => P.Btn;             // small hover buttons on list rows
        public static Color BtnHover => P.BtnHover;
        public static Color Chip => P.Chip;           // Open button on folder cards
        public static Color MenuBack => P.MenuBack;
        public static Color MenuHi => Kit.Mix(P.Hover, Accent, .2);   // the kit menu's highlight: Hover tinted 20% with the accent
        public static Color MenuSep => P.MenuSep;
        public static Color MenuEdge => P.MenuEdge;
        // DrinkUIKit's own tokens
        public static Color Inner => P.Inner;         // fields, raised parts inside a card, the chosen nav row
        public static Color Raised => P.Raised;       // menus, popups, toasts, tooltips
        public static Color KitEdge => P.KitEdge;     // their outline
        public static Color Green => P.Green;
        // text drawn on an accent fill (the kit's Ink): near black on a light accent, white on a dark one
        public static Color Ink => Kit.Ink(Accent);
        // text and glyphs drawn over a picture (gallery overlays): always light
        public static readonly Color OnPicture = Color.FromArgb(242, 242, 242);

        // accent colour: honey by default, changeable in Settings
        public static readonly Color DefaultAccent = Color.FromArgb(242, 193, 78);   // #F2C14E
        // the picked colour. While liquid glass is on the controls use a plain off-white instead (unless that is turned off);
        // the logo and the window icons follow what the controls show: see LogoCup
        public static Color Picked { get; private set; } = DefaultAccent;
        static readonly Color OffWhite = Color.FromArgb(0xEC, 0xEC, 0xEC);
        public static Color Accent => GlassUi.Mono ? OffWhite : Picked;
        public static Color AccentHover => Mix(Accent, Color.White, 0.22f);
        public static Color AccentSoft => Color.FromArgb(40, Accent);
        // accent used as text or a thin glyph (the kit's AccentText): lifted when dim
        public static Color AccentText => Kit.AccentText(Accent, false);

        public static ThemeMode ParseMode(string s)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "oled": return ThemeMode.Oled;
                default: return ThemeMode.Dark;
            }
        }

        public static string ModeName(ThemeMode m) => m == ThemeMode.Oled ? "oled" : "dark";

        public static void SetMode(ThemeMode m) => P = Palette.For(m);

        // Windows 11 title bar: dark or light caption buttons, caption and border colours
        public static void ApplyTitleBar(IntPtr h, Color? darkCaption = null)
        {
            if (h == IntPtr.Zero) return;
            try
            {
                int dark = 1;
                Native.DwmSetWindowAttribute(h, 20, ref dark, 4);              // DWMWA_USE_IMMERSIVE_DARK_MODE
                // the caption takes the page's own colour, so the title bar melts into the window and reads as one piece
                // (in the side menu's colour it showed as a separate bar over the page)
                int cap = ColorRef(darkCaption ?? CaptionColor), border = ColorRef(WindowEdge);
                Native.DwmSetWindowAttribute(h, 35, ref cap, 4);               // DWMWA_CAPTION_COLOR
                Native.DwmSetWindowAttribute(h, 34, ref border, 4);            // DWMWA_BORDER_COLOR
                int text = unchecked((int)0xFFFFFFFF);  // DWMWA_TEXT_COLOR: default
                Native.DwmSetWindowAttribute(h, 36, ref text, 4);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // the title bar's colour and the window's outline, kept here so a check can hold them to the page
        public static Color CaptionColor => P.Bg;
        public static Color WindowEdge => Kit.Mix(P.Bg, Palette.Over(P.Bg, P.Border), .6);

        public static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);
        // Windows draws a window's border colour solid: it has no see-through. Border is a see-through white (or black on
        // Light), so passing it straight in gave the popup and the Quick window a bright white outline. Blend it first.
        public static int EdgeRef(Color under) => ColorRef(Palette.Over(under, Border));

        // a card: a pane of tinted glass over the page's gradient, with a lit top edge (every theme)
        public static void Tile(Graphics g, RectangleF r, Color c, float rad, float scale)
        {
            Fill(g, r, c, rad);
            Lit(g, r, rad, scale);
        }

        // the edge round a raised surface: brighter along the top, as if lit from above
        public static void Lit(Graphics g, RectangleF r, float rad, float scale)
        {
            if (r.Width < 2 || r.Height < 2 || GlassPen.Busy) return;
            var e = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            using (var p = Round(e, rad))
            using (var b = new LinearGradientBrush(new RectangleF(e.X, e.Y - 1, e.Width, e.Height + 2), P.EdgeTop, P.EdgeBottom, 90f))
            using (var pen = new Pen(b, Math.Max(1, scale)))
                g.DrawPath(pen, p);
        }

        // the family colours (the same swatches every app offers)
        public static readonly Color[] Presets =
        {
            DefaultAccent,                      // honey
            Color.FromArgb(217, 154, 98),       // Echoa cocoa
            Color.FromArgb(76, 168, 255),       // blue
            Color.FromArgb(61, 219, 176),       // mint
            Color.FromArgb(95, 208, 104),       // Juice green
            Color.FromArgb(255, 138, 61),       // Pulp tangerine
            Color.FromArgb(208, 100, 74),       // Pour terracotta
            Color.FromArgb(242, 95, 92),        // cherry red
            Color.FromArgb(255, 92, 158),       // Fizz pink
            Color.FromArgb(176, 124, 255),      // ube
            Color.FromArgb(200, 200, 200),      // silver
        };

        public static void SetAccent(Color c)
        {
            c = Color.FromArgb(255, c.R, c.G, c.B);
            Picked = c;
        }

        public static Color Mix(Color a, Color b, float t) =>
            Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

        public static string Hex(Color c) => "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");

        public static bool TryHex(string s, out Color c)
        {
            c = DefaultAccent;
            s = (s ?? "").Trim().TrimStart('#');
            if (s.Length != 6 || !int.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out int v)) return false;
            c = Color.FromArgb(255, (v >> 16) & 255, (v >> 8) & 255, v & 255);
            return true;
        }

        public static readonly string IconFont = FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
        // fallback when Lexend can't be loaded
        static readonly string UiFamily = FontExists("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
        static readonly string UiSemiFamily = FontExists("Segoe UI Variable Text Semibold") ? "Segoe UI Variable Text Semibold"
            : FontExists("Segoe UI Semibold") ? "Segoe UI Semibold" : null;
        static readonly string UiDisplaySemi = FontExists("Segoe UI Variable Display Semibold") ? "Segoe UI Variable Display Semibold" : null;

        // Lexend (built into the exe): Medium for normal text, Bold for names, headings and buttons
        // the window's zoom (Settings > Zoom, Ctrl + wheel); fonts follow it, layout follows MainWindow's scale
        public static float Zoom = 1f;
        public static Font SymbolFont(float size) => new Font(IconFont, size * Zoom);
        // small grey lines go up more than the rest so they read (the window's own size steps come from Zoom)
        static float Sized(float size) => (size < 10 ? size + (10 - size) * .6f : size) * Zoom;
        // Two faces with the glass on, by what the words are for (the flat look is Lexend throughout):
        //   the serif: titles, names, tabs, buttons, the side menu and the first level of a menu (Word, UiSemi, UiTitle; Ui is its
        //   lighter cut, for a name whose found letters are bold)
        //   Lexend: comments, details, sentences, figures in a line of details, what is typed, side menus (Body)
        public static Font Ui(float size) { size = Sized(size); return AppFonts.Make(AppFonts.Text, size, false) ?? new Font(UiFamily, size); }
        public static Font Word(float size) => GlassUi.On ? UiSemi(size) : Ui(size);
        // Lexend's small letters are taller than the serif's at the same size: a touch smaller looks the same and takes no more room
        public static Font Body(float size)
        {
            size = Sized(size) * (GlassUi.On ? .94f : 1);
            return AppFonts.Make(AppFonts.Medium, size, false) ?? new Font(UiFamily, size);
        }
        public static Font UiSemi(float size) => UiSemiRaw(Sized(size));
        static Font UiSemiRaw(float size) => AppFonts.Make(AppFonts.Strong, size, true)
            ?? (UiSemiFamily != null ? new Font(UiSemiFamily, size) : new Font(UiFamily, size, FontStyle.Bold));
        public static Font UiTitle(float size) { size = Sized(size); return AppFonts.Make(AppFonts.Strong, size, true)
            ?? (UiDisplaySemi != null ? new Font(UiDisplaySemi, size) : UiSemiRaw(size)); }

        // Segoe Fluent Icons / MDL2 glyphs
        public const string GPlay = "\uE768", GStop = "\uE71A", GFolder = "\uE8B7", GData = "\uE8F1", GLog = "\uE8A5",
            GSearch = "\uE721", GWarn = "\uE7BA", GRefresh = "\uE72C", GApps = "\uE71D", GSettings = "\uE713";

        static bool FontExists(string name)
        {
            try { using (var f = new Font(name, 10)) return f.Name == name; } catch { return false; }
        }

        public static void DrawIcon(Graphics g, Image img, Rectangle r, float opacity)
        {
            if (Kit.Rec(g, q => q.Picture(img, r, 0, opacity))) return;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            if (opacity >= 0.999f) { g.DrawImage(img, r); return; }
            using (var ia = new System.Drawing.Imaging.ImageAttributes())
            {
                ia.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = opacity });
                g.DrawImage(img, r, 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, ia);
            }
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d < 1) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Fill(Graphics g, RectangleF r, Color c, float rad)
        {
            if (r.Width < 1 || r.Height < 1) return;
            if (Kit.Rec(g, q => q.Fill(r, rad, Glass(c)))) return;
            using (var p = Round(r, rad)) using (var b = new SolidBrush(Glass(c))) g.FillPath(b, p);
        }

        public static void Stroke(Graphics g, RectangleF r, Color c, float rad, float w = 1)
        {
            if (Kit.Rec(g, q => q.Ring(r, rad, c, w))) return;
            using (var p = Round(r, rad)) using (var pen = new Pen(c, w)) g.DrawPath(pen, p);
        }

        public static void Disc(Graphics g, PointF c, float r, Color col)
        {
            Kit.Dot(g, col, c.X - r, c.Y - r, 2 * r, 2 * r);
        }

        // ---------------------------------------------------------------- logo: the folder cup (white tab, black tile, the cup in the accent)
        // Drawn in code (the same shapes as logo/make_ico.py). The exe's own icon file is always the gold one.
        public static readonly Color LogoTile = Color.FromArgb(0x11, 0x11, 0x11), LogoGold = Color.FromArgb(0xF7, 0xC9, 0x48);
        // the cup: gold with the default accent, white while the controls are plain black and white, else the accent (a dark one
        // lifted until it shows on the black tile)
        public static Color LogoCup => GlassUi.Mono ? Color.White : Picked.ToArgb() == DefaultAccent.ToArgb() ? LogoGold : Kit.AccentText(Picked, false);
        static readonly Dictionary<long, Bitmap> logos = new Dictionary<long, Bitmap>();
        static Icon appIcon;
        static Color appIconCup;

        // the window / taskbar / tray icon in the logo's colour of the moment: the exe's own for gold, drawn here for any other
        public static Icon AppIcon
        {
            get
            {
                lock (logos)
                {
                    var cup = LogoCup;
                    if (appIcon != null && appIconCup == cup) return appIcon;
                    try
                    {
                        if (cup.ToArgb() == LogoGold.ToArgb()) using (var st = typeof(Theme).Assembly.GetManifestResourceStream("refill.ico")) appIcon = new Icon(st);
                        else using (var st = new MemoryStream(IconFile(cup))) appIcon = new Icon(st);
                    }
                    catch (Exception hid) { Log.Hidden(hid); if (appIcon == null) appIcon = SystemIcons.Application; }
                    appIconCup = cup;
                    return appIcon;
                }
            }
        }

        // the accent changed: every open window that wears the logo takes the new one, then the old icon is let go
        public static void FreshIcons()
        {
            Icon old; lock (logos) old = appIcon;
            var now = AppIcon;
            if (old == null || ReferenceEquals(old, now)) return;
            bool all = true;
            foreach (var f in System.Windows.Forms.Application.OpenForms.Cast<System.Windows.Forms.Form>().ToList())
                try
                {
                    if (f.IsDisposed) continue;
                    if (f.InvokeRequired) { all = false; f.BeginInvoke((Action)(() => { try { if (ReferenceEquals(f.Icon, old)) f.Icon = now; f.Invalidate(true); } catch (Exception hid) { Log.Hidden(hid); } })); continue; }
                    if (ReferenceEquals(f.Icon, old)) f.Icon = now;
                    f.Invalidate(true);
                }
                catch (Exception hid) { all = false; Log.Hidden(hid); }
            if (all && !ReferenceEquals(old, SystemIcons.Application)) old.Dispose();   // else .NET frees its handle once nothing holds it
        }

        // an .ico file in memory: one 32 bit picture for each size Windows asks for
        static byte[] IconFile(Color cup)
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128 };
            var parts = sizes.Select(px =>
            {
                using (var b = RenderLogo(px, cup)) using (var m = new MemoryStream()) using (var w = new BinaryWriter(m))
                {
                    int mask = (px + 31) / 32 * 4;
                    w.Write(40); w.Write(px); w.Write(px * 2); w.Write((short)1); w.Write((short)32); w.Write(0); w.Write(px * px * 4 + mask * px); w.Write(0L); w.Write(0L);
                    for (int y = px - 1; y >= 0; y--) for (int x = 0; x < px; x++) w.Write(b.GetPixel(x, y).ToArgb());
                    w.Write(new byte[mask * px]);
                    w.Flush();
                    return m.ToArray();
                }
            }).ToArray();
            using (var m = new MemoryStream()) using (var w = new BinaryWriter(m))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int at = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)sizes[i]); w.Write((byte)sizes[i]); w.Write((short)0); w.Write((short)1); w.Write((short)32); w.Write(parts[i].Length); w.Write(at);
                    at += parts[i].Length;
                }
                foreach (var p in parts) w.Write(p);
                w.Flush();
                return m.ToArray();
            }
        }

        // a drawn logo, kept by size and colour; trying many colours doesn't pile them up
        static Bitmap Kept(Dictionary<long, Bitmap> kept, int px, Color cup, Func<Bitmap> draw)
        {
            lock (logos)
            {
                long key = ((long)px << 32) | (uint)cup.ToArgb();
                if (kept.TryGetValue(key, out var bmp)) return bmp;
                if (kept.Count >= 24) kept.Clear();   // one may still be on its way to the screen, so they are only let go
                return kept[key] = draw();
            }
        }

        // a colour per type, for the small tiles on download rows (fixed hues that read on every theme)
        public static Color KindTint(Kind k)
        {
            Color c;
            switch (k)
            {
                case Kind.Images: case Kind.PFPs: c = Color.FromArgb(0x3D, 0xC2, 0xA6); break;
                case Kind.Logos: c = Color.FromArgb(0x8F, 0xB2, 0xFF); break;
                case Kind.Videos: c = Color.FromArgb(0xB0, 0x7C, 0xFF); break;
                case Kind.Audio: c = Color.FromArgb(0xFF, 0x6F, 0xA8); break;
                case Kind.Archives: c = Color.FromArgb(0xF2, 0xB9, 0x4E); break;
                case Kind.Documents: c = Color.FromArgb(0x5A, 0xA9, 0xFF); break;
                case Kind.Installers: c = Color.FromArgb(0x5F, 0xD0, 0x68); break;
                case Kind.Folders: c = Color.FromArgb(0xD9, 0xA0, 0x62); break;
                default: c = Color.FromArgb(0xA0, 0xA0, 0xA8); break;
            }
            // on the black and white glass a type is told by its picture; with the accent on it has its colour back
            return GlassUi.Mono ? Color.FromArgb(0xDC, 0xDC, 0xE2) : c;
        }

        // the 1px lines between the menu and the pages and under the title bar
        public static Color Edge => Hairline;
        // the sidebar's glyph
        public static Color LogoInk => Color.White;
        static readonly Dictionary<long, Bitmap> glyphs = new Dictionary<long, Bitmap>();

        // the Refill folder on its own, no tile (the sidebar header)
        public static void DrawGlyphLogo(Graphics g, RectangleF r, Color c)
        {
            try
            {
                int px = Math.Max(8, (int)Math.Ceiling(Math.Max(r.Width, r.Height)));
                var cup = LogoCup;
                var bmp = Kept(glyphs, px, cup, () => RenderGlyph(px, c, cup));   // the tab is always white
                if (Kit.Rec(g, q => q.Picture(bmp, r))) return;
                var old = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(bmp, r);
                g.InterpolationMode = old;
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        // the mark without its tile: the tab and the cup in the given colours, as large as the square allows
        public static Bitmap RenderGlyph(int px, Color c, Color cup)
        {
            int n = px * 4;
            float k = n / 87f;   // the mark is 81 wide and 87 high, from (10, 8)
            using (var big = new Bitmap(n, n, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(big))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    Mark(g, (n - 81 * k) / 2 - 10 * k, -8 * k, k, c, cup, false);
                }
                return Smaller(big, px);
            }
        }

        public static void DrawLogo(Graphics g, RectangleF r)
        {
            try
            {
                int px = Math.Max(8, (int)Math.Ceiling(Math.Max(r.Width, r.Height)));
                var cup = LogoCup;
                var bmp = Kept(logos, px, cup, () => RenderLogo(px, cup));
                if (Kit.Rec(g, q => q.Picture(bmp, r))) return;
                var old = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(bmp, r);
                g.InterpolationMode = old;
            }
            catch { Fill(g, r, Card, r.Width * 0.24f); }
        }

        // the mark on its tile, drawn 4x and scaled down (smooth edges); small sizes get a bigger mark
        public static Bitmap RenderLogo(int px, Color cup)
        {
            int n = px * 4;
            using (var big = new Bitmap(n, n, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(big))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    using (var path = Round(new RectangleF(0, 0, n - 1, n - 1), n * 0.24f))
                    using (var b = new SolidBrush(LogoTile))
                        g.FillPath(b, path);
                    float u = n / 100f;
                    if (px <= 24) Mark(g, 8 * u, 7 * u, .83f * u, Color.White, cup, Pale(cup));
                    else Mark(g, 17 * u, 16 * u, .66f * u, Color.White, cup, Pale(cup) && px <= 48);
                }
                return Smaller(big, px);
            }
        }

        static Bitmap Smaller(Bitmap big, int px)
        {
            var outp = new Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(outp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                g.DrawImage(big, new Rectangle(0, 0, px, px));
            }
            return outp;
        }

        // a cup as light as the tab: nothing but the line between them tells the two apart, so small sizes get a wider one
        static bool Pale(Color cup) => Math.Min(cup.R, Math.Min(cup.G, cup.B)) > 180;

        // the two shapes on a 100 unit square, moved by (x, y) and scaled by k
        static void Mark(Graphics g, float x, float y, float k, Color tab, Color cup, bool wideGap)
        {
            using (var b = new SolidBrush(tab))
            using (var p = Shape(x, y, k, "M 10.5 16 Q 10 8 18 8 L 41 8 Q 46 8 48.5 12 L 52 18 L 84 18 Q 91.5 18 91 25 L 90 35 Q 75 42 60 36 Q 38 27 13 37 Z"))
                g.FillPath(b, p);
            using (var b = new SolidBrush(cup))
            using (var p = Shape(x, y, k, "M 14.2 47 Q 38 37 57 45 Q 74 52 88.7 46 L 83 88 Q 82 95 75 95 L 28 95 Q 21 95 20 88 Z"))
                g.FillPath(b, p);
            if (wideGap)
                using (var pen = new Pen(LogoTile, 9 * k))
                using (var p = Shape(x, y, k, "M 4 51 Q 38 37 57 45 Q 74 52 98 43"))
                    g.DrawPath(pen, p);
        }

        // the SVG's M, L, Q and Z, which is all the mark uses
        static GraphicsPath Shape(float x, float y, float k, string d)
        {
            var t = d.Split(' ');
            var path = new GraphicsPath();
            int i = 0;
            PointF Next() => new PointF(x + k * float.Parse(t[i++], System.Globalization.CultureInfo.InvariantCulture), y + k * float.Parse(t[i++], System.Globalization.CultureInfo.InvariantCulture));
            var at = PointF.Empty;
            while (i < t.Length)
            {
                string op = t[i++];
                if (op == "M") at = Next();
                else if (op == "L") { var to = Next(); path.AddLine(at, to); at = to; }
                else if (op == "Q")
                {
                    var c = Next(); var to = Next();
                    path.AddBezier(at, new PointF(at.X + 2f / 3 * (c.X - at.X), at.Y + 2f / 3 * (c.Y - at.Y)), new PointF(to.X + 2f / 3 * (c.X - to.X), to.Y + 2f / 3 * (c.Y - to.Y)), to);
                    at = to;
                }
                else path.CloseFigure();
            }
            return path;
        }
    }

    enum ThemeMode { Dark, Oled }

    // every colour the UI draws with, per theme (Minibar's names). 1.4: the premium look. The page is a deep gradient lit by
    // the accent; cards, buttons and pills are panes of glass over it (Glass* are see-through, drawn by Theme.Fill and
    // Theme.Tile). Bg, Card, CardHi and the rest stay as solid stand-ins: a control's BackColor says which surface it sits on,
    // and Theme.Backdrop paints that surface behind it.
    sealed class Palette
    {
        public ThemeMode Mode;
        public Color Bg, Nav, Card, CardSoft, CardHi, CardHover, Field, Border, Hairline, Text, Sub, Dim, Track, Red,
            NavHover, Btn, BtnHover, Chip, MenuBack, MenuHi, MenuSep, MenuEdge;
        // DrinkUIKit's own tokens (Colors.For in the kit): Inner = fields and raised parts inside a card, Hover = a hovered
        // row, Raised = menus and popups, KitEdge = their outline, Green = done
        public Color Inner, Hover, Raised, KitEdge, Green;
        // the page: one solid colour lit by the kit's corner light (CanvasTop and CanvasBottom are both Bg now), the side
        // menu's colour, the edge round cards, and the strength of the corner light
        public Color CanvasTop, CanvasBottom, NavShade, EdgeTop, EdgeBottom, Well;
        public int GlowA, GlowB, Grain;
        public float LightStrength;   // DrinkUIKit CornerLight strength: OLED .25, Dark and Light .17
        // the fills the surface stand-ins paint with (opaque: the kit's cards are solid)
        public Color GCard, GCardSoft, GCardHi, GCardHover, GBtn, GBtnHover, GChip, GNavHover;

        static Color H(int rgb) => Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

        // a see-through colour laid over a solid one
        public static Color Over(Color under, Color over)
        {
            float a = over.A / 255f;
            return Color.FromArgb(255, (int)Math.Round(under.R + (over.R - under.R) * a), (int)Math.Round(under.G + (over.G - under.G) * a), (int)Math.Round(under.B + (over.B - under.B) * a));
        }

        // the kit's colours for one theme; each Refill role points at the kit token that plays it, and the solid stand-ins
        // (BackColor keys) are kept unique so a BackColor always says which surface it is
        static Palette Make(ThemeMode m, int bg, int nav, int card, int inner, int hover, int border, int text, int sub, int dim,
            int track, int red, int green, int raised, int edge, float light)
        {
            var p = new Palette
            {
                Mode = m, Bg = H(bg), Nav = H(nav), Inner = H(inner), Hover = H(hover), Border = H(border), Hairline = H(border),
                Text = H(text), Sub = H(sub), Dim = H(dim), Track = H(track), Red = H(red), Green = H(green), Raised = H(raised), KitEdge = H(edge),
                LightStrength = light,
            };
            p.CanvasTop = p.CanvasBottom = p.Bg; p.NavShade = p.Nav; p.EdgeTop = p.EdgeBottom = p.Border; p.Well = p.Track;
            p.GlowA = (int)Math.Round(light * 255); p.GlowB = 0; p.Grain = 0;
            p.Field = p.Inner;
            p.GCard = H(card); p.GCardSoft = H(card); p.GCardHi = p.Inner; p.GCardHover = p.Hover;
            p.GBtn = p.Inner; p.GBtnHover = p.Hover; p.GChip = p.Inner; p.GNavHover = p.Hover;
            p.MenuBack = p.Raised; p.MenuHi = p.Hover; p.MenuSep = p.KitEdge; p.MenuEdge = p.KitEdge;
            var used = new HashSet<int> { p.Bg.ToArgb(), p.Nav.ToArgb(), p.Field.ToArgb() };
            Color Key(Color fill)
            {
                var c = fill;
                while (!used.Add(c.ToArgb())) c = Color.FromArgb(255, c.R < 255 ? c.R + 1 : c.R - 1, c.G, c.B);
                return c;
            }
            p.Card = Key(p.GCard); p.CardSoft = Key(p.GCardSoft); p.CardHi = Key(p.GCardHi); p.CardHover = Key(p.GCardHover);
            p.Btn = Key(p.GBtn); p.BtnHover = Key(p.GBtnHover); p.Chip = Key(p.GChip); p.NavHover = Key(p.GNavHover);
            return p;
        }

        //                                       Bg        Nav       Card      Inner     Hover     Border    Text      Sub       Dim       Track     Red       Green     Raised    Edge
        public static readonly Palette Dark = Make(ThemeMode.Dark, 0x1C1C1E, 0x18181A, 0x252528, 0x2F2F33, 0x3A3A3F, 0x3B3B40, 0xF2F2F2, 0xB2B2B6, 0x86868D, 0x505056, 0xF06060, 0x5FD068, 0x2A2A2E, 0x47474D, .17f);
        public static readonly Palette Oled = Make(ThemeMode.Oled, 0x000000, 0x000000, 0x0C0C0E, 0x151518, 0x202025, 0x222227, 0xF2F2F2, 0xB2B2B6, 0x86868D, 0x2C2C33, 0xF06060, 0x5FD068, 0x17171B, 0x2C2C33, .25f);

        // liquid glass: surfaces are see-through whites over the page (dark grey for Dark, pure black for OLED), so what is under them shows. The solid
        // keys stay close to how each one ends up looking
        static Palette Clear(ThemeMode m, int bg)
        {
            Color W(double a) => Color.FromArgb((int)Math.Round(255 * a), 255, 255, 255);
            // on the dark grey page a thinner white lifts a card as far as a thicker one does on black
            bool grey = m == ThemeMode.Dark;
            double card = grey ? .062 : .085, cardHi = grey ? .075 : .10, cardOver = grey ? .09 : .115;
            int On(double a) { var c = Over(H(bg), W(a)); return c.R << 16 | c.G << 8 | c.B; }
            var p = grey ? Make(m, bg, bg + 0x010101, On(card), On(.10), On(.16), On(.09), 0xF2F2F2, 0xB9B9BE, 0xA0A0A7, On(.17), 0xF26C6C, 0x5FD068, 0x27272B, On(.12), 0f)
                : Make(m, bg, bg + 0x010101, 0x151516, 0x1A1A1B, 0x272728, 0x1E1E1F, 0xF2F2F2, 0xB2B2B6, 0x97979E, 0x2B2B2C, 0xF06060, 0x5FD068, 0x161618, 0x2A2A2C, 0f);
            p.Glassy = true;
            p.Inner = W(.10); p.Hover = W(.16); p.Border = p.Hairline = p.EdgeTop = p.EdgeBottom = W(.09); p.KitEdge = p.MenuEdge = p.MenuSep = W(.12);
            p.Track = p.Well = W(.17); p.MenuHi = W(.14);
            p.GCard = p.GCardSoft = W(card); p.GCardHi = W(cardHi); p.GCardHover = W(cardOver); p.GBtn = p.GChip = W(.10); p.GBtnHover = W(.18); p.GNavHover = W(.08);
            return p;
        }
        public bool Glassy;
        public static readonly Palette GlassDark = Clear(ThemeMode.Dark, 0x18181B), GlassOled = Clear(ThemeMode.Oled, 0x000000);

        public static Palette For(ThemeMode m) => GlassUi.Wanted ? (m == ThemeMode.Oled ? GlassOled : GlassDark) : m == ThemeMode.Oled ? Oled : Dark;
    }

    // ---------------------------------------------------------------- Lexend, built into the exe (nothing installed on the PC)
    // Like Fizz's AppFonts: one PrivateFontCollection per file (GDI+ Font objects) plus AddFontMemResourceEx
    // (so TextRenderer / GDI finds the same faces). The memory stays allocated for the life of the process.
    // Lexend-Medium.ttf is family "Lexend Medium" (Regular style); Lexend-Bold.ttf is family "Lexend" with only
    // a Bold face, so it must be created with FontStyle.Bold. Anything failing: null, and Theme falls back to Segoe UI.
    static class AppFonts
    {
        public static FontFamily Medium, Bold;           // Lexend
        public static FontFamily SerifMedium, SerifBold;  // Source Serif 4, the glass look's face
        public static FontFamily Text => GlassUi.On ? SerifMedium ?? Medium : Medium;
        public static FontFamily Strong => GlassUi.On ? SerifBold ?? Bold : Bold;
        static readonly System.Drawing.Text.PrivateFontCollection[] pfc =
            { new System.Drawing.Text.PrivateFontCollection(), new System.Drawing.Text.PrivateFontCollection(), new System.Drawing.Text.PrivateFontCollection(), new System.Drawing.Text.PrivateFontCollection() };

        [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr AddFontMemResourceEx(IntPtr pb, uint cb, IntPtr pdv, ref uint pcFonts);

        static AppFonts()
        {
            try
            {
                bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
                var names = new[] { "fonts.Lexend-Medium.ttf", "fonts.Lexend-Bold.ttf", "fonts.SourceSerif4-Medium.ttf", "fonts.SourceSerif4-Bold.ttf" };
                for (int i = 0; i < names.Length; i++)
                {
                    byte[] data;
                    using (var st = typeof(AppFonts).Assembly.GetManifestResourceStream(names[i]))
                    {
                        if (st == null) return;
                        data = new byte[st.Length];
                        int read = 0;
                        while (read < data.Length) { int n = st.Read(data, read, data.Length - read); if (n <= 0) break; read += n; }
                    }
                    IntPtr mem = System.Runtime.InteropServices.Marshal.AllocCoTaskMem(data.Length);   // never freed: GDI and GDI+ read from it
                    System.Runtime.InteropServices.Marshal.Copy(data, 0, mem, data.Length);
                    pfc[i].AddMemoryFont(mem, data.Length);
                    if (windows)
                    {
                        uint count = 0;
                        if (AddFontMemResourceEx(mem, (uint)data.Length, IntPtr.Zero, ref count) == IntPtr.Zero) return;
                    }
                }
                if (pfc[0].Families.Length == 0 || pfc[1].Families.Length == 0) return;
                Medium = pfc[0].Families[0];
                Bold = pfc[1].Families[0];
                if (pfc[2].Families.Length > 0) SerifMedium = pfc[2].Families[0];
                if (pfc[3].Families.Length > 0) SerifBold = pfc[3].Families[0];
            }
            catch { Medium = Bold = SerifMedium = SerifBold = null; }
        }

        // render harness only (Mono doesn't draw memory fonts in controls): use the installed families instead
        public static void UseInstalled(string medium, string bold)
        {
            try { Medium = new FontFamily(medium); Bold = new FontFamily(bold); } catch (Exception hid) { Log.Hidden(hid); }
        }

        // the face each file has: Medium as Regular, Bold as Bold (new Font("Lexend", size) would throw: no Regular face)
        public static Font Make(FontFamily f, float size, bool bold)
        {
            if (f == null) return null;
            try
            {
                var want = bold ? FontStyle.Bold : FontStyle.Regular;
                var other = bold ? FontStyle.Regular : FontStyle.Bold;
                var style = f.IsStyleAvailable(want) ? want : f.IsStyleAvailable(other) ? other : (FontStyle?)null;
                return style == null ? null : new Font(f, size, style.Value);
            }
            catch { return null; }
        }
    }

    // ---------------------------------------------------------------- dark menu
    class DarkColors : ProfessionalColorTable
    {
        static Color Back => Theme.MenuBack;
        static Color Hi => Theme.MenuHi;
        public override Color ToolStripDropDownBackground => Back;
        public override Color ImageMarginGradientBegin => Back;
        public override Color ImageMarginGradientMiddle => Back;
        public override Color ImageMarginGradientEnd => Back;
        public override Color MenuBorder => Theme.Border;
        public override Color MenuItemBorder => Hi;
        public override Color MenuItemSelected => Hi;
        public override Color MenuItemSelectedGradientBegin => Hi;
        public override Color MenuItemSelectedGradientEnd => Hi;
        public override Color MenuItemPressedGradientBegin => Hi;
        public override Color MenuItemPressedGradientEnd => Hi;
        public override Color SeparatorDark => Theme.MenuSep;
        public override Color SeparatorLight => Back;
    }

    class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Dim;
            base.OnRenderItemText(e);
        }
    }

    // ---------------------------------------------------------------- the modern menu (0.8.0): rounded window, rounded hover, roomy rows
    class RoundRenderer : ToolStripRenderer
    {
        public static Color Back => Theme.MenuBack;
        readonly float s;
        public RoundRenderer(float scale) { s = scale; }
        public float Scale => s;
        int S(float v) => (int)Math.Round(v * s);
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Back);
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }   // DWM draws the rounded border
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(S(4), 1, e.Item.Width - S(8), e.Item.Height - 2);
            Theme.Fill(e.Graphics, r, Theme.MenuHi, S(6));
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            bool head = e.Item is ToolStripLabel;
            var color = head ? Theme.Dim : e.Item.Enabled ? (e.Item.ForeColor == Theme.Accent ? Theme.AccentText : Theme.Text) : Theme.Dim;
            var r = new Rectangle(S(14), 0, e.Item.Width - S(28), e.Item.Height);
            Ux.Text(e.Graphics, e.Text, e.TextFont, r, color, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var p = new Pen(Theme.MenuSep)) e.Graphics.DrawLine(p, S(12), y, e.Item.Width - S(12), y);
        }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = Theme.Sub; base.OnRenderArrow(e); }
    }

    static class Menus
    {
        // a dark rounded menu: Item(), Head(), Sep(), then Pop(). A plain ToolStripDropDown, so no hidden icon or arrow margins.
        public static ToolStripDropDown Make(float s)
        {
            var m = new ToolStripDropDown { Renderer = new RoundRenderer(s), Font = Theme.Word(10f), BackColor = RoundRenderer.Back, LayoutStyle = ToolStripLayoutStyle.VerticalStackWithOverflow,
                Padding = new Padding(0, (int)(5 * s), 0, (int)(5 * s)), DropShadowEnabled = false, AutoSize = true };
            m.HandleCreated += (o, e) =>
            {
                try
                {
                    int round = 2; Native.DwmSetWindowAttribute(m.Handle, 33, ref round, 4);        // DWMWCP_ROUND
                    int border = Theme.ColorRef(Theme.MenuEdge); Native.DwmSetWindowAttribute(m.Handle, 34, ref border, 4);
                }
                catch (Exception hid) { Log.Hidden(hid); }
            };
            m.Closed += (o, e) => { try { m.BeginInvoke((Action)(() => Free(m))); } catch (Exception hid) { Log.Hidden(hid); } };
            return m;
        }

        // a closed menu gives back its fonts too: the menu's own and each heading's (GDI handles, one set per right-click)
        public static void Free(ToolStripDropDown m)
        {
            var fonts = new List<Font>();
            try
            {
                if (m.Font != null) fonts.Add(m.Font);
                void Gather(ToolStripItemCollection items)
                {
                    foreach (ToolStripItem it in items)
                        if (it is ToolStripLabel && it.Font != null && !fonts.Contains(it.Font)) fonts.Add(it.Font);
                        else if (it is ToolStripMenuItem sub && sub.HasDropDownItems) Gather(sub.DropDownItems);   // side menus
                }
                Gather(m.Items);
            }
            catch (Exception hid) { Log.Hidden(hid); }
            try { m.Dispose(); } catch (Exception hid) { Log.Hidden(hid); }
            foreach (var f in fonts) try { f.Dispose(); } catch (Exception hid) { Log.Hidden(hid); }
        }

        static int Wide(string text, Font f, float s) => Math.Max((int)(220 * s), Ux.Wide(text, f, TextFormatFlags.Default) + (int)(44 * s));

        public static ToolStripMenuItem Item(this ToolStrip m, string text, Action click, float s, bool accent = false)
        {
            var it = new ToolStripMenuItem(text) { ForeColor = accent ? Theme.Accent : Theme.Text, AutoSize = false, Margin = Padding.Empty, Padding = Padding.Empty };
            it.Size = new Size(Wide(text, m.Font, s), (int)(28 * s));
            it.Click += (o, e) => { try { click(); } catch (Exception ex) { Log.Crash(ex); } };
            if (text == "Put on the Shelf") it.ToolTipText = "Keep it in a small tray to drop somewhere later";   // said once, for every menu that has it
            m.Items.Add(it);
            return it;
        }

        public static void Head(this ToolStrip m, string text, float s)
        {
            var l = new ToolStripLabel(text) { AutoSize = false, Font = Theme.Body(8.75f), ForeColor = Theme.Dim, Margin = Padding.Empty };
            l.Size = new Size(Wide(text, l.Font, s), (int)(24 * s));
            m.Items.Add(l);
        }

        public static void Sep(this ToolStrip m, float s) => m.Items.Add(new ToolStripSeparator { AutoSize = false, Height = (int)(9 * s), Margin = Padding.Empty });

        // every row as wide as the widest, then show at the mouse
        public static void Pop(this ToolStripDropDown m)
        {
            Even(m);
            KitMenu.Open(m, Cursor.Position);   // the kit's menu: fades, rises and grows out of the click
        }

        // the same, at a place (the menu that replaces another one where it was)
        public static void PopAt(this ToolStripDropDown m, Point at)
        {
            Even(m);
            KitMenu.Open(m, at);
        }

        public static void Even(ToolStripDropDown m)
        {
            int w = 0;
            foreach (ToolStripItem it in m.Items) w = Math.Max(w, it.Width);
            foreach (ToolStripItem it in m.Items) it.Width = w;
            m.PerformLayout();
        }
    }
}
