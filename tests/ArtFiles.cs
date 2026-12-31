using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Refill;

// made-up documents, archives and programs with something to show, for the file cards' tests and pictures
static partial class Test
{
    // a page as Windows' own preview would have it: what an Office file can carry in itself
    static byte[] ArtPage(string kind, string title)
    {
        int w = kind == "slide" ? 640 : 480, h = kind == "slide" ? 400 : 630;
        using (var b = new Bitmap(w, h)) using (var g = Graphics.FromImage(b)) using (var f = new Font("Georgia", 30, FontStyle.Bold)) using (var small = new Font("Segoe UI", 24)) using (var m = new MemoryStream())
        {
            g.Clear(Color.White);
            if (kind == "sheet") { g.FillRectangle(Brushes.SeaGreen, 0, 0, w, 60); for (int i = 0; i < 9; i++) { if (i % 2 == 1) g.FillRectangle(Brushes.Honeydew, 0, 60 + i * 70, w, 70); g.DrawString("Row " + (i + 1), small, Brushes.Black, 30, 72 + i * 70); g.DrawString((10 - i) + "", small, Brushes.SeaGreen, 390, 72 + i * 70); } }
            else if (kind == "slide") { g.Clear(Color.Linen); g.FillRectangle(Brushes.Chocolate, 0, 0, 210, h); g.FillEllipse(Brushes.PeachPuff, 40, 130, 130, 130); g.DrawString(title, f, Brushes.Black, new RectangleF(240, 80, 380, 200)); g.FillRectangle(Brushes.RosyBrown, 245, 260, 300, 14); g.FillRectangle(Brushes.RosyBrown, 245, 300, 240, 14); }
            else { g.DrawString(title, f, Brushes.RoyalBlue, new RectangleF(40, 50, 420, 100)); for (int i = 0; i < 12; i++) g.FillRectangle(i == 5 ? Brushes.RoyalBlue : Brushes.DarkGray, 45, 180 + i * 32, i == 5 ? 160 : 390 - i % 4 * 40, 12); }
            b.Save(m, ImageFormat.Jpeg); return m.ToArray();
        }
    }
    static string ArtZip(string path, params (string name, byte[] data)[] all)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using (var z = new ZipArchive(File.Create(path), ZipArchiveMode.Create)) foreach (var (n, d) in all) using (var s = z.CreateEntry(n).Open()) s.Write(d, 0, d.Length);
        return path;
    }
    // a real one-page PDF, wide or tall
    static string ArtPdf(string path, string title, int w = 480, int h = 630)
    {
        var o = new StringBuilder("%PDF-1.4\n"); var at = new System.Collections.Generic.List<int>();
        void Obj(string body) { at.Add(o.Length); o.Append(at.Count + " 0 obj\n" + body + "\nendobj\n"); }
        string draw = "BT /F1 40 Tf 40 " + (h - 80) + " Td (" + title + ") Tj ET .8 .2 .2 rg 40 " + (h - 130) + " 160 12 re f .6 .6 .6 rg ";
        for (int i = 0; i < 8; i++) draw += "40 " + (h - 170 - i * 36) + " " + (w - 90 - i % 3 * 50) + " 12 re f ";
        Obj("<< /Type /Catalog /Pages 2 0 R >>"); Obj("<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + w + " " + h + "] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>");
        Obj("<< /Length " + draw.Length + " >>\nstream\n" + draw + "\nendstream"); Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Times-Bold >>");
        int x = o.Length; o.Append("xref\n0 6\n0000000000 65535 f \n"); foreach (int a in at) o.Append(a.ToString("0000000000") + " 00000 n \n");
        o.Append("trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n" + x + "\n%%EOF\n");
        Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, o.ToString(), Encoding.ASCII); return path;
    }
    static string ArtOffice(string path, string kind, string title) => ArtZip(path, ("[Content_Types].xml", new byte[60]), ("docProps/thumbnail.jpeg", ArtPage(kind, title)));
    static byte[] ArtPng(int w, int h, int seed) { string p = Path.Combine(root, "art" + seed + ".png"); Paint(p, w, h, seed); return File.ReadAllBytes(p); }
    static byte[] ArtIco(Color c)
    {
        using (var b = new Bitmap(256, 256)) using (var m = new MemoryStream()) using (var o = new MemoryStream())
        {
            using (var g = Graphics.FromImage(b)) using (var p = Theme.Round(new RectangleF(4, 4, 248, 248), 60)) using (var br = new SolidBrush(c)) { g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; g.FillPath(br, p); g.FillPolygon(Brushes.White, new[] { new Point(128, 50), new Point(185, 128), new Point(128, 206), new Point(71, 128) }); }
            b.Save(m, ImageFormat.Png); var d = m.ToArray(); var w = new BinaryWriter(o);
            w.Write((short)0); w.Write((short)1); w.Write((short)1); w.Write(new byte[] { 0, 0, 0, 0 }); w.Write((short)1); w.Write((short)32); w.Write(d.Length); w.Write(22); w.Write(d); return o.ToArray();
        }
    }
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiOpenDatabase(string path, IntPtr how, out uint db);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiDatabaseOpenView(uint db, string sql, out uint view);
    [DllImport("msi.dll")] static extern uint MsiViewExecute(uint view, uint rec);
    [DllImport("msi.dll")] static extern uint MsiCreateRecord(uint n);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiRecordSetStream(uint rec, uint field, string file);
    [DllImport("msi.dll")] static extern uint MsiDatabaseCommit(uint db);
    [DllImport("msi.dll")] static extern uint MsiCloseHandle(uint h);
    // an installer package with nothing in it but its icon
    static string ArtMsi(string path, Color c)
    {
        string ico = Path.Combine(root, "made.ico"); File.WriteAllBytes(ico, ArtIco(c)); File.Delete(path);
        if (MsiOpenDatabase(path, (IntPtr)3, out uint db) != 0) return path;
        void Do(string sql, uint rec = 0) { if (MsiDatabaseOpenView(db, sql, out uint v) != 0) return; MsiViewExecute(v, rec); MsiCloseHandle(v); }
        Do("CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` LONGCHAR NOT NULL PRIMARY KEY `Property`)"); Do("INSERT INTO `Property` (`Property`,`Value`) VALUES ('ARPPRODUCTICON','app.ico')");
        Do("CREATE TABLE `Icon` (`Name` CHAR(72) NOT NULL, `Data` OBJECT NOT NULL PRIMARY KEY `Name`)");
        uint r = MsiCreateRecord(1); MsiRecordSetStream(r, 1, ico); Do("INSERT INTO `Icon` (`Name`,`Data`) VALUES ('app.ico', ?)", r); MsiCloseHandle(r);
        MsiDatabaseCommit(db); MsiCloseHandle(db); return path;
    }

    // the sketch's files, under made-up names, and enough others for a Show all
    static void ArtFiles(Settings st, double hours)
    {
        string At(Kind k, string n) => Path.Combine(Directory.CreateDirectory(st.TargetDir(k)).FullName, n);
        int i = 0; void Aged(string p) { var at = DateTime.UtcNow.AddHours(-hours - i++ * .1); File.SetCreationTimeUtc(p, at); File.SetLastWriteTimeUtc(p, at); }
        void Say(string n, string text) { string p = At(Kind.Documents, n); File.WriteAllText(p, text, new UTF8Encoding(false)); Aged(p); }
        void Raw(Kind k, string n) { string p = At(k, n); File.WriteAllBytes(p, new byte[5000]); Aged(p); }
        Say("PAINT-RECIPE.md", "# Paint recipe\nblue 24, tint 8%\n- edge light 1 px\n- soft shadow\n## Hover\nlift 2 px, 120 ms\n");
        Aged(ArtPdf(At(Kind.Documents, "garden_plan.pdf"), "Garden plan")); Aged(ArtPdf(At(Kind.Documents, "Letters and Cover Notes.pdf"), "Letters"));
        Aged(ArtOffice(At(Kind.Documents, "boat-manager-findings.docx"), "page", "Boat manager")); Aged(ArtOffice(At(Kind.Documents, "MUSIC101 Final Exam Study.docx"), "page", "MUSIC 101 Final"));
        Say("garden_plan (2).md", "# Garden plan\n1. Soil\n2. Seeds\n3. Water\n## Rules\none bed each\n");
        Aged(ArtOffice(At(Kind.Documents, "Letters and Cover Notes.pptx"), "slide", "Letters and Cover Notes"));
        Aged(ArtMsi(At(Kind.Installers, "songfast-v0.18.0-x86_64.msi"), Color.SeaGreen));
        Aged(ArtZip(At(Kind.Archives, "contribution.zip"), ("readme.txt", new byte[40]), ("art/cover.png", ArtPng(400, 300, 21))));
        string exe = At(Kind.Installers, "GoldPalace_1.2.8_2345.exe"); File.Copy(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe"), exe, true); Aged(exe);
        Raw(Kind.Installers, "No icon at all.exe"); Aged(ArtZip(At(Kind.Archives, "web-pc (5).zip"), ("a.txt", new byte[40]))); Raw(Kind.Archives, "New_English_software_is_here.7z");
        Aged(ArtOffice(At(Kind.Documents, "Film_List_Full.xlsx"), "sheet", "")); Raw(Kind.Documents, "Sample Texts.docx"); Raw(Kind.Documents, "Lab.ipynb"); Raw(Kind.Documents, "Something.blueprint3"); Raw(Kind.Documents, "LICENSE");
        Say("قائمة.txt", "قائمة التسوق\nخبز وحليب\nتفاح"); Say("星街.txt", "星街すいせい\nだって僕は\n"); Raw(Kind.Audio, "Rain.mp3");
        for (int n = 0; n < 16; n++) Raw(n % 3 == 0 ? Kind.Archives : Kind.Documents, "Other " + n + (n % 3 == 0 ? ".rar" : n % 3 == 1 ? ".pdf" : ".epub"));
    }
}
