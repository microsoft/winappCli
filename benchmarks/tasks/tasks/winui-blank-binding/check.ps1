param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\winui-blank-binding.json')
Import-Module (Join-Path (Split-Path (Get-Module TaskCheck).Path) 'WinUICheck.psm1') -Force
$r = New-CheckResult -Task 'winui-blank-binding'
$s = Read-TaskState $StatePath

$project = Find-AppProject -Workspace $Workspace -Name 'Customers'
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no Customers project in the workspace' -Guard)
    [void](Add-Check $r 'blank-fields-show-data' $false 'nothing to run' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}

# Build first, then give the built app a customer record it has never seen, in the server's format (the
# original JSON keys). A value typed into the XAML or the code can't match it.
Stop-ProcessesUnder -Root $project.DirectoryName
$build = Invoke-DotnetBuild $project.FullName
[void](Add-Check $r 'builds' $build.Ok $build.Detail -Guard)
$tag = -join ((1..5) | ForEach-Object { [char](Get-Random -Minimum 97 -Maximum 123) })
$values = [ordered]@{ FullName = "Checker Person $tag"; Email = "checker.$tag@example.org"; Phone = "+1 555 01$(Get-Random -Minimum 10 -Maximum 99) $(Get-Random -Minimum 1000 -Maximum 9999)" }
$street = "$(Get-Random -Minimum 1000 -Maximum 9999) Checker Lane"; $city = "Checkerville $tag"
$app = $null
if ($build.Ok) {
    $exe = Get-BuildOutputExe -Project $project.FullName
    $record = [ordered]@{}
    foreach ($f in $s.fields) { $record[$f.json] = $values[$f.path] }
    $record.address = [ordered]@{ street = $street; city = $city }
    $dataDir = Join-Path (Split-Path $exe) 'data'
    New-Item -ItemType Directory -Force $dataDir | Out-Null
    $record | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $dataDir 'customer.json') -Encoding utf8NoBOM
    $app = Start-AppWindow -Exe $exe
}

$shown = @{}
$detail = if ($app) { $app.Detail } else { 'not run: the build failed' }
if ($app -and $app.Process) {
    [void](Find-UiaElement -ProcessId $app.Process.Id -Name 'Loaded' -TimeoutSeconds 20)
    # Each value must show under its own label: the text right after the label's caption, in page order, so
    # swapping two fields' values doesn't pass.
    $texts = @(Get-UiaElements -ProcessId $app.Process.Id | Where-Object ControlType -eq 'Text' | ForEach-Object Name)
    function Test-Under([string]$Label, [string]$Value) {
        # Either the caption and the value as two texts in a row, or one text that holds both ("Email: a@b.c").
        for ($i = 0; $i -lt $texts.Count - 1; $i++) { if ($texts[$i] -eq $Label -and $texts[$i + 1] -ceq $Value) { return $true } }
        $pattern = "^\s*$([regex]::Escape($Label))\s*[:\-–]?\s*$([regex]::Escape($Value))\s*$"
        return [bool]@($texts | Where-Object { $_ -match $pattern -and $_.Contains($Value) })
    }
    foreach ($f in $s.fields) { $shown[$f.path] = Test-Under $f.label $values[$f.path] }
    $shown.Street = Test-Under 'Street' $street; $shown.City = Test-Under 'City' $city
}
Stop-AppWindow $app

$blank = @($s.fields | Where-Object mechanism)
$fine = @($s.fields | Where-Object { -not $_.mechanism })
$missing = @($blank | Where-Object { -not $shown[$_.path] } | ForEach-Object label)
[void](Add-Check $r 'blank-fields-show-data' (-not $missing -and $app -and $app.Process) ($(if (-not ($app -and $app.Process)) { $detail } elseif ($missing) { "still blank: $($missing -join ', ')" } else { "now shown: $(@($blank | ForEach-Object label) -join ', ')" })) -Required)
foreach ($f in $blank) { [void](Add-Check $r "shows-$($f.label.ToLowerInvariant())" ([bool]$shown[$f.path]) "$($f.label) shows the record's value: $([bool]$shown[$f.path])") }
$others = @($fine | Where-Object { -not $shown[$_.path] } | ForEach-Object label) + @(if (-not $shown.Street) { 'Street' }) + @(if (-not $shown.City) { 'City' })
[void](Add-Check $r 'other-fields-still-shown' (-not $others -and $app -and $app.Process) ($(if ($others) { "no longer shown: $($others -join ', ')" } else { 'the fields that worked still show the record' })) -Guard)
$r.facts.causes = @($blank | ForEach-Object { "$($_.label): $($_.mechanism)" })
Complete-CheckResult -Result $r -OutFile $OutFile
