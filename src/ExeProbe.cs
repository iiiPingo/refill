using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Refill
{
    // Looks inside .exe files: is it an installer, is it one of the Pingo apps, which DLLs does it load.
    static class ExeProbe
    {
        // the drink apps (identified by ProductName, never by file name: downloads get renamed "Pour (2).exe")
        public static readonly string[] Family = { "Refill", "Minibar", "Echoa", "Sip", "Fizz", "Juice", "Pour", "Pulp", "Tonic", "Decant", "Ramune", "Blend" };

        public static bool IsFamily(string exe)
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(exe);
                foreach (var name in new[] { v.ProductName, v.FileDescription })
                {
                    string n = (name ?? "").Trim();
                    if (n.Length == 0) continue;
                    foreach (var f in Family)
                        if (n.Equals(f, StringComparison.OrdinalIgnoreCase) || n.StartsWith(f + " ", StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return false;
        }

        // ---------------------------------------------------------------- installer or portable tool?
        static readonly Regex SetupName = new Regex(@"(setup|install|redist|bootstrapper)", RegexOptions.IgnoreCase);
        static readonly string[] Markers =
        {
            "Nullsoft.NSIS", "NullsoftInst", "Inno Setup", "JR.Inno.Setup", "InstallShield", "WixBundle", "WiX Toolset", "Advanced Installer",
            "SquirrelSetup", "Squirrel.Windows", "Setup Factory", "InstallAware", "Wise Installation", "Smart Install Maker", "Clickteam Install",
        };

        public static bool IsInstaller(string exe)
        {
            string name = Path.GetFileNameWithoutExtension(exe) ?? "";
            if (SetupName.IsMatch(name)) return true;
            try
            {
                var v = FileVersionInfo.GetVersionInfo(exe);
                foreach (var s in new[] { v.FileDescription, v.ProductName, v.Comments, v.InternalName, v.OriginalFilename })
                    if (!string.IsNullOrEmpty(s) && (SetupName.IsMatch(s) || Markers.Any(m => s.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0))) return true;
            }
            catch (Exception hid) { Log.Hidden(hid); }
            try
            {
                if (Sections(exe).Contains(".wixburn")) return true;
                return ContainsMarker(exe);
            }
            catch { return false; }
        }

        // markers sit in the manifest / overlay header near the start; read at most the first 4 MB
        static bool ContainsMarker(string exe)
        {
            using (var fs = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                int len = (int)Math.Min(fs.Length, 4 * 1024 * 1024);
                var buf = new byte[len];
                int read = 0;
                while (read < len) { int n = fs.Read(buf, read, len - read); if (n <= 0) break; read += n; }
                string text = Encoding.ASCII.GetString(buf, 0, read);
                return Markers.Any(m => text.IndexOf(m, StringComparison.Ordinal) >= 0);
            }
        }

        // ---------------------------------------------------------------- PE parsing
        class Pe
        {
            public bool Plus;
            public uint ImportRva, DelayRva;
            public List<(string name, uint va, uint vsize, uint raw, uint rawSize)> Sections = new List<(string, uint, uint, uint, uint)>();
        }

        static Pe ReadPe(BinaryReader r)
        {
            var s = r.BaseStream;
            if (s.Length < 0x40) return null;
            s.Position = 0;
            if (r.ReadUInt16() != 0x5A4D) return null;          // MZ
            s.Position = 0x3C;
            uint peOff = r.ReadUInt32();
            if (peOff + 24L > s.Length) return null;
            s.Position = peOff;
            if (r.ReadUInt32() != 0x00004550) return null;      // PE\0\0
            r.ReadUInt16();                                     // machine
            int nSec = r.ReadUInt16();
            s.Position += 12;
            int optSize = r.ReadUInt16();
            r.ReadUInt16();
            long opt = s.Position;
            ushort magic = r.ReadUInt16();
            var pe = new Pe { Plus = magic == 0x20B };
            if (magic != 0x10B && magic != 0x20B) return null;
            long dirs = opt + (pe.Plus ? 112 : 96);
            uint count = 0;
            s.Position = opt + (pe.Plus ? 108 : 92);
            count = r.ReadUInt32();
            if (count > 1) { s.Position = dirs + 8 * 1; pe.ImportRva = r.ReadUInt32(); }
            if (count > 13) { s.Position = dirs + 8 * 13; pe.DelayRva = r.ReadUInt32(); }
            s.Position = opt + optSize;
            for (int i = 0; i < nSec && i < 96; i++)
            {
                var nb = r.ReadBytes(8);
                string name = Encoding.ASCII.GetString(nb).TrimEnd('\0');
                uint vsize = r.ReadUInt32(), va = r.ReadUInt32(), rawSize = r.ReadUInt32(), raw = r.ReadUInt32();
                s.Position += 16;
                pe.Sections.Add((name, va, vsize, raw, rawSize));
            }
            return pe;
        }

        static long Offset(Pe pe, uint rva)
        {
            foreach (var sec in pe.Sections)
            {
                uint size = Math.Max(sec.vsize, sec.rawSize);
                if (rva >= sec.va && rva < sec.va + (long)size) return (long)rva - sec.va + sec.raw;
            }
            return -1;
        }

        static string ReadAscii(BinaryReader r, long off)
        {
            if (off < 0 || off >= r.BaseStream.Length) return null;
            r.BaseStream.Position = off;
            var sb = new StringBuilder();
            for (int i = 0; i < 260; i++) { int b = r.BaseStream.ReadByte(); if (b <= 0) break; sb.Append((char)b); }
            return sb.ToString();
        }

        public static HashSet<string> Sections(string exe)
        {
            try
            {
                using (var fs = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new BinaryReader(fs))
                {
                    var pe = ReadPe(r);
                    return pe == null ? new HashSet<string>() : new HashSet<string>(pe.Sections.Select(x => x.name));
                }
            }
            catch (EndOfStreamException) { return new HashSet<string>(); }   // cut short: not a whole program
        }

        // DLL names from the import and delay-import tables
        public static List<string> Imports(string exe)
        {
            var list = new List<string>();
            try
            {
                using (var fs = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new BinaryReader(fs))
                {
                    var pe = ReadPe(r);
                    if (pe == null) return list;
                    if (pe.ImportRva != 0)
                    {
                        long off = Offset(pe, pe.ImportRva);
                        for (int i = 0; off >= 0 && i < 512; i++)
                        {
                            fs.Position = off + i * 20 + 12;          // IMAGE_IMPORT_DESCRIPTOR.Name
                            uint nameRva = r.ReadUInt32();
                            if (nameRva == 0) break;
                            string n = ReadAscii(r, Offset(pe, nameRva));
                            if (!string.IsNullOrEmpty(n)) list.Add(n);
                        }
                    }
                    if (pe.DelayRva != 0)
                    {
                        long off = Offset(pe, pe.DelayRva);
                        for (int i = 0; off >= 0 && i < 512; i++)
                        {
                            fs.Position = off + i * 32;               // IMAGE_DELAYLOAD_DESCRIPTOR: Attributes, DllNameRVA
                            uint attr = r.ReadUInt32(), nameRva = r.ReadUInt32();
                            if (nameRva == 0) break;
                            // old-style (attr bit 0 clear) stores a VA instead of an RVA; skip those rather than guess the base
                            if ((attr & 1) == 0) continue;
                            string n = ReadAscii(r, Offset(pe, nameRva));
                            if (!string.IsNullOrEmpty(n)) list.Add(n);
                        }
                    }
                }
            }
            catch (Exception hid) { Log.Hidden(hid); }
            return list;
        }

        // true when the exe loads a DLL that sits in its own folder (a portable app that would break if moved alone)
        public static string LocalDll(string exe)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(exe));
            foreach (var dll in Imports(exe))
            {
                if (dll.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                if (File.Exists(Path.Combine(dir, dll))) return dll;
            }
            return null;
        }
    }
}
