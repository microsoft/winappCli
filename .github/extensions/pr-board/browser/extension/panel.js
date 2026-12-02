// The extension's page inside GitHub: asks the native helper where the local board is, then loads its
// single-item view. The token stays inside this frame; GitHub's page never sees it.
const qs = new URLSearchParams(location.search);
const status = document.getElementById("status");
const board = document.getElementById("board");
if (qs.get("theme") === "dark") document.body.classList.add("dark");

chrome.runtime.sendNativeMessage("com.prboard.board", { get: "endpoint" }, (ep) => {
  if (!ep?.ok) {
    status.textContent = ep?.error || chrome.runtime.lastError?.message || "The PR board helper didn't answer. Run the setup from the board's README.";
    return;
  }
  const url = new URL(`http://127.0.0.1:${ep.port}/`);
  for (const k of ["repo", "item", "kind", "theme"]) url.searchParams.set(k, qs.get(k) || "");
  url.searchParams.set("embed", "1");
  url.searchParams.set("t", ep.token);
  board.onload = () => { status.hidden = true; board.hidden = false; };
  board.src = url.href;
});
