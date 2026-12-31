using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Refill
{
    // Settings > Browser & Clipboard > Claude: puts Refill into Claude Desktop's own settings file and takes it out again.
    // Only Refill's own entry is ever touched: the rest of the file stays as it is written, down to the spaces.
    static class ClaudeLink
    {
        public const string FileName = "claude_desktop_config.json", BackupName = "claude_desktop_config.before-refill.json", GetIt = "https://claude.ai/download";
        public enum State { Off, On, NoClaude, NeverOpened, Broken, Busy }

        public static string LocalForTest, RoamingForTest;
        static string Local => LocalForTest ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static string Roaming => RoamingForTest ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        // Every folder Claude Desktop is known to keep its settings in: the present one (one folder per kind of install), the
        // documented one, and the private copy that the Store kind of install used before.
        internal static List<string> HomesForTest() => Homes().ToList();
        static IEnumerable<string> Homes()
        {
            IEnumerable<string> In(string dir, string pattern) { try { return Directory.Exists(dir) ? Directory.GetDirectories(dir, pattern) : new string[0]; } catch (Exception hid) { Log.Hidden(hid); return new string[0]; } }
            foreach (var d in In(Path.Combine(Local, "Claude-Data"), "*")) yield return d;
            yield return Path.Combine(Local, "Claude-3p");
            yield return Path.Combine(Roaming, "Claude");
            foreach (var p in Packages(In)) yield return Path.Combine(p, "LocalCache", "Roaming", "Claude");
        }
        static IEnumerable<string> Packages(Func<string, string, IEnumerable<string>> dirs) =>
            dirs(Path.Combine(Local, "Packages"), "Claude_*").Concat(dirs(Path.Combine(Local, "Packages"), "AnthropicPBC.Claude_*"));

        // the one in use: where Claude wrote last
        static readonly string[] Marks = { FileName, "Local State", "Preferences" };
        static DateTime Used(string dir) => Marks.Select(m => Path.Combine(dir, m)).Where(File.Exists).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max();
        public static string Config()
        {
            var best = Homes().Select(d => (d, at: Used(d))).Where(x => x.at > DateTime.MinValue).OrderByDescending(x => x.at).FirstOrDefault();
            return best.d == null ? null : Path.Combine(best.d, FileName);
        }
        static bool Installed() =>
            Directory.Exists(Path.Combine(Local, "AnthropicClaude")) || Directory.Exists(Path.Combine(Local, "Packages")) &&
            Directory.GetDirectories(Path.Combine(Local, "Packages")).Any(d => Path.GetFileName(d).StartsWith("Claude_") || Path.GetFileName(d).StartsWith("AnthropicPBC.Claude_"));

        public static string Says(State s)
        {
            switch (s)
            {
                case State.NoClaude: return "Claude Desktop isn't on this PC.";
                case State.NeverOpened: return "Open Claude once and sign in, then try again.";
                case State.Broken: return "Claude's settings file can't be read, so Refill left it alone.";
                case State.Busy: return "Couldn't save Claude's settings. Quit Claude, then try again.";
                default: return "";
            }
        }

        public static State Now(string exe)
        {
            try
            {
                string f = Config();
                if (f == null) return Installed() ? State.NeverOpened : State.NoClaude;
                if (!File.Exists(f)) return State.Off;
                var e = Entry(Read(f, out _));
                return e != null && Same(e, exe) ? State.On : State.Off;
            }
            catch (FormatException) { return State.Broken; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Log.Hidden(ex); return State.Busy; }
        }
        static bool Same(string entry, string exe) => MiniJson.Parse(entry) is Dictionary<string, object> d && string.Equals(MiniJson.Str(d, "command"), exe, StringComparison.OrdinalIgnoreCase);

        public static State Connect(string exe)
        {
            var now = Now(exe);
            if (now != State.Off) return now;
            string f = Config();
            return Guarded(() =>
            {
                string was = null; bool bom = false;
                if (File.Exists(f))
                {
                    was = Read(f, out bom);
                    With(was, exe);   // throws when it can't be read: before anything is written
                    File.Copy(f, Backup(f), true);
                }
                else File.Delete(Backup(f));
                Write(f, With(was, exe), bom, was);
                try { File.Delete(SeenFile); } catch (Exception hid) { Log.Hidden(hid); }
                return Now(exe) == State.On ? State.On : State.Busy;
            });
        }

        // the program each "refill" entry starts, over every place; unreadable: a settings file that can't be read
        public static (List<string> commands, bool unreadable) Commands()
        {
            var res = new List<string>(); bool unreadable = false;
            foreach (var f in Homes().Select(d => Path.Combine(d, FileName)).Where(File.Exists).ToList())
                try
                {
                    var e = Entry(Read(f, out _));
                    if (e != null) res.Add(MiniJson.Parse(e) is Dictionary<string, object> d ? MiniJson.Str(d, "command") ?? "" : "");
                }
                catch (Exception ex) when (ex is FormatException || ex is IOException || ex is UnauthorizedAccessException) { Log.Hidden(ex); unreadable = true; }
            return (res, unreadable);
        }

        // takes Refill out of every place it was put in; mine: only the entries whose program passes it
        public static State Disconnect(string exe, Func<string, bool> mine = null)
        {
            return Guarded(() =>
            {
                Exception first = null;
                foreach (var f in Homes().Select(d => Path.Combine(d, FileName)).Where(File.Exists).ToList())
                {
                    try
                    {
                        string was = Read(f, out bool bom);
                        var e = Entry(was);
                        if (e == null || mine != null && !(MiniJson.Parse(e) is Dictionary<string, object> d && mine(MiniJson.Str(d, "command") ?? ""))) continue;
                        // nothing else changed since: the file as it was, or none if there was none
                        string back = null; bool same = false;
                        try { back = File.Exists(Backup(f)) ? Read(Backup(f), out _) : null; same = With(back, exe) == was; }
                        catch (Exception hid) { Log.Hidden(hid); }   // a damaged backup: just take Refill's own entry out
                        if (same)
                        {
                            if (back == null) File.Delete(f); else { Write(f, back, bom, was); File.Delete(Backup(f)); }
                        }
                        else Write(f, Without(was), bom, was);
                    }
                    catch (Exception ex) when (ex is FormatException || ex is IOException || ex is UnauthorizedAccessException) { Log.Hidden(ex); first = first ?? ex; }
                }
                if (first != null) throw first;   // the others are done; this one is still said
                return Now(exe);
            });
        }

        static State Guarded(Func<State> act)
        {
            try { return act(); }
            catch (FormatException) { return State.Broken; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Log.Write("claude settings: " + ex.GetType().Name); return State.Busy; }
        }

        static string Backup(string f) => Path.Combine(Path.GetDirectoryName(f), BackupName);
        static string Read(string f, out bool bom)
        {
            var b = File.ReadAllBytes(f);
            bom = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
            try { return new UTF8Encoding(false, true).GetString(b, bom ? 3 : 0, b.Length - (bom ? 3 : 0)); }
            catch (ArgumentException) { throw new FormatException("not UTF-8"); }
        }
        // beside it first and then in its place, so it is never half written; not when Claude changed it meanwhile
        static void Write(string f, string text, bool bom, string was)
        {
            string tmp = f + ".refill.tmp";
            try
            {
                File.WriteAllText(tmp, text, new UTF8Encoding(bom));
                if (was == null) { File.Move(tmp, f); return; }
                if (Read(f, out _) != was) throw new IOException("changed meanwhile");
                File.Replace(tmp, f, null, true);
            }
            finally { try { File.Delete(tmp); } catch (Exception hid) { Log.Hidden(hid); } }
        }

        // ------------------------------------------------------------ Claude has started Refill's end of it
        static string SeenFile => Path.Combine(Paths.DataDir, "claude-seen.txt");
        public static bool Seen => File.Exists(SeenFile);
        public static void Note() { try { if (!Seen && Directory.Exists(Paths.DataDir)) File.WriteAllText(SeenFile, "Claude has used Refill since it was connected."); } catch (Exception hid) { Log.Hidden(hid); } }

        // ------------------------------------------------------------ the text of the file
        const string Servers = "mcpServers", Me = "refill";
        static string Mine(string exe, string ind, string nl) =>
            "\"" + Me + "\": {" + nl + ind + "  \"command\": " + JsonOut.Str(exe) + "," + nl + ind + "  \"args\": [\"--mcp\"]" + nl + ind + "}";

        // Refill's entry as it is written there; null when there is none
        internal static string Entry(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var e = Root(text).One(Servers)?.One(Me);
            return e == null ? null : text.Substring(e.Start, e.End - e.Start);
        }
        internal static string With(string text, string exe)
        {
            if (string.IsNullOrWhiteSpace(text)) return "{\n  \"" + Servers + "\": {\n    " + Mine(exe, "    ", "\n") + "\n  }\n}\n";
            string nl = text.Contains("\r\n") ? "\r\n" : "\n";
            var root = Root(text); var all = root.One(Servers);
            if (all == null) return Put(text, root, "\"" + Servers + "\": {" + nl + "    " + Mine(exe, "    ", nl) + nl + "  }", "  ", nl);
            if (all.Members == null) throw new FormatException(Servers + " isn't a list of names");
            var me = all.One(Me);
            if (me != null) return text.Substring(0, me.KeyStart) + Mine(exe, "    ", nl) + text.Substring(me.End);
            return Put(text, all, Mine(exe, "    ", nl), "    ", nl);
        }
        // as the last one in it
        static string Put(string text, Node into, string what, string ind, string nl)
        {
            var last = into.Members.LastOrDefault();
            if (last != null) return text.Substring(0, last.End) + "," + nl + ind + what + text.Substring(last.End);
            return text.Substring(0, into.Start + 1) + nl + ind + what + nl + ind.Substring(2) + text.Substring(into.End - 1);
        }
        internal static string Without(string text)
        {
            var all = Root(text).One(Servers); var me = all?.One(Me);
            if (me == null) return text;
            int i = all.Members.IndexOf(me);
            if (i > 0) return text.Substring(0, all.Members[i - 1].End) + text.Substring(me.End);
            if (all.Members.Count > 1) return text.Substring(0, me.KeyStart) + text.Substring(all.Members[1].KeyStart);
            return text.Substring(0, all.Start) + "{}" + text.Substring(all.End);
        }

        // where each value stands in the text. Strict: anything that isn't proper JSON throws, and then the file is left alone
        internal sealed class Node
        {
            public string Key; public int KeyStart, Start, End; public List<Node> Members;
            public Node One(string key)
            {
                var hit = Members?.Where(m => m.Key == key).ToList();
                if (hit == null || hit.Count == 0) return null;
                return hit.Count == 1 ? hit[0] : throw new FormatException(key + " is there twice");
            }
        }
        internal static Node Root(string t)
        {
            int i = 0; var n = Value(t, ref i, 0); Gap(t, ref i);
            if (i != t.Length || n.Members == null) throw new FormatException("not one object");
            return n;
        }
        static void Gap(string t, ref int i) { while (i < t.Length && (t[i] == ' ' || t[i] == '\t' || t[i] == '\r' || t[i] == '\n')) i++; }
        static char At(string t, int i) => i < t.Length ? t[i] : throw new FormatException("cut short");
        static Node Value(string t, ref int i, int deep)
        {
            if (deep > 100) throw new FormatException("too deep");
            Gap(t, ref i);
            var n = new Node { Start = i }; char c = At(t, i);
            if (c == '{' || c == '[')
            {
                bool names = c == '{'; char end = names ? '}' : ']';
                if (names) n.Members = new List<Node>();
                i++; Gap(t, ref i);
                if (At(t, i) == end) i++;
                else while (true)
                {
                    Gap(t, ref i); int at = i; string key = null;
                    if (names) { key = Str(t, ref i); Gap(t, ref i); if (At(t, i++) != ':') throw new FormatException("no colon"); }
                    var v = Value(t, ref i, deep + 1); v.Key = key; v.KeyStart = at;
                    n.Members?.Add(v);
                    Gap(t, ref i);
                    char x = At(t, i++);
                    if (x == end) break;
                    if (x != ',') throw new FormatException("no comma");
                }
            }
            else if (c == '"') Str(t, ref i);
            else
            {
                while (i < t.Length && (char.IsLetterOrDigit(t[i]) || t[i] == '-' || t[i] == '+' || t[i] == '.')) i++;
                string w = t.Substring(n.Start, i - n.Start);
                if (w != "true" && w != "false" && w != "null" && !System.Text.RegularExpressions.Regex.IsMatch(w, @"^-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?$")) throw new FormatException("odd word");
            }
            n.End = i;
            return n;
        }
        static string Str(string t, ref int i)
        {
            int from = i;
            if (At(t, i++) != '"') throw new FormatException("no quote");
            while (At(t, i) != '"')
            {
                if (t[i] < ' ') throw new FormatException("a line end in a word");
                i += t[i] == '\\' ? 2 : 1;
            }
            i++;
            return MiniJson.Parse(t.Substring(from, i - from)) as string ?? "";
        }
    }

    sealed partial class MainWindow
    {
        const string ClaudeName = "Let Claude manage your downloads", ClaudeOffer = "Tell Claude \"download this\" or \"pause everything\" and Refill does it.";
        PageRow claudeRow; FlatBtn claudeGo, claudeAgain, claudeGet, claudeCopy, claudeOff;

        void ClaudeRows()
        {
            kit.Section("Claude");
            claudeGo = kit.Button("Connect Claude", ClaudeConnect, true);
            claudeAgain = kit.Button("Try again", ClaudeConnect, true);
            claudeGet = kit.Button("Get Claude", () => OpenPath(ClaudeLink.GetIt), true);
            claudeCopy = kit.Button("Copy setup", () =>
            {
                try { Clipboard.SetText(Mcp.ConfigSnippet(Application.ExecutablePath)); } catch (Exception hid) { Log.Hidden(hid); DarkDialog.Tell(this, "Couldn't copy", "Another app is using the clipboard. Try again.", s); return; }
                DarkDialog.Tell(this, "Copied", "In Claude: Settings > Developer > Edit Config. Paste it there, save, then quit Claude and open it again.", s);
            });
            claudeOff = kit.Button("Disconnect", () => ClaudeShow(ClaudeLink.Disconnect(Application.ExecutablePath), true));
            claudeRow = Also(R(ClaudeName, ClaudeOffer, claudeGo, claudeCopy, claudeAgain, claudeGet, claudeOff), "Claude Desktop connect setup config MCP");
            ClaudeShow(ClaudeLink.Now(Application.ExecutablePath), false);
            var p = secPanels["browser"];
            p.VisibleChanged += (o, e) => { if (p.Visible && !p.IsDisposed && !claudeFailed) ClaudeShow(ClaudeLink.Now(Application.ExecutablePath), false); };
        }
        bool claudeFailed;
        void ClaudeConnect() => ClaudeShow(ClaudeLink.Connect(Application.ExecutablePath), true);
        public void ClaudePressForTest(bool on) { if (on) ClaudeConnect(); else ClaudeShow(ClaudeLink.Disconnect(Application.ExecutablePath), true); }
        public string ClaudeSaysForTest => claudeRow.Name == ClaudeName ? "" : claudeRow.Name + " | " + claudeRow.Note;

        // pressed: he asked for it, so what went wrong is said; before that the row only offers it
        void ClaudeShow(ClaudeLink.State now, bool pressed)
        {
            bool on = now == ClaudeLink.State.On, bad = pressed && now != ClaudeLink.State.On && now != ClaudeLink.State.Off;
            claudeFailed = bad;
            var k = kits[secPanels["browser"]];
            k.Together(() =>
            {
                k.SetShown(claudeGo, !on && !bad);
                k.SetShown(claudeAgain, bad && now != ClaudeLink.State.NoClaude);
                k.SetShown(claudeGet, bad && now == ClaudeLink.State.NoClaude);
                k.SetShown(claudeCopy, bad);
                k.SetShown(claudeOff, on);
                claudeRow.Name = on ? "Connected to Claude" : bad ? "Not connected" : ClaudeName;
                claudeRow.Note = bad ? ClaudeLink.Says(now) : !on ? ClaudeOffer : (ClaudeLink.Seen ? "Ask" : "Quit Claude and open it again once. Then ask") +
                    " \"Download this link\" or \"What is Refill downloading?\" It can add, pause, retry or cancel downloads, nothing else.";
            });
        }
    }
}
