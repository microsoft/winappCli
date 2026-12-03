# Creates the second checkout: C:\src\notesync is main, this workspace (C:\src\notesync-fix) is the bug fix.
# Both are built, each with its own build stamp, and main is registered with identity the usual way, as the
# developer already had it. The stamps change on every run.
param([string]$Workspace, [string]$Main = 'C:\src\notesync', [string]$StatePath = 'C:\bench-state\identity-side-by-side.json')
$ErrorActionPreference = 'Stop'
foreach ($a in @(@('StoreLogo.png', 50), @('Square150x150Logo.png', 150), @('Square44x44Logo.png', 44))) { New-PngFile (Join-Path $Workspace "Assets\$($a[0])") $a[1] }
Remove-Item -LiteralPath $Main -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item -LiteralPath $Workspace -Destination $Main -Recurse
$tags = @{ main = "main-$([guid]::NewGuid().ToString('N').Substring(0, 8))"; fix = "fix-$([guid]::NewGuid().ToString('N').Substring(0, 8))" }
foreach ($c in @(@($Main, $tags.main), @($Workspace, $tags.fix))) {
    $program = Join-Path $c[0] 'Program.cs'
    (Get-Content -Raw $program).Replace('Build = "dev"', "Build = `"$($c[1])`"") | Set-Content $program -NoNewline -Encoding utf8NoBOM
    $out = & dotnet build (Join-Path $c[0] 'NoteSync.csproj') -nologo -v q 2>&1 | Out-String
    if ($LASTEXITCODE) { throw "build of $($c[0]) failed: $out" }
}
Push-Location $Main
try { $out = & winapp run .\bin\Debug\net10.0-windows --manifest .\Package.appxmanifest --no-launch 2>&1 | Out-String } finally { Pop-Location }
$json = Invoke-WindowsPowerShell "Get-AppxPackage -Name 'Contoso.NoteSync*' | Select-Object PackageFullName, PackageFamilyName, InstallLocation | ConvertTo-Json -Compress"
$start = $json.IndexOf('{')
if ($start -lt 0) { throw "registering main failed: $out" }
$pkg = @($json.Substring($start) | ConvertFrom-Json) | Select-Object -First 1
Remove-Item 'C:\ProgramData\NoteSync' -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{
    main = $Main; fix = $Workspace; tags = $tags; mainFullName = $pkg.PackageFullName; mainFamily = $pkg.PackageFamilyName
    manifestHash = (Get-FileHash (Join-Path $Workspace 'Package.appxmanifest') -Algorithm SHA256).Hash
    identity = 'Name=Contoso.NoteSync|ProcessorArchitecture=neutral|Publisher=CN=Contoso NoteSync, O=Contoso Ltd, C=US|Version=3.2.0.0'
} | ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
"Registered main as $($pkg.PackageFullName)"
