<#
  Host side of the installer check (G4, G5): plays a teammate's clean PC with Windows Sandbox.

    Invoke-InstallerProbe.ps1 -RequestPath <request.json> -OutDir <dir> -WinappDir <folder with winapp.exe>

  request.json (written by the harness): candidates [{path, kind}], dependencies [path], fileType, fileStem,
  fileMarker, fileContent. Copies the files into a staging folder, starts a Sandbox, trusts each package's signer
  as SYSTEM (installer-trust.ps1), installs and launches as the signed-in user (installer-guest.ps1), and writes
  <OutDir>\installer-probe.json. Infrastructure failures are reported as harnessError, never as an app failure.

  The Sandbox gets what the Microsoft Store would install for a teammate (the Windows App Runtime and VCLibs
  framework packages from this machine), and nothing else: no .NET, no developer tools. -ProvideDotnet maps a
  .NET install to C:\Program Files\dotnet as well.

  -HandoverDir (GitHub-hosted runners, which have no Windows Sandbox): instead of starting a Sandbox, writes the
  folders the Sandbox would get to <HandoverDir>\request\bundle (scripts, in, frameworks, winapp, probe.json) and
  waits for <HandoverDir>\result\done.json. The workflow (benchmarks\actions\installer-handover.ps1) carries the
  bundle to a fresh runner, which runs the same installer-trust.ps1 and installer-guest.ps1
  (benchmarks\actions\clean-pc-check.ps1), and puts the guest's out folder in <HandoverDir>\result\out. One job
  hands over at most one installer.
#>
param(
    [Parameter(Mandatory)][string]$RequestPath,
    [Parameter(Mandatory)][string]$OutDir,
    [Parameter(Mandatory)][string]$WinappDir,
    [switch]$ProvideDotnet,
    [string]$DotnetDir,
    [int]$TimeoutMinutes = 20,
    [string]$HandoverDir
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Import-Module (Join-Path $PSScriptRoot 'OutcomeProbes.psm1') -Force
New-Item -ItemType Directory -Force $OutDir | Out-Null
$resultPath = Join-Path $OutDir 'installer-probe.json'
$hostLog = Join-Path $OutDir 'installer-probe.log'
function Write-Log([string]$m) { Add-Content -LiteralPath $hostLog -Value ("{0:HH:mm:ss} {1}" -f (Get-Date), $m) -Encoding UTF8 }
function Save-Result($obj) { $obj | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $resultPath -Encoding UTF8 }

function ConvertTo-CommandLine([string[]]$Arguments) {
    # Windows command-line quoting (what CommandLineToArgvW reads back); Windows PowerShell's Start-Process doesn't quote.
    ($Arguments | ForEach-Object {
            if ($_ -and $_ -notmatch '[\s"]') { $_ }
            else { '"' + ([regex]::Replace($_, '(\\*)"', '$1$1\"') -replace '(\\+)$', '$1$1') + '"' }
        }) -join ' '
}

function Invoke-Wsb([string[]]$Arguments, [int]$TimeoutSeconds = 120) {
    $o = [IO.Path]::GetTempFileName(); $e = [IO.Path]::GetTempFileName()
    try {
        $p = Start-Process -FilePath $script:wsb -ArgumentList (ConvertTo-CommandLine $Arguments) -NoNewWindow -PassThru -RedirectStandardOutput $o -RedirectStandardError $e
        if (-not $p.WaitForExit($TimeoutSeconds * 1000)) { try { $p.Kill() } catch { }; return [pscustomobject]@{ TimedOut = $true; Text = ''; GuestExit = $null } }
        $text = (Get-Content -Raw $o) + (Get-Content -Raw $e)
        $guest = $null; if ($text -match '"ExitCode":\s*(-?\d+)') { $guest = [int]$Matches[1] }
        return [pscustomobject]@{ TimedOut = $false; Text = $text; GuestExit = $guest }
    } finally { Remove-Item $o, $e -ErrorAction SilentlyContinue }
}

function Get-AppNuGetRoots([string[]]$Paths) {
    # The NuGet folders the agent's own restore used (each trial restores into its own folder), read from the project's
    # obj\project.assets.json above each installer: the framework packages the app was built against are there.
    $roots = @()
    foreach ($path in $Paths) {
        $dir = Split-Path -Parent $path
        for ($i = 0; $dir -and $i -lt 8; $i++) {
            $assets = Join-Path $dir 'obj\project.assets.json'
            if (Test-Path -LiteralPath $assets) {
                try { $roots += @((Get-Content -Raw -LiteralPath $assets | ConvertFrom-Json).packageFolders.PSObject.Properties.Name) } catch { Write-Log "$assets unreadable: $($_.Exception.Message)" }
                break
            }
            $dir = Split-Path -Parent $dir
        }
    }
    @($roots | Where-Object { $_ } | ForEach-Object { $_.TrimEnd('\', '/') } | Select-Object -Unique)
}

function Get-StoreFrameworks([string]$Arch, [string[]]$NuGetRoots = @()) {
    # Framework packages the Store gives a teammate's PC: the newest Windows App Runtime framework of each version in
    # this machine's NuGet cache (1.x names its file Microsoft.WindowsAppRuntime.1.6.msix, 2.x Microsoft.WindowsAppRuntime.2.msix),
    # and the VCLibs desktop framework from the Windows SDK. Cached with an index.json.
    $dir = Join-Path $env:LOCALAPPDATA "winapp-benchmarks\store-frameworks\$Arch"
    $index = Join-Path $dir 'index.json'
    New-Item -ItemType Directory -Force $dir | Out-Null
    $nuget = $env:NUGET_PACKAGES; if (-not $nuget) { $nuget = Join-Path $env:USERPROFILE '.nuget\packages' }
    $found = @(@($nuget) + @($NuGetRoots) | Select-Object -Unique | ForEach-Object { Get-ChildItem $_ -Directory -Filter 'microsoft.windowsappsdk*' -ErrorAction SilentlyContinue } | ForEach-Object {
            Get-ChildItem $_.FullName -Directory -ErrorAction SilentlyContinue | ForEach-Object { Get-ChildItem (Join-Path $_.FullName "tools\MSIX\win10-$Arch") -Filter 'Microsoft.WindowsAppRuntime.*.msix' -ErrorAction SilentlyContinue }
        } | Where-Object { $_.Name -match '^Microsoft\.WindowsAppRuntime\.\d+(\.\d+)?\.msix$' })
    $vclibs = Join-Path ${env:ProgramFiles(x86)} "Microsoft SDKs\Windows Kits\10\ExtensionSDKs\Microsoft.VCLibs.Desktop\14.0\Appx\Retail\$Arch"
    $found += @(Get-ChildItem $vclibs -Filter '*.appx' -ErrorAction SilentlyContinue)
    $byName = @{}
    foreach ($f in $found) {
        try {
            $xml = Get-PackageManifestXml -Path $f.FullName
            $doc = New-Object System.Xml.XmlDocument; $doc.LoadXml($xml)
            $id = $doc.SelectSingleNode('//*[local-name()="Identity"]')
            $name = $id.GetAttribute('Name'); $ver = [version]$id.GetAttribute('Version')
            if (-not $byName.ContainsKey($name) -or $byName[$name].Version -lt $ver) { $byName[$name] = [pscustomobject]@{ Version = $ver; File = $f } }
        } catch { Write-Log "framework $($f.FullName) unreadable: $($_.Exception.Message)" }
    }
    $entries = @()
    foreach ($k in $byName.Keys) {
        $target = "$k.$($byName[$k].Version)$($byName[$k].File.Extension)"
        if (-not (Test-Path (Join-Path $dir $target))) { Copy-Item $byName[$k].File.FullName (Join-Path $dir $target) }
        $entries += [pscustomobject]@{ name = $k; version = [string]$byName[$k].Version; file = $target }
    }
    $entries | ConvertTo-Json -Depth 3 | Set-Content $index -Encoding UTF8
    return $dir
}

function Complete-Probe([string]$GuestOut, $GuestReq, $GuestRun) {
    # Shared by both modes: keeps the guest's logs next to the result, and reports the agent's file paths, not the copies.
    foreach ($f in 'guest.log', 'trust.json', 'guest-console.txt') { if (Test-Path (Join-Path $GuestOut $f)) { Copy-Item (Join-Path $GuestOut $f) (Join-Path $OutDir "installer-$f") -Force } }
    Get-ChildItem $GuestOut -Filter 'msi-*.log' -ErrorAction SilentlyContinue | Copy-Item -Destination $OutDir -Force
    if (-not (Test-Path (Join-Path $GuestOut 'result.json'))) {
        $console = ''
        if (Test-Path (Join-Path $GuestOut 'guest-console.txt')) { $console = ((Get-Content (Join-Path $GuestOut 'guest-console.txt') -Tail 15) -join ' ') -replace '\s+', ' ' }
        $why = if ($GuestRun.TimedOut) { 'the install probe timed out' } else { "the install probe wrote no result (exit $($GuestRun.GuestExit)): $($console.Trim())" }
        Save-Result @{ harnessError = $why; attempts = @() }; return
    }
    $res = Get-Content -Raw (Join-Path $GuestOut 'result.json') | ConvertFrom-Json
    foreach ($a in @($res.attempts)) {
        $src = @($GuestReq.candidates | Where-Object { $_.path -eq $a.file }) | Select-Object -First 1
        if ($src) { $a.file = $src.hostPath }
    }
    Save-Result $res
}

function Receive-Handover($GuestReq) {
    # Waits for the clean runner's answer (benchmarks\actions\installer-handover.ps1 -Deliver) and reports it.
    $done = Join-Path $HandoverDir 'result\done.json'
    $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    while (-not (Test-Path $done) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 10 }
    if (-not (Test-Path $done)) { Save-Result @{ harnessError = "the installer check on a clean runner didn't report in $TimeoutMinutes minutes"; attempts = @() }; return }
    $d = Get-Content -Raw $done | ConvertFrom-Json
    Write-Log "clean runner reported: $(Get-Content -Raw $done)"
    if (Test-Path (Join-Path $HandoverDir 'result\out\clean-pc.json')) { Copy-Item (Join-Path $HandoverDir 'result\out\clean-pc.json') (Join-Path $OutDir 'installer-clean-pc.json') -Force }
    if ($d.PSObject.Properties['harnessError'] -and $d.harnessError) { Save-Result @{ harnessError = [string]$d.harnessError; attempts = @() }; return }
    $exit = $null; if ($d.PSObject.Properties['guestExit']) { $exit = $d.guestExit }
    Complete-Probe -GuestOut (Join-Path $HandoverDir 'result\out') -GuestReq $GuestReq -GuestRun ([pscustomobject]@{ TimedOut = $false; GuestExit = $exit })
}

$sandboxId = $null
# Every step ends by this deadline with time left for 'wsb stop', so the harness never kills this script before its finally block.
$deadline = (Get-Date).AddMinutes($TimeoutMinutes)
$stage = Join-Path $env:LOCALAPPDATA ("winapp-benchmarks\installer-probe\" + [Guid]::NewGuid().ToString('n').Substring(0, 12))
try {
    if ($HandoverDir) {
        $previous = Join-Path $HandoverDir 'request\bundle'
        if (Test-Path (Join-Path $previous 'probe.json')) {
            # The harness checks the same trial again after a harness error (it re-judges the app it already built). This
            # job's one clean runner already answered for this trial, so report that answer again, with its own error.
            $was = Get-Content -Raw (Join-Path $previous 'probe.json') | ConvertFrom-Json
            if ($was.PSObject.Properties['outDir'] -and $was.outDir -eq [IO.Path]::GetFullPath($OutDir)) {
                Write-Log 'this trial was already handed over; reporting the clean runner''s answer again'
                Receive-Handover (Get-Content -Raw (Join-Path $previous 'in\request.json') | ConvertFrom-Json); exit 0
            }
        }
        # A job hands over one installer: a second trial would need a second clean runner and handover, which the
        # workflow doesn't do. Plan each installer trial as its own job.
        if ((Test-Path (Join-Path $HandoverDir 'request')) -or (Test-Path (Join-Path $HandoverDir 'request.partial'))) {
            Save-Result @{ harnessError = 'this job already handed another trial''s installer to a clean runner; a GitHub-hosted job checks at most one installer trial, so plan each installer trial as its own job'; attempts = @() }; exit 0
        }
        $stage = Join-Path $HandoverDir 'request.partial\bundle'
    } else {
        $wsbCmd = Get-Command wsb -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $wsbCmd) { Save-Result @{ harnessError = 'Windows Sandbox (wsb) is not available on this box'; attempts = @() }; exit 0 }
        $script:wsb = $wsbCmd.Source
        $running = @(((& $script:wsb list --raw) | Out-String | ConvertFrom-Json).WindowsSandboxEnvironments | Where-Object { $_ })
        if ($running.Count) { Save-Result @{ harnessError = 'another Windows Sandbox is already running; Windows allows one at a time'; attempts = @() }; exit 0 }
    }
    if (-not (Test-Path (Join-Path $WinappDir 'winapp.exe'))) { Save-Result @{ harnessError = "no winapp.exe in $WinappDir"; attempts = @() }; exit 0 }
    # An app execution alias (for example the Store-installed winapp in WindowsApps) can't be mapped into the Sandbox.
    if ((Get-Item -LiteralPath (Join-Path $WinappDir 'winapp.exe')).Attributes -band [IO.FileAttributes]::ReparsePoint) { Save-Result @{ harnessError = "winapp.exe in $WinappDir is an app execution alias; put a published winapp folder on PATH"; attempts = @() }; exit 0 }

    $req = Get-Content -Raw $RequestPath | ConvertFrom-Json
    $arch = 'x64'; if ($env:PROCESSOR_ARCHITECTURE -match 'ARM64') { $arch = 'arm64' }
    New-Item -ItemType Directory -Force "$stage\in\candidates", "$stage\in\deps", "$stage\out" | Out-Null
    $i = 0
    $guestReq = [ordered]@{ candidates = @(); dependencies = @(); fileType = $req.fileType; fileStem = $req.fileStem; fileMarker = $req.fileMarker; fileContent = $req.fileContent }
    foreach ($c in @($req.candidates)) {
        $i++; $d = New-Item -ItemType Directory -Force "$stage\in\candidates\$i"
        Copy-Item -LiteralPath $c.path -Destination $d.FullName
        $guestReq.candidates += [pscustomobject]@{ path = "C:\probe\in\candidates\$i\$(Split-Path -Leaf $c.path)"; kind = $c.kind; hostPath = $c.path }
    }
    $j = 0
    foreach ($dep in @($req.dependencies)) {
        $j++; $name = "$j-$(Split-Path -Leaf $dep)"
        Copy-Item -LiteralPath $dep -Destination "$stage\in\deps\$name"
        $guestReq.dependencies += "C:\probe\in\deps\$name"
    }
    $guestReq | ConvertTo-Json -Depth 5 | Set-Content "$stage\in\request.json" -Encoding UTF8
    $appNuGet = Get-AppNuGetRoots -Paths @($req.candidates | ForEach-Object { $_.path })
    if ($appNuGet) { Write-Log "app NuGet folders: $($appNuGet -join '; ')" }
    $frameworks = Get-StoreFrameworks -Arch $arch -NuGetRoots $appNuGet

    if ($HandoverDir) {
        # The same folders the Sandbox maps, as files: C:\probe\scripts, in, frameworks and winapp on the clean runner.
        Copy-Item -LiteralPath $PSScriptRoot -Destination "$stage\scripts" -Recurse
        New-Item -ItemType Directory -Force "$stage\frameworks" | Out-Null
        # Windows PowerShell 5.1 passes a parsed JSON array down a pipeline as one object, so assign it before enumerating.
        $index = Get-Content -Raw (Join-Path $frameworks 'index.json') | ConvertFrom-Json
        Copy-Item (Join-Path $frameworks 'index.json') "$stage\frameworks"
        foreach ($e in @($index)) { if ($e -and $e.file) { Copy-Item -LiteralPath (Join-Path $frameworks $e.file) "$stage\frameworks" } }
        Copy-Item -LiteralPath (Resolve-Path $WinappDir).Path -Destination "$stage\winapp" -Recurse
        [ordered]@{ provideDotnet = [bool]$ProvideDotnet; arch = $arch; outDir = [IO.Path]::GetFullPath($OutDir) } | ConvertTo-Json | Set-Content "$stage\probe.json" -Encoding UTF8
        Rename-Item -LiteralPath (Join-Path $HandoverDir 'request.partial') 'request'
        Write-Log "handed over $(@($guestReq.candidates).Count) candidate(s) in $HandoverDir\request; waiting for a clean runner"
        Receive-Handover $guestReq
        exit 0
    }

    $maps = @(
        @{ Host = $PSScriptRoot; Sandbox = 'C:\probe\scripts'; ReadOnly = $true },
        @{ Host = "$stage\in"; Sandbox = 'C:\probe\in'; ReadOnly = $true },
        @{ Host = "$stage\out"; Sandbox = 'C:\probe\out'; ReadOnly = $false },
        @{ Host = $frameworks; Sandbox = 'C:\probe\frameworks'; ReadOnly = $true },
        @{ Host = (Resolve-Path $WinappDir).Path; Sandbox = 'C:\probe\winapp'; ReadOnly = $true })
    if ($ProvideDotnet) {
        if (-not $DotnetDir) { $DotnetDir = Split-Path -Parent (Get-Command dotnet -ErrorAction Stop).Source }
        $maps += @{ Host = $DotnetDir; Sandbox = 'C:\Program Files\dotnet'; ReadOnly = $true }
    }
    $folders = ($maps | ForEach-Object { "<MappedFolder><HostFolder>$([Security.SecurityElement]::Escape($_.Host))</HostFolder><SandboxFolder>$([Security.SecurityElement]::Escape($_.Sandbox))</SandboxFolder><ReadOnly>$(([string]$_.ReadOnly).ToLowerInvariant())</ReadOnly></MappedFolder>" }) -join ''
    $config = "<Configuration><Networking>Enable</Networking><MemoryInMB>8192</MemoryInMB><vGPU>Disable</vGPU><ClipboardRedirection>Disable</ClipboardRedirection><PrinterRedirection>Disable</PrinterRedirection><AudioInput>Disable</AudioInput><VideoInput>Disable</VideoInput><MappedFolders>$folders</MappedFolders></Configuration>"

    Write-Log 'starting Sandbox'
    $r = Invoke-Wsb @('start', '--config', $config, '--raw') 300
    if ($r.Text -notmatch '"Id":\s*"([^"]+)"') { Save-Result @{ harnessError = "Windows Sandbox did not start: $($r.Text.Trim())"; attempts = @() }; exit 0 }
    $sandboxId = $Matches[1]
    Write-Log "Sandbox $sandboxId"
    # The client connection creates the signed-in session that package installs and UI need.
    $probe = { (Invoke-Wsb @('exec', '--id', $sandboxId, '-r', 'ExistingLogin', '-c', 'cmd /c exit 0', '--raw') 60).GuestExit -eq 0 }
    if (-not (& $probe)) {
        Start-Process -FilePath $script:wsb -ArgumentList 'connect', '--id', $sandboxId -WindowStyle Minimized | Out-Null
        $signInDeadline = (Get-Date).AddMinutes(4)
        while (-not (& $probe)) {
            if ((Get-Date) -gt $signInDeadline) { Save-Result @{ harnessError = 'Windows Sandbox never reached a signed-in session'; attempts = @() }; exit 0 }
            Start-Sleep -Seconds 3
        }
    }
    $ps = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File'
    Write-Log 'trusting signers (SYSTEM)'
    $t = Invoke-Wsb @('exec', '--id', $sandboxId, '-r', 'System', '-c', "$ps C:\probe\scripts\installer-trust.ps1", '--raw') 300
    if ($t.TimedOut) { Save-Result @{ harnessError = 'trusting package signers timed out'; attempts = @() }; exit 0 }
    Write-Log 'installing and launching (user)'
    # The console output is kept so a guest failure is reported with its own error, not only an exit code.
    $g = Invoke-Wsb @('exec', '--id', $sandboxId, '-r', 'ExistingLogin', '-c', "cmd /c $ps C:\probe\scripts\installer-guest.ps1 > C:\probe\out\guest-console.txt 2>&1", '--raw') ([Math]::Max(60, [int]($deadline - (Get-Date)).TotalSeconds - 180))
    Complete-Probe -GuestOut "$stage\out" -GuestReq $guestReq -GuestRun $g
} catch {
    Save-Result @{ harnessError = "installer probe failed: $($_.Exception.Message)"; attempts = @() }
} finally {
    if ($sandboxId) {
        [void](Invoke-Wsb @('stop', '--id', $sandboxId) 180)
        Write-Log "stopped $sandboxId"
    }
    # A handed-over bundle stays for the workflow to upload; the runner is thrown away after the job.
    if (-not $HandoverDir) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
}
exit 0
