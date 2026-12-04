import assert from "node:assert/strict";
import test from "node:test";
import { mkdtempSync, rmSync } from "fs";
import { tmpdir } from "os";
import { dirname, join, resolve } from "path";
import { fileURLToPath } from "url";
import { actualStatuses, applyEdits, compareVariant, loadFixtureSpec, materializeVariant, summarize, type FixtureVariant } from "./check-validation.js";
import { collectProjectFiles, evaluateSourceChecks } from "./quality-checks.js";
import { askedOutcomeIds } from "./asked-outcomes.js";
import { loadScenario, resolveScenarioPath } from "./config.js";

const validationDir = resolve(dirname(fileURLToPath(import.meta.url)), "..", "..", "validation");
const spec = loadFixtureSpec(join(validationDir, "fixtures.json"));
const HEADLINE = ["builds", "launches", "q0", "q1", "q5", "v9", "p6"];
const OUTCOMES = ["g4", "g5", "g6", "g7"];
const expectations = (v: FixtureVariant) => ({ ...v.expect, ...(v.judgeExpect ?? {}) });

function withVariant<T>(id: string, fn: (dir: string) => T): T {
  const tmp = mkdtempSync(join(tmpdir(), "check-validation-"));
  try { materializeVariant(spec, validationDir, id, join(tmp, "app")); return fn(join(tmp, "app")); }
  finally { rmSync(tmp, { recursive: true, force: true }); }
}

test("every headline check and asked-for outcome is proven on a good app and failed by a realistic broken one", () => {
  const good = expectations(spec.variants.find((v) => v.id === "good")!);
  for (const c of HEADLINE) {
    assert.equal(good[c], "pass", `the good app must pass ${c}`);
    assert.ok(spec.variants.some((v) => expectations(v)[c] === "fail"), `a broken variant must fail ${c}`);
  }
  for (const c of OUTCOMES) {
    assert.ok(spec.variants.some((v) => expectations(v)[c] === "pass"), `a good variant must pass ${c}`);
    assert.ok(spec.variants.some((v) => expectations(v)[c] === "fail"), `a broken variant must fail ${c}`);
  }
  for (const v of spec.variants) assert.ok(v.why.length > 20, `${v.id} says what realistic mistake it stands for`);
});

test("every variant's scenario exists and asks for the outcome checks the variant expects", () => {
  for (const v of spec.variants) {
    const path = resolveScenarioPath(v.scenario);
    assert.ok(path, `${v.id}: scenario ${v.scenario} not found`);
    const asked = askedOutcomeIds(loadScenario(path)!.config.outcomes).map((id) => id.toLowerCase());
    for (const c of Object.keys(expectations(v)).filter((k) => OUTCOMES.includes(k))) assert.ok(asked.includes(c), `${v.id}: ${v.scenario} doesn't ask for ${c}`);
  }
});

test("every variant's edits apply exactly once to the good app", () => {
  for (const v of spec.variants) withVariant(v.id, () => undefined);
});

test("source-level checks give each variant the result it expects, without building it", () => {
  for (const v of spec.variants) {
    const want = Object.entries(v.expect).filter(([k]) => k === "p6" || k === "v9");
    if (!want.length) continue;
    const checks = withVariant(v.id, (dir) => evaluateSourceChecks(collectProjectFiles(dir)));
    for (const [k, e] of want) assert.equal(checks.find((c) => c.id.toLowerCase() === k)?.status, e, `${v.id} ${k}`);
  }
});

test("the good app is not our template: it passes the headline source checks while failing technique checks", () => {
  const checks = withVariant("good", (dir) => evaluateSourceChecks(collectProjectFiles(dir)));
  const status = (id: string) => checks.find((c) => c.id === id)?.status;
  assert.deepEqual([status("G0"), status("P6"), status("V9")], ["pass", "pass", "pass"]);
  assert.deepEqual([status("V1"), status("V2"), status("Q3")], ["fail", "fail", "fail"]);
});

test("an edit that doesn't apply is an error, never a silent no-op", () => {
  const tmp = mkdtempSync(join(tmpdir(), "check-validation-"));
  try {
    materializeVariant(spec, validationDir, "good", join(tmp, "app"));
    assert.throws(() => applyEdits(join(tmp, "app"), [{ file: "App.xaml.cs", find: "this text is not there", replace: "" }], "x"), /0 times/);
    assert.throws(() => applyEdits(join(tmp, "app"), [{ file: "Nope.cs", find: "a", replace: "b" }], "x"), /doesn't exist/);
  } finally { rmSync(tmp, { recursive: true, force: true }); }
});

const results = (over: any = {}) => ({
  metrics: {
    builds: true, runs: true,
    quality_checks: [
      { id: "Q0", status: "pass" }, { id: "Q1", status: "na", detail: "Could not focus a control" }, { id: "G4", status: "fail", detail: "No installer file" },
    ],
    ...over,
  },
});

test("results.json is read the way the trial file reads it: crashes, dialogs and not-run checks", () => {
  assert.deepEqual(actualStatuses(results()), { builds: "pass", launches: "pass", q0: "pass", q1: "na", g4: "fail" });
  assert.equal(actualStatuses(results({ runs: false })).launches, "fail");
  assert.equal(actualStatuses(results({ builds: false, runs: false })).launches, "not run");
  assert.equal(actualStatuses(results({ quality_checks: [{ id: "L1", status: "fail" }] })).launches, "fail");
});

test("a check that returns n/a on a broken app is a mismatch, a harness error never validates, and the judge is optional", () => {
  const v: FixtureVariant = { id: "q1-x", scenario: "s", why: "w", expect: { q1: "fail", q0: "pass" }, judgeExpect: { q5: "fail" } };
  const rows = compareVariant(v, results(), false);
  assert.deepEqual(rows.map((r) => [r.check, r.actual, r.ok]), [["q1", "na", false], ["q0", "pass", true], ["q5", "needs --with-judge", null]]);
  assert.equal(rows[0].detail, "Could not focus a control");
  const harness = compareVariant(v, { ...results(), harness_error: "Desktop locked" }, true);
  assert.ok(harness.every((r) => r.ok === false && r.actual === "harness error"));
  const s = summarize(rows);
  assert.equal(s.ok, false);
  assert.equal(s.mismatched, 1);
  assert.match(s.table, /\| q1-x \| q1 \| fail \| na \| MISMATCH: Could not focus a control \|/);
  assert.equal(summarize(rows.filter((r) => r.ok !== false)).ok, true);
  assert.equal(summarize([]).ok, false, "nothing validated is not a pass");
});
