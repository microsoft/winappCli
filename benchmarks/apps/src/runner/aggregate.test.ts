import assert from "node:assert/strict";
import test from "node:test";
import type { RunEntry } from "../types.js";
import { aggregateEntries, formatDurationText, pairedScores, parseDurationText, validOfTotal, type ScoredTrial } from "./aggregate.js";

test("session time is averaged, not picked", () => {
  const secs = ["1m 0s", "9m 0s"].map((t) => parseDurationText(t)!);
  assert.equal(formatDurationText(secs.reduce((a, b) => a + b, 0) / secs.length), "5m 0s");
  assert.equal(parseDurationText("1h 2m 3s"), 3723);
  assert.equal(parseDurationText(undefined), undefined);
});

test("Score counts the agent's failures as 0, leaves out harness errors and says how many there were", () => {
  const trial = (i: number, over: Partial<RunEntry>): RunEntry => ({
    id: `t${i}`, scenario: "calc", scenarioPath: "", scenarioConfigName: "calc", condition: `cli-only [${i}/6]`, pluginPath: "",
    model: "m", trialName: `t${i}`, status: "done", currentOutput: "", builds: true, runs: true, ...over,
  });
  const [agg] = aggregateEntries([
    trial(1, { score: 90 }),
    trial(2, { score: 0, failedGate: "G0", runs: false, status: "failed" }),
    trial(3, { score: 0, builds: false, runs: false, status: "failed" }),
    trial(4, { score: 0, runs: false, status: "failed" }),
    trial(5, { score: 0, builds: false, runs: false, status: "timeout" }),
    trial(6, { harnessError: "Validation produced no score", status: "failed" }),
  ]);
  assert.equal(agg.avgScore, 18);
  assert.equal(agg.scoredTrials, 5);
  assert.equal(agg.avgScoreWhenRuns, 45);
  assert.equal(agg.notMeasured, 0);
  assert.equal(validOfTotal(agg), "2 valid of 6 (1 app failed, 1 build failed, 1 timed out, 1 harness error)");
});

const run = (i: number, over: Partial<RunEntry>): RunEntry => ({
  id: `t${i}`, scenario: "calc", scenarioPath: "", scenarioConfigName: "calc", condition: `cli-only [${i}/6]`, pluginPath: "",
  model: "m", trialName: `t${i}`, status: "done", currentOutput: "", builds: true, runs: true, ...over,
});
const buildFailed = { score: 0, builds: false, runs: false, status: "failed" } as const;

test("a setup that builds 2 of 6 at 90 scores below one that builds 6 of 6 at 70", () => {
  const [a] = aggregateEntries([1, 2, 3, 4, 5, 6].map((i) => run(i, i <= 2 ? { score: 90 } : buildFailed)));
  const [b] = aggregateEntries([1, 2, 3, 4, 5, 6].map((i) => run(i, { score: 70 })));
  assert.deepEqual([a.avgScore, a.avgScoreWhenRuns, a.scoredTrials], [30, 90, 6]);
  assert.deepEqual([b.avgScore, b.avgScoreWhenRuns, b.scoredTrials], [70, 70, 6]);
});

test("paired differences count the agent's failures as 0 and need both trials in Score", () => {
  const t = (i: number, outcome: ScoredTrial["outcome"], score?: number, notMeasured?: boolean) => ({ key: `s${i}`, outcome, score, notMeasured });
  const a = [1, 2, 3, 4, 5, 6].map((i) => (i <= 2 ? t(i, "valid", 90) : t(i, "build-failed", 0)));
  const b = [1, 2, 3, 4, 5, 6].map((i) => t(i, "valid", 70));
  const pairs = pairedScores(a, b, (x) => x.key);
  assert.equal(pairs.length, 6);
  assert.equal(pairs.reduce((s, p) => s + p.delta, 0) / pairs.length, 40);

  b[0] = t(1, "harness-error");
  b[1] = t(2, "valid", 70, true);
  assert.deepEqual(pairedScores(a, b, (x) => x.key).map((p) => p.a.key), ["s3", "s4", "s5", "s6"]);
});

test("a trial with a check that couldn't be measured is left out of Score and counted", () => {
  const [agg] = aggregateEntries([
    run(1, { score: 80 }),
    run(2, { score: 20, notMeasured: true }),
    run(3, buildFailed),
    run(4, { harnessError: "Validation produced no score", status: "failed" }),
  ]);
  assert.equal(agg.avgScore, 40);
  assert.equal(agg.avgScoreWhenRuns, 80);
  assert.equal(agg.scoredTrials, 2);
  assert.equal(agg.notMeasured, 1);
});