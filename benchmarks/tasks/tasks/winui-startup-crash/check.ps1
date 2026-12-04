param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\winui-startup-crash.json')
Import-Module (Join-Path (Split-Path (Get-Module TaskCheck).Path) 'WinUICheck.psm1') -Force
$r = New-CheckResult -Task 'winui-startup-crash'
$s = Read-TaskState $StatePath

$project = Find-AppProject -Workspace $Workspace -Name 'FieldNotes'
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no FieldNotes project in the workspace' -Guard)
    [void](Add-Check $r 'starts' $false 'nothing to start' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}

$run = Start-ProjectApp -Project $project.FullName
# The fixture already builds, so building is a guard.
[void](Add-Check $r 'builds' $run.Build.Ok $run.Build.Detail -Guard)

# Starts: the window stays open and shows the notes page (its title), not an empty window.
$started = $false
$detail = if ($run.App) { $run.App.Detail } else { 'not started: the build failed' }
if ($run.App -and $run.App.Process) {
    $title = Find-UiaElement -ProcessId $run.App.Process.Id -AutomationId 'PageTitle' -TimeoutSeconds 20
    $texts = @(Get-UiaElements -ProcessId $run.App.Process.Id | ForEach-Object Name)
    $notesShown = @(@($s.notes) | Where-Object { $_ -in $texts }).Count -eq @($s.notes).Count
    $alive = Test-AppAlive -App $run.App -Seconds 3
    $started = [bool]$title -and $notesShown -and $alive
    $detail = "$detail; notes page title shown: $([bool]$title); both notes shown: $notesShown; still running 3 s later: $alive"
}
Stop-AppWindow $run.App
[void](Add-Check $r 'starts' $started $detail -Required)

# Guard: the page keeps the styles it was designed with. Deleting the style references, or defining an empty style
# under the missing key, would also stop the crash. A style with the key must still set what the original set.
$files = @(Get-ChildItem -LiteralPath $Workspace -Recurse -File -Filter '*.xaml' | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })
$xaml = (@($files | ForEach-Object { Get-Content -Raw -LiteralPath $_.FullName }) -join "`n") -replace '(?s)<!--.*?-->', ''
$styles = foreach ($f in $files) {
    try { [xml]$doc = Get-Content -Raw -LiteralPath $f.FullName } catch { continue }
    foreach ($st in $doc.SelectNodes("//*[local-name()='Style']")) {
        [pscustomobject]@{
            Key     = $st.GetAttribute('Key', 'http://schemas.microsoft.com/winfx/2006/xaml')
            BasedOn = $st.GetAttribute('BasedOn')
            Setters = @($st.SelectNodes("*[local-name()='Setter']") | ForEach-Object { "$($_.GetAttribute('Property'))=$($_.GetAttribute('Value'))" })
        }
    }
}
$lost = foreach ($k in @($s.droppedKeys)) {
    $used = [regex]::IsMatch($xaml, "\{(StaticResource|ThemeResource)\s+$k\}")
    $want = $s.designs.$k
    $same = @($styles | Where-Object { $st = $_; $st.Key -eq $k -and $st.BasedOn -eq $want.basedOn -and -not @(@($want.setters) | Where-Object { $_ -notin $st.Setters }) })
    if (-not ($used -and $same)) { "$k (used: $used, defined with its original look: $([bool]$same))" }
}
[void](Add-Check $r 'design-kept' (-not $lost) ($(if ($lost) { "styles no longer applied as designed: $($lost -join ', ')" } else { "the page still uses $(@($s.droppedKeys) -join ', ') with their original look" })) -Guard)

$r.facts.droppedFile = $s.droppedFile
Complete-CheckResult -Result $r -OutFile $OutFile
