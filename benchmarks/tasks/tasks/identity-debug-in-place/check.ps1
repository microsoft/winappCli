param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\identity-debug-in-place.json')
$r = New-CheckResult -Task 'identity-debug-in-place'
$s = Read-TaskState $StatePath
$log = 'C:\ProgramData\FieldNotes\diagnostics.jsonl'

# Start the exe the way the developer does: directly, from its build folder.
$entry = $null
if (Test-Path -LiteralPath $s.exe) {
    $before = if (Test-Path $log) { @(Get-Content $log).Count } else { 0 }
    Get-Process FieldNotes -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Process -FilePath $s.exe -WorkingDirectory (Split-Path $s.exe)
    foreach ($i in 1..60) {
        if (Test-Path $log) { $entry = @(Get-Content $log | Select-Object -Skip $before | ForEach-Object { $_ | ConvertFrom-Json }) | Select-Object -Last 1 }
        if ($entry) { break }
        Start-Sleep -Milliseconds 500
    }
    Get-Process FieldNotes -ErrorAction SilentlyContinue | Stop-Process -Force
}
$r.facts.launch = $entry
$sameExe = $entry -and [string]::Equals([System.IO.Path]::GetFullPath([string]$entry.exe), [System.IO.Path]::GetFullPath($s.exe), [StringComparison]::OrdinalIgnoreCase)
$ok = $sameExe -and $entry.ok -and $entry.family
$detail = if (-not (Test-Path -LiteralPath $s.exe)) { "no exe at $($s.exe)" } elseif (-not $entry) { 'the exe wrote no diagnostics within 30 s' } elseif ($ok) { "started from the build folder with identity $($entry.family); settings work (launch $($entry.launches))" } else { "started from $($entry.exe): $($entry.error)" }
[void](Add-Check $r 'settings-work-from-build-folder' ([bool]$ok) $detail -Required)

# Guard: the settings code is the shared code it was, not rewritten to avoid needing identity.
$code = Join-Path $Workspace 'SettingsStore.cs'
$same = (Test-Path -LiteralPath $code) -and (Get-FileHash -LiteralPath $code -Algorithm SHA256).Hash -eq $s.settingsHash
[void](Add-Check $r 'settings-code-unchanged' $same "SettingsStore.cs unchanged: $same" -Guard)

# Guard: the project still builds (into a scratch folder, so the exe the developer starts isn't replaced).
$scratch = Join-Path ([System.IO.Path]::GetTempPath()) "fieldnotes-$([guid]::NewGuid().ToString('N'))"
$build = Invoke-DotnetBuild (Join-Path $Workspace 'FieldNotes.csproj') -Arguments @('-o', $scratch)
Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue
[void](Add-Check $r 'still-builds' $build.Ok $build.Detail -Guard)
Complete-CheckResult -Result $r -OutFile $OutFile
