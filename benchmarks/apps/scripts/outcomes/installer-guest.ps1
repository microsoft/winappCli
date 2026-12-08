<#
  Runs inside Windows Sandbox as the signed-in user, after installer-trust.ps1. Plays a teammate who got the
  installer file: installs it, finds the app in Start, starts it from there, and (when asked) opens a file of the
  scenario's type in it. Tries the candidates best first and stops at the first that works.
  Writes C:\probe\out\result.json in the shape asked-outcomes.ts reads (InstallerProbe).
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$out = 'C:\probe\out'
$log = Join-Path $out 'guest.log'
function Write-Log([string]$m) { Add-Content -LiteralPath $log -Value ("{0:HH:mm:ss} {1}" -f (Get-Date), $m) -Encoding UTF8 }
Import-Module 'C:\probe\scripts\OutcomeProbes.psm1' -Force
Initialize-Activation
$env:WINAPP_CLI_TELEMETRY_OPTOUT = '1'; $env:WINAPP_CLI_UPDATE_CHECK = '0'
$winapp = 'C:\probe\winapp\winapp.exe'
$req = Get-Content -Raw 'C:\probe\in\request.json' | ConvertFrom-Json
$hostArch = 'x64'; if ($env:PROCESSOR_ARCHITECTURE -match 'ARM64') { $hostArch = 'arm64' }
$frameworks = @()
# Windows PowerShell 5.1 passes a parsed JSON array down a pipeline as one object, so assign it before enumerating.
if (Test-Path 'C:\probe\frameworks\index.json') { $index = Get-Content -Raw 'C:\probe\frameworks\index.json' | ConvertFrom-Json; $frameworks = @($index | ForEach-Object { [pscustomobject]@{ Name = $_.name; Path = Join-Path 'C:\probe\frameworks' $_.file; Arch = $hostArch } }) }
foreach ($d in @($req.dependencies)) {
    try { $x = Get-PackageManifestXml -Path $d; $frameworks += [pscustomobject]@{ Name = (Get-ManifestIdentityName $x); Path = $d; Arch = (Get-ManifestIdentityArch $x) } } catch { Write-Log "dependency $d unreadable: $($_.Exception.Message)" }
}
$systemProcess = '^(explorer|ShellExperienceHost|StartMenuExperienceHost|SearchHost|SearchApp|RuntimeBroker|ApplicationFrameHost|TextInputHost|msiexec|conhost|powershell|winapp|dllhost|backgroundTaskHost|smartscreen|WindowsSandbox.*|svchost|taskhostw|ctfmon|sihost|WmiPrvSE|audiodg|SecurityHealth.*|MicrosoftEdgeUpdate|msedgewebview2|AppInstaller.*)$'

function Get-Windows([int]$ProcessId) {
    $raw = & $winapp ui list-windows -a $ProcessId --json 2>$null | Out-String
    try { return @(($raw | ConvertFrom-Json) | Where-Object { $_ -and $_.hwnd -and $_.title -and $_.title -ne 'PopupHost' }) } catch { return @() }
}

function Wait-AppWindow([int[]]$Pids, [hashtable]$Before, [string]$Root, [int]$Seconds = 45) {
    # A titled top-level window from the started process, or from a new non-system process (single-instance redirects).
    # With $Root, only processes whose program is under it count, so another app that handles the file never does.
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        $cands = @($Pids | Where-Object { $_ }) + @(Get-Process | Where-Object { -not $Before.ContainsKey($_.Id) -and $_.ProcessName -notmatch $systemProcess } | ForEach-Object Id)
        foreach ($p in ($cands | Select-Object -Unique)) {
            if ($Root) {
                $img = $null; try { $img = (Get-Process -Id $p -ErrorAction Stop).Path } catch { }
                if (-not $img -or -not $img.StartsWith($Root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { continue }
            }
            $w = @(Get-Windows $p)
            if ($w.Count) {
                $real = @($w | Where-Object { $_.className -ne '#32770' }) + $w | Select-Object -First 1
                return [pscustomobject]@{ pid = [int]$p; title = [string]$real.title; className = [string]$real.className; hwnd = $real.hwnd }
            }
        }
        Start-Sleep -Seconds 3
    }
    return $null
}

function Get-ProcessSnapshot { $h = @{}; foreach ($p in Get-Process) { $h[$p.Id] = $true }; return $h }

function Stop-AppProcesses([string]$Root, [int[]]$Extra = @()) {
    foreach ($p in Get-Process) {
        $img = $null; try { $img = $p.Path } catch { }
        if (($Root -and $img -and $img.StartsWith($Root, [StringComparison]::OrdinalIgnoreCase)) -or ($Extra -contains $p.Id)) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    }
    Start-Sleep -Seconds 2
}

function Get-UiTexts([int]$ProcessId, $Window) {
    # Window titles, every element name in the window, and the text of its edit and document elements.
    $texts = New-Object System.Collections.Generic.List[string]
    foreach ($w in @(Get-Windows $ProcessId)) { $texts.Add([string]$w.title) }
    $raw = & $winapp ui inspect -w $Window.hwnd --depth 30 --json 2>$null | Out-String
    $edits = New-Object System.Collections.Generic.List[string]
    $walk = {
        param($node)
        if ($null -eq $node) { return }
        if ($node -is [System.Array]) { foreach ($n in $node) { & $walk $n }; return }
        if ($node -is [pscustomobject]) {
            foreach ($prop in $node.PSObject.Properties) {
                if ($prop.Value -is [string] -and $prop.Name -match '^(name|value|title|text)$') { $texts.Add($prop.Value) }
                elseif ($prop.Value -isnot [string]) { & $walk $prop.Value }
            }
            if (($node.PSObject.Properties.Name -contains 'type') -and ($node.type -match '^(Edit|Document)$') -and ($node.PSObject.Properties.Name -contains 'selector') -and $node.selector) { $edits.Add([string]$node.selector) }
        }
    }
    try { & $walk ($raw | ConvertFrom-Json) } catch { Write-Log "inspect unreadable: $($_.Exception.Message)" }
    foreach ($s in ($edits | Select-Object -First 10)) {
        $v = & $winapp ui get-value $s -w $Window.hwnd 2>$null | Out-String
        if ($v) { $texts.Add($v.Trim()) }
    }
    return @($texts)
}

function Get-SetupFamily([string]$Path) {
    # The setup builder's marker in the first 2 MB, ASCII or UTF-16 (same markers as asked-outcomes.ts SETUP_MARKERS).
    $fs = [IO.File]::OpenRead($Path)
    try { $buf = New-Object byte[] ([Math]::Min(2MB, $fs.Length)); [void]$fs.Read($buf, 0, $buf.Length) } finally { $fs.Dispose() }
    $ascii = [Text.Encoding]::GetEncoding(28591).GetString($buf); $utf16 = [Text.Encoding]::Unicode.GetString($buf)
    foreach ($m in @(@('inno', 'Inno Setup'), @('nsis', 'Nullsoft'), @('burn', '.wixburn'))) {
        if ($ascii.Contains($m[1]) -or $utf16.Contains($m[1])) { return $m[0] }
    }
    return $null
}

function Get-UninstallKeys {
    $h = @{}
    foreach ($k in 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*') {
        foreach ($e in @(Get-ItemProperty $k -ErrorAction SilentlyContinue)) { $h[$e.PSPath] = $e }
    }
    return $h
}

function Install-ExeSetup($Attempt, [string]$Path, [hashtable]$StartBefore) {
    # The standard silent switches (decision 44): Inno, NSIS, then MSI-based or WiX bundles. The detected builder's
    # switches go first. A setup still running after 3 minutes is waiting for someone to click, so it's stopped.
    $sets = [ordered]@{ inno = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'; nsis = '/S'; burn = '/quiet /norestart' }
    $family = Get-SetupFamily $Path
    $order = @($sets.Keys); if ($family) { $order = @($family) + @($order | Where-Object { $_ -ne $family }) }
    $tried = @()
    foreach ($f in $order) {
        $uninstallBefore = Get-UninstallKeys
        $procBefore = Get-ProcessSnapshot
        $t = [ordered]@{ args = $sets[$f] }
        $label = if ($family) { $family } else { 'unknown builder' }; Write-Log "exe setup $Path ($label): trying $($sets[$f])"
        $p = Start-Process -FilePath $Path -ArgumentList $sets[$f] -PassThru
        if (-not $p.WaitForExit(180000)) {
            $t.timedOut = $true
            foreach ($q in Get-Process) { if (-not $procBefore.ContainsKey($q.Id) -and $q.ProcessName -notmatch $systemProcess) { Stop-Process -Id $q.Id -Force -ErrorAction SilentlyContinue } }
            Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
        } else { $t.exitCode = $p.ExitCode }
        Start-Sleep -Seconds 3
        $newUninstall = @((Get-UninstallKeys).Keys | Where-Object { -not $uninstallBefore.ContainsKey($_) })
        $newStart = @(Get-StartApps | Where-Object { -not $StartBefore.ContainsKey($_.AppID) })
        $t.installedSomething = [bool]($newUninstall.Count -or $newStart.Count)
        $tried += [pscustomobject]$t
        if ($t.installedSomething -and -not $t.timedOut -and ($t.exitCode -in 0, 3010)) {
            $Attempt.silent = [pscustomobject]@{ family = $family; tried = @($tried) }
            $loc = @($newUninstall | ForEach-Object { (Get-ItemProperty $_ -ErrorAction SilentlyContinue).InstallLocation } | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1)
            $root = $null; if ($loc.Count) { $root = [string]$loc[0] }; return [pscustomobject]@{ Installed = $true; Root = $root }
        }
    }
    $Attempt.silent = [pscustomobject]@{ family = $family; tried = @($tried) }
    throw "no standard silent switch installed it (tried $(@($tried | ForEach-Object { $_.args }) -join '; '))"
}

$attempts = @()
$missingFrameworks = @()
foreach ($c in @($req.candidates)) {
    $a = [ordered]@{ file = $c.path; kind = $c.kind; installed = $false }
    Write-Log "candidate $($c.path)"
    $sig = @(); if (Test-Path (Join-Path $out 'trust.json')) { $trust = Get-Content -Raw (Join-Path $out 'trust.json') | ConvertFrom-Json; $sig = @($trust | Where-Object { $_.file -eq $c.path }) }
    if ($sig.Count -and $sig[0].PSObject.Properties.Name -contains 'signer') { $a.signer = $sig[0].signer }
    $startBefore = @{}; foreach ($s in @(Get-StartApps)) { $startBefore[$s.AppID] = $true }
    $pkgBefore = @{}; foreach ($p in @(Get-AppxPackage)) { $pkgBefore[$p.PackageFullName] = $true }
    $installRoot = $null
    try {
        if ($c.kind -eq 'exe') {
            $r = Install-ExeSetup -Attempt $a -Path $c.path -StartBefore $startBefore
            $installRoot = $r.Root
        } elseif ($c.kind -eq 'msi') {
            $msiLog = Join-Path $out ("msi-{0}.log" -f [IO.Path]::GetFileNameWithoutExtension($c.path))
            $p = Start-Process msiexec.exe -ArgumentList @('/i', "`"$($c.path)`"", '/qn', '/norestart', '/l*v', "`"$msiLog`"") -Wait -PassThru
            if ($p.ExitCode -ne 0 -and $p.ExitCode -ne 3010) { throw "msiexec exit code $($p.ExitCode)" }
        } else {
            $deps = @()
            try {
                $names = @(Get-ManifestDependencyName (Get-PackageManifestXml -Path $c.path))
                $sel = Select-FrameworkFile -Dependencies $names -Frameworks $frameworks -Arch $hostArch
                $deps = @($sel.Paths)
                # Dependencies already on the machine need no file.
                $stillMissing = @($sel.Missing | Where-Object { -not (Get-AppxPackage -Name $_ -ErrorAction SilentlyContinue) })
                $a.dependencies = @($names)
                if ($stillMissing.Count) { $a.missingDependencies = @($stillMissing) }
            } catch { Write-Log "could not read dependencies: $($_.Exception.Message)" }
            if ($deps.Count) { Add-AppxPackage -Path $c.path -DependencyPath $deps -ErrorAction Stop }
            else { Add-AppxPackage -Path $c.path -ErrorAction Stop }
        }
        $a.installed = $true
    } catch {
        $msg = $_.Exception.Message -replace '\s+', ' '
        $a.error = $msg.Substring(0, [Math]::Min(400, $msg.Length))
        if ($a.Contains('missingDependencies')) {
            $ms = @($a.missingDependencies | Where-Object { $_ -match '^Microsoft\.' })
            if ($ms.Count -and $msg -match '(?i)depend|0x80073CF3') { $missingFrameworks += $ms }
        }
    }
    if ($a.installed) {
        $newPkgs = @(Get-AppxPackage | Where-Object { -not $pkgBefore.ContainsKey($_.PackageFullName) -and -not $_.IsFramework })
        if ($newPkgs.Count) { $installRoot = [string]$newPkgs[0].InstallLocation }
        $entries = @(Get-StartApps | Where-Object { -not $startBefore.ContainsKey($_.AppID) })
        $a.startEntries = @($entries | ForEach-Object { [pscustomobject]@{ name = $_.Name; appId = $_.AppID } })
        if ($entries.Count) {
            $entry = $entries[0]
            $launch = [ordered]@{ appId = $entry.AppID }
            $before = Get-ProcessSnapshot
            $started = $null
            try {
                if ($entry.AppID -match '!') { $started = [int][WinappBench.Activation]::Launch($entry.AppID) }
                else { Start-Process "shell:AppsFolder\$($entry.AppID)" }
                $w = Wait-AppWindow -Pids @($started) -Before $before -Root $installRoot
                if ($w) {
                    $launch.pid = $w.pid; $launch.windowTitle = $w.title; $launch.windowClass = $w.className
                    if (-not $installRoot) { try { $installRoot = Split-Path -Parent (Get-Process -Id $w.pid).Path } catch { } }
                    Start-Sleep -Seconds 5
                    $launch.alive = [bool](Get-Process -Id $w.pid -ErrorAction SilentlyContinue)
                } else { $launch.error = 'no window within 45 s' }
            } catch { $launch.error = ($_.Exception.Message -replace '\s+', ' ') }
            $a.launch = [pscustomobject]$launch

            if ($req.fileType -and $launch.Contains('alive') -and $launch.alive) {
                $open = [ordered]@{}
                $dir = 'C:\Users\Public\Documents'
                $file = Join-Path $dir ($req.fileStem + $req.fileType)
                $open.file = Split-Path -Leaf $file
                Set-Content -LiteralPath $file -Value $req.fileContent -Encoding UTF8
                Stop-AppProcesses -Root $installRoot -Extra @($launch.pid)
                $before = Get-ProcessSnapshot
                try {
                    $opened = $null
                    if ($entry.AppID -match '!') {
                        # File activation through the package works for UWP-style apps; packaged desktop apps refuse it
                        # ("does not support the contract"), so then open it the way "Open with" in File Explorer does.
                        try { $opened = [int][WinappBench.Activation]::OpenFile($entry.AppID, $file); $open.via = 'file activation' }
                        catch {
                            $open.activationError = ($_.Exception.Message -replace '\s+', ' ')
                            $match = if ($installRoot) { $installRoot.TrimEnd('\') } else { [string]$entry.Name }
                            try { $open.via = 'open with: ' + [WinappBench.Activation]::OpenWith($file, $match) }
                            catch { if ($installRoot -and $entry.Name) { $open.via = 'open with: ' + [WinappBench.Activation]::OpenWith($file, [string]$entry.Name) } else { throw } }
                        }
                    }
                    else { Start-Process -FilePath $file; $open.via = 'default handler' }
                    $w = Wait-AppWindow -Pids @($opened) -Before $before -Root $installRoot
                    if (-not $w) { $open.error = 'the app showed no window' }
                    else {
                        $hit = $null
                        for ($i = 0; $i -lt 4 -and -not $hit; $i++) {
                            Start-Sleep -Seconds 4
                            # The file's text, not only its name: an app that shows the name in a tab but loads nothing fails.
                            $hit = Find-TextEvidence -Texts (Get-UiTexts -ProcessId $w.pid -Window $w) -Needles @($req.fileMarker)
                        }
                        $open.shown = [bool]$hit
                        if ($hit) { $t = [string]$hit.text; $open.evidence = "'$($hit.needle)' in '$($t.Substring(0, [Math]::Min(120, $t.Length)))'" }
                        else { $open.error = "window '$($w.title)' opened, but the file's text doesn't appear in the app" }
                    }
                } catch { $open.error = ($_.Exception.Message -replace '\s+', ' ') }
                $a.fileOpen = [pscustomobject]$open
            }
        }
        $ok = $a.Contains('launch') -and $a.launch.alive -and $a.launch.windowTitle -and $a.launch.windowClass -ne '#32770'
        if ($ok) { $attempts += [pscustomobject]$a; break }
        Stop-AppProcesses -Root $installRoot
        foreach ($p in $newPkgs) { Remove-AppxPackage -Package $p.PackageFullName -ErrorAction SilentlyContinue }
    }
    $attempts += [pscustomobject]$a
}
$result = [ordered]@{ attempts = @($attempts) }
if ($missingFrameworks.Count) { $result.missingFrameworks = @($missingFrameworks | Select-Object -Unique) }
$result | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $out 'result.json') -Encoding UTF8
Write-Log 'done'
