// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

/**
 * Hand-maintained public wrapper. A finite duration is required: AbortSignal kills the
 * child on Windows and cannot guarantee MP4 finalization. The generated delegate is private.
 */

import { callWinappCliCapture } from './winapp-cli-utils';
import type { CallWinappCliCaptureOptions, CallWinappCliCaptureResult } from './winapp-cli-utils';
import type { UiRecordOptions as GeneratedUiRecordOptions, WinappResult } from './winapp-commands';
import { assertBoundedRecordDuration } from './record-duration';

/**
 * Stricter version of `UiRecordOptions` where `durationSec` is **required** (not optional).
 * This type is the public surface of `uiRecord`; the generated type has it optional.
 * Survives regeneration because it is defined here in the hand-written guard module.
 */
export type UiRecordOptions = Omit<GeneratedUiRecordOptions, 'durationSec'> & {
  durationSec: number;
  /** Replace an existing recording only after the new take finishes. */
  overwrite?: boolean;
};

type UiRecordArgSpec = {
  property: keyof UiRecordOptions;
  flag: string;
  kind: 'boolean' | 'value';
  /** Forward an explicit empty string, which the CLI treats as a value rather than an absent option. */
  keepEmpty?: true;
};

export const UI_RECORD_ARG_SPECS: readonly UiRecordArgSpec[] = [
  { property: 'app', flag: '--app', kind: 'value' },
  { property: 'audio', flag: '--audio', kind: 'value' },
  { property: 'background', flag: '--background', kind: 'value' },
  { property: 'captureScreen', flag: '--capture-screen', kind: 'boolean' },
  { property: 'className', flag: '--class-name', kind: 'value', keepEmpty: true },
  { property: 'cursor', flag: '--cursor', kind: 'boolean' },
  { property: 'durationSec', flag: '--duration-sec', kind: 'value' },
  { property: 'expectSandbox', flag: '--expect-sandbox', kind: 'value', keepEmpty: true },
  { property: 'fps', flag: '--fps', kind: 'value' },
  { property: 'frames', flag: '--frames', kind: 'boolean' },
  { property: 'json', flag: '--json', kind: 'boolean' },
  { property: 'maxEdge', flag: '--max-edge', kind: 'value' },
  { property: 'noClickHighlight', flag: '--no-click-highlight', kind: 'boolean' },
  { property: 'output', flag: '--output', kind: 'value' },
  { property: 'overwrite', flag: '--overwrite', kind: 'boolean' },
  { property: 'padding', flag: '--padding', kind: 'value' },
  { property: 'on', flag: '--on', kind: 'value' },
  { property: 'root', flag: '--root', kind: 'value', keepEmpty: true },
  { property: 'type', flag: '--type', kind: 'value', keepEmpty: true },
  { property: 'window', flag: '--window', kind: 'value' },
  { property: 'quiet', flag: '--quiet', kind: 'boolean' },
  { property: 'verbose', flag: '--verbose', kind: 'boolean' },
] as const;

/**
 * Builds the CLI argument list for `ui record` from a validated options object.
 * Named options are placed before the positional selector, and the selector is
 * placed after a `--` terminator so option-shaped selectors (e.g. `--capture-screen`)
 * are never misinterpreted as CLI flags.
 *
 * Exported for unit testing — do not use externally.
 * @internal
 */
export function buildUiRecordArgs(options: UiRecordOptions): string[] {
  const args: string[] = ['ui', 'record'];
  for (const spec of UI_RECORD_ARG_SPECS) {
    const value = options[spec.property];
    if (spec.kind === 'boolean') {
      if (value) args.push(spec.flag);
    } else if (value !== undefined && (value !== '' || spec.keepEmpty)) {
      args.push(spec.flag, value.toString());
    }
  }
  // Place the positional selector AFTER '--' so a selector like '--capture-screen' is
  // not misinterpreted as a CLI flag.
  if (options.selector) {
    args.push('--', options.selector);
  }
  return args;
}

/**
 * Record a window or element region to an H.264 MP4.
 *
 * **`durationSec` is required and must be > 0.** Unbounded recording (durationSec == 0) is only
 * supported via the CLI with Ctrl+C or piped stdin. The npm wrapper has no mechanism to stop
 * an unbounded spawn, so passing durationSec == 0 or omitting it will throw a clear error.
 * Set `frames` to write timestamped JPEG evidence beside the MP4.
 *
 * @throws {Error} if `options.durationSec` is not provided or is ≤ 0.
 */
export async function uiRecord(options: UiRecordOptions): Promise<WinappResult> {
  assertBoundedRecordDuration('uiRecord', options);

  const args = buildUiRecordArgs(options);
  const captureOpts: CallWinappCliCaptureOptions = {};
  if (options.cwd) captureOpts.cwd = options.cwd;
  if (options.signal) captureOpts.signal = options.signal;
  if (options.workflowId !== undefined) captureOpts.workflowId = options.workflowId;
  const result = await callWinappCliCapture(args, captureOpts);
  return { exitCode: result.exitCode, stdout: result.stdout, stderr: result.stderr };
}

/**
 * Internal implementation that accepts an injectable capture function — used by tests
 * to verify the full success path without spawning a real process.
 * @internal
 */
export async function _uiRecordWithCapture(
  options: UiRecordOptions,
  capture: (args: string[], opts: CallWinappCliCaptureOptions) => Promise<CallWinappCliCaptureResult>
): Promise<WinappResult> {
  assertBoundedRecordDuration('uiRecord', options);
  const args = buildUiRecordArgs(options);
  const captureOpts: CallWinappCliCaptureOptions = {};
  if (options.cwd) captureOpts.cwd = options.cwd;
  if (options.signal) captureOpts.signal = options.signal;
  if (options.workflowId !== undefined) captureOpts.workflowId = options.workflowId;
  const result = await capture(args, captureOpts);
  return { exitCode: result.exitCode, stdout: result.stdout, stderr: result.stderr };
}
