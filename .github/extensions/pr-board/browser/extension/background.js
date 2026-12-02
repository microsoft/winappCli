// Service worker: content scripts can't use native messaging, so they ask here for the board's endpoint.
chrome.runtime.onMessage.addListener((msg, _sender, reply) => {
  if (msg?.get !== "status") return;
  chrome.runtime.sendNativeMessage("com.prboard.board", { get: "status" }, (r) => reply(r ?? { ok: false, error: chrome.runtime.lastError?.message || "no reply" }));
  return true;
});
