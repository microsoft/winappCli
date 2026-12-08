# Gives Habit Tracker this run's habit, action and dialog wording. The confirmation dialog is created
# without a XamlRoot, which a WinUI 3 desktop app needs, so clicking the action crashes the app.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-dialog-crash.json')
$ErrorActionPreference = 'Stop'

$action = Get-RandomPick -From 'reset', 'clear', 'restart', 'wipe'
$words = @{
    reset   = @{ Label = 'Reset progress'; Id = 'ResetButton'; Title = 'Reset your progress?'; Primary = 'Reset'; Done = 'Progress reset' }
    clear   = @{ Label = 'Clear history'; Id = 'ClearHistoryButton'; Title = 'Clear your history?'; Primary = 'Clear'; Done = 'History cleared' }
    restart = @{ Label = 'Start over'; Id = 'StartOverButton'; Title = 'Start over?'; Primary = 'Start again'; Done = 'Started over' }
    wipe    = @{ Label = 'Erase streak'; Id = 'EraseStreakButton'; Title = 'Erase this streak?'; Primary = 'Erase'; Done = 'Streak erased' }
}[$action]
$habit = Get-RandomPick -From 'Morning walk', 'Read 20 pages', 'Stretch', 'Practice piano', 'Drink water', 'Journal', 'No phone after 9'
$dialogs = Get-RandomPick -From 'Dialogs', 'Prompts', 'ConfirmationService', 'UserPrompts', 'AppDialogs'
$streak = Get-Random -Minimum 6 -Maximum 90

$tokens = [ordered]@{
    __DIALOGS__ = $dialogs; __HABIT__ = $habit; __ACTION__ = $words.Label; __ACTION_ID__ = $words.Id; __DIALOG_TITLE__ = $words.Title
    __PRIMARY__ = $words.Primary; __DONE__ = $words.Done; __STREAK__ = "$streak"
}
foreach ($f in Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs') {
    $text = Get-Content -Raw -LiteralPath $f.FullName
    foreach ($k in $tokens.Keys) { $text = $text.Replace($k, $tokens[$k]) }
    Set-Content -LiteralPath $f.FullName -Value $text -Encoding utf8NoBOM -NoNewline
}
Rename-Item (Join-Path $Workspace '__DIALOGS__.cs') "$dialogs.cs"

New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ dialogs = $dialogs; actionLabel = $words.Label; actionId = $words.Id; primary = $words.Primary; done = $words.Done; streak = $streak } |
    ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Habit Tracker prepared'
