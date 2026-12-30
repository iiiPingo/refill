// node --test tests/extension   (the web video grabber's parsing and routing, on saved playlists)
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("fs");
const path = require("path");
const M = require("../../extension/media.js");
const fx = n => fs.readFileSync(path.join(__dirname, "fixtures", n), "utf8");

test("classify: playlists by name and by type", () => {
  assert.equal(M.classify("https://a.com/v/master.m3u8?x=1", "", -1, 0), "hls");
  assert.equal(M.classify("https://a.com/play", "application/vnd.apple.mpegurl", 900, 0), "hls");
  assert.equal(M.classify("https://a.com/x.mpd", "", -1, 0), "dash");
  assert.equal(M.classify("https://a.com/play", "application/dash+xml; charset=utf-8", -1, 0), "dash");
});

test("classify: files, and what is skipped", () => {
  assert.equal(M.classify("https://a.com/movie.mp4", "video/mp4", 50e6, 0), "file");
  assert.equal(M.classify("https://a.com/song", "audio/mpeg", 4e6, 0), "file");
  assert.equal(M.classify("https://a.com/ad.mp4", "video/mp4", 100 * 1024, 0), null, "tiny files are ads");
  assert.equal(M.classify("https://a.com/movie.mp4", "video/mp4", 50e6, 1000), null, "the middle of a file");
  assert.equal(M.classify("https://a.com/seg-12.ts", "video/mp2t", 2e6, 0), null);
  assert.equal(M.classify("https://a.com/chunk_5.m4s", "video/iso.segment", 2e6, 0), null);
  assert.equal(M.classify("https://rr1.googlevideo.com/videoplayback?itag=22&range=0-100000", "video/mp4", 2e6, 0), null);
  assert.equal(M.classify("https://a.com/page.html", "text/html", 2e6, 0), null);
  assert.equal(M.classify("blob:https://a.com/123", "video/mp4", 2e6, 0), null);
  assert.equal(M.classify("https://a.com/movie.mp4", "", -1, 0), "file", "unknown size still counts");
});

// 3.1.0 audit H-01: any page could make the extension read any address with the user's cookies
test("mayRead: never this PC or the home network, cookies only for the page's own site", () => {
  for (const u of ["http://127.0.0.1:8080/x.m3u8", "http://localhost/x", "http://192.168.1.1/a", "http://10.0.0.2/a", "http://172.16.4.4/a", "http://169.254.169.254/a", "http://[::1]/a", "http://[fd00::1]/a", "http://router/a", "http://nas.local/a", "http://2130706433/a", "file:///C:/a.m3u8", "nonsense"])
    assert.equal(M.mayRead(u, "https://example.com/v"), "", u);
  assert.equal(M.mayRead("https://bank.test/pay?to=x", "https://example.com/v"), "omit");
  assert.equal(M.mayRead("https://cdn.example.com/a.m3u8", "https://www.example.com/v"), "include");
  assert.equal(M.mayRead("https://a.shop.co.uk/a", "https://b.shop.co.uk/v"), "include");
  assert.equal(M.mayRead("https://bank.co.uk/a", "https://shop.co.uk/v"), "omit");
  assert.equal(M.mayRead("https://me.github.io/a", "https://you.github.io/v"), "omit");
  assert.equal(M.mayRead("http://192.168.1.5:8096/a.m3u8", "http://192.168.1.5/web"), "include", "the user's own media server");
  assert.equal(M.mayRead("https://cdn.test/a.m3u8", ""), "omit");
});

// the same, through the grabber itself: what is fetched for a playlist a page made up
test("the grabber doesn't fetch an address on this PC that a playlist names", async () => {
  const vm = require("vm"), asked = [], store = {};
  const ev = () => ({ addListener() {} });
  const area = { get: async d => d, set: async () => {}, remove: async () => {}, clear: async () => {} };
  const chrome = { storage: { local: area, session: area, onChanged: ev() }, tabs: { onRemoved: ev(), onUpdated: ev(), get: async () => ({ url: "https://example.com/v", title: "" }) },
    runtime: { onInstalled: ev(), onMessage: ev(), getURL: p => "chrome-extension://x/" + p }, action: { setBadgeText: async () => {}, setBadgeBackgroundColor: async () => {} }, scripting: {}, cookies: {} };
  const bodies = { "https://other.test/m.m3u8": "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\nhttp://127.0.0.1:9/secret\n" };
  const ctx = vm.createContext({ chrome, Media: M, URL, AbortController, setTimeout: () => 0, clearTimeout() {}, console, navigator: {},
    fetch: async (u, o) => { asked.push([u, o.credentials]); return { ok: true, text: async () => bodies[u] || "" }; } });
  vm.runInContext(fs.readFileSync(path.join(__dirname, "../../extension/grabber-bg.js"), "utf8") + ";this.found = found;", ctx);
  await ctx.found(1, "https://other.test/m.m3u8", "hls", { size: -1 });
  assert.deepEqual(asked, [["https://other.test/m.m3u8", "omit"]]);
});

test("isAudio", () => {
  assert.equal(M.isAudio("https://a.com/x.mp3", ""), true);
  assert.equal(M.isAudio("https://a.com/x", "audio/ogg"), true);
  assert.equal(M.isAudio("https://a.com/x.m4a", "video/mp4"), false);
});

test("HLS master: qualities, audio track, absolute links", () => {
  const h = M.parseHls(fx("master.m3u8"), "https://cdn.example.com/show/master.m3u8");
  assert.equal(h.master, true);
  assert.equal(h.variants.length, 4);
  assert.deepEqual(h.variants[0], { url: "https://cdn.example.com/show/1080/index.m3u8", bw: 5000000, w: 1920, h: 1080, codecs: "avc1.640028,mp4a.40.2" });
  assert.equal(h.variants[3].url, "https://cdn.example.com/360/index.m3u8");
  assert.equal(h.audio[0].url, "https://cdn.example.com/show/audio/en.m3u8");
  assert.equal(h.drm, false);
});

test("HLS media playlist: length, AES-128 is not DRM, VOD", () => {
  const h = M.parseHls(fx("media.m3u8"), "https://a.com/v/index.m3u8");
  assert.equal(h.master, false);
  assert.equal(h.duration, 16.5);
  assert.equal(h.drm, false);
  assert.equal(h.live, false);
});

test("HLS DRM: FairPlay key, Widevine session key", () => {
  assert.equal(M.parseHls(fx("fairplay.m3u8"), "https://a.com/").drm, true);
  assert.equal(M.parseHls(fx("widevine-session.m3u8"), "https://a.com/").drm, true);
});

test("HLS live has no end", () => {
  assert.equal(M.parseHls(fx("live.m3u8"), "https://a.com/").live, true);
});

test("not a playlist", () => {
  assert.equal(M.parseHls("<html></html>", "https://a.com/"), null);
  assert.equal(M.parseDash("#EXTM3U"), null);
});

test("DASH: qualities, length, audio, no DRM", () => {
  const d = M.parseDash(fx("plain.mpd"));
  assert.equal(d.duration, 630.5);
  assert.deepEqual(d.variants.map(v => v.h), [1080, 720]);
  assert.equal(d.audio.length, 1);
  assert.equal(d.drm, false);
});

test("DASH: Widevine is DRM", () => {
  const d = M.parseDash(fx("drm.mpd"));
  assert.equal(d.drm, true);
  assert.equal(d.duration, 3720);
});

test("isoDuration", () => {
  assert.equal(M.isoDuration("PT1H2M3.5S"), 3723.5);
  assert.equal(M.isoDuration("P1DT1S"), 86401);
  assert.equal(M.isoDuration("nonsense"), 0);
});

test("size and estimate", () => {
  assert.equal(M.estimate(8000000, 10), 10000000);
  assert.equal(M.estimate(0, 10), 0);
  assert.equal(M.size(10000000), "9.5 MB");
  assert.equal(M.size(0), "");
  assert.equal(M.clock(3723), "1:02:03");
  assert.equal(M.clock(75), "1:15");
});

test("rows: one per quality, best first, duplicates merged, sizes estimated", () => {
  const h = M.parseHls(fx("master.m3u8"), "https://cdn.example.com/m.m3u8");
  const rows = M.rows({ id: "i1", url: "https://cdn.example.com/m.m3u8", kind: "hls", variants: h.variants, duration: 600 }, false);
  assert.deepEqual(rows.map(r => r.label), ["1080p", "720p", "360p"]);
  assert.equal(rows[0].height, 1080);
  assert.equal(rows[0].detail, "358 MB");
  assert.equal(rows[0].id, "i1:1080");
  assert.ok(rows.every(r => r.type === "Stream" && !r.drm));
});

test("rows: page DRM greys streams but not plain files", () => {
  const s = M.rows({ id: "i1", url: "u", kind: "dash", variants: [{ h: 720, bw: 1 }] }, true);
  const f = M.rows({ id: "i2", url: "u.mp4", kind: "file", size: 5e6 }, true);
  assert.equal(s[0].drm, true);
  assert.equal(f[0].drm, false);
});

test("route: plain files to Refill, streams and MP3 to Pour when it runs, else Refill, DRM to nobody", () => {
  const both = { refill: true, pour: true }, refillOnly = { refill: true, pour: false }, pourOnly = { refill: false, pour: true }, none = { refill: false, pour: false };
  const stream = { kind: "hls" }, dash = { kind: "dash" }, file = { kind: "file" }, page = { kind: "page" };
  for (const pref of ["auto", "pour", "refill"]) {
    for (const [row, as] of [[stream, "mp4"], [dash, "mp4"], [page, "mp4"], [file, "mp3"], [stream, "mp3"]]) {
      assert.equal(M.route(row, both, pref, as).app, "pour", "unchanged with Pour");
      assert.equal(M.route(row, pourOnly, pref, as).app, "pour");
      assert.equal(M.route(row, refillOnly, pref, as).app, "refill");
      assert.equal(M.route(row, none, pref, as).app, null);
    }
  }
  assert.equal(M.route(file, both, "auto", "mp4").app, "refill");
  assert.equal(M.route(file, both, "pour", "mp4").app, "pour");
  assert.equal(M.route(file, pourOnly, "auto", "mp4").app, "pour");
  assert.equal(M.route(file, none, "auto", "mp4").app, null);
  const live = { kind: "hls", live: true };
  assert.equal(M.route(live, refillOnly, "auto", "mp4").app, null);
  assert.equal(M.route(live, refillOnly, "auto", "mp4").note, "Live streams need Pour. Get it from Minibar.");
  assert.equal(M.route(live, both, "auto", "mp4").app, "pour");
  for (const apps of [both, refillOnly, pourOnly]) {
    const d = M.route({ kind: "hls", drm: true }, apps, "auto", "mp4");
    assert.equal(d.app, null);
    assert.equal(d.note, "Protected (DRM). This one can't be saved.");
  }
});

test("refillQuality: the app's own qualities, never below the row", () => {
  assert.deepEqual([0, 360, 480, 576, 720, 900, 1080, 1440, 2160].map(h => M.refillQuality(h, "mp4")), ["best", "480", "480", "720", "720", "1080", "1080", "best", "best"]);
  assert.equal(M.refillQuality(720, "mp3"), "mp3");
});

test("no em dashes in what the extension shows", () => {
  const dir = path.join(__dirname, "../../extension");
  for (const f of fs.readdirSync(dir).filter(f => /\.(js|html)$/.test(f)))
    assert.ok(!fs.readFileSync(path.join(dir, f), "utf8").includes("\u2014"), f + " has an em dash");
});

test("no BOM in the extension's files", () => {
  const dir = path.join(__dirname, "../../extension");
  for (const f of fs.readdirSync(dir).filter(f => /\.(js|html|css|json)$/.test(f)))
    assert.notEqual(fs.readFileSync(path.join(dir, f))[0], 0xEF, f + " starts with a BOM");
});

test("pourQuality and cookieList", () => {
  assert.equal(M.pourQuality(720), "720");
  assert.equal(M.pourQuality(0), "best");
  const c = M.cookieList([{ domain: ".a.com", path: "/", secure: true, name: "s", value: "v", expirationDate: 1900000000.5, hostOnly: false }]);
  assert.deepEqual(c, [{ d: ".a.com", p: "/", s: true, n: "s", v: "v", e: 1900000000, ho: false }]);
});
