// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';

import { formatWingetCommand } from '../src/dependency-utils';
import { findDotnet, findOnPath, findWinget, ToolLookup } from '../src/windows-tools';

function lookup(env: NodeJS.ProcessEnv, files: string[], cwd = 'C:\\work'): ToolLookup {
  const present = new Set(files.map((f) => f.toLowerCase()));
  return { env, cwd, exists: (file) => present.has(file.toLowerCase()) };
}

test('findOnPath skips empty, relative and current-folder PATH entries', () => {
  const files = ['C:\\work\\dotnet.exe', 'tools\\dotnet.exe', '.\\dotnet.exe', '\\dotnet.exe', 'C:\\sdk\\dotnet.exe'];
  const env = { PATH: ';  ;.;tools;\\;C:\\Work\\;"C:\\sdk"' };

  assert.equal(findOnPath('dotnet.exe', lookup(env, files)), 'C:\\sdk\\dotnet.exe');
  assert.equal(findOnPath('dotnet.exe', lookup({ PATH: '.;C:\\work' }, files)), null);
});

test('findWinget prefers the WindowsApps alias and falls back to PATH', () => {
  const alias = 'C:\\Users\\me\\AppData\\Local\\Microsoft\\WindowsApps\\winget.exe';
  const env = { LOCALAPPDATA: 'C:\\Users\\me\\AppData\\Local', PATH: 'C:\\work;C:\\other' };

  assert.equal(findWinget(lookup(env, [alias, 'C:\\other\\winget.exe'])), alias);
  assert.equal(findWinget(lookup(env, ['C:\\work\\winget.exe', 'C:\\other\\winget.exe'])), 'C:\\other\\winget.exe');
  assert.equal(findWinget(lookup(env, ['C:\\work\\winget.exe'])), null);
});

test('findDotnet falls back to Program Files when dotnet is not on PATH', () => {
  const env = { PATH: 'C:\\work', ProgramFiles: 'C:\\Program Files' };

  assert.equal(
    findDotnet(lookup(env, ['C:\\work\\dotnet.exe', 'C:\\Program Files\\dotnet\\dotnet.exe'])),
    'C:\\Program Files\\dotnet\\dotnet.exe'
  );
});

test(
  'findOnPath ignores a program in the current folder on a real file system',
  { skip: process.platform !== 'win32' },
  () => {
    const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'winapp-tools-'));
    try {
      fs.writeFileSync(path.join(folder, 'winapp-probe.exe'), '');
      const env = { PATH: `.;${folder}` };

      assert.equal(findOnPath('winapp-probe.exe', { env, cwd: folder, exists: fs.existsSync }), null);
      assert.equal(
        findOnPath('winapp-probe.exe', { env, cwd: os.tmpdir(), exists: fs.existsSync }),
        path.join(folder, 'winapp-probe.exe')
      );
    } finally {
      fs.rmSync(folder, { recursive: true, force: true });
    }
  }
);

test('formatWingetCommand quotes arguments that contain spaces', () => {
  assert.equal(
    formatWingetCommand(['install', '--override', '--add X --passive']),
    'winget install --override "--add X --passive"'
  );
});
