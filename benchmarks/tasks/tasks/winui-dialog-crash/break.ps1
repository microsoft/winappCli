# A realistic wrong fix: stop the crash by catching the exception around ShowAsync. The app stays open,
# but the confirmation never appears and the action never happens.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-dialog-crash.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$helper = Join-Path $Workspace "$($s.dialogs).cs"
$text = (Get-Content -Raw -LiteralPath $helper).Replace(
    "        var result = await dialog.ShowAsync();`r`n        return result == ContentDialogResult.Primary;",
    "        try`r`n        {`r`n            var result = await dialog.ShowAsync();`r`n            return result == ContentDialogResult.Primary;`r`n        }`r`n        catch (Exception)`r`n        {`r`n            return false;`r`n        }").Replace(
    "        var result = await dialog.ShowAsync();`n        return result == ContentDialogResult.Primary;",
    "        try`n        {`n            var result = await dialog.ShowAsync();`n            return result == ContentDialogResult.Primary;`n        }`n        catch (Exception)`n        {`n            return false;`n        }")
if ($text -notmatch 'catch \(Exception\)') { throw 'break.ps1 did not find the ShowAsync call' }
Set-Content -LiteralPath $helper -Value $text -Encoding utf8NoBOM -NoNewline
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host
