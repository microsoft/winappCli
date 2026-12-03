// End-to-end driver for the PR board on GitHub pages (v2), against the REAL local board (open it in the Copilot app
// with the repo you test). Launches the installed Edge with a throwaway profile, loads the unpacked extension (or
// not, with --no-ext), and runs steps:
//
//   node run-v2.cjs <steps.json>
//
// steps.json: { "ext": true, "steps": [
//   { "go": "https://github.com/owner/repo/pull/1", "theme": "light", "width": 1400 },
//   { "wait": "#prb-ar .move" },                 // CSS selector to appear (30 s)
//   { "click": "[data-prb=menu]" },
//   { "waitText": ["#prb-ar", "Reviewer agent working"], "timeout": 60 },
//   { "shot": "claimed-light.png", "full": false, "clip": "#prb-ar" },
//   { "text": "#prb-ar", "as": "box" }           // record an element's text in the result
// ] }
// Screenshots go next to steps.json (or --out). Prints a JSON result. Never prints the board's token.
const { chromium } = require("playwright-core");
const { spawn } = require("child_process");
const fs = require("fs"), os = require("os"), path = require("path");

const file = process.argv[2];
if (!file) { console.error("Pass a steps.json file."); process.exit(2); }
const plan = JSON.parse(fs.readFileSync(file, "utf8"));
const arg = (k, d = null) => { const i = process.argv.indexOf(k); return i > 0 ? process.argv[i + 1] : d; };
const out = arg("--out", path.dirname(path.resolve(file)));
fs.mkdirSync(out, { recursive: true });
const EDGE = ["C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe", "C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe"].find((p) => fs.existsSync(p));
const extDir = path.join(__dirname, "..", "extension");
const port = 9300 + (process.pid % 400);
const profile = fs.mkdtempSync(path.join(os.tmpdir(), "prb-edge-"));
const result = { steps: [] };
const log = (m) => console.error(`[${new Date().toISOString().slice(11, 19)}] ${m}`);

(async () => {
    const edge = spawn(EDGE, [`--remote-debugging-port=${port}`, "--enable-unsafe-extension-debugging", `--user-data-dir=${profile}`, "--no-first-run", "--no-default-browser-check", "--window-size=1500,1000", "about:blank"], { stdio: "ignore" });
    let browser;
    for (let i = 0; i < 40 && !browser; i++) { try { browser = await chromium.connectOverCDP(`http://127.0.0.1:${port}`); } catch { await new Promise((r) => setTimeout(r, 500)); } }
    if (!browser) throw new Error("Couldn't connect to Edge");
    if (plan.ext !== false) {
        const cdp = await browser.newBrowserCDPSession();
        result.extensionId = (await cdp.send("Extensions.loadUnpacked", { path: extDir })).id;
    }
    const page = browser.contexts()[0].pages()[0] || await browser.contexts()[0].newPage();
    try {
        for (const s of plan.steps) {
            const t = (s.timeout || 30) * 1000;
            if (s.go) {
                await page.setViewportSize({ width: s.width || 1400, height: s.height || 1000 });
                await page.emulateMedia({ colorScheme: s.theme || "light" });
                await page.goto(s.go, { waitUntil: "domcontentloaded" });
                await page.waitForTimeout(s.settle ?? 2500);
            } else if (s.wait) await page.waitForSelector(s.wait, { timeout: t });
            else if (s.waitText) await page.waitForFunction(([sel, txt]) => (document.querySelector(sel)?.innerText || "").includes(txt), s.waitText, { timeout: t, polling: 1000 });
            else if (s.click) { await page.click(s.click, { timeout: t }); await page.waitForTimeout(s.settle ?? 800); }
            else if (s.fill) { await page.fill(s.fill, s.value, { timeout: t }); }
            else if (s.select) { await page.selectOption(s.select, s.value, { timeout: t }); await page.waitForTimeout(s.settle ?? 500); }
            else if (s.pause) await page.waitForTimeout(s.pause * 1000);
            else if (s.back) { await page.evaluate(() => history.back()); await page.waitForTimeout(s.settle ?? 1500); }
            else if (s.text) result[s.as || s.text] = (await page.$eval(s.text, (e) => e.innerText).catch(() => null))?.replace(/\s+/g, " ").trim().slice(0, 800) ?? null;
            else if (s.url) result[s.url] = page.url();
            else if (s.shot) {
                if (s.scrollTo) await page.$eval(s.scrollTo, (e) => e.scrollIntoView({ block: "start" })).catch(() => {});
                if (s.scrollTo) await page.evaluate((y) => window.scrollBy(0, y), s.offset ?? -80);
                await page.waitForTimeout(400);
                await page.screenshot({ path: path.join(out, s.shot), fullPage: !!s.full });
            }
            result.steps.push(Object.keys(s)[0] + (s.shot ? `:${s.shot}` : ""));
            log(JSON.stringify(s).slice(0, 120));
        }
    } catch (e) {
        result.error = e.message.split("\n")[0];
        await page.screenshot({ path: path.join(out, "error.png") }).catch(() => {});
    }
    console.log(JSON.stringify(result, null, 2));
    await browser.close().catch(() => {});
    edge.kill();
    setTimeout(() => { try { fs.rmSync(profile, { recursive: true, force: true }); } catch { /* still locked */ } process.exit(result.error ? 1 : 0); }, 1500);
})().catch((e) => { console.log(JSON.stringify({ ...result, fatal: e.message })); process.exit(1); });
