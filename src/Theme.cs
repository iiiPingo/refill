using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Refill
{
    static class Theme
    {
        // ---------------------------------------------------------------- palettes: Dark (default), OLED, Light (theme= in settings.ini), like Minibar
        public static Palette P { get; private set; } = Palette.Dark;
        public static ThemeMode Mode => P.Mode;
        public static bool IsLight => P.Mode == ThemeMode.Light;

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
        public static Color MenuHi => P.MenuHi;
        public static Color MenuSep => P.MenuSep;
        public static Color MenuEdge => P.MenuEdge;
        // text drawn on an accent fill: always dark, every accent is bright
        public static readonly Color Ink = Color.FromArgb(24, 24, 24);
        // text and glyphs drawn over a picture (gallery overlays): always light
        public static readonly Color OnPicture = Color.FromArgb(242, 242, 242);

        // accent colour: honey by default, changeable in Settings
        public static readonly Color DefaultAccent = Color.FromArgb(242, 193, 78);   // #F2C14E
        public static Color Accent { get; private set; } = DefaultAccent;
        public static Color AccentHover { get; private set; } = Mix(DefaultAccent, Color.White, 0.22f);
        public static Color AccentSoft { get; private set; } = Color.FromArgb(40, DefaultAccent);
        // accent used as text or a thin glyph: darker on Light so it stays readable on white
        public static Color AccentText => IsLight ? Mix(Accent, Color.Black, 0.45f) : Accent;

        public static ThemeMode ParseMode(string s)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "oled": return ThemeMode.Oled;
                case "light": return ThemeMode.Light;
                default: return ThemeMode.Dark;
            }
        }

        public static string ModeName(ThemeMode m) => m == ThemeMode.Oled ? "oled" : m == ThemeMode.Light ? "light" : "dark";

        public static void SetMode(ThemeMode m) => P = Palette.For(m);

        // Windows 11 title bar: dark or light caption buttons, caption and border colours
        public static void ApplyTitleBar(IntPtr h, Color? darkCaption = null)
        {
            if (h == IntPtr.Zero) return;
            try
            {
                int dark = IsLight ? 0 : 1;
                Native.DwmSetWindowAttribute(h, 20, ref dark, 4);              // DWMWA_USE_IMMERSIVE_DARK_MODE
                int cap, border;
                switch (Mode)
                {
                    case ThemeMode.Oled: cap = 0x000000; border = ColorRef(Hairline); break;   // black caption, #1F1F24 outline (like Discord)
                    case ThemeMode.Light: cap = 0x00F3F3F3; border = 0x00E0E0E0; break;
                    default: cap = ColorRef(darkCaption ?? Nav); border = unchecked((int)0xFFFFFFFF); break;   // Dark: as before, system border
                }
                Native.DwmSetWindowAttribute(h, 35, ref cap, 4);               // DWMWA_CAPTION_COLOR
                Native.DwmSetWindowAttribute(h, 34, ref border, 4);            // DWMWA_BORDER_COLOR
                int text = IsLight ? 0x001B1B1B : unchecked((int)0xFFFFFFFF);  // DWMWA_TEXT_COLOR: dark on Light, default otherwise
                Native.DwmSetWindowAttribute(h, 36, ref text, 4);
            }
            catch { }
        }

        public static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

        // a card: filled, plus a hairline edge on OLED and Light (Dark is unchanged)
        public static void Tile(Graphics g, RectangleF r, Color c, float rad, float scale)
        {
            Fill(g, r, c, rad);
            if (Hairline != Color.Empty) Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), Hairline, rad, Math.Max(1, scale));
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
            Accent = c;
            AccentHover = Mix(c, Color.White, 0.22f);
            AccentSoft = Color.FromArgb(40, c);
            SetLogoColours(c);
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
        public static Font Ui(float size) { size *= Zoom; return AppFonts.Make(AppFonts.Medium, size, false) ?? new Font(UiFamily, size); }
        public static Font UiSemi(float size) => UiSemiRaw(size * Zoom);
        static Font UiSemiRaw(float size) => AppFonts.Make(AppFonts.Bold, size, true)
            ?? (UiSemiFamily != null ? new Font(UiSemiFamily, size) : new Font(UiFamily, size, FontStyle.Bold));
        public static Font UiTitle(float size) { size *= Zoom; return AppFonts.Make(AppFonts.Bold, size, true)
            ?? (UiDisplaySemi != null ? new Font(UiDisplaySemi, size) : UiSemiRaw(size)); }

        // Segoe Fluent Icons / MDL2 glyphs
        public const string GInfo = "\uE946", GPlay = "\uE768", GStop = "\uE71A", GFolder = "\uE8B7", GData = "\uE8F1", GLog = "\uE8A5",
            GSearch = "\uE721", GWarn = "\uE7BA", GRefresh = "\uE72C", GApps = "\uE71D", GSettings = "\uE713";

        static bool FontExists(string name)
        {
            try { using (var f = new Font(name, 10)) return f.Name == name; } catch { return false; }
        }

        public static void DrawIcon(Graphics g, Image img, Rectangle r, float opacity)
        {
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
            using (var p = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void Stroke(Graphics g, RectangleF r, Color c, float rad, float w = 1)
        {
            using (var p = Round(r, rad)) using (var pen = new Pen(c, w)) g.DrawPath(pen, p);
        }

        public static void Disc(Graphics g, PointF c, float r, Color col)
        {
            using (var b = new SolidBrush(col)) g.FillEllipse(b, c.X - r, c.Y - r, 2 * r, 2 * r);
        }

        // ---------------------------------------------------------------- logo: Folder fill, drawn in code so it follows the accent (like Echoa)
        // Honey (the default) uses the picked logo colours; any other accent makes the gradient from that colour.
        static readonly Color DefaultLogoA = Color.FromArgb(0x5C, 0x32, 0x08), DefaultLogoB = Color.FromArgb(0xE8, 0xB8, 0x4A);
        public static Color LogoA { get; private set; } = DefaultLogoA;
        public static Color LogoB { get; private set; } = DefaultLogoB;
        static readonly System.Collections.Generic.Dictionary<int, Bitmap> logos = new System.Collections.Generic.Dictionary<int, Bitmap>();
        static Icon appIcon;

        static void SetLogoColours(Color c)
        {
            bool honey = c.ToArgb() == DefaultAccent.ToArgb();
            LogoA = honey ? DefaultLogoA : Mix(c, Color.Black, 0.55f);
            LogoB = honey ? DefaultLogoB : Mix(c, Color.White, 0.08f);
            lock (logos) { foreach (var b in logos.Values) b.Dispose(); logos.Clear(); }
            // the old icon is left for the collector: an open window (the pinned Quick Download window) may still show it
            appIcon = null;
        }

        // the window / taskbar icon: the built-in icon for honey, a drawn one for any other accent
        public static Icon AppIcon
        {
            get
            {
                if (appIcon != null) return appIcon;
                try
                {
                    if (LogoA.ToArgb() == DefaultLogoA.ToArgb())
                        using (var st = typeof(Theme).Assembly.GetManifestResourceStream("refill.ico")) appIcon = new Icon(st);
                    else
                    {
                        using (var bmp = RenderLogo(64))
                        {
                            IntPtr h = bmp.GetHicon();
                            using (var tmp = Icon.FromHandle(h)) appIcon = (Icon)tmp.Clone();
                            DestroyIcon(h);
                        }
                    }
                }
                catch { appIcon = SystemIcons.Application; }
                return appIcon;
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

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
            return IsLight ? Color.FromArgb(c.R * 3 / 4, c.G * 3 / 4, c.B * 3 / 4) : c;   // a shade darker on white
        }

        // the 1px lines between the menu and the pages and under the title bar
        public static Color Edge => Hairline != Color.Empty ? Hairline : Border;
        // the sidebar's glyph: white on Dark and OLED, the text colour on Light
        public static Color LogoInk => IsLight ? Text : Color.White;
        static readonly Dictionary<long, Bitmap> glyphs = new Dictionary<long, Bitmap>();

        // the Refill folder on its own, no tile (the sidebar header)
        public static void DrawGlyphLogo(Graphics g, RectangleF r, Color c)
        {
            try
            {
                int px = Math.Max(8, (int)Math.Ceiling(Math.Max(r.Width, r.Height)));
                long key = ((long)px << 32) | (uint)c.ToArgb();
                Bitmap bmp;
                lock (glyphs) { if (!glyphs.TryGetValue(key, out bmp)) glyphs[key] = bmp = RenderGlyph(px, c); }
                var old = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(bmp, r);
                g.InterpolationMode = old;
            }
            catch { }
        }

        public static Bitmap RenderGlyph(int px, Color c)
        {
            int n = px * 4;
            float k = n / 0.70f;   // the folder spans 0.15..0.85 of a tile; stretch that to the whole square
            using (var big = new Bitmap(n, n, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(big))
                using (var glyph = FolderGlyph(k, true))
                using (var b = new SolidBrush(c))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    g.TranslateTransform(-0.15f * k, -0.20f * k + (n - 0.62f * k) / 2f);
                    g.FillRegion(b, glyph);
                }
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
        }

        public static void DrawLogo(Graphics g, RectangleF r)
        {
            try
            {
                int px = Math.Max(8, (int)Math.Ceiling(Math.Max(r.Width, r.Height)));
                Bitmap bmp;
                lock (logos) { if (!logos.TryGetValue(px, out bmp)) logos[px] = bmp = RenderLogo(px); }
                var old = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(bmp, r);
                g.InterpolationMode = old;
            }
            catch { Fill(g, r, Card, r.Width * 0.24f); }
        }

        // squircle tile with a diagonal gradient, white folder half full of liquid; drawn 4x and scaled down (smooth edges)
        public static Bitmap RenderLogo(int px)
        {
            int n = px * 4;
            bool small = px < 40;
            using (var big = new Bitmap(n, n, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(big))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    var tile = new RectangleF(0, 0, n - 1, n - 1);
                    using (var path = Round(tile, n * 0.24f))
                    using (var b = new LinearGradientBrush(new PointF(0, 0), new PointF(n, n), LogoA, LogoB))
                        g.FillPath(b, path);
                    using (var glyph = FolderGlyph(n, small))
                        g.FillRegion(Brushes.White, glyph);
                }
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
        }

        // same shapes as logo/refill_logos.py glyph_folder_fill (fractions of the tile size)
        static Region FolderGlyph(float n, bool small)
        {
            RectangleF R(float x0, float y0, float x1, float y1) => new RectangleF(x0 * n, y0 * n, (x1 - x0) * n, (y1 - y0) * n);
            float x0 = 0.15f, y0 = 0.20f, x1 = 0.85f, y1 = 0.82f, tabW = 0.27f, tabH = 0.07f, rad = 0.06f;
            var region = new Region(RectangleF.Empty);
            using (var p = Round(R(x0, y0, x0 + tabW, y0 + tabH * 2), rad * n)) region.Union(p);
            using (var p = new GraphicsPath())
            {
                p.AddPolygon(new[] { new PointF((x0 + tabW - 0.02f) * n, y0 * n), new PointF((x0 + tabW + 0.06f) * n, (y0 + tabH) * n), new PointF((x0 + tabW - 0.02f) * n, (y0 + tabH) * n) });
                region.Union(p);
            }
            using (var p = Round(R(x0, y0 + tabH, x1, y1), rad * n)) region.Union(p);
            float w = small ? 0.065f : 0.05f;
            using (var p = Round(R(x0 + w, 0.27f + w, x1 - w, y1 - w), 0.03f * n)) region.Exclude(p);
            // liquid with a gentle wave
            float top = 0.50f, amp = small ? 0f : 0.018f;
            using (var p = new GraphicsPath())
            {
                var pts = new System.Collections.Generic.List<PointF>();
                for (int i = 0; i <= 40; i++)
                {
                    float u = x0 + w + (x1 - x0 - 2 * w) * i / 40f;
                    pts.Add(new PointF(u * n, (top + amp * (float)Math.Sin(i / 40.0 * 2 * Math.PI)) * n));
                }
                pts.Add(new PointF((x1 - w) * n, (y1 - w) * n));
                pts.Add(new PointF((x0 + w) * n, (y1 - w) * n));
                p.AddPolygon(pts.ToArray());
                region.Union(p);
            }
            float gap = small ? 0.03f : 0.022f;
            region.Exclude(R(x0 + w, top - 0.03f, x0 + w + gap, y1 - w));
            region.Exclude(R(x1 - w - gap, top - 0.03f, x1 - w, y1 - w));
            region.Exclude(R(x0 + w, y1 - w - gap, x1 - w, y1 - w));
            return region;
        }
    }

    enum ThemeMode { Dark, Oled, Light }

    // every colour the UI draws with, per theme. Dark is the original look, value for value. Same values as Minibar's.
    sealed class Palette
    {
        public ThemeMode Mode;
        public Color Bg, Nav, Card, CardSoft, CardHi, CardHover, Field, Border, Hairline, Text, Sub, Dim, Track, Red,
            NavHover, Btn, BtnHover, Chip, MenuBack, MenuHi, MenuSep, MenuEdge;

        static Color G(int v) => Color.FromArgb(v, v, v);
        static Color H(int rgb) => Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

        public static readonly Palette Dark = new Palette
        {
            Mode = ThemeMode.Dark,
            Bg = G(32), Nav = G(27), Card = G(45), CardSoft = G(39), CardHi = G(52), CardHover = G(58), Field = G(52), Border = G(62),
            Hairline = Color.Empty, Text = G(242), Sub = G(170), Dim = G(148), Track = G(88), Red = Color.FromArgb(248, 116, 116),   // Dim and Red reach 4.5:1 on a card (small print)
            NavHover = G(36), Btn = G(52), BtnHover = G(74), Chip = G(56),
            MenuBack = G(36), MenuHi = G(58), MenuSep = G(58), MenuEdge = G(60),
        };

        // Discord Onyx style: pure black canvas, near-black raised surfaces, #1F1F24 hairlines
        public static readonly Palette Oled = new Palette
        {
            Mode = ThemeMode.Oled,
            Bg = H(0x000000), Nav = H(0x000000), Card = H(0x131316), CardSoft = H(0x0D0D10), CardHi = H(0x1A1A1E), CardHover = H(0x202026),
            Field = H(0x131316), Border = H(0x1F1F24), Hairline = H(0x1F1F24), Text = G(242), Sub = G(170), Dim = G(132), Track = H(0x2A2A30),
            Red = Color.FromArgb(240, 96, 96),
            NavHover = H(0x0D0D10), Btn = H(0x1A1A1E), BtnHover = H(0x2A2A30), Chip = H(0x1A1A1E),
            MenuBack = H(0x0D0D10), MenuHi = H(0x1C1C21), MenuSep = H(0x1F1F24), MenuEdge = H(0x1F1F24),
        };

        // Windows 11 Fluent light: #F3F3F3 canvas, white raised surfaces, #E0E0E0 hairlines, #1B1B1B / #5C5C5C text
        public static readonly Palette Light = new Palette
        {
            Mode = ThemeMode.Light,
            Bg = H(0xF3F3F3), Nav = H(0xF3F3F3), Card = H(0xFFFFFF), CardSoft = H(0xF9F9F9), CardHi = H(0xF9F9F9), CardHover = H(0xF0F0F0),
            Field = H(0xFFFFFF), Border = H(0xE0E0E0), Hairline = H(0xE0E0E0), Text = H(0x1B1B1B), Sub = H(0x5C5C5C), Dim = H(0x6B6B6B), Track = H(0xC8C8C8),
            Red = H(0xC42B1C),
            NavHover = H(0xEAEAEA), Btn = H(0xF0F0F0), BtnHover = H(0xE3E3E3), Chip = H(0xF3F3F3),
            MenuBack = H(0xFFFFFF), MenuHi = H(0xF0F0F0), MenuSep = H(0xE0E0E0), MenuEdge = H(0xE0E0E0),
        };

        public static Palette For(ThemeMode m) => m == ThemeMode.Oled ? Oled : m == ThemeMode.Light ? Light : Dark;
    }

    // ---------------------------------------------------------------- Lexend, built into the exe (nothing installed on the PC)
    // Like Fizz's AppFonts: one PrivateFontCollection per file (GDI+ Font objects) plus AddFontMemResourceEx
    // (so TextRenderer / GDI finds the same faces). The memory stays allocated for the life of the process.
    // Lexend-Medium.ttf is family "Lexend Medium" (Regular style); Lexend-Bold.ttf is family "Lexend" with only
    // a Bold face, so it must be created with FontStyle.Bold. Anything failing: null, and Theme falls back to Segoe UI.
    static class AppFonts
    {
        public static FontFamily Medium, Bold;
        static readonly System.Drawing.Text.PrivateFontCollection[] pfc =
            { new System.Drawing.Text.PrivateFontCollection(), new System.Drawing.Text.PrivateFontCollection() };

        [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr AddFontMemResourceEx(IntPtr pb, uint cb, IntPtr pdv, ref uint pcFonts);

        static AppFonts()
        {
            try
            {
                bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
                var names = new[] { "fonts.Lexend-Medium.ttf", "fonts.Lexend-Bold.ttf" };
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
            }
            catch { Medium = Bold = null; }
        }

        // render harness only (Mono doesn't draw memory fonts in controls): use the installed families instead
        public static void UseInstalled(string medium, string bold)
        {
            try { Medium = new FontFamily(medium); Bold = new FontFamily(bold); } catch { }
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
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, r, color, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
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
            var m = new ToolStripDropDown { Renderer = new RoundRenderer(s), Font = Theme.Ui(10f), BackColor = RoundRenderer.Back, LayoutStyle = ToolStripLayoutStyle.VerticalStackWithOverflow,
                Padding = new Padding(0, (int)(5 * s), 0, (int)(5 * s)), DropShadowEnabled = false, AutoSize = true };
            m.HandleCreated += (o, e) =>
            {
                try
                {
                    int round = 2; Native.DwmSetWindowAttribute(m.Handle, 33, ref round, 4);        // DWMWCP_ROUND
                    int border = Theme.ColorRef(Theme.MenuEdge); Native.DwmSetWindowAttribute(m.Handle, 34, ref border, 4);
                }
                catch { }
            };
            m.Closed += (o, e) => { try { m.BeginInvoke((Action)(() => m.Dispose())); } catch { } };
            return m;
        }

        static int Wide(string text, Font f, float s) => Math.Max((int)(220 * s), TextRenderer.MeasureText(text, f).Width + (int)(44 * s));

        public static ToolStripMenuItem Item(this ToolStrip m, string text, Action click, float s, bool accent = false)
        {
            var it = new ToolStripMenuItem(text) { ForeColor = accent ? Theme.Accent : Theme.Text, AutoSize = false, Margin = Padding.Empty, Padding = Padding.Empty };
            it.Size = new Size(Wide(text, m.Font, s), (int)(34 * s));
            it.Click += (o, e) => { try { click(); } catch (Exception ex) { Log.Crash(ex); } };
            m.Items.Add(it);
            return it;
        }

        public static void Head(this ToolStrip m, string text, float s)
        {
            var l = new ToolStripLabel(text) { AutoSize = false, Font = Theme.Ui(8.75f), ForeColor = Theme.Dim, Margin = Padding.Empty };
            l.Size = new Size(Wide(text, l.Font, s), (int)(28 * s));
            m.Items.Add(l);
        }

        public static void Sep(this ToolStrip m, float s) => m.Items.Add(new ToolStripSeparator { AutoSize = false, Height = (int)(11 * s), Margin = Padding.Empty });

        // every row as wide as the widest, then show at the mouse
        public static void Pop(this ToolStripDropDown m)
        {
            Even(m);
            m.Show(Cursor.Position);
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
