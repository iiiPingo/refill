const $ = id => document.getElementById(id);

function ask(type) { return new Promise(res => chrome.runtime.sendMessage({ type }, r => res(r || { ok: false }))); }

function show(text, state) {
  $("status").textContent = text;
  $("dot").className = "dot" + (state ? " " + state : "");
}

async function refresh() {
  const p = await ask("ping");
  if (!p.ok) { show("Refill isn't running, so the browser keeps its downloads.", "bad"); $("recentCard").hidden = true; return; }
  if (!p.paired) { show("Refill is running, but the pairing code doesn't match. Paste it below.", "bad"); return; }
  show("Connected to Refill.", "ok");
  const l = await ask("list");
  const items = (l.items || []).slice(0, 5);
  $("recentCard").hidden = items.length === 0;
  $("recent").replaceChildren(...items.map(it => {
    const li = document.createElement("li");
    const n = document.createElement("div"); n.className = "n"; n.textContent = it.name || "Download";
    const s = document.createElement("div"); s.className = "s"; s.textContent = it.status;
    li.append(n, s);
    return li;
  }));
}

(async () => {
  const s = await chrome.storage.local.get({ enabled: true, token: "", minMB: 0 });
  $("enabled").checked = s.enabled;
  $("token").value = s.token;
  $("minMB").value = s.minMB;
  $("enabled").addEventListener("change", () => chrome.storage.local.set({ enabled: $("enabled").checked }));
  $("minMB").addEventListener("change", () => chrome.storage.local.set({ minMB: Math.max(0, Number($("minMB").value) || 0) }));
  $("save").addEventListener("click", async () => { await chrome.storage.local.set({ token: $("token").value.trim() }); refresh(); });
  refresh();
  setInterval(refresh, 2000);
})();
