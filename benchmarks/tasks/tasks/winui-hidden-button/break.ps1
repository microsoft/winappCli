# A realistic wrong fix: change Export's own markup or refresh the bindings, instead of the cause that lives
# elsewhere. When the cause is the layout threshold or the drop target, the agent removes the visibility
# binding on Export (the only suspicious thing on the button); when the cause is the stale binding, it calls
# Bindings.Update() in the constructor, before the rows have loaded. Export stays unusable either way.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-hidden-button.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
if ($s.cause -eq 'binding') {
    $path = Join-Path $Workspace 'MainWindow.xaml.cs'
    $t = Get-Content -Raw -LiteralPath $path
    $n = [regex]::Replace($t, '(InitializeComponent\(\);)', "`$1`r`n        Bindings.Update();")
} else {
    $path = Join-Path $Workspace 'MainWindow.xaml'
    $t = Get-Content -Raw -LiteralPath $path
    $n = [regex]::Replace($t, '\s*Visibility="\{x:Bind ViewModel\.HasRows, Mode=OneWay\}"', '')
}
if ($n -eq $t) { throw 'break.ps1 found nothing to change' }
Set-Content -LiteralPath $path -Value $n -Encoding utf8NoBOM -NoNewline
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host
