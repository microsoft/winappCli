#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
# The text-matching helpers of the find-api and find-ui checkers, loaded from each check.ps1 without running it.

BeforeAll {
    function Get-CheckFunctions([string]$Task) {
        $path = (Resolve-Path (Join-Path $PSScriptRoot "..\tasks\$Task\check.ps1")).Path
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$null, [ref]$null)
        $defs = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)
        return [scriptblock]::Create((@($defs | ForEach-Object { $_.Extent.Text }) -join "`n"))
    }
}

Describe 'find-api-secret-store connection string' {
    BeforeAll { . (Get-CheckFunctions 'find-api-secret-store') }
    It 'reads the server, database, user and password under any SqlClient synonym' {
        $p = Get-ConnectionParts 'Network Address=reports.contoso.internal;Initial Catalog=Reports;UID=reports_app;PWD=s3cret'
        $p['Server'] | Should -Be 'reports.contoso.internal'
        $p['Database'] | Should -Be 'Reports'
        $p['User Id'] | Should -Be 'reports_app'
        $p['Password'] | Should -Be 's3cret'
    }
}

Describe 'find-ui-price-range code' {
    BeforeAll { . (Get-CheckFunctions 'find-ui-price-range') }
    It 'recognizes a RangeSelector created in code' {
        Test-CodeCreatesControl 'RangeSelector priceRange = new();' 'RangeSelector' | Should -BeTrue
        Test-CodeCreatesControl 'private readonly RangeSelector _range = new() { Minimum = 0 };' 'RangeSelector' | Should -BeTrue
        Test-CodeCreatesControl 'public RangeSelector Range { get; } = new();' 'RangeSelector' | Should -BeTrue
        Test-CodeCreatesControl "private RangeSelector _range;`n_range = new();" 'RangeSelector' | Should -BeTrue
        Test-CodeCreatesControl 'var r = new CommunityToolkit.WinUI.Controls.RangeSelector();' 'RangeSelector' | Should -BeTrue
        Test-CodeCreatesControl 'var r = (RangeSelector)FindName("PriceRange");' 'RangeSelector' | Should -BeFalse
    }
    It 'counts assignments in change handlers, not a one-time copy in the constructor' {
        $ctor = "public MainWindow()`n{`n    InitializeComponent();`n    ViewModel.MinPrice = PriceRange.RangeStart;`n    ViewModel.MaxPrice = PriceRange.RangeEnd;`n}"
        Get-HandlerCode $ctor -Events 'ValueChanged' -Properties 'RangeStartProperty' | Should -Not -Match '\bMinPrice\s*='

        $lambda = "public MainWindow()`n{`n    PriceRange.ValueChanged += (s, e) => { ViewModel.MinPrice = PriceRange.RangeStart; ViewModel.MaxPrice = PriceRange.RangeEnd; };`n}"
        $h = Get-HandlerCode $lambda -Events 'ValueChanged'
        $h | Should -Match '\bMinPrice\s*='
        $h | Should -Match '\bMaxPrice\s*='

        $named = "private void OnRangeChanged(object sender, RangeChangedEventArgs e) => Apply();`nprivate void Apply()`n{`n    ViewModel.MinPrice = PriceRange.RangeStart;`n}"
        Get-HandlerCode $named -Events 'ValueChanged' -Handlers 'OnRangeChanged' | Should -Match '\bMinPrice\s*='

        $callback = 'range.RegisterPropertyChangedCallback(RangeSelector.RangeEndProperty, (s, dp) => ViewModel.MaxPrice = range.RangeEnd);'
        Get-HandlerCode $callback -Events 'ValueChanged' -Properties 'RangeEndProperty' | Should -Match '\bMaxPrice\s*='
    }
}

Describe 'find-ui-recipient-tokens code' {
    BeforeAll { . (Get-CheckFunctions 'find-ui-recipient-tokens') }
    It 'recognizes a TokenizingTextBox created in code-behind' {
        Test-CodeCreatesControl 'TokenizingTextBox toBox = new() { TokenDelimiter = "," };' 'TokenizingTextBox' | Should -BeTrue
        Test-CodeCreatesControl 'ToPanel.Children.Insert(0, new TokenizingTextBox { TokenDelimiter = "," });' 'TokenizingTextBox' | Should -BeTrue
    }
    It 'requires picking a suggestion to add a recipient' {
        $adds = 'private void ToBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args) => ViewModel.Recipients.Add(args.SelectedItem);'
        Get-HandlerCode $adds -Events 'SuggestionChosen', 'QuerySubmitted' -Handlers 'ToBox_SuggestionChosen' | Should -Match 'Recipients\.Add\s*\('
        $fillsText = "private void ToBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args) => sender.Text = args.SelectedItem.ToString();`nprivate void ToBox_KeyDown(object sender, KeyRoutedEventArgs e) => ViewModel.Recipients.Add(x);"
        Get-HandlerCode $fillsText -Events 'SuggestionChosen', 'QuerySubmitted' -Handlers 'ToBox_SuggestionChosen' | Should -Not -Match 'Recipients\.Add\s*\('
    }
}

Describe 'find-ui-title-bar SetTitleBar targets' {
    BeforeAll { . (Get-CheckFunctions 'find-ui-title-bar') }
    It 'follows a field or property that holds the XAML element' {
        Resolve-TitleBarTargets "_titleBar = AppTitleBar;`nSetTitleBar(_titleBar);" | Should -Contain 'AppTitleBar'
        Resolve-TitleBarTargets "private UIElement TitleElement => AppTitleBar;`nSetTitleBar(TitleElement);" | Should -Contain 'AppTitleBar'
        Resolve-TitleBarTargets 'SetTitleBar(AppTitleBar);' | Should -Be @('AppTitleBar')
    }
}
