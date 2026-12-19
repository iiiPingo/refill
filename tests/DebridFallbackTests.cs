using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Refill;

// 2.2.1: TorBox / Real-Debrid routing. Everything is faked: the service answers from a script, aria2 and the clock are stand-ins,
// nothing goes online and nothing touches his real downloads list or aria2.
static partial class Test
{
    const long GB = 1073741824L;

    static void DebridFallbackTests()
    {
        string r = Path.Combine(root, "debridfb");
        Directory.CreateDirectory(r);
        string oldData = Paths.DataDir;
        Paths.DataDir = Path.Combine(r, "AppData");
        Directory.CreateDirectory(Paths.DataDir);
        var oldGet = TorrentGet.GetForTest;
        TorrentGet.GetForTest = u => throw new System.Net.WebException("offline in the tests");
        var calls = new List<string>();
        var bodies = new List<string>();
        var aria = new List<DlItem>();
        var clock = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
        Func<string, string, (int, string)> reply = (m, u) => (404, "{}");
        var st = new Settings { Debrid = "torbox", DebridKey = "k", DlFolder = Path.Combine(r, "dl") };
        Downloads.Client.SendOverride = (m, u, form, ct) =>
        {
            calls.Add(m + " " + u);
            bodies.Add(form != null && form.ContainsKey("json") ? form["json"] : "");
            return Task.FromResult(reply(m, u));
        };
        Downloads.EnsureAriaHook = s => null;
        int gids = 0;
        Downloads.AriaAddHook = (it, paused) => { aria.Add(it.Copy()); return "gid" + (++gids); };
        Downloads.ClockHook = () => clock;
        Downloads.SettingsHook = () => st;
        try
        {
            void Reset()
            {
                try { File.Delete(DlStore.FilePath); } catch { }
                calls.Clear(); bodies.Clear(); aria.Clear(); clock = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
                st = new Settings { Debrid = "torbox", DebridKey = "k", DlFolder = Path.Combine(r, "dl") };
            }
            void Pump1()
            {
                DlStore.Update(l => { foreach (var j in l.Where(x => x.State == "job")) j.Lease = ""; return true; });
                Downloads.Pump(st);
            }
            string Json(string state, double progress, long size, string extra = "") =>
                "{\"success\":true,\"data\":[{\"id\":5,\"name\":\"Pack.zip\",\"download_state\":\"" + state + "\",\"progress\":" + progress.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"size\":" + size + ",\"files\":[" + extra + "]}]}";
            const string host = "https://gofile.io/d/abc";
            const string magnet = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Show";
            Func<string, string, (int, string)> webdl(Func<string> mylist) => (m, u) =>
            {
                if (u.Contains("/webdl/createwebdownload")) return (200, "{\"success\":true,\"data\":{\"webdownload_id\":5}}");
                if (u.Contains("/webdl/mylist")) return (200, mylist());
                if (u.Contains("/webdl/controlwebdownload")) return (200, "{\"success\":true}");
                return (404, "{}");
            };
            Func<string, string, (int, string)> tbox(Func<string> mylist) => (m, u) =>
            {
                if (u.Contains("/torrents/createtorrent")) return (200, "{\"success\":true,\"data\":{\"torrent_id\":5}}");
                if (u.Contains("/torrents/mylist")) return (200, mylist());
                if (u.Contains("/torrents/controltorrent")) return (200, "{\"success\":true}");
                return (404, "{}");
            };

            // ---- A: honest status while TorBox fetches a file-host link
            Reset();
            reply = webdl(() => Json("downloading", 0.42, 5 * GB));
            var h = Downloads.Add(st, new DlRequest { Url = host, Cookie = "sid=1", Referer = "https://gofile.io/" });
            Check(h.Item.Kind == "debrid" && Downloads.Describe(h.Item) == "Sending to TorBox…", "debrid 2.2.1: a link just handed over says Sending", Downloads.Describe(h.Item));
            Pump1();
            var hi = Item(h.Item.Id);
            Check(hi != null && hi.Remote == "5" && Downloads.Describe(hi) == "TorBox is fetching it · 42% · 5.00 GB", "debrid 2.2.1: hoster link shows TorBox is fetching it, percent and size", hi == null ? "gone" : Downloads.Describe(hi));

            // ---- B: stall -> after the give-up minutes TorBox's copy is deleted and aria2 gets the original link
            clock = clock.AddMinutes(9); Pump1();
            Check(Item(h.Item.Id)?.State == "job", "debrid 2.2.1: still waiting at 9 of 10 minutes");
            reply = webdl(() => Json("downloading", 0.43, 5 * GB));
            clock = clock.AddMinutes(5); Pump1();
            Check(Item(h.Item.Id)?.State == "job", "debrid 2.2.1: any progress starts the minutes again");
            clock = clock.AddMinutes(11); Pump1();
            var fb = Item(h.Item.Id);
            Check(fb != null && fb.Kind == "file" && fb.State == "waiting" && fb.Gid.StartsWith("gid") && fb.Note == "TorBox couldn't get it, downloading it directly", "debrid 2.2.1: stalled hoster link goes to aria2 with a note", fb == null ? "gone" : fb.Kind + " " + fb.State + " " + fb.Note);
            Check(aria.Count == 1 && aria[0].Url == host && aria[0].Cookie == "sid=1" && aria[0].Referer == "https://gofile.io/", "debrid 2.2.1: aria2 gets the original link with its cookie and referer");
            Check(calls.Any(c => c.Contains("/webdl/controlwebdownload")) && bodies.Any(b => b.Contains("\"webdl_id\":5") && b.Contains("delete")), "debrid 2.2.1: the web download is deleted at TorBox");
            Check(Downloads.Describe(fb).StartsWith("TorBox couldn't get it, downloading it directly"), "debrid 2.2.1: the row says so", Downloads.Describe(fb));

            // ---- failed state: right away, no waiting
            Reset();
            reply = webdl(() => Json("error", 0, 0));
            h = Downloads.Add(st, new DlRequest { Url = host });
            Pump1();
            fb = Item(h.Item.Id);
            Check(fb != null && fb.Kind == "file" && fb.State == "waiting" && aria.Count == 1, "debrid 2.2.1: a failed hoster download falls back at once", fb?.Kind + " " + fb?.State);

            // torrent: failed
            Reset();
            reply = tbox(() => Json("failed", 0, 0));
            var t = Downloads.Add(st, new DlRequest { Url = magnet });
            Check(t.Item.Kind == "debrid" && t.Item.Torrent, "debrid 2.2.1: a magnet goes to the service first");
            Pump1();
            fb = Item(t.Item.Id);
            Check(fb != null && fb.Kind == "torrent" && fb.State == "waiting" && fb.Note == "TorBox couldn't get it, downloading it over P2P" && aria.Count == 1 && aria[0].Url == magnet, "debrid 2.2.1: a failed torrent falls back to aria2 over P2P", fb?.Kind + " " + fb?.Note);
            Check(bodies.Any(b => b.Contains("\"torrent_id\":5") && b.Contains("delete")) && calls.Any(c => c.Contains("/torrents/controltorrent")), "debrid 2.2.1: the torrent is deleted at TorBox");

            // torrent: stalled for the give-up time
            Reset(); st.DebridGiveUpMin = 20;
            reply = tbox(() => Json("stalled (no seeds)", 0.1, 4 * GB));
            t = Downloads.Add(st, new DlRequest { Url = magnet });
            Pump1(); clock = clock.AddMinutes(19); Pump1();
            Check(Item(t.Item.Id)?.State == "job" && Downloads.Describe(Item(t.Item.Id)) == "TorBox is fetching it · 10% · 4.00 GB", "debrid 2.2.1: torrent shows progress and size, still waiting at 19 of 20 minutes", Downloads.Describe(Item(t.Item.Id)));
            clock = clock.AddMinutes(2); Pump1();
            Check(Item(t.Item.Id)?.Kind == "torrent" && Item(t.Item.Id)?.State == "waiting", "debrid 2.2.1: a stalled torrent falls back after the set minutes");

            // ---- D: size limit
            Reset();
            reply = tbox(() => Json("downloading", 0.1, 1 * GB));
            var big = Downloads.Add(st, new DlRequest { Url = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Big&xl=" + (300 * GB) });
            fb = Item(big.Item.Id);
            Check(big.Error == null && fb.Kind == "torrent" && calls.Count == 0 && aria.Count == 1 && fb.Note.StartsWith("Over your TorBox size limit") && fb.Note.EndsWith("over P2P"), "debrid 2.2.1: a magnet over the limit goes to aria2 without calling TorBox", string.Join(",", calls) + " " + fb.Note);

            string tf = Path.Combine(r, "huge.torrent");
            File.WriteAllText(tf, "d4:infod6:lengthi300000000000e4:name4:Hugeee");
            Reset();
            var bt = Downloads.Add(st, new DlRequest { Url = tf });
            fb = Item(bt.Item.Id);
            Check(bt.Error == null && fb != null && fb.Kind == "torrent" && calls.Count == 0 && aria.Count == 1, "debrid 2.2.1: a .torrent file over the limit goes to aria2 without calling TorBox", bt.Error + " " + string.Join(",", calls));

            // size unknown until TorBox lists the files
            Reset();
            string files = "{\"id\":0,\"name\":\"Big/a.mkv\",\"short_name\":\"a.mkv\",\"size\":" + (300 * GB) + "}";
            reply = tbox(() => Json("cached", 1, 0, files).Replace("\"download_state\":\"cached\"", "\"download_state\":\"cached\",\"download_present\":true"));
            t = Downloads.Add(st, new DlRequest { Url = magnet });
            Pump1();
            fb = Item(t.Item.Id);
            Check(fb != null && fb.Kind == "torrent" && fb.State == "waiting" && calls.Any(c => c.Contains("createtorrent")) && calls.Any(c => c.Contains("controltorrent")), "debrid 2.2.1: a torrent that turns out too big is deleted at TorBox and goes P2P", fb?.Kind + " " + fb?.State);

            // over-size hoster
            Reset();
            reply = webdl(() => Json("downloading", 0.01, 300 * GB));
            h = Downloads.Add(st, new DlRequest { Url = host });
            Pump1();
            fb = Item(h.Item.Id);
            Check(fb != null && fb.Kind == "file" && fb.State == "waiting" && aria.Count == 1 && aria[0].Url == host && fb.Note.EndsWith("directly") && calls.Any(c => c.Contains("controlwebdownload")), "debrid 2.2.1: a file-host link over the limit downloads directly", fb?.Kind + " " + fb?.Note);

            // limit 0 = no limit
            Reset(); st.DebridMaxGB = 0;
            reply = webdl(() => Json("downloading", 0.01, 300 * GB));
            h = Downloads.Add(st, new DlRequest { Url = host });
            Pump1();
            Check(Item(h.Item.Id)?.State == "job" && aria.Count == 0, "debrid 2.2.1: size 0 means no limit (hoster)");
            Reset(); st.DebridMaxGB = 0;
            reply = tbox(() => Json("downloading", 0.01, 300 * GB));
            t = Downloads.Add(st, new DlRequest { Url = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Big&xl=" + (300 * GB) });
            Pump1();
            Check(Item(t.Item.Id)?.Kind == "debrid" && aria.Count == 0, "debrid 2.2.1: size 0 means no limit (torrent)");

            // ---- QuotaExceeded and plan errors
            Reset();
            reply = (m, u) => u.Contains("createtorrent") ? (200, "{\"success\":false,\"error\":\"ACTIVE_LIMIT\",\"detail\":\"Active torrent limit reached\"}") : (404, "{}");
            t = Downloads.Add(st, new DlRequest { Url = magnet });
            Pump1();
            fb = Item(t.Item.Id);
            Check(fb != null && fb.Kind == "torrent" && fb.State == "waiting" && aria.Count == 1, "debrid 2.2.1: TorBox limit reached falls back to aria2", fb?.Kind + " " + fb?.State);
            Reset();
            reply = (m, u) => u.Contains("createwebdownload") ? (200, "{\"success\":false,\"error\":\"PLAN_RESTRICTED_FEATURE\",\"detail\":\"File is larger than your plan allows\"}") : (404, "{}");
            h = Downloads.Add(st, new DlRequest { Url = host });
            Pump1();
            fb = Item(h.Item.Id);
            Check(fb != null && fb.Kind == "file" && fb.State == "waiting" && aria.Count == 1, "debrid 2.2.1: a size or plan error from TorBox falls back", fb?.Kind + " " + fb?.State + " " + fb?.Error);
            Reset(); st.DebridFallback = "error";
            reply = (m, u) => u.Contains("createwebdownload") ? (200, "{\"success\":false,\"error\":\"PLAN_RESTRICTED_FEATURE\",\"detail\":\"File is larger than your plan allows\"}") : (404, "{}");
            h = Downloads.Add(st, new DlRequest { Url = host });
            Pump1();
            Check(Item(h.Item.Id)?.Kind == "file" && aria.Count == 1, "debrid 2.2.1: a size error still goes direct in Show an error mode (it is a size rule)");

            // a wrong key is always shown
            Reset();
            reply = (m, u) => (403, "{\"success\":false,\"error\":\"AUTH_ERROR\"}");
            h = Downloads.Add(st, new DlRequest { Url = host });
            Pump1();
            Check(Item(h.Item.Id)?.State == "error" && aria.Count == 0, "debrid 2.2.1: a wrong key shows the error, no fallback");

            // ---- C: "Show an error" keeps the error (and still cleans up at the service)
            Reset(); st.DebridFallback = "error";
            reply = tbox(() => Json("error", 0, 0));
            t = Downloads.Add(st, new DlRequest { Url = magnet });
            Pump1();
            fb = Item(t.Item.Id);
            Check(fb != null && fb.State == "error" && fb.Kind == "debrid" && fb.Error.Contains("TorBox couldn't get it") && aria.Count == 0, "debrid 2.2.1: Show an error keeps the error and does not download", fb?.State + " " + fb?.Error);
            Check(calls.Any(c => c.Contains("controltorrent")), "debrid 2.2.1: Show an error still deletes it at TorBox");
            // ... and the row's own button still takes it over afterwards
            Check(Downloads.DownloadMyself(st, t.Item.Id) == null && Item(t.Item.Id)?.Kind == "torrent" && Item(t.Item.Id)?.State == "waiting" && aria.Count == 1, "debrid 2.2.1: Download it myself works on a failed row");
            Reset(); st.DebridFallback = "error";
            clock = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);
            reply = webdl(() => Json("downloading", 0.2, GB));
            h = Downloads.Add(st, new DlRequest { Url = host });
            Pump1(); clock = clock.AddMinutes(11); Pump1();
            Check(Item(h.Item.Id)?.State == "error" && aria.Count == 0 && Item(h.Item.Id).Error.Contains("10 minutes"), "debrid 2.2.1: Show an error after a stall says how long", Item(h.Item.Id)?.Error);

            // ---- F: cancel and "Download it myself instead" delete the remote job
            Reset();
            reply = tbox(() => Json("downloading", 0.3, GB));
            t = Downloads.Add(st, new DlRequest { Url = magnet });
            Pump1();
            calls.Clear(); bodies.Clear();
            Check(Downloads.Cancel(t.Item.Id) == null && Item(t.Item.Id) == null && bodies.Any(b => b.Contains("\"torrent_id\":5") && b.Contains("delete")), "debrid 2.2.1: cancelling a torrent row deletes it at TorBox", string.Join(",", calls));
            Reset();
            reply = webdl(() => Json("downloading", 0.3, GB));
            h = Downloads.Add(st, new DlRequest { Url = host });
            Pump1();
            calls.Clear(); bodies.Clear();
            Check(Downloads.Cancel(h.Item.Id) == null && bodies.Any(b => b.Contains("\"webdl_id\":5") && b.Contains("delete")) && calls.Any(c => c.Contains("controlwebdownload")), "debrid 2.2.1: cancelling a hoster row deletes the web download");
            Reset();
            reply = webdl(() => Json("downloading", 0.3, GB));
            h = Downloads.Add(st, new DlRequest { Url = host });
            Pump1();
            calls.Clear(); bodies.Clear();
            Check(Downloads.DownloadMyself(st, h.Item.Id) == null, "debrid 2.2.1: Download it myself instead is accepted");
            fb = Item(h.Item.Id);
            Check(fb != null && fb.Kind == "file" && fb.State == "waiting" && aria.Count == 1 && aria[0].Url == host && calls.Any(c => c.Contains("controlwebdownload")), "debrid 2.2.1: Download it myself deletes at TorBox and restarts through aria2", fb?.Kind + " " + fb?.State);
            Check(Downloads.DownloadMyself(st, h.Item.Id) != null, "debrid 2.2.1: Download it myself only on a service row");

            // route switches
            Reset(); st.DlDebridTorrents = false;
            t = Downloads.Add(st, new DlRequest { Url = magnet });
            Check(t.Item.Kind == "torrent" && calls.Count == 0 && aria.Count == 1, "debrid 2.2.1: Use it for torrents off sends magnets to aria2");
            Reset(); st.DlHosters = false;
            h = Downloads.Add(st, new DlRequest { Url = host });
            Check(h.Item.Kind == "file" && aria.Count == 1, "debrid 2.2.1: Use it for file-host links off downloads them directly");
            Reset();
            t = Downloads.Add(st, new DlRequest { Url = magnet, Mode = "torrent" });
            Check(t.Item.Kind == "torrent" && calls.Count == 0, "debrid 2.2.1: Quick Download 'on this PC' still skips the service");

            // parsers
            var pf = DebridClient.ParseTorBoxTorrentInfo(Json("error", 0, 0), 5);
            var ps = DebridClient.ParseTorBoxTorrentInfo(Json("stalled (no seeds)", 0, 0), 5);
            var pc = DebridClient.ParseTorBoxTorrentInfo(Json("cached", 1, 0).Replace("\"download_state\":\"cached\"", "\"download_state\":\"cached\",\"download_present\":true"), 5);
            Check(pf.IsOk && pf.Value.Failed && !ps.Value.Failed && !pc.Value.Failed, "debrid 2.2.1: failed and error states are failures, stalled is not");
            Check(DebridClient.IsLimitText("File too large for your plan") && DebridClient.IsSizeText("File too large for your plan") && !DebridClient.IsSizeText("Active torrent limit reached") && !DebridClient.IsLimitText("Could not reach TorBox"), "debrid 2.2.1: size, limit and plan errors are told apart");
            Check(TorrentGet.SizeOf(System.Text.Encoding.ASCII.GetBytes("d4:infod5:filesld6:lengthi100e4:pathl1:aeed6:lengthi50e4:pathl1:beee4:name1:xee")) == 150 && TorrentGet.SizeOfMagnet("magnet:?xt=urn:btih:abc&xl=12345&dn=x") == 12345 && TorrentGet.SizeOfMagnet(magnet) == 0, "debrid 2.2.1: torrent size from file and from magnet xl");

            // ---- settings round-trip
            string f = Path.Combine(r, "settings.ini");
            new Settings { DlDebridTorrents = false, DlHosters = false, DebridMaxGB = 75, DebridGiveUpMin = 30, DebridFallback = "error" }.Save(f);
            var b = Settings.Load(f);
            Check(!b.DlDebridTorrents && !b.DlHosters && b.DebridMaxGB == 75 && b.DebridGiveUpMin == 30 && b.DebridFallback == "error", "debrid 2.2.1: settings read back");
            var d = new Settings();
            Check(d.DlDebridTorrents && d.DlHosters && d.DebridMaxGB == 200 && d.DebridGiveUpMin == 10 && d.DebridFallback == "self" && d.DebridMaxBytes == 200 * GB, "debrid 2.2.1: settings defaults");
            File.WriteAllText(f, "debridmaxgb=0\r\ndebridgiveup=0\r\ndebridfallback=nonsense\r\n");
            b = Settings.Load(f);
            Check(b.DebridMaxGB == 0 && b.DebridMaxBytes == 0 && b.DebridGiveUpMin == 1 && b.DebridFallback == "self", "debrid 2.2.1: odd values clamped");
        }
        finally
        {
            Downloads.Client.SendOverride = null;
            Downloads.EnsureAriaHook = null; Downloads.AriaAddHook = null; Downloads.ClockHook = null; Downloads.SettingsHook = null;
            TorrentGet.GetForTest = oldGet;
            Paths.DataDir = oldData;
        }
    }
}
