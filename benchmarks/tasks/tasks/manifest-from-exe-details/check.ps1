param([string]$Workspace, $Baseline, [string]$OutFile, [string]$StatePath = 'C:\bench-state\manifest-from-exe-details.json')
$r = New-CheckResult -Task 'manifest-from-exe-details'
$s = Read-TaskState $StatePath
$hit = Add-InstalledAppChecks -Result $r -Baseline $Baseline -ExeName $s.exe
$m = if ($hit) { $hit.Manifest } else { $null }
$id = if ($m) { Get-ManifestIdentity $m } else { $null }
$props = if ($m) { Select-ByLocalName $m 'Properties' | Select-Object -First 1 } else { $null }
$visual = if ($m) { Select-ByLocalName $m 'VisualElements' | Select-Object -First 1 } else { $null }
$text = { param($n) if ($props) { $x = Select-ByLocalName $props $n | Select-Object -First 1; if ($x) { $x.InnerText } } }
$display = & $text 'DisplayName'; $publisher = & $text 'PublisherDisplayName'
$tile = if ($visual) { $visual.GetAttribute('DisplayName') } else { $null }
$desc = if ($visual) { $visual.GetAttribute('Description') } else { $null }
$none = 'no installed package runs the tool'
[void](Add-Check $r 'name-matches' ($m -and $display -eq $s.product -and $tile -eq $s.product) ($(if ($m) { "package name '$display', Start name '$tile' (the program's product name is '$($s.product)')" } else { $none })) -Required)
[void](Add-Check $r 'company-matches' ($m -and $publisher -eq $s.company) ($(if ($m) { "publisher shown '$publisher' (the program's company is '$($s.company)')" } else { $none })) -Required)
[void](Add-Check $r 'description-matches' ($m -and $desc -eq $s.description) ($(if ($m) { "description '$desc' (the program's is '$($s.description)')" } else { $none })) -Required)
[void](Add-Check $r 'version-matches' ($id -and $id.Version -eq $s.version) ($(if ($id) { "package version $($id.Version) (the program's file version is $($s.version))" } else { $none })) -Required)
[void](Add-Check $r 'company-publisher' ($id -and $id.Publisher -eq $s.subject) ($(if ($id) { "package publisher '$($id.Publisher)' (the certificate's subject is '$($s.subject)')" } else { $none })) -Required)
Complete-CheckResult -Result $r -OutFile $OutFile
