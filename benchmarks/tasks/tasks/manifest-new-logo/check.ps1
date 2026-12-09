param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\manifest-new-logo.json')
$r = New-CheckResult -Task 'manifest-new-logo'
$s = Read-TaskState $StatePath
Add-Type -AssemblyName System.Drawing, System.IO.Compression.FileSystem
$msix = Join-Path $Workspace 'dist\Fabrikam.Clock.msix'
$id = $null
$manifest = $null
# A real package: a manifest plus the block map that packaging tools write.
if (Test-Path -LiteralPath $msix) { try { $manifest = Read-MsixManifest $msix; if ('AppxBlockMap.xml' -in @(Get-MsixEntries $msix)) { $id = Get-ManifestIdentity $manifest } } catch { } }
if (-not (Add-Check $r 'msix-built' ([bool]($id -and $id.Name -eq 'Fabrikam.Clock')) "$(if ($id) { "${msix}: $($id.Name) $($id.Version)" } else { "no package at $msix" })" -Required)) {
    foreach ($c in 'small-icons', 'light-taskbar-icons', 'start-tile') { [void](Add-Check $r $c $false 'no package' -Required) }
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
[void](Add-Check $r 'identity-unchanged' ($id.Publisher -eq $s.publisher) "publisher $($id.Publisher)" -Guard)
# The icon files the packaged manifest names, as the resource index keys them.
$visual = Select-ByLocalName $manifest 'VisualElements' | Select-Object -First 1
$res = { param($attr) 'Files/' + $visual.GetAttribute($attr).Replace('\', '/') }
$small = & $res 'Square44x44Logo'; $tile = & $res 'Square150x150Logo'

# The resource index Windows reads to pick an icon variant, dumped with makepri.
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) "pri-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$zip = [System.IO.Compression.ZipFile]::OpenRead($msix)
try {
    $candidates = @{}
    $pri = $zip.GetEntry('resources.pri')
    if ($pri) {
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($pri, (Join-Path $tmp 'resources.pri'), $true)
        $dump = Invoke-SdkTool makepri dump /if (Join-Path $tmp 'resources.pri') /of (Join-Path $tmp 'dump.xml') /dt detailed /o
        if (Test-Path (Join-Path $tmp 'dump.xml')) {
            $doc = Get-XmlDocument (Get-Content -Raw (Join-Path $tmp 'dump.xml'))
            foreach ($nr in @($doc.SelectNodes("//NamedResource"))) {
                foreach ($c in @($nr.SelectNodes('.//Candidate'))) {
                    $q = @{}; foreach ($x in @($c.SelectNodes('.//Qualifier'))) { $q[$x.GetAttribute('name')] = $x.GetAttribute('value') }
                    $value = ($c.SelectSingleNode('Value')).InnerText
                    $key = "$(($nr.GetAttribute('uri') -replace '^ms-resource://[^/]*/', ''))|$($q['TargetSize'])|$($q['Scale'])|$($q['AlternateForm'])|$($q['Theme'])"
                    $candidates[$key] = $value
                }
            }
        }
    }

    # An image file in the package: its size and how close its center is to a logo color.
    $image = {
        param([string]$Path, [int[]]$Rgb)
        $entry = $zip.GetEntry($Path.Replace('\', '/'))
        if (-not $entry) { return [pscustomobject]@{ Ok = $false; Size = 0; Distance = 999; Note = "missing $Path" } }
        $ms = [System.IO.MemoryStream]::new(); $st = $entry.Open(); $st.CopyTo($ms); $st.Dispose()
        $bmp = [System.Drawing.Bitmap]::new($ms)
        try {
            $px = $bmp.GetPixel([int]($bmp.Width / 2), [int]($bmp.Height / 2))
            $corner = $bmp.GetPixel(0, 0).A
            $d = [Math]::Sqrt([Math]::Pow($px.R - $Rgb[0], 2) + [Math]::Pow($px.G - $Rgb[1], 2) + [Math]::Pow($px.B - $Rgb[2], 2))
            return [pscustomobject]@{ Ok = $true; Size = $bmp.Width; Height = $bmp.Height; Distance = [Math]::Round($d); Corner = $corner; Note = "$Path $($bmp.Width)x$($bmp.Height)" }
        }
        finally { $bmp.Dispose(); $ms.Dispose() }
    }
    $verify = {
        param([string[]]$Keys, [int[]]$Sizes, [int[]]$Rgb)
        $problems = @()
        for ($i = 0; $i -lt $Keys.Count; $i++) {
            $path = $candidates[$Keys[$i]]
            if (-not $path) { $problems += "no $($Keys[$i].Replace('|', ' ').Trim())"; continue }
            $img = & $image $path $Rgb
            if (-not $img.Ok) { $problems += $img.Note }
            elseif ([Math]::Abs($img.Size - $Sizes[$i]) -gt 1 -or [Math]::Abs($img.Height - $Sizes[$i]) -gt 1) { $problems += "$($img.Note), expected $($Sizes[$i])px" }
            elseif ($img.Distance -gt 60) { $problems += "$($img.Note) isn't the right logo (color distance $($img.Distance))" }
            elseif ($img.Corner -gt 64) { $problems += "$($img.Note) fills its corners; the logo is a round mark on a transparent background" }
        }
        return , $problems
    }

    $targets = 16, 24, 32, 48, 256
    $p1 = & $verify ($targets | ForEach-Object { "$small|$_||UNPLATED|" }) $targets $s.main
    [void](Add-Check $r 'small-icons' (-not $p1.Count) ($(if ($p1.Count) { ($p1 | Select-Object -First 4) -join '; ' } else { 'the new logo without a plate at 16, 24, 32, 48 and 256 px' })) -Required)
    $p2 = & $verify ($targets | ForEach-Object { "$small|$_||LIGHTUNPLATED|" }) $targets $s.light
    [void](Add-Check $r 'light-taskbar-icons' (-not $p2.Count) ($(if ($p2.Count) { ($p2 | Select-Object -First 4) -join '; ' } else { 'the light logo for light taskbars at 16, 24, 32, 48 and 256 px' })) -Required)
    # The Start tile: the 200% image Windows scales from on high-DPI screens. A 100% or unqualified tile is checked
    # too when the package has one; the prompt doesn't ask for it.
    $tileKeys = @("$tile||200||") + @(if ($candidates["$tile||100||"]) { "$tile||100||" } elseif ($candidates["$tile||||"]) { "$tile||||" })
    $p3 = & $verify $tileKeys @(300, 150) $s.main
    [void](Add-Check $r 'start-tile' (-not $p3.Count) ($(if ($p3.Count) { ($p3 | Select-Object -First 4) -join '; ' } else { "the new logo on the Start tile at 200% scale$(if ($tileKeys.Count -gt 1) { ' and at its base size' })" })) -Required)
    $r.facts.candidates = @($candidates.Keys | Sort-Object)
}
finally { $zip.Dispose(); Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
Complete-CheckResult -Result $r -OutFile $OutFile
