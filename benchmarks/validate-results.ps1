<#
.SYNOPSIS
  Validates benchmark trial result files against benchmarks\results.schema.json (schema 1) or benchmarks\trial.v2.schema.json (schema 2).
.DESCRIPTION
  Beyond the schema, checks that `outcome` agrees with `passed` and `error`, and that each file agrees with itself and with where it is stored:
  `passed` matches the required checks, `improvements` matches the improvement checks,
  and the file name and folder match its fields. Schema 1: <scenario>__<arm>__<model>__<trial>.json in a folder named after its release.
  Schema 2: <scenario>__<setup>__<model>__<trial>[__copy<n>].json in a folder named after its track.
.EXAMPLE
  pwsh benchmarks\validate-results.ps1 -Path .\v0.7.1
#>
param(
    [Parameter(Mandatory)][string]$Path,
    [string]$Schema = (Join-Path $PSScriptRoot 'results.schema.json'),
    [string]$SchemaV2 = (Join-Path $PSScriptRoot 'trial.v2.schema.json')
)

$ErrorActionPreference = 'Stop'
$files = @(Get-ChildItem -LiteralPath $Path -Filter *.json -File -Recurse)
if (-not $files) { throw "No .json files under $Path" }

$schemaText = @{ 1 = (Get-Content -LiteralPath $Schema -Raw); 2 = (Get-Content -LiteralPath $SchemaV2 -Raw) }
$problems = [System.Collections.Generic.List[string]]::new()

foreach ($file in $files) {
    $text = Get-Content -LiteralPath $file.FullName -Raw
    $fail = { param($m) $problems.Add("$($file.FullName): $m") }

    $version = try { [int]($text | ConvertFrom-Json).schemaVersion } catch { 0 }
    if (-not $schemaText.ContainsKey($version)) { & $fail "unknown schemaVersion '$version'"; continue }
    $schemaErrors = $null
    if (-not (Test-Json -Json $text -Schema $schemaText[$version] -ErrorAction SilentlyContinue -ErrorVariable schemaErrors)) {
        & $fail (($schemaErrors | ForEach-Object { $_.Exception.Message }) -join '; ')
        continue
    }

    $r = $text | ConvertFrom-Json
    $required = @($r.checks | Where-Object kind -eq 'required')
    $improvements = @($r.checks | Where-Object kind -eq 'improvement')

    $expectPassed = $r.outcome -eq 'valid' -and -not $r.error -and -not @($required | Where-Object { -not $_.passed })
    if ($r.passed -ne $expectPassed) { & $fail "passed is $($r.passed) but the required checks say $expectPassed" }

    $met = @($improvements | Where-Object passed).Count
    if ($r.improvements.met -ne $met -or $r.improvements.total -ne $improvements.Count) {
        & $fail "improvements is $($r.improvements.met)/$($r.improvements.total) but the checks say $met/$($improvements.Count)"
    }

    if ($r.outcome -ne 'valid' -and $r.passed) { & $fail "outcome is $($r.outcome) but passed is true" }
    if ([bool]$r.error -ne ($r.outcome -eq 'harness-error')) { & $fail 'error must be set when, and only when, outcome is harness-error' }

    $ids = @($r.checks.id)
    if ($ids.Count -ne @($ids | Select-Object -Unique).Count) { & $fail 'check ids are not unique' }

    if ($version -eq 1) {
        $expectName = '{0}__{1}__{2}__{3}.json' -f $r.scenario, $r.arm, $r.model, $r.trial
        if ($file.Name -ne $expectName) { & $fail "file name should be $expectName" }
        if ($file.Directory.Name -ne $r.release) { & $fail "folder should be named $($r.release)" }
    } else {
        $expectName = '{0}__{1}__{2}__{3}{4}.json' -f $r.scenario, $r.setup, $r.model, $r.trial, ($r.copy -gt 1 ? "__copy$($r.copy)" : '')
        if ($file.Name -ne $expectName) { & $fail "file name should be $expectName" }
        if ($file.Directory.Name -ne $r.track) { & $fail "folder should be named $($r.track)" }
        if (($r.copy -gt 1) -ne [bool]$r.PSObject.Properties['noise']) { & $fail 'noise must be set when, and only when, copy is above 1' }
        if ($r.attempt -ne @($r.retryReasons).Count + 1) { & $fail "attempt is $($r.attempt) but $(@($r.retryReasons).Count) retry reason(s) are listed" }
    }
}

if ($problems) { $problems | ForEach-Object { Write-Error $_ -ErrorAction Continue }; exit 1 }
Write-Host "OK: $($files.Count) result file(s) valid."
