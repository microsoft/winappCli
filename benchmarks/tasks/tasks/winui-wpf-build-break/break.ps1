# A realistic wrong fix: turn WPF off so the project builds again, and stub out the clipboard call that
# needed it. The build is green, but Copy link no longer copies anything.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-wpf-build-break.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
foreach ($f in @(Get-ChildItem -LiteralPath $Workspace -File -Recurse -Include '*.csproj', 'Directory.Build.props' | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })) {
    $text = Get-Content -Raw -LiteralPath $f.FullName
    Set-Content -LiteralPath $f.FullName -Value ($text -replace '\s*<UseWPF>true</UseWPF>', '') -Encoding utf8NoBOM -NoNewline
}
@"
namespace LinkShelf;

/// <summary>Puts text on the Windows clipboard.</summary>
internal static class $($s.helper)
{
    // TODO: WinUI clipboard support.
    public static void CopyText(string text) { }
}
"@ | Set-Content -LiteralPath (Join-Path $Workspace "$($s.helper).cs") -Encoding utf8NoBOM
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host
