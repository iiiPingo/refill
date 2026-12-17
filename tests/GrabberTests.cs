using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Refill;

// web video grabber: the shared extension carries Pour's pairing next to Refill's, and finds videos without new browser asks
static partial class Test
{
    static void GrabberTests()
    {
        string r = Path.Combine(root, "grabber");
        if (Directory.Exists(r)) Directory.Delete(r, true);
        Directory.CreateDirectory(r);
        string keepData = Paths.DataDir; Paths.DataDir = Path.Combine(r, "Refill");
        Directory.CreateDirectory(Paths.DataDir);
        try
        {
            string pour = Path.Combine(r, "Pour");
            Check(PourLink.Dir == pour, "grabber: Pour's settings are looked for beside Refill's", PourLink.Dir);
            PourLink.Read(out int p0, out string t0);
            Check(p0 == 17346 && t0 == "", "grabber: no Pour installed, nothing paired");

            Directory.CreateDirectory(pour);
            File.WriteAllText(Path.Combine(pour, "settings.ini"), "webport=17400\nwebtoken=pour-abc\nwebext=0\n");
            PourLink.Read(out int p1, out string t1);
            Check(t1 == "", "grabber: Pour's browser switch off, no pairing handed out");
            File.WriteAllText(Path.Combine(pour, "settings.ini"), "theme=dark\nwebext=1\nwebport=17400\nwebtoken=pour-abc\n");
            PourLink.Read(out int p2, out string t2);
            Check(p2 == 17400 && t2 == "pour-abc", "grabber: Pour's port and pairing code read from its settings.ini", p2 + " " + t2);

            var st = new Settings { DlToken = "tok-g", DlPort = 17345 };
            string err = BrowserExtension.Export(st, out string dir);
            Check(err == null, "grabber: extension written", err);
            string cfgFile = Path.Combine(dir, "config.json");
            var c = MiniJson.Parse(File.ReadAllText(cfgFile)) as Dictionary<string, object>;
            Check(c != null && MiniJson.Str(c, "token") == "tok-g" && MiniJson.Str(c, "pourToken") == "pour-abc" && Convert.ToInt32(c["pourPort"]) == 17400,
                "grabber: one config.json pairs both apps", File.ReadAllText(cfgFile));

            Check(BrowserExtension.FollowPort(5151), "grabber: Refill's port moves");
            c = MiniJson.Parse(File.ReadAllText(cfgFile)) as Dictionary<string, object>;
            Check(Convert.ToInt32(c["port"]) == 5151 && MiniJson.Str(c, "pourToken") == "pour-abc", "grabber: moving Refill's port keeps Pour's pairing", File.ReadAllText(cfgFile));

            File.Delete(Path.Combine(pour, "settings.ini"));
            Check(BrowserExtension.FollowPort(5152), "grabber: port moves again with Pour gone");
            c = MiniJson.Parse(File.ReadAllText(cfgFile)) as Dictionary<string, object>;
            Check(MiniJson.Str(c, "pourToken") == "pour-abc", "grabber: a pairing already saved isn't wiped when Pour can't be read");

            foreach (var f in new[] { "media.js", "grabber.js", "grabber-bg.js", "drm-watch.js" })
                Check(File.Exists(Path.Combine(dir, f)), "grabber: " + f + " is written out with the extension");
            string bg = File.ReadAllText(Path.Combine(dir, "background.js")), gbg = File.ReadAllText(Path.Combine(dir, "grabber-bg.js"));
            Check(bg.Contains("importScripts(\"media.js\", \"grabber-bg.js\")"), "grabber: the background loads the grabber");
            Check(gbg.Contains("X-Pour-Token") && gbg.Contains("\"/grab\"") && gbg.Contains("127.0.0.1"), "grabber: streams go to Pour's door on this PC only");
            Check(gbg.Contains("grab: false"), "grabber: finding videos is off until switched on");
            var man = MiniJson.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json"))) as Dictionary<string, object>;
            var opt = ((man["optional_permissions"] as List<object>) ?? new List<object>()).OfType<string>().ToList();
            Check(opt.Count == 1 && opt[0] == "webRequest", "grabber: watching the network is asked for only when switched on", string.Join(",", opt));
            foreach (var f in Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories).Where(x => x.EndsWith(".js") || x.EndsWith(".html") || x.EndsWith(".json") || x.EndsWith(".css")))
            {
                var b = File.ReadAllBytes(f);
                Check(!(b.Length > 2 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF), "grabber: no BOM in " + Path.GetFileName(f));
            }
        }
        finally { Paths.DataDir = keepData; }
    }
}
