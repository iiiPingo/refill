// A download the site only hands out for a sent form (bank statements, exports, one-time links) can't be fetched again with a
// plain request, so the background is told which addresses were just posted to and leaves those downloads to the browser.
document.addEventListener("submit", (e) => {
  try {
    const form = e.target, by = e.submitter;
    const method = ((by && by.getAttribute("formmethod")) || form.getAttribute("method") || "get").toLowerCase();
    if (method !== "post") return;
    const action = (by && by.getAttribute("formaction")) || form.getAttribute("action") || location.href;
    chrome.runtime.sendMessage({ type: "posted", url: new URL(action, location.href).href });
  } catch (err) { }
}, true);
