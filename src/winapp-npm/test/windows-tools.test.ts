// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

import { test } from 'node:test';
import * as assert from 'node:assert/strict';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';

import { spawnSync } from 'child_process';

import {
  dotnetPathOrderWarning,
  findDotnetWithSdk,
  formatWingetCommand,
  orderDotnetHosts,
  pythonVersionProbe,
} from '../src/dependency-utils';
import {
  findCmd,
  findDotnetCandidates,
  findOnPath,
  findPythonLaunchers,
  findWinget,
  ToolLookup,
} from '../src/windows-tools';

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

test('findDotnetCandidates lists every PATH host, then Program Files, without duplicates', () => {
  const programFiles = 'C:\\Program Files\\dotnet\\dotnet.exe';
  const env = { PATH: 'C:\\work;C:\\x86\\dotnet;C:\\Program Files\\dotnet', ProgramFiles: 'C:\\Program Files' };

  assert.deepEqual(
    findDotnetCandidates(lookup(env, ['C:\\work\\dotnet.exe', 'C:\\x86\\dotnet\\dotnet.exe', programFiles])),
    ['C:\\x86\\dotnet\\dotnet.exe', programFiles]
  );
  assert.deepEqual(
    findDotnetCandidates(lookup({ PATH: 'C:\\work', ProgramFiles: 'C:\\Program Files' }, [programFiles])),
    [programFiles]
  );
});

test('findDotnetWithSdk keeps checking hosts after one without the SDK', () => {
  const sdks: Record<string, string> = {
    'C:\\x86\\dotnet\\dotnet.exe': '',
    'C:\\Program Files\\dotnet\\dotnet.exe':
      '9.0.300 [C:\\Program Files\\dotnet\\sdk]\r\n10.0.101 [C:\\Program Files\\dotnet\\sdk]\r\n',
  };
  const listSdks = (dotnet: string): string => {
    if (dotnet === 'C:\\broken\\dotnet.exe') {
      throw new Error('failed to start');
    }
    return sdks[dotnet];
  };

  assert.equal(
    findDotnetWithSdk('10', ['C:\\broken\\dotnet.exe', ...Object.keys(sdks)], listSdks),
    'C:\\Program Files\\dotnet\\dotnet.exe'
  );
  assert.equal(findDotnetWithSdk('11', Object.keys(sdks), listSdks), null);
  assert.equal(findDotnetWithSdk('10', ['C:\\x86\\dotnet\\dotnet.exe'], listSdks), null);
});

test('orderDotnetHosts checks the terminal dotnet first, so a working host wins over another with the same SDK', () => {
  const dev = 'C:\\dev\\dotnet\\dotnet.exe';
  const x64 = 'C:\\Program Files\\dotnet\\dotnet.exe';
  const sdks: Record<string, string> = { [dev]: '10.0.100 [C:\\dev\\dotnet\\sdk]', [x64]: '10.0.101 [x]' };

  // After a PATH refresh, Program Files comes first, but the terminal still starts C:\dev\dotnet.
  const ordered = orderDotnetHosts(dev, [x64, 'c:\\DEV\\dotnet\\dotnet.exe']);
  assert.deepEqual(ordered, [dev, x64]);
  const sdkHost = findDotnetWithSdk('10', ordered, (dotnet) => sdks[dotnet]);
  assert.equal(sdkHost, dev);
  assert.equal(dotnetPathOrderWarning('10', sdkHost, dev), null);
  assert.deepEqual(orderDotnetHosts(undefined, [x64]), [x64]);
});

test('dotnetPathOrderWarning compares the SDK host with the first dotnet on the terminal PATH', () => {
  const x86 = 'C:\\x86\\dotnet\\dotnet.exe';
  const x64 = 'C:\\Program Files\\dotnet\\dotnet.exe';

  const warning = dotnetPathOrderWarning('10', x64, x86);
  assert.ok(warning);
  assert.match(warning, /C:\\Program Files\\dotnet comes before C:\\x86\\dotnet on PATH/);
  assert.match(warning, /npm run build-csAddon/);
  assert.match(dotnetPathOrderWarning('10', x64, undefined) ?? '', /has no 'dotnet'. Add C:\\Program Files\\dotnet/);
  assert.equal(dotnetPathOrderWarning('10', x64, x64), null);
  assert.equal(dotnetPathOrderWarning('10', x64, 'C:\\PROGRAM FILES\\dotnet\\DOTNET.EXE'), null);
});

test('findPythonLaunchers includes batch launchers from trusted PATH folders only', () => {
  const env = { PATH: 'C:\\work;C:\\pyenv\\shims;C:\\Python313' };
  const files = [
    'C:\\work\\python.bat',
    'C:\\pyenv\\shims\\python.bat',
    'C:\\Python313\\python.exe',
    'C:\\Python313\\py.cmd',
  ];

  assert.deepEqual(findPythonLaunchers(lookup(env, files)), [
    'C:\\pyenv\\shims\\python.bat',
    'C:\\Python313\\python.exe',
    'C:\\Python313\\py.cmd',
  ]);
});

test('pythonVersionProbe runs a batch launcher through System32 cmd.exe with its quoted full path', () => {
  const cmd = 'C:\\Windows\\System32\\cmd.exe';

  assert.deepEqual(pythonVersionProbe('C:\\Python313\\python.exe', cmd), {
    file: 'C:\\Python313\\python.exe',
    args: ['--version'],
    verbatim: false,
  });
  assert.deepEqual(pythonVersionProbe('C:\\Users\\me\\.pyenv\\shims\\python.bat', cmd), {
    file: cmd,
    args: ['/d', '/s', '/c', '""C:\\Users\\me\\.pyenv\\shims\\python.bat" --version"'],
    verbatim: true,
  });
  assert.equal(pythonVersionProbe('C:\\shims\\python.cmd', null), null);
});

test(
  'a batch Python launcher on PATH answers through the cmd.exe probe',
  { skip: process.platform !== 'win32' },
  () => {
    const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'winapp tools '));
    try {
      const launcher = path.join(folder, 'python.bat');
      fs.writeFileSync(launcher, '@echo Python 3.13.1\r\n@exit /b 0\r\n');
      const probe = pythonVersionProbe(launcher, findCmd());
      assert.ok(probe);
      const result = spawnSync(probe.file, probe.args, {
        encoding: 'utf8',
        windowsVerbatimArguments: probe.verbatim,
      });
      assert.equal(result.status, 0, result.stderr);
      assert.match(result.stdout, /Python 3\.13\.1/);
    } finally {
      fs.rmSync(folder, { recursive: true, force: true });
    }
  }
);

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
