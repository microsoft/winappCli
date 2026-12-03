// Service worker: the only part that talks to the local board. Content scripts can't use native messaging or reach
// 127.0.0.1 without CORS, so they ask here. The board's port and token come from the native helper (which reads
// %LOCALAPPDATA%\pr-board\endpoint.json); the token never reaches the GitHub page.
const HOST = "com.prboard.board";
let endpoint = null; // { port, token, repos }

const native = (msg) => new Promise((resolve) => chrome.runtime.sendNativeMessage(HOST, msg, (r) => resolve(r ?? { ok: false, error: chrome.runtime.lastError?.message || "The PR board helper didn't answer. Run browser\\setup.mjs once." })));

async function getEndpoint(fresh) {
  if (endpoint && !fresh) return endpoint;
  const r = await native({ get: "endpoint" });
  endpoint = r.ok ? { port: r.port, token: r.token, repos: r.repos || [] } : null;
  if (!endpoint) throw Object.assign(new Error(r.error || "The PR board isn't running."), { closed: !!r.closed, repos: r.repos || [] });
  return endpoint;
}

async function call({ method = "GET", path, body }, retry = true) {
  if (!/^\/api\/v2\/[a-z]+(\?.*)?$/.test(path || "")) throw new Error("Bad path");
  const ep = await getEndpoint(false);
  try {
    const res = await fetch(`http://127.0.0.1:${ep.port}${path}`, {
      method, headers: { "x-pr-board-token": ep.token, ...(body ? { "content-type": "application/json" } : {}) }, body: body ? JSON.stringify(body) : undefined,
    });
    const data = await res.json().catch(() => ({}));
    if (res.status === 403 && retry) { endpoint = null; return call({ method, path, body }, false); }
    return { ok: res.ok, status: res.status, data, repos: ep.repos };
  } catch (e) {
    // The board restarted on a new port: read the endpoint again once.
    if (retry) { endpoint = null; return call({ method, path, body }, false); }
    throw e;
  }
}

chrome.runtime.onMessage.addListener((msg, _sender, reply) => {
  if (msg?.get === "status") {
    native({ get: "status" }).then(reply);
    return true;
  }
  if (msg?.api) {
    call(msg.api).then(reply, (e) => reply({ ok: false, status: 0, data: { error: e.message }, closed: !!e.closed, repos: e.repos || [] }));
    return true;
  }
  return false;
});
