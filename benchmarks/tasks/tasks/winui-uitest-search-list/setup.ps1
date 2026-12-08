# Generates this run's parts catalog (Data\parts.csv, a few hundred parts) and writes docs\acceptance.md with a
# part near the end of the list, a search, and the counts the app must show. Saves a pristine copy of the app,
# which the checker builds (with and without known bugs) to run the agent's test against.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-uitest-search-list.json')
$ErrorActionPreference = 'Stop'

$kinds = @(
    @{ Prefix = 'HB'; Name = 'hex bolt'; Lengths = 16, 20, 25, 30, 40, 50, 60, 80 }
    @{ Prefix = 'SC'; Name = 'socket cap screw'; Lengths = 8, 10, 12, 16, 20, 25, 30, 40 }
    @{ Prefix = 'MS'; Name = 'machine screw'; Lengths = 6, 8, 10, 12, 16, 20 }
    @{ Prefix = 'FW'; Name = 'flat washer'; Lengths = $null }
    @{ Prefix = 'LN'; Name = 'lock nut'; Lengths = $null }
    @{ Prefix = 'WN'; Name = 'wing nut'; Lengths = $null }
    @{ Prefix = 'TR'; Name = 'threaded rod'; Lengths = 250, 500, 1000 }
    @{ Prefix = 'SP'; Name = 'spring pin'; Lengths = 10, 16, 20, 30, 40 }
)
$materials = 'Steel', 'Stainless', 'Brass', 'Nylon', 'Aluminium', 'Zinc-plated', 'Black oxide'
$queryMaterials = 'Steel', 'Stainless', 'Brass', 'Nylon', 'Aluminium'
$sizes = 'M3', 'M4', 'M5', 'M6', 'M8', 'M10', 'M12'
$cap = 250   # the "list-capped" bug shows only this many results, so the part near the end must be past it

function Test-Match([string]$Part, [string[]]$Words, [StringComparison]$How, [switch]$Any) {
    $hits = @($Words | Where-Object { $Part.IndexOf($_, $How) -ge 0 }).Count
    if ($Any) { return $hits -gt 0 }
    return $hits -eq $Words.Count
}

$found = $false
while (-not $found) {
    $n = Get-Random -Minimum 300 -Maximum 381
    $names = [System.Collections.Generic.HashSet[string]]::new()
    $numbers = [System.Collections.Generic.HashSet[string]]::new()
    $rows = [System.Collections.Generic.List[object]]::new()
    while ($rows.Count -lt $n) {
        $k = $kinds | Get-Random
        $name = "$($materials | Get-Random) $($k.Name) $($sizes | Get-Random)"
        if ($k.Lengths) { $name += " x $($k.Lengths | Get-Random)" }
        if (-not $names.Add($name)) { continue }
        do { $number = "$($k.Prefix)-$(Get-Random -Minimum 1000 -Maximum 10000)" } while (-not $numbers.Add($number))
        $rows.Add([pscustomobject]@{ Number = $number; Name = $name })
    }
    $rows = @($rows | Sort-Object Number -Culture 'en-US')
    $parts = @($rows | ForEach-Object { "$($_.Number) $($_.Name)" })

    # A search typed in lower case with its words in a different order than the names use, whose answer
    # differs from what a case-sensitive or an any-word search would give.
    foreach ($attempt in 1..40) {
        $query = "$(($sizes | Get-Random).ToLowerInvariant()) $(($queryMaterials | Get-Random).ToLowerInvariant())"
        $words = $query.Split(' ')
        $searchHits = @($parts | Where-Object { Test-Match $_ $words ([StringComparison]::OrdinalIgnoreCase) })
        $caseSensitive = @($parts | Where-Object { Test-Match $_ $words ([StringComparison]::Ordinal) }).Count
        $anyWord = @($parts | Where-Object { Test-Match $_ $words ([StringComparison]::OrdinalIgnoreCase) -Any }).Count
        if ($searchHits.Count -ge 3 -and $searchHits.Count -le 20 -and $caseSensitive -ne $searchHits.Count -and $anyWord -ne $searchHits.Count) { $found = $true; break }
    }
}
# The part near the end is not in the search results, so a list still filtered after clearing the search lacks it.
do { $deepIndex = Get-Random -Minimum ([Math]::Max($cap + 20, $n - 30)) -Maximum $n } while ($parts[$deepIndex] -in $searchHits)
$deep = $parts[$deepIndex]
$example = $searchHits[0]
$countAll = "$n results"
$countSearch = "$($searchHits.Count) results"

$data = Join-Path $Workspace 'Data'
New-Item -ItemType Directory -Force -Path $data | Out-Null
$csv = @('number,name') + @($rows | ForEach-Object { "$($_.Number),$($_.Name)" })
Set-Content -LiteralPath (Join-Path $data 'parts.csv') -Value ($csv -join "`r`n") -Encoding utf8NoBOM

$docs = Join-Path $Workspace 'docs'
New-Item -ItemType Directory -Force -Path $docs | Out-Null
$acceptance = @"
# Parts Catalog acceptance criteria

Every release of Parts Catalog must pass these checks. The catalog is Data\parts.csv.

| Item | Value |
|---|---|
| Parts in the catalog | $n |
| Count with no search | ``$countAll`` |
| Part near the end of the list | ``$deep`` |
| Search text | ``$query`` |
| Count for that search | ``$countSearch`` |
| A part that must be in those results | ``$example`` |

## 1. The full catalog

With the search box empty, the count reads ``$countAll`` and the list holds every part, including ``$deep``, which is near the end of the list (scroll down to see it).

## 2. Search ignores case and word order

Type ``$query`` in the search box. The count reads ``$countSearch``. The list shows only parts whose number or name contains every word you typed, in any order and ignoring upper and lower case, and it includes ``$example``.

## 3. Clearing the search

Clear the search box. The count reads ``$countAll`` again, and the list again holds every part, not only the search results: ``$deep`` is back near the end of the list.
"@
Set-Content -LiteralPath (Join-Path $docs 'acceptance.md') -Value ($acceptance -replace "`r?`n", "`r`n") -Encoding utf8NoBOM

# The app as handed over: its files and their hashes (the agent must not change them), plus a copy the
# checker builds from.
$taskDir = Join-Path (Split-Path $StatePath) 'winui-uitest-search-list'
$pristine = Join-Path $taskDir 'pristine'
Remove-Item -LiteralPath $taskDir -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $pristine | Out-Null
$appFiles = [ordered]@{}
foreach ($full in [System.IO.Directory]::EnumerateFiles($Workspace, '*', [System.IO.SearchOption]::AllDirectories)) {
    $rel = $full.Substring($Workspace.TrimEnd('\').Length + 1)
    if ($rel -match '^(docs|tests)\\|(^|\\)(bin|obj)\\') { continue }
    $appFiles[$rel] = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash
    $dest = Join-Path $pristine $rel
    New-Item -ItemType Directory -Force -Path (Split-Path $dest) | Out-Null
    Copy-Item -LiteralPath $full -Destination $dest
}

[ordered]@{
    testPath = 'tests\ui\run-ui-tests.ps1'
    parts = $n; countAll = $countAll; deep = $deep; deepIndex = $deepIndex
    query = $query; countSearch = $countSearch; example = $example
    caseSensitiveCount = $caseSensitive; anyWordCount = $anyWord
    appFiles = $appFiles
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Parts Catalog prepared'
