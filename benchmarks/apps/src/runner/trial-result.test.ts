import assert from "node:assert/strict";
import test from "node:test";
import { pluginsMislabelRelease, toTrialResult, trialFileName, type TrialResultInput } from "./trial-result.js";

test("a release trial is exported only when its plugins come from the release's product commit", () => {
  const product = "a".repeat(40);
  // Release run: the harness runs from another checkout, so the product commit is what the plugins must match.
  assert.equal(pluginsMislabelRelease("v0.8.0", { sha: product }, product), false);
  assert.equal(pluginsMislabelRelease("v0.8.0", { sha: "b".repeat(40) }, product), true);
  assert.equal(pluginsMislabelRelease("v0.8.0", { sha: product, dirty: true }, product), true);
  // Dev runs and setups without plugins are never held back.
  assert.equal(pluginsMislabelRelease("dev", { sha: "b".repeat(40) }, product), false);
  assert.equal(pluginsMislabelRelease("v0.8.0", undefined, product), false);
});

const base: TrialResultInput = {
  release: "dev",
  commit: "a".repeat(40),
  scenario: "Calc",
  condition: "cli-plus-skills [1/2]",
  model: "claude-sonnet-5.5",
  iteration: 1,
  startedAt: new Date("2026-10-27T18:00:00.123Z"),
  builds: true,
  runs: true,
  checks: [
    { id: "G0-framework", label: "Framework", kind: "gate", source: "harness", status: "pass" },
    { id: "Has-Icon", label: "Icon", kind: "quality", source: "harness", status: "fail" },
    { id: "no-na", label: "n/a", kind: "quality", source: "harness", status: "na" },
  ],
  requirements: [{ id: 1, status: "pass" }, { id: 2, status: "fail", reason: "missing" }],
  designScore: 7,
  judgeModel: "judge-1",
  usage: { tokens: { input: 10, output: 5, cacheRead: 7 }, subAgentTokens: null, nanoAiu: 1500000000, premiumRequests: 1, wallClockMs: 1000 },
};

test("gates are required; quality checks and requirements are improvements", () => {
  const t = toTrialResult(base) as any;
  assert.equal(t.arm, "cli-plus-skills");
  assert.equal(t.scenario, "calc");
  assert.equal(t.startedAt, "2026-10-27T18:00:00Z");
  assert.equal(t.passed, true);
  assert.deepEqual(t.improvements, { met: 1, total: 3 });
  assert.deepEqual(t.checks.map((c: any) => `${c.id}:${c.kind}`), [
    "builds:required", "launches:required", "g0-framework:required", "has-icon:improvement", "requirement-1:improvement", "requirement-2:improvement",
  ]);
  assert.deepEqual(t.judge, { model: "judge-1", designScore: 7 });
});

test("a failed gate fails the trial; a failed improvement does not", () => {
  assert.equal((toTrialResult({ ...base, builds: false }) as any).passed, false);
  assert.equal((toTrialResult(base) as any).passed, true);
});

test("outcome says why a trial did not produce a working app", () => {
  assert.equal((toTrialResult(base) as any).outcome, "valid");
  assert.equal((toTrialResult({ ...base, runs: false }) as any).outcome, "app-failed");
  assert.equal((toTrialResult({ ...base, builds: false, runs: false }) as any).outcome, "build-failed");
});

test("a failed gate is a valid failing trial, not an unlaunched app", () => {
  const gateFail = { ...base, runs: false, checks: [{ id: "G0-framework", label: "Framework", kind: "gate" as const, source: "harness" as const, status: "fail" as const }] };
  const t = toTrialResult(gateFail) as any;
  assert.equal(t.outcome, "valid");
  assert.equal(t.passed, false);
  assert.equal(t.checks.some((c: any) => c.id === "launches"), false);
});

test("an asked-for outcome that fails after the app launched (no working installer) fails the trial", () => {
  const g4 = { id: "G4", label: "Installs", kind: "gate" as const, source: "harness" as const, status: "fail" as const, detail: "No installer file in the project folder" };
  const t = toTrialResult({ ...base, checks: [...base.checks, g4] }) as any;
  assert.equal(t.outcome, "valid");
  assert.equal(t.passed, false);
  assert.deepEqual(t.checks.filter((c: any) => c.kind === "required").map((c: any) => `${c.id}:${c.passed}`), ["builds:true", "launches:true", "g0-framework:true", "g4:false"]);
});

test("only an error dialog is app-failed; a failed build gate is the agent's work failing and stays valid", () => {
  const dialog = toTrialResult({
    ...base,
    runs: false,
    checks: [...base.checks, { id: "L1", label: "Launch", kind: "gate", source: "harness", status: "fail", detail: "Only a dialog window: 'TaskManager'" }],
  }) as any;
  assert.equal(dialog.outcome, "app-failed");
  assert.equal(dialog.passed, false);
  assert.equal(dialog.launchLevel, 0);

  const wrongFramework = toTrialResult({
    ...base,
    runs: false,
    checks: [{ id: "G0-framework", label: "Framework", kind: "gate", source: "harness", status: "fail" }],
  }) as any;
  assert.equal(wrongFramework.outcome, "valid");
  assert.equal(wrongFramework.passed, false);
});

test("a scenario can mark a requirement as required", () => {
  const t = toTrialResult({ ...base, requiredRequirements: [2] }) as any;
  assert.equal(t.passed, false);
});

test("a required requirement that was never judged fails the trial", () => {
  const t = toTrialResult({ ...base, requirements: [], requiredRequirements: [2] }) as any;
  assert.equal(t.passed, false);
  const c = t.checks.find((x: any) => x.id === "requirement-2");
  assert.equal(c.kind, "required");
  assert.equal(c.detail, "not checked");
});

test("a required requirement the judge did not rule on is a harness error, not a pass", () => {
  const t = toTrialResult({ ...base, requirements: [{ id: 1, status: "pass" }, { id: 2, status: "not-run" as any }], requiredRequirements: [2] }) as any;
  assert.equal(t.outcome, "harness-error");
  assert.equal(t.passed, false);
  assert.match(t.error, /requirement 2/);
});

test("agent setups that are not one of the three arms are skipped", () => {
  assert.equal(toTrialResult({ ...base, condition: "published" }), null);
});

test("a ref suffix such as @main does not change the arm", () => {
  assert.equal(toTrialResult({ ...base, condition: "cli-plus-skills@main" })?.arm, "cli-plus-skills");
  assert.equal(toTrialResult({ ...base, condition: "published@main" }), null);
});

test("winapp version is recorded when known", () => {
  assert.equal((toTrialResult({ ...base, winappVersion: "0.7.1+91945557" }) as any).winappVersion, "0.7.1+91945557");
  assert.equal("winappVersion" in (toTrialResult(base) as any), false);
});

test("the plugins commit is recorded for arms that load plugins", () => {
  const sha = "b".repeat(40);
  assert.equal((toTrialResult({ ...base, pluginsCommit: sha }) as any).pluginsCommit, sha);
  assert.equal("pluginsCommit" in (toTrialResult(base) as any), false);
  assert.equal("pluginsCommit" in (toTrialResult({ ...base, condition: "barebones", pluginsCommit: sha }) as any), false);
  assert.equal("pluginsCommit" in (toTrialResult({ ...base, pluginsCommit: "main" }) as any), false);
});

test("file name follows the benchmark-data layout", () => {
  const t = toTrialResult(base) as any;
  assert.equal(trialFileName(t), "calc__cli-plus-skills__claude-sonnet-5.5__1.json");
});

test("harness errors and timeouts are not reported as app failures", () => {
  const h = toTrialResult({ ...base, harnessError: "judge timed out" }) as any;
  assert.equal(h.outcome, "harness-error");
  assert.equal(h.passed, false);
  assert.equal(h.error, "judge timed out");
  assert.equal((toTrialResult({ ...base, timedOut: true }) as any).outcome, "timed-out");
});

test("requirements the judge did not rule on are listed, not failed", () => {
  const t = toTrialResult({ ...base, requirements: [{ id: 1, status: "pass" }, { id: 2, status: "not-run" as any }] }) as any;
  assert.deepEqual(t.requirementsNotRun, [2]);
  assert.equal(t.checks.some((c: any) => c.id === "requirement-2"), false);
  assert.equal(t.scoringVersion, 4);
});

test("launch level counts how far the app got", () => {
  const mk = (ids: Record<string, string>) => (toTrialResult({
    ...base,
    checks: [...base.checks, ...Object.entries(ids).map(([id, status]) => ({ id, label: id, kind: "launch", source: "harness", status }))] as any,
  }) as any).launchLevel;
  assert.equal(mk({ L2: "fail" }), 1);
  assert.equal(mk({ L2: "pass" }), 2);
  assert.equal(mk({ L2: "pass", L3: "pass" }), 3);
  assert.equal((toTrialResult({ ...base, runs: false }) as any).launchLevel, 0);
});

test("launch level is left out when level 2 was not measured", () => {
  const mk = (ids: Record<string, string>) => toTrialResult({
    ...base,
    checks: [...base.checks, ...Object.entries(ids).map(([id, status]) => ({ id, label: id, kind: "launch", source: "harness", status }))] as any,
  }) as any;
  assert.equal("launchLevel" in mk({ L2: "na" }), false);
  assert.equal("launchLevel" in mk({}), false);
});

test("a gate that couldn't be measured is a required check that didn't pass, marked notMeasured", () => {
  const t = toTrialResult({
    ...base,
    checks: [...base.checks, { id: "G4", label: "G4", kind: "gate", source: "harness", status: "na", notMeasured: true, detail: "Not measured: Setup.exe" }],
  }) as any;
  const g4 = t.checks.find((c: any) => c.id === "g4");
  assert.deepEqual([g4.kind, g4.passed, g4.notMeasured], ["required", false, true]);
  assert.equal(t.outcome, "valid");
  assert.equal(t.passed, false);
  // Any other "na" check is still left out.
  const other = toTrialResult({ ...base, checks: [...base.checks, { id: "G4", label: "G4", kind: "gate", source: "harness", status: "na" }] }) as any;
  assert.equal(other.checks.some((c: any) => c.id === "g4"), false);
});

test("targetSkill follows set when the scenario names one", () => {
  const t = toTrialResult({ ...base, targetSkill: "winui-wpf-migration" }) as any;
  assert.equal(t.targetSkill, "winui-wpf-migration");
  const keys = Object.keys(t);
  assert.equal(keys[keys.indexOf("set") + 1], "targetSkill");
  assert.equal("targetSkill" in (toTrialResult(base) as any), false);
});