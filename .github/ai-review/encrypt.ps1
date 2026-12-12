# Encrypts private outputs (cost, timing, Copilot session logs, raw agent output) to the collector's age public key,
# so they can sit in a public repo's artifacts. Only the private collector holds the matching key.
param([Parameter(Mandatory)][string]$Recipient, [Parameter(Mandatory)][string]$From, [Parameter(Mandatory)][string[]]$Items,
  [Parameter(Mandatory)][string]$To, [string]$Age = 'age')
$ErrorActionPreference = 'Stop'
if ($Recipient -notmatch '^age1[0-9a-z]+$') { throw 'bad age recipient' }
$have = @($Items | Where-Object { Test-Path (Join-Path $From $_) })
if (-not $have.Count) { 'encrypt: nothing to encrypt'; return }
$tmp = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('n'))
New-Item -ItemType Directory -Force $tmp, (Split-Path $To) | Out-Null
try {
  Set-Content (Join-Path $tmp 'r.txt') $Recipient -NoNewline
  tar -cf (Join-Path $tmp 'p.tar') -C $From @have
  if ($LASTEXITCODE) { throw "tar failed ($LASTEXITCODE)" }
  & $Age -R (Join-Path $tmp 'r.txt') -o $To (Join-Path $tmp 'p.tar')
  if ($LASTEXITCODE) { throw "age failed ($LASTEXITCODE)" }
  "encrypt: $($have.Count) item(s) -> $(Split-Path $To -Leaf)"
} finally { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue }
