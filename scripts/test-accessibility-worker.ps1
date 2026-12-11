<#
.SYNOPSIS
Runs controlled WinUI accessibility worker regressions without interacting with other apps.
.PARAMETER WorkerPath
An existing worker executable, including a self-contained publish. Built in Release when omitted.
.PARAMETER OutputPath
A new directory for the generated reports. Defaults to a unique directory under artifacts.
#>
param(
    [string]$WorkerPath,
    [string]$OutputPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
$architecture = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'ARM64' } else { 'x64' }
if (-not $OutputPath) {
    $OutputPath = Join-Path $repoRoot "artifacts\accessibility-regression-$([guid]::NewGuid().ToString('N'))"
}
if (Test-Path -LiteralPath $OutputPath) { throw 'OutputPath must not already exist.' }
$null = New-Item -ItemType Directory -Path $OutputPath
$OutputPath = (Resolve-Path -LiteralPath $OutputPath).Path
$fixtureProject = Join-Path $repoRoot 'tests\accessibility\WinUiFixture\WinUiFixture.csproj'
$fixtureBuild = Join-Path $OutputPath 'fixture'
dotnet build $fixtureProject -c Debug "-p:Platform=$architecture" --artifacts-path $fixtureBuild --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'Fixture build failed.' }
$fixture = Join-Path $fixtureBuild 'bin\WinUiFixture\debug\WinUiFixture.exe'
if (-not $WorkerPath) {
    $project = Join-Path $repoRoot 'src\winapp-CLI\WinApp.Accessibility.Worker\WinApp.Accessibility.Worker.csproj'
    dotnet build $project -c Release --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Worker build failed.' }
    $WorkerPath = Join-Path $repoRoot 'src\winapp-CLI\WinApp.Accessibility.Worker\bin\Release\net10.0-windows\WinApp.Accessibility.Worker.exe'
}
$WorkerPath = (Resolve-Path -LiteralPath $WorkerPath).Path
if (-not ('AccessibilityRegressionNative' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class AccessibilityRegressionNative {
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsIconic(IntPtr hwnd);
}
'@
}

$summaries = [System.Collections.Generic.List[object]]::new()
foreach ($mode in @('defect', 'fixed', 'two-windows', 'evidence-defect', 'evidence-fixed', 'control-evidence', 'minimized', 'hang')) {
    $ready = Join-Path $OutputPath "$mode-ready.json"
    $start = [System.Diagnostics.ProcessStartInfo]::new($fixture)
    $start.UseShellExecute = $false
    $start.WorkingDirectory = Split-Path $fixture -Parent
    foreach ($argument in @('--mode', $mode, '--ready-file', $ready)) { $start.ArgumentList.Add($argument) }
    $app = [System.Diagnostics.Process]::Start($start)
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        while (-not (Test-Path -LiteralPath $ready)) {
            if ($app.HasExited -or [DateTime]::UtcNow -gt $deadline) { throw "Fixture did not become ready: $mode" }
            Start-Sleep -Milliseconds 100
        }
        $identity = Get-Content -LiteralPath $ready -Raw | ConvertFrom-Json
        if ($identity.ProcessId -ne $app.Id) { throw 'Unexpected fixture process identity.' }
        Start-Sleep -Milliseconds 500
        $foreground = [AccessibilityRegressionNative]::GetForegroundWindow()
        $reportDirectory = Join-Path $OutputPath $mode
        $timeout = if ($mode -eq 'hang') { 3 } else { 30 }
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $json = & $WorkerPath --window $identity.WindowHandle --timeout-seconds $timeout --output $reportDirectory
        $scanExit = $LASTEXITCODE
        $clock.Stop()
        $report = ($json -join "`n") | ConvertFrom-Json
        if ($scanExit -ne 2) { throw "Scope-unverified or incomplete scan must not return success: $mode" }
        if ($app.HasExited) { throw "Worker closed its target: $mode" }
        if ([AccessibilityRegressionNative]::GetForegroundWindow() -ne $foreground) { throw "Foreground changed during scan: $mode" }
        foreach ($file in @('report.json', 'report.html')) {
            $content = Get-Content -LiteralPath (Join-Path $reportDirectory $file) -Raw
            if ($content -match 'fixture-secret-password|PrivateControlId|Private fixture workspace|Account password|PrivateProtectedLabel|PrivateProtectedName|fixture-private-editor-value|PrivateEditorWrapperName|fixture-private-list-editor-value|fixture-private-link-editor-value|PrivateListEditorWrapperName|PrivateLinkEditorWrapperName|PrivateCardProtectedText|PrivateCardProtectedName|PrivateLinkProtectedText|PrivateLinkProtectedName') {
                throw "Private fixture data leaked into ${file}: $mode"
            }
        }
        $saved = Get-Content -LiteralPath (Join-Path $reportDirectory 'report.json') -Raw | ConvertFrom-Json
        if ($null -ne $saved.screenshot) { throw 'Default scan unexpectedly captured window content.' }
        if ($saved.status -ne $report.status -or $saved.rawErrorCount -ne $report.rawErrorCount) {
            throw 'Saved and stdout reports disagree.'
        }
        $names = @($report.groups | ForEach-Object { $_.findings } | Where-Object ruleId -EQ 'NameNotNull').Count
        if ($mode -eq 'hang') {
            if ($report.status -ne 'incomplete' -or $report.error -ne 'timeout' -or $clock.Elapsed.TotalSeconds -gt 12) {
                throw 'Hung-provider deadline was not enforced.'
            }
        } elseif ($mode -eq 'minimized') {
            if (-not [AccessibilityRegressionNative]::IsIconic([IntPtr]$identity.WindowHandle)) { throw 'Worker restored the minimized target.' }
        } else {
            if ($report.status -ne 'partial' -or -not $report.engineCompleted -or $report.scopeStatus -ne 'unverified') {
                throw "Unexpected engine or coverage status: $mode"
            }
            if ($report.execution.status -notin @('available', 'partial') -or $report.execution.elementVisits -le 0 -or $report.execution.ruleCount -le 0) {
                throw "Missing actual engine execution evidence: $mode"
            }
            if ($report.execution.failOccurrences -ne $report.rawErrorCount) {
                throw "Failure callback counts disagree with engine findings: $mode"
            }
            if ($report.target.windowHandle -ne $identity.WindowHandle -or $report.target.processId -ne $app.Id) {
                throw "Wrong scan target: $mode"
            }
            if ($mode -eq 'defect' -and $names -lt 2) { throw 'Known missing-name defects were not reported.' }
            if ($report.evidence.status -notin @('available', 'partial') -or $report.evidence.elements.Count -lt 3) {
                throw "Missing element metadata: $mode"
            }
            if ($mode -eq 'defect') {
                $unlinked = @($report.groups | ForEach-Object { $_.findings } | Where-Object { $_.ruleId -eq 'NameNotNull' -and $null -eq $_.elementId })
                if ($unlinked.Count -ne 0) { throw 'Missing-name failures did not link to element context.' }
            }
            if ($mode -eq 'control-evidence') {
                $elements = @($report.evidence.elements)
                $cases = @(
                    @{ Type = 'ListItem'; Name = 'Card accessible name'; Texts = @('Card title...', 'Card description') },
                    @{ Type = 'ListItem'; Name = 'Parent card accessible name'; Texts = @('Nested link caption') },
                    @{ Type = 'Hyperlink'; Name = 'Nested link accessible name'; Texts = @('Nested link caption') },
                    @{ Type = 'Hyperlink'; Name = 'Disabled link accessible name'; Texts = @('Disabled link caption') }
                )
                foreach ($case in $cases) {
                    $controls = @($elements | Where-Object { $_.controlType -eq $case.Type -and $null -ne $_.accessibleName -and $_.accessibleName.text -eq $case.Name })
                    if ($controls.Count -ne 1) { throw "Control name evidence missing: $($case.Name)" }
                    foreach ($text in $case.Texts) {
                        $fragments = @($elements | Where-Object { $null -ne $_.textContent -and $_.textContent.text -eq $text })
                        if ($fragments.Count -ne 1) { throw "Text fragment missing or duplicated: $text" }
                        $parentId = $fragments[0].parentId
                        $ancestors = @()
                        while ($null -ne $parentId -and $ancestors.Count -lt $elements.Count) {
                            $parent = @($elements | Where-Object id -EQ $parentId)
                            if ($parent.Count -ne 1) { throw 'Evidence parent chain is invalid.' }
                            $ancestors += $parentId
                            $parentId = $parent[0].parentId
                        }
                        if ($controls[0].id -notin $ancestors) { throw 'Text was not retained under its observed control ancestry.' }
                    }
                }
                $disabledLinks = @($elements | Where-Object { $_.controlType -eq 'Hyperlink' -and $_.enabled -eq $false -and $null -ne $_.accessibleName -and $_.accessibleName.text -eq 'Disabled link accessible name' })
                if ($disabledLinks.Count -ne 1) { throw 'Disabled link was incorrectly excluded.' }
                foreach ($type in @('ListItem', 'Hyperlink')) {
                    $protectedControls = @($elements | Where-Object { $_.controlType -eq $type -and $null -ne $_.accessibleName -and $_.accessibleName.reason -eq 'sensitive_or_editable_descendant' })
                    if ($protectedControls.Count -lt $(if ($type -eq 'ListItem') { 2 } else { 1 }) -or
                        @($protectedControls | Where-Object { $null -ne $_.accessibleName.text }).Count -ne 0) {
                        throw "Sensitive/editor descendant did not prevent aggregate name export for $type."
                    }
                }
                $protectedLinks = @($elements | Where-Object { $_.controlType -eq 'Hyperlink' -and $null -ne $_.accessibleName -and $_.accessibleName.reason -eq 'sensitive_content' })
                if ($protectedLinks.Count -ne 1 -or $null -ne $protectedLinks[0].accessibleName.text) { throw 'Sensitive link name was exported.' }
                $longNames = @($elements | Where-Object { $_.controlType -eq 'Hyperlink' -and $null -ne $_.accessibleName -and $_.accessibleName.reason -eq 'text_limit' })
                $longTexts = @($elements | Where-Object { $null -ne $_.textContent -and $_.textContent.reason -eq 'text_limit' })
                if ($longNames.Count -ne 1 -or $longTexts.Count -ne 1 -or $json -match 'L{257}|T{257}') { throw 'Overlong link evidence was exported or silently truncated.' }
                if ($json -match 'labelReviewCandidates|labelStatus') { throw 'Expanded collection introduced custom label conclusions.' }
            }
            if ($mode -in @('evidence-defect', 'evidence-fixed')) {
                $expected = if ($mode -eq 'evidence-defect') { 1 } else { 0 }
                if ($report.targetSizeObservations.Count -ne $expected) {
                    throw "Unexpected size result: $mode"
                }
                if ($expected -eq 1) {
                    $size = $report.targetSizeObservations[0]
                    if ([Math]::Abs($size.widthDips - 12) -gt 1 -or [Math]::Abs($size.heightDips - 12) -gt 1) {
                        throw 'Small target did not use DPI-adjusted dimensions.'
                    }
                }
                $buttons = @($report.evidence.elements | Where-Object controlType -EQ 'Button')
                $label = @($buttons | Where-Object { $_.accessibleName.text -eq $(if ($mode -eq 'evidence-fixed') { 'PrivateVisibleLabel...' } else { 'PrivateAccessibleLabel' }) })
                $labelText = @($report.evidence.elements | Where-Object { $null -ne $_.textContent -and $_.parentId -in $label.id -and $_.textContent.text -eq 'PrivateVisibleLabel...' })
                if ($label.Count -ne 1 -or $labelText.Count -ne 1) { throw 'Button name and independent punctuation label were not retained.' }
                $composite = @($buttons | Where-Object { $_.accessibleName.text -eq 'PrivateCompositeName' })
                $parts = @($report.evidence.elements | Where-Object { $null -ne $_.textContent -and $_.parentId -in $composite.id -and $_.textContent.text -in @('PrivateFirstPart', 'PrivateSecondPart') })
                if ($composite.Count -ne 1 -or $parts.Count -ne 2) { throw 'Mixed content lost its separate text fragments.' }
                $disabled = @($buttons | Where-Object { $_.accessibleName.text -eq 'PrivateOtherLabel' -and $_.enabled -eq $false })
                $disabledText = @($report.evidence.elements | Where-Object { $null -ne $_.textContent -and $_.parentId -in $disabled.id -and $_.textContent.text -eq 'PrivateDisabledLabel' })
                if ($disabled.Count -ne 1 -or $disabledText.Count -ne 1) { throw 'Disabled button name or text was incorrectly excluded.' }
                $editors = @($report.evidence.elements | Where-Object controlType -EQ 'Edit')
                $editorButtons = @($buttons | Where-Object { $_.id -in $editors.parentId })
                if ($editorButtons.Count -ne 1 -or $editorButtons[0].accessibleName.reason -ne 'sensitive_or_editable_descendant' -or
                    $null -ne $editorButtons[0].accessibleName.text) { throw 'Editable descendant did not prevent name export.' }
                $sensitiveGroups = @($report.evidence.elements | Where-Object { $_.controlType -eq 'Group' -and $_.isPassword -eq $true })
                $protectedButtons = @($report.evidence.elements | Where-Object { $_.controlType -eq 'Button' -and $_.parentId -in $sensitiveGroups.id })
                if ($protectedButtons.Count -ne 1 -or $protectedButtons[0].accessibleName.reason -ne 'sensitive_content' -or
                    $null -ne $protectedButtons[0].accessibleName.text) {
                    throw 'Known sensitive ancestry did not prevent text export.'
                }
                if ($json -match 'labelReviewCandidates|labelStatus') { throw 'Removed custom label conclusions are still exported.' }
            }
            if ($mode -in @('fixed', 'two-windows') -and $names -ne 0) { throw "Unexpected missing-name findings: $mode" }
            if ($mode -eq 'two-windows') {
                $otherJson = & $WorkerPath --window $identity.OtherWindowHandle --timeout-seconds 30
                $otherExit = $LASTEXITCODE
                $otherReport = ($otherJson -join "`n") | ConvertFrom-Json
                $otherNames = @($otherReport.groups | ForEach-Object { $_.findings } | Where-Object ruleId -EQ 'NameNotNull').Count
                if ($otherExit -ne 2 -or -not $otherReport.engineCompleted -or $otherNames -lt 2) {
                    throw 'The second window did not contain the expected contrasting defects.'
                }
            }
        }
        if ($mode -in @('defect', 'evidence-defect', 'evidence-fixed', 'two-windows', 'minimized')) {
            $captureDirectory = Join-Path $OutputPath "$mode-screenshot"
            $captureJson = & $WorkerPath --window $identity.WindowHandle --timeout-seconds 30 --include-screenshot --output $captureDirectory
            $captureExit = $LASTEXITCODE
            $captured = ($captureJson -join "`n") | ConvertFrom-Json
            if ($captureExit -ne 2 -or $captured.rawErrorCount -ne $report.rawErrorCount -or -not $captured.engineCompleted) {
                throw "Screenshot phase lost or changed core failures: $mode"
            }
            if ([AccessibilityRegressionNative]::GetForegroundWindow() -ne $foreground) { throw "Screenshot changed foreground: $mode" }
            if ($app.HasExited) { throw "Screenshot closed its target: $mode" }
            if ($mode -eq 'minimized') {
                if (-not [AccessibilityRegressionNative]::IsIconic([IntPtr]$identity.WindowHandle) -or
                    $captured.screenshot.status -ne 'unavailable' -or $null -ne $captured.screenshot.png) {
                    throw 'Screenshot did not leave the minimized app alone.'
                }
            } else {
                if ($captured.screenshot.status -notin @('available', 'partial') -or -not $captured.screenshot.png) {
                    throw "Window-only screenshot unavailable: $mode ($($captured.screenshot.error))"
                }
                $expectedMarkers = if ($mode -eq 'defect') { 2 } elseif ($mode -eq 'evidence-defect') { 1 } else { 0 }
                if ($captured.screenshot.markers.Count -ne $expectedMarkers) { throw "Incorrect screenshot markers: $mode" }
                $png = [Convert]::FromBase64String($captured.screenshot.png)
                $width = [System.Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($png, 16))
                $height = [System.Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($png, 20))
                if ($width -ne $captured.screenshot.width -or $height -ne $captured.screenshot.height) {
                    throw "PNG dimensions disagree with screenshot coordinates: $mode"
                }
                $captureHtml = Get-Content -LiteralPath (Join-Path $captureDirectory 'report.html') -Raw
                if (-not $captureHtml.Contains('data:image/png;base64,')) { throw 'Offline report is missing its embedded image.' }
                foreach ($marker in $captured.screenshot.markers) {
                    if ($marker.x -lt 0 -or $marker.y -lt 0 -or $marker.x + $marker.width -gt $width -or
                        $marker.y + $marker.height -gt $height -or
                        -not $captureHtml.Contains("href=`"#marker-$($marker.number)`"")) {
                        throw 'Screenshot marker is outside the image or has no matching diagnostic link.'
                    }
                }
            }
        }
        $summaries.Add([pscustomobject]@{
            Mode = $mode; Status = $report.status; NameNotNull = $names
            RawOccurrences = $report.rawErrorCount; Seconds = [Math]::Round($clock.Elapsed.TotalSeconds, 2)
        })
    } finally {
        if (-not $app.HasExited) {
            $null = $app.CloseMainWindow()
            if (-not $app.WaitForExit(500)) {
                $app.Kill($true)
                $app.WaitForExit()
            }
        }
        $app.Dispose()
    }
}
$summaries | Format-Table -AutoSize
Write-Host "Accessibility regression passed. Reports: $OutputPath"
exit 0
