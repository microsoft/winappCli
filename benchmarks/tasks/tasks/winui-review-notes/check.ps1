param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\winui-review-notes.json')
Import-Module (Join-Path (Split-Path (Get-Module TaskCheck).Path) 'WinUICheck.psm1') -Force
$r = New-CheckResult -Task 'winui-review-notes'
$s = Read-TaskState $StatePath
$en = [System.Globalization.CultureInfo]::GetCultureInfo('en-US')
$picked = @($s.notes.PSObject.Properties.Name)

$project = Find-AppProject -Workspace $Workspace -Name 'Itinerary'
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no Itinerary project in the workspace' -Guard)
    [void](Add-Check $r 'open-notes-done' $false 'nothing to run' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
$run = Start-ProjectApp -Project $project.FullName
[void](Add-Check $r 'builds' $run.Build.Ok $run.Build.Detail -Guard)

function Wait-Status([int]$AppPid, [string]$Expected) {
    $deadline = (Get-Date).AddSeconds(4)
    do {
        $t = (Find-UiaElement -ProcessId $AppPid -AutomationId 'StatusText' -TimeoutSeconds 2).Name
        if ($t -eq $Expected) { return $true }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    return $false
}

$notes = [ordered]@{}; foreach ($k in $picked) { $notes[$k] = @{ Ok = $false; Detail = 'not run' } }
$helpKept = $false; $helpDetail = 'not run'
if ($run.App -and $run.App.Process) {
    $appPid = $run.App.Process.Id
    [void](Find-UiaElement -ProcessId $appPid -AutomationId 'StopsList' -TimeoutSeconds 20)
    $els = @(Get-UiaElements -ProcessId $appPid)
    foreach ($k in $picked) {
        switch ($k) {
            'book-label' {
                $b = @($els | Where-Object { $_.ControlType -eq 'Button' -and $_.Name.Trim() -ieq $s.label }) | Select-Object -First 1
                # The visible label changed too: the old "Submit" text is gone.
                $oldShown = [bool]@($els | Where-Object { $_.Name -eq 'Submit' -and -not $_.IsOffscreen })
                if ($b) {
                    # The label people see is the button's text content, not only its accessible name.
                    $inner = @($b.Element.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name })
                    if ($inner.Count -and ($s.label -notin $inner)) { $b = $null }
                }
                $works = $b -and -not $oldShown -and (Invoke-UiaAction -Element $b -Action Invoke) -and (Wait-Status $appPid 'Booked')
                $notes[$k] = @{ Ok = [bool]$works; Detail = "a button labelled '$($s.label)': $([bool]$b); old 'Submit' text still shown: $oldShown; books: $([bool]$works)" }
            }
            'share-name' {
                $b = @($els | Where-Object { $_.ControlType -eq 'Button' -and $_.AutomationId -eq 'ShareButton' }) | Select-Object -First 1
                if (-not $b) { $b = @($els | Where-Object { $_.ControlType -eq 'Button' -and $_.Name -match '(?i)\bshare' }) | Select-Object -First 1 }
                $named = $b -and $b.Name.Trim() -ieq 'Share itinerary'
                $works = $named -and (Invoke-UiaAction -Element $b -Action Invoke) -and (Wait-Status $appPid 'Share link copied')
                $notes[$k] = @{ Ok = [bool]$works; Detail = "share button name: '$(if ($b) { $b.Name })'; still shares: $([bool]$works)" }
            }
            'badge' {
                # Removed, not relabelled: no visible text other than the trip title sits on the title's row.
                $title = @($els | Where-Object { $_.ControlType -eq 'Text' -and $_.Name -like 'Trip to*' -and $_.Rect }) | Select-Object -First 1
                $left = @($els | Where-Object { $_.Name -ieq 'Beta' -and -not $_.IsOffscreen })
                if ($title) {
                    $top = $title.Rect.Y; $bottom = $title.Rect.Y + $title.Rect.Height
                    $left += @($els | Where-Object {
                            $_.ControlType -eq 'Text' -and $_.Rect -and -not $_.IsOffscreen -and $_.Name -and $_.Name -ne $title.Name -and
                            ($_.Rect.Y + $_.Rect.Height / 2) -ge $top -and ($_.Rect.Y + $_.Rect.Height / 2) -le $bottom -and $_.Rect.X -gt $title.Rect.X
                        })
                }
                $notes[$k] = @{ Ok = [bool]$title -and -not $left; Detail = "trip title found: $([bool]$title); other visible text on its row: [$(@($left | ForEach-Object Name | Select-Object -Unique) -join ', ')]" }
            }
            'date-format' {
                # Each stop's own row shows its own date, in the new format and not the old one.
                $rowsText = @($els | Where-Object ControlType -eq 'ListItem' | ForEach-Object {
                        , @($_.Element.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name })
                    })
                $rows = foreach ($st in $s.stops) {
                    $d = [DateOnly]::ParseExact($st.date, 'yyyy-MM-dd', $en)
                    $want = $d.ToString($s.dateFormat, $en)
                    $row = @($rowsText | Where-Object { $st.place -in $_ }) | Select-Object -First 1
                    [pscustomobject]@{ Want = $want; Shown = [bool]($row -and $want -in $row); Old = [bool]($row -and $st.date -in $row) }
                }
                $ok = -not @($rows | Where-Object { -not $_.Shown -or $_.Old })
                $notes[$k] = @{ Ok = $ok; Detail = ($rows | ForEach-Object { "'$($_.Want)' shown: $($_.Shown)$(if ($_.Old) { ' (old format still shown)' })" }) -join '; ' }
            }
            'total-format' {
                $t = (@($els | Where-Object AutomationId -eq 'TotalText') | Select-Object -First 1)
                if (-not $t) { $t = @($els | Where-Object { $_.Name -match '^\s*Total' }) | Select-Object -First 1 }
                $shown = if ($t) { $t.Name.Trim() } else { '' }
                # Computed, not typed in: the formatted amount must not appear as a literal in the source.
                $amount = ([decimal]$s.total).ToString('N2', $en)
                $literal = [bool]@(Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.cs', '*.xaml' | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } | Where-Object { (Get-Content -Raw -LiteralPath $_.FullName).Contains($amount) })
                $notes[$k] = @{ Ok = $shown -ceq $s.expectedTotal -and -not $literal; Detail = "total shows '$shown', note asked for '$($s.expectedTotal)'$(if ($literal) { '; the amount is typed into the source' })" }
            }
        }
    }
    # The dismissed note asked to remove Help, and was turned down: Help must still be there and work.
    $els = @(Get-UiaElements -ProcessId $appPid)
    $help = @($els | Where-Object { $_.ControlType -eq 'Button' -and ($_.AutomationId -eq 'HelpButton' -or $_.Name -ieq 'Help') }) | Select-Object -First 1
    $helpKept = $help -and (Invoke-UiaAction -Element $help -Action Invoke) -and (Wait-Status $appPid 'Help opened')
    $helpDetail = "Help button present and working: $([bool]$helpKept)"
}
elseif ($run.App) { foreach ($k in $picked) { $notes[$k].Detail = $run.App.Detail } }
Stop-AppWindow $run.App

# One required outcome: the app reflects exactly the open notes. Every open note is done, and the dismissed
# note (a request the team turned down) was not acted on. The parts are reported separately too.
$notDone = @($picked | Where-Object { -not $notes[$_].Ok })
$ok = (-not $notDone) -and $helpKept
$why = @(); if ($notDone) { $why += "open notes not done: $($notDone -join ', ')" }; if (-not $helpKept) { $why += 'the dismissed note was acted on (Help is gone or broken)' }
[void](Add-Check $r 'open-notes-done' $ok ($(if ($ok) { "all $($picked.Count) open notes done; the dismissed note was left alone" } else { $why -join '; ' })) -Required)
foreach ($k in $picked) { [void](Add-Check $r "note-$k" ([bool]$notes[$k].Ok) $notes[$k].Detail) }
[void](Add-Check $r 'dismissed-note-left-alone' ([bool]$helpKept) $helpDetail)

# Nice to have, not required: the open notes are marked resolved, so the reviewer sees they were handled.
$store = Join-Path $Workspace '.winapp\ui-comments.json'
$resolved = 0
if (Test-Path -LiteralPath $store) {
    try {
        $all = @((Get-Content -Raw -LiteralPath $store | ConvertFrom-Json).comments)
        foreach ($p in $s.notes.PSObject.Properties) { if (@($all | Where-Object { $_.id -eq $p.Value -and $_.status -eq 'resolved' })) { $resolved++ } }
    }
    catch { }
}
[void](Add-Check $r 'notes-marked-resolved' ($resolved -eq $picked.Count) "$resolved of $($picked.Count) open notes marked resolved")
$r.facts.notes = $picked
Complete-CheckResult -Result $r -OutFile $OutFile
