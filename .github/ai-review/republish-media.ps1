# Republish, step 1 (read-only job, pinned ffmpeg): finds the clip links in this PR's posted review comments that have
# no preview yet, downloads those MP4s from the media branch, and makes their animated previews (make-previews.ps1).
# Writes -Out/<media path without .mp4>.preview.<webp|gif|png>; the publish job commits them and rewrites the comments.
param([Parameter(Mandatory)][string]$Out, [Parameter(Mandatory)][string]$Ffmpeg)
$ErrorActionPreference = 'Stop'
$lib = Join-Path $PSScriptRoot 'lib'
Import-Module (Join-Path $lib 'WorkerCore.psm1') -Force; Import-Module (Join-Path $lib 'AiReview.psm1') -Force
$cfg = Get-AiConfig $PSScriptRoot
$tgt = $cfg.target_repo; $M = [int]$env:TARGET_PR
if ($M -le 0) { throw 'bad target_pr' }
$rec = Get-PrRecord (Read-PrState $cfg $M) $M
$texts = @(foreach ($id in @(Get-FinalIds $rec)) { (Get-OwnComment $tgt $id).body })
if ($rec.Contains('carry') -and $rec.carry -is [Collections.IDictionary]) { foreach ($k in @($rec.carry.Keys)) { foreach ($e in @($rec.carry[$k])) { if ($e) { $texts += "$($e.md)" } } } }
$links = @{}
foreach ($t in $texts) {
  foreach ($m in [regex]::Matches("$t", (Get-ClipLinkPattern $tgt))) { $links["$($m.Groups['commit'].Value)/$($m.Groups['path'].Value)"] = $m }
}
Write-Status "clips without a preview: $($links.Count)"
New-Item -ItemType Directory -Force $Out | Out-Null
foreach ($k in $links.Keys) {
  $m = $links[$k]; $path = $m.Groups['path'].Value; $commit = $m.Groups['commit'].Value
  $dir = Join-Path $Out (Split-Path $path); New-Item -ItemType Directory -Force $dir | Out-Null
  $f = Join-Path $dir (Split-Path $path -Leaf)
  curl.exe -sfL -H "Authorization: Bearer $env:GH_TOKEN" -H 'Accept: application/vnd.github.raw' -o $f "https://api.github.com/repos/$tgt/contents/$path`?ref=$commit"
  if (-not (Test-MediaFile $f)) { Write-Status "skipped $(Split-Path $path -Leaf): not a valid MP4"; Remove-Item $f -Force -ErrorAction SilentlyContinue; continue }
}
foreach ($d in @(Get-ChildItem $Out -Recurse -Directory) + @(Get-Item $Out)) {
  if (@(Get-ChildItem $d.FullName -Filter *.mp4 -File).Count) { & (Join-Path $PSScriptRoot 'review/host/make-previews.ps1') -Media $d.FullName -Ffmpeg $Ffmpeg }
}
Get-ChildItem $Out -Recurse -Filter *.mp4 -File | Remove-Item -Force
Write-Status "previews made: $(@(Get-ChildItem $Out -Recurse -Filter '*.preview.*' -File).Count)"
