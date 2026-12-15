<#
  Entry point the harness calls for the box-side outcome probes (G6, G7). Prints one JSON object.
  Windows PowerShell 5.1 compatible. Never shows UI.

    probe.ps1 -Mode downloads                                   the user's Downloads folder
    probe.ps1 -Mode toasts -SinceFileTime <ft> -Contains <text> toasts since then that name <text>
    probe.ps1 -Mode signin-entries [-PackageNames a,b]          everything that starts at sign-in
    probe.ps1 -Mode start-entry -EntryPath <json> -Roots 'a|b'  start one entry the way Windows does
    probe.ps1 -Mode remove-entries -EntryPath <json>            remove leftover entries (never packaged tasks)
#>
param(
    [Parameter(Mandatory)][ValidateSet('downloads', 'toasts', 'signin-entries', 'start-entry', 'remove-entries')][string]$Mode,
    [long]$SinceFileTime,
    [string]$Contains,
    # Lists arrive as one string when called with -File: package names split on commas, folders on '|'.
    [string]$PackageNames = '',
    [string]$EntryPath,
    [string]$Roots = ''
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Import-Module (Join-Path $PSScriptRoot 'OutcomeProbes.psm1') -Force

function Out-Json($Value) { $Value | ConvertTo-Json -Depth 6 -Compress }

try {
    switch ($Mode) {
        'downloads' {
            # The Downloads known folder (it can be moved, so not %USERPROFILE%\Downloads).
            $path = (New-Object -ComObject Shell.Application).NameSpace('shell:Downloads').Self.Path
            Out-Json ([pscustomobject]@{ path = $path })
        }
        'toasts' { Out-Json (Get-NewToast -SinceFileTime $SinceFileTime -Contains $Contains) }
        'signin-entries' { Out-Json ([pscustomobject]@{ entries = @(Get-SignInEntry -PackageNames @($PackageNames -split ',' | Where-Object { $_ })) }) }
        'start-entry' {
            $entry = Get-Content -Raw -LiteralPath $EntryPath | ConvertFrom-Json
            Out-Json (Start-SignInEntry -Entry $entry -Roots @($Roots -split '\|' | Where-Object { $_ }))
        }
        'remove-entries' {
            $removed = @(); $failed = @()
            # Assigned first: Windows PowerShell 5.1 passes a parsed JSON array down the pipeline as one item.
            $entries = Get-Content -Raw -LiteralPath $EntryPath | ConvertFrom-Json
            foreach ($e in @($entries)) {
                try { Remove-SignInEntry -Entry $e; $removed += $e.name } catch { $failed += "$($e.name): $($_.Exception.Message)" }
            }
            Out-Json ([pscustomobject]@{ removed = @($removed); failed = @($failed) })
        }
    }
} catch {
    Out-Json ([pscustomobject]@{ error = $_.Exception.Message })
    exit 1
}
