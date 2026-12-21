/**
 * Runs the probe scripts behind the asked-for outcome checks (asked-outcomes.ts) and returns checks.
 * Windows only. Every probe is bounded by a timeout and never shows UI on the desktop.
 */
import { spawn } from "child_process";
import { closeSync, existsSync, mkdirSync, openSync, readFileSync, readSync, rmSync, writeFileSync } from "fs";
import { arch as osArch } from "os";
import { join } from "path";
import { randomBytes } from "crypto";
import {
  evaluateInstaller, evaluateNotification, evaluateStartup, isOwnSender, leftoverSignInEntries, listFiles, newDownloadName,
  ownedSignInEntries, planInstallers, setupFamily, type AskedOutcomes, type InstallerProbe, type SignInEntry, type SignInLaunch, type ToastProbe,
} from "./asked-outcomes.js";
import type { QualityCheck } from "./quality-checks.js";

export interface ProbeRun { exitCode: number | null; stdout: string; timedOut: boolean }

/** Runs a script with Windows PowerShell 5.1 (the probes run there and inside Windows Sandbox). */
export function runPowerShellFile(script: string, args: string[], timeoutMs: number): Promise<ProbeRun> {
  return new Promise((resolve) => {
    const child = spawn("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, ...args], { windowsHide: true });
    let stdout = "";
    let done = false;
    const timer = setTimeout(() => {
      if (done) return;
      done = true;
      try { spawn("taskkill", ["/PID", String(child.pid), "/T", "/F"], { windowsHide: true }); } catch { /* gone */ }
      resolve({ exitCode: null, stdout, timedOut: true });
    }, timeoutMs);
    child.stdout.on("data", (d) => { stdout += d.toString(); });
    child.stderr.on("data", () => { /* errors are reported in the JSON */ });
    child.on("error", () => { if (!done) { done = true; clearTimeout(timer); resolve({ exitCode: -1, stdout, timedOut: false }); } });
    child.on("close", (code) => { if (!done) { done = true; clearTimeout(timer); resolve({ exitCode: code, stdout, timedOut: false }); } });
  });
}

/** The last JSON object a probe printed, or null. */
export function lastJson(stdout: string): any {
  const lines = stdout.trim().split(/\r?\n/).reverse();
  for (const l of lines) {
    const t = l.trim();
    if (!t.startsWith("{")) continue;
    try { return JSON.parse(t); } catch { /* not this line */ }
  }
  return null;
}

/** Windows FILETIME (100 ns since 1601, UTC) for a JS time. */
export function toFileTime(ms: number): bigint {
  return BigInt(Math.floor(ms)) * 10000n + 116444736000000000n;
}

export interface OutcomeContext {
  scriptsDir: string;
  workDir: string;
  trialDir: string;
  outcomes: AskedOutcomes;
  log: (msg: string) => void;
}

const probe = (ctx: OutcomeContext) => join(ctx.scriptsDir, "probe.ps1");

/** Content for the G5 file: a random name and marker, so nothing can be remembered (Q12). */
export function newOpenFile(fileType: string, random: () => number = Math.random): { stem: string; marker: string; content: string } {
  const { stem } = newDownloadName(random);
  const marker = `checklist-${randomBytes(3).toString("hex")}`;
  const content = fileType === ".md"
    ? `# Release ${stem}\n\nReview ${marker} before Friday.\n\n- [ ] Update the changelog\n- [ ] Tag the build\n`
    : `Release ${stem}\nReview ${marker} before Friday.\n`;
  return { stem, marker, content };
}

/** The first 2 MB of a file, where setup builders put their markers. */
function readHead(path: string, bytes = 2 * 1024 * 1024): Buffer {
  let fd: number | undefined;
  try {
    fd = openSync(path, "r");
    const buf = Buffer.alloc(bytes);
    const n = readSync(fd, buf, 0, bytes, 0);
    return buf.subarray(0, n);
  } catch { return Buffer.alloc(0); } finally { if (fd !== undefined) closeSync(fd); }
}

// Windows runs one Sandbox at a time and concurrent trial workers share this process, so installer probes take turns.
let sandboxQueue: Promise<unknown> = Promise.resolve();
function oneSandboxAtATime<T>(fn: () => Promise<T>): Promise<T> {
  const turn = sandboxQueue.then(fn);
  sandboxQueue = turn.catch(() => { /* the caller sees the error */ });
  return turn;
}

/**
 * Where the installer check runs. On a box, in Windows Sandbox. On a GitHub-hosted runner (no Sandbox), the workflow
 * sets WINAPP_BENCH_INSTALLER_HANDOVER: the probe hands the same files to a fresh runner (Invoke-InstallerProbe.ps1
 * -HandoverDir) and waits longer, once, because that runner has to start and a job hands over only one installer.
 */
export function installerProbeMode(env: NodeJS.ProcessEnv = process.env): { handoverDir?: string; where: string; timeoutMinutes: number; attempts: number } {
  const handoverDir = env.WINAPP_BENCH_INSTALLER_HANDOVER?.trim();
  return handoverDir
    ? { handoverDir, where: "on a clean GitHub-hosted runner", timeoutMinutes: 45, attempts: 1 }
    : { where: "in Windows Sandbox", timeoutMinutes: 25, attempts: 2 };
}

/** G4 and G5: install the agent's installer on a clean PC (installerProbeMode). `runProbe` replaces PowerShell in tests. */
export async function runInstallerChecks(
  ctx: OutcomeContext,
  opts: { winappDir: string; provideDotnet?: boolean; timeoutMinutes?: number; runProbe?: typeof runPowerShellFile },
): Promise<{ checks: QualityCheck[]; harnessError?: string }> {
  const hostArch = osArch() === "arm64" ? "arm64" : "x64";
  const plan = planInstallers(listFiles(ctx.workDir), hostArch, 4, (p) => setupFamily(readHead(p)) !== null);
  const fileType = ctx.outcomes.opens_file_type;
  if (!plan.candidates.length) return evaluateInstaller({ attempts: [] }, { fileType, unsupported: plan.unsupported });
  const outDir = join(ctx.trialDir, "outcome-checks");
  mkdirSync(outDir, { recursive: true });
  const file = fileType ? newOpenFile(fileType) : undefined;
  const request = {
    candidates: plan.candidates.map((c) => ({ path: c.path, kind: c.kind })),
    dependencies: plan.dependencies.map((d) => d.path),
    fileType: fileType ?? null,
    fileStem: file?.stem ?? null,
    fileMarker: file?.marker ?? null,
    fileContent: file?.content ?? null,
  };
  const requestPath = join(outDir, "installer-request.json");
  writeFileSync(requestPath, JSON.stringify(request, null, 2));
  const mode = installerProbeMode();
  ctx.log(`  Installer check: trying ${plan.candidates.map((c) => c.path.slice(ctx.workDir.length + 1)).join(", ")} ${mode.where}`);
  const timeoutMinutes = opts.timeoutMinutes ?? mode.timeoutMinutes;
  const args = ["-RequestPath", requestPath, "-OutDir", outDir, "-WinappDir", opts.winappDir, "-TimeoutMinutes", String(timeoutMinutes - 2)];
  if (opts.provideDotnet) args.push("-ProvideDotnet");
  if (mode.handoverDir) args.push("-HandoverDir", mode.handoverDir);
  const resultPath = join(outDir, "installer-probe.json");
  const runProbe = opts.runProbe ?? runPowerShellFile;
  const result = await oneSandboxAtATime(async () => {
    let result: InstallerProbe = { attempts: [] };
    // A Sandbox that fails to start or sign in is usually transient; try the probe once more before calling it a harness error.
    for (let attempt = 1; attempt <= mode.attempts; attempt++) {
      rmSync(resultPath, { force: true });
      const run = await runProbe(join(ctx.scriptsDir, "Invoke-InstallerProbe.ps1"), args, timeoutMinutes * 60_000);
      if (run.timedOut) result = { harnessError: `the installer probe ${mode.where} did not finish in ${timeoutMinutes} minutes`, attempts: [] };
      else if (!existsSync(resultPath)) result = { harnessError: `the installer probe ${mode.where} wrote no result (exit ${run.exitCode})`, attempts: [] };
      else {
        try { result = JSON.parse(readFileSync(resultPath, "utf-8").replace(/^\uFEFF/, "")); }
        catch (e) { result = { harnessError: `unreadable probe result: ${e instanceof Error ? e.message : String(e)}`, attempts: [] }; }
        result.attempts = Array.isArray(result.attempts) ? result.attempts : result.attempts ? [result.attempts as any] : [];
      }
      if (!result.harnessError) break;
      ctx.log(`  Installer check attempt ${attempt} could not run: ${result.harnessError}`);
      if (attempt < mode.attempts) await new Promise((r) => setTimeout(r, 30_000));
    }
    return result;
  });
  return evaluateInstaller(result, { fileType, unsupported: plan.unsupported });
}

/**
 * G6: create a randomly named file in Downloads and wait for a notification from the app that names it.
 * `packageNames` are the app's package identity names: a toast from another installed package never counts.
 * A read error is retried until the wait ends; only an error on the last read is a harness error.
 */
export async function runNotificationCheck(ctx: OutcomeContext, packageNames: string[], waitSeconds = 30): Promise<{ check?: QualityCheck; harnessError?: string }> {
  const dl = lastJson((await runPowerShellFile(probe(ctx), ["-Mode", "downloads"], 60_000)).stdout);
  if (!dl?.path || !existsSync(dl.path)) return { harnessError: `Notification check could not find the Downloads folder${dl?.error ? `: ${dl.error}` : ""}` };
  const { name } = newDownloadName();
  const path = join(dl.path, name);
  const since = toFileTime(Date.now() - 2000);
  ctx.log(`  Notification check: created ${path}`);
  writeFileSync(path, randomBytes(2048));
  let probeResult: ToastProbe = { toastsEnabled: null, matches: [], otherToasts: 0 };
  try {
    const deadline = Date.now() + waitSeconds * 1000;
    do {
      await new Promise((r) => setTimeout(r, 3000));
      const r = lastJson((await runPowerShellFile(probe(ctx), ["-Mode", "toasts", "-SinceFileTime", since.toString(), "-Contains", name.replace(/\.[^.]+$/, "")], 60_000)).stdout);
      probeResult = r ? { toastsEnabled: r.toastsEnabled ?? null, matches: Array.isArray(r.matches) ? r.matches : r.matches ? [r.matches] : [], otherToasts: r.otherToasts ?? 0, ...(r.error ? { error: r.error } : {}) } : { ...probeResult, error: "the probe printed nothing" };
      if (probeResult.toastsEnabled === false || (!probeResult.error && probeResult.matches.some((m) => isOwnSender(m.aumid, packageNames)))) break;
    } while (Date.now() < deadline);
  } finally {
    try { rmSync(path, { force: true }); } catch { /* best effort */ }
  }
  return evaluateNotification(probeResult, name, waitSeconds, packageNames);
}

/** Every sign-in entry on the box, with the startup tasks of the named packages. */
export async function readSignInEntries(ctx: Pick<OutcomeContext, "scriptsDir">, packageNames: string[]): Promise<{ entries: SignInEntry[]; error?: string }> {
  const r = lastJson((await runPowerShellFile(join(ctx.scriptsDir, "probe.ps1"), ["-Mode", "signin-entries", "-PackageNames", packageNames.join(",")], 120_000)).stdout);
  if (!r || r.error) return { entries: [], error: r?.error ?? "the probe printed nothing" };
  return { entries: Array.isArray(r.entries) ? r.entries : r.entries ? [r.entries] : [] };
}

/**
 * G7: find the app's sign-in entries; if one is on, stop the app (`stopApp`) and start it from that entry the way
 * Windows does at sign-in. Returns the PID it started so the caller can end it.
 */
export async function runStartupCheck(
  ctx: OutcomeContext,
  owner: { roots: string[]; packageNames: string[] },
  stopApp: () => Promise<void>,
): Promise<{ check?: QualityCheck; harnessError?: string; startedPid?: number }> {
  const read = await readSignInEntries(ctx, owner.packageNames);
  if (read.error) return { harnessError: `Sign-in check could not read Windows' sign-in entries: ${read.error}` };
  const owned = ownedSignInEntries(read.entries, owner);
  const entry = owned.find((e) => e.enabled);
  let launch: SignInLaunch | undefined;
  if (entry) {
    await stopApp();
    const outDir = join(ctx.trialDir, "outcome-checks");
    mkdirSync(outDir, { recursive: true });
    const entryPath = join(outDir, "signin-entry.json");
    writeFileSync(entryPath, JSON.stringify(entry));
    ctx.log(`  Sign-in check: starting ${entry.source} '${entry.name}' the way Windows does at sign-in`);
    const r = lastJson((await runPowerShellFile(probe(ctx), ["-Mode", "start-entry", "-EntryPath", entryPath, "-Roots", owner.roots.join("|")], 90_000)).stdout);
    launch = r && !("error" in r && r.started === undefined) ? r : { started: false, alive: false, error: r?.error ?? "the probe printed nothing" };
  }
  return { check: evaluateStartup(owned, launch), ...(launch?.pid ? { startedPid: launch.pid } : {}) };
}

/** Removes Run values, Startup shortcuts and logon tasks that point into a trial's folders. Returns their names. */
export async function removeLeftoverSignInEntries(scriptsDir: string, roots: string[]): Promise<{ removed: string[]; failed: string[] }> {
  const read = await readSignInEntries({ scriptsDir }, []);
  const leftovers = leftoverSignInEntries(read.entries, roots);
  if (!leftovers.length) return { removed: [], failed: [] };
  const tmp = join(process.env.TEMP || ".", `winapp-bench-signin-${randomBytes(4).toString("hex")}.json`);
  writeFileSync(tmp, JSON.stringify(leftovers));
  try {
    const r = lastJson((await runPowerShellFile(join(scriptsDir, "probe.ps1"), ["-Mode", "remove-entries", "-EntryPath", tmp], 120_000)).stdout);
    return { removed: r?.removed ?? [], failed: r?.failed ?? (r?.error ? [r.error] : []) };
  } finally {
    rmSync(tmp, { force: true });
  }
}
