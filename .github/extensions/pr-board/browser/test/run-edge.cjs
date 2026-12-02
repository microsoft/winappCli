// End-to-end check of the browser panel against the REAL local board (it must be open in the Copilot app):
// launches the installed Edge with a throwaway profile, loads the unpacked extension, opens a real GitHub PR page,
// and checks that the panel shows the board's item view and the "Work on this PR" strip. Optionally asks a
// question in the thread (--ask) and messages the first session (--message), then waits for the answers.
//
//   cd .github\extensions\pr-board\browser\test; npm install
//   node run-edge.cjs https://github.com/microsoft/winappCli/pull/1359 [--ask "what's still blocking this?"] [--message "text"] [--wait 600]
//
// Screenshots go to test/output. Never prints the board's token.
const { chromium } = require("playwright-core");
const { spawn } = require("child_process");
const fs = require("fs"), os = require("os"), path = require("path");

const arg = (k, d = null) => { const i = process.argv.indexOf(k); return i > 0 ? process.argv[i + 1] : d; };
const prUrl = process.argv[2];
if (!/^https:\/\/github\.com\/[^/]+\/[^/]+\/(pull|issues)\/\d+$/.test(prUrl || "")) { console.error("Pass a GitHub PR or issue URL."); process.exit(2); }
const EDGE = ["C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe", "C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe"].find((p) => fs.existsSync(p));
const extDir = path.join(__dirname, "..", "extension");
const out = arg("--out", path.join(__dirname, "output"));
fs.mkdirSync(out, { recursive: true });
const port = 9300 + (process.pid % 400);
const profile = fs.mkdtempSync(path.join(os.tmpdir(), "prb-edge-"));
const result = { url: prUrl };
const log = (m) => console.error(`[${new Date().toISOString().slice(11, 19)}] ${m}`);

async function boardFrame(page) {
    for (let i = 0; i < 80; i++) {
        const f = page.frames().find((x) => x.url().startsWith("http://127.0.0.1:") && x.parentFrame()?.url().startsWith("chrome-extension://"));
        if (f) return f;
        await page.waitForTimeout(250);
    }
    const ext = page.frames().find((x) => x.url().startsWith("chrome-extension://"));
    throw new Error(`The board didn't load in the panel${ext ? `: ${await ext.textContent("#status").catch(() => "?")}` : ""}`);
}
async function openPanel(page, theme) {
    await page.emulateMedia({ colorScheme: theme });
    await page.goto(prUrl, { waitUntil: "domcontentloaded" });
    await page.waitForSelector("#prboard-panel", { timeout: 20000 });
    const f = await boardFrame(page);
    await f.waitForSelector("#wsHead h2", { timeout: 30000 });
    await f.waitForSelector("#wsHead .work-strip", { timeout: 30000 }).catch(() => null);
    await page.waitForTimeout(1500);
    return f;
}

(async () => {
    const edge = spawn(EDGE, [`--remote-debugging-port=${port}`, "--enable-unsafe-extension-debugging", `--user-data-dir=${profile}`, "--no-first-run", "--no-default-browser-check", "--window-size=1500,950", "about:blank"], { stdio: "ignore" });
    let browser;
    for (let i = 0; i < 40 && !browser; i++) { try { browser = await chromium.connectOverCDP(`http://127.0.0.1:${port}`); } catch { await new Promise((r) => setTimeout(r, 500)); } }
    if (!browser) throw new Error("Couldn't connect to Edge");
    const cdp = await browser.newBrowserCDPSession();
    result.extensionId = (await cdp.send("Extensions.loadUnpacked", { path: extDir })).id;
    const page = browser.contexts()[0].pages()[0] || await browser.contexts()[0].newPage();
    await page.setViewportSize({ width: 1500, height: 950 });
    try {
        for (const theme of ["light", "dark"]) {
            const f = await openPanel(page, theme);
            result[theme] = { panelTheme: new URL(f.parentFrame().url()).searchParams.get("theme"), boardTheme: new URL(f.url()).searchParams.get("theme"), title: await f.textContent("#wsHead h2"), strip: (await f.textContent("#wsHead .work-strip").catch(() => "")).replace(/\s+/g, " ").trim().slice(0, 400) };
            await page.screenshot({ path: path.join(out, `panel-${theme}.png`) });
            log(`${theme}: ${result[theme].title}`);
        }
        const f = await openPanel(page, "light");
        const agentMsgs = () => f.$$eval(".msg.agent", (x) => x.length).catch(() => 0);
        const before = await agentMsgs();
        const ask = arg("--ask"), message = arg("--message");
        if (ask) {
            await f.fill("#input", ask);
            await f.click("#send");
            result.asked = ask;
            log(`asked: ${ask}`);
        }
        if (message) {
            await f.click('[data-act="mail-open"]');
            await f.fill("#mailText", message);
            await f.click('[data-act="mail-send"]');
            await f.waitForFunction(() => !document.getElementById("mailText"), null, { timeout: 30000 });
            result.messaged = message;
            log(`messaged the first session: ${message}`);
        }
        await page.waitForTimeout(3000);
        await page.screenshot({ path: path.join(out, "panel-sent.png") });
        if (process.argv.includes("--open-thread")) {
            // Narrow panels stack the thread in a drawer: open it to show the answers.
            const t = await f.$("#tHead [data-act=\"tcol-toggle\"][aria-expanded=\"false\"]");
            if (t) await t.click();
            await page.waitForTimeout(12000); // the strip re-reads the registry every 10 s
            result.thread = await f.$$eval(".msg", (x) => x.slice(-4).map((m) => m.innerText.replace(/\s+/g, " ").slice(0, 200))).catch(() => []);
            result.stripAfter = (await f.textContent("#wsHead .work-strip").catch(() => "")).replace(/\s+/g, " ").trim().slice(0, 600);
            await page.screenshot({ path: path.join(out, "panel-answered.png") });
        }
        if (ask || message) {
            const end = Date.now() + Number(arg("--wait", "600")) * 1000;
            const want = (ask ? 1 : 0) + (message ? 1 : 0);
            while (Date.now() < end && (await agentMsgs()) - before < want) await page.waitForTimeout(3000);
            result.answers = (await agentMsgs()) - before;
            result.lastAnswers = await f.$$eval(".msg.agent", (x) => x.slice(-2).map((m) => m.innerText.replace(/\s+/g, " ").slice(0, 300))).catch(() => []);
            await page.waitForTimeout(12000); // the strip re-reads the registry every 10 s
            result.stripAfter = (await f.textContent("#wsHead .work-strip").catch(() => "")).replace(/\s+/g, " ").trim().slice(0, 500);
            await page.screenshot({ path: path.join(out, "panel-answered.png") });
        }
    } catch (e) {
        result.error = e.message.split("\n")[0];
        await page.screenshot({ path: path.join(out, "panel-error.png") }).catch(() => {});
    }
    console.log(JSON.stringify(result, null, 2));
    await browser.close().catch(() => {});
    edge.kill();
    setTimeout(() => { try { fs.rmSync(profile, { recursive: true, force: true }); } catch { /* still locked */ } process.exit(result.error ? 1 : 0); }, 1500);
})().catch((e) => { console.log(JSON.stringify({ ...result, fatal: e.message })); process.exit(1); });
