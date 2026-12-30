// The web video grabber's thinking, kept as plain functions with no browser calls, so node can test them on saved playlists
// (tests/extension). Used by background.js (importScripts) and by the tests (require).
(function (root) {
  "use strict";

  const FILE_EXT = /\.(mp4|webm|mkv|mov|m4v|m4a|mp3|ogg|oga|opus|flac|wav|aac)$/i;
  const AUDIO_EXT = /\.(m4a|mp3|ogg|oga|opus|flac|wav|aac)$/i;
  // stream pieces and byte ranges: never a video of their own
  const PIECE = /\.(ts|m4s|cmfv|cmfa|aac\.part|part)$|[\/_-](seg|segment|chunk|frag|fragment)[-_\d]|\/range\/|[?&](range|bytes)=\d/i;
  const MIN_FILE = 300 * 1024;   // smaller direct files are ads, previews and sounds

  // may the extension itself read this playlist, and with the site's sign-in? A page can name any address in one, and the
  // extension isn't held back by the browser's cross-site rules: "" = no, "omit" = without cookies, "include" = with them
  function mayRead(url, page) {
    let u, p = null;
    try { u = new URL(url); } catch (e) { return ""; }
    try { p = new URL(page); } catch (e) {}
    if (u.protocol !== "http:" && u.protocol !== "https:") return "";
    if (p && u.hostname === p.hostname) return "include";
    if (isHome(u.hostname)) return "";
    return p && sameSite(u.hostname, p.hostname) ? "include" : "omit";
  }
  // a.shop.co.uk and b.shop.co.uk are one site; x.co.uk and y.co.uk, or two people's github.io, are not
  function sameSite(a, b) {
    if (/^[\d.]+$|:/.test(a)) return a === b;
    const last = (h, n) => h.split(".").slice(-n).join("."), end = last(a, 2);
    if (SHARED_HOSTS.includes(end)) return a === b;
    const n = /^(co|com|ac|gov|edu|org|net|ne|or|go|sch|mil|nic)\.[a-z]{2}$/.test(end) ? 3 : 2;
    return last(a, n) === last(b, n);
  }
  const SHARED_HOSTS = ["github.io", "gitlab.io", "pages.dev", "workers.dev", "netlify.app", "vercel.app", "web.app", "firebaseapp.com", "herokuapp.com", "blogspot.com", "amazonaws.com", "cloudfront.net", "azurewebsites.net", "windows.net", "onrender.com", "fly.dev", "surge.sh", "neocities.org", "glitch.me", "b-cdn.net", "r2.dev"];
  // this PC and the home network
  function isHome(h) {
    h = h.toLowerCase().replace(/^\[|\]$/g, "").replace(/\.$/, "");
    if (h === "localhost" || h.endsWith(".localhost") || h.endsWith(".local") || h.endsWith(".lan") || h.endsWith(".internal") || h.endsWith(".home.arpa")) return true;
    if (h.includes(":")) return h === "::" || h === "::1" || /^f[cd]/.test(h) || /^fe[89a-f]/.test(h) || h.startsWith("::ffff:");
    const m = /^(\d+)\.(\d+)\.(\d+)\.(\d+)$/.exec(h);
    if (!m) return !h.includes(".");
    const a = Number(m[1]), b = Number(m[2]);
    return a === 0 || a === 10 || a === 127 || a >= 224 || (a === 169 && b === 254) || (a === 192 && b === 168) || (a === 172 && b >= 16 && b < 32) || (a === 100 && b >= 64 && b < 128);
  }

  function pathOf(url) {
    try { return new URL(url).pathname; } catch (e) { return String(url || "").split(/[?#]/)[0]; }
  }

  // what a network response is: "hls", "dash", "file", or null (not media, a piece, too small)
  // ct: Content-Type; len: Content-Length (or the whole size from Content-Range), -1 when unknown; rangeStart: first byte of a 206
  function classify(url, ct, len, rangeStart) {
    if (!/^https?:/i.test(url || "")) return null;
    const p = pathOf(url), t = String(ct || "").toLowerCase().split(";")[0].trim();
    if (/\.m3u8$/i.test(p) || t === "application/vnd.apple.mpegurl" || t === "application/x-mpegurl" || t === "audio/mpegurl" || t === "audio/x-mpegurl") return "hls";
    if (/\.mpd$/i.test(p) || t === "application/dash+xml") return "dash";
    if (PIECE.test(p) || PIECE.test(url) || t === "video/mp2t" || t === "video/iso.segment") return null;
    if (rangeStart > 0) return null;                     // the middle of a file someone is already reading
    const mediaType = /^(video|audio)\//.test(t) && t !== "video/mp2t";
    if (!mediaType && !FILE_EXT.test(p)) return null;
    if (len >= 0 && len < MIN_FILE) return null;
    return "file";
  }

  function isAudio(url, ct) {
    const t = String(ct || "").toLowerCase();
    return t.startsWith("audio/") || (!t.startsWith("video/") && AUDIO_EXT.test(pathOf(url)));
  }

  function abs(u, base) { try { return new URL(u, base).href; } catch (e) { return u; } }

  function attrs(line) {
    const out = {}, re = /([A-Z0-9-]+)=("[^"]*"|[^,]*)/g;
    let m;
    while ((m = re.exec(line))) out[m[1]] = m[2].replace(/^"|"$/g, "");
    return out;
  }

  // keys a browser needs a licence for: Widevine, PlayReady, FairPlay. Plain AES-128 has its key served openly and isn't DRM.
  const DRM_FORMAT = /widevine|playready|streamingkeydelivery|fairplay|edef8ba9-79d6-4ace-a3c8-27dcd51d21ed|9a04f079-9840-4286-ab92-e65be0885f95|94ce86fb-07ff-4f43-adb8-93d2fa968ca2/i;

  function hlsKeyIsDrm(a) {
    const method = String(a.METHOD || "").toUpperCase();
    if (method === "NONE" || method === "") return false;
    if (DRM_FORMAT.test(a.KEYFORMAT || "") || DRM_FORMAT.test(a.URI || "")) return true;
    if (/^skd:/i.test(a.URI || "")) return true;
    return method === "SAMPLE-AES" || method === "SAMPLE-AES-CTR" || method === "SAMPLE-AES-CENC";
  }

  // HLS: a master playlist lists qualities; a media playlist lists pieces (its length is the sum of #EXTINF)
  function parseHls(text, base) {
    const out = { master: false, variants: [], audio: [], duration: 0, drm: false, live: true };
    const lines = String(text || "").split(/\r?\n/);
    if (!lines.length || !/^#EXTM3U/.test(lines[0].trim())) return null;
    for (let i = 0; i < lines.length; i++) {
      const l = lines[i].trim();
      if (l.startsWith("#EXT-X-STREAM-INF:")) {
        out.master = true;
        const a = attrs(l.slice(18));
        let next = "";
        for (let k = i + 1; k < lines.length; k++) { const n = lines[k].trim(); if (n && !n.startsWith("#")) { next = n; i = k; break; } }
        const res = /^(\d+)x(\d+)$/.exec(a.RESOLUTION || "");
        out.variants.push({ url: abs(next, base), bw: Number(a["AVERAGE-BANDWIDTH"] || a.BANDWIDTH) || 0,
          w: res ? Number(res[1]) : 0, h: res ? Number(res[2]) : 0, codecs: a.CODECS || "" });
      } else if (l.startsWith("#EXT-X-MEDIA:")) {
        const a = attrs(l.slice(13));
        if (String(a.TYPE).toUpperCase() === "AUDIO" && a.URI) out.audio.push({ url: abs(a.URI, base), name: a.NAME || "", lang: a.LANGUAGE || "" });
      } else if (l.startsWith("#EXTINF:")) {
        out.duration += parseFloat(l.slice(8)) || 0;
      } else if (l.startsWith("#EXT-X-KEY:") || l.startsWith("#EXT-X-SESSION-KEY:")) {
        if (hlsKeyIsDrm(attrs(l.slice(l.indexOf(":") + 1)))) out.drm = true;
      } else if (l.startsWith("#EXT-X-ENDLIST") || /^#EXT-X-PLAYLIST-TYPE:\s*VOD/i.test(l)) {
        out.live = false;
      }
    }
    if (out.master) out.live = false;   // a master doesn't say; its media playlists do
    return out;
  }

  // ISO 8601 durations as DASH writes them: PT1H2M3.5S, P1DT2H
  function isoDuration(s) {
    const m = /^P(?:(\d+(?:\.\d+)?)D)?(?:T(?:(\d+(?:\.\d+)?)H)?(?:(\d+(?:\.\d+)?)M)?(?:(\d+(?:\.\d+)?)S)?)?$/.exec(String(s || "").trim());
    if (!m) return 0;
    return (Number(m[1]) || 0) * 86400 + (Number(m[2]) || 0) * 3600 + (Number(m[3]) || 0) * 60 + (Number(m[4]) || 0);
  }

  // DASH (read with plain matching: a service worker has no DOMParser)
  function parseDash(text) {
    const xml = String(text || "");
    if (!/<MPD[\s>]/.test(xml)) return null;
    const out = { master: true, variants: [], audio: [], duration: 0, drm: false, live: false };
    const mpd = /<MPD\b([^>]*)>/.exec(xml);
    const mattr = mpd ? mpd[1] : "";
    const dur = /mediaPresentationDuration="([^"]+)"/.exec(mattr);
    if (dur) out.duration = isoDuration(dur[1]);
    if (/type="dynamic"/.test(mattr)) out.live = true;
    if (/<(?:\w+:)?ContentProtection\b/.test(xml)) {
      // cenc alone (mp4protection) is a scheme marker; a Widevine/PlayReady/FairPlay system id means a licence is needed
      const systems = xml.match(/<(?:\w+:)?ContentProtection\b[^>]*>/g) || [];
      out.drm = systems.some(s => DRM_FORMAT.test(s) || !/mp4protection/i.test(s));
    }
    const sets = xml.split(/<(?:\w+:)?AdaptationSet\b/).slice(1);
    for (const set of sets) {
      const head = set.slice(0, set.indexOf(">") + 1);
      const setType = (/(?:mimeType|contentType)="([a-z]+)/.exec(head) || [])[1] || "";
      const reps = set.match(/<(?:\w+:)?Representation\b[^>]*>/g) || [];
      for (const r of reps) {
        const type = (/mimeType="([a-z]+)/.exec(r) || [])[1] || setType;
        const bw = Number((/bandwidth="(\d+)"/.exec(r) || [])[1]) || 0;
        const h = Number((/height="(\d+)"/.exec(r) || [])[1]) || 0;
        const w = Number((/width="(\d+)"/.exec(r) || [])[1]) || 0;
        if (type === "audio" || (h === 0 && /audio/.test(r + head))) out.audio.push({ bw });
        else if (type === "video" || h > 0) out.variants.push({ bw, w, h });
      }
    }
    return out;
  }

  // bytes from bits per second and seconds; 0 when either is unknown
  function estimate(bw, seconds) { return bw > 0 && seconds > 0 ? Math.round(bw * seconds / 8) : 0; }

  function size(n) {
    if (!(n > 0)) return "";
    const u = ["B", "KB", "MB", "GB"];
    let i = 0;
    while (n >= 1024 && i < u.length - 1) { n /= 1024; i++; }
    return (n >= 100 || i === 0 ? Math.round(n) : n.toFixed(1)) + " " + u[i];
  }

  function clock(sec) {
    sec = Math.round(sec || 0);
    if (sec <= 0) return "";
    const h = Math.floor(sec / 3600), m = Math.floor(sec % 3600 / 60), s = sec % 60;
    return (h ? h + ":" + String(m).padStart(2, "0") : m) + ":" + String(s).padStart(2, "0");
  }

  function qualityName(h) {
    if (!(h > 0)) return "";
    if (h >= 2000) return "4K";
    if (h >= 1300) return "2K";
    return h + "p";
  }

  // a stream's piece of the tab: the rows the streams panel and popup list, best first
  // item: { id, url, kind: "hls"|"dash"|"file"|"page", audio, size, duration, variants:[{h,bw}], audioTracks, drm, live }
  function rows(item, pageDrm) {
    const drm = !!item.drm || (pageDrm && item.kind !== "file");
    const base = { item: item.id, url: item.url, kind: item.kind, drm, live: !!item.live };
    if (item.kind === "file") {
      return [Object.assign({}, base, { id: item.id, label: item.audio ? "Audio" : "Video", detail: size(item.size), audio: !!item.audio,
        type: item.audio ? "Audio" : "Video", height: 0 })];
    }
    if (item.kind === "page") {
      return [Object.assign({}, base, { id: item.id, label: "Whole page", detail: item.duration ? clock(item.duration) : "", audio: false, type: "Page", height: 0 })];
    }
    const out = [], seen = new Set();
    const variants = (item.variants || []).filter(v => v.h > 0).sort((a, b) => b.h - a.h || b.bw - a.bw);
    for (const v of variants) {
      const q = qualityName(v.h);
      if (seen.has(q)) continue;
      seen.add(q);
      out.push(Object.assign({}, base, { id: item.id + ":" + v.h, label: q, detail: size(estimate(v.bw, item.duration)) || clock(item.duration),
        audio: false, type: "Stream", height: v.h }));
    }
    if (out.length === 0) out.push(Object.assign({}, base, { id: item.id, label: item.audio ? "Audio" : "Stream", detail: clock(item.duration),
      audio: !!item.audio, type: "Stream", height: 0 }));
    return out;
  }

  // who downloads a row. apps: { refill: paired and running, pour: paired and running }; pref: "auto" | "pour" | "refill"
  // Returns { app: "pour" | "refill" | null, note }
  function route(row, apps, pref, as) {
    if (row.drm) return { app: null, note: "Protected (DRM). This one can't be saved." };
    if (row.live) { if (!apps.pour) return { app: null, note: "Live streams need Pour. Get it from Minibar." }; }
    // streams, page videos and MP3: Pour while it runs, as before; Refill (with yt-dlp) when it does not
    if (row.kind !== "file" || as === "mp3") {
      if (apps.pour) return { app: "pour", note: "" };
      if (apps.refill) return { app: "refill", note: "" };
      return { app: null, note: "Open Refill or Pour to save this." };
    }
    if (pref === "pour" && apps.pour) return { app: "pour", note: "" };
    if (apps.refill) return { app: "refill", note: "" };
    if (apps.pour) return { app: "pour", note: "" };
    return { app: null, note: "Open Refill or Pour to save this." };
  }

  // Refill's video qualities (VideoQ in the app): the nearest one that isn't below the row's height
  function refillQuality(h, as) {
    if (as === "mp3") return "mp3";
    return !(h > 0) || h > 1080 ? "best" : h > 720 ? "1080" : h > 480 ? "720" : "480";
  }

  // Pour's quality setting from a row's height (Pour also takes a plain height for grabbed streams)
  function pourQuality(h) { return h > 0 ? String(h) : "best"; }

  // cookies as the browser returns them, for Pour's cookies.txt (Netscape format)
  function cookieList(list) {
    return (list || []).map(c => ({ d: c.domain, p: c.path || "/", s: !!c.secure, n: c.name, v: c.value,
      e: c.expirationDate ? Math.floor(c.expirationDate) : 0, ho: !!c.hostOnly }));
  }

  const api = { mayRead, classify, isAudio, parseHls, parseDash, isoDuration, estimate, size, clock, qualityName, rows, route, refillQuality, pourQuality, cookieList, MIN_FILE };
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  else root.Media = api;
})(typeof self !== "undefined" ? self : this);
