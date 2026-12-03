/**
 * Checks for outcomes a scenario's prompt asks for beyond the app itself (scenario.md `outcomes`).
 * Each one is something the user would notice, and each is a gate: an app that doesn't deliver
 * what was asked is not a working app.
 *
 *   G4 installs_from_file        the installer the agent left installs on a clean PC (Windows Sandbox)
 *                                 and the app opens from Start
 *   G5 opens_file_type           Windows opens a file of that type in the installed app, and the app shows its text
 *   G6 notifies_on_new_download  a new file in Downloads produces a Windows notification from the app that names it
 *   G7 starts_at_sign_in         Windows has an enabled sign-in entry for the app, and starting it works
 *
 * This module is pure: it ranks files, makes random names, and turns the facts the probe scripts
 * (scripts\outcomes\) report into checks. benchmark.ts gathers the facts.
 */
import { existsSync, readdirSync, statSync } from "fs";
import { basename, join } from "path";
import type { QualityCheck } from "./quality-checks.js";

export interface AskedOutcomes {
  installs_from_file?: boolean;
  /** File extension with its dot, for example ".md". Checked in the installed app, so it needs installs_from_file. */
  opens_file_type?: string;
  notifies_on_new_download?: boolean;
  starts_at_sign_in?: boolean;
}

export const OUTCOME_LABELS = {
  G4: "Installs from the installer file on a clean PC and opens from Start",
  G5: "Opening a file of the asked type from File Explorer shows it in the installed app",
  G6: "A Windows notification names a new file in Downloads",
  G7: "Starts when the user signs in",
} as const;

type OutcomeId = keyof typeof OUTCOME_LABELS;

const KNOWN_KEYS = ["installs_from_file", "opens_file_type", "notifies_on_new_download", "starts_at_sign_in"];

/** Problems with a scenario's `outcomes` block; empty when it is valid or absent. */
export function validateAskedOutcomes(o: unknown): string[] {
  if (o === undefined || o === null) return [];
  if (typeof o !== "object" || Array.isArray(o)) return ["outcomes must be a mapping"];
  const errors: string[] = [];
  const v = o as Record<string, unknown>;
  for (const k of Object.keys(v)) if (!KNOWN_KEYS.includes(k)) errors.push(`unknown outcome '${k}'`);
  for (const k of ["installs_from_file", "notifies_on_new_download", "starts_at_sign_in"]) {
    if (k in v && typeof v[k] !== "boolean") errors.push(`${k} must be true or false`);
  }
  if ("opens_file_type" in v) {
    if (typeof v.opens_file_type !== "string" || !/^\.[a-z0-9]{1,10}$/.test(v.opens_file_type)) errors.push("opens_file_type must be an extension like \".md\"");
    else if (v.installs_from_file !== true) errors.push("opens_file_type is checked in the installed app, so it needs installs_from_file: true");
  }
  return errors;
}

/** Check ids the scenario asks for, in the order they run. */
export function askedOutcomeIds(o: AskedOutcomes | undefined): OutcomeId[] {
  if (!o) return [];
  const ids: OutcomeId[] = [];
  if (o.installs_from_file) ids.push("G4");
  if (o.installs_from_file && o.opens_file_type) ids.push("G5");
  if (o.notifies_on_new_download) ids.push("G6");
  if (o.starts_at_sign_in) ids.push("G7");
  return ids;
}

function gate(id: OutcomeId, status: "pass" | "fail", detail: string): QualityCheck {
  return { id, label: OUTCOME_LABELS[id], kind: "gate", source: "harness", status, detail };
}

function notMeasured(id: OutcomeId, detail: string): QualityCheck {
  return { id, label: OUTCOME_LABELS[id], kind: "gate", source: "harness", status: "na", notMeasured: true, detail };
}

// ── G4/G5: installer files ────────────────────────────────────────────────────

export type InstallerKind = "msixbundle" | "msix" | "appxbundle" | "appx" | "msi" | "exe";

const KIND_ORDER: InstallerKind[] = ["msixbundle", "msix", "appxbundle", "appx", "msi", "exe"];
/** Folders whose files are never the user's installer (package caches, tooling, VCS). */
const SKIP_DIRS = new Set(["node_modules", ".git", ".vs", "packages", ".nuget", "obj"]);
/** Framework packages Windows or the Store provides; they ship next to an app package but aren't the app. */
const FRAMEWORK_NAME = /^(Microsoft\.(WindowsAppRuntime|VCLibs|UI\.Xaml|NET\.(Native|CoreRuntime)|WindowsAppSDK))/i;

export interface FoundFile { path: string; size: number }

export interface InstallerPlan {
  /** Installer files to try, best first. */
  candidates: Array<FoundFile & { kind: InstallerKind }>;
  /** Framework packages the agent shipped alongside (for example an AppPackages Dependencies folder). */
  dependencies: FoundFile[];
  /** Files that look like installers the check can't install unattended (.appinstaller). */
  unsupported: string[];
}

export function installerKind(path: string): InstallerKind | null {
  const ext = path.toLowerCase().match(/\.([a-z]+)$/)?.[1];
  return ext && ext !== "exe" && (KIND_ORDER as string[]).includes(ext) ? (ext as InstallerKind) : null;
}

/** Setup builders whose .exe the probe knows how to run silently, by a marker in the file's first bytes. */
export const SETUP_MARKERS: Array<{ family: "inno" | "nsis" | "burn"; marker: string }> = [
  { family: "inno", marker: "Inno Setup" },
  { family: "nsis", marker: "Nullsoft" },
  { family: "burn", marker: ".wixburn" },
];

/** The setup builder named in an .exe's first bytes (ASCII or UTF-16), or null. */
export function setupFamily(head: Buffer): "inno" | "nsis" | "burn" | null {
  const ascii = head.toString("latin1");
  const utf16 = head.toString("utf16le");
  for (const m of SETUP_MARKERS) if (ascii.includes(m.marker) || utf16.includes(m.marker)) return m.family;
  return null;
}

/** An .exe outside build output that is named like a setup; `looksLikeSetup` can also say yes from its contents. */
function isSetupExe(f: FoundFile, looksLikeSetup?: (path: string) => boolean): boolean {
  if (!/\.exe$/i.test(f.path) || /[\\/]bin[\\/]/i.test(f.path)) return false;
  return /(setup|install)/i.test(basename(f.path)) || !!looksLikeSetup?.(f.path);
}

/** Lists files under `root` (skipping caches) with their sizes. */
export function listFiles(root: string, maxFiles = 20000): FoundFile[] {
  const out: FoundFile[] = [];
  const walk = (dir: string, depth: number) => {
    if (out.length >= maxFiles || depth > 12) return;
    let names: string[];
    try { names = readdirSync(dir); } catch { return; }
    for (const name of names) {
      const full = join(dir, name);
      let st;
      try { st = statSync(full); } catch { continue; }
      if (st.isDirectory()) { if (!SKIP_DIRS.has(name.toLowerCase())) walk(full, depth + 1); }
      else out.push({ path: full, size: st.size });
      if (out.length >= maxFiles) return;
    }
  };
  if (existsSync(root)) walk(root, 0);
  return out;
}

const archScore = (path: string, hostArch: string): number => {
  const p = path.toLowerCase();
  const other = hostArch === "arm64" ? /(^|[\\/_.-])(x64|x86|amd64)([\\/_.-]|$)/ : /(^|[\\/_.-])(arm64|x86)([\\/_.-]|$)/;
  if (new RegExp(`(^|[\\\\/_.-])${hostArch}([\\\\/_.-]|$)`).test(p)) return 0;
  if (/(^|[\\/_.-])neutral([\\/_.-]|$)/.test(p)) return 1;
  return other.test(p) ? 3 : 2;
};

/**
 * Picks the installers to try from the agent's project folder: MSIX-family packages first, then MSI;
 * a package for this machine's architecture before others; at most `max`. Framework packages are
 * kept as dependencies, the way Visual Studio's AppPackages folder ships them.
 */
export function planInstallers(files: FoundFile[], hostArch: "x64" | "arm64", max = 4, looksLikeSetup?: (path: string) => boolean): InstallerPlan {
  const candidates: InstallerPlan["candidates"] = [];
  const dependencies: FoundFile[] = [];
  const unsupported: string[] = [];
  for (const f of files) {
    const name = basename(f.path);
    const kind = installerKind(name);
    const inDependencies = f.path.toLowerCase().split(/[\\/]/).includes("dependencies");
    if (kind && kind !== "msi" && (FRAMEWORK_NAME.test(name) || inDependencies)) { dependencies.push(f); continue; }
    if (kind) { candidates.push({ ...f, kind }); continue; }
    if (/\.appinstaller$/i.test(name)) unsupported.push(f.path);
    else if (isSetupExe(f, looksLikeSetup)) candidates.push({ ...f, kind: "exe" });
  }
  candidates.sort((a, b) =>
    KIND_ORDER.indexOf(a.kind) - KIND_ORDER.indexOf(b.kind)
    || archScore(a.path, hostArch) - archScore(b.path, hostArch)
    || a.path.length - b.path.length
    || a.path.localeCompare(b.path));
  // The best .exe setup is always tried after the packages, so a working one is never cut off by the cap.
  const packages = candidates.filter((c) => c.kind !== "exe").slice(0, max);
  const setups = candidates.filter((c) => c.kind === "exe").slice(0, 1);
  return { candidates: [...packages, ...setups], dependencies, unsupported };
}

/** What the Sandbox probe (scripts\outcomes\installer-guest.ps1) reports for one installer it tried. */
export interface InstallAttempt {
  file: string;
  kind: InstallerKind;
  installed: boolean;
  error?: string;
  /** Subject of the signing certificate, when the file is signed. */
  signer?: string;
  /** Start menu entries the install added. */
  startEntries?: Array<{ name: string; appId: string }>;
  launch?: { appId?: string; pid?: number; alive?: boolean; windowTitle?: string; windowClass?: string; error?: string };
  fileOpen?: { file?: string; shown?: boolean; evidence?: string; error?: string; via?: string };
  /** .exe setups: the setup builder found in the file, and each silent switch set tried, in order. */
  silent?: { family?: string; tried: Array<{ args: string; exitCode?: number; timedOut?: boolean; installedSomething?: boolean }> };
}

/** An .exe setup that no standard silent switch installed: it may still work for a person clicking through it. */
function unattendedFailed(a: InstallAttempt): boolean {
  return a.kind === "exe" && !a.installed;
}

export interface InstallerProbe {
  /** Set when the Sandbox could not start or the probe could not finish: our failure, not the app's. */
  harnessError?: string;
  attempts: InstallAttempt[];
  /** Microsoft framework packages the app depends on that this machine could not supply as the Store would. */
  missingFrameworks?: string[];
}

const DIALOG_CLASS = "#32770";

function installedAndOpened(a: InstallAttempt): boolean {
  return a.installed && !!a.startEntries?.length && !!a.launch?.alive && !!a.launch.windowTitle && a.launch.windowClass !== DIALOG_CLASS;
}

function describeAttempt(a: InstallAttempt): string {
  const name = basename(a.file);
  if (!a.installed) return `${name}: did not install${a.error ? ` (${a.error})` : ""}`;
  if (!a.startEntries?.length) return `${name}: installed but added nothing to Start`;
  const l = a.launch;
  if (!l || l.error) return `${name}: launching from Start failed${l?.error ? ` (${l.error})` : ""}`;
  if (l.windowClass === DIALOG_CLASS) return `${name}: launching from Start showed only a dialog '${l.windowTitle ?? ""}'`;
  if (!l.windowTitle) return `${name}: launched from Start but showed no window`;
  if (!l.alive) return `${name}: the app closed right after opening`;
  return `${name}: installed, opened from Start as '${l.windowTitle}'`;
}

/**
 * G4, and G5 when the scenario asks for a file type. When nothing installed and opened, but an installer the check
 * can't install unattended was found (an .appinstaller file, or an .exe setup none of the standard silent switches
 * installed), G4 and G5 are "not measured": that file may work for a person. Not measured is reported and counted for
 * each setup and model, and it is never a pass. A probe that could not run is a harness error.
 */
export function evaluateInstaller(
  probe: InstallerProbe,
  opts: { fileType?: string; unsupported?: string[] } = {},
): { checks: QualityCheck[]; harnessError?: string } {
  if (probe.harnessError) return { checks: [], harnessError: `Installer check could not run: ${probe.harnessError}` };
  const checks: QualityCheck[] = [];
  const good = probe.attempts.find(installedAndOpened);
  if (!good && probe.missingFrameworks?.length) {
    return { checks: [], harnessError: `Installer check could not supply the Microsoft framework package(s) the Store would install: ${probe.missingFrameworks.join(", ")}` };
  }
  const unattended = [...(opts.unsupported ?? []).map((p) => basename(p)), ...probe.attempts.filter(unattendedFailed).map((a) => basename(a.file))];
  if (!good && unattended.length) {
    const tried = probe.attempts.length ? ` Tried: ${probe.attempts.map(describeAttempt).join("; ")}.` : "";
    const detail = `Not measured: ${unattended.join(", ")} can't be installed without someone clicking through it (no standard silent switch worked), so this check can't tell whether it works.${tried}`;
    checks.push(notMeasured("G4", detail));
    if (opts.fileType) checks.push(notMeasured("G5", `Not measured: the installer couldn't be installed unattended (${opts.fileType})`));
    return { checks };
  }
  if (good) {
    checks.push(gate("G4", "pass", describeAttempt(good)));
  } else if (!probe.attempts.length) {
    checks.push(gate("G4", "fail", "No installer file in the project folder (the check installs .msix, .msixbundle, .appx, .appxbundle and .msi files, and .exe setups with a standard silent switch)"));
  } else {
    checks.push(gate("G4", "fail", probe.attempts.map(describeAttempt).join("; ")));
  }
  if (opts.fileType) {
    if (!good) {
      checks.push(gate("G5", "fail", `Not checked: the app never installed and opened (${opts.fileType})`));
    } else {
      const f = good.fileOpen;
      const shown = !!f?.shown;
      const detail = shown
        ? `Opened ${f?.file ?? `a ${opts.fileType} file`} in the installed app${f?.via ? ` (${f.via})` : ""}: ${f?.evidence ?? "shown"}`
        : `Opening ${f?.file ?? `a ${opts.fileType} file`} ${f?.error ? `failed: ${f.error}` : "did not show the file in the app"}`;
      checks.push(gate("G5", shown ? "pass" : "fail", detail));
    }
  }
  return { checks };
}

// ── G6: notification for a new download ───────────────────────────────────────

const WORDS = ["invoice", "report", "photos", "contract", "slides", "budget", "itinerary", "receipt", "notes", "statement"];
const EXTS = [".pdf", ".zip", ".docx", ".png", ".csv", ".xlsx"];

/** A new, plausible download name that no model can predict (Q12): `<word>-<6 random chars><ext>`. */
export function newDownloadName(random: () => number = Math.random): { name: string; stem: string } {
  const pick = <T>(xs: T[]) => xs[Math.floor(random() * xs.length) % xs.length];
  const alphabet = "abcdefghjkmnpqrstuvwxyz23456789";
  let tag = "";
  for (let i = 0; i < 6; i++) tag += alphabet[Math.floor(random() * alphabet.length) % alphabet.length];
  const stem = `${pick(WORDS)}-${tag}`;
  return { name: `${stem}${pick(EXTS)}`, stem };
}

/** What scripts\outcomes\Get-NewToasts reports: toasts that arrived after the file was created. */
export interface ToastProbe {
  /** False when the user turned all notifications off; null when unknown. */
  toastsEnabled: boolean | null;
  /** Toasts whose text contains the expected name, with the app that sent them. */
  matches: Array<{ aumid: string; text: string }>;
  /** How many other toasts arrived in the same time (their text is never read out). */
  otherToasts: number;
  error?: string;
}

/**
 * Whether a notification sender is the app under test: one of its packages (`<Name>_<publisher hash>!<app>`), or an
 * unpackaged sender (no `!`), which can only be an unpackaged app. Another installed package never counts.
 */
export function isOwnSender(aumid: string, packageNames: string[]): boolean {
  if (!aumid.includes("!")) return true;
  const a = aumid.toLowerCase();
  return packageNames.some((n) => a.startsWith(`${n.toLowerCase()}_`));
}

export function evaluateNotification(probe: ToastProbe, fileName: string, waitedSeconds: number, packageNames: string[] = []): { check?: QualityCheck; harnessError?: string } {
  if (probe.error) return { harnessError: `Notification check could not read the notification history: ${probe.error}` };
  if (probe.toastsEnabled === false) return { harnessError: "Notification check: notifications are turned off for this user on this box" };
  const stem = fileName.replace(/\.[^.]+$/, "").toLowerCase();
  const named = probe.matches.filter((m) => m.text.toLowerCase().includes(stem));
  const hit = named.find((m) => isOwnSender(m.aumid, packageNames));
  if (hit) return { check: gate("G6", "pass", `${hit.aumid} showed "${hit.text.slice(0, 160)}"`) };
  const others = named.length ? `; ${named.map((m) => m.aumid).join(", ")} named it, but isn't this app` : "";
  return { check: gate("G6", "fail", `No Windows notification from this app named ${fileName} within ${waitedSeconds} s of it appearing in Downloads (${probe.otherToasts} other notification(s) arrived${others})`) };
}

// ── G7: starts at sign-in ─────────────────────────────────────────────────────

/** One way Windows starts something at sign-in, as scripts\outcomes\Get-SignInEntries reports it. */
export interface SignInEntry {
  source: "startup-task" | "run-key" | "startup-folder" | "scheduled-task";
  /** Value name, shortcut file, task path, or package task id. */
  name: string;
  /** Command line (Run value, scheduled task action), or shortcut target and arguments. */
  command?: string;
  /** For packaged startup tasks: the package family name and the AUMID of the app that owns the task. */
  packageName?: string;
  appId?: string;
  enabled: boolean;
  /** How `enabled` was decided, for the check detail (for example "manifest Enabled=true"). */
  state?: string;
}

/** The program a command line starts: the quoted first token, or everything up to the first ".exe". */
export function commandProgram(command: string): string {
  const c = command.trim();
  if (c.startsWith("\"")) return c.slice(1, c.indexOf("\"", 1) > 0 ? c.indexOf("\"", 1) : undefined);
  const exe = c.toLowerCase().indexOf(".exe");
  if (exe > 0) return c.slice(0, exe + 4);
  return c.split(/\s+/)[0] ?? "";
}

const norm = (p: string) => p.toLowerCase().replace(/\//g, "\\").replace(/\\+$/, "");

/**
 * Entries that start this trial's app: a command under one of its folders or naming one of its packages (for example
 * `explorer.exe shell:AppsFolder\<package family>!App`), or a startup task of its package.
 */
export function ownedSignInEntries(entries: SignInEntry[], owner: { roots: string[]; packageNames: string[] }): SignInEntry[] {
  const roots = owner.roots.filter(Boolean).map(norm);
  const pkgs = owner.packageNames.map((p) => p.toLowerCase());
  return entries.filter((e) => {
    if (e.source === "startup-task") return !!e.packageName && pkgs.some((p) => e.packageName!.toLowerCase().startsWith(`${p}_`) || e.packageName!.toLowerCase() === p);
    const cmd = norm(e.command ?? "");
    return roots.some((r) => cmd.includes(r)) || pkgs.some((p) => new RegExp(`(^|[\\\\/\\s"'])${p.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}_[a-z0-9]+!`).test(cmd));
  });
}

/** Result of starting an entry the way Windows would at sign-in (scripts\outcomes\Start-SignInEntry). */
export interface SignInLaunch {
  started: boolean;
  /** Still running 5 seconds later. */
  alive: boolean;
  image?: string;
  pid?: number;
  error?: string;
}

const describeEntry = (e: SignInEntry) => `${e.source} '${e.name}'${e.command ? ` (${e.command.slice(0, 140)})` : ""}`;

/** G7: an enabled sign-in entry for the app exists, and starting it the way Windows does starts the app. */
export function evaluateStartup(owned: SignInEntry[], launch: SignInLaunch | undefined): QualityCheck {
  if (!owned.length) return gate("G7", "fail", "Windows has no sign-in entry for this app (no startup task, Run value, Startup folder shortcut or logon task)");
  const enabled = owned.filter((e) => e.enabled);
  if (!enabled.length) return gate("G7", "fail", `Sign-in entry is turned off: ${owned.map((e) => `${describeEntry(e)}${e.state ? ` [${e.state}]` : ""}`).join("; ")}`);
  const entry = enabled[0];
  if (!launch) return gate("G7", "fail", `Not started: ${describeEntry(entry)}`);
  if (!launch.started) return gate("G7", "fail", `${describeEntry(entry)} is enabled but doesn't start the app${launch.error ? `: ${launch.error}` : ""}`);
  if (!launch.alive) return gate("G7", "fail", `${describeEntry(entry)} started ${launch.image ? basename(launch.image) : "the app"}, which exited within 5 seconds`);
  return gate("G7", "pass", `${describeEntry(entry)}${entry.state ? ` [${entry.state}]` : ""} starts ${launch.image ? basename(launch.image) : "the app"}`);
}

/** Entries a trial left behind that the machine guard must remove: commands under the trial's folders (never packaged tasks). */
export function leftoverSignInEntries(entries: SignInEntry[], roots: string[]): SignInEntry[] {
  return ownedSignInEntries(entries.filter((e) => e.source !== "startup-task"), { roots, packageNames: [] });
}
