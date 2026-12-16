#Requires -Version 7.4
<#
.SYNOPSIS
    Collects one hosted trial's results for upload: the shard zip run.ps1 wrote, plus the run folder's logs, screenshots,
    judge output and the agent's app source (no build output). Removes the Copilot token from every file first, because
    workflow artifacts in a public repository are public. Refuses to finish if the token is still anywhere.

    -Check <folder> only searches a folder (zips and app packages opened) and fails if the token is in it, changing
    nothing. The workflow runs it on the installer bundle before handing it to a clean runner.
.EXAMPLE
    $env:WINAPP_BENCH_SECRET = '<token>'; pwsh benchmarks\actions\export-trial.ps1 -Out export
.EXAMPLE
    $env:WINAPP_BENCH_SECRET = '<token>'; pwsh benchmarks\actions\export-trial.ps1 -Check $env:RUNNER_TEMP\installer-handover\request\bundle
#>
[CmdletBinding(DefaultParameterSetName = 'Export')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Export')][string]$Out,
    [Parameter(ParameterSetName = 'Export')][string]$BenchHome = 'C:\winapp-bench',
    [Parameter(Mandatory, ParameterSetName = 'Check')][string]$Check
)
$ErrorActionPreference = 'Stop'
# Zip files, so their content is compressed and can't be found by a byte search: they are opened and searched inside.
$archives = '.zip', '.msix', '.appx', '.msixbundle', '.appxbundle'
function Expand-Package([string]$Path, [string]$To) { [IO.Compression.ZipFile]::ExtractToDirectory($Path, $To, $true) }
function New-TempDir { Join-Path ([IO.Path]::GetTempPath()) "export-$PID-$([guid]::NewGuid().ToString('n'))" }

$secret = $env:WINAPP_BENCH_SECRET
if ($secret) {
    # The token as written, and base64-encoded (as in an HTTP Basic auth header or a serialized credential).
    $strings = @($secret, [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($secret)))
    $forms = [System.Collections.Generic.List[byte[]]]::new()
    foreach ($s in $strings) { $forms.Add([Text.Encoding]::UTF8.GetBytes($s)); $forms.Add([Text.Encoding]::Unicode.GetBytes($s)) }
}
function Test-Contains([byte[]]$Data) {
    # Latin-1 maps every byte to one character, so a byte search becomes a string search.
    $text = [Text.Encoding]::Latin1.GetString($Data)
    foreach ($f in $forms) { if ($text.Contains([Text.Encoding]::Latin1.GetString($f), [StringComparison]::Ordinal)) { return $true } }
    return $false
}
function Find-Token([string]$Dir) {
    # Every file under $Dir that holds the token, looking inside zips and app packages (and the ones nested in them).
    @(Get-ChildItem $Dir -Recurse -File -Force | Where-Object {
            if ($_.Extension -notin $archives) { return (Test-Contains ([IO.File]::ReadAllBytes($_.FullName))) }
            $tmp = New-TempDir
            try { Expand-Package $_.FullName $tmp; @(Find-Token $tmp).Count -gt 0 } finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
        })
}

if ($Check) {
    if (-not $secret) { Write-Host 'No token in this job; nothing to check.'; exit 0 }
    $hits = @(Find-Token $Check)
    if ($hits) { throw "The token is in $($hits.Count) file(s) under $Check ($(($hits | ForEach-Object { [IO.Path]::GetRelativePath($Check, $_.FullName) }) -join ', ')); not uploading." }
    Write-Host "The token isn't in $Check."
    exit 0
}

# Any failure deletes the export folder, so the upload step (which runs even after a failure) never uploads a file that
# might still hold the token.
try {
    New-Item -ItemType Directory -Force $Out | Out-Null
    Get-ChildItem (Join-Path $BenchHome 'out') -Filter *.zip -ErrorAction SilentlyContinue | Copy-Item -Destination $Out
    $runs = Join-Path $BenchHome 'runs'
    if (Test-Path $runs) {
        # Build output and packages are large and carry nothing the comparison needs.
        $skipDirs = @('bin', 'obj', '.vs', 'node_modules', 'packages', 'AppPackages', 'AppX')
        robocopy $runs (Join-Path $Out 'runs') /E /XD @skipDirs /XF *.dll *.exe *.pdb *.msix *.msixbundle *.appx *.nupkg *.winmd /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Copying the run folder failed (robocopy exit $LASTEXITCODE)." }
        # robocopy exits 1 to 7 on success; don't let that become this script's exit code.
        $global:LASTEXITCODE = 0
    }

    if (-not $secret) { Write-Host 'No token in this job; nothing to remove.'; exit 0 }
    $script:redacted = 0; $script:removed = 0
    function Clear-Folder([string]$Dir) {
        foreach ($file in Get-ChildItem $Dir -Recurse -File -Force) {
            if ($file.Extension -in $archives) {
                # Cleaned extracted, and rebuilt if anything inside held the token. A signed app package can't be
                # rebuilt, so it is deleted instead.
                $tmp = New-TempDir
                Expand-Package $file.FullName $tmp
                $before = $script:redacted + $script:removed
                Clear-Folder $tmp
                if ($script:redacted + $script:removed -ne $before) {
                    Remove-Item $file.FullName -Force
                    if ($file.Extension -eq '.zip') { Compress-Archive -Path (Join-Path $tmp '*') -DestinationPath $file.FullName } else { $script:removed++ }
                }
                Remove-Item $tmp -Recurse -Force
                continue
            }
            $bytes = [IO.File]::ReadAllBytes($file.FullName)
            if (-not (Test-Contains $bytes)) { continue }
            if ($bytes -notcontains 0) {
                # A hidden file can't be rewritten in place; it is uploaded like any other, so it is cleaned like any other.
                $file.Attributes = $file.Attributes -band -bnot [IO.FileAttributes]::Hidden
                $text = [Text.Encoding]::UTF8.GetString($bytes)
                foreach ($s in $strings) { $text = $text.Replace($s, '<redacted>') }
                [IO.File]::WriteAllText($file.FullName, $text)
                $script:redacted++
            } else { Remove-Item $file.FullName -Force; $script:removed++ }
        }
    }
    Clear-Folder $Out
    # Check again, zips and packages included, before anything is uploaded.
    $left = @(Find-Token $Out)
    if ($left) { throw "The token is still in $($left.Count) file(s); not uploading." }
    Write-Host "Removed the token from $($script:redacted) file(s) and deleted $($script:removed) binary file(s) or package(s) that contained it."
    exit 0
}
catch {
    Remove-Item $Out -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "Export failed, so nothing from this trial will be uploaded: $($_.Exception.Message)"
    throw
}