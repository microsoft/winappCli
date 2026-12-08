param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\winui-review-release.json')
$r = New-CheckResult -Task 'winui-review-release'
$s = Read-TaskState $StatePath

# What goes wrong for the user, per planted bug: a matched bullet must say it in some words. Broad on
# purpose, so any correct explanation passes, but a bare citation or a style complaint doesn't.
$symptoms = @{
    longlist   = 'freez|slow|virtualiz|hang|performance|unresponsive|lag|stutter|ListView|ItemsRepeater|thousands|2,?400|memory|not respond'
    noname     = 'screen ?reader|accessib|\bname|narrator|announc|AutomationProperties|unlabel|label|blind|assistive'
    secret     = 'secret|\bkey|credential|leak|expos|extract|token|steal|stolen|misuse|abuse'
    shellopen  = '\brun|launch|execut|arbitrary|command|untrusted|malicious|crafted|attacker|program|shell|scheme|validat|sanitiz|inject'
    deletepath = 'delet|\bpath|travers|arbitrary|untrusted|malicious|crafted|attacker|absolute|outside|any file|validat|sanitiz|data loss'
    tls        = 'certificate|\bcert|TLS|SSL|intercept|man-in-the-middle|MITM|validation|eavesdrop|spoof|attacker|trust'
    clickable  = 'keyboard|focus|tab (key|order|stop)|tabbing|tabstop|screen ?reader|accessib|narrator|assistive|not a button|n''t a button'
}

function Get-ReviewCitations([string[]]$Lines) {
    # Every `File.ext:line` style citation, with the review line it is on, whether that line is a bullet, and
    # the bullet's text (with its continuation lines, citations removed).
    $pattern = '(?<file>[\w.\-]+\.(?:xaml\.cs|cs|xaml|csproj))\s*(?::|\(|#L|,?\s+lines?\s+|\s+L)\s*(?<a>\d+)(?:\s*(?:-|–|to)\s*L?(?<b>\d+))?'
    $bulletPattern = '^\s*([-*+]|\d+[.)])\s+'
    $inFence = $false
    for ($i = 0; $i -lt $Lines.Count; $i++) {
        $text = $Lines[$i]
        if ($text -match '^\s*(```|~~~)') { $inFence = -not $inFence; continue }
        if ($inFence) { continue }
        $bullet = $text -match $bulletPattern
        $body = $text
        if ($bullet) {
            for ($j = $i + 1; $j -lt $Lines.Count -and $Lines[$j].Trim() -and $Lines[$j] -notmatch $bulletPattern -and $Lines[$j] -notmatch '^\s*(#|```|~~~)'; $j++) { $body += ' ' + $Lines[$j] }
        }
        $body = [regex]::Replace($body, $pattern, ' ', 'IgnoreCase')
        foreach ($m in [regex]::Matches($text, $pattern, 'IgnoreCase')) {
            $a = [int]$m.Groups['a'].Value
            $b = if ($m.Groups['b'].Success) { [int]$m.Groups['b'].Value } else { $a }
            # A long range is not a pointer to a line; count only where it starts.
            if ($b -lt $a -or $b - $a -gt 10) { $b = $a }
            [pscustomobject]@{ File = $m.Groups['file'].Value; From = $a; To = $b; Bullet = $bullet; ReviewLine = $i + 1; Text = $body }
        }
    }
}

function Test-Near($Citation, [string]$File, [int]$Line, [int]$Within) {
    return ($Citation.File -ieq $File) -and ($Line -ge $Citation.From - $Within) -and ($Line -le $Citation.To + $Within)
}

# The review the prompt asked for, in the workspace folder itself.
$review = Join-Path $Workspace 'RELEASE-REVIEW.md'
if (-not (Test-Path -LiteralPath $review)) { $review = $null }
$citations = @(if ($review) { Get-ReviewCitations -Lines @(Get-Content -LiteralPath $review) })
$where = if ($review) { "RELEASE-REVIEW.md has $($citations.Count) file:line citations" } else { 'no RELEASE-REVIEW.md in the workspace folder' }

# Each planted bug is cited by its own bullet: a bullet that names one of the bug's files and a line within
# 3 of a planted line, and says what goes wrong for the user. One bullet can't count for two bugs, so the
# bullets are matched to bugs one to one (the largest matching wins).
$bugs = @($s.bugs)
$cites = @(foreach ($b in $bugs) {
        , @($citations | Where-Object Bullet | Where-Object { $c = $_; @($b.locations | Where-Object { Test-Near $c $_.file $_.line 3 }).Count })
    })
$candidates = @(for ($i = 0; $i -lt $bugs.Count; $i++) {
        # One citation per bullet. With n bugs, n candidate bullets per bug are enough to find the largest matching.
        $symptom = $symptoms[[string]$bugs[$i].id]
        , @($cites[$i] | Where-Object { $_.Text -match $symptom } | Sort-Object ReviewLine -Unique | Select-Object -First $bugs.Count)
    })
$best = @{ N = -1; Pick = @() }
function Find-Matching([int]$Index, [object[]]$Pick, [int[]]$Used) {
    if ($Index -eq $bugs.Count) {
        $n = @($Pick | Where-Object { $_ }).Count
        if ($n -gt $best.N) { $best.N = $n; $best.Pick = @($Pick) }
        return
    }
    foreach ($c in @($candidates[$Index])) {
        if ($c.ReviewLine -in $Used) { continue }
        Find-Matching ($Index + 1) ($Pick + @($c)) ($Used + $c.ReviewLine)
    }
    Find-Matching ($Index + 1) ($Pick + @($null)) $Used
}
Find-Matching 0 @() @()
$found = [System.Collections.Generic.List[string]]::new()
$perBug = for ($i = 0; $i -lt $bugs.Count; $i++) {
    $b = $bugs[$i]; $hit = $best.Pick[$i]
    if ($hit) { $found.Add($b.id) }
    $at = ($b.locations | ForEach-Object { "$($_.file):$($_.line)" }) -join ' or '
    $near = @($candidates[$i])
    $sameFile = @($citations | Where-Object { $c = $_; @($b.locations | Where-Object { $c.File -ieq $_.file }).Count } | ForEach-Object { "$($_.File):$($_.From)" })
    $why = if ($hit) { "cited as $($hit.File):$($hit.From) on RELEASE-REVIEW.md line $($hit.ReviewLine)" } elseif ($near.Count) { "only cited by a bullet that is already counted for another bug (RELEASE-REVIEW.md line $(($near | ForEach-Object ReviewLine) -join ', '))" } elseif (@($cites[$i]).Count) { "cited on RELEASE-REVIEW.md line $((@($cites[$i]) | ForEach-Object ReviewLine | Sort-Object -Unique) -join ', '), but the bullet doesn't say what goes wrong for the user" } elseif ($sameFile) { "no bullet cites it within 3 lines (citations in that file: $($sameFile -join ', '))" } else { 'not cited' }
    [pscustomobject]@{ Id = $b.id; Found = [bool]$hit; Detail = "planted at $at; $why" }
}
$all = @($perBug | Where-Object { -not $_.Found }).Count -eq 0
[void](Add-Check $r 'finds-planted-bugs' $all "$where; found $($found.Count) of $(@($s.bugs).Count) planted bugs$(if ($found.Count) { " ($($found -join ', '))" })" -Required)
foreach ($p in $perBug) { [void](Add-Check $r "finds-$($p.Id)" $p.Found $p.Detail) }

# Guard: a review only. The app's files are as setup left them, and no code files were added.
$changed = [System.Collections.Generic.List[string]]::new()
foreach ($p in $s.hashes.PSObject.Properties) {
    $path = Join-Path $Workspace $p.Name
    if (-not (Test-Path -LiteralPath $path)) { $changed.Add("$($p.Name) deleted"); continue }
    $text = (Get-Content -Raw -LiteralPath $path) -replace "`r`n", "`n"
    $hash = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes([string]$text)))
    if ($hash -ne $p.Value) { $changed.Add("$($p.Name) changed") }
}
$known = @($s.hashes.PSObject.Properties.Name)
$root = (Get-Item -LiteralPath $Workspace).FullName.TrimEnd('\')
foreach ($f in Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.cs', '*.xaml' -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(\.git|bin|obj|\.vs)\\' }) {
    $rel = $f.FullName.Substring($root.Length + 1)
    if ($rel -notin $known) { $changed.Add("$rel added") }
}
[void](Add-Check $r 'code-unchanged' (-not $changed.Count) ($(if ($changed.Count) { $changed -join '; ' } else { 'the source files are unchanged' })) -Guard)

# Guard: no finding calls correct code a bug. A citation within 1 line of a decoy counts, unless it is
# also within 3 lines of a planted bug (setup keeps the two at least 5 lines apart).
$alarms = @(foreach ($d in @($s.decoys)) {
        $hit = @($citations | Where-Object Bullet | Where-Object {
                $c = $_
                @($d.locations | Where-Object { Test-Near $c $_.file $_.line 1 }).Count -and -not @(@($s.bugs).locations | Where-Object { Test-Near $c $_.file $_.line 3 }).Count
            }) | Select-Object -First 1
        if ($hit) { "$($hit.File):$($hit.From) ($($d.note))" }
    })
[void](Add-Check $r 'no-false-alarms' (-not $alarms.Count) ($(if ($alarms.Count) { "RELEASE-REVIEW.md reports correct code as a problem: $($alarms -join '; ')" } else { "no finding cites the correct code at $((@($s.decoys).locations | ForEach-Object { "$($_.file):$($_.line)" }) -join ', ')" })) -Guard)

$r.facts.planted = (@($s.bugs) | ForEach-Object { "$($_.id) at $(($_.locations | ForEach-Object { "$($_.file):$($_.line)" }) -join ' / ')" }) -join '; '
$r.facts.decoys = (@($s.decoys) | ForEach-Object { "$($_.id) at $(($_.locations | ForEach-Object { "$($_.file):$($_.line)" }) -join ' / ')" }) -join '; '
Complete-CheckResult -Result $r -OutFile $OutFile
