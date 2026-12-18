import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { mkdtempSync, mkdirSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { resolveRepo } from "./repo-cache.js";

// Needs network access to github.com; set BENCH_SKIP_NETWORK=1 to skip.
test("a cache left by a failed clone is rebuilt instead of failing every later trial", { skip: process.env.BENCH_SKIP_NETWORK === "1" }, async () => {
  const root = mkdtempSync(join(tmpdir(), "repo-cache-"));
  const saved = process.env.BENCH_REPO_CACHE;
  process.env.BENCH_REPO_CACHE = root;
  try {
    const sha = "f0b474fed32822d8d43455eb48d97232353c5eae";
    const dir = join(root, `microsoft__winappCli__${sha}`);
    mkdirSync(dir, { recursive: true });
    execFileSync("git", ["init", "--quiet", dir]);
    const r = await resolveRepo({ repo: "microsoft/winappCli", ref: sha });
    assert.equal(r.path, dir);
    assert.equal(r.sha, sha);
  } finally {
    if (saved === undefined) delete process.env.BENCH_REPO_CACHE; else process.env.BENCH_REPO_CACHE = saved;
    rmSync(root, { recursive: true, force: true });
  }
});
