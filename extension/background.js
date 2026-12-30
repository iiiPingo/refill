// Refill & Pour's browser extension. Downloads the browser starts are handed to Refill on this PC (127.0.0.1 only) with the site's
// cookies, referrer and user agent, so links that need a sign-in still work. If Refill doesn't answer, the browser carries on
// with the download itself, so nothing is lost.

const DEFAULTS = { enabled: true, port: 17345, token: "", minMB: 0, menus: true, badge: true, history: true };
const HISTORY_MAX = 60;

async function settings() {
  const saved = await chrome.storage.local.get(DEFAULTS);
  if (!saved.token) {
    // "Get the extension" in Refill writes config.json with the pairing code
    try {
      const r = await fetch(chrome.runtime.getURL("config.json"));
      if (r.ok) {
        const c = await r.json();
        if (c.token) { saved.token = c.token; saved.port = c.port || saved.port; await chrome.storage.local.set({ token: saved.token, port: saved.port }); }
      }
    } catch (e) { /* no config.json: the code is pasted in the popup */ }
  }
  return saved;
}

// Refill moved to another port (dlport= in its settings.ini): it rewrites this extension's config.json, so read it again
async function portFromConfig(now) {
  try {
    const r = await fetch(chrome.runtime.getURL("config.json"), { cache: "no-store" });
    if (!r.ok) return 0;
    const c = await r.json();
    const p = Number(c.port);
    if (Number.isInteger(p) && p > 1024 && p < 65536 && p !== now) { await chrome.storage.local.set({ port: p }); return p; }
  } catch (e) { /* no config.json: the code was pasted in the popup */ }
  return 0;
}

async function call(path, body, ms) {
  const s = await settings();
  const opts = { method: body ? "POST" : "GET", headers: { "X-Refill-Token": s.token } };
  if (body) { opts.headers["Content-Type"] = "application/json"; opts.body = JSON.stringify(body); }
  const once = async (port) => {
    const ctrl = new AbortController();
    const t = setTimeout(() => ctrl.abort(), ms || 4000);
    try {
      const r = await fetch("http://127.0.0.1:" + port + path, { ...opts, signal: ctrl.signal });
      return await r.json();
    } finally { clearTimeout(t); }
  };
  try { return await once(s.port); }
  catch (e) {
    const moved = await portFromConfig(s.port);
    if (!moved) throw e;
    return await once(moved);
  }
}

async function cookieHeader(url) {
  try {
    const list = await chrome.cookies.getAll({ url });
    return list.map(c => c.name + "=" + c.value).join("; ");
  } catch (e) { return ""; }
}

// which browser this is, for "Chrome · example.com" in Refill's Quick Download window
async function browserName() {
  try { if (navigator.brave && await navigator.brave.isBrave()) return "Brave"; } catch (e) {}
  const brands = ((navigator.userAgentData && navigator.userAgentData.brands) || []).map(b => b.brand);
  const known = { "Microsoft Edge": "Edge", "Opera": "Opera", "Opera GX": "Opera GX", "Vivaldi": "Vivaldi", "Brave": "Brave", "Google Chrome": "Chrome" };
  for (const b of brands) if (known[b]) return known[b];
  return "";
}

function baseName(p) { return (p || "").split(/[\\/]/).pop(); }

async function send(item, ms) {
  const limit = ms || 12000;   // Refill may need a few seconds to start aria2; giving up early would leave the file downloading twice
  return call("/add", {
    url: item.url,
    name: item.name || "",
    referer: item.referer || "",
    cookie: item.apart ? "" : await cookieHeader(item.url),   // apart: from an Incognito tab, whose sign-ins these aren't
    agent: navigator.userAgent,
    browser: await browserName(),
    mode: item.mode || "auto",
    quality: item.quality || "",
    title: item.title || "",
    images: item.images || [],
    size: item.size > 0 ? item.size : 0,
    // the browser is holding its own download: if Refill can't answer in this long, it must not add it either
    wait: item.hold ? limit : 0,
  }, limit);
}

async function flash(text, ok) {
  const s = await chrome.storage.local.get({ badge: true, look: null });
  if (!s.badge) return;
  const accent = (s.look && /^#[0-9a-f]{6}$/i.test(s.look.accent)) ? s.look.accent : "#F2C14E";
  chrome.action.setBadgeBackgroundColor({ color: ok ? accent : "#E5484D" });
  try { chrome.action.setBadgeTextColor({ color: ok ? "#181818" : "#FFFFFF" }); } catch (e) {}
  chrome.action.setBadgeText({ text });
  setTimeout(() => chrome.action.setBadgeText({ text: "" }), 4000);
}

// ------------------------------------------------------------ history: what this browser handed over, kept only in this browser
// st: "sent" (Refill has it), "asking" (waiting in Refill's Quick Download window), "kept" (left to the browser), "failed"
async function remember(entry) {
  const s = await chrome.storage.local.get({ history: true, hist: [] });
  if (!s.history) return;
  const list = Array.isArray(s.hist) ? s.hist : [];
  list.unshift({ n: entry.name || baseName(entry.url) || "Download", site: hostOf(entry.referer || entry.url).replace(/^www\./, ""),
    url: entry.url || "", at: Date.now(), st: entry.st, note: entry.note || "", count: entry.count || 0 });
  await chrome.storage.local.set({ hist: list.slice(0, HISTORY_MAX) });
}

function outcome(res) {
  if (res && res.ok) return res.asking ? "asking" : "sent";
  if (res && res.keep) return "kept";
  return "failed";
}

// ------------------------------------------------------------ browser downloads -> Refill
// The download is held while the browser is still choosing its file name, so its own Save As box (with "Ask where to
// save each file" on) and download bubble never show when Refill takes it. They only show if Refill says no or isn't running.
const handled = new Set();

// what Refill leaves to the browser (Settings > Downloads): some sites, and small files. Asked again every 30 seconds.
let rules = { skip: [], under: 0, at: 0 };
async function refillRules() {
  if (Date.now() - rules.at < 30000) return rules;
  try { const r = await call("/ping", null, 2000); rules = { skip: Array.isArray(r.skip) ? r.skip : [], under: Number(r.under) || 0, at: Date.now() }; }
  catch (e) { rules.at = Date.now(); }
  return rules;
}
function hostOf(u) { try { return new URL(u).hostname.toLowerCase(); } catch (e) { return ""; } }
function onSite(host, site) { return host.length > 0 && (host === site || host.endsWith("." + site)); }

// addresses a form was just posted to (forms.js). Kept in session storage: the service worker may sleep in between
async function posted(url) {
  if (!chrome.storage.session) return false;
  const s = await chrome.storage.session.get({ posted: [] });
  return s.posted.some(p => p.url === url && Date.now() - p.at < 120000);
}
chrome.runtime.onMessage.addListener((msg) => {
  if (!msg || msg.type !== "posted" || !chrome.storage.session) return false;
  chrome.storage.session.get({ posted: [] }).then(s => chrome.storage.session.set({
    posted: s.posted.filter(p => Date.now() - p.at < 120000).slice(-20).concat({ url: msg.url, at: Date.now() }) }));
  return false;
});

async function wanted(d) {
  if (handled.has(d.id)) return null;
  if (d.incognito) return null;   // an Incognito download stays in the browser: nothing about it is written to Refill's lists
  const s = await settings();
  if (!s.enabled || !s.token) return null;
  const url = d.finalUrl || d.url || "";
  if (!/^(https?|ftp):/i.test(url)) return null;          // blob: and data: downloads only exist inside the page
  if (d.byExtensionId === chrome.runtime.id) return null;  // our own fallbacks
  if (d.state && d.state !== "in_progress") return null;
  if (await posted(url)) return null;                     // a sent form's answer: asking again would get an error page
  if (s.minMB > 0 && d.totalBytes > 0 && d.totalBytes < s.minMB * 1048576) return null;
  const r = await refillRules();
  if (r.under > 0 && d.totalBytes > 0 && d.totalBytes < r.under * 1048576) return null;
  const hosts = [hostOf(url), hostOf(d.referrer || "")];
  if (r.skip.some(site => hosts.some(h => onSite(h, site)))) return null;
  return url;
}

// how long a download is held while Refill answers. Refill's answer must come before the browser is let go: a late "yes"
// would cancel a download the browser had already carried on with (its Save As box already open).
const HOLD_MS = 15000;

async function takeOver(d, url, until) {
  handled.add(d.id);
  let res;
  const left = until ? until - Date.now() - 500 : 12000;
  if (left < 1000) return false;   // no time left to ask: the browser keeps it
  const name = baseName(d.filename);
  try { res = await send({ url, name, referer: d.referrer, size: d.totalBytes || d.fileSize || 0, hold: true }, Math.min(12000, left)); }
  catch (e) { res = null; }
  try { await remember({ name: (res && res.name) || name, url, referer: d.referrer, st: outcome(res), note: res ? (res.error || res.note || "") : "Refill didn't answer." }); } catch (e) {}
  if (res && res.ok) {
    try { await chrome.downloads.cancel(d.id); } catch (e) {}
    try { await chrome.downloads.erase({ id: d.id }); } catch (e) {}
    flash("✓", true);
    return true;
  }
  if (res && res.keep) return false;   // a site or size Refill leaves to the browser
  if (res && res.error) flash("!", false);
  return false;   // Refill isn't running or said no: the browser keeps it
}

chrome.downloads.onDeterminingFilename.addListener((d, suggest) => {
  let answered = false;
  const until = Date.now() + HOLD_MS;
  const letGo = () => { if (!answered) { answered = true; try { suggest(); } catch (e) {} } };
  (async () => {
    try {
      const url = await wanted(d);
      if (!url) return letGo();
      const took = await takeOver(d, url, until);
      if (!took) letGo();
      else answered = true;   // cancelled before a name was chosen: no Save As box, no bubble
    } catch (e) { console.warn("Refill:", e); letGo(); }
  })();
  setTimeout(letGo, HOLD_MS);   // never leave a download stuck if Refill is slow to answer
  return true;                // we answer later
});

// a download that skipped the step above (some browsers, or it was already named): paused, then taken as before
chrome.downloads.onCreated.addListener((d) => {
  setTimeout(async () => {
    try {
      if (handled.has(d.id)) return;
      const [now] = await chrome.downloads.search({ id: d.id });
      if (!now || now.state !== "in_progress" || !now.filename) return;   // still being named: the step above has it
      const url = await wanted(now);
      if (!url) return;
      try { await chrome.downloads.pause(now.id); } catch (e) {}
      if (!(await takeOver(now, url))) { try { await chrome.downloads.resume(now.id); } catch (e) {} }
    } catch (e) { console.warn("Refill:", e); }
  }, 1500);
});

// ------------------------------------------------------------ right-click menus
// shown or hidden with the "Right-click menu" switch in the popup
async function menus() {
  const s = await chrome.storage.local.get({ menus: true });
  chrome.contextMenus.removeAll(() => {
    if (!s.menus) return;
    chrome.contextMenus.create({ id: "refill-link", title: "Download with Refill", contexts: ["link", "image", "video", "audio"] });
    chrome.contextMenus.create({ id: "refill-images", title: "Download all pictures on this page with Refill", contexts: ["page"] });
  });
}
chrome.runtime.onInstalled.addListener(menus);
chrome.runtime.onStartup.addListener(menus);
chrome.storage.onChanged.addListener((c, area) => { if (area === "local" && c.menus) menus(); });

// runs inside the page: the pictures worth keeping (full-size links first, then big <img>s)
function collectPictures() {
  const isImg = u => /\.(jpe?g|png|gif|webp|avif|bmp|jfif)(\?|#|$)/i.test(u);
  const linked = [...document.querySelectorAll("a[href]")].map(a => a.href).filter(isImg);
  const shown = [...document.images]
    .filter(i => (i.naturalWidth || i.width) >= 150 && (i.naturalHeight || i.height) >= 150)
    .map(i => i.currentSrc || i.src)
    .filter(u => /^https?:/i.test(u));
  const pick = new Set(linked.length >= 2 ? linked : shown);
  return { title: document.title, images: [...pick].slice(0, 2000) };
}

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
  try {
    if (info.menuItemId === "refill-link") {
      const url = info.linkUrl || info.srcUrl;
      if (!url) return;
      // a video that plays from inside the page (blob:) has no file to fetch: the page link is sent, and saved from there
      if (!info.linkUrl && /^(blob|data|mediasource):/i.test(url) && (info.mediaType === "video" || info.mediaType === "audio")) {
        const page = info.frameUrl || info.pageUrl;
        const res = await grabPage(page, tab && tab.title, !!(tab && tab.incognito));
        await remember({ name: (res && res.name) || (tab && tab.title) || "Video", url: page, referer: page, st: res.ok ? "sent" : "failed", note: res.error || res.note || (res.app === "pour" ? "Sent to Pour." : "Sent to Refill.") });
        flash(res.ok ? "✓" : "!", res.ok);
        return;
      }
      let res = null;
      try { res = await send({ url, referer: info.pageUrl, mode: info.linkUrl ? "auto" : "file", apart: !!(tab && tab.incognito) }); } catch (e) { res = null; }
      await remember({ name: (res && res.name) || baseName(url.split(/[?#]/)[0]), url, referer: info.pageUrl, st: outcome(res), note: res ? (res.error || res.note || "") : "Refill didn't answer." });
      flash(res && res.ok ? "✓" : "!", !!(res && res.ok));
    } else if (info.menuItemId === "refill-images" && tab && tab.id >= 0) {
      const [r] = await chrome.scripting.executeScript({ target: { tabId: tab.id }, func: collectPictures });
      const found = r && r.result;
      if (!found || found.images.length === 0) { flash("0", false); return; }
      let res = null;
      try { res = await send({ url: tab.url, referer: tab.url, mode: "gallery", title: found.title, images: found.images, apart: !!tab.incognito }); } catch (e) { res = null; }
      await remember({ name: found.title || "Pictures", url: tab.url, referer: tab.url, st: outcome(res), count: found.images.length, note: res ? (res.error || res.note || "") : "Refill didn't answer." });
      flash(res && res.ok ? String(found.images.length) : "!", !!(res && res.ok));
    }
  } catch (e) { flash("!", false); console.warn("Refill:", e); }
});

// a script in a web page's tab, not the extension's own popup
function fromPage(sender) { return !!sender.tab && !String(sender.url || "").startsWith(chrome.runtime.getURL("")); }

// the popup asks through here
chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  if (!msg || !["ping", "list", "add"].includes(msg.type) || fromPage(sender)) return false;   // the video grabber's messages: grabber-bg.js
  (async () => {
    try {
      if (msg.type === "ping") {
        const p = await call("/ping");
        if (p && p.paired && p.theme) await chrome.storage.local.set({ look: { theme: p.theme, accent: p.accent || "" } });   // the popup opens in the app's look next time, before Refill answers
        reply(p);
      }
      else if (msg.type === "list") reply(await call("/list"));
      else if (msg.type === "add") reply(await send({ url: msg.url }));
      else reply({ ok: false });
    } catch (e) { reply({ ok: false, error: "Refill isn't running." }); }
  })();
  return true;
});

// the web video grabber (off until it's turned on in the popup)
importScripts("media.js", "grabber-bg.js");
