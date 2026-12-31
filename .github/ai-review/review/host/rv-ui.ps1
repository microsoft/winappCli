# Actions lane: the runner's vm_ui. Runs `winapp ui <args>` from the PINNED winapp v0.8.0 release (installed by the
# workflow from the GitHub release, SHA-256 checked), never from the build under test.
#   & C:\rv\tools\rv-ui.ps1 list-windows
#   & C:\rv\tools\rv-ui.ps1 invoke DevToolsMore -a winui-app
$env:WINAPP_CLI_TELEMETRY_OPTOUT = '1'
$exe = 'C:\rv\tools\winapp\winapp.exe'
$psi = [Diagnostics.ProcessStartInfo]::new($exe)
foreach ($a in @('ui') + $args) { $psi.ArgumentList.Add([string]$a) }
$psi.UseShellExecute = $false; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
foreach ($v in 'COPILOT_GITHUB_TOKEN', 'GITHUB_TOKEN', 'GH_TOKEN') { [void]$psi.Environment.Remove($v) }   # our tool doesn't need them
$p = [Diagnostics.Process]::Start($psi)
$o = $p.StandardOutput.ReadToEndAsync(); $e = $p.StandardError.ReadToEndAsync()
$p.WaitForExit()
if ($o.Result) { $o.Result.TrimEnd() }
if ($e.Result) { [Console]::Error.WriteLine($e.Result.TrimEnd()) }
exit $p.ExitCode
