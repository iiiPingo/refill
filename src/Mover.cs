using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Refill
{
    // "I'm writing this file": held while a file is being made, so another conversion or a starting Refill leaves it alone.
    // It works across processes, and a crash frees it.
    static class Claim
    {
        public static IDisposable Try(string path)
        {
            try
            {
                uint h = 2166136261;
                foreach (char c in Paths.Full(path).ToUpperInvariant()) h = unchecked((h ^ c) * 16777619);
                return new FileStream(Path.Combine(Path.GetTempPath(), "Refill-claim-" + h.ToString("x8")), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }   // the other holder's file is just being deleted
        }
    }

    // Moves one file without ever overwriting anything.
    //  same drive:   one rename (MoveFileEx without REPLACE_EXISTING), which keeps the download mark and timestamps
    //  other drive:  copy to "<name>.refill-partial", check size + SHA-256, rename into place, then remove the original
    static class Mover
    {
        public const string PartialSuffix = ".refill-partial";
        public static bool ForceCopy;   // tests: take the cross-drive path on one drive

        // "name.ext", "name (2).ext", "name (3).ext"... the first one that is free (the partial name must be free too)
        public static string FreeName(string dir, string fileName, bool isDir = false)
        {
            string stem = isDir ? fileName : Path.GetFileNameWithoutExtension(fileName), ext = isDir ? "" : Path.GetExtension(fileName);
            for (int i = 1; i < 10000; i++)
            {
                string p = Path.Combine(dir, i == 1 ? fileName : stem + " (" + i + ")" + ext);
                string at = WebMark.Long(p);
                if (!File.Exists(at) && !Directory.Exists(at) && !File.Exists(at + PartialSuffix) && !Directory.Exists(at + PartialSuffix)) return p;
            }
            throw new IOException("No free name for " + fileName);
        }

        public static bool SameVolume(string a, string b) => !ForceCopy && Native.VolumeOf(a) == Native.VolumeOf(b);

        // moves src to exactly dst; throws if dst exists or anything fails (src is then untouched)
        public static void MoveExact(string src, string dst, OpControl control = null)   // control: pause, cancel and progress for a copy to another drive
        {
            if (File.Exists(dst) || Directory.Exists(dst)) throw new IOException("Already exists: " + dst);
            if (Directory.Exists(src))
            {
                // a whole folder: only a rename on the same drive (never a half-copied folder)
                if (!SameVolume(src, Path.GetDirectoryName(dst))) throw new IOException("Folders only move within one drive");
                if (!Native.MoveFileEx(src, dst, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
                return;
            }
            if (SameVolume(src, Path.GetDirectoryName(dst)))
            {
                if (!Native.MoveFileEx(src, dst, Native.MOVEFILE_WRITE_THROUGH))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return;
            }
            using (var claim = Claim.Try(dst))
            {
                if (claim == null) throw new IOException("Another move is writing " + dst);
                CopyAcross(src, dst, control);
            }
        }

        static void CopyAcross(string src, string dst, OpControl control)
        {
            CopyVerified(src, dst, control);
            var was = File.GetAttributes(src);
            bool cleared = false;
            try
            {
                if ((was & FileAttributes.ReadOnly) != 0) { File.SetAttributes(src, was & ~FileAttributes.ReadOnly); cleared = true; }
                File.Delete(src);
            }
            catch
            {
                if (cleared) try { if (File.Exists(src)) File.SetAttributes(src, was); } catch (Exception hid) { Log.Hidden(hid); }
                // couldn't remove the original: take the copy back so the file isn't in two places
                try { File.SetAttributes(dst, FileAttributes.Normal); File.Delete(dst); } catch (Exception hid) { Log.Hidden(hid); }
                throw;
            }
        }

        // src copied to dst (which must not exist), whole or not at all: through "<dst>.refill-partial", checked by size and
        // SHA-256 before it gets its name. The original is only read.
        public static void CopyVerified(string src, string dst, OpControl control = null)
        {
            string tmp = dst + PartialSuffix;
            if (File.Exists(tmp)) throw new IOException("Already exists: " + tmp);   // not ours: leave it
            try
            {
                if (control == null) File.Copy(src, tmp, false);   // CopyFile: also copies the Zone.Identifier stream on NTFS
                else control.CopyFile(src, tmp);                   // the same, in pieces that can wait or stop
                CopyZone(src, tmp);                                // ...and if it didn't, copy it by hand
                FlushToDisk(tmp);                                  // really on the drive before anything removes the original
                if (control == null) { if (!SameContent(src, tmp)) throw new IOException("The copy didn't match the original"); }
                else if (new FileInfo(src).Length != new FileInfo(tmp).Length || !control.Hash(src).SequenceEqual(control.Hash(tmp)))
                    throw new IOException("The copy didn't match the original");
                if (!Native.MoveFileEx(tmp, dst, Native.MOVEFILE_WRITE_THROUGH)) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            catch
            {
                try { if (File.Exists(tmp)) { File.SetAttributes(tmp, FileAttributes.Normal); File.Delete(tmp); } } catch (Exception hid) { Log.Hidden(hid); }
                throw;
            }
        }

        // a copy can sit in Windows' memory for a while after it is "done": a power cut in that moment would lose it
        static void FlushToDisk(string path)
        {
            var was = File.GetAttributes(path);
            bool locked = (was & FileAttributes.ReadOnly) != 0;
            if (locked) File.SetAttributes(path, was & ~FileAttributes.ReadOnly);
            try { using (var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) fs.Flush(true); }
            finally { if (locked) File.SetAttributes(path, was); }
        }

        static void CopyZone(string src, string dst)
        {
            try
            {
                var z = Native.ReadStream(src, "Zone.Identifier");
                if (z != null && Native.ReadStream(dst, "Zone.Identifier") == null) WebMark.Put(dst, z);
            }
            catch (Exception hid) { Log.Hidden(hid); }
        }

        public static bool SameContent(string a, string b)
        {
            try
            {
                var fa = new FileInfo(a); var fb = new FileInfo(b);
                if (!fa.Exists || !fb.Exists || fa.Length != fb.Length) return false;
                return Hash(a).SequenceEqual(Hash(b));
            }
            catch { return false; }
        }

        public static byte[] Hash(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16))
                return sha.ComputeHash(fs);
        }
    }
}
