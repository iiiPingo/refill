// Refill's popup: the big switch, what Refill has now, what this browser handed over (with Clear history), and the switches.
const $ = id => document.getElementById(id);
const DEFAULTS = { enabled: true, token: "", minMB: 0, lastMB: 5, menus: true, badge: true, history: true, hist: [], look: null,
  grab: false, pill: true, sendTo: "auto", pourToken: "" };

function ask(type, extra) { return new Promise(res => { try { chrome.runtime.sendMessage(Object.assign({ type }, extra || {}), r => { void chrome.runtime.lastError; res(r || { ok: false }); }); } catch (e) { res({ ok: false }); } }); }

// ------------------------------------------------------------ the app's look: its theme and accent (cached, so the popup opens in it)
function hexRgb(h) { const n = parseInt(h.slice(1), 16); return [n >> 16 & 255, n >> 8 & 255, n & 255]; }
function rgbHex(c) { return "#" + c.map(v => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, "0")).join(""); }
function mix(a, b, t) { return a.map((v, i) => v + (b[i] - v) * t); }
function hsl(r, g, b) {
  r /= 255; g /= 255; b /= 255;
  const mx = Math.max(r, g, b), mn = Math.min(r, g, b), l = (mx + mn) / 2, d = mx - mn;
  if (d === 0) return [0, 0, l];
  const s = l > .5 ? d / (2 - mx - mn) : d / (mx + mn);
  const h = mx === r ? ((g - b) / d + (g < b ? 6 : 0)) : mx === g ? (b - r) / d + 2 : (r - g) / d + 4;
  return [h * 60, s, l];
}
function fromHsl(h, s, l) {
  const c = (1 - Math.abs(2 * l - 1)) * s, x = c * (1 - Math.abs((h / 60) % 2 - 1)), m = l - c / 2;
  const [r, g, b] = h < 60 ? [c, x, 0] : h < 120 ? [x, c, 0] : h < 180 ? [0, c, x] : h < 240 ? [0, x, c] : h < 300 ? [x, 0, c] : [c, 0, x];
  return [(r + m) * 255, (g + m) * 255, (b + m) * 255];
}
function applyLook(look) {
  const theme = look && ["dark", "oled", "light"].includes(look.theme) ? look.theme : "dark";
  const accent = look && /^#[0-9a-f]{6}$/i.test(look.accent || "") ? look.accent : "#F2C14E";
  document.body.className = theme;
  const a = hexRgb(accent), [h, s, l] = hsl(...a);
  // the partner glow: the accent turned round the colour wheel, as the app does
  const partner = s < .12 ? [150, 140, 200] : fromHsl((h + 310) % 360, Math.min(1, s * .9), Math.max(.45, Math.min(.62, l)));
  const st = document.documentElement.style;
  st.setProperty("--accent", accent);
  st.setProperty("--accent-rgb", a.join(", "));
  st.setProperty("--accent-hi", rgbHex(mix(a, [255, 255, 255], .3)));
  st.setProperty("--accent-lo", rgbHex(mix(a, [0, 0, 0], .12)));
  st.setProperty("--accent-text", theme === "light" ? rgbHex(mix(a, [0, 0, 0], .45)) : accent);
  st.setProperty("--partner-rgb", partner.map(Math.round).join(", "));
}

// ------------------------------------------------------------ rows
const KINDS = [
  [/\.(jpe?g|png|gif|webp|avif|bmp|jfif|heic|svg|ico)$/i, "#3DC2A6", '<rect x="4" y="5" width="16" height="14" rx="2.5"/><circle cx="9" cy="10" r="1.6"/><path d="m5 17 4.5-4.5 3 3 2.5-2.5L19 17"/>'],
  [/\.(mp4|mkv|webm|mov|avi|wmv|m4v|flv)$/i, "#B07CFF", '<rect x="3.5" y="6" width="12" height="12" rx="2.5"/><path d="m15.5 10.5 5-3v9l-5-3"/>'],
  [/\.(mp3|flac|wav|ogg|m4a|aac|opus|wma)$/i, "#FF6FA8", '<path d="M9 17.5V6l10-2v11.5"/><circle cx="6.5" cy="17.5" r="2.5"/><circle cx="16.5" cy="15.5" r="2.5"/>'],
  [/\.(zip|rar|7z|tar|gz|bz2|xz|zst|iso)$/i, "#F2B94E", '<path d="M4.5 8 12 4l7.5 4v8L12 20l-7.5-4z"/><path d="m4.5 8 7.5 4 7.5-4M12 12v8"/>'],
  [/\.(exe|msi|msix|appx|apk|dmg|pkg|deb|rpm)$/i, "#5FD068", '<path d="M12 4v10m0 0-4-4m4 4 4-4"/><path d="M5 15v3.5h14V15"/>'],
  [/\.(pdf|docx?|xlsx?|pptx?|txt|md|csv|rtf|odt|epub)$/i, "#5AA9FF", '<path d="M7 3.5h7l4 4V20a.5.5 0 0 1-.5.5h-10A.5.5 0 0 1 7 20z"/><path d="M14 3.5V8h4M9.5 12.5h5M9.5 16h5"/>'],
  [/\.torrent$|^magnet:/i, "#D9A062", '<path d="M6 4v8a6 6 0 0 0 12 0V4h-4v8a2 2 0 0 1-4 0V4zM6 8h4m4 0h4"/>'],
];
const GALLERY = ["#3DC2A6", '<rect x="3.5" y="7" width="13" height="11" rx="2"/><path d="M7.5 4.5h11a2 2 0 0 1 2 2v9"/><path d="m4.5 16 3.5-3.5 3 3 2-2 3 3"/>'];
const OTHER = ["#A0A0A8", '<path d="M12 4v11m0 0-4.5-4.5M12 15l4.5-4.5M5 19.5h14"/>'];

function kindOf(name, url, count) {
  if (count > 0) return GALLERY;
  const n = (name || "").toLowerCase(), u = (url || "").split(/[?#]/)[0];
  for (const [re, c, svg] of KINDS) if (re.test(n) || re.test(u)) return [c, svg];
  return OTHER;
}

function row(name, url, sub, chip, chipClass, count, progress) {
  const li = document.createElement("li");
  const [color, svg] = kindOf(name, url, count);
  const k = document.createElement("div");
  k.className = "kind";
  k.style.setProperty("--k", document.body.className === "light" ? rgbHex(hexRgb(color).map(v => v * .75)) : color);
  k.innerHTML = '<svg viewBox="0 0 24 24">' + svg + "</svg>";   // our own fixed drawings, never page text
  const t = document.createElement("div"); t.className = "txt";
  const b = document.createElement("b"); b.textContent = name; b.title = name;
  const s = document.createElement("span"); s.textContent = sub;
  t.append(b, s);
  if (progress != null) { const bar = document.createElement("div"); bar.className = "bar"; const i = document.createElement("i"); i.style.width = Math.max(3, Math.min(100, progress)) + "%"; bar.append(i); t.append(bar); }
  li.append(k, t);
  if (chip) { const c = document.createElement("span"); c.className = "chip " + (chipClass || ""); c.textContent = chip; li.append(c); }
  return li;
}

function ago(at) {
  const s = Math.max(0, (Date.now() - at) / 1000);
  if (s < 50) return "just now";
  if (s < 3600) return Math.round(s / 60) + " min ago";
  if (s < 86400) { const h = Math.round(s / 3600); return h + (h === 1 ? " hour ago" : " hours ago"); }
  const d = new Date(at);
  return d.toLocaleDateString(undefined, { day: "numeric", month: "short" });
}

const OUTCOME = { sent: ["Sent", "sent"], asking: ["Asking", "sent"], kept: ["Browser", ""], failed: ["Didn't go", "failed"] };

async function drawHistory() {
  const s = await chrome.storage.local.get({ hist: [], history: true });
  const list = Array.isArray(s.hist) ? s.hist : [];
  $("history").replaceChildren(...list.slice(0, 30).map(h => {
    const [chip, cls] = OUTCOME[h.st] || OUTCOME.failed;
    const what = h.count > 0 ? h.count + (h.count === 1 ? " picture" : " pictures") : "";
    const sub = [what, h.site, ago(h.at)].filter(Boolean).join(" · ");
    const li = row(h.n, h.url, sub, chip, cls, h.count, null);
    if (h.note) li.title = h.note;
    return li;
  }));
  $("clear").hidden = list.length === 0;
  $("empty").hidden = list.length > 0 || !s.history;
  $("historyOff").hidden = s.history || list.length > 0;
}

// ------------------------------------------------------------ videos on this page (the web video grabber)
let activeTab = -1;
async function drawVideos() {
  const s = await chrome.storage.local.get({ grab: false });
  $("videosBox").hidden = !s.grab;
  if (!s.grab || activeTab < 0) return;
  const res = await ask("grab-tab", { tabId: activeTab });
  const rows = (res && res.rows) || [];
  $("videosEmpty").hidden = rows.length > 0;
  if (res && res.note) $("videosEmptyText").textContent = res.note;
  $("videos").replaceChildren(...rows.slice(0, 12).map(r => {
    const off = r.drm || (!r.mp4.app && !r.mp3.app);
    const sub = r.drm || !r.mp4.app ? r.mp4.note : [r.detail, r.type, "to " + (r.mp4.app === "pour" ? "Pour" : "Refill")].filter(Boolean).join(" · ");
    const li = row((res.title || "Video") + " · " + r.label, r.audio ? "a.mp3" : "a.mp4", sub, null, null, 0, null);
    li.querySelector(".txt b").textContent = r.label;
    li.querySelector(".txt span").textContent = sub;
    li.querySelector(".txt b").dir = "auto";
    if (off) li.classList.add("off");
    if (!r.drm) {
      const go = document.createElement("div"); go.className = "go";
      const add = (text, as, app, note) => {
        const b = document.createElement("button");
        b.textContent = text; b.disabled = !app; if (!app) b.title = note;
        if (as === "mp4") b.className = "primary";
        b.addEventListener("click", async () => {
          go.querySelectorAll("button").forEach(x => x.disabled = true);
          const done = await ask("grab-row", { tabId: activeTab, row: r.id, as });
          const c = document.createElement("span");
          c.className = "chip " + (done.ok ? "sent" : "failed");
          c.textContent = !done.ok ? "Didn't go" : done.needs ? "Open Refill" : done.app === "pour" ? "Pour" : "Refill";
          c.title = done.ok ? done.needs || "" : done.error || "";
          go.replaceWith(c);
        });
        go.append(b);
      };
      add(r.audio ? "Save" : "MP4", "mp4", r.mp4.app, r.mp4.note);
      add("MP3", "mp3", r.mp3.app, r.mp3.note);
      li.append(go);
    }
    return li;
  }));
}

function grabText() {
  const on = $("grab").checked;
  $("grabSub").textContent = on ? "Plain files go to Refill. Streams and MP3 go to Pour when it runs, else to Refill." : "Off. Turn on to save videos you watch with Pour or Refill.";
  $("pillRow").hidden = !on; $("sendRow").hidden = !on;
}

function sendTo(v) {
  for (const b of document.querySelectorAll(".seg button")) { const on = b.dataset.v === v; b.classList.toggle("on", on); b.setAttribute("aria-checked", String(on)); }
}

// ------------------------------------------------------------ talking to Refill
function show(text, state) {
  $("statusText").textContent = text;
  $("dot").className = "dot" + (state ? " " + state : "");
}

async function refresh() {
  const p = await ask("ping");
  reach = !p.ok ? "off" : !p.paired ? "unpaired" : "ok";
  heroText();
  if (!p.ok) { show("Refill isn't running", "bad"); $("pairNote").hidden = true; $("liveBox").hidden = true; return; }
  if (!p.paired) { show("Not paired with Refill", "bad"); $("pairNote").hidden = false; $("liveBox").hidden = true; return; }
  $("pairNote").hidden = true;
  show("Connected to Refill", "ok");
  if (p.theme) applyLook({ theme: p.theme, accent: p.accent });
  const l = await ask("list");
  const live = (l.items || []).filter(it => it.state === "active" || it.state === "waiting" || it.state === "job").slice(0, 3);
  $("liveBox").hidden = live.length === 0;
  $("live").replaceChildren(...live.map(it => row(it.name || "Download", "", it.status || "", null, null, 0, it.size > 0 ? it.have * 100 / it.size : null)));
}

let reach = "ok";   // what the last ping found: "ok", "off" (Refill isn't running) or "unpaired"
function heroText() {
  const on = $("enabled").checked;
  $("hero").classList.toggle("on", on);
  $("heroSub").textContent = !on ? "The browser keeps its downloads. Right-click still works."
    : reach === "ok" ? "Downloads you start here go to Refill."
    : "Until Refill answers, the browser keeps its downloads.";
}

function smallText() {
  const on = $("small").checked;
  $("smallRow").hidden = !on;
  $("smallSub").textContent = on ? "Files smaller than this stay with the browser." : "Off: every size goes to Refill.";
}

function tab(which) {
  const settings = which === "settings";
  $("activity").hidden = settings; $("settings").hidden = !settings;
  $("tabActivity").classList.toggle("on", !settings); $("tabSettings").classList.toggle("on", settings);
  $("tabActivity").setAttribute("aria-selected", String(!settings)); $("tabSettings").setAttribute("aria-selected", String(settings));
  document.querySelector(".tabs").classList.toggle("second", settings);
}

(async () => {
  const s = await chrome.storage.local.get(DEFAULTS);
  applyLook(s.look);
  for (const k of ["enabled", "menus", "badge"]) $(k).checked = !!s[k];
  $("keepHist").checked = !!s.history;
  $("small").checked = s.minMB > 0;
  $("minMB").value = s.minMB > 0 ? s.minMB : s.lastMB || 5;
  $("token").value = s.token;
  heroText(); smallText();
  await drawHistory();

  $("enabled").addEventListener("change", () => { heroText(); chrome.storage.local.set({ enabled: $("enabled").checked }); });
  for (const k of ["menus", "badge"]) $(k).addEventListener("change", () => chrome.storage.local.set({ [k]: $(k).checked }));
  $("keepHist").addEventListener("change", async () => { await chrome.storage.local.set({ history: $("keepHist").checked }); drawHistory(); });
  const saveMB = () => {
    const mb = Math.max(1, Math.round(Number($("minMB").value) || 5));
    $("minMB").value = mb;
    chrome.storage.local.set($("small").checked ? { minMB: mb, lastMB: mb } : { minMB: 0, lastMB: mb });
  };
  $("small").addEventListener("change", () => { smallText(); saveMB(); });
  $("minMB").addEventListener("change", saveMB);
  $("clear").addEventListener("click", async () => { await chrome.storage.local.set({ hist: [] }); drawHistory(); });
  $("save").addEventListener("click", async () => {
    await chrome.storage.local.set({ token: $("token").value.trim() });
    $("pairHint").textContent = "Saved. Checking with Refill…";
    $("pairHint").classList.add("good");
    await refresh();
    $("pairHint").textContent = $("pairNote").hidden ? "Saved. Refill knows this browser now." : "Saved, but Refill doesn't know this code. Copy it again.";
  });
  // the web video grabber: watching network responses needs the optional permission, asked for when it's turned on
  $("grab").checked = !!s.grab; $("pill").checked = !!s.pill; $("pourToken").value = s.pourToken || "";
  sendTo(s.sendTo || "auto"); grabText();
  try { const [t] = await chrome.tabs.query({ active: true, currentWindow: true }); if (t) activeTab = t.id; } catch (e) {}
  $("grab").addEventListener("change", async () => {
    let on = $("grab").checked;
    try {
      if (on) on = await chrome.permissions.request({ permissions: ["webRequest"] });
      else await chrome.permissions.remove({ permissions: ["webRequest"] });
    } catch (e) { on = false; }
    $("grab").checked = on;
    await chrome.storage.local.set({ grab: on });
    if (on && activeTab >= 0) await ask("grab-on", { tabId: activeTab });
    grabText(); drawVideos();
  });
  $("pill").addEventListener("change", () => chrome.storage.local.set({ pill: $("pill").checked }));
  for (const b of document.querySelectorAll(".seg button")) b.addEventListener("click", () => { sendTo(b.dataset.v); chrome.storage.local.set({ sendTo: b.dataset.v }); drawVideos(); });
  $("pourSave").addEventListener("click", async () => {
    await chrome.storage.local.set({ pourToken: $("pourToken").value.trim() });
    $("pourHint").textContent = "Saved. Checking with Pour…";
    const p = await ask("pour-ping");
    $("pourHint").classList.toggle("good", !!(p.ok && p.paired));
    $("pourHint").textContent = !p.ok ? "Saved. Pour isn't running, so it couldn't check yet." : p.paired ? "Saved. Pour knows this browser now." : "Saved, but Pour doesn't know this code. Copy it again.";
  });
  drawVideos();

  $("tabActivity").addEventListener("click", () => tab("activity"));
  $("tabSettings").addEventListener("click", () => tab("settings"));
  chrome.storage.onChanged.addListener((c, area) => { if (area === "local" && (c.hist || c.history)) drawHistory(); });
  refresh();
  setInterval(refresh, 2000);
})();
