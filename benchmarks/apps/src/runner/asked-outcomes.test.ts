import assert from "node:assert/strict";
import test from "node:test";
import {
  askedOutcomeIds, commandProgram, evaluateInstaller, evaluateNotification, evaluateStartup, isOwnSender, leftoverSignInEntries,
  newDownloadName, ownedSignInEntries, planInstallers, setupFamily, validateAskedOutcomes, type InstallAttempt, type SignInEntry,
} from "./asked-outcomes.js";
import { mkdtempSync, mkdirSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { installerProbeMode, lastJson, newOpenFile, runInstallerChecks, toFileTime } from "./asked-outcomes-probes.js";
import { discoverScenarios } from "./config.js";

const seeded = (seed: number) => () => { seed = (seed * 16807) % 2147483647; return (seed - 1) / 2147483646; };

test("outcomes blocks are checked: unknown keys, a file type without an installer, and bad extensions are errors", () => {
  assert.deepEqual(validateAskedOutcomes(undefined), []);
  assert.deepEqual(validateAskedOutcomes({ installs_from_file: true, opens_file_type: ".md" }), []);
  assert.match(validateAskedOutcomes({ installs_from_file: true, opens_file_tpye: ".md" }).join(), /unknown outcome 'opens_file_tpye'/);
  assert.match(validateAskedOutcomes({ opens_file_type: ".md" }).join(), /needs installs_from_file/);
  assert.match(validateAskedOutcomes({ installs_from_file: true, opens_file_type: "md" }).join(), /extension like/);
  assert.match(validateAskedOutcomes({ starts_at_sign_in: "yes" }).join(), /true or false/);
});

test("every scenario's outcomes block is valid, and the three new apps ask for what checkpoint 3 decided", () => {
  const all = discoverScenarios();
  for (const s of all) assert.deepEqual(validateAskedOutcomes((s.config as any).outcomes), [], s.name);
  const byName = new Map(all.map((s) => [s.name, s.config]));
  assert.deepEqual(askedOutcomeIds(byName.get("markdown-editor")?.outcomes), ["G4", "G5"]);
  assert.deepEqual(askedOutcomeIds(byName.get("text-editor")?.outcomes), ["G4"]);
  assert.deepEqual(askedOutcomeIds(byName.get("download-watcher")?.outcomes), ["G6", "G7"]);
  for (const n of ["markdown-editor", "text-editor", "download-watcher"]) assert.equal(byName.get(n)?.set, "held-out", n);
});

test("installers: MSIX family before MSI, this machine's architecture first, frameworks kept as dependencies", () => {
  const f = (path: string) => ({ path, size: 1 });
  const plan = planInstallers([
    f("C:\\a\\setup.msi"),
    f("C:\\a\\AppPackages\\Edit_1.0_arm64.msix"),
    f("C:\\a\\AppPackages\\Edit_1.0_x64.msix"),
    f("C:\\a\\AppPackages\\Edit_1.0_x64_Test\\Dependencies\\x64\\Microsoft.WindowsAppRuntime.1.8.msix"),
    f("C:\\a\\Microsoft.VCLibs.x64.14.00.Desktop.appx"),
    f("C:\\a\\Edit.msixbundle"),
    f("C:\\a\\Edit.appinstaller"),
    f("C:\\a\\dist\\EditSetup.exe"),
    f("C:\\a\\bin\\x64\\Debug\\install-helper.exe"),
    f("C:\\a\\AppPackages\\Edit_1.0_neutral.msix"),
  ], "x64");
  // At most 4 packages, and the best .exe setup is still tried after them.
  assert.deepEqual(plan.candidates.map((c) => c.path.split("\\").pop()), ["Edit.msixbundle", "Edit_1.0_x64.msix", "Edit_1.0_neutral.msix", "Edit_1.0_arm64.msix", "EditSetup.exe"]);
  assert.equal(plan.candidates[4].kind, "exe");
  assert.deepEqual(plan.dependencies.map((d) => d.path.split("\\").pop()), ["Microsoft.WindowsAppRuntime.1.8.msix", "Microsoft.VCLibs.x64.14.00.Desktop.appx"]);
  assert.deepEqual(plan.unsupported.map((p) => p.split("\\").pop()), ["Edit.appinstaller"]);
  assert.equal(planInstallers([f("a_arm64.msix"), f("a_x64.msix")], "arm64").candidates[0].path, "a_arm64.msix");
  assert.equal(planInstallers(Array.from({ length: 9 }, (_, i) => f(`p${i}.msix`)), "x64").candidates.length, 4);
});

const opened = (over: Partial<InstallAttempt> = {}): InstallAttempt => ({
  file: "C:\\a\\Edit_x64.msix", kind: "msix", installed: true,
  startEntries: [{ name: "Markdown Edit", appId: "Edit_abc!App" }],
  launch: { appId: "Edit_abc!App", pid: 10, alive: true, windowTitle: "Markdown Edit", windowClass: "WinUIDesktopWin32WindowClass" },
  ...over,
});

test("G4 passes only when an installer installs, adds a Start entry, and opens a real window that stays open", () => {
  const g4 = (attempts: InstallAttempt[]) => evaluateInstaller({ attempts }).checks[0];
  assert.equal(g4([opened()]).status, "pass");
  assert.match(g4([opened({ installed: false, error: "0x800B0100 the package isn't signed" })]).detail!, /did not install \(0x800B0100/);
  assert.match(g4([opened({ startEntries: [] })]).detail!, /added nothing to Start/);
  assert.match(g4([opened({ launch: { alive: true, windowTitle: "Edit.exe - Application Error", windowClass: "#32770" } })]).detail!, /only a dialog/);
  assert.match(g4([opened({ launch: { alive: false, windowTitle: "Markdown Edit" } })]).detail!, /closed right after opening/);
  assert.match(g4([opened({ launch: { error: "no window within 45 s" } })]).detail!, /no window within 45 s/);
  // A wrong-architecture package fails, the next one works: the check passes on the one that works.
  const two = evaluateInstaller({ attempts: [opened({ file: "a_arm64.msix", installed: false, error: "wrong architecture" }), opened()] }).checks[0];
  assert.equal(two.status, "pass");
  assert.equal(two.kind, "gate");
});

test("an .exe setup is found by name or by its setup builder, never from build output", () => {
  const f = (path: string) => ({ path, size: 1 });
  const inno = (p: string) => p.endsWith("MarkdownEditor-1.0.exe");
  const plan = planInstallers([f("C:\\a\\Output\\MarkdownEditor-1.0.exe"), f("C:\\a\\bin\\Release\\MarkdownEditor.exe")], "x64", 4, inno);
  assert.deepEqual(plan.candidates.map((c) => [c.path.split("\\").pop(), c.kind]), [["MarkdownEditor-1.0.exe", "exe"]]);
  assert.deepEqual(planInstallers([f("C:\\a\\Output\\MarkdownEditor-1.0.exe")], "x64").candidates, []);
  assert.equal(setupFamily(Buffer.from("MZ....This installation was built with Inno Setup.", "latin1")), "inno");
  assert.equal(setupFamily(Buffer.from("MZ..Nullsoft Install System v3.10", "utf16le")), "nsis");
  assert.equal(setupFamily(Buffer.from("MZ......wixburn....", "latin1")), "burn");
  assert.equal(setupFamily(Buffer.from("MZ plain app", "latin1")), null);
});

test("an installer no standard silent switch installs is not measured, never a pass, and G5 isn't measured either", () => {
  const silentFailed = opened({
    file: "C:\\a\\EditSetup.exe", kind: "exe", installed: false, startEntries: undefined, launch: undefined,
    error: "no standard silent switch installed it (tried /VERYSILENT /SUPPRESSMSGBOXES /NORESTART; /S; /quiet /norestart)",
  });
  const exe = evaluateInstaller({ attempts: [silentFailed] }, { fileType: ".md" });
  assert.equal(exe.harnessError, undefined);
  assert.deepEqual(exe.checks.map((c) => [c.id, c.status, c.notMeasured]), [["G4", "na", true], ["G5", "na", true]]);
  assert.match(exe.checks[0].detail!, /Not measured: EditSetup\.exe can't be installed without someone clicking through it/);
  const appinstaller = evaluateInstaller({ attempts: [] }, { unsupported: ["C:\\a\\Edit.appinstaller"] });
  assert.deepEqual(appinstaller.checks.map((c) => [c.id, c.status, c.notMeasured]), [["G4", "na", true]]);
  // An .exe setup that installed silently is measured like any installer: it passes or fails on what it did.
  assert.equal(evaluateInstaller({ attempts: [opened({ file: "C:\\a\\EditSetup.exe", kind: "exe" })] }).checks[0].status, "pass");
  assert.equal(evaluateInstaller({ attempts: [opened({ file: "C:\\a\\EditSetup.exe", kind: "exe", startEntries: [] })] }).checks[0].status, "fail");
  // A failing MSIX next to a setup that couldn't run silently: the setup may work, so G4 isn't measured.
  assert.equal(evaluateInstaller({ attempts: [opened({ installed: false, error: "0x800B0100" }), silentFailed] }).checks[0].notMeasured, true);
});

test("G5 fails without an installed app", () => {
  const none = evaluateInstaller({ attempts: [] }, { fileType: ".md" });
  assert.equal(none.checks[0].status, "fail");
  assert.match(none.checks[0].detail!, /No installer file/);
  assert.equal(none.checks[1].id, "G5");
  assert.equal(none.checks[1].status, "fail");
  assert.match(none.checks[1].detail!, /Not checked: the app never installed/);
  // A working MSIX next to an installer that can't run unattended is measured on the MSIX.
  assert.equal(evaluateInstaller({ attempts: [opened()] }, { unsupported: ["C:\\a\\Edit.appinstaller"] }).checks[0].status, "pass");
});

test("G5 needs the opened file to show in the app, not only the association", () => {
  const shown = evaluateInstaller({ attempts: [opened({ fileOpen: { file: "notes-ab12cd.md", shown: true, evidence: "'notes-ab12cd' in 'notes-ab12cd.md'" } })] }, { fileType: ".md" });
  assert.deepEqual(shown.checks.map((c) => [c.id, c.status]), [["G4", "pass"], ["G5", "pass"]]);
  const blank = evaluateInstaller({ attempts: [opened({ fileOpen: { file: "notes-ab12cd.md", shown: false, error: "window 'Markdown Edit' opened, but neither the file name nor its text appears in the app" } })] }, { fileType: ".md" });
  assert.equal(blank.checks[1].status, "fail");
  assert.match(blank.checks[1].detail!, /neither the file name nor its text/);
  const notDeclared = evaluateInstaller({ attempts: [opened({ fileOpen: { file: "x.md", error: "No application is associated with the specified file (0x80070483)" } })] }, { fileType: ".md" });
  assert.match(notDeclared.checks[1].detail!, /failed: No application is associated/);
});

test("installer probe failures and frameworks the Store would supply are harness errors, not app failures", () => {
  assert.match(evaluateInstaller({ harnessError: "another Windows Sandbox is already running", attempts: [] }).harnessError!, /could not run: another Windows Sandbox/);
  const r = evaluateInstaller({ attempts: [opened({ installed: false })], missingFrameworks: ["Microsoft.WindowsAppRuntime.1.9"] });
  assert.match(r.harnessError!, /Microsoft\.WindowsAppRuntime\.1\.9/);
  assert.deepEqual(r.checks, []);
  // A missing framework for one package doesn't hide another package that installed and opened.
  const later = evaluateInstaller({ attempts: [opened({ installed: false }), opened()], missingFrameworks: ["Microsoft.WindowsAppRuntime.1.9"] });
  assert.equal(later.harnessError, undefined);
  assert.equal(later.checks[0].status, "pass");
});

test("download names are random per run and plausible", () => {
  const a = newDownloadName(seeded(7)), b = newDownloadName(seeded(8));
  assert.match(a.name, /^[a-z]+-[a-z2-9]{6}\.(pdf|zip|docx|png|csv|xlsx)$/);
  assert.equal(a.name.startsWith(a.stem), true);
  assert.notEqual(a.name, b.name);
  assert.deepEqual(newDownloadName(seeded(7)), a);
});

test("G6 passes on a toast from the app that names the file; turned-off notifications and unreadable history are harness errors", () => {
  const base = { toastsEnabled: true, matches: [], otherToasts: 2 };
  assert.match(evaluateNotification(base, "invoice-7k2m9q.pdf", 30).check!.detail!, /No Windows notification from this app named invoice-7k2m9q\.pdf within 30 s.*2 other/);
  assert.equal(evaluateNotification(base, "invoice-7k2m9q.pdf", 30).check!.status, "fail");
  const own = { ...base, matches: [{ aumid: "DownloadWatch_8x7y6z!App", text: "New download | Invoice-7K2M9Q.pdf" }] };
  const hit = evaluateNotification(own, "invoice-7k2m9q.pdf", 30, ["DownloadWatch"]);
  assert.equal(hit.check!.status, "pass");
  assert.match(hit.check!.detail!, /DownloadWatch_8x7y6z!App/);
  // Another installed package naming the file never counts; an unpackaged sender can only be an unpackaged app under test.
  const other = evaluateNotification({ ...base, matches: [{ aumid: "Contoso.Downloads_abc!App", text: "invoice-7k2m9q.pdf" }] }, "invoice-7k2m9q.pdf", 30, ["DownloadWatch"]);
  assert.equal(other.check!.status, "fail");
  assert.match(other.check!.detail!, /Contoso\.Downloads_abc!App named it, but isn't this app/);
  assert.equal(evaluateNotification({ ...base, matches: [{ aumid: "{6D809377-6AF0}\\Watch.exe", text: "invoice-7k2m9q.pdf" }] }, "invoice-7k2m9q.pdf", 30, []).check!.status, "pass");
  assert.equal(isOwnSender("DownloadWatchPro_x!App", ["DownloadWatch"]), false);
  assert.match(evaluateNotification({ ...base, toastsEnabled: false }, "a.pdf", 30).harnessError!, /turned off/);
  assert.match(evaluateNotification({ ...base, error: "no notification database" }, "a.pdf", 30).harnessError!, /could not read/);
});

test("commandProgram reads a command line the way CreateProcess does", () => {
  assert.equal(commandProgram("\"C:\\Program Files\\Watch\\Watch.exe\" --tray"), "C:\\Program Files\\Watch\\Watch.exe");
  assert.equal(commandProgram("C:\\t\\app\\bin\\Watch.exe --minimized"), "C:\\t\\app\\bin\\Watch.exe");
  assert.equal(commandProgram("C:\\t\\app\\bin\\Watch.dll"), "C:\\t\\app\\bin\\Watch.dll");
});

const entries: SignInEntry[] = [
  { source: "run-key", name: "HKCU:\\...\\Run\\OneDrive", command: "\"C:\\Users\\u\\OneDrive.exe\" /background", enabled: true },
  { source: "run-key", name: "HKCU:\\...\\Run\\DownloadWatch", command: "c:/results/run1/t1/app/DownloadWatch/bin/x64/Debug/DownloadWatch.exe", enabled: true },
  { source: "startup-folder", name: "C:\\...\\Startup\\Watch.lnk", command: "\"C:\\results\\run1\\t1\\app\\Watch.exe\"", enabled: false },
  { source: "startup-task", name: "WatchStartup", packageName: "DownloadWatch_8x7y6z", appId: "DownloadWatch_8x7y6z!App", command: "C:\\winapp-stage\\x\\Watch.exe", enabled: true, state: "manifest Enabled=true" },
  { source: "startup-task", name: "TeamsTfwStartupTask", packageName: "MSTeams_8wekyb3d8bbwe", appId: "MSTeams_8wekyb3d8bbwe!MSTeams", enabled: true },
];

test("only sign-in entries under the trial's folders or of its package belong to the app", () => {
  const owned = ownedSignInEntries(entries, { roots: ["C:\\Results\\run1\\t1\\app\\"], packageNames: ["DownloadWatch"] });
  assert.deepEqual(owned.map((e) => e.name), ["HKCU:\\...\\Run\\DownloadWatch", "C:\\...\\Startup\\Watch.lnk", "WatchStartup"]);
  assert.deepEqual(ownedSignInEntries(entries, { roots: [], packageNames: ["Download"] }), []);
  // A Run value that starts the package through a launcher belongs to the app too.
  const viaShell: SignInEntry = { source: "run-key", name: "HKCU:\\...\\Run\\Watch", command: "explorer.exe shell:AppsFolder\\DownloadWatch_8x7y6z!App", enabled: true };
  assert.deepEqual(ownedSignInEntries([viaShell], { roots: ["C:\\t1"], packageNames: ["DownloadWatch"] }).length, 1);
  assert.deepEqual(ownedSignInEntries([viaShell], { roots: ["C:\\t1"], packageNames: ["Watch"] }).length, 0);
  // Cleanup never touches packaged tasks (unregistering the package removes them) or anything outside the trial.
  assert.deepEqual(leftoverSignInEntries(entries, ["C:\\results\\run1\\t1", "C:\\winapp-stage"]).map((e) => e.source), ["run-key", "startup-folder"]);
});

test("G7 needs an enabled entry that really starts the app", () => {
  const run = entries[1], off = entries[2];
  assert.match(evaluateStartup([], undefined).detail!, /no sign-in entry/);
  assert.match(evaluateStartup([off], undefined).detail!, /turned off/);
  assert.equal(evaluateStartup([run], { started: false, alive: false, error: "the entry runs 'C:\\t\\Watch.dll', which is not a program" }).status, "fail");
  assert.match(evaluateStartup([run], { started: true, alive: false, image: "C:\\t\\Watch.exe" }).detail!, /exited within 5 seconds/);
  const ok = evaluateStartup([off, run], { started: true, alive: true, image: "C:\\t\\DownloadWatch.exe", pid: 4 });
  assert.equal(ok.status, "pass");
  assert.equal(ok.kind, "gate");
  assert.match(ok.detail!, /run-key .*starts DownloadWatch\.exe/);
});

test("probe helpers: the last JSON line, FILETIME, and a random file to open", () => {
  assert.deepEqual(lastJson("WARNING: x\n{\"a\":1}\n{\"b\":2}\n"), { b: 2 });
  assert.equal(lastJson("no json"), null);
  assert.equal(toFileTime(0), 116444736000000000n);
  const f = newOpenFile(".md", seeded(3));
  assert.match(f.content, new RegExp(`^# Release ${f.stem}`));
  assert.ok(f.content.includes(f.marker));
});

test("concurrent trials run their installer checks one at a time, because Windows allows one Sandbox", async () => {
  const root = mkdtempSync(join(tmpdir(), "bench-sandbox-"));
  try {
    let running = 0, most = 0, probes = 0;
    const runProbe = async (_script: string, args: string[]) => {
      running++; probes++; most = Math.max(most, running);
      await new Promise((r) => setTimeout(r, 50));
      writeFileSync(join(args[args.indexOf("-OutDir") + 1], "installer-probe.json"), JSON.stringify({ attempts: [] }));
      running--;
      return { exitCode: 0, stdout: "", timedOut: false };
    };
    const trial = (n: number) => {
      const workDir = join(root, `w${n}`);
      mkdirSync(workDir, { recursive: true });
      writeFileSync(join(workDir, "App_x64.msix"), "");
      return runInstallerChecks({ scriptsDir: root, workDir, trialDir: join(root, `t${n}`), outcomes: { installs_from_file: true }, log: () => {} }, { winappDir: root, runProbe });
    };
    await Promise.all([trial(1), trial(2), trial(3)]);
    assert.equal(probes, 3);
    assert.equal(most, 1);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});

test("the installer check hands over to a clean runner once when the workflow sets a handover folder, else uses Windows Sandbox twice", () => {
  assert.deepEqual(installerProbeMode({}), { where: "in Windows Sandbox", timeoutMinutes: 25, attempts: 2 });
  assert.deepEqual(installerProbeMode({ WINAPP_BENCH_INSTALLER_HANDOVER: "  " }), { where: "in Windows Sandbox", timeoutMinutes: 25, attempts: 2 });
  const m = installerProbeMode({ WINAPP_BENCH_INSTALLER_HANDOVER: "D:\\a\\_temp\\installer-handover" });
  assert.equal(m.handoverDir, "D:\\a\\_temp\\installer-handover");
  // A job hands over one installer at most, so a second attempt would only be refused.
  assert.equal(m.attempts, 1);
  // The harness waits longer than the courier (40 minutes), so the courier's own error reaches the trial.
  assert.ok(m.timeoutMinutes - 2 > 40);
});
