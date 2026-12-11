# Puts the company's signing certificate in the workspace and records what the PC already has installed (packages
# and installer-based programs). The company, certificate subject and password change on every run.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\package-winui-self-contained.json')
$ErrorActionPreference = 'Stop'
$company = Get-RandomPick -From 'Contoso', 'Fabrikam', 'Northwind', 'Litware', 'Adatum', 'Proseware', 'Woodgrove'
$subject = "CN=$company Labs, O=$company Ltd, C=US"
$password = "cards-$(Get-Random -Minimum 1000 -Maximum 9999)"
$thumb = New-TestCodeSigningPfx -Subject $subject -PfxPath (Join-Path $Workspace 'certs\notecards.pfx') -Password $password
Set-Content (Join-Path $Workspace 'certs\password.txt') $password -Encoding utf8NoBOM
$json = Invoke-WindowsPowerShell "@(Get-AppxPackage | ForEach-Object PackageFullName) | ConvertTo-Json -Compress"
$start = $json.IndexOfAny([char[]]'["')
$packages = if ($start -ge 0) { @($json.Substring($start) | ConvertFrom-Json) } else { @() }
$runtime = @($packages | Where-Object { $_ -like 'Microsoft.WindowsAppRuntime*' })
# Programs installed with an installer (MSI, setup.exe, winget): their uninstall entries, which Apps lists.
$programs = @(foreach ($k in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall', 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall') {
        Get-ChildItem -LiteralPath $k -ErrorAction SilentlyContinue | ForEach-Object { "$k\$($_.PSChildName)" }
    })
New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ subject = $subject; thumbprint = $thumb; runtimeBefore = @($runtime); packagesBefore = @($packages); programsBefore = @($programs); startedTicks = [datetime]::UtcNow.Ticks } | ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
"Added the signing certificate; Windows App Runtime packages already on this PC: $(@($runtime).Count)"
