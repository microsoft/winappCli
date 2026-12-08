/**
 * Replays the apps benchmark's UI checks on apps a trial already built, with no agent and no credits:
 * builds and launches each app exactly as the harness does, then runs the harness's own runUiQualityChecks
 * (Q0, Q1 Tab traversal, L2) and a fixed keyboard arithmetic check. Prints one JSON line per app and repeat.
 *
 *   cd benchmarks/apps
 *   node --import tsx ../actions/replay-ui-checks.mts <appDir> [<appDir>...] [--repeat 2] [--label hosted]
 *
 * Each <appDir> is a trial's app folder (the agent's project, with no bin or obj).
 */
import { spawnSync } from "child_process";
import { existsSync, readdirSync, rmSync, statSync, mkdirSync } from "fs";
import { basename, join } from "path";
import { arch as osArch } from "os";
import { randomBytes } from "crypto";
import { runUiQualityChecks } from "../apps/src/runner/benchmark.js";
import { launchWaitStep } from "../apps/src/runner/quality-checks.js";

function run(file: string, args: string[], cwd: string, timeoutMs = 600_000) {
  const r = spawnSync(file, args, { cwd, encoding: "utf8", timeout: timeoutMs, windowsHide: true, maxBuffer: 64 * 1024 * 1024 });
  return { code: r.status ?? -1, out: `${r.stdout ?? ""}${r.stderr ?? ""}` };
}
function findCsproj(dir: string): string | undefined {
  for (const e of readdirSync(dir)) {
    const p = join(dir, e);
    if (statSync(p).isDirectory()) { if (!/^(bin|obj|\.vs)$/i.test(e)) { const f = findCsproj(p); if (f) return f; } }
    else if (e.toLowerCase().endsWith(".csproj")) return p;
  }
}
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));
const parse = (s: string) => { try { return JSON.parse(s); } catch { return null; } };

const args = process.argv.slice(2);
const repeat = Number(args.includes("--repeat") ? args[args.indexOf("--repeat") + 1] : 1);
const label = args.includes("--label") ? args[args.indexOf("--label") + 1] : "";
// Limit each app to this many CPU cores (0: no limit), to separate "4 cores" from "Windows Server" on a big machine.
const cores = Number(args.includes("--cores") ? args[args.indexOf("--cores") + 1] : 0);
const dirs = args.filter((a, i) => !a.startsWith("--") && !["--repeat", "--label", "--cores"].includes(args[i - 1]));
const platform = osArch() === "arm64" ? "arm64" : "x64";

for (const dir of dirs) {
  const name = (label ? `${label}/` : "") + basename(dir);
  const csproj = findCsproj(dir);
  if (!csproj) { console.log(JSON.stringify({ app: name, error: "no .csproj" })); continue; }
  // The harness's build gate (defaultDotnetBuild), without the WinUI analyzer it adds for Q4 warnings only.
  const build = run("dotnet", ["build", csproj, "-c", "Debug", "-r", `win-${platform}`, `-p:Platform=${platform}`], dir);
  if (build.code !== 0) { console.log(JSON.stringify({ app: name, error: "build failed", tail: build.out.slice(-600) })); continue; }
  for (let i = 1; i <= repeat; i++) {
    const rec: any = { app: name, repeat: i, cores: cores || null, machineCores: (await import("os")).cpus().length };
    // The harness's launch (defaultWinappLaunch), including its retry without MSIX-only options.
    const stage = join("C:\\winapp-stage", `${basename(csproj, ".csproj")}_${randomBytes(4).toString("hex")}`);
    mkdirSync("C:\\winapp-stage", { recursive: true });
    let launchArgs = ["run", csproj, "--no-build", "--detach", "--clean", "--arch", platform, "-p", `Platform=${platform}`, "--output-appx-directory", stage, "--json"];
    let launch = run("winapp", launchArgs, dir, 120_000);
    if (launch.code !== 0 && /apply to unpackaged apps/i.test(launch.out)) {
      launchArgs = launchArgs.filter((a, k) => a !== "--clean" && a !== "--output-appx-directory" && launchArgs[k - 1] !== "--output-appx-directory");
      launch = run("winapp", launchArgs, dir, 120_000);
    }
    const lj = parse(launch.out.trim());
    const pid = lj?.processId ?? lj?.ProcessId ?? lj?.pid ?? lj?.Pid;
    rec.packaged = launchArgs.includes("--clean");
    if (!pid) { rec.error = `launch failed: ${launch.out.slice(-300)}`; console.log(JSON.stringify(rec)); continue; }
    if (cores > 0) {
      const mask = (2 ** cores) - 1;
      const set = run("powershell.exe", ["-NoProfile", "-Command", `(Get-Process -Id ${pid}).ProcessorAffinity = [IntPtr]${mask}; (Get-Process -Id ${pid}).ProcessorAffinity`], dir, 30_000);
      rec.affinity = set.out.trim();
    }
    try {
      const checks = await runUiQualityChecks(String(pid), dir, () => {});
      for (const c of checks) rec[c.id] = { status: c.status, detail: c.detail };
      // Keyboard arithmetic, with the raw virtual keys the judge found reliable: 12 + 5 Enter must show 17,
      // then Esc 9 * 8 Enter must show 72. Reads the whole UI tree for an element named or valued exactly that.
      const win = parse(run("winapp", ["ui", "list-windows", "-a", String(pid), "--json"], dir, 30_000).out);
      const step = launchWaitStep(win == null ? [] : Array.isArray(win) ? win : [win], Number(pid), true, 999, 0);
      const hwnd = step.outcome === "window" ? step.hwnd : undefined;
      if (!hwnd) throw new Error("no app window for the keyboard check");
      const shows = (text: string) => {
        const tree = run("winapp", ["ui", "inspect", "-w", String(hwnd), "--json"], dir, 60_000).out;
        return new RegExp(`"(name|value|text)"\\s*:\\s*"\\s*${text}\\s*"`, "i").test(tree);
      };
      const keys = async (k: string) => {
        run("winapp", ["ui", "focus", "-w", String(hwnd)], dir, 30_000);
        const r = run("winapp", ["ui", "send-keys", k, "-w", String(hwnd), "--via", "send-input"], dir, 30_000);
        await sleep(700);
        return r;
      };
      const k1 = await keys("esc vk=0x31 vk=0x32 vk=0x6B vk=0x35 enter");
      const ok1 = shows("17");
      const k2 = await keys("esc vk=0x39 vk=0x6A vk=0x38 enter");
      const ok2 = shows("72");
      rec.keyboard = { status: ok1 && ok2 ? "pass" : "fail", detail: `12+5 -> 17 ${ok1 ? "shown" : "not shown"}${k1.code ? ` (send-keys exit ${k1.code}: ${k1.out.trim().split(/\r?\n/).pop()})` : ""}; 9*8 -> 72 ${ok2 ? "shown" : "not shown"}${k2.code ? ` (send-keys exit ${k2.code}: ${k2.out.trim().split(/\r?\n/).pop()})` : ""}` };
    } catch (e) {
      rec.error = String(e);
    } finally {
      spawnSync("taskkill", ["/PID", String(pid), "/T", "/F"], { windowsHide: true });
      const family = typeof lj?.AUMID === "string" ? lj.AUMID.split("!")[0] : "";
      if (family) spawnSync("powershell.exe", ["-NoProfile", "-Command", `Get-AppxPackage | Where-Object PackageFamilyName -eq '${family}' | Remove-AppxPackage`], { windowsHide: true });
      if (existsSync(stage)) rmSync(stage, { recursive: true, force: true });
    }
    console.log(JSON.stringify(rec));
  }
}
process.exit(0);
