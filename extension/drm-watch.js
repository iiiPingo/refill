// Runs in the page itself (registered only while "Find videos on pages" is on). It only notices when the page attaches
// licence keys to a video, which is how protected players (Netflix, Disney+, Prime) start, so their rows can show greyed out.
// It changes nothing about the page and sends nothing anywhere: the extension's own script in this tab reads the note.
(() => {
  try {
    const proto = window.HTMLMediaElement && HTMLMediaElement.prototype;
    if (!proto || !proto.setMediaKeys || proto.setMediaKeys.__rp) return;
    const original = proto.setMediaKeys;
    const wrapped = function (keys) {
      try {
        if (keys) {
          const system = keys.keySystem || "";
          window.postMessage({ __refillPourDrm: true, system: String(system).slice(0, 80) }, "*");
        }
      } catch (e) { /* never get in the page's way */ }
      return original.apply(this, arguments);
    };
    wrapped.__rp = true;
    proto.setMediaKeys = wrapped;
  } catch (e) { /* never get in the page's way */ }
})();
