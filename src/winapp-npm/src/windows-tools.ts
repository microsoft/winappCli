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
export function fileExists(file: string): boolean {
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

/** The absolute PATH folders, in order, without empty, relative or current-folder entries. */
function searchDirectories(lookup: ToolLookup): string[] {
  const cwd = absoluteDir(lookup.cwd);
  return (lookup.env.PATH ?? lookup.env.Path ?? '')
    .split(';')
    .map(absoluteDir)
    .filter((dir): dir is string => dir !== null && !(cwd && samePath(dir, cwd)));
}

/**
 * Every existing file named `baseName` plus one of `extensions` in the trusted PATH folders. Within each
 * folder, extensions are tried in the given order, as Windows does with PATHEXT.
 */
export function findAllOnPath(
  baseName: string,
  extensions: string[] = [''],
  lookup: ToolLookup = defaultLookup()
): string[] {
  return searchDirectories(lookup).flatMap((dir) =>
    extensions.map((ext) => path.win32.join(dir, baseName + ext)).filter((file) => lookup.exists(file))
  );
}

/** Finds `fileName` in the absolute PATH folders, skipping empty, relative and current-folder entries. */
export function findOnPath(fileName: string, lookup: ToolLookup = defaultLookup()): string | null {
  return findAllOnPath(fileName, [''], lookup)[0] ?? null;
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

/** Every installed dotnet.exe: the trusted PATH matches in order, then the default Program Files install. */
export function findDotnetCandidates(lookup: ToolLookup = defaultLookup()): string[] {
  const candidates = findAllOnPath('dotnet', ['.exe'], lookup);
  const programFiles = existing(lookup, under(lookup.env.ProgramFiles, 'dotnet', 'dotnet.exe'));
  if (programFiles && !candidates.some((candidate) => samePath(candidate, programFiles))) {
    candidates.push(programFiles);
  }
  return candidates;
}

/** Python launchers on the trusted PATH, including batch launchers such as pyenv-win's python.bat. */
export function findPythonLaunchers(lookup: ToolLookup = defaultLookup()): string[] {
  return ['python', 'python3', 'py'].flatMap((name) => findAllOnPath(name, ['.exe', '.bat', '.cmd'], lookup));
}

export function findCmd(lookup: ToolLookup = defaultLookup()): string | null {
  return existing(lookup, under(lookup.env.SystemRoot ?? lookup.env.windir, 'System32', 'cmd.exe'));
}

export function isBatchFile(file: string): boolean {
  return /\.(bat|cmd)$/i.test(file);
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
