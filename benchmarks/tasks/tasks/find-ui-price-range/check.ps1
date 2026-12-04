param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\find-ui-price-range.json')
$r = New-CheckResult -Task 'find-ui-price-range'
$s = Read-TaskState $StatePath
$files = @(Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.xaml', '*.cs', '*.csproj' -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })
$project = @($files | Where-Object Extension -eq '.csproj' | Sort-Object { $_.Name -ne 'ShopFilters.csproj' }) | Select-Object -First 1
if (-not $project) {
    [void](Add-Check $r 'builds' $false 'no .csproj' -Required)
    Complete-CheckResult -Result $r -OutFile $OutFile
    return
}
$build = Invoke-DotnetBuild $project.FullName
# The fixture already builds, so building is a guard: it must still hold but isn't progress.
[void](Add-Check $r 'builds' $build.Ok $build.Detail -Guard)

# Every two-handle range control: elements in the app's XAML, and ones created in C#.
$code = (@($files | Where-Object Extension -eq '.cs' | ForEach-Object { Get-CSharpCode $_.FullName }) -join "`n")
$ranges = foreach ($f in $files | Where-Object Extension -eq '.xaml') {
    try { $doc = Get-XmlDocument (Get-Content -Raw -LiteralPath $f.FullName) } catch { continue }
    foreach ($e in @($doc.SelectNodes("//*[local-name()='RangeSelector']"))) { [pscustomobject]@{ File = $f.Name; Element = $e } }
}
$ranges = @($ranges)
if ($code -cmatch '\bnew\s+(global::)?(CommunityToolkit\.WinUI\.Controls\.)?RangeSelector\b') { $ranges += [pscustomobject]@{ File = 'C# code'; Element = $null } }
[void](Add-Check $r 'range-control' ([bool]$ranges.Count) "two-handle range controls in XAML or code: $($ranges.Count)$(if ($ranges.Count) { " ($(@($ranges.File) -join ', '))" })" -Required)

$attr = { param($e, $n) if (-not $e) { return $null }; $a = $e.Attributes | Where-Object LocalName -eq $n | Select-Object -First 1; if ($a) { $a.Value } else { $null } }
$twoWay = { param($v, $prop) $v -and $v -match "\b$prop\b" -and $v -match 'Mode\s*=\s*TwoWay' }
$number = { param($v, $want, $const) $v -and ($v -match "\b$const\b" -or ([double]::TryParse($v, [ref]$null) -and [double]$v -eq [double]$want)) }
$bound = $false; $limited = $false; $detail = 'no range control'
foreach ($x in $ranges) {
    $e = $x.Element
    $start = & $attr $e 'RangeStart'; $end = & $attr $e 'RangeEnd'
    $b = ((& $twoWay $start 'MinPrice') -and (& $twoWay $end 'MaxPrice')) -or ($code -match 'MinPrice\s*=.*RangeStart' -and $code -match 'MaxPrice\s*=.*RangeEnd') -or ($code -match 'RangeStartProperty' -and $code -match 'RangeEndProperty' -and $code -match '\bMinPrice\b' -and $code -match '\bMaxPrice\b')
    $max = & $attr $e 'Maximum'; $stepV = & $attr $e 'StepFrequency'; $min = & $attr $e 'Minimum'
    $l = ((& $number $max $s.ceiling 'PriceCeiling') -or $code -match "\bMaximum\s*=\s*(.*PriceCeiling|$([regex]::Escape($s.ceiling))(\.0+)?d?\s*[,;}])") -and
         ((& $number $stepV $s.step 'PriceStep') -or $code -match "\bStepFrequency\s*=\s*(.*PriceStep|$([regex]::Escape($s.step))(\.0+)?d?\s*[,;}])") -and
         (-not $min -or ([double]::TryParse($min, [ref]$null) -and [double]$min -eq 0)) -and ($code -notmatch '\bMinimum\s*=\s*(?=\S)(?!0(\.0+)?d?\s*[,;}])')
    $bound = $bound -or $b; $limited = $limited -or $l
    $detail = "RangeStart='$start' RangeEnd='$end' Minimum='$min' Maximum='$max' StepFrequency='$stepV' (this run: ceiling $($s.ceiling), step $($s.step))"
}
[void](Add-Check $r 'drives-the-filter' $bound "the range's handles update the view model's MinPrice and MaxPrice: $bound; $detail" -Required)
[void](Add-Check $r 'price-limits' $limited "the range runs from 0 to the catalog's price ceiling in its price step: $limited; $detail" -Required)

# Guard: the product list still shows the filtered results.
$xamlAll = (@($files | Where-Object Extension -eq '.xaml' | ForEach-Object { Get-Content -Raw -LiteralPath $_.FullName }) -join "`n")
$listBound = $xamlAll -match 'ItemsSource="\{(x:Bind|Binding) (Path=)?ViewModel\.Results' -or $code -match 'ItemsSource\s*=\s*[\w.]*Results\b'
[void](Add-Check $r 'product-list-intact' $listBound "the product list still shows the view model's filtered Results: $listBound" -Guard)

# Guard: the catalog's limits are the ones setup set; changing them to fit isn't the job.
$vm = @($files | Where-Object Name -eq 'FilterViewModel.cs') | Select-Object -First 1
$vmText = $vm ? (Get-Content -Raw -LiteralPath $vm.FullName) : ''
$kept = $vmText -match "PriceCeiling\s*=\s*$($s.ceiling)\s*;" -and $vmText -match "PriceStep\s*=\s*$($s.step)\s*;"
[void](Add-Check $r 'catalog-limits-unchanged' $kept "FilterViewModel.PriceCeiling = $($s.ceiling) and PriceStep = $($s.step) are unchanged: $kept" -Guard)

# The prompt asks to replace the two number boxes.
$xamlText = (@($files | Where-Object Extension -eq '.xaml' | ForEach-Object { Get-Content -Raw -LiteralPath $_.FullName }) -join "`n")
$boxes = [regex]::Matches($xamlText, '<NumberBox[^>]*(MinPrice|MaxPrice)').Count
[void](Add-Check $r 'number-boxes-replaced' ($boxes -eq 0) "number boxes still bound to the price: $boxes" -Required)
Complete-CheckResult -Result $r -OutFile $OutFile
