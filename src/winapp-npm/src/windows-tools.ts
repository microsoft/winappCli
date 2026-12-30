// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.
//
// Finds the Windows programs the setup checks run (winget, dotnet, PowerShell, vswhere, Python) and
// returns their full paths, so the program that runs never depends on the folder winapp was started from.

import * as fs from 'fs';
import * as path from 'path';

export interface ToolLookup {
  env: NodeJS.ProcessEnv;
  cwd: string;
  exists: (file: string) => boolean;
}

// lstat rather than existsSync: winget.exe in WindowsApps is an app execution alias, which stat can't open.
function fileExists(file: string): boolean {
  try {
    return fs.lstatSync(file, { throwIfNoEntry: false }) !== undefined;
  } catch {
    return false;
  }
}

function defaultLookup(): ToolLookup {
  return { env: process.env, cwd: process.cwd(), exists: fileExists };
}

function absoluteDir(value: string | undefined): string | null {
  const trimmed = value?.trim().replace(/^"|"$/g, '');
  if (!trimmed || !path.win32.isAbsolute(trimmed) || /^[\\/](?![\\/])/.test(trimmed)) {
    return null;
  }
  return path.win32.resolve(trimmed);
}

function samePath(a: string, b: string): boolean {
  const normalize = (p: string) =>
    path.win32
      .resolve(p)
      .replace(/[\\/]+$/, '')
      .toLowerCase();
  return normalize(a) === normalize(b);
}

function existing(lookup: ToolLookup, file: string | null): string | null {
  return file && lookup.exists(file) ? file : null;
}

/** Finds `fileName` in the absolute PATH folders, skipping empty, relative and current-folder entries. */
export function findOnPath(fileName: string, lookup: ToolLookup = defaultLookup()): string | null {
  const cwd = absoluteDir(lookup.cwd);
  for (const entry of (lookup.env.PATH ?? lookup.env.Path ?? '').split(';')) {
    const dir = absoluteDir(entry);
    if (!dir || (cwd && samePath(dir, cwd))) {
      continue;
    }
    const candidate = existing(lookup, path.win32.join(dir, fileName));
    if (candidate) {
      return candidate;
    }
  }
  return null;
}

function under(envValue: string | undefined, ...parts: string[]): string | null {
  const root = absoluteDir(envValue);
  return root ? path.win32.join(root, ...parts) : null;
}

/** winget is installed per user as an app execution alias in WindowsApps. */
export function findWinget(lookup: ToolLookup = defaultLookup()): string | null {
  return (
    existing(lookup, under(lookup.env.LOCALAPPDATA, 'Microsoft', 'WindowsApps', 'winget.exe')) ??
    findOnPath('winget.exe', lookup)
  );
}

export function findDotnet(lookup: ToolLookup = defaultLookup()): string | null {
  return findOnPath('dotnet.exe', lookup) ?? existing(lookup, under(lookup.env.ProgramFiles, 'dotnet', 'dotnet.exe'));
}

export function findPowerShell(lookup: ToolLookup = defaultLookup()): string | null {
  return existing(
    lookup,
    under(lookup.env.SystemRoot ?? lookup.env.windir, 'System32', 'WindowsPowerShell', 'v1.0', 'powershell.exe')
  );
}

export function findVswhere(lookup: ToolLookup = defaultLookup()): string | null {
  return (
    existing(lookup, under(lookup.env['ProgramFiles(x86)'], 'Microsoft Visual Studio', 'Installer', 'vswhere.exe')) ??
    findOnPath('vswhere.exe', lookup)
  );
}
