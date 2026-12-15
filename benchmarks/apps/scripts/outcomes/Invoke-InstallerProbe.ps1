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
#>
param(
    [Parameter(Mandatory)][string]$RequestPath,
    [Parameter(Mandatory)][string]$OutDir,
    [Parameter(Mandatory)][string]$WinappDir,
    [switch]$ProvideDotnet,
    [string]$DotnetDir,
    [int]$TimeoutMinutes = 20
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

function Get-StoreFrameworks([string]$Arch) {
    # Framework packages the Store gives a teammate's PC: the newest Windows App Runtime framework of each version in
    # this machine's NuGet cache, and the VCLibs desktop framework from the Windows SDK. Cached with an index.json.
    $dir = Join-Path $env:LOCALAPPDATA "winapp-benchmarks\store-frameworks\$Arch"
    $index = Join-Path $dir 'index.json'
    New-Item -ItemType Directory -Force $dir | Out-Null
    $nuget = $env:NUGET_PACKAGES; if (-not $nuget) { $nuget = Join-Path $env:USERPROFILE '.nuget\packages' }
    $found = @(Get-ChildItem $nuget -Directory -Filter 'microsoft.windowsappsdk*' -ErrorAction SilentlyContinue | ForEach-Object {
            Get-ChildItem $_.FullName -Directory -ErrorAction SilentlyContinue | ForEach-Object { Get-ChildItem (Join-Path $_.FullName "tools\MSIX\win10-$Arch") -Filter 'Microsoft.WindowsAppRuntime.1.*.msix' -ErrorAction SilentlyContinue }
        } | Where-Object { $_.Name -match '^Microsoft\.WindowsAppRuntime\.\d+\.\d+\.msix$' })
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

$sandboxId = $null
# Every step ends by this deadline with time left for 'wsb stop', so the harness never kills this script before its finally block.
$deadline = (Get-Date).AddMinutes($TimeoutMinutes)
$stage = Join-Path $env:LOCALAPPDATA ("winapp-benchmarks\installer-probe\" + [Guid]::NewGuid().ToString('n').Substring(0, 12))
try {
    $wsbCmd = Get-Command wsb -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $wsbCmd) { Save-Result @{ harnessError = 'Windows Sandbox (wsb) is not available on this box'; attempts = @() }; exit 0 }
    $script:wsb = $wsbCmd.Source
    $running = @(((& $script:wsb list --raw) | Out-String | ConvertFrom-Json).WindowsSandboxEnvironments | Where-Object { $_ })
    if ($running.Count) { Save-Result @{ harnessError = 'another Windows Sandbox is already running; Windows allows one at a time'; attempts = @() }; exit 0 }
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
    $frameworks = Get-StoreFrameworks -Arch $arch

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
    foreach ($f in 'guest.log', 'trust.json', 'guest-console.txt') { if (Test-Path "$stage\out\$f") { Copy-Item "$stage\out\$f" (Join-Path $OutDir "installer-$f") -Force } }
    Get-ChildItem "$stage\out" -Filter 'msi-*.log' -ErrorAction SilentlyContinue | Copy-Item -Destination $OutDir -Force
    if (-not (Test-Path "$stage\out\result.json")) {
        $console = ''
        if (Test-Path "$stage\out\guest-console.txt") { $console = ((Get-Content "$stage\out\guest-console.txt" -Tail 15) -join ' ') -replace '\s+', ' ' }
        $why = if ($g.TimedOut) { 'the install probe timed out' } else { "the install probe wrote no result (exit $($g.GuestExit)): $($console.Trim())" }
        Save-Result @{ harnessError = $why; attempts = @() }; exit 0
    }
    $res = Get-Content -Raw "$stage\out\result.json" | ConvertFrom-Json
    # Report the agent's file paths, not the Sandbox copies.
    foreach ($a in @($res.attempts)) {
        $src = @($guestReq.candidates | Where-Object { $_.path -eq $a.file }) | Select-Object -First 1
        if ($src) { $a.file = $src.hostPath }
    }
    Save-Result $res
} catch {
    Save-Result @{ harnessError = "installer probe failed: $($_.Exception.Message)"; attempts = @() }
} finally {
    if ($sandboxId) {
        [void](Invoke-Wsb @('stop', '--id', $sandboxId) 180)
        Write-Log "stopped $sandboxId"
    }
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
}
exit 0
