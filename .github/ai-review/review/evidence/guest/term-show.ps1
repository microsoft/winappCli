param([string]$Title, [string]$CommandsFile, [string]$Winapp, [string]$WorkDir, [int]$HoldSeconds = 45)
[Console]::OutputEncoding = [Text.Encoding]::UTF8; $OutputEncoding = [Text.Encoding]::UTF8
$env:WINAPP_CLI_TELEMETRY_OPTOUT = '1'
$host.UI.RawUI.WindowTitle = $Title
Set-Location $WorkDir
Set-Item function:winapp ([scriptblock]::Create("& '$Winapp' @args"))
function Wrap([string]$s, [int]$n = 104) {
  $out = @(); $line = ''
  foreach ($word in ($s -split ' ')) { if (($line + ' ' + $word).Length -gt $n -and $line) { $out += $line; $line = '   ' + $word } else { $line = if ($line) { "$line $word" } else { $word } } }
  $out + $line
}
Clear-Host
foreach ($cmd in Get-Content $CommandsFile | Where-Object { $_.Trim() }) {
  Write-Host "PS $WorkDir> " -NoNewline -ForegroundColor Green; Write-Host $cmd -ForegroundColor White
  Invoke-Expression "$cmd 2>&1" | ForEach-Object { "$_" } | Where-Object { $_ -notmatch '^Run with --verbose' } | ForEach-Object { foreach ($x in (Wrap $_)) { Write-Host $x } }
  Write-Host ''
}
Start-Sleep $HoldSeconds
exit
