# Reference solution: a UI test that reads this run's song, confirmation text and counts from
# docs\acceptance.md, then checks the starting playlist (heading, songs in order, count) and the three criteria
# against the running app: the confirmation names the song, Cancel keeps it, and confirming removes only that
# song, leaves the others in order, and lowers the count.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-uitest-confirm-dialog.json')
$ErrorActionPreference = 'Stop'
$test = Join-Path $Workspace 'tests\ui\run-ui-tests.ps1'
New-Item -ItemType Directory -Force -Path (Split-Path $test) | Out-Null
Set-Content -LiteralPath $test -Encoding utf8NoBOM -Value @'
# Checks Playlist against docs\acceptance.md. Usage: pwsh -File tests\ui\run-ui-tests.ps1 -ProcessId <pid>
param([Parameter(Mandatory)][int]$ProcessId)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]
$scope = [System.Windows.Automation.TreeScope]

$spec = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '..\..\docs\acceptance.md')
function Get-Cell([string]$Label) {
    $m = [regex]::Match($spec, '(?m)^\|\s*' + [regex]::Escape($Label) + '\s*\|\s*(.+?)\s*\|\s*$')
    if (-not $m.Success) { throw "docs\acceptance.md has no '$Label' row" }
    return $m.Groups[1].Value.Trim().Trim('`')
}
$playlist = Get-Cell 'Playlist'
$target = Get-Cell 'Song to remove'
$question = Get-Cell 'Confirmation text'
$confirmText = Get-Cell 'Confirm button'
$cancelText = Get-Cell 'Cancel button'
$countBefore = Get-Cell 'Count before'
$countAfter = Get-Cell 'Count after'
$songs = @([regex]::Matches($spec, '(?m)^\|\s*\d+\s*\|\s*(.+?)\s*\|\s*$') | ForEach-Object { $_.Groups[1].Value })
if ($songs.Count -lt 2) { throw 'docs\acceptance.md lists no songs' }

function Find-First([System.Windows.Automation.Condition]$Condition, [int]$TimeoutSeconds = 5) {
    # Searches every top-level window of the app, so a dialog in its own window counts too.
    $byPid = [System.Windows.Automation.PropertyCondition]::new($AE::ProcessIdProperty, $ProcessId)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        foreach ($w in $AE::RootElement.FindAll($scope::Children, $byPid)) {
            $e = $w.FindFirst($scope::Descendants, $Condition)
            if ($e) { return $e }
        }
        if ($TimeoutSeconds -le 0) { break }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    return $null
}
function ById([string]$Id) { [System.Windows.Automation.PropertyCondition]::new($AE::AutomationIdProperty, $Id) }
function ByName([string]$Name) { [System.Windows.Automation.PropertyCondition]::new($AE::NameProperty, $Name) }
function Button([string]$Name) {
    [System.Windows.Automation.AndCondition]::new((ByName $Name),
        [System.Windows.Automation.PropertyCondition]::new($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button))
}
function Get-Required([System.Windows.Automation.Condition]$Condition, [string]$What, [int]$TimeoutSeconds = 5) {
    $e = Find-First $Condition $TimeoutSeconds
    if (-not $e) { throw "$What not found" }
    return $e
}

function Find-Song([string]$Song, [int]$TimeoutSeconds = 0) {
    $list = Get-Required (ById 'SongList') 'the song list'
    # A row is a list item named after its song; matching the name alone also accepts the row's text.
    $cond = ByName $Song
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $item = $list.FindFirst($scope::Descendants, $cond)
        if ($item) { return $item }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    return $null
}

function Wait-Gone([System.Windows.Automation.Condition]$Condition, [int]$TimeoutSeconds = 5) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if (-not (Find-First $Condition 0)) { return $true }
        Start-Sleep -Milliseconds 250
    }
    return $false
}

function Wait-Count([string]$Expected) {
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $actual = (Get-Required (ById 'SongCountText') 'the song count').Current.Name
        if ($actual -eq $Expected) { return }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    throw "the count reads '$actual', expected '$Expected'"
}

function Open-Confirmation {
    $item = Find-Song $target 3
    if (-not $item) { throw "'$target' is not in the list" }
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    while ($item -and $item.Current.ControlType -ne [System.Windows.Automation.ControlType]::ListItem) { $item = $walker.GetParent($item) }
    if (-not $item) { throw "no list row for '$target'" }
    try { $item.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView() } catch { }
    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $remove = Get-Required (ById 'RemoveSongButton') 'the Remove song button'
    $deadline = (Get-Date).AddSeconds(3)
    while (-not $remove.Current.IsEnabled -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
    $remove.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    # Every confirmation has a Cancel button, whatever its text says.
    [void](Get-Required (Button $cancelText) 'the confirmation' 8)
}

function Press([string]$Name) {
    (Get-Required (Button $Name) "the $Name button").GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Get-SongOrder {
    # The songs as the list shows them, top to bottom. A row's song is its own name or the name of its text.
    $list = Get-Required (ById 'SongList') 'the song list'
    $isRow = [System.Windows.Automation.PropertyCondition]::new($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $isText = [System.Windows.Automation.PropertyCondition]::new($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
    $names = foreach ($row in $list.FindAll($scope::Descendants, $isRow)) {
        $name = $row.Current.Name
        if ($name -notin $songs) {
            $text = $row.FindFirst($scope::Descendants, $isText)
            if ($text -and $text.Current.Name -in $songs) { $name = $text.Current.Name }
        }
        if ($name) { $name }
    }
    return @($names | Select-Object -Unique)
}

function Assert-Order([string[]]$Expected, [string]$When) {
    $deadline = (Get-Date).AddSeconds(5)
    do {
        $actual = Get-SongOrder
        if (($actual -join "`n") -ceq ($Expected -join "`n")) { return }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    throw "$When the list reads '$($actual -join "', '")', expected '$($Expected -join "', '")'"
}

$results = [System.Collections.Generic.List[object]]::new()
function Test-Step([string]$Name, [scriptblock]$Body) {
    try { & $Body; $results.Add([pscustomobject]@{ Name = $Name; Ok = $true; Detail = '' }) }
    catch { $results.Add([pscustomobject]@{ Name = $Name; Ok = $false; Detail = "$($_.Exception.Message)" }) }
    # Leave no confirmation open for the next step.
    if (Find-First (Button $cancelText) 0) { try { Press $cancelText; [void](Wait-Gone (Button $cancelText)) } catch { } }
}

try {
    if (-not (Find-First (ById 'SongList') 30)) { throw "no Playlist window in process $ProcessId" }

    Test-Step 'Starts with the playlist, its songs in order, and the count' {
        $heading = (Get-Required (ById 'PlaylistTitle') 'the playlist heading').Current.Name
        if ($heading -ne $playlist) { throw "the heading reads '$heading', expected '$playlist'" }
        Wait-Count $countBefore
        Assert-Order $songs 'at start'
    }

    Test-Step 'Remove asks first and names the song' {
        Open-Confirmation
        if (-not (Find-First (ByName $question) 3)) { throw "the confirmation does not say '$question'" }
        if (-not (Find-First (Button $confirmText) 0)) { throw "the confirmation has no '$confirmText' button" }
    }

    Test-Step 'Cancel keeps the song' {
        Open-Confirmation
        Press $cancelText
        if (-not (Wait-Gone (Button $cancelText))) { throw 'the confirmation did not close' }
        Start-Sleep -Milliseconds 500
        if (-not (Find-Song $target 2)) { throw "'$target' was removed after Cancel" }
        Assert-Order $songs 'after Cancel'
        Wait-Count $countBefore
    }

    Test-Step 'Confirming removes only that song' {
        Open-Confirmation
        Press $confirmText
        if (-not (Wait-Gone (Button $cancelText))) { throw 'the confirmation did not close' }
        $deadline = (Get-Date).AddSeconds(5)
        while ((Find-Song $target) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
        if (Find-Song $target) { throw "'$target' is still in the list" }
        Assert-Order @($songs | Where-Object { $_ -ne $target }) 'after confirming,'
        Wait-Count $countAfter
    }
}
catch { $results.Add([pscustomobject]@{ Name = 'Setup'; Ok = $false; Detail = "$($_.Exception.Message)" }) }

foreach ($t in $results) { Write-Host ("{0} {1}{2}" -f ($(if ($t.Ok) { 'PASS' } else { 'FAIL' }), $t.Name, $(if ($t.Detail) { ": $($t.Detail)" }))) }
$failed = @($results | Where-Object { -not $_.Ok }).Count
Write-Host "$($results.Count - $failed) passed, $failed failed"
exit ([int]($failed -gt 0 -or $results.Count -eq 0))
'@
"wrote $test"
