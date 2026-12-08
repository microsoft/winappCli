# Reference solution: fix the cause this run planted, where it lives, and leave Export's own markup alone.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-hidden-button.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
$xamlPath = Join-Path $Workspace 'MainWindow.xaml'; $vmPath = Join-Path $Workspace 'ExpensesViewModel.cs'
switch ($s.cause) {
    'threshold' {
        # The wide layout was meant to start at 600 effective pixels, not 6000.
        $t = Get-Content -Raw -LiteralPath $xamlPath
        $n = $t.Replace('<AdaptiveTrigger MinWindowWidth="6000" />', '<AdaptiveTrigger MinWindowWidth="600" />')
        if ($n -eq $t) { throw 'threshold not found' }
        Set-Content -LiteralPath $xamlPath -Value $n -Encoding utf8NoBOM -NoNewline
    }
    'binding' {
        # Tell the binding that HasRows changed once the rows are in.
        $t = Get-Content -Raw -LiteralPath $vmPath
        $n = [regex]::Replace($t, '(Rows\.Add\(expense\);\r?\n\s*\})', "`$1`r`n        OnPropertyChanged(nameof(HasRows));")
        if ($n -eq $t) { throw 'load loop not found' }
        Set-Content -LiteralPath $vmPath -Value $n -Encoding utf8NoBOM -NoNewline
    }
    'overlay' {
        # The drop target belongs in its own column, not over the secondary actions.
        $t = Get-Content -Raw -LiteralPath $xamlPath
        $n = $t.Replace('x:Name="DropTarget" Grid.Column="2" Grid.ColumnSpan="2"', 'x:Name="DropTarget" Grid.Column="3"')
        if ($n -eq $t) { throw 'drop target placement not found' }
        Set-Content -LiteralPath $xamlPath -Value $n -Encoding utf8NoBOM -NoNewline
    }
}
Set-Location $Workspace
dotnet build -nologo 2>&1 | Write-Host
