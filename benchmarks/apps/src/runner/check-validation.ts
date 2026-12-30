/**
 * Validation of the app checks against a known-good app and realistic broken ones (benchmarks/apps/validation).
 * Pure parts: reading the fixture spec, applying a variant's edits, reading a revalidated trial's results.json,
 * and comparing it with what the variant expects. src/validate-checks.ts runs it on a box.
 */
import { cpSync, existsSync, readFileSync, rmSync, writeFileSync } from "fs";
import { join } from "path";

export type Expected = "pass" | "fail";
export type Actual = "pass" | "fail" | "na" | "not run";

export interface FixtureEdit { file: string; find?: string; replace?: string; delete?: boolean }

export interface FixtureVariant {
  id: string;
  scenario: string;
  why: string;
  /** Another variant whose edits apply first. */
  base?: string;
  edits?: FixtureEdit[];
  /** Build an MSIX into app\installer before the harness runs (G4, G5). */
  installer?: "signed" | "unsigned" | "none";
  expect: Record<string, Expected>;
  /** Checks only the judge decides (Q5); validated with --with-judge. */
  judgeExpect?: Record<string, Expected>;
}

export interface FixtureSpec { app: string; variants: FixtureVariant[] }

export function loadFixtureSpec(path: string): FixtureSpec {
  const spec = JSON.parse(readFileSync(path, "utf-8")) as FixtureSpec;
  const ids = new Set<string>();
  for (const v of spec.variants) {
    if (ids.has(v.id)) throw new Error(`duplicate variant id ${v.id}`);
    ids.add(v.id);
    if (v.base && !spec.variants.some((b) => b.id === v.base)) throw new Error(`${v.id}: unknown base ${v.base}`);
  }
  return spec;
}

/** All edits for a variant, its base's first. */
export function variantEdits(spec: FixtureSpec, id: string): FixtureEdit[] {
  const v = spec.variants.find((x) => x.id === id);
  if (!v) throw new Error(`unknown variant ${id}`);
  return [...(v.base ? variantEdits(spec, v.base) : []), ...(v.edits ?? [])];
}

const SKIP = new Set(["bin", "obj", ".vs", "installer", "AppPackages"]);

/** Copies the good app (without build output) to `dest` and applies the variant's edits. Throws when an edit doesn't apply. */
export function materializeVariant(spec: FixtureSpec, specDir: string, id: string, dest: string): void {
  rmSync(dest, { recursive: true, force: true });
  const src = join(specDir, spec.app);
  cpSync(src, dest, { recursive: true, filter: (p) => !SKIP.has(p.slice(src.length + 1).split(/[\\/]/)[0]) });
  applyEdits(dest, variantEdits(spec, id), id);
}

/**
 * Applies edits to files under `dir`. Each `find` must occur exactly once. Line endings are normalized to LF first,
 * so the spec works whether git checked the fixture out with CRLF or LF.
 */
export function applyEdits(dir: string, edits: FixtureEdit[], label = ""): void {
  for (const e of edits) {
    const path = join(dir, e.file);
    if (!existsSync(path)) throw new Error(`${label}: ${e.file} doesn't exist`);
    if (e.delete) { rmSync(path); continue; }
    const text = readFileSync(path, "utf-8").replace(/\r\n/g, "\n");
    const find = (e.find ?? "").replace(/\r\n/g, "\n");
    const count = find ? text.split(find).length - 1 : 0;
    if (count !== 1) throw new Error(`${label}: ${e.file} contains the edit's text ${count} times, not once: ${find.slice(0, 80)}`);
    writeFileSync(path, text.replace(find, () => e.replace ?? ""));
  }
}

/** Each check's result in a revalidated trial's results.json. Check ids are lower case. */
export function actualStatuses(results: any): Record<string, Actual> {
  const m = results?.metrics ?? {};
  const out: Record<string, Actual> = {};
  out.builds = m.builds === true ? "pass" : m.builds === false ? "fail" : "not run";
  out.launches = m.builds !== true ? "not run" : m.runs === true ? "pass" : "fail";
  for (const c of Array.isArray(m.quality_checks) ? m.quality_checks : []) {
    const id = String(c.id).toLowerCase();
    if (id === "l1" && c.status === "fail") out.launches = "fail";
    out[id] = c.status === "pass" || c.status === "fail" || c.status === "na" ? c.status : "not run";
  }
  return out;
}

export interface ValidationRow {
  variant: string;
  check: string;
  expected: Expected;
  actual: Actual | "harness error" | "needs --with-judge";
  ok: boolean | null;
  detail?: string;
}

/** One row per expected check. A harness error never counts as validated; judge checks without a judge are skipped (ok null). */
export function compareVariant(v: FixtureVariant, results: any, judged: boolean): ValidationRow[] {
  const actual = actualStatuses(results);
  const harness = results?.harness_error as string | undefined;
  const detailOf = (id: string) => (results?.metrics?.quality_checks ?? []).find((c: any) => String(c.id).toLowerCase() === id)?.detail
    ?? (id === "builds" || id === "launches" ? results?.fail_reason ?? results?.build_errors?.split("\n")[0] : undefined);
  const rows: ValidationRow[] = [];
  const add = (check: string, expected: Expected, isJudge: boolean) => {
    if (isJudge && !judged) { rows.push({ variant: v.id, check, expected, actual: "needs --with-judge", ok: null }); return; }
    if (harness) { rows.push({ variant: v.id, check, expected, actual: "harness error", ok: false, detail: harness }); return; }
    const a = actual[check] ?? "not run";
    rows.push({ variant: v.id, check, expected, actual: a, ok: a === expected, ...(detailOf(check) ? { detail: String(detailOf(check)).slice(0, 200) } : {}) });
  };
  for (const [k, e] of Object.entries(v.expect)) add(k, e, false);
  for (const [k, e] of Object.entries(v.judgeExpect ?? {})) add(k, e, true);
  return rows;
}

export function summarize(rows: ValidationRow[]): { ok: boolean; validated: number; mismatched: number; skipped: number; table: string } {
  const mismatched = rows.filter((r) => r.ok === false).length;
  const skipped = rows.filter((r) => r.ok === null).length;
  const lines = ["| Variant | Check | Expected | Actual | Result |", "| --- | --- | --- | --- | --- |"];
  for (const r of rows) {
    const result = r.ok === null ? "skipped" : r.ok ? "ok" : "MISMATCH";
    lines.push(`| ${r.variant} | ${r.check} | ${r.expected} | ${r.actual} | ${result}${r.ok === false && r.detail ? `: ${r.detail.replace(/\|/g, "/")}` : ""} |`);
  }
  return { ok: mismatched === 0 && rows.some((r) => r.ok === true), validated: rows.filter((r) => r.ok === true).length, mismatched, skipped, table: lines.join("\n") };
}
