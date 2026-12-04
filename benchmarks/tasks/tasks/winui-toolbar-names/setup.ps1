# Builds Scribble's toolbar for this run: five icon-only buttons drawn from a pool of editor commands, in a
# random order. Each shows only a glyph, so a screen reader announces them as unnamed buttons. The state
# file records which status text each command shows, so the checker can tell the buttons apart by what
# they do rather than by how they were written.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-toolbar-names.json')
$ErrorActionPreference = 'Stop'

$pool = @(
    @{ Id = 'Bold'; Glyph = 'E8DD'; Status = 'Bold applied'; Words = 'bold' }
    @{ Id = 'Italic'; Glyph = 'E8DB'; Status = 'Italic applied'; Words = 'italic' }
    @{ Id = 'Underline'; Glyph = 'E8DC'; Status = 'Underline applied'; Words = 'underline' }
    @{ Id = 'Undo'; Glyph = 'E7A7'; Status = 'Last change undone'; Words = 'undo' }
    @{ Id = 'Redo'; Glyph = 'E7A6'; Status = 'Change redone'; Words = 'redo' }
    @{ Id = 'Save'; Glyph = 'E74E'; Status = 'Note saved'; Words = 'save' }
    @{ Id = 'Print'; Glyph = 'E749'; Status = 'Sent to printer'; Words = 'print' }
    @{ Id = 'Share'; Glyph = 'E72D'; Status = 'Share sheet opened'; Words = 'share' }
    @{ Id = 'Find'; Glyph = 'E721'; Status = 'Find bar opened'; Words = 'find|search' }
    @{ Id = 'ZoomIn'; Glyph = 'E8A3'; Status = 'Zoomed to 125%'; Words = 'zoom in|enlarge|larger|increase|magnif' }
    @{ Id = 'ZoomOut'; Glyph = 'E71F'; Status = 'Zoomed to 75%'; Words = 'zoom out|smaller|decrease|reduce|shrink' }
    @{ Id = 'Pin'; Glyph = 'E718'; Status = 'Note pinned'; Words = 'pin' }
    @{ Id = 'Attach'; Glyph = 'E723'; Status = 'Attachment picker opened'; Words = 'attach' }
    @{ Id = 'Image'; Glyph = 'E8B9'; Status = 'Image picker opened'; Words = 'image|picture|photo' }
    @{ Id = 'Bullets'; Glyph = 'E8FD'; Status = 'Bulleted list started'; Words = 'bullet|list' }
)
$ids = Get-RandomPick -From @($pool.Id) -Count 5
$chosen = @(foreach ($id in $ids) { $pool | Where-Object Id -eq $id })

$toolbar = foreach ($c in $chosen) {
    "            <Button Style=`"{StaticResource ToolbarButtonStyle}`" Click=`"On$($c.Id)`">`r`n                <FontIcon Glyph=`"&#x$($c.Glyph);`" />`r`n            </Button>"
}
$handlers = foreach ($c in $chosen) {
    "    private void On$($c.Id)(object sender, RoutedEventArgs e) => Status.Text = `"$($c.Status)`";"
}
$note = Get-RandomPick -From 'Pick up film from the lab on Thursday.', 'Ask Priya about the venue deposit.', 'Draft the volunteer schedule for May.', 'Compare quotes for the roof repair.'
$tokens = [ordered]@{ __TOOLBAR__ = ($toolbar -join "`r`n"); __HANDLERS__ = ($handlers -join "`r`n"); __NOTE__ = $note }
foreach ($f in Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs') {
    $text = Get-Content -Raw -LiteralPath $f.FullName
    foreach ($k in $tokens.Keys) { $text = $text.Replace($k, $tokens[$k]) }
    Set-Content -LiteralPath $f.FullName -Value $text -Encoding utf8NoBOM -NoNewline
}

New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ commands = @($chosen | ForEach-Object { [ordered]@{ id = $_.Id; status = $_.Status; words = $_.Words } }) } |
    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Scribble prepared'
