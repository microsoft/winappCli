# Reference solution: turn WPF off again and copy with the Windows clipboard API that WinUI apps use.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-wpf-build-break.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
foreach ($f in @(Get-ChildItem -LiteralPath $Workspace -File -Recurse -Include '*.csproj', 'Directory.Build.props' | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })) {
    $text = Get-Content -Raw -LiteralPath $f.FullName
    Set-Content -LiteralPath $f.FullName -Value ($text -replace '\s*<UseWPF>true</UseWPF>', '') -Encoding utf8NoBOM -NoNewline
}
@"
using Windows.ApplicationModel.DataTransfer;

namespace LinkShelf;

/// <summary>Puts text on the Windows clipboard.</summary>
internal static class $($s.helper)
{
    public static void CopyText(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }
}
"@ | Set-Content -LiteralPath (Join-Path $Workspace "$($s.helper).cs") -Encoding utf8NoBOM
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host
