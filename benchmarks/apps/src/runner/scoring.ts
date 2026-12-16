/**
 * Benchmark scoring v5 (v2 formula). Requirements the judge never ruled on or could not verify (`not-run`)
 * are excluded, not failed. v3 counted a requirement the judge could not verify as a failure.
 * v4 also runs the same WinUI analyzer on every app in the build Q4 reads (see winui-analyzer.ts).
 * v5 changes the average, not a trial's score: a setup's Score counts the agent's own failures (build
 * failed, app failed, timed out) as 0, and leaves out harness errors and trials with a required check
 * that couldn't be measured. v4 averaged valid trials only; that average is now shown as
 * "Score when it builds and runs" (see scoreOf in aggregate.ts).
 *
 *   score = 0                                  if any gate fails
 *   score = 60·requirements + 30·quality + 10·design/10   otherwise
 *
 * Components that are unavailable (e.g. no applicable quality checks, judge
 * gave no design score, no requirement was scored) are dropped and the remaining
 * weights renormalized to 100, so a trial is never penalized for a check that
 * doesn't apply. Launch-level checks (kind "launch") are reported, not scored.
 */
import type { QualityCheck } from "./quality-checks.js";

export const SCORE_WEIGHTS = { requirements: 60, quality: 30, design: 10 } as const;

export interface ScoreInput {
  builds: boolean;
  runs: boolean;
  checks: QualityCheck[];
  requirements: Array<{ status?: string }>;
  /** 0–10 from the judge, or null/undefined if not given. */
  designScore?: number | null;
}

export interface ScoreBreakdown {
  /** Bumped when the formula or what counts changes, so results from different versions are never silently compared. */
  version: 5;
  score: number;
  gates: { builds: boolean; runs: boolean; failed: string[] };
  /** `scored` = requirements the judge ruled on. Requirements it never ruled on (`notRun`) are not counted as failures. */
  requirements: { passed: number; failed: number; notRun: number; scored: number; total: number; pct: number | null };
  quality: { passed: number; failed: number; na: number; pct: number | null };
  design: number | null;
  /** Points each component contributed to `score` (after renormalization). */
  points: { requirements: number; quality: number; design: number };
  weights: typeof SCORE_WEIGHTS;
}

export const SCORING_VERSION = 5;

export function computeScoreV2(input: ScoreInput): ScoreBreakdown {
  const failedGates = [
    ...(input.builds ? [] : ["builds"]),
    ...(input.runs ? [] : ["runs"]),
    ...input.checks.filter((c) => c.kind === "gate" && c.status === "fail").map((c) => c.id),
  ];

  const reqTotal = input.requirements.length;
  const reqPassed = input.requirements.filter((r) => r.status === "pass").length;
  const reqFailed = input.requirements.filter((r) => r.status === "fail").length;
  const reqScored = reqPassed + reqFailed;
  const reqPct = reqScored > 0 ? reqPassed / reqScored : null;

  const quality = input.checks.filter((c) => c.kind === "quality");
  const qPassed = quality.filter((c) => c.status === "pass").length;
  const qFailed = quality.filter((c) => c.status === "fail").length;
  const qNa = quality.filter((c) => c.status === "na").length;
  const qPct = qPassed + qFailed > 0 ? qPassed / (qPassed + qFailed) : null;

  const design = typeof input.designScore === "number" && Number.isFinite(input.designScore)
    ? Math.min(10, Math.max(0, input.designScore))
    : null;

  let score = 0;
  const points = { requirements: 0, quality: 0, design: 0 };
  if (failedGates.length === 0) {
    const parts: Array<[keyof typeof points, number, number]> = [];
    if (reqPct !== null) parts.push(["requirements", SCORE_WEIGHTS.requirements, reqPct]);
    if (qPct !== null) parts.push(["quality", SCORE_WEIGHTS.quality, qPct]);
    if (design !== null) parts.push(["design", SCORE_WEIGHTS.design, design / 10]);
    const weight = parts.reduce((a, [, w]) => a + w, 0);
    if (weight > 0) {
      for (const [k, w, v] of parts) points[k] = Math.round((1000 * w * v) / weight) / 10;
      score = Math.round((100 * parts.reduce((a, [, w, v]) => a + w * v, 0)) / weight);
    }
  }

  return {
    version: SCORING_VERSION,
    score,
    gates: { builds: input.builds, runs: input.runs, failed: failedGates },
    requirements: { passed: reqPassed, failed: reqFailed, notRun: reqTotal - reqScored, scored: reqScored, total: reqTotal, pct: reqPct },
    quality: { passed: qPassed, failed: qFailed, na: qNa, pct: qPct },
    design,
    points,
    weights: SCORE_WEIGHTS,
  };
}

/** Compact "req:quality:design" string for the dashboard's breakdown column. */
export function formatBreakdown(b: ScoreBreakdown): string {
  const pct = (v: number | null) => (v === null ? "–" : `${Math.round(v * 100)}%`);
  const r = b.requirements;
  const scored = r.scored < r.total ? ` (${r.scored}/${r.total} scored)` : "";
  return `R${pct(r.pct)}${scored} Q${pct(b.quality.pct)} D${b.design ?? "–"}`;
}

/**
 * Why the judge's rulings can't be scored, or undefined when they can. With no rulings the other parts
 * are scaled up to 100, and a skipped required requirement can be neither a pass nor an app failure,
 * so both are our failure (a harness error), not a score.
 */
export function incompleteJudging(
  requirements: Array<{ id: number; status?: string }>,
  requiredIds: readonly number[] = [],
): string | undefined {
  const ruled = requirements.filter((r) => r.status === "pass" || r.status === "fail");
  if (requirements.length && !ruled.length) return "Validation ruled on no requirements";
  const missing = requiredIds.filter((id) => !ruled.some((r) => r.id === id));
  return missing.length ? `Judge did not rule on required requirement ${missing.join(", ")}` : undefined;
}
