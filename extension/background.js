// Refill's browser extension. Downloads the browser starts are handed to Refill on this PC (127.0.0.1 only) with the site's
// cookies, referrer and user agent, so links that need a sign-in still work. If Refill doesn't answer, the browser carries on
// with the download itself, so nothing is lost.

const DEFAULTS = { enabled: true, port: 17345, token: "", minMB: 0 };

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

async function call(path, body) {
  const s = await settings();
  const opts = { method: body ? "POST" : "GET", headers: { "X-Refill-Token": s.token } };
  if (body) { opts.headers["Content-Type"] = "application/json"; opts.body = JSON.stringify(body); }
  const ctrl = new AbortController();
  const t = setTimeout(() => ctrl.abort(), 4000);
  try {
    const r = await fetch("http://127.0.0.1:" + s.port + path, { ...opts, signal: ctrl.signal });
    return await r.json();
  } finally { clearTimeout(t); }
}

async function cookieHeader(url) {
  try {
    const list = await chrome.cookies.getAll({ url });
    return list.map(c => c.name + "=" + c.value).join("; ");
  } catch (e) { return ""; }
}

function baseName(p) { return (p || "").split(/[\\/]/).pop(); }

async function send(item) {
  return call("/add", {
    url: item.url,
    name: item.name || "",
    referer: item.referer || "",
    cookie: await cookieHeader(item.url),
    agent: navigator.userAgent,
    mode: item.mode || "auto",
    title: item.title || "",
    images: item.images || [],
    size: item.size > 0 ? item.size : 0,
  });
}

function flash(text, ok) {
  chrome.action.setBadgeBackgroundColor({ color: ok ? "#3DDBB0" : "#F25F5C" });
  chrome.action.setBadgeText({ text });
  setTimeout(() => chrome.action.setBadgeText({ text: "" }), 4000);
}

// ------------------------------------------------------------ browser downloads -> Refill
const handled = new Set();

chrome.downloads.onCreated.addListener(async (d) => {
  try {
    if (handled.has(d.id)) return;
    const s = await settings();
    if (!s.enabled || !s.token) return;
    const url = d.finalUrl || d.url || "";
    if (!/^(https?|ftp):/i.test(url)) return;             // blob: and data: downloads only exist inside the page
    if (d.byExtensionId === chrome.runtime.id) return;     // our own fallbacks
    if (d.state !== "in_progress") return;
    if (s.minMB > 0 && d.totalBytes > 0 && d.totalBytes < s.minMB * 1048576) return;
    handled.add(d.id);
    try { await chrome.downloads.pause(d.id); } catch (e) { /* too quick to pause: still try */ }
    let res;
    try { res = await send({ url, name: baseName(d.filename), referer: d.referrer, size: d.totalBytes || d.fileSize || 0 }); }
    catch (e) { res = null; }
    if (res && res.ok) {
      try { await chrome.downloads.cancel(d.id); } catch (e) {}
      try { await chrome.downloads.erase({ id: d.id }); } catch (e) {}
      flash("✓", true);
    } else {
      // Refill isn't running or said no: the browser keeps it
      try { await chrome.downloads.resume(d.id); } catch (e) {}
      if (res && res.error) flash("!", false);
    }
  } catch (e) { console.warn("Refill:", e); }
});

// ------------------------------------------------------------ right-click menus
chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({ id: "refill-link", title: "Download with Refill", contexts: ["link", "image", "video", "audio"] });
    chrome.contextMenus.create({ id: "refill-images", title: "Download all pictures on this page with Refill", contexts: ["page"] });
  });
});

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
      const res = await send({ url, referer: info.pageUrl, mode: info.linkUrl ? "auto" : "file" });
      flash(res && res.ok ? "✓" : "!", !!(res && res.ok));
    } else if (info.menuItemId === "refill-images" && tab && tab.id >= 0) {
      const [r] = await chrome.scripting.executeScript({ target: { tabId: tab.id }, func: collectPictures });
      const found = r && r.result;
      if (!found || found.images.length === 0) { flash("0", false); return; }
      const res = await send({ url: tab.url, referer: tab.url, mode: "gallery", title: found.title, images: found.images });
      flash(res && res.ok ? String(found.images.length) : "!", !!(res && res.ok));
    }
  } catch (e) { flash("!", false); console.warn("Refill:", e); }
});

// the popup asks through here
chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  (async () => {
    try {
      if (msg.type === "ping") reply(await call("/ping"));
      else if (msg.type === "list") reply(await call("/list"));
      else if (msg.type === "add") reply(await send({ url: msg.url }));
      else reply({ ok: false });
    } catch (e) { reply({ ok: false, error: "Refill isn't running." }); }
  })();
  return true;
});
