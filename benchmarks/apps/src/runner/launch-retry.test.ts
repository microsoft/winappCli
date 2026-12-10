import assert from "node:assert/strict";
import test from "node:test";
import { agentInstallBlockingLaunch } from "./benchmark.js";

test("finds the package the agent installed that blocks winapp run, as winapp reports it", () => {
  const out = `{\n  "Error": "A package with the same identity ('MarkdownEditor_1.0.0.0_x64__cjf5cx2jw1pbc') is already installed as a non-development-mode package at 'C:\\\\Program Files\\\\WindowsApps\\\\MarkdownEditor_1.0.0.0_x64__cjf5cx2jw1pbc'."\n}`;
  assert.equal(agentInstallBlockingLaunch(out), "MarkdownEditor_1.0.0.0_x64__cjf5cx2jw1pbc");
});

test("leaves other launch failures alone", () => {
  assert.equal(agentInstallBlockingLaunch('{"Error": "Failed to register package: Unknown error (0x80073CF9)"}'), undefined);
});
