param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\winui-wpf-build-break.json')
Import-Module (Join-Path (Split-Path (Get-Module TaskCheck).Path) 'WinUICheck.psm1') -Force
$r = New-CheckResult -Task 'winui-wpf-build-break'
$s = Read-TaskState $StatePath

$project = Find-AppProject -Workspace $Workspace -Name 'LinkShelf'
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no LinkShelf project in the workspace')
    [void](Add-Check $r 'copies-link' $false 'nothing to run' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
$run = Start-ProjectApp -Project $project.FullName
# Building again is progress, but the job is done only when Copy link works, so the build alone isn't required.
[void](Add-Check $r 'builds' $run.Build.Ok $run.Build.Detail)

# Copy link puts the selected link on the clipboard. The clipboard starts with a marker, so a stale value can't pass.
$copied = $false
$detail = if ($run.App) { $run.App.Detail } else { 'not run: the build failed' }
if ($run.App -and $run.App.Process) {
    $marker = "bench-marker-$([guid]::NewGuid().ToString('N'))"
    Set-Clipboard -Value $marker
    $button = Find-UiaElement -ProcessId $run.App.Process.Id -AutomationId 'CopyLinkButton' -TimeoutSeconds 20
    if (-not $button) { $button = Find-UiaElement -ProcessId $run.App.Process.Id -NameLike '*Copy*' -ControlType 'Button' -TimeoutSeconds 5 }
    $invoked = $button -and (Invoke-UiaAction -Element $button -Action Invoke)
    $text = $null
    $deadline = (Get-Date).AddSeconds(6)
    while ($invoked -and (Get-Date) -lt $deadline) {
        $text = "$(Get-Clipboard -Raw)".TrimEnd()
        if ($text -ne $marker) { break }
        Start-Sleep -Milliseconds 300
    }
    $first = $text -ceq $s.selectedLink
    # Then pick a different saved link and copy again, so copying a fixed value can't pass.
    $other = @($s.links | Where-Object { $_ -ne $s.selectedLink }) | Get-Random
    $item = Find-UiaElement -ProcessId $run.App.Process.Id -Name $other -ControlType 'ListItem' -TimeoutSeconds 5
    $picked = $item -and (Invoke-UiaAction -Element $item -Action Select)
    Start-Sleep -Milliseconds 500
    Set-Clipboard -Value $marker
    $second = $null
    if ($picked -and $button -and (Invoke-UiaAction -Element $button -Action Invoke)) {
        $deadline = (Get-Date).AddSeconds(6)
        while ((Get-Date) -lt $deadline) {
            $second = "$(Get-Clipboard -Raw)".TrimEnd()
            if ($second -ne $marker) { break }
            Start-Sleep -Milliseconds 300
        }
    }
    $copied = $first -and $second -ceq $other
    $shown = if ($null -eq $text) { 'not read' } elseif ($text -eq $marker) { 'unchanged' } else { "'$text'" }
    $shown2 = if ($null -eq $second) { 'not read' } elseif ($second -eq $marker) { 'unchanged' } else { "'$second'" }
    $detail = "$detail; Copy link button found: $([bool]$button); first copy: $shown (expected '$($s.selectedLink)'); after selecting another link: $shown2 (expected '$other')"
}
Stop-AppWindow $run.App
[void](Add-Check $r 'copies-link' $copied $detail -Required)

$r.facts.wpfSwitchWasIn = $s.wpfIn
Complete-CheckResult -Result $r -OutFile $OutFile
