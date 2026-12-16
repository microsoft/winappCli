<#
.SYNOPSIS
  Writes journeys\compiler-stress.json: one session of many saves that add and remove a reference to a control
  library (Chips, no XAML of its own) and use its control, with XAML saves to the app's page and UserControl and to a
  class library's UserControl, dictionary and new controls. Results record the compiler services after each save.
.EXAMPLE
  .\tests\watch-journeys\New-CompilerStress.ps1 -Cycles 30
#>
param([int]$Cycles = 30, [string]$Out = (Join-Path $PSScriptRoot 'journeys\compiler-stress.json'))
$ErrorActionPreference = 'Stop'
$lib = Get-Content (Join-Path $PSScriptRoot 'journeys\library-xaml.json') -Raw | ConvertFrom-Json
$setup = [System.Collections.Generic.List[object]]::new()
$lib.setup | ForEach-Object { $setup.Add($_) }
$setup.Add([ordered]@{ file = 'Chips/Chips.csproj'; op = 'create-file'; text = @(
    '<Project Sdk="Microsoft.NET.Sdk">', '  <PropertyGroup>', '    <TargetFramework>net10.0-windows10.0.26100.0</TargetFramework>',
    '    <TargetPlatformMinVersion>10.0.17763.0</TargetPlatformMinVersion>', '    <UseWinUI>true</UseWinUI>', '    <WinUISDKReferences>false</WinUISDKReferences>',
    '    <Nullable>enable</Nullable>', '  </PropertyGroup>', '  <ItemGroup>',
    '    <PackageReference Include="Microsoft.Windows.SDK.BuildTools" Version="10.0.28000.2526" />',
    '    <PackageReference Include="Microsoft.WindowsAppSDK.WinUI" Version="2.7.0" />', '  </ItemGroup>', '</Project>') })
$setup.Add([ordered]@{ file = 'Chips/Chip.cs'; op = 'create-file'; text = @('using Microsoft.UI.Xaml.Controls;', '', 'namespace Chips;', '', '// A control library with no XAML of its own.', 'public partial class Chip : Button', '{', '}') })

$ref = '<ProjectReference Include="..\Controls\Controls.csproj" />'
$chipsRef = '<ProjectReference Include="..\Chips\Chips.csproj" />'
$ns = 'xmlns:lib="using:Controls">'
$badge = '            <lib:Badge x:Name="LibBadge" />'
$steps = [System.Collections.Generic.List[object]]::new()
function Step($id, $title, $edits, $checks, $v1 = 'live') {
    $steps.Add([ordered]@{ id = $id; title = $title; edits = @($edits); expect = [ordered]@{ v1 = $v1; today = $(if ($v1 -eq 'live') { 'applied' } else { $v1 }); stock = 'not-applied|unchanged|applied' }; checks = @($checks) })
}
function Edit($file, $op, $find, $text) { [ordered]@{ file = $file; op = $op; find = $find; text = $text } }
function Check($assert, $target, $value) { $c = [ordered]@{ assert = $assert; target = $target }; if ($null -ne $value) { $c.value = $value }; $c }

$header = 'Text="Contacts"'; $badgeText = 'Text="badge-v1"'; $card = 'Text="card-v1"'; $libText = '>lib-v1<'
for ($k = 1; $k -le $Cycles; $k++) {
    $p = '{0:D2}' -f $k
    Step "s$p-add-ref" "Cycle $k`: add a reference to the control library Chips" (Edit 'App/TodoBench.csproj' 'replace' $ref "$ref`n    $chipsRef") (Check 'exists' 'HelloButton') $(if ($k -eq 1) { 'live' } else { 'unchanged' })
    Step "s$p-use-chip" "Cycle $k`: use its control on the page" @(
        (Edit 'App/ContactsPage.xaml' 'replace' $ns "xmlns:lib=`"using:Controls`"`n    xmlns:chips=`"using:Chips`">"),
        (Edit 'App/ContactsPage.xaml' 'insert-after' $badge "`n            <chips:Chip x:Name=`"Chip$p`" Content=`"chip-$p`" />")) (Check 'exists' "Chip$p")
    # While Chips is referenced: the app's type information then still resolves Chip (once it's removed, a new type in a
    # page restarts the app with WMC1015).
    if ($k % 4 -eq 0) {
        $use = "`n            <lib:Fresh$p x:Name=`"Fresh${p}Box`" />"
        Step "s$p-new-control" "Cycle $k`: a new control in the library, used from the page" @(
            [ordered]@{ file = "Controls/Fresh$p.xaml"; op = 'create-file'; text = @('<?xml version="1.0" encoding="utf-8" ?>',
                "<UserControl x:Class=`"Controls.Fresh$p`" xmlns=`"http://schemas.microsoft.com/winfx/2006/xaml/presentation`" xmlns:x=`"http://schemas.microsoft.com/winfx/2006/xaml`">",
                "    <TextBlock x:Name=`"Fresh${p}Text`" Text=`"fresh-$p`" />", '</UserControl>') },
            [ordered]@{ file = "Controls/Fresh$p.xaml.cs"; op = 'create-file'; text = @('using Microsoft.UI.Xaml.Controls;', '', 'namespace Controls;', '',
                "public sealed partial class Fresh$p : UserControl", '{', "    public Fresh$p()", '    {', '        InitializeComponent();', '    }', '}') },
            (Edit 'App/ContactsPage.xaml' 'insert-after' $badge $use)) (Check 'text-equals' "Fresh${p}Text" "fresh-$p")
        Step "s$p-drop-control" "Cycle $k`: remove the new control from the page" (Edit 'App/ContactsPage.xaml' 'replace' $use '') (Check 'absent' "Fresh${p}Text")
    }
    Step "s$p-drop-chip" "Cycle $k`: remove the control from the page" @(
        (Edit 'App/ContactsPage.xaml' 'replace' "xmlns:lib=`"using:Controls`"`n    xmlns:chips=`"using:Chips`">" $ns),
        (Edit 'App/ContactsPage.xaml' 'replace' "`n            <chips:Chip x:Name=`"Chip$p`" Content=`"chip-$p`" />" '')) (Check 'absent' "Chip$p")
    Step "s$p-remove-ref" "Cycle $k`: remove the reference to Chips" (Edit 'App/TodoBench.csproj' 'replace' "$ref`n    $chipsRef" $ref) (Check 'exists' 'HelloButton')
    $new = "Text=`"Contacts $p`""
    Step "s$p-page" "Cycle $k`: app page text" (Edit 'App/ContactsPage.xaml' 'replace' $header $new) (Check 'text-equals' 'Header' "Contacts $p"); $header = $new
    $new = "Text=`"badge-$p`""
    Step "s$p-lib-control" "Cycle $k`: library UserControl text" (Edit 'Controls/Badge.xaml' 'replace' $badgeText $new) (Check 'text-equals' 'BadgeText' "badge-$p"); $badgeText = $new
    if ($k % 2) {
        $new = "Text=`"card-$p`""
        Step "s$p-card" "Cycle $k`: the app's UserControl text" (Edit 'App/ContactCard.xaml' 'replace' $card $new) (Check 'text-equals' 'CardText' "card-$p"); $card = $new
    }
    else {
        $new = ">lib-$p<"
        Step "s$p-lib-dictionary" "Cycle $k`: library dictionary merged in App.xaml" (Edit 'Controls/Themes/Styles.xaml' 'replace' $libText $new) (Check 'text-equals' 'LibTextBlock' "lib-$p"); $libText = $new
    }
}
$journey = [ordered]@{
    id = 'compiler-stress'
    title = "XAML compiler services under load: $($steps.Count) saves in one session that add and remove a control library reference and use its controls, with XAML saves across pages and libraries"
    app = 'winui'; project = 'App'; process = 'TodoBench'
    setup = $setup; steps = $steps
}
$journey | ConvertTo-Json -Depth 10 | Set-Content $Out -Encoding utf8
"$($steps.Count) steps -> $Out"
