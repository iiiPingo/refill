using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using Refill;

// Connect Claude, on made-up folders only: Claude's real settings are never looked at here.
static partial class Test
{
    static void ClaudeLinkTests()
    {
        const string exe = @"C:\Apps\Refill\Refill.exe";
        string home = Path.Combine(root, "claude"), local = Path.Combine(home, "Local"), roam = Path.Combine(home, "Roaming"), was = Paths.DataDir;
        string dir = Path.Combine(local, "Claude-Data", "claude_abc"), f = Path.Combine(dir, ClaudeLink.FileName), keep = Path.Combine(dir, ClaudeLink.BackupName);
        Directory.CreateDirectory(local); Directory.CreateDirectory(roam);
        ClaudeLink.LocalForTest = local; ClaudeLink.RoamingForTest = roam; Paths.DataDir = Path.Combine(home, "Data"); Directory.CreateDirectory(Paths.DataDir);
        try
        {
            Check(ClaudeLink.Connect(exe) == ClaudeLink.State.NoClaude, "claude: not on this PC");
            Directory.CreateDirectory(Path.Combine(local, "Packages", "Claude_abc"));
            Check(ClaudeLink.Connect(exe) == ClaudeLink.State.NeverOpened, "claude: there, but never opened");
            Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "Preferences"), "{}");
            Check(ClaudeLink.Connect(exe) == ClaudeLink.State.On && ClaudeLink.Entry(File.ReadAllText(f)).Contains("--mcp"), "claude: no settings file yet: one is made");
            Check(ClaudeLink.Connect(exe) == ClaudeLink.State.On, "claude: a second press changes nothing");
            Check(ClaudeLink.Disconnect(exe) == ClaudeLink.State.Off && !File.Exists(f), "claude: and Disconnect takes it away again");

            var files = new[]
            {
                "", "{}", "{ }", "{\"mcpServers\":{}}", "{\r\n\t\"theme\": \"dark\",\r\n\t\"id\": 283746529384756293,\r\n\t\"n\": 1.10\r\n}\r\n",
                "{\"mcpServers\":{\"files\":{\"command\":\"npx\",\"args\":[\"-y\",\"a b\"],\"env\":{\"K\":\"\\u00e9 \\\" }\"}}},\"scale\":0}",
                "{\n  \"mcpServers\": {\n    \"one\": { \"command\": \"a\" },\n    \"Refill\": { \"command\": \"his own\" }\n  },\n  \"prefs\": { \"mcpServers\": [1, 2] }\n}",
            };
            foreach (var text in files) foreach (bool bom in new[] { false, true })
            {
                File.WriteAllText(f, text, new UTF8Encoding(bom)); var bytes = File.ReadAllBytes(f);
                bool on = ClaudeLink.Connect(exe) == ClaudeLink.State.On; string with = File.ReadAllText(f);
                bool good = on && MiniJson.Whole(with) && ClaudeLink.Root(with) != null && File.ReadAllBytes(keep).SequenceEqual(bytes) && (text.Length < 5 || ClaudeLink.Without(with).Contains(text.Contains("one") ? "his own" : text.Contains("npx") ? "a b" : ""));
                bool off = ClaudeLink.Disconnect(exe) == ClaudeLink.State.Off;
                Check(good && off && File.ReadAllBytes(f).SequenceEqual(bytes) && Directory.GetFiles(dir).Length == 2, "claude: in and out, the file is the same to the byte (" + text.Length + (bom ? " bom" : "") + ")", with);
            }

            // a copy of a real one, when asked for by name (only the copy is touched)
            string copy = Environment.GetEnvironmentVariable("REFILL_CLAUDE_COPY");
            if (copy != null)
            {
                File.Copy(copy, f, true); var bytes = File.ReadAllBytes(f);
                bool on = ClaudeLink.Connect(exe) == ClaudeLink.State.On, grew = File.ReadAllBytes(f).Length > bytes.Length;
                Check(on && grew && ClaudeLink.Disconnect(exe) == ClaudeLink.State.Off && File.ReadAllBytes(f).SequenceEqual(bytes), "claude: a copy of a real file goes in and out the same to the byte");
                File.Delete(keep);
            }

            // Claude wrote to it in between: that stays, only Refill's entry goes
            File.WriteAllText(f, files[5]); ClaudeLink.Connect(exe);
            File.WriteAllText(f, File.ReadAllText(f).Replace("\"scale\":0", "\"scale\":3"));
            Check(ClaudeLink.Disconnect(exe) == ClaudeLink.State.Off && File.ReadAllText(f) == files[5].Replace("\"scale\":0", "\"scale\":3"), "claude: what changed meanwhile is kept", File.ReadAllText(f));
            File.WriteAllText(f, "{\"mcpServers\":{\"refill\":{\"command\":\"C:\\\\Old\\\\Refill.exe\"},\"b\":{\"command\":\"x\"}}}");
            Check(ClaudeLink.Connect(exe) == ClaudeLink.State.On && ClaudeLink.Entry(File.ReadAllText(f)).Contains("Apps") && File.ReadAllText(f).EndsWith(",\"b\":{\"command\":\"x\"}}}"), "claude: an old place of Refill's is put right");
            Check(ClaudeLink.Without(File.ReadAllText(f)) == "{\"mcpServers\":{\"b\":{\"command\":\"x\"}}}", "claude: the first of two is taken out cleanly");

            // files that can't be read stay exactly as they are
            foreach (var bad in new[] { "{", "{\"a\":1,}", "{\"a\":1} x", "[]", "null", "{\"mcpServers\":[]}", "{\"mcpServers\":null}", "{\"a\":\"line\nend\"}", "{'a':1}", "// note\n{}", "{\"a\":tru}", "{\"mcpServers\":{},\"mcpServers\":{}}", new string('[', 5000) })
            {
                File.WriteAllText(f, bad); File.Delete(keep);
                Check(ClaudeLink.Connect(exe) == ClaudeLink.State.Broken && File.ReadAllText(f) == bad && !File.Exists(keep), "claude: left alone: " + bad.Substring(0, Math.Min(30, bad.Length)).Replace("\n", " "));
            }
            File.WriteAllBytes(f, new byte[] { 0x7B, 0x22, 0xFF, 0xFE, 0x22, 0x3A, 0x31, 0x7D });
            Check(ClaudeLink.Connect(exe) == ClaudeLink.State.Broken, "claude: not even text: left alone");
            File.WriteAllText(f, "{}");
            using (new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read)) Check(ClaudeLink.Connect(exe) == ClaudeLink.State.Busy, "claude: held open by something: it says so");
            Check(File.ReadAllText(f) == "{}" && !Directory.GetFiles(dir, "*.tmp").Any(), "claude: and nothing is left behind");

            // the one Claude used last is the one
            string old = Path.Combine(roam, "Claude"); Directory.CreateDirectory(old); File.WriteAllText(Path.Combine(old, ClaudeLink.FileName), "{}"); File.SetLastWriteTimeUtc(Path.Combine(old, ClaudeLink.FileName), DateTime.UtcNow.AddDays(-9));
            Check(Paths.Same(ClaudeLink.Config(), f), "claude: the folder in use is picked, not an old one");
            File.SetLastWriteTimeUtc(Path.Combine(old, ClaudeLink.FileName), DateTime.UtcNow.AddDays(1));
            Check(Paths.Same(ClaudeLink.Config(), Path.Combine(old, ClaudeLink.FileName)), "claude: whichever that is");
            Directory.Delete(old, true);

            // the card
            var st = new Settings { FilesRoot = Path.Combine(home, "Files"), WatchDownloads = false }; st.Save();
            var w = new MainWindow(st, new History(Path.Combine(home, "h.log")), new Snapshot(Path.Combine(home, "s.txt"))) { forTest = true, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(0, 0), Text = "TEST" };
            try
            {
                w.Show(); w.ShowPageForTest(9); w.SelectSectionForTest("browser"); Pump(200);
                Check(w.ClaudeSaysForTest == "", "claude card: only its button until it is pressed");
                w.ClaudePressForTest(true);
                Check(w.ClaudeSaysForTest.StartsWith("Connected to Claude | Quit Claude and open it again once."), "claude card: Connected, and what to do next", w.ClaudeSaysForTest);
                ClaudeLink.Note(); w.SelectSectionForTest("general"); w.SelectSectionForTest("browser"); Pump(100);
                Check(w.ClaudeSaysForTest.StartsWith("Connected to Claude | Ask "), "claude card: once Claude has used it, no more about restarting", w.ClaudeSaysForTest);
                w.ClaudePressForTest(false);
                Check(w.ClaudeSaysForTest == "" && File.ReadAllText(f) == "{}", "claude card: Disconnect goes back to the start");
                File.WriteAllText(f, "{oops"); w.ClaudePressForTest(true);
                Check(w.ClaudeSaysForTest.StartsWith("Not connected | Claude's settings file can't be read"), "claude card: a broken file is said in one sentence", w.ClaudeSaysForTest);
                File.WriteAllText(f, "{}"); w.ClaudePressForTest(true);
                Check(w.ClaudeSaysForTest.StartsWith("Connected to Claude"), "claude card: and Try again works");
            }
            finally { w.Close(); w.Dispose(); }
        }
        finally { ClaudeLink.LocalForTest = ClaudeLink.RoamingForTest = null; Paths.DataDir = was; }
    }
}
