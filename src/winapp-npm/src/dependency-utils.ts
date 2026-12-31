import * as path from 'path';
import { execFile, execFileSync, spawn } from 'child_process';
import { buildWindowsCmdLine } from './jsbindings/runtime-installer';
import {
  fileExists,
  findAllOnPath,
  findCmd,
  findDotnetCandidates,
  findPowerShell,
  findPythonLaunchers,
  findVswhere,
  findWinget,
  isBatchFile,
} from './windows-tools';

// The PATH of the terminal that started this process, saved before refreshPath() changes it. Commands the
// user runs later in that terminal, such as `npm run build-csAddon`, still see this PATH.
const terminalPath = process.env.PATH;

/**
 * Refresh the PATH environment variable from the system
 * This ensures we can detect newly installed tools without restarting the terminal
 */
function refreshPath(): void {
  try {
    // On Windows, refresh PATH from registry
    if (process.platform === 'win32') {
      // Try to get the updated PATH from the system
      // We'll do this synchronously since it's quick
      try {
        const powershell = findPowerShell();
        if (!powershell) {
          return;
        }
        const readPath = (scope: string): string =>
          execFileSync(
            powershell,
            ['-NoProfile', '-Command', `[Environment]::GetEnvironmentVariable('Path', '${scope}')`],
            { encoding: 'utf8', stdio: 'pipe' }
          ).trim();
        const machinePath = readPath('Machine');
        const userPath = readPath('User');

        // Combine and update process.env.PATH
        if (machinePath || userPath) {
          process.env.PATH = [machinePath, userPath, process.env.PATH].filter(Boolean).join(path.delimiter);
        }
      } catch {
        // If PowerShell fails, silently continue with existing PATH
      }
    }
  } catch {
    // Silently fail - we'll just use the existing PATH
  }
}

/**
 * The first of the given dotnet hosts that lists an SDK of the requested major version. Hosts are tried
 * in order, so a runtime-only host earlier on PATH doesn't hide an SDK installed elsewhere.
 * @param version - Major version of the .NET SDK to check for
 * @param candidates - dotnet.exe paths to try, in order
 * @param listSdks - Returns the `dotnet --list-sdks` output of a host; throws if it can't run
 * @returns The host that has the SDK, or null if none does
 */
export function findDotnetWithSdk(
  version: string,
  candidates: string[],
  listSdks: (dotnet: string) => string
): string | null {
  return (
    candidates.find((dotnet) => {
      try {
        return listSdks(dotnet)
          .split('\n')
          .some((line) => line.trim().startsWith(`${version}.0`));
      } catch {
        return false;
      }
    }) ?? null
  );
}

/**
 * The message to show when the SDK is in a different dotnet host than the first one on the terminal's PATH,
 * which is the host `npm run build-csAddon` uses. Returns null when they are the same.
 * @param terminalDotnet - The first dotnet.exe on the terminal's PATH, or undefined if it has none
 */
export function dotnetPathOrderWarning(
  version: string,
  sdkHost: string,
  terminalDotnet: string | undefined
): string | null {
  const sdkDir = path.win32.dirname(sdkHost);
  if (!terminalDotnet) {
    return (
      `⚠️  The .NET ${version} SDK is in ${sdkDir}, but this terminal's PATH has no 'dotnet'. ` +
      `Add ${sdkDir} to PATH and open a new terminal, so 'npm run build-csAddon' finds it.`
    );
  }
  if (path.win32.resolve(terminalDotnet).toLowerCase() === path.win32.resolve(sdkHost).toLowerCase()) {
    return null;
  }
  return (
    `⚠️  The .NET ${version} SDK is in ${sdkDir}, but 'dotnet' in this terminal starts ${terminalDotnet}. ` +
    `Make sure ${sdkDir} comes before ${path.win32.dirname(terminalDotnet)} on PATH and open a new terminal, ` +
    `so 'npm run build-csAddon' uses that SDK.`
  );
}

/**
 * The order to check dotnet hosts in: the terminal's own dotnet first, so a host that already works for
 * `npm run build-csAddon` is chosen over another one with the same SDK, then the rest without duplicates.
 */
export function orderDotnetHosts(terminalDotnet: string | undefined, candidates: string[]): string[] {
  const ordered = terminalDotnet ? [terminalDotnet, ...candidates] : [...candidates];
  return ordered.filter(
    (host, index) => ordered.findIndex((other) => other.toLowerCase() === host.toLowerCase()) === index
  );
}

/**
 * Checks if dotnet SDK is installed and available
 * @param version - Version of the .NET SDK to check for
 * @param verbose - Enable verbose logging
 */
async function checkDotnetSdk(version: string, verbose: boolean): Promise<boolean> {
  const terminalDotnet = findAllOnPath('dotnet', ['.exe'], {
    env: { PATH: terminalPath },
    cwd: process.cwd(),
    exists: fileExists,
  })[0];

  // Refresh PATH to pick up any newly installed tools
  refreshPath();

  const candidates = orderDotnetHosts(terminalDotnet, findDotnetCandidates());
  const sdkHost = findDotnetWithSdk(version, candidates, (dotnet) =>
    execFileSync(dotnet, ['--list-sdks'], {
      encoding: 'utf8',
      stdio: verbose ? ['pipe', 'pipe', 'inherit'] : 'pipe',
    })
  );
  if (!sdkHost) {
    return false;
  }

  const warning = dotnetPathOrderWarning(version, sdkHost, terminalDotnet);
  if (warning) {
    console.warn(warning);
  }
  return true;
}

/**
 * Get the winget arguments for installing .NET SDK
 * @param version - Version of the .NET SDK to install
 * @returns The winget arguments
 */
function getDotnetSdkWingetArgs(version: string): string[] {
  return ['install', '--id', `Microsoft.DotNet.SDK.${version}`, '--source', 'winget'];
}

/**
 * Formats winget arguments as the command a user would type
 * @param args - The winget arguments
 * @returns The winget command line
 */
export function formatWingetCommand(args: string[]): string {
  return ['winget', ...args.map((arg) => (arg.includes(' ') ? `"${arg}"` : arg))].join(' ');
}

/**
 * Run winget by its full path, without a shell
 * @param args - The winget arguments
 * @returns true if successful, false otherwise
 */
function runWinget(args: string[]): Promise<boolean> {
  return new Promise((resolve) => {
    const wingetPath = findWinget();
    if (!wingetPath) {
      console.error('winget was not found. Install App Installer from the Microsoft Store.');
      resolve(false);
      return;
    }

    const winget = spawn(wingetPath, args, { stdio: 'inherit' });

    winget.on('close', (code) => {
      resolve(code === 0);
    });

    winget.on('error', (err) => {
      console.error(`Error running winget: ${err.message}`);
      resolve(false);
    });
  });
}

/**
 * Install .NET SDK using winget
 * @param version - Version of the .NET SDK to install
 * @returns true if successful, false otherwise
 */
function installDotnetSdk(version: string): Promise<boolean> {
  return runWinget(getDotnetSdkWingetArgs(version));
}

/**
 * Check for .NET SDK and offer to install if missing
 * @param version - Version of the .NET SDK to check for (default: "10")
 * @param verbose - Enable verbose logging
 * @returns true if something was installed, false otherwise
 */
export async function checkAndInstallDotnetSdk(version: string = '10', verbose: boolean = false): Promise<boolean> {
  const hasDotnetSdk = await checkDotnetSdk(version, verbose);
  const dotnetDownloadUrl = `https://dotnet.microsoft.com/download/dotnet/${version}.0`;

  if (!hasDotnetSdk) {
    // Check if we're in an interactive terminal
    if (process.stdin.isTTY) {
      const readline = await import('readline');
      const rl = readline.createInterface({
        input: process.stdin,
        output: process.stdout,
      });

      return new Promise((resolve) => {
        rl.question(
          `❓ .NET ${version} SDK is not installed - install Microsoft.DotNet.SDK.${version} with winget (user interaction may be required)? (y/N): `,
          async (answer) => {
            rl.close();

            if (answer.toLowerCase() === 'y') {
              console.log('');
              console.log(`Installing with \`${formatWingetCommand(getDotnetSdkWingetArgs(version))}\``);
              const success = await installDotnetSdk(version);

              if (!success) {
                console.error(`❌ Failed to install .NET ${version} SDK.`);
                console.error(`   Please install it manually from: ${dotnetDownloadUrl}`);
                process.exit(1);
              } else {
                console.log(`✅ .NET ${version} SDK installed successfully!`);
                console.log('');
              }
              resolve(true);
            } else {
              console.error(`You can install it from: ${dotnetDownloadUrl}`);
              process.exit(1);
            }
            resolve(false);
          }
        );
      });
    } else {
      console.error(`❌ .NET ${version} SDK is not installed - you can install it from: ${dotnetDownloadUrl}`);
      process.exit(1);
    }
  }
  return false;
}

/**
 * Check if required Visual Studio Tools are installed
 * @returns true if required Visual Studio Tools are found, false otherwise
 */
function checkVisualStudioTools(): boolean {
  // Refresh PATH to pick up any newly installed tools
  refreshPath();

  try {
    // vswhere ships with the Visual Studio Installer under Program Files (x86).
    const vswhereCmd = findVswhere();
    if (!vswhereCmd) {
      return false;
    }

    try {
      // Use vswhere to find Visual Studio 2022, 2026, or later with BuildTools
      const output = execFileSync(
        vswhereCmd,
        [
          '-products',
          '*',
          '-requires',
          'Microsoft.VisualStudio.Workload.NativeDesktop',
          '-property',
          'installationPath',
        ],
        {
          encoding: 'utf8',
          stdio: 'pipe',
        }
      ).trim();

      // If we got any output, VS with the required workload is installed
      if (output && output.length > 0) {
        return true;
      }
    } catch {
      // vswhere not found or query failed, fall back to cl.exe check
    }
  } catch {
    return false;
  }
  return false;
}

/**
 * Get the winget arguments for installing Visual Studio Tools
 * @returns The winget arguments
 */
function getVisualStudioWingetArgs(): string[] {
  const components = ['Microsoft.VisualStudio.Workload.NativeDesktop'];

  const addFlags = components.map((c) => `--add ${c}`).join(' ');
  return [
    'install',
    '--id',
    'Microsoft.VisualStudio.Community',
    '--source',
    'winget',
    '--force',
    '--override',
    `${addFlags} --passive --includeRecommended --wait`,
  ];
}

/**
 * Install Visual Studio Tools using winget
 * @returns true if successful, false otherwise
 */
function installVisualStudio(): Promise<boolean> {
  return runWinget(getVisualStudioWingetArgs());
}

/**
 * Check for Visual Studio Tools and offer to install if missing
 * @param _verbose - Enable verbose logging (reserved for future use)
 * @returns true if something was installed, false otherwise
 */
export async function checkAndInstallVisualStudio(_verbose: boolean = false): Promise<boolean> {
  const hasVisualStudioTools = checkVisualStudioTools();
  const vsDownloadUrl = 'https://aka.ms/vs/download';

  if (!hasVisualStudioTools) {
    // Check if we're in an interactive terminal
    if (process.stdin.isTTY) {
      const readline = await import('readline');
      const rl = readline.createInterface({
        input: process.stdin,
        output: process.stdout,
      });

      return new Promise((resolve) => {
        rl.question(
          '❓ Visual Studio with the Native Desktop workload is not installed - install Microsoft.VisualStudio.Community with winget (user interaction may be required)? (y/N): ',
          async (answer) => {
            rl.close();

            if (answer.toLowerCase() === 'y') {
              console.log('');
              console.log(`Installing with \`${formatWingetCommand(getVisualStudioWingetArgs())}\``);
              const success = await installVisualStudio();

              if (!success) {
                console.error('❌ Failed to install Visual Studio with the Native Desktop workload.');
                console.error(`   Please install it manually from: ${vsDownloadUrl}`);
                process.exit(1);
              } else {
                console.log('✅ Visual Studio with the Native Desktop workload installed successfully!');
                console.log('');
              }
              resolve(true);
            } else {
              console.error(`You can install it from: ${vsDownloadUrl}`);
              process.exit(1);
            }
            resolve(false);
          }
        );
      });
    } else {
      console.error(
        `❌ Visual Studio with the Native Desktop workload is not installed - you can install it from: ${vsDownloadUrl}`
      );
      process.exit(1);
    }
  }
  return false;
}

/**
 * The command that asks a Python launcher for its version. A .bat or .cmd launcher runs through
 * System32's cmd.exe with its full, quoted path; anything else runs directly.
 * @returns The program, its arguments and whether they're passed verbatim, or null if cmd.exe is missing
 */
export function pythonVersionProbe(
  launcher: string,
  cmdPath: string | null
): { file: string; args: string[]; verbatim: boolean } | null {
  if (!isBatchFile(launcher)) {
    return { file: launcher, args: ['--version'], verbatim: false };
  }
  return cmdPath
    ? { file: cmdPath, args: ['/d', '/s', '/c', buildWindowsCmdLine(launcher, ['--version'])], verbatim: true }
    : null;
}

/**
 * Check if Python is installed and available
 * @returns true if Python is found, false otherwise
 */
async function checkPython(): Promise<boolean> {
  // Refresh PATH to pick up any newly installed tools
  refreshPath();

  const cmdPath = findCmd();
  const probes = findPythonLaunchers()
    .map((launcher) => pythonVersionProbe(launcher, cmdPath))
    .filter((probe) => probe !== null);

  return new Promise((resolve) => {
    let index = 0;

    function tryNext(): void {
      if (index >= probes.length) {
        return resolve(false);
      }

      const { file, args, verbatim } = probes[index];
      execFile(file, args, { windowsHide: true, windowsVerbatimArguments: verbatim }, (err) => {
        if (!err) {
          return resolve(true);
        }
        index++;
        tryNext();
      });
    }

    tryNext();
  });
}

/**
 * Get the winget arguments for installing Python
 * @returns The winget arguments
 */
function getPythonWingetArgs(): string[] {
  return ['install', '--id', 'Python.PythonInstallManager', '--source', 'winget'];
}

/**
 * Install Python using winget
 * @returns true if successful, false otherwise
 */
function installPython(): Promise<boolean> {
  return runWinget(getPythonWingetArgs());
}

/**
 * Check for Python and offer to install if missing
 * @param _verbose - Enable verbose logging (reserved for future use)
 * @returns true if something was installed, false otherwise
 */
export async function checkAndInstallPython(_verbose: boolean = false): Promise<boolean> {
  const hasPython = await checkPython();
  if (!hasPython) {
    // Check if we're in an interactive terminal
    if (process.stdin.isTTY) {
      const readline = await import('readline');
      const rl = readline.createInterface({
        input: process.stdin,
        output: process.stdout,
      });

      return new Promise((resolve) => {
        rl.question(
          '❓ Python is not installed - install Python.PythonInstallManager with winget (user interaction may be required)? (y/N): ',
          async (answer) => {
            rl.close();

            if (answer.toLowerCase() === 'y') {
              console.log('');
              console.log(`Installing with \`${formatWingetCommand(getPythonWingetArgs())}\``);
              const success = await installPython();

              if (!success) {
                console.error('❌ Failed to install Python.');
                console.error('   Please install it manually from: https://www.python.org/downloads/');
                process.exit(1);
              } else {
                console.log('✅ Python installed successfully!');
                console.log('');
              }
              resolve(true);
            } else {
              console.error('You can install it from: https://www.python.org/downloads/');
              process.exit(1);
            }
            resolve(false);
          }
        );
      });
    } else {
      console.error('❌ Python is not installed - you can install it from: https://www.python.org/downloads/');
      process.exit(1);
    }
  }
  return false;
}
