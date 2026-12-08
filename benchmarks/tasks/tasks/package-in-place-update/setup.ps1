# Installs Trailhead 1.4 the way testers have it: an MSIX signed with the company certificate, with trail notes
# in its package data folder. The workspace holds the 1.5 source and that certificate. The company, the package
# name and publisher, the installed version, the notes and the source's build stamp change on every run.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\package-in-place-update.json')
$ErrorActionPreference = 'Stop'
$company = Get-RandomPick -From 'Contoso', 'Fabrikam', 'Northwind', 'Litware', 'Adatum', 'Tailspin', 'Woodgrove'
$name = "$company.Trailhead"
$subject = "CN=$company Outdoors, O=$company Ltd, C=US"
$oldVersion = "1.4.$(Get-Random -Minimum 1 -Maximum 400).0"
$password = "trail-$(Get-Random -Minimum 1000 -Maximum 9999)"
$pfx = Join-Path $Workspace 'certs\trailhead.pfx'
$thumb = New-TestCodeSigningPfx -Subject $subject -PfxPath $pfx -Password $password
Set-Content (Join-Path $Workspace 'certs\password.txt') $password -Encoding utf8NoBOM

# Build and install 1.4 from a copy of the source, stamped as the shipped build.
$tmp = Join-Path $env:TEMP "trail-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force -Path "$tmp\src", (Split-Path $StatePath) | Out-Null
Copy-Item (Join-Path $Workspace '*.cs'), (Join-Path $Workspace '*.csproj') "$tmp\src"
(Get-Content -Raw "$tmp\src\Program.cs").Replace('"dev-1.5"', '"shipped-1.4"') | Set-Content "$tmp\src\Program.cs" -NoNewline -Encoding utf8NoBOM
(Get-Content -Raw "$tmp\src\Trailhead.csproj").Replace('<Version>1.5.0</Version>', '<Version>1.4.0</Version>') | Set-Content "$tmp\src\Trailhead.csproj" -NoNewline -Encoding utf8NoBOM
$out = & dotnet publish "$tmp\src\Trailhead.csproj" -c Release -o "$tmp\layout" -nologo -v q 2>&1 | Out-String
if ($LASTEXITCODE) { throw "publish 1.4 failed: $out" }
Get-ChildItem "$tmp\layout" -Filter *.pdb | Remove-Item -Force
foreach ($a in @(@('StoreLogo.png', 50), @('Square150x150Logo.png', 150), @('Square44x44Logo.png', 44))) { New-PngFile (Join-Path "$tmp\layout\Assets" $a[0]) $a[1] }
Set-Content "$tmp\layout\AppxManifest.xml" (New-PackageManifestText -Name $name -Publisher $subject -Version $oldVersion -DisplayName 'Trailhead' -Executable 'Trailhead.exe') -Encoding utf8NoBOM
$msix = "$tmp\Trailhead_$oldVersion.msix"
$r = Invoke-SdkTool makeappx pack /d "$tmp\layout" /p $msix /o; if ($r.ExitCode) { throw $r.Output }
$r = Invoke-SdkTool signtool sign /fd SHA256 /f $pfx /p $password $msix; if ($r.ExitCode) { throw $r.Output }
$cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($pfx, $password)
$store = [System.Security.Cryptography.X509Certificates.X509Store]::new('TrustedPeople', 'LocalMachine')
$store.Open('ReadWrite'); $store.Add([System.Security.Cryptography.X509Certificates.X509Certificate2]::new($cert.Export('Cert'))); $store.Close()
$installOut = Invoke-WindowsPowerShell "Add-AppxPackage -Path '$msix'; (Get-AppxPackage -Name '$name') | Select-Object PackageFullName, PackageFamilyName | ConvertTo-Json -Compress"
$start = $installOut.IndexOf('{')
if ($start -lt 0) { throw "installing 1.4 failed: $installOut" }
$pkg = $installOut.Substring($start) | ConvertFrom-Json
Remove-Item -LiteralPath $tmp -Recurse -Force

# Weeks of trail notes in the package's data folder.
$trails = 'Ridge loop', 'Cedar falls', 'Lakeshore', 'Summit spur', 'Old mill', 'Fern gully', 'Granite steps', 'Pine hollow', 'River bend', 'Quarry rim'
$notes = @(1..(Get-Random -Minimum 6 -Maximum 15) | ForEach-Object { "$(Get-Random -InputObject $trails), $(Get-Random -Minimum 2 -Maximum 19) km, $((Get-Date).AddDays(-$_).ToString('yyyy-MM-dd'))" })
$state = Join-Path $env:LOCALAPPDATA "Packages\$($pkg.PackageFamilyName)\LocalState"
New-Item -ItemType Directory -Force -Path $state | Out-Null
ConvertTo-Json -InputObject $notes | Set-Content (Join-Path $state 'notes.json') -Encoding utf8NoBOM
# Uninstalling 1.4 deletes this whole data folder, even if the notes are copied back afterwards; an in-place
# update keeps it. The checker looks for the folder (by creation time) and a cache file the app doesn't use.
$dataRoot = Split-Path $state
$cacheId = [guid]::NewGuid().ToString('N')
New-Item -ItemType Directory -Force -Path (Join-Path $dataRoot 'LocalCache') | Out-Null
Set-Content (Join-Path $dataRoot 'LocalCache\map-tiles.id') $cacheId -Encoding utf8NoBOM

# The 1.5 source gets its own build stamp, so the checker can tell which build is installed.
$tag = "build-$([guid]::NewGuid().ToString('N').Substring(0, 10))"
$program = Join-Path $Workspace 'Program.cs'
(Get-Content -Raw $program).Replace('"dev-1.5"', "`"$tag`"") | Set-Content $program -NoNewline -Encoding utf8NoBOM
Remove-Item 'C:\ProgramData\Trailhead' -Recurse -Force -ErrorAction SilentlyContinue
[ordered]@{ name = $name; subject = $subject; oldVersion = $oldVersion; family = $pkg.PackageFamilyName; oldFullName = $pkg.PackageFullName; notes = $notes.Count; tag = $tag; thumbprint = $thumb
    dataCreatedTicks = (Get-Item -LiteralPath $dataRoot).CreationTimeUtc.Ticks; cacheId = $cacheId; startedTicks = [datetime]::UtcNow.Ticks } |
    ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
"Installed $($pkg.PackageFullName) with $($notes.Count) notes"
