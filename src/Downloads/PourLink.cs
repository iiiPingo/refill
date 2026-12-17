using System;
using System.Collections.Generic;
using System.IO;

namespace Refill
{
    // Pour's side of the shared browser extension: its door's port and pairing code, read from Pour's own settings.ini.
    // Pour sits beside Refill in %APPDATA% (tests move Paths.DataDir, so this follows into the sandbox).
    static partial class PourLink
    {
        public const int DefaultPort = 17346;

        public static string Dir
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("POUR_DATA");
                if (!string.IsNullOrWhiteSpace(env)) return env;
                string parent = Path.GetDirectoryName(Paths.DataDir.TrimEnd('\\', '/'));
                return Path.Combine(string.IsNullOrEmpty(parent) ? "." : parent, "Pour");
            }
        }

        // webport= and webtoken= from Pour's settings.ini; token "" when Pour isn't installed or its door is off
        public static void Read(out int port, out string token)
        {
            port = DefaultPort; token = "";
            try
            {
                string f = Path.Combine(Dir, "settings.ini");
                if (!File.Exists(f)) return;
                bool on = false;
                foreach (var raw in File.ReadAllLines(f))
                {
                    int eq = raw.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = raw.Substring(0, eq).Trim().ToLowerInvariant(), v = raw.Substring(eq + 1).Trim();
                    if (k == "webport" && int.TryParse(v, out int p) && p > 1024 && p < 65536) port = p;
                    else if (k == "webtoken") token = v;
                    else if (k == "webext") on = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase);
                }
                if (!on) token = "";
            }
            catch (Exception ex) { Log.Write("pour link: " + ex.Message); token = ""; }
        }

        // what config.json carries for Pour; an extension already paired by hand keeps its code when Pour can't be read
        public static void Into(Dictionary<string, object> cfg, Dictionary<string, object> old)
        {
            Read(out int port, out string token);
            if (token.Length == 0 && old != null)
            {
                token = MiniJson.Str(old, "pourToken") ?? "";
                if (old.TryGetValue("pourPort", out var op)) try { port = Convert.ToInt32(op, System.Globalization.CultureInfo.InvariantCulture); } catch { }
            }
            cfg["pourPort"] = port;
            cfg["pourToken"] = token;
        }
    }
}
