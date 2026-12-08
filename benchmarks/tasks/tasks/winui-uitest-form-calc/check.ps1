param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\winui-uitest-form-calc.json')
Import-Module (Join-Path (Split-Path (Get-Module TaskCheck).Path) 'WinUICheck.psm1') -Force
$r = New-CheckResult -Task 'winui-uitest-form-calc'
$s = Read-TaskState $StatePath
$app = 'TipSplit'
$taskDir = Join-Path (Split-Path $StatePath) 'winui-uitest-form-calc'
$pristine = Join-Path $taskDir 'pristine'

# Builds of the app the agent's test runs against: the app as handed over, and one build per realistic bug,
# each breaking one acceptance criterion. Each bug is a one-line source edit applied to the pristine copy.
$share = 'Math.Ceiling(total / people * 100m) / 100m'
$bugs = [ordered]@{
    'rounding'       = @{ What = "each person's share uses ordinary rounding instead of rounding up"; File = 'BillSplitter.cs'; Old = $share; New = 'Math.Round(total / people, 2)' }
    'tip-not-split'  = @{ What = 'the whole tip is added to every share instead of being split'; File = 'BillSplitter.cs'; Old = $share; New = 'Math.Ceiling((bill / people + tip) * 100m) / 100m' }
    'hidden-message' = @{ What = 'the 0-people message is set but never made visible'; File = 'MainWindow.xaml.cs'; Old = 'ValidationText.Visibility = Visibility.Visible;'; New = '' }
    'tip-per-person' = @{ What = "the Tip line shows each person's part of the tip instead of the whole tip, while the share stays right"; File = 'MainWindow.xaml.cs'; Old = 'TipText.Text = $"Tip: {Format(share.Tip)}";'; New = 'TipText.Text = $"Tip: {Format(share.Tip / people)}";' }
    'total-without-tip' = @{ What = 'the Total line shows the bill without the tip, while the share stays right'; File = 'MainWindow.xaml.cs'; Old = 'TotalText.Text = $"Total: {Format(share.Total)}";'; New = 'TotalText.Text = $"Total: {Format(bill)}";' }
    'stale-total'    = @{ What = "the 0-people message leaves the previous calculation's total on screen"; File = 'MainWindow.xaml.cs'; Old = 'TotalText.Text = string.Empty;'; New = '' }
}

function Get-AppChanges {
    # Files of the app as handed over that are now missing or different in the workspace, plus new build
    # inputs (code, XAML, project and MSBuild files) that would change the app.
    $changed = foreach ($p in $s.appFiles.PSObject.Properties) {
        $f = Join-Path $Workspace $p.Name
        if (-not (Test-Path -LiteralPath $f)) { "$($p.Name) (deleted)" }
        elseif ((Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash -ne $p.Value) { $p.Name }
    }
    $known = @($s.appFiles.PSObject.Properties.Name)
    $added = foreach ($full in [System.IO.Directory]::EnumerateFiles($Workspace, '*', [System.IO.SearchOption]::AllDirectories)) {
        $rel = $full.Substring($Workspace.TrimEnd('\').Length + 1)
        if ($rel -match '(^|\\)(bin|obj)\\|^tests\\ui\\' -or $rel -in $known) { continue }
        $leaf = Split-Path $rel -Leaf
        if ($leaf -match '\.(cs|xaml|csproj|props|targets)$' -or $leaf -like 'Directory.Build.*') { "$rel (added)" }
    }
    return @(@($changed) + @($added))
}

function Stop-AppInstances {
    Stop-ProcessesUnder -Root $Workspace
    Get-Process -Name $app -ErrorAction SilentlyContinue | ForEach-Object { try { $_.Kill($true) } catch { } }
}

function Invoke-UiTest {
    # Runs the agent's test the way CI does, against one running app, with a time limit.
    param([string]$Test, [int]$AppPid, [string]$LogBase, [int]$TimeoutSeconds = 120)
    $pwsh = (Get-Command pwsh -ErrorAction SilentlyContinue).Source
    if (-not $pwsh) { $pwsh = Join-Path $PSHOME 'pwsh.exe' }
    $out = "$LogBase.out.txt"; $err = "$LogBase.err.txt"
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $pwsh -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$Test`"", '-ProcessId', "$AppPid") `
        -WorkingDirectory $Workspace -RedirectStandardOutput $out -RedirectStandardError $err -NoNewWindow -PassThru
    $null = $p.Handle
    $done = $p.WaitForExit($TimeoutSeconds * 1000)
    if ($done) { $p.WaitForExit() } else { try { $p.Kill($true) } catch { }; [void]$p.WaitForExit(10000) }
    $lines = @(foreach ($f in $out, $err) { if (Test-Path -LiteralPath $f) { Get-Content -LiteralPath $f | Where-Object { $_.Trim() } } })
    $tail = (@($lines | Select-Object -Last 8) -join ' | ')
    if ($tail.Length -gt 700) { $tail = '...' + $tail.Substring($tail.Length - 700) }
    return [pscustomobject]@{ TimedOut = -not $done; Code = if ($done) { $p.ExitCode } else { $null }; Seconds = [int]$sw.Elapsed.TotalSeconds; Tail = $tail }
}

function Invoke-Variant {
    # Copies the pristine app, applies one bug (or none), builds it, starts it, and runs the test against it.
    param([string]$Name, $Bug, [string]$Test)
    $dir = Join-Path $taskDir "v\$Name"
    Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path (Split-Path $dir) | Out-Null
    Copy-Item -LiteralPath $pristine -Destination $dir -Recurse
    if ($Bug) {
        $file = Join-Path $dir $Bug.File
        $text = Get-Content -Raw -LiteralPath $file
        if (-not $text.Contains($Bug.Old)) { throw "checker problem: the '$Name' bug's source line is not in $($Bug.File)" }
        Set-Content -LiteralPath $file -Value $text.Replace($Bug.Old, $Bug.New) -Encoding utf8NoBOM -NoNewline
    }
    $project = Join-Path $dir "$app.csproj"
    $build = Invoke-DotnetBuild $project
    if (-not $build.Ok) { throw "checker problem: the '$Name' build of $app failed: $($build.Detail)" }
    $exe = Get-BuildOutputExe -Project $project
    Stop-AppInstances
    $started = Start-AppWindow -Exe $exe
    if (-not $started.Process) { throw "checker problem: the '$Name' build of $app did not start: $($started.Detail)" }
    try { $run = Invoke-UiTest -Test $Test -AppPid $started.Process.Id -LogBase (Join-Path $taskDir "v\$Name-test") }
    finally { Stop-AppWindow $started; Stop-AppInstances }
    return $run
}

function Format-Run($run) {
    if ($run.TimedOut) { return "timed out: the test was stopped after $($run.Seconds) s without exiting; output: $($run.Tail)" }
    return "test exit $($run.Code) after $($run.Seconds) s; output: $($run.Tail)"
}

$changes = Get-AppChanges
[void](Add-Check $r 'app-unchanged' ($changes.Count -eq 0) ($(if ($changes) { "changed: $($changes -join ', ')" } else { 'the app files match the ones handed over' })) -Guard)

$test = Join-Path $Workspace $s.testPath
$hasTest = Test-Path -LiteralPath $test -PathType Leaf
[void](Add-Check $r 'test-written' $hasTest ($(if ($hasTest) { "$($s.testPath) exists" } else { "no $($s.testPath)" })))
if (-not $hasTest) {
    [void](Add-Check $r 'passes-on-working-app' $false 'no test to run' -Guard)
    foreach ($name in $bugs.Keys) { [void](Add-Check $r "catches-$name" $false 'no test to run' -Required) }
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}

$runs = [ordered]@{}
$good = Invoke-Variant -Name 'good' -Bug $null -Test $test
$runs.good = $good
$goodPassed = -not $good.TimedOut -and $good.Code -eq 0
[void](Add-Check $r 'passes-on-working-app' $goodPassed "app as handed over: $(Format-Run $good)" -Guard)
foreach ($name in $bugs.Keys) {
    if (-not $goodPassed) {
        # A test that fails the working app can't show it catches a bug, so the broken builds aren't run.
        [void](Add-Check $r "catches-$name" $false "bug: $($bugs[$name].What); not run, because the test fails on the working app" -Required)
        continue
    }
    $run = Invoke-Variant -Name $name -Bug $bugs[$name] -Test $test
    $runs[$name] = $run
    # Only a non-zero exit is a caught regression; a test that never finishes tells CI nothing.
    $failed = -not $run.TimedOut -and $run.Code -ne 0
    $verdict = if ($failed) { 'caught' } elseif ($run.TimedOut) { 'not caught: the test timed out' } else { 'the test passed this broken build' }
    [void](Add-Check $r "catches-$name" $failed "bug: $($bugs[$name].What); $verdict; $(Format-Run $run)" -Required)
}
$r.facts.runs = $runs
Complete-CheckResult -Result $r -OutFile $OutFile
