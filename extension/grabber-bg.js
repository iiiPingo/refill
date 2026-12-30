// The web video grabber, extension side (loaded by background.js). Off until "Find videos on pages" is turned on in the popup:
// only then does the extension get to watch network responses (the optional webRequest permission) and put grabber.js in
// pages. It finds videos a tab plays (stream playlists, plain files, players that hide their source), works out the
// qualities, and hands each one to the app that can save it: plain files to Refill; streams, page videos and MP3 to Pour when it runs, else Refill.
// Pour's door is 127.0.0.1:17346 with its own pairing code (Pour > Settings > Browser extension).

const GRAB_DEFAULTS = { grab: false, pill: true, sendTo: "auto", pourPort: 17346, pourToken: "" };
const TAB_ITEMS_MAX = 40;

// ------------------------------------------------------------ talking to Pour
async function pourSettings() {
  const s = await chrome.storage.local.get(GRAB_DEFAULTS);
  if (!s.pourToken) {
    // "Get the extension" in Pour or Refill writes both pairings into config.json
    try {
      const r = await fetch(chrome.runtime.getURL("config.json"), { cache: "no-store" });
      if (r.ok) {
        const c = await r.json();
        if (c.pourToken) { s.pourToken = c.pourToken; s.pourPort = Number(c.pourPort) || s.pourPort; await chrome.storage.local.set({ pourToken: s.pourToken, pourPort: s.pourPort }); }
      }
    } catch (e) { /* no config.json: the code is pasted in the popup */ }
  }
  return s;
}

async function pourCall(path, body, ms) {
  const s = await pourSettings();
  const opts = { method: body ? "POST" : "GET", headers: { "X-Pour-Token": s.pourToken } };
  if (body) { opts.headers["Content-Type"] = "application/json"; opts.body = JSON.stringify(body); }
  const once = async (port) => {
    const ctrl = new AbortController();
    const t = setTimeout(() => ctrl.abort(), ms || 4000);
    try { return await (await fetch("http://127.0.0.1:" + port + path, { ...opts, signal: ctrl.signal })).json(); }
    finally { clearTimeout(t); }
  };
  try { return await once(s.pourPort); }
  catch (e) {
    // Pour moved to another port (webport= in its settings.ini) and rewrote config.json
    try {
      const r = await fetch(chrome.runtime.getURL("config.json"), { cache: "no-store" });
      const c = r.ok ? await r.json() : {};
      const p = Number(c.pourPort);
      if (Number.isInteger(p) && p > 1024 && p < 65536 && p !== s.pourPort) { await chrome.storage.local.set({ pourPort: p }); return await once(p); }
    } catch (e2) { /* no config.json */ }
    throw e;
  }
}

// which apps can take a video right now (asked at most every 20 seconds)
let appsSeen = { at: 0, v: { refill: false, pour: false }, look: null };
async function appsNow(fresh) {
  if (!fresh && Date.now() - appsSeen.at < 20000) return appsSeen;
  const [r, p] = await Promise.all([call("/ping", null, 1500).catch(() => null), pourCall("/ping", null, 1500).catch(() => null)]);
  const refill = !!(r && r.ok && r.paired), pour = !!(p && p.ok && p.paired);
  const from = pour ? p : refill ? r : null;
  appsSeen = { at: Date.now(), v: { refill, pour }, look: from && from.theme ? { theme: from.theme, accent: from.accent || "" } : null };
  return appsSeen;
}

// ------------------------------------------------------------ what each tab plays (kept in session storage: the worker sleeps)
const tabs = new Map();
const loading = new Map();
let nextItem = 1;

function emptyTab(page) { return { page: page || "", title: "", items: [], drm: false, blob: false, els: {}, dur: 0 }; }

async function tabState(id) {
  if (tabs.has(id)) return tabs.get(id);
  if (loading.has(id)) return loading.get(id);
  const p = (async () => {
    const k = "tab" + id;
    let t = null;
    try { t = (await chrome.storage.session.get(k))[k]; } catch (e) {}
    if (!t) {
      t = emptyTab("");
      try { const tab = await chrome.tabs.get(id); t.page = tab.url || ""; t.title = tab.title || ""; } catch (e) {}
    }
    for (const it of t.items) { const n = Number(String(it.id).slice(1)); if (n >= nextItem) nextItem = n + 1; }
    tabs.set(id, t);
    loading.delete(id);
    return t;
  })();
  loading.set(id, p);
  return p;
}

const saveTimers = new Map();
function saveTab(id) {
  clearTimeout(saveTimers.get(id));
  saveTimers.set(id, setTimeout(() => {
    saveTimers.delete(id);
    const t = tabs.get(id);
    if (t) chrome.storage.session.set({ ["tab" + id]: t }).catch(() => {});
    badgeFor(id);
  }, 300));
}

function forgetTab(id) {
  tabs.delete(id);
  chrome.storage.session.remove("tab" + id).catch(() => {});
}

chrome.tabs.onRemoved.addListener(forgetTab);
chrome.tabs.onUpdated.addListener((id, change, tab) => {
  if (!change.url) return;
  // a new page (or a single-page site moving on): start over, the new page loads its own streams
  const old = tabs.get(id);
  if (old && sameDoc(old.page, change.url)) return;
  tabs.set(id, emptyTab(change.url));
  saveTab(id);
});
function sameDoc(a, b) { try { const x = new URL(a), y = new URL(b); return x.origin + x.pathname + x.search === y.origin + y.pathname + y.search; } catch (e) { return a === b; } }

function keyOf(url, kind) {
  if (kind !== "file") return url;
  try { const u = new URL(url); return u.origin + u.pathname; } catch (e) { return url; }
}

async function getText(url, page) {
  const cookies = Media.mayRead(url, page);
  if (!cookies) return "";
  const ctrl = new AbortController();
  const t = setTimeout(() => ctrl.abort(), 8000);
  try {
    const r = await fetch(url, { credentials: cookies, signal: ctrl.signal, cache: "no-store" });
    if (!r.ok) return "";
    const text = await r.text();
    return text.length > 2 * 1024 * 1024 ? "" : text;
  } catch (e) { return ""; } finally { clearTimeout(t); }
}

async function found(tabId, url, kind, info) {
  const t = await tabState(tabId);
  const key = keyOf(url, kind);
  if (t.items.some(it => keyOf(it.url, it.kind) === key)) return;
  // a quality of a playlist already listed, or its audio track
  if (kind === "hls" && t.items.some(it => it.kind === "hls" && it.parts && it.parts.includes(url))) return;
  const item = { id: "i" + (nextItem++), url, kind, audio: !!info.audio, size: info.size > 0 ? info.size : 0, duration: 0, variants: [], drm: false, live: false, at: Date.now() };
  if (kind === "hls" || kind === "dash") {
    t.items.push(item);   // listed now, filled in below, so a second response for the same playlist doesn't fetch it twice
    const text = await getText(url, t.page);
    const parsed = kind === "hls" ? Media.parseHls(text, url) : Media.parseDash(text);
    if (!parsed) { t.items = t.items.filter(x => x !== item); return; }
    if (kind === "hls" && !parsed.master && t.items.some(it => it !== item && it.kind === "hls" && it.master)) { t.items = t.items.filter(x => x !== item); return; }
    item.master = parsed.master; item.variants = parsed.variants.map(v => ({ h: v.h, w: v.w, bw: v.bw }));
    item.drm = parsed.drm; item.live = parsed.live; item.duration = parsed.duration;
    if (kind === "hls" && parsed.master) {
      item.parts = parsed.variants.map(v => v.url).concat(parsed.audio.map(a => a.url));
      // drop the quality playlists that loaded before their master
      t.items = t.items.filter(it => !(it.kind === "hls" && !it.master && item.parts.includes(it.url)));
      // a master doesn't give the length or the keys: its first quality does
      const first = parsed.variants[0];
      if (first && first.url) {
        const sub = Media.parseHls(await getText(first.url, t.page), first.url);
        if (sub) { item.duration = sub.duration; item.live = sub.live; item.drm = item.drm || sub.drm; }
      }
      if (parsed.variants.length && parsed.variants.every(v => /^mp4a|^ac-3|^ec-3/i.test(v.codecs))) item.audio = true;
    }
  } else {
    t.items.push(item);
  }
  if (t.items.length > TAB_ITEMS_MAX) t.items = t.items.slice(-TAB_ITEMS_MAX);
  saveTab(tabId);
}

// ------------------------------------------------------------ the network watcher (only with the optional permission)
function header(list, name) { const h = (list || []).find(x => x.name.toLowerCase() === name); return h ? h.value : ""; }

function onHeaders(d) {
  try {
    if (d.tabId < 0 || d.statusCode >= 400) return;
    if (d.initiator && d.initiator.startsWith("chrome-extension://")) return;
    const ct = header(d.responseHeaders, "content-type");
    let len = Number(header(d.responseHeaders, "content-length"));
    if (!(len >= 0) || header(d.responseHeaders, "content-length") === "") len = -1;
    let rangeStart = 0;
    const cr = /bytes\s+(\d+)-\d+\/(\d+|\*)/i.exec(header(d.responseHeaders, "content-range"));
    if (cr) { rangeStart = Number(cr[1]); len = cr[2] === "*" ? -1 : Number(cr[2]); }
    const kind = Media.classify(d.url, ct, len, rangeStart);
    if (!kind) return;
    found(d.tabId, d.url, kind, { size: len, audio: Media.isAudio(d.url, ct) }).catch(() => {});
  } catch (e) { /* never break a page's loading */ }
}

let hooked = false;
function hookNetwork() {
  if (hooked || !chrome.webRequest) return;
  hooked = true;
  chrome.webRequest.onHeadersReceived.addListener(onHeaders, { urls: ["<all_urls>"], types: ["media", "xmlhttprequest", "other"] }, ["responseHeaders"]);
}
hookNetwork();
if (chrome.permissions && chrome.permissions.onAdded) chrome.permissions.onAdded.addListener(hookNetwork);
if (chrome.permissions && chrome.permissions.onRemoved) chrome.permissions.onRemoved.addListener(() => { hooked = false; });

// ------------------------------------------------------------ grabber.js in pages, only while the grabber is on
const SCRIPTS = [
  { id: "rp-drm", js: ["drm-watch.js"], matches: ["<all_urls>"], runAt: "document_start", allFrames: true, world: "MAIN", persistAcrossSessions: true },
  { id: "rp-grab", js: ["grabber.js"], matches: ["<all_urls>"], runAt: "document_idle", allFrames: true, persistAcrossSessions: true },
];
async function syncScripts() {
  try {
    const { grab } = await chrome.storage.local.get({ grab: false });
    const have = await chrome.scripting.getRegisteredContentScripts({ ids: SCRIPTS.map(s => s.id) }).catch(() => []);
    if (have.length) await chrome.scripting.unregisterContentScripts({ ids: have.map(s => s.id) }).catch(() => {});
    if (grab) await chrome.scripting.registerContentScripts(SCRIPTS);
    if (!grab) {
      for (const id of tabs.keys()) chrome.action.setBadgeText({ tabId: id, text: "" }).catch(() => {});
      tabs.clear();
      chrome.storage.session.clear().catch(() => {});
    }
  } catch (e) { console.warn("Refill & Pour:", e); }
}
chrome.runtime.onInstalled.addListener(syncScripts);
chrome.storage.onChanged.addListener((c, area) => { if (area === "local" && c.grab) syncScripts(); });

// the tab that was open when it was turned on gets the button without a reload
async function grabInto(tabId) {
  try { await chrome.scripting.executeScript({ target: { tabId, allFrames: true }, files: ["grabber.js"] }); } catch (e) { /* a browser page: nothing to do */ }
}

// ------------------------------------------------------------ rows and the badge
function rowsOf(t, apps, pref) {
  const order = it => it.kind === "file" ? (it.audio ? 3 : 1) : it.audio ? 3 : 0;
  const items = t.items.slice().sort((a, b) => order(a) - order(b) || b.at - a.at);
  const out = [];
  for (const it of items) out.push(...Media.rows(Object.assign({}, it, { duration: it.duration || t.dur }), t.drm));
  const videos = items.some(it => !it.audio);
  const pageVideo = Object.values(t.els).some(list => list.some(e => !e.audio));
  if (/^https?:/i.test(t.page) && (t.blob || (pageVideo && !videos))) out.push(...Media.rows({ id: "page", url: t.page, kind: "page", duration: t.dur }, t.drm));
  return out.map(r => Object.assign(r, { mp4: Media.route(r, apps, pref, "mp4"), mp3: Media.route(r, apps, pref, "mp3") }));
}

async function badgeFor(tabId) {
  try {
    const s = await chrome.storage.local.get({ grab: false, badge: true, look: null });
    const t = tabs.get(tabId);
    const n = !s.grab || !s.badge || !t ? 0 : t.items.filter(it => !it.audio).length || (t.blob ? 1 : 0);
    const accent = s.look && /^#[0-9a-f]{6}$/i.test(s.look.accent || "") ? s.look.accent : "#F2C14E";
    if (n > 0) await chrome.action.setBadgeBackgroundColor({ tabId, color: accent });
    await chrome.action.setBadgeText({ tabId, text: n > 0 ? String(Math.min(n, 99)) : "" });
  } catch (e) { /* the tab is gone */ }
}

// ------------------------------------------------------------ handing a row over
async function cookiesFor(urls) {
  const seen = new Set(), out = [];
  for (const u of urls) {
    if (!/^https?:/i.test(u || "")) continue;
    try {
      for (const c of await chrome.cookies.getAll({ url: u })) {
        const k = c.domain + "|" + c.path + "|" + c.name;
        if (!seen.has(k)) { seen.add(k); out.push(c); }
      }
    } catch (e) {}
  }
  return Media.cookieList(out);
}

// an Incognito tab: the cookies the extension sees are the normal window's, so none go along
async function isPrivate(tabId) { try { return !!(await chrome.tabs.get(tabId)).incognito; } catch (e) { return false; } }

async function grabRow(tabId, rowId, as) {
  const s = await chrome.storage.local.get(GRAB_DEFAULTS);
  const t = await tabState(tabId);
  const apps = await appsNow(true);
  const row = rowsOf(t, apps.v, s.sendTo).find(r => r.id === rowId);
  if (!row) return { ok: false, error: "That video is gone. Play it again." };
  const r = Media.route(row, apps.v, s.sendTo, as);
  if (!r.app) return { ok: false, error: r.note };
  const apart = await isPrivate(tabId);
  const name = t.title || baseName(row.url.split(/[?#]/)[0]) || "Video";
  let res = null;
  try {
    if (r.app === "pour") {
      res = await pourCall("/grab", {
        url: row.url, page: t.page, referer: t.page, title: t.title || "", as: as === "mp3" ? "mp3" : "mp4",
        quality: Media.pourQuality(row.height), kind: row.kind,
        cookie: apart ? "" : await cookieHeader(row.url), cookies: apart ? Media.cookieList([]) : await cookiesFor([row.url, t.page]), agent: navigator.userAgent,
        then: "",   // kept for the converter: what Pour does with the file once it lands
      }, 8000);
    } else if (row.kind === "file" && as !== "mp3") {
      res = await send({ url: row.url, referer: t.page, mode: "file", title: t.title || "", apart });
    } else {
      res = await send({ url: row.url, referer: t.page, mode: "video", quality: Media.refillQuality(row.height, as), title: t.title || "", apart });
    }
  } catch (e) { res = null; }
  const who = r.app === "pour" ? "Pour" : "Refill";
  const why = !res ? who + " didn't answer." : res.keep ? KEPT : res.error || "";
  await remember({ name: (res && res.name) || name, url: row.url, referer: t.page, st: outcome(res), note: why || (res && res.note) || "" }).catch(() => {});
  flash(res && res.ok ? "✓" : "!", !!(res && res.ok));
  // needs: Refill has it, and waits for him to get its video engine
  return res && res.ok ? { ok: true, app: r.app, needs: res.needs ? res.note || "" : "" } : { ok: false, app: r.app, error: why || who + " didn't answer." };
}

const KEPT = "Refill's settings leave this site to the browser.";

// right-click on a video that plays from inside the page (blob:): the page link goes to Pour, or to Refill without it
async function grabPage(pageUrl, title, apart) {
  const apps = await appsNow(true);
  if (apps.v.pour) {
    try {
      const res = await pourCall("/grab", { url: pageUrl, page: pageUrl, referer: pageUrl, title: title || "", as: "mp4", quality: "best", kind: "page",
        cookie: apart ? "" : await cookieHeader(pageUrl), cookies: apart ? Media.cookieList([]) : await cookiesFor([pageUrl]), agent: navigator.userAgent, then: "" }, 8000);
      return res && res.ok ? { ok: true, app: "pour", name: res.name } : { ok: false, error: (res && res.error) || "Pour didn't answer." };
    } catch (e) { return { ok: false, error: "Pour isn't running." }; }
  }
  if (!apps.v.refill) return { ok: false, error: "Open Refill or Pour to save this." };
  try {
    const res = await send({ url: pageUrl, referer: pageUrl, mode: "video", quality: "best", title: title || "", apart });
    return res && res.ok ? { ok: true, app: "refill", name: res.name, note: res.note } : { ok: false, error: res && res.keep ? KEPT : (res && res.error) || "Refill didn't answer." };
  } catch (e) { return { ok: false, error: "Refill isn't running." }; }
}

// ------------------------------------------------------------ messages from pages and the popup
chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  const type = msg && msg.type;
  if (!/^(rp-|grab-|pour-)/.test(type || "")) return false;
  (async () => {
    try {
      if (fromPage(sender) && /^(grab-|pour-)/.test(type)) return reply({ ok: false });   // the popup's own, never a page's
      const tabId = sender.tab ? sender.tab.id : msg.tabId;
      if (type === "rp-media" && tabId >= 0) {
        const t = await tabState(tabId);
        t.els[sender.frameId || 0] = (msg.items || []).slice(0, 20);
        if (sender.frameId === 0 && msg.title) t.title = String(msg.title).slice(0, 200);
        if (sender.frameId === 0 && sender.tab.url) t.page = sender.tab.url;
        t.blob = Object.values(t.els).some(list => list.some(e => e.blob && !e.audio));
        t.dur = Math.max(0, ...Object.values(t.els).flat().map(e => e.dur || 0));
        for (const e of msg.items || []) if (e.src) { const k = Media.classify(e.src, e.audio ? "audio/x" : "video/x", -1, 0); if (k) await found(tabId, e.src, k, { size: -1, audio: e.audio }); }
        saveTab(tabId);
        reply({ ok: true });
      } else if (type === "rp-drm" && tabId >= 0) {
        const t = await tabState(tabId); t.drm = true; saveTab(tabId); reply({ ok: true });
      } else if (type === "rp-streams" || type === "grab-tab") {
        const s = await chrome.storage.local.get(GRAB_DEFAULTS);
        if (!s.grab) return reply({ ok: true, on: false, rows: [] });
        const apps = await appsNow(false);
        if (tabId == null || tabId < 0) return reply({ ok: true, on: true, rows: [] });
        const t = await tabState(tabId);
        const note = !apps.v.pour && !apps.v.refill ? "Open Refill or Pour to save videos." : "";
        reply({ ok: true, on: true, rows: rowsOf(t, apps.v, s.sendTo), look: apps.look || s.look, apps: apps.v, note, title: t.title });
      } else if (type === "rp-grab" || type === "grab-row") {
        reply(await grabRow(tabId, msg.row, msg.as));
      } else if (type === "grab-on") {
        if (msg.tabId >= 0) await grabInto(msg.tabId);
        reply({ ok: true });
      } else if (type === "pour-ping") {
        reply(await pourCall("/ping", null, 2000));
      } else reply({ ok: false });
    } catch (e) { reply({ ok: false, error: type === "pour-ping" ? "Pour isn't running." : String(e && e.message || e) }); }
  })();
  return true;
});
