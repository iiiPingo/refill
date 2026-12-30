using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Refill;

// 3.2.2: his own problem report of 2026-12-30. Made-up files only, nothing online.
static partial class Test
{
    sealed class MirrorForTest : HttpMessageHandler
    {
        public byte[] Osz; public bool Down; public readonly List<string> Asked = new List<string>();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            string u = r.RequestUri.ToString(); lock (Asked) Asked.Add(u);
            if (Down) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = u.Contains("/md5/") ? (HttpContent)new StringContent("{\"beatmapset_id\":77}") : new ByteArrayContent(Osz) });
        }
    }

    static string Md5ForTest(string file)
    {
        using (var m = System.Security.Cryptography.MD5.Create()) return BitConverter.ToString(m.ComputeHash(File.ReadAllBytes(file))).Replace("-", "").ToLowerInvariant();
    }

    static void Report322()
    {
        string dir = Path.Combine(root, "report322"), was = Paths.DataDir; Directory.CreateDirectory(dir);
        try
        {
            Paths.DataDir = Path.Combine(dir, "data"); Directory.CreateDirectory(Paths.DataDir);
            Report322Maps(dir); Report322Left();
        }
        finally { Paths.DataDir = was; }
    }

    // "danser-go failed: Beatmap not found" for every map he has in lazer only
    static void Report322Maps(string dir)
    {
        string songs = Path.Combine(dir, "Songs"), cache = Path.Combine(dir, "cache"), danser = Path.Combine(dir, "danser");
        string Map(string folder, string text) { Directory.CreateDirectory(folder); string f = Path.Combine(folder, "a.osu"); File.WriteAllText(f, "osu file format v14\r\n" + text); return f; }
        string mine = Md5ForTest(Map(Path.Combine(songs, "12 Artist - Song (TV Size)"), "mine")), odd = Md5ForTest(Map(Path.Combine(songs, "renamed"), "odd"));
        string src = Map(Path.Combine(dir, "src"), "lazer only"), lazer = Md5ForTest(src);
        Directory.CreateDirectory(cache); Directory.CreateDirectory(danser);
        string osz = Path.Combine(dir, "77.osz");
        using (var z = ZipFile.Open(osz, ZipArchiveMode.Create)) z.CreateEntryFromFile(src, "a.osu");
        var net = new MirrorForTest { Osz = File.ReadAllBytes(osz) };
        List<string> runs = null;
        // stands in for danser: it finds a map only when the folder it was given holds it
        string Go(string md5, string name)
        {
            runs = new List<string>(); lock (net.Asked) net.Asked.Clear();
            var opt = new OsuRenderOptions { SongsDir = songs };
            try
            {
                return OsuEngine.RenderWithBeatmapFallbackAsync(new OsuReplay { BeatmapMd5 = md5, PlayerName = "P", FilePath = @"C:\r\P playing " + name + " (2026-12-30_04-19).osr" }, opt, danser, cache, null, CancellationToken.None,
                    o => { runs.Add(o.SongsDir); if (!OsuEngine.HasMap(o.SongsDir, md5)) throw new Exception("Beatmap not found, closing..."); return Task.FromResult("made.mp4"); }, net).GetAwaiter().GetResult();
            }
            catch (InvalidOperationException ex) { return ex.Message; }
        }
        string Said() => string.Join(" | ", runs.Select(Path.GetFileName)) + " asked " + net.Asked.Count;

        Check(Go(mine, "Artist - Song (TV Size) (M) [Hard]") == "made.mp4" && runs.SequenceEqual(new[] { songs }) && net.Asked.Count == 0, "osu! render: a map in the Songs folder is used from there, nothing online", Said());
        Check(Go(lazer, "Else - Other (M) [Hard]") == "made.mp4" && runs.SequenceEqual(new[] { cache }), "osu! render: a map only lazer has is fetched first, danser isn't started where it can't be", Said());
        Check(Go(lazer, "Else - Other (M) [Hard]") == "made.mp4" && runs.SequenceEqual(new[] { cache }) && net.Asked.Count == 0, "osu! render: the second video of that map needs nothing online", Said());

        // the set is there in another version: that one stays, the right one comes beside it
        string old = Path.Combine(cache, "77", "a.osu"); File.WriteAllText(old, "another version");
        Check(Go(lazer, "Else - Other (M) [Hard]") == "made.mp4" && runs.SequenceEqual(new[] { cache }) && File.ReadAllText(old) == "another version", "osu! render: an older version of the set doesn't stand in for the right one, and is kept", Said());

        net.Down = true;
        Check(Go(odd, "Strange - Name (M) [Hard]") == "made.mp4" && runs.SequenceEqual(new[] { songs }), "osu! render: a map in a renamed song folder is still found when it isn't online", Said());
        Check(Go(new string('a', 32), "No - Where (M) [Hard]") == OsuEngine.MissingBeatmapMessage && runs.Count == 1, "osu! render: a map that is nowhere is said plainly", Said());
    }

    // left.txt held by another program for a moment: the list was read as empty, and then saved like that
    static void Report322Left()
    {
        string a = Path.Combine(Paths.DataDir, "a.txt"), b = Path.Combine(Paths.DataDir, "b.txt"); File.WriteAllText(a, "a"); File.WriteAllText(b, "b");
        LeftStore.Record(a, 1, "in use", DateTime.UtcNow);
        using (var hold = new FileStream(LeftStore.File, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var t = Task.Run(() => LeftStore.Record(b, 1, "in use", DateTime.UtcNow));
            Thread.Sleep(150); hold.Dispose(); t.Wait();
        }
        Check(LeftStore.Load().Count == 2, "left alone list: a moment's lock is waited out", LeftStore.Load().Count + "");
        using (new FileStream(LeftStore.File, FileMode.Open, FileAccess.Read, FileShare.Read)) LeftStore.Forget(a);   // held for good: can be read, can't be replaced
        using (new FileStream(LeftStore.File, FileMode.Open, FileAccess.Read, FileShare.None)) { LeftStore.Forget(a); Check(LeftStore.Load().Count == 0, "left alone list: one that can't be read shows as empty"); }
        Check(LeftStore.Load().Count == 2, "left alone list: one that can't be read is never saved over", LeftStore.Load().Count + "");
        LeftStore.Forget(a);
        Check(LeftStore.Load().Single().Path == b, "left alone list: taking one off works again after");
    }
}
