// One-time setup for the PR board browser panel: register the native helper for Edge (and Chrome) under
// HKCU, for this extension's fixed ID (from the manifest's "key"). Undo with --uninstall. Nothing needs admin.
import { createHash } from "node:crypto";
import { readFileSync, writeFileSync, rmSync } from "node:fs";
import { join, dirname } from "node:path";
import { fileURLToPath } from "node:url";
import { execFileSync } from "node:child_process";

const root = dirname(fileURLToPath(import.meta.url));
const HOST = "com.prboard.board";
const hostManifest = join(root, "host", `${HOST}.json`);
const regKeys = [`HKCU\\Software\\Microsoft\\Edge\\NativeMessagingHosts\\${HOST}`, `HKCU\\Software\\Google\\Chrome\\NativeMessagingHosts\\${HOST}`];

if (process.argv.includes("--uninstall")) {
    for (const k of regKeys) { try { execFileSync("reg", ["delete", k, "/f"], { stdio: "ignore" }); } catch { /* not there */ } }
    rmSync(hostManifest, { force: true });
    console.log("Removed the PR board helper. Remove the extension in edge://extensions.");
    process.exit(0);
}

const { key } = JSON.parse(readFileSync(join(root, "extension", "manifest.json"), "utf8"));
const id = [...createHash("sha256").update(Buffer.from(key, "base64")).digest("hex").slice(0, 32)].map((c) => String.fromCharCode(97 + parseInt(c, 16))).join("");
writeFileSync(hostManifest, JSON.stringify({ name: HOST, description: "Tells the PR board browser extension where the local board is", path: join(root, "host", "host.bat"), type: "stdio", allowed_origins: [`chrome-extension://${id}/`] }, null, 2));
for (const k of regKeys) execFileSync("reg", ["add", k, "/ve", "/t", "REG_SZ", "/d", hostManifest, "/f"], { stdio: "ignore" });
console.log(`Registered the PR board helper for extension ${id}.`);
console.log(`Next: open edge://extensions, turn on Developer mode, choose "Load unpacked" and pick:\n  ${join(root, "extension")}`);
