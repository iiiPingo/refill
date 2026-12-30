// The web video grabber's part inside each page (registered only while "Find videos on pages" is on in the popup).
// It tells the extension which videos the page plays, and shows a small "Download" pill on big videos when the pointer is
// over them. Clicking it lists the streams the extension found for this tab. Nothing runs while the page is idle: it only
// wakes on the page's own media events and on pointer moves over the page.
(() => {
  if (window.__refillPourGrabber) return;
  window.__refillPourGrabber = true;

  const MIN_W = 200, MIN_H = 120, HIDE_MS = 1200;
  const send = (msg) => new Promise(res => { try { chrome.runtime.sendMessage(msg, r => { void chrome.runtime.lastError; res(r || null); }); } catch (e) { res(null); } });

  // ------------------------------------------------------------ what the page plays
  function scan() {
    const out = [];
    for (const el of document.querySelectorAll("video, audio")) {
      const src = el.currentSrc || el.src || "";
      const r = el.getBoundingClientRect();
      out.push({ src: /^https?:/i.test(src) ? src : "", blob: /^(blob|mediasource):/i.test(src), audio: el.tagName === "AUDIO",
        w: Math.round(el.videoWidth || r.width || 0), h: Math.round(el.videoHeight || r.height || 0),
        dur: isFinite(el.duration) ? Math.round(el.duration) : 0 });
    }
    return out;
  }

  let reportTimer = 0;
  function report() {
    clearTimeout(reportTimer);
    reportTimer = setTimeout(() => {
      const items = scan();
      if (items.length) send({ type: "rp-media", items, title: document.title || "" });
      watchPointer();
    }, 400);
  }
  for (const ev of ["loadedmetadata", "play"]) document.addEventListener(ev, report, true);
  report();

  // the page's own player attaching licence keys (seen by drm-watch.js in the page): its streams can't be saved
  window.addEventListener("message", (e) => {
    if (e.source === window && e.data && e.data.__refillPourDrm === true) send({ type: "rp-drm" });
  });

  // ------------------------------------------------------------ the pill and the streams panel
  let host = null, root = null, pill = null, panel = null, target = null, hideTimer = 0, panelOpen = false, pointerOn = false;

  function bigVideos() {
    return [...document.querySelectorAll("video")].filter(v => {
      const r = v.getBoundingClientRect();
      return r.width >= MIN_W && r.height >= MIN_H;
    });
  }

  function watchPointer() {
    if (pointerOn || bigVideos().length === 0) return;
    pointerOn = true;
    let queued = false, x = 0, y = 0;
    document.addEventListener("pointermove", (e) => {
      x = e.clientX; y = e.clientY;
      if (queued) return;
      queued = true;
      requestAnimationFrame(() => { queued = false; hover(x, y); });
    }, { passive: true, capture: true });
  }

  function inside(r, x, y) { return x >= r.left && x <= r.right && y >= r.top && y <= r.bottom; }

  // the popup's switches and the app's look, read once and kept current (not on every pointer move)
  let opts = { grab: false, pill: true, look: null };
  chrome.storage.local.get(opts, s => { opts = s; });
  chrome.storage.onChanged.addListener((c, area) => {
    if (area !== "local") return;
    for (const k of ["grab", "pill", "look"]) if (c[k]) opts[k] = c[k].newValue;
    if (c.look) theme(opts.look);
    if (!opts.grab || !opts.pill) hidePill(true);
  });

  function hover(x, y) {
    if (panelOpen) return;
    const s = opts;
    if (!s.grab || !s.pill) { hidePill(true); return; }
    const v = bigVideos().find(el => inside(el.getBoundingClientRect(), x, y));
    if (v) { clearTimeout(hideTimer); hideTimer = 0; showPill(v, s.look); }
    else if (pill && !pill.matches(":hover") && !hideTimer) hideTimer = setTimeout(() => hidePill(false), HIDE_MS);
  }

  function ensureHost(look) {
    if (host && host.isConnected) { theme(look); return; }
    host = document.createElement("refill-pour-grabber");
    host.style.cssText = "all: initial; position: fixed; inset: 0 auto auto 0; z-index: 2147483647; width: 0; height: 0;";
    root = host.attachShadow({ mode: "closed" });
    const style = document.createElement("style");
    style.textContent = `
      /* named tokens only, so DrinkUIKit's values can replace them later */
      :host { --bg: #1b1b1f; --card: #232329; --line: rgba(255,255,255,.08); --text: #f2f2f4; --sub: #a0a0a8; --accent: #F2C14E; --on-accent: #181818; --radius: 12px; }
      :host(.light) { --bg: #fbfbfc; --card: #ffffff; --line: rgba(0,0,0,.08); --text: #18181b; --sub: #62626b; }
      :host(.oled) { --bg: #000; --card: #0c0c0e; }
      * { box-sizing: border-box; font-family: "Segoe UI Variable Text", "Segoe UI Variable", "Segoe UI", system-ui, sans-serif; }
      .pill { position: fixed; display: flex; align-items: center; justify-content: center; gap: 6px; height: 30px; padding: 0 12px 0 10px;
        border: 0; border-radius: 999px; background: var(--accent); color: var(--on-accent); font-size: 12.5px; font-weight: 700; cursor: pointer;
        box-shadow: 0 4px 16px rgba(0,0,0,.35); opacity: 0; transform: translateY(-4px); transition: opacity .15s, transform .15s; }
      .pill.show { opacity: 1; transform: none; }
      .pill svg { width: 15px; height: 15px; fill: none; stroke: currentColor; stroke-width: 2.2; stroke-linecap: round; stroke-linejoin: round; }
      .panel { position: fixed; width: 320px; max-height: 360px; overflow: auto; padding: 8px; border-radius: var(--radius); background: var(--bg);
        color: var(--text); border: 1px solid var(--line); box-shadow: 0 12px 40px rgba(0,0,0,.45); font-size: 12.5px; }
      .head { display: flex; align-items: center; justify-content: space-between; padding: 4px 6px 8px; font-weight: 700; }
      .head button { border: 0; background: none; color: var(--sub); font-size: 16px; cursor: pointer; line-height: 1; }
      .row { display: flex; align-items: center; gap: 8px; padding: 8px; margin-top: 4px; border-radius: 9px; background: var(--card); border: 1px solid var(--line); }
      .row .txt { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 2px; }
      .row b { font-weight: 700; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
      .row span { color: var(--sub); font-size: 11.5px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
      .row.off { opacity: .5; }
      .row button { height: 26px; min-width: 46px; padding: 0 10px; border-radius: 8px; border: 1px solid var(--line); background: transparent;
        color: var(--text); font-size: 11.5px; font-weight: 700; cursor: pointer; display: flex; align-items: center; justify-content: center; }
      .row button.main { background: var(--accent); color: var(--on-accent); border-color: transparent; }
      .row button:disabled { opacity: .45; cursor: default; }
      .empty { padding: 14px 8px; color: var(--sub); text-align: center; }
      .done { color: var(--accent); font-weight: 700; font-size: 11.5px; text-align: center; }
    `;
    root.append(style);
    pill = document.createElement("button");
    pill.className = "pill";
    pill.innerHTML = '<svg viewBox="0 0 24 24"><path d="M12 4v11m0 0-4.5-4.5M12 15l4.5-4.5M5 19.5h14"/></svg><span>Download</span>';
    pill.addEventListener("click", (e) => { e.preventDefault(); e.stopPropagation(); panelOpen ? closePanel() : openPanel(); });
    pill.addEventListener("pointerleave", () => { if (!panelOpen) hideTimer = setTimeout(() => hidePill(false), HIDE_MS); });
    root.append(pill);
    document.documentElement.append(host);
    theme(look);
  }

  function hexRgb(h) { const n = parseInt(h.slice(1), 16); return [n >> 16 & 255, n >> 8 & 255, n & 255]; }
  function theme(look) {
    if (!host) return;
    const t = look && ["dark", "oled", "light"].includes(look.theme) ? look.theme : "dark";
    host.className = t === "dark" ? "" : t;
    const accent = look && /^#[0-9a-f]{6}$/i.test(look.accent || "") ? look.accent : "#F2C14E";
    const [r, g, b] = hexRgb(accent);
    host.style.setProperty("--accent", accent);
    host.style.setProperty("--on-accent", (r * .299 + g * .587 + b * .114) > 150 ? "#181818" : "#ffffff");
  }

  function place() {
    if (!target || !pill) return;
    const r = target.getBoundingClientRect();
    if (r.width < MIN_W || r.height < MIN_H || r.bottom < 0 || r.top > innerHeight) { hidePill(true); return; }
    const w = pill.offsetWidth || 110;
    pill.style.left = Math.max(4, Math.min(innerWidth - w - 4, r.right - w - 10)) + "px";
    pill.style.top = Math.max(4, r.top + 10) + "px";
    if (panel) {
      const pw = 320;
      panel.style.left = Math.max(4, Math.min(innerWidth - pw - 4, r.right - pw - 10)) + "px";
      panel.style.top = Math.max(4, r.top + 46) + "px";
    }
  }

  const onScroll = () => requestAnimationFrame(place);
  function showPill(v, look) {
    ensureHost(look);
    target = v;
    if (!pill.classList.contains("show")) {
      addEventListener("scroll", onScroll, { passive: true, capture: true });
      addEventListener("resize", onScroll, { passive: true });
    }
    pill.classList.add("show");
    place();
  }

  function hidePill(now) {
    clearTimeout(hideTimer); hideTimer = 0;
    if (panelOpen && !now) return;
    if (panelOpen) closePanel();
    if (pill) pill.classList.remove("show");
    removeEventListener("scroll", onScroll, { capture: true });
    removeEventListener("resize", onScroll);
  }

  function el(tag, cls, text) { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; }

  async function openPanel() {
    panelOpen = true;
    panel = el("div", "panel");
    panel.addEventListener("pointerdown", e => e.stopPropagation());
    const head = el("div", "head");
    head.append(el("span", "", "Videos on this page"));
    const x = el("button", "", "\u00d7"); x.title = "Close"; x.addEventListener("click", closePanel);
    head.append(x);
    panel.append(head, el("div", "empty", "Looking for videos…"));
    root.append(panel);
    place();
    document.addEventListener("pointerdown", outside, true);
    document.addEventListener("keydown", esc, true);
    const res = await send({ type: "rp-streams" });
    if (!panelOpen) return;
    if (res && res.look) theme(res.look);
    fill(res);
  }

  function fill(res) {
    panel.querySelectorAll(".row, .empty").forEach(n => n.remove());
    const list = (res && res.rows) || [];
    if (list.length === 0) { panel.append(el("div", "empty", (res && res.note) || "No video found yet. Play it for a second and try again.")); return; }
    for (const r of list) {
      const row = el("div", "row" + (r.drm || (!r.mp4.app && !r.mp3.app) ? " off" : ""));
      const t = el("div", "txt");
      const b = el("b", "", r.label); b.dir = "auto";
      const sub = [r.detail, r.type, r.drm ? "" : r.mp4.app ? "to " + (r.mp4.app === "pour" ? "Pour" : "Refill") : ""].filter(Boolean).join(" · ");
      const s = el("span", "", r.drm || !r.mp4.app ? r.mp4.note : sub); s.dir = "auto";
      t.append(b, s);
      row.append(t);
      if (!r.drm) {
        const main = el("button", "main", r.audio ? "Save" : "MP4");
        main.disabled = !r.mp4.app;
        main.addEventListener("click", () => grab(r, "mp4", row));
        row.append(main);
        const mp3 = el("button", "", "MP3");
        mp3.disabled = !r.mp3.app;
        if (!r.mp3.app) mp3.title = r.mp3.note;
        mp3.addEventListener("click", () => grab(r, "mp3", row));
        row.append(mp3);
      }
      panel.append(row);
    }
  }

  async function grab(r, as, row) {
    row.querySelectorAll("button").forEach(b => b.disabled = true);
    const res = await send({ type: "rp-grab", row: r.id, as });
    const note = el("div", "done", res && res.ok ? res.needs || "Sent to " + (res.app === "pour" ? "Pour" : "Refill") : (res && res.error) || "Didn't go");
    row.querySelectorAll("button").forEach(b => b.remove());
    row.append(note);
  }

  function outside(e) { if (e.composedPath().includes(host)) return; closePanel(); }
  function esc(e) { if (e.key === "Escape") closePanel(); }
  function closePanel() {
    panelOpen = false;
    if (panel) panel.remove();
    panel = null;
    document.removeEventListener("pointerdown", outside, true);
    document.removeEventListener("keydown", esc, true);
    hideTimer = setTimeout(() => hidePill(false), HIDE_MS);
  }
})();
