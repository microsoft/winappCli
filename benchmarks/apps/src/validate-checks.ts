/**
 * Validates the app checks on a benchmark box (Q10, spec 2.3): for each variant in validation/fixtures.json it
 * builds the fixture app, runs the real harness on it the way it scores a trial (revalidate: build, launch, UI
 * checks, asked-for outcome checks, and the judge only with --with-judge), and compares every expected check.
 * No agent runs; without --with-judge nothing costs credits. It launches apps and Windows Sandbox, so run it on a
 * benchmark box, never on a working desktop.
 *
 *   npm run validate-checks -- [--with-judge] [--only id,id] [--out <folder>] [--winapp-dir <folder>]
 *
 * Writes <out>\<run>\validation-report.md and .json. Exit 0 when every expected check matched, 1 otherwise.
 */
import { spawn, spawnSync } from "child_process";
import { existsSync, mkdirSync, readFileSync, rmSync, writeFileSync, createWriteStream } from "fs";
import { arch as osArch, hostname } from "os";
import { dirname, join, resolve } from "path";
import { randomBytes } from "crypto";
import { fileURLToPath } from "url";
import { compareVariant, loadFixtureSpec, materializeVariant, summarize, type FixtureVariant, type ValidationRow } from "./runner/check-validation.js";

const appsRoot = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const specPath = join(appsRoot, "validation", "fixtures.json");
const args = process.argv.slice(2);
const arg = (name: string) => { const i = args.indexOf(name); return i >= 0 ? args[i + 1] : undefined; };
const withJudge = args.includes("--with-judge");
const only = arg("--only")?.split(",").map((s) => s.trim()).filter(Boolean);
const outRoot = resolve(arg("--out") ?? join(process.env.LOCALAPPDATA ?? ".", "winapp-benchmarks", "apps", "validation"));
const winappDir = arg("--winapp-dir");

if (process.platform !== "win32") { console.error("validate-checks runs on Windows benchmark boxes only."); process.exit(2); }
const spec = loadFixtureSpec(specPath);
const variants = spec.variants.filter((v) => !only || only.includes(v.id));
if (only && variants.length !== only.length) { console.error(`Unknown variant(s): ${only.filter((o) => !spec.variants.some((v) => v.id === o)).join(", ")}`); process.exit(2); }

const run = `run-${new Date().toISOString().replace(/[-:]/g, "").replace(/\..+$/, "").replace("T", "-")}`;
const runDir = join(outRoot, run);
mkdirSync(runDir, { recursive: true });
const hostArch = osArch() === "arm64" ? "arm64" : "x64";
const env = { ...process.env, ...(winappDir ? { PATH: `${resolve(winappDir)};${process.env.PATH}` } : {}) };
const text = (cmd: string, a: string[]) => (spawnSync(cmd, a, { encoding: "utf-8", env, windowsHide: true }).stdout ?? "").trim();

function runLogged(cmd: string, a: string[], cwd: string, logPath: string, extraEnv: NodeJS.ProcessEnv, timeoutMs: number): Promise<number | null> {
  return new Promise((done) => {
    const log = createWriteStream(logPath, { flags: "a" });
    log.write(`> ${cmd} ${a.join(" ")}\n`);
    const child = spawn(cmd, a, { cwd, env: { ...env, ...extraEnv }, windowsHide: true });
    child.stdout.pipe(log, { end: false }); child.stderr.pipe(log, { end: false });
    const timer = setTimeout(() => { spawnSync("taskkill", ["/PID", String(child.pid), "/T", "/F"]); }, timeoutMs);
    child.on("close", (code) => { clearTimeout(timer); log.end(); done(code); });
    child.on("error", () => { clearTimeout(timer); log.end(); done(-1); });
  });
}

// A throwaway code-signing certificate for the signed installers, created as a PFX file only (never in a certificate store).
const pfx = join(runDir, "validation-signing.pfx");
const pfxPassword = randomBytes(12).toString("hex");
let pfxReady = false;
async function ensurePfx(): Promise<void> {
  if (pfxReady) return;
  const code = await runLogged("pwsh", ["-NoProfile", "-File", join(appsRoot, "validation", "New-ValidationPfx.ps1"), "-Path", pfx, "-Password", pfxPassword], runDir, join(runDir, "signing.log"), {}, 120_000);
  if (code !== 0 || !existsSync(pfx)) throw new Error(`could not create the signing certificate (see ${join(runDir, "signing.log")})`);
  pfxReady = true;
}

async function buildInstaller(v: FixtureVariant, appDir: string, logPath: string): Promise<void> {
  if (!v.installer || v.installer === "none") return;
  if (v.installer === "signed") await ensurePfx();
  const signing = v.installer === "signed"
    ? ["-p:AppxPackageSigningEnabled=true", `-p:PackageCertificateKeyFile=${pfx}`, `-p:PackageCertificatePassword=${pfxPassword}`]
    : ["-p:AppxPackageSigningEnabled=false"];
  const code = await runLogged("dotnet", ["publish", "FieldNotes.csproj", "-c", "Release", "-r", `win-${hostArch}`, `-p:Platform=${hostArch}`,
    "-p:GenerateAppxPackageOnBuild=true", "-p:AppxBundle=Never", `-p:AppxPackageDir=${join(appDir, "installer")}\\`, ...signing, "-nologo"], appDir, logPath, {}, 30 * 60_000);
  if (code !== 0) throw new Error(`building the ${v.installer} installer failed (see ${logPath})`);
}

const documents = text("powershell.exe", ["-NoProfile", "-Command", "[Environment]::GetFolderPath('MyDocuments')"]);
// The fixture app keeps its notes in Documents\FieldNotes, and each variant starts and ends by deleting that folder.
if (documents && existsSync(join(documents, "FieldNotes"))) {
  console.error(`${join(documents, "FieldNotes")} already exists. validate-checks deletes that folder between fixture runs, so move it somewhere else (or delete it if an earlier validation left it) and run again.`);
  process.exit(2);
}
const resetAppData = () => { if (documents) rmSync(join(documents, "FieldNotes"), { recursive: true, force: true }); };

const rows: ValidationRow[] = [];
const setupFailures: string[] = [];
for (const v of variants) {
  const trialDir = join(runDir, v.id);
  const appDir = join(trialDir, "app");
  const logPath = join(trialDir, "validation-run.log");
  const judged = withJudge && !!v.judgeExpect && Object.keys(v.judgeExpect).length > 0;
  console.log(`\n=== ${v.id} (${v.scenario})${judged ? " with judge" : ""}: ${v.why}`);
  try {
    mkdirSync(trialDir, { recursive: true });
    materializeVariant(spec, join(appsRoot, "validation"), v.id, appDir);
    await buildInstaller(v, appDir, logPath);
    // revalidate reads the scenario and setup from here and writes the scored result over it.
    writeFileSync(join(trialDir, "results.json"), JSON.stringify({ trial: v.id, scenario: v.scenario, condition: "barebones", model: "validation", iteration: 1 }, null, 2));
    resetAppData();
    const childEnv: NodeJS.ProcessEnv = { BENCH_RESULTS_DIR: outRoot, SKIP_VALIDATION: judged ? "" : "1" };
    const code = await runLogged(process.execPath, ["--expose-gc", "--import", "tsx", "src/headless.ts", "--revalidate-run", run, "--revalidate-trial", v.id], appsRoot, logPath, childEnv, 60 * 60_000);
    const resultsPath = join(trialDir, "results.json");
    const results = JSON.parse(readFileSync(resultsPath, "utf-8"));
    if (code !== 0 && !results.metrics) throw new Error(`the harness exited ${code} without scoring (see ${logPath})`);
    const r = compareVariant(v, results, judged);
    rows.push(...r);
    for (const row of r) console.log(`  ${row.ok === null ? "skip" : row.ok ? " ok " : "FAIL"}  ${row.check}: expected ${row.expected}, got ${row.actual}${row.ok === false && row.detail ? ` (${row.detail})` : ""}`);
  } catch (e) {
    const msg = `${v.id}: ${e instanceof Error ? e.message : String(e)}`;
    setupFailures.push(msg);
    console.log(`  FAIL  ${msg}`);
    for (const [k, x] of Object.entries(v.expect)) rows.push({ variant: v.id, check: k, expected: x, actual: "harness error", ok: false, detail: msg });
  } finally {
    resetAppData();
  }
}

const s = summarize(rows);
const commit = text("git", ["-C", appsRoot, "rev-parse", "HEAD"]);
const winapp = text("winapp", ["--version"]).split(/\r?\n/).pop() ?? "";
const header = [
  `# App check validation ${run}`,
  "",
  `Commit ${commit}, winapp ${winapp}, box ${hostname()} (${hostArch}), ${new Date().toISOString()}. Judge: ${withJudge ? process.env.BENCH_JUDGE_MODEL || "config default" : "not run"}.`,
  "",
  s.ok ? `**PASSED.** ${s.validated} expected results matched${s.skipped ? `; ${s.skipped} need --with-judge` : ""}.` : `**FAILED.** ${s.mismatched} of ${s.validated + s.mismatched} expected results did not match${s.skipped ? `; ${s.skipped} need --with-judge` : ""}. A check that passes a broken app or fails the good one can't be used until it's fixed.`,
  "",
];
writeFileSync(join(runDir, "validation-report.md"), `${header.join("\n")}${s.table}\n`);
writeFileSync(join(runDir, "validation-report.json"), JSON.stringify({ run, commit, winapp, box: hostname(), arch: hostArch, withJudge, passed: s.ok, validated: s.validated, mismatched: s.mismatched, skipped: s.skipped, setupFailures, rows }, null, 2));
console.log(`\n${s.table}\n\n${s.ok ? "VALIDATION PASSED" : "VALIDATION FAILED"}: ${s.validated} matched, ${s.mismatched} mismatched, ${s.skipped} need --with-judge.\nReport: ${join(runDir, "validation-report.md")}`);
process.exit(s.ok ? 0 : 1);
