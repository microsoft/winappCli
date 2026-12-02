// Native messaging helper for the browser extension: tells it where the local PR board is.
// The board writes %LOCALAPPDATA%\pr-board\endpoint.json ({ port, token, pid, repos }) when it starts.
// Edge/Chrome framing: a 4-byte little-endian length, then UTF-8 JSON. Only the extension can start this
// (allowed_origins in the host manifest), and only extension pages ask for the token ("endpoint").
import { readFileSync } from "node:fs";
import { homedir } from "node:os";
import { join } from "node:path";

const file = join(process.env.PR_BOARD_ENDPOINT_DIR || join(process.env.LOCALAPPDATA || join(homedir(), "AppData", "Local"), "pr-board"), "endpoint.json");
const alive = (pid) => { try { process.kill(pid, 0); return true; } catch (e) { return e.code === "EPERM"; } };

function answer(msg) {
    let ep;
    try { ep = JSON.parse(readFileSync(file, "utf8").replace(/^\uFEFF/, "")); } catch { return { ok: false, repos: [], error: "The PR board hasn't started on this machine yet. Open the PR board in the GitHub Copilot app." }; }
    const repos = Array.isArray(ep.repos) ? ep.repos : [];
    if (!alive(ep.pid)) return { ok: false, closed: true, repos, error: "The PR board is closed. Open it in the GitHub Copilot app, then reload this page." };
    if (msg?.get === "status") return { ok: true, repos };
    if (msg?.get === "endpoint") return { ok: true, port: ep.port, token: ep.token, repos };
    return { ok: false, error: "unknown request" };
}

let buf = Buffer.alloc(0);
process.stdin.on("data", (chunk) => {
    buf = Buffer.concat([buf, chunk]);
    while (buf.length >= 4) {
        const len = buf.readUInt32LE(0);
        if (buf.length < 4 + len) break;
        let msg = null;
        try { msg = JSON.parse(buf.subarray(4, 4 + len).toString("utf8")); } catch { msg = null; }
        buf = buf.subarray(4 + len);
        const out = Buffer.from(JSON.stringify(answer(msg)), "utf8");
        const hdr = Buffer.alloc(4);
        hdr.writeUInt32LE(out.length, 0);
        process.stdout.write(Buffer.concat([hdr, out]));
    }
});
