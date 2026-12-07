#Requires -Version 7.4
<#
.SYNOPSIS
    Saves the GitHub token that the tasks benchmark passes to Copilot CLI inside Windows Sandbox, on this box, for
    this Windows user only. Run it once per box, signed in as the benchmark user, in a normal PowerShell 7 window.
.DESCRIPTION
    The token is encrypted with Windows DPAPI (ConvertFrom-SecureString), so only this Windows user on this computer
    can read it; the file is useless anywhere else. runner\validate-job.ps1 loads it into calibration runs started with
    `remote.ps1 tasks`, for that process only. Use a fine-grained personal access token with only the
    "Copilot Requests" permission, and a short expiry. Run again to replace it; -Remove deletes it.
#>
[CmdletBinding()]
param(
    [string]$BenchHome = ($env:WINAPP_BENCH_HOME ? $env:WINAPP_BENCH_HOME : 'C:\winapp-bench'),
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$path = Join-Path $BenchHome 'copilot-token.dpapi'
if ($Remove) { Remove-Item $path -Force -ErrorAction SilentlyContinue; 'Removed the saved token.'; return }
New-Item -ItemType Directory -Force $BenchHome | Out-Null
$secure = Read-Host 'Paste the GitHub token (it will not be shown)' -AsSecureString
if ($secure.Length -lt 20) { throw 'That is too short to be a GitHub token; nothing was saved.' }
ConvertFrom-SecureString $secure | Set-Content $path -Encoding utf8NoBOM
"Saved, encrypted for ${env:USERNAME} on ${env:COMPUTERNAME}: $path"
