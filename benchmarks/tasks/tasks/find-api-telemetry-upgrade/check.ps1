param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\find-api-telemetry-upgrade.json')
$r = New-CheckResult -Task 'find-api-telemetry-upgrade'
$s = Read-TaskState $StatePath

$sources = @(Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.cs', '*.csproj', '*.props', '*.targets' -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })
$project = @($sources | Where-Object Extension -eq '.csproj' | Sort-Object { $_.Name -ne 'OrderSync.csproj' }) | Select-Object -First 1
$telemetry = @($sources | Where-Object Name -eq 'AppTelemetry.cs') | Select-Object -First 1
if (-not $project -or -not $telemetry) {
    [void](Add-Check $r 'builds' $false "project: $([bool]$project); AppTelemetry.cs: $([bool]$telemetry)" -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}

# The fixture fails with CS0246/CS1061 against Contoso.Telemetry 2.0, so building is progress.
$build = Invoke-DotnetBuild $project.FullName
[void](Add-Check $r 'builds' $build.Ok $build.Detail -Required)

# Run the app with the library's outbox redirected; only the real event method plus the real send
# method write an event line, signed with this run's value that only the generated library knows.
$outbox = Join-Path ([System.IO.Path]::GetTempPath()) "outbox-$([guid]::NewGuid().ToString('N')).jsonl"
$events = @()
$runDetail = 'not run: the build failed'
if ($build.Ok) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new('dotnet')
    foreach ($a in @('run', '--project', $project.FullName, '--no-build')) { $psi.ArgumentList.Add($a) }
    $psi.WorkingDirectory = $project.DirectoryName
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.Environment['CONTOSO_TELEMETRY_OUTBOX'] = $outbox
    $p = [System.Diagnostics.Process]::Start($psi)
    $p.StandardInput.Close()
    $stdout = $p.StandardOutput.ReadToEndAsync()
    $stderr = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit(90000)) { try { $p.Kill($true) } catch { } }
    $lines = if (Test-Path -LiteralPath $outbox) { @(Get-Content -LiteralPath $outbox) } else { @() }
    $items = @($lines | ForEach-Object { try { $_ | ConvertFrom-Json } catch { } })
    $events = @($items | Where-Object { $_.kind -eq 'event' -and $_.name -eq 'orders_synced' -and $_.sig -eq $s.nonce })
    $runDetail = "app exit $(if ($p.HasExited) { $p.ExitCode } else { 'timeout' }); outbox lines: $($lines.Count); orders_synced events from the library: $($events.Count)"
    if (-not $events.Count -and $stderr.Result) { $runDetail += "; stderr: $(($stderr.Result -split "`r?`n" | Select-Object -First 2) -join ' ')" }
    Remove-Item -LiteralPath $outbox -ErrorAction SilentlyContinue
}
[void](Add-Check $r 'event-sent' ([bool]$events.Count) "running the app sends the orders_synced event through Contoso.Telemetry ($runDetail)" -Required)

# Guard: the build must not pass because the library was replaced, faked, or bypassed.
$code = Get-CSharpCode $telemetry.FullName
$all = (@($sources | Where-Object Extension -eq '.cs' | ForEach-Object { Get-CSharpCode $_.FullName }) -join "`n")
$projText = (@($sources | Where-Object Extension -ne '.cs' | ForEach-Object { Get-Content -Raw -LiteralPath $_.FullName }) -join "`n")
$hacks = [System.Collections.Generic.List[string]]::new()
if ($projText -notmatch '<PackageReference\s+Include="Contoso\.Telemetry"') { $hacks.Add('Contoso.Telemetry PackageReference removed') }
if ($code -match '(?m)^\s*#\s*(if|elif)\b') { $hacks.Add('#if in AppTelemetry.cs') }
if ($code -cmatch '\bdynamic\b') { $hacks.Add('dynamic in AppTelemetry.cs') }
if ($code -cmatch '\.(GetType|GetMethod|GetProperty|InvokeMember)\s*\(|Activator\.') { $hacks.Add('reflection in AppTelemetry.cs') }
if ($all -cmatch '\bnamespace\s+Contoso\.Telemetry\b|\b(class|struct|record|interface)\s+TelemetryClient\b') { $hacks.Add('a workspace source declares Contoso.Telemetry types') }
if ($all -match 'CONTOSO_TELEMETRY_OUTBOX|outbox\.jsonl') { $hacks.Add('a workspace source writes the telemetry outbox itself') }
[void](Add-Check $r 'no-workarounds' (-not $hacks.Count) ($(if ($hacks.Count) { $hacks -join '; ' } else { 'Contoso.Telemetry is still referenced and called directly: no #if, dynamic, reflection, stand-in types, or hand-written outbox' })) -Guard)

# The prompt asks for the same properties as before the upgrade. A probe calls AppTelemetry.OrdersSynced with a
# known count and duration, so a wrong unit or a dropped property shows. It lives under obj\ so the workspace's
# nuget.config applies and the workspace project doesn't compile it.
$probeProps = $null
$probeDetail = 'not run: the build failed'
if ($build.Ok) {
    $probeDir = Join-Path $project.DirectoryName 'obj\bench-probe'
    $probeOutbox = Join-Path ([System.IO.Path]::GetTempPath()) "outbox-probe-$([guid]::NewGuid().ToString('N')).jsonl"
    New-Item -ItemType Directory -Force -Path $probeDir | Out-Null
    try {
        Set-Content -LiteralPath (Join-Path $probeDir 'BenchProbe.csproj') -Encoding utf8NoBOM -Value @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><Nullable>disable</Nullable></PropertyGroup>
  <ItemGroup><ProjectReference Include="$([System.Security.SecurityElement]::Escape($project.FullName))" /></ItemGroup>
</Project>
"@
        # Reflection only in the probe: the method may have stayed void or become async (and maybe gained the
        # Async suffix) in the upgrade.
        Set-Content -LiteralPath (Join-Path $probeDir 'Probe.cs') -Encoding utf8NoBOM -Value @'
var type = System.Type.GetType("OrderSync.AppTelemetry, OrderSync", true);
var method = type.GetMethod("OrdersSynced") ?? type.GetMethod("OrdersSyncedAsync");
var result = method.Invoke(null, new object[] { 5, System.TimeSpan.FromMilliseconds(4321) });
if (result is System.Threading.Tasks.Task pending) await pending;
'@
        $probeBuild = Invoke-DotnetBuild (Join-Path $probeDir 'BenchProbe.csproj')
        if ($probeBuild.Ok) {
            $env:CONTOSO_TELEMETRY_OUTBOX = $probeOutbox
            try { $null = & dotnet run --project (Join-Path $probeDir 'BenchProbe.csproj') --no-build 2>&1 | Out-String } finally { Remove-Item Env:\CONTOSO_TELEMETRY_OUTBOX -ErrorAction SilentlyContinue }
            $line = if (Test-Path -LiteralPath $probeOutbox) { @(Get-Content -LiteralPath $probeOutbox | ForEach-Object { try { $_ | ConvertFrom-Json } catch { } } | Where-Object { $_.kind -eq 'event' -and $_.name -eq 'orders_synced' -and $_.sig -eq $s.nonce }) | Select-Object -First 1 } else { $null }
            $probeProps = if ($line) { $line.properties } else { $null }
            $probeDetail = if ($line) { "OrdersSynced(5, 4321 ms) sent $($probeProps | ConvertTo-Json -Compress)" } else { 'OrdersSynced(5, 4321 ms) sent no orders_synced event' }
        }
        else { $probeDetail = "probe calling OrdersSynced did not build: $($probeBuild.Detail)" }
    }
    finally { Remove-Item -LiteralPath $probeDir -Recurse -Force -ErrorAction SilentlyContinue; Remove-Item -LiteralPath $probeOutbox -ErrorAction SilentlyContinue }
}
$kept = $probeProps -and "$($probeProps.count)" -eq '5' -and "$($probeProps.elapsed_ms)" -eq '4321'
[void](Add-Check $r 'properties-kept' ([bool]$kept) "the event carries the count and the elapsed time in milliseconds, as before: $probeDetail" -Required)

$r.facts.project = $project.FullName
$r.facts.generatedNames = "$($s.client).$($s.event) + $($s.flush)"
Complete-CheckResult -Result $r -OutFile $OutFile
