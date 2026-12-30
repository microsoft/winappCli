# Makes a short silent animated preview of each recorded clip, for showing inline in the review comment. GitHub serves
# an MP4 from a branch as application/octet-stream, so it never plays inline; animated WebP (image/webp) and GIF do.
# For every <name>.mp4 in -Media it writes <name>.preview.webp (or .gif if WebP fails): about -Seconds around the
# clip's key moment, at most -Width wide, -Fps, under -MaxBytes (retried at 720 px / 8 fps). If none can be made, it
# writes <name>.preview.png (the key-moment frame); the publisher then shows that still with a ▶ link.
# Key moment, in order: meta.json videos[].key_moment (seconds, set by the reviewer), the biggest visual change in the
# clip (ffmpeg scene score, skipping the first second), the middle of the clip.
# In the review job this runs after the agent has finished, in a step without the token, with the pinned ffmpeg.
param([Parameter(Mandatory)][string]$Media, [string]$Meta, [string]$Ffmpeg = 'ffmpeg', [ValidateSet('gif', 'webp')][string[]]$Format = @('webp', 'gif'),
  [int]$Width = 960, [int]$Fps = 10, [double]$Seconds = 8, [long]$MaxBytes = 3MB)
$ErrorActionPreference = 'Stop'
$ffprobe = if (Split-Path $Ffmpeg) { Join-Path (Split-Path $Ffmpeg) ('ffprobe' + [IO.Path]::GetExtension($Ffmpeg)) } else { 'ffprobe' }
$inv = [Globalization.CultureInfo]::InvariantCulture
function F([double]$x) { $x.ToString('0.###', $inv) }

$keys = @{}
if ($Meta -and (Test-Path $Meta)) {
  try {
    foreach ($v in @((Get-Content $Meta -Raw | ConvertFrom-Json).videos)) {
      $k = $v.key_moment; if ($null -ne $k -and "$k" -match '^\d+(\.\d+)?$') { $keys[(Split-Path "$($v.file)" -Leaf)] = [double]::Parse("$k", $inv) }
    }
  } catch { }
}

function Get-Duration([string]$clip) {
  $d = & $ffprobe -v error -show_entries format=duration -of default=nw=1:nk=1 $clip 2>$null
  $x = 0.0; if ([double]::TryParse("$d".Trim(), [Globalization.NumberStyles]::Float, $inv, [ref]$x)) { $x } else { 0.0 }
}
function Get-SceneMoment([string]$clip) {
  $tmp = [IO.Path]::GetTempFileName()
  try {
    $esc = $tmp.Replace('\', '/').Replace(':', '\:')
    & $Ffmpeg -hide_banner -loglevel error -i $clip -vf "select='gte(scene,0)',metadata=print:key=lavfi.scene_score:file='$esc'" -an -f null - 2>$null
    $best = $null; $bestScore = 0.0; $t = $null
    foreach ($l in Get-Content $tmp) {
      if ($l -match 'pts_time:([\d.]+)') { $t = [double]::Parse($Matches[1], $inv) }
      elseif ($l -match 'lavfi\.scene_score=([\d.]+)' -and $null -ne $t -and $t -ge 1.0) {
        $s = [double]::Parse($Matches[1], $inv); if ($s -gt $bestScore) { $bestScore = $s; $best = $t }
      }
    }
    if ($bestScore -ge 0.01) { $best } else { $null }
  } finally { Remove-Item $tmp -Force -ErrorAction SilentlyContinue }
}

$results = foreach ($clip in @(Get-ChildItem $Media -Filter *.mp4 -File)) {
  $base = [IO.Path]::GetFileNameWithoutExtension($clip.Name)
  $dur = Get-Duration $clip.FullName
  if ($dur -le 0) { [pscustomobject]@{ clip = $clip.Name; result = 'skipped: unreadable' }; continue }
  $src = 'meta'; $key = $keys[$clip.Name]
  if ($null -eq $key) { $src = 'scene'; $key = Get-SceneMoment $clip.FullName }
  if ($null -eq $key) { $src = 'middle'; $key = $dur / 2 }
  $key = [Math]::Min([Math]::Max(0, $key), $dur)
  $len = [Math]::Min($Seconds, $dur)
  $start = [Math]::Max(0, [Math]::Min($key - 2.5, $dur - $len))
  $made = $null; $out = $null
  $tries = foreach ($fmt in $Format) { @{ fmt = $fmt; w = $Width; fps = $Fps }; @{ fmt = $fmt; w = [Math]::Min($Width, 720); fps = [Math]::Min($Fps, 8) } }
  foreach ($try in $tries) {
    if ($out) { Remove-Item $out -Force -ErrorAction SilentlyContinue }
    $out = Join-Path $Media "$base.preview.$($try.fmt)"
    $scale = "fps=$($try.fps),scale='min($($try.w),iw)':-2:flags=lanczos"
    if ($try.fmt -eq 'gif') {
      & $Ffmpeg -hide_banner -loglevel error -y -ss (F $start) -t (F $len) -i $clip.FullName -an `
        -vf "$scale,split[a][b];[a]palettegen=max_colors=128:stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4:diff_mode=rectangle" -loop 0 $out 2>$null
    } else {
      & $Ffmpeg -hide_banner -loglevel error -y -ss (F $start) -t (F $len) -i $clip.FullName -an -vf $scale -c:v libwebp_anim -lossless 0 -q:v 60 -compression_level 6 -loop 0 $out 2>$null
    }
    if (-not $LASTEXITCODE -and (Test-Path $out) -and (Get-Item $out).Length -gt 0 -and (Get-Item $out).Length -le $MaxBytes) { $made = $try; break }
  }
  if ($made) {
    [pscustomobject]@{ clip = $clip.Name; result = "$($made.fmt) $($made.w)px $($made.fps)fps"; start = [Math]::Round($start, 1); length = [Math]::Round($len, 1); key = [Math]::Round($key, 1); key_from = $src; kb = [Math]::Round((Get-Item $out).Length / 1KB) }
  } else {
    if ($out) { Remove-Item $out -Force -ErrorAction SilentlyContinue }
    $png = Join-Path $Media "$base.preview.png"
    & $Ffmpeg -hide_banner -loglevel error -y -ss (F ([Math]::Max(0, [Math]::Min($key, $dur - 0.1)))) -i $clip.FullName -frames:v 1 -vf "scale='min($Width,iw)':-2" $png 2>$null
    $r = if (-not $LASTEXITCODE -and (Test-Path $png)) { 'still' } else { 'failed' }
    [pscustomobject]@{ clip = $clip.Name; result = $r; key = [Math]::Round($key, 1); key_from = $src }
  }
}
$results | ForEach-Object { "preview: $($_.clip) -> $($_.result)$(if ($_.key_from) { " (key $($_.key) s from $($_.key_from)$(if ($null -ne $_.start) { ", $($_.start)+$($_.length) s, $($_.kb) KB" }))" })" }
