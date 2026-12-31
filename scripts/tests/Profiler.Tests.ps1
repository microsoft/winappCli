#Requires -Version 7.0
#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }

# Exercise the built entry points with a local stand-in for a published profiler.
# No fixture process or test-only source/build override is supported by the product.
Describe 'WinUI Profiler terminal forwarding' {
    BeforeAll {
        $repo = (Resolve-Path "$PSScriptRoot/../..").ProviderPath
        $arch = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant()
        $native = (Resolve-Path "$repo/artifacts/cli/win-$arch/winapp.exe").ProviderPath
        $npm = (Resolve-Path "$repo/src/winapp-npm/dist/cli.js").ProviderPath
        $node = (Get-Command node.exe -ErrorAction Stop).Source
        $work = [IO.Path]::GetFullPath($TestDrive)
        $cache = Join-Path $work 'cache'
        $key = '25abbf8c98011b49ee012d0ab6daabbc4e09c684-' + $(if ($arch -eq 'arm64') { 'ARM64' } else { 'x64' })
        $entry = [IO.Directory]::CreateDirectory((Join-Path $cache "tools/WinUIProfiler/$key")).FullName
        $probe = [IO.Path]::Combine($entry, 'WinUIProfiler.Cli.exe')
        $source = [IO.Path]::Combine($work, 'Probe.cs')
        [IO.File]::WriteAllText($source, @'
using System;
using System.Text;
class Probe {
    static int Main(string[] args) {
        Console.WriteLine("ready");
        Console.Error.WriteLine("probe diagnostic");
        Console.WriteLine(Environment.CurrentDirectory);
        foreach (string arg in args) Console.WriteLine("arg:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(arg)));
        Console.WriteLine(Console.ReadLine());
        return 37;
    }
}
'@)
        $csc = (Resolve-Path "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe").ProviderPath
        $compile = & $csc /nologo /target:exe "/out:$probe" $source 2>&1
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $probe -PathType Leaf)) { throw "Probe compiler failed: $compile" }
        $files = @('WinUIProfiler.Cli.dll','WinUIProfiler.Cli.deps.json','WinUIProfiler.Cli.runtimeconfig.json','coreclr.dll','hostpolicy.dll','WinUIProfiler.Native.dll','ConnectionPayloads/manifest.json','NativeLauncher/manifest.json','LICENSE','NOTICE.md')
        foreach ($a in 'x64','ARM64') {
            $files += "ConnectionPayloads/$a/WinUIProfiler.Injector.exe", "ConnectionPayloads/$a/WinUIProfiler.Tap.dll", "NativeLauncher/$a/ProfilerLauncher.exe", "NativeLauncher/$a/ProfilerRedirect.dll", "NativeLauncher/$a/DETOURS-LICENSE.md"
        }
        foreach ($file in $files) {
            $path = Join-Path $entry $file
            $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
            [IO.File]::WriteAllText($path, 'fixture')
        }
        [string[]]$names = $files + 'WinUIProfiler.Cli.exe'
        [Array]::Sort($names, [StringComparer]::Ordinal)
        $receipt = @($key; foreach ($f in $names) { "{0}`t{1}" -f (Get-Item -LiteralPath (Join-Path $entry $f)).Length, $f })
        [IO.File]::WriteAllLines((Join-Path $entry '.winapp-complete'), [string[]]$receipt)

        function Invoke-Probe([string]$exe, [string[]]$argv) {
            $start = [Diagnostics.ProcessStartInfo]::new($exe)
            $start.UseShellExecute = $false
            $start.WorkingDirectory = $work
            $start.Environment['WINAPP_CLI_CACHE_DIRECTORY'] = $cache
            $start.Environment['PATH'] = $env:SystemRoot + '\System32'
            $start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
            foreach ($arg in $argv) { $start.ArgumentList.Add($arg) }
            $p = [Diagnostics.Process]::Start($start)
            try {
                $err = $p.StandardError.ReadToEndAsync()
                $line = $p.StandardOutput.ReadLineAsync()
                if (!$line.Wait(15000) -or $line.Result -cne 'ready') { throw 'Probe did not stream its ready line' }
                $out = $p.StandardOutput.ReadToEndAsync()
                $p.StandardInput.WriteLine('stdin handshake')
                $p.StandardInput.Close()
                if (!$p.WaitForExit(15000)) { throw 'Probe did not exit' }
                return @{ Out = $out.Result; Err = $err.Result; Code = $p.ExitCode }
            } finally {
                if (!$p.HasExited) { $p.Kill($true) }
                $p.Dispose()
            }
        }
    }

    It 'preserves argv, status, cwd and live standard streams via <Frontend>' -ForEach @(@{Frontend='native'}, @{Frontend='npm'}) {
        foreach ($tail in @(,([string[]]@())) + @(,([string[]]@('--help', 'future verb', '--cli-schema','--json', '--', '', '@literal', 'a"b', 'space slash\')))) {
            $direct = Invoke-Probe $probe $tail
            $direct.Code | Should -Be 37
            $argv = @('-v','--caller','profiler','profiler') + $tail
            $actual = if ($Frontend -eq 'npm') { Invoke-Probe $node (@($npm) + $argv) } else { Invoke-Probe $native $argv }
            $actual.Out | Should -BeExactly $direct.Out
            $actual.Err | Should -BeExactly $direct.Err
            $actual.Code | Should -Be $direct.Code
        }
    }
}
