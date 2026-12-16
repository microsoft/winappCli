// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

import * as assert from 'node:assert/strict';
import { test } from 'node:test';
import { main } from '../src/cli';
import native = require('../src/winapp-cli-utils');

for (const { args, scoped, fail } of [
  { args: ['profiler', 'opaque argument'], scoped: true },
  { args: ['--caller', 'npm', '-q', 'FALSE', '--project-framework=electron', 'profiler'], scoped: true, fail: true },
  { args: ['--caller', 'profiler', 'run'], scoped: false },
  { args: ['run', '.', '--', 'profiler'], scoped: false },
  { args: ['--', 'profiler'], scoped: false },
]) {
  test(`Windows SIGINT disposition during ${args.join(' ')}`, { skip: process.platform !== 'win32' }, async (t) => {
    const argv = process.argv;
    const existing = () => {};
    process.on('SIGINT', existing);
    t.after(() => {
      process.off('SIGINT', existing);
      process.argv = argv;
    });
    process.argv = [...argv.slice(0, 2), ...args];
    const before = process.rawListeners('SIGINT');

    let release!: () => void;
    const pending = new Promise<void>((resolve) => {
      release = resolve;
    });
    const call = t.mock.method(native, 'callWinappCli', async () => {
      await pending;
      if (fail) {
        throw new Error('native call failed');
      }
      return { exitCode: 0 };
    });
    const exit = new Error('intercepted CLI exit');
    t.mock.method(process, 'exit', (code: number) => {
      assert.equal(code, 1);
      throw exit;
    });
    t.mock.method(console, 'error', () => {});

    const run = main();
    try {
      assert.equal(call.mock.callCount(), 1);
      assert.deepEqual(call.mock.calls[0].arguments, [args, { exitOnError: true }]);
      const during = process.rawListeners('SIGINT');
      const added = during.filter((listener) => !before.includes(listener));
      assert.equal(added.length, scoped ? 1 : 0);
      // Dispatch to the wrapper only, not the test runner or any Windows console.
      // Use the raw listener so a one-shot handler would remove itself here.
      for (const listener of added) {
        listener.call(process, 'SIGINT');
      }
      assert.deepEqual(process.rawListeners('SIGINT'), during);
    } finally {
      release();
      if (fail) {
        await assert.rejects(run, (error) => error === exit);
      } else {
        await run;
      }
    }
    assert.deepEqual(process.rawListeners('SIGINT'), before);
  });
}
