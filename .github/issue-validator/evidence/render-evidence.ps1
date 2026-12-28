# Host: renders one annotated before -> after image from a spec (see annotate.py), running OCR on each image first.
# Never throws: prints "ok <out>" or "failed: <why>" and exits 0/1, so the review can fall back to plain screenshots.
#   pwsh -File render-evidence.ps1 -Spec <spec.json> -Out <out.png>
param([Parameter(Mandatory)][string]$Spec, [Parameter(Mandatory)][string]$Out)
try {
  $s = Get-Content $Spec -Raw | ConvertFrom-Json
  foreach ($r in $s.rows) { foreach ($img in @($r.before, $r.after) | Where-Object { $_ }) {
    $j = [IO.Path]::ChangeExtension($img, '.ocr.json')
    if (-not (Test-Path $j)) { $o = powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'ocr.ps1') -Image $img -Out $j 2>&1; if (-not (Test-Path $j)) { throw "OCR failed for ${img}: $o" } }
  } }
  $py = python (Join-Path $PSScriptRoot 'annotate.py') $Spec $Out 2>&1
  if ($LASTEXITCODE -or -not (Test-Path $Out)) { throw "annotate failed: $($py -join ' ')" }
  "ok $Out"; exit 0
} catch { "failed: $($_.Exception.Message)"; exit 1 }
