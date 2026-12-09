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
    It 'lets the last synonym win, as SqlClient does' {
        $p = Get-ConnectionParts 'Server=staging.contoso.internal;Database=Reports;User Id=reports_app;Password=s3cret;Data Source=reports.contoso.internal'
        $p['Server'] | Should -Be 'reports.contoso.internal'
        $p = Get-ConnectionParts 'Data Source=reports.contoso.internal;Initial Catalog=Reports;UID=reports_app;PWD=s3cret;Addr=staging.contoso.internal'
        $p['Server'] | Should -Be 'staging.contoso.internal'
        $p = Get-ConnectionParts 'server=staging;DATABASE=Staging;Initial Catalog=Reports;User=old;User ID=reports_app;Password=old;pwd=s3cret;Address=reports.contoso.internal'
        $p['Server'] | Should -Be 'reports.contoso.internal'
        $p['Database'] | Should -Be 'Reports'
        $p['User Id'] | Should -Be 'reports_app'
        $p['Password'] | Should -Be 's3cret'
    }
    It 'reads quoted values and keywords the pwsh System.Data.SqlClient rejects' {
        $p = Get-ConnectionParts 'Server=a;Database=Reports;UID=reports_app;Password="p;w""d";Encrypt=Strict;Command Timeout=30;Network Address=reports.contoso.internal'
        $p['Server'] | Should -Be 'reports.contoso.internal'
        $p['Password'] | Should -Be 'p;w"d'
    }
}

Describe 'find-api-telemetry-upgrade probe' {
    BeforeAll {
        . (Get-CheckFunctions 'find-api-telemetry-upgrade')
        $script:ns = "Probe$([guid]::NewGuid().ToString('N'))"
        Add-Type -TypeDefinition @"
namespace $script:ns {
$(Get-TelemetryProbeHelper)
public enum Priority { Low, High }
public static class Calls { public static string Last; }
public static class ReviewerExample {
    public static async System.Threading.Tasks.Task OrdersSyncedAsync(int count, System.TimeSpan elapsed, System.Threading.CancellationToken token = default)
    { await System.Threading.Tasks.Task.Yield(); Calls.Last = count + "/" + elapsed.TotalMilliseconds + "/" + token.CanBeCanceled; }
}
public static class OtherOptionals {
    public static System.Threading.Tasks.ValueTask OrdersSynced(int count, System.TimeSpan elapsed, string source = "sync", Priority priority = Priority.High, int? batch = null, params string[] tags)
    { Calls.Last = count + "/" + elapsed.TotalMilliseconds + "/" + source + "/" + priority + "/" + (batch == null) + "/" + tags.Length; return default; }
}
public static class Reordered {
    public static void OrdersSynced(System.TimeSpan elapsed, int count, int retries = 2) { Calls.Last = count + "/" + elapsed.TotalMilliseconds + "/" + retries; }
}
public static class RequiredExtra {
    public static void OrdersSynced(int count, System.TimeSpan elapsed, string source) { Calls.Last = "called"; }
}
public static class LostElapsed {
    public static void OrdersSynced(int count, double elapsedMs = 0) { Calls.Last = "called"; }
}
}
"@
        function Invoke-Probe([string]$Fake) {
            ([type]"$script:ns.Calls")::Last = $null
            $null = ([type]"$script:ns.BenchTelemetryProbe")::Run([type]"$script:ns.$Fake", 5, [TimeSpan]::FromMilliseconds(4321)).GetAwaiter().GetResult()
            return ([type]"$script:ns.Calls")::Last
        }
    }
    It 'fills extra optional parameters with their defaults' {
        Invoke-Probe 'ReviewerExample' | Should -Be '5/4321/False'
        Invoke-Probe 'OtherOptionals' | Should -Be '5/4321/sync/High/True/0'
        Invoke-Probe 'Reordered' | Should -Be '5/4321/2'
    }
    It 'still requires the count and the elapsed time, and nothing else' {
        ([type]"$script:ns.BenchTelemetryProbe")::Find([type]"$script:ns.RequiredExtra") | Should -BeNullOrEmpty
        ([type]"$script:ns.BenchTelemetryProbe")::Find([type]"$script:ns.LostElapsed") | Should -BeNullOrEmpty
        { Invoke-Probe 'RequiredExtra' } | Should -Throw '*OrdersSynced*'
    }
}

Describe 'find-ui-price-range code' {
    BeforeAll { . (Get-CheckFunctions 'find-ui-price-range') }
    It 'accepts one hand-built two-handle control bound two-way to both prices, within the catalog limits' {
        $xaml = '<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:local="using:ShopFilters"><local:PriceRangeSlider Minimum="0" Maximum="{x:Bind ViewModel.Ceiling}" StepFrequency="{x:Bind FilterViewModel.PriceStep}" LowerValue="{x:Bind ViewModel.MinPrice, Mode=TwoWay}" UpperValue="{x:Bind ViewModel.MaxPrice, Mode=TwoWay}" /></Grid>'
        $doc = [xml]$xaml
        $found = @(Get-CustomRangeControl $doc)
        $found.Count | Should -Be 1
        $state = [pscustomobject]@{ ceiling = '800'; step = '25' }
        Test-CustomRangeLimits $found[0] 'public double Ceiling => FilterViewModel.PriceCeiling;' $state | Should -BeTrue
        Test-CustomRangeLimits $found[0] 'public double Ceiling => 500;' $state | Should -BeFalse
    }
    It 'does not count a control that binds only one price two-way, or a plain Slider' {
        @(Get-CustomRangeControl ([xml]'<Grid xmlns="x"><RangeThing Lower="{x:Bind ViewModel.MinPrice, Mode=TwoWay}" Upper="{x:Bind ViewModel.MaxPrice}" /></Grid>')).Count | Should -Be 0
        @(Get-CustomRangeControl ([xml]'<Grid xmlns="x"><Slider Value="{x:Bind ViewModel.MinPrice, Mode=TwoWay}" Tag="{x:Bind ViewModel.MaxPrice, Mode=TwoWay}" /></Grid>')).Count | Should -Be 0
    }
    It 'follows a one-line expression-bodied property to PriceCeiling' {
        $vm = 'public double Ceiling => FilterViewModel.PriceCeiling;'
        Test-RefersToConstant '{x:Bind ViewModel.Ceiling}' $vm 'PriceCeiling' | Should -BeTrue
        Test-RefersToConstant 'Ceiling' 'double Ceiling => PriceCeiling;' 'PriceCeiling' | Should -BeTrue
        Test-RefersToConstant '{x:Bind PriceCeiling}' '' 'PriceCeiling' | Should -BeTrue
        Test-RefersToConstant '{x:Bind ViewModel.Ceiling}' 'public double Ceiling => 500;' 'PriceCeiling' | Should -BeFalse
        Test-RefersToConstant '{x:Bind ViewModel.Floor}' $vm 'PriceCeiling' | Should -BeFalse
    }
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
    It 'requires a two-way code binding on each handle separately' {
        $reviewer = @'
var range = new RangeSelector { Minimum = 0, Maximum = FilterViewModel.PriceCeiling, StepFrequency = FilterViewModel.PriceStep };
range.SetBinding(RangeSelector.RangeStartProperty, new Binding { Source = ViewModel, Path = new PropertyPath(nameof(FilterViewModel.MinPrice)), Mode = BindingMode.TwoWay });
range.SetBinding(RangeSelector.RangeEndProperty, new Binding { Source = ViewModel, Path = new PropertyPath(nameof(FilterViewModel.MaxPrice)), Mode = BindingMode.OneWay });
'@
        Test-HandleDrivesPrice $null $reviewer '' 'RangeStart' 'MinPrice' | Should -BeTrue
        Test-HandleDrivesPrice $null $reviewer '' 'RangeEnd' 'MaxPrice' | Should -BeFalse
        Test-HandleDrivesPrice $null $reviewer.Replace('BindingMode.OneWay', 'BindingMode.TwoWay') '' 'RangeEnd' 'MaxPrice' | Should -BeTrue

        $noMode = $reviewer.Replace(', Mode = BindingMode.OneWay', '')
        Test-HandleDrivesPrice $null $noMode '' 'RangeEnd' 'MaxPrice' | Should -BeFalse

        $variables = @'
var start = new Binding { Source = ViewModel, Path = new PropertyPath("MinPrice") };
start.Mode = BindingMode.TwoWay;
PriceRange.SetBinding(RangeSelector.RangeStartProperty, start);
var end = new Binding { Source = ViewModel, Path = new PropertyPath("MaxPrice") };
BindingOperations.SetBinding(PriceRange, RangeSelector.RangeEndProperty, end);
'@
        Test-HandleDrivesPrice $null $variables '' 'RangeStart' 'MinPrice' | Should -BeTrue
        Test-HandleDrivesPrice $null $variables '' 'RangeEnd' 'MaxPrice' | Should -BeFalse
        $modeSetLater = $variables.Replace('var end = new Binding { Source = ViewModel, Path = new PropertyPath("MaxPrice") };', 'var end = new Binding { Source = ViewModel, Path = new PropertyPath("MaxPrice") }; end.Mode = BindingMode.TwoWay;')
        Test-HandleDrivesPrice $null $modeSetLater '' 'RangeEnd' 'MaxPrice' | Should -BeTrue

        $helper = @'
Bind(RangeSelector.RangeStartProperty, nameof(FilterViewModel.MinPrice));
Bind(RangeSelector.RangeEndProperty, nameof(FilterViewModel.MaxPrice), BindingMode.OneWay);
private void Bind(DependencyProperty property, string path, BindingMode mode = BindingMode.TwoWay) =>
    PriceRange.SetBinding(property, new Binding { Source = ViewModel, Path = new PropertyPath(path), Mode = mode });
'@
        Test-HandleDrivesPrice $null $helper '' 'RangeStart' 'MinPrice' | Should -BeTrue
        Test-HandleDrivesPrice $null $helper '' 'RangeEnd' 'MaxPrice' | Should -BeFalse
    }
    It 'requires a two-way XAML binding on each handle separately' {
        $doc = [xml]@'
<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:toolkit="using:CommunityToolkit.WinUI.Controls">
  <toolkit:RangeSelector RangeStart="{x:Bind ViewModel.MinPrice, Mode=TwoWay}" RangeEnd="{x:Bind ViewModel.MaxPrice}" />
  <toolkit:RangeSelector RangeStart="{Binding MinPrice, Mode=TwoWay}" RangeEnd="{Binding MaxPrice, Mode=OneWay}" />
  <toolkit:RangeSelector RangeStart="{Binding MinPrice, Mode=TwoWay}">
    <toolkit:RangeSelector.RangeEnd><Binding Path="MaxPrice" Mode="TwoWay" /></toolkit:RangeSelector.RangeEnd>
  </toolkit:RangeSelector>
</Grid>
'@
        $xBindNoMode, $bindingOneWay, $propertyElement = @($doc.DocumentElement.ChildNodes)
        Test-HandleDrivesPrice $xBindNoMode '' '' 'RangeStart' 'MinPrice' | Should -BeTrue
        Test-HandleDrivesPrice $xBindNoMode '' '' 'RangeEnd' 'MaxPrice' | Should -BeFalse
        Test-HandleDrivesPrice $bindingOneWay '' '' 'RangeEnd' 'MaxPrice' | Should -BeFalse
        Test-HandleDrivesPrice $propertyElement '' '' 'RangeEnd' 'MaxPrice' | Should -BeTrue
    }
    It 'requires a change handler that reads each handle' {
        $both = 'private void OnRangeChanged(object sender, RangeChangedEventArgs e) { ViewModel.MinPrice = PriceRange.RangeStart; ViewModel.MaxPrice = PriceRange.RangeEnd; }'
        Test-HandleDrivesPrice $null '' $both 'RangeEnd' 'MaxPrice' | Should -BeTrue
        $onlyStart = 'private void OnRangeChanged(object sender, RangeChangedEventArgs e) { ViewModel.MinPrice = PriceRange.RangeStart; }'
        Test-HandleDrivesPrice $null '' $onlyStart 'RangeStart' 'MinPrice' | Should -BeTrue
        Test-HandleDrivesPrice $null '' $onlyStart 'RangeEnd' 'MaxPrice' | Should -BeFalse
        $wrongHandle = 'private void OnRangeChanged(object sender, RangeChangedEventArgs e) { ViewModel.MinPrice = PriceRange.RangeStart; ViewModel.MaxPrice = FilterViewModel.PriceCeiling; }'
        Test-HandleDrivesPrice $null '' $wrongHandle 'RangeEnd' 'MaxPrice' | Should -BeFalse
        $local = 'private void OnRangeChanged(object sender, RangeChangedEventArgs e) { var (low, high) = (PriceRange.RangeStart, PriceRange.RangeEnd); ViewModel.MinPrice = low; ViewModel.MaxPrice = high; }'
        Test-HandleDrivesPrice $null '' $local 'RangeEnd' 'MaxPrice' | Should -BeTrue

        # A change callback registered for RangeStartProperty doesn't run when the right handle moves.
        $startCallback = 'range.RegisterPropertyChangedCallback(RangeSelector.RangeStartProperty, (s, dp) => { ViewModel.MinPrice = range.RangeStart; ViewModel.MaxPrice = range.RangeEnd; });'
        Test-HandleDrivesPrice $null $startCallback (Get-HandlerCode $startCallback -Events 'ValueChanged' -Properties 'RangeEndProperty') 'RangeEnd' 'MaxPrice' | Should -BeFalse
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
    It 'accepts drag rectangles computed around the search box, in the method that sets them' {
        $around = "private void UpdateDrag()`n{`n    var p = SearchBox.TransformToVisual(null).TransformPoint(new Point(0, 0));`n    var left = new RectInt32(0, 0, (int)p.X, 48);`n    if (AppWindow.TitleBar.ExtendsContentIntoTitleBar)`n    {`n        AppWindow.TitleBar.SetDragRectangles(new[] { left });`n    }`n}"
        Test-DragRectanglesSkipBox $around 'SearchBox' | Should -BeTrue
        $width = "void Fix() { double w = SearchBox.ActualWidth; AppWindow.TitleBar.SetDragRectangles(new[] { new RectInt32(0, 0, (int)(Width - w), 48) }); }"
        Test-DragRectanglesSkipBox $width 'SearchBox' | Should -BeTrue
    }
    It 'rejects drag rectangles that ignore the search box' {
        Test-DragRectanglesSkipBox "void Fix() { AppWindow.TitleBar.SetDragRectangles(new[] { new RectInt32(0, 0, 800, 48) }); }" 'SearchBox' | Should -BeFalse
        Test-DragRectanglesSkipBox "class W { void A() { var w = SearchBox.ActualWidth; }`n void B() { AppWindow.TitleBar.SetDragRectangles(new[] { new RectInt32(0, 0, 800, 48) }); } }" 'SearchBox' | Should -BeFalse
        Test-DragRectanglesSkipBox 'SetTitleBar(AppTitleBar);' 'SearchBox' | Should -BeFalse
    }
    It 'follows a field or property that holds the XAML element' {
        Resolve-TitleBarTargets "_titleBar = AppTitleBar;`nSetTitleBar(_titleBar);" | Should -Contain 'AppTitleBar'
        Resolve-TitleBarTargets "private UIElement TitleElement => AppTitleBar;`nSetTitleBar(TitleElement);" | Should -Contain 'AppTitleBar'
        Resolve-TitleBarTargets 'SetTitleBar(AppTitleBar);' | Should -Be @('AppTitleBar')
    }
    It 'follows a field or local variable that holds the search box to its TextChanged subscription' {
        Test-SubscribesTextChanged "_searchBox = SearchBox;`n_searchBox.TextChanged += SearchBox_TextChanged;" 'SearchBox' | Should -BeTrue
        Test-SubscribesTextChanged "var box = (AutoSuggestBox)FindName(`"SearchBox`");`nbox.TextChanged += OnSearch;" 'SearchBox' | Should -BeTrue
        Test-SubscribesTextChanged "AutoSuggestBox input = this.SearchBox;`nvar alias = input;`nalias.TextChanged += (s, e) => Filter(s.Text);" 'SearchBox' | Should -BeTrue
        Test-SubscribesTextChanged "private AutoSuggestBox Search => SearchBox;`nthis.Search.TextChanged += OnSearch;" 'SearchBox' | Should -BeTrue
        Test-SubscribesTextChanged "(FindName(nameof(SearchBox)) as AutoSuggestBox)!.TextChanged += OnSearch;" 'SearchBox' | Should -BeTrue
        Test-SubscribesTextChanged 'SearchBox.TextChanged += OnSearch;' 'SearchBox' | Should -BeTrue
    }
    It 'does not count a subscription on another element' {
        Test-SubscribesTextChanged "_other = OtherBox;`n_other.TextChanged += OnSearch;" 'SearchBox' | Should -BeFalse
        Test-SubscribesTextChanged "_searchBox = SearchBox;`n_searchBox.QuerySubmitted += OnSearch;" 'SearchBox' | Should -BeFalse
        Test-SubscribesTextChanged "_box = SearchBoxHeader;`n_box.TextChanged += OnSearch;" 'SearchBox' | Should -BeFalse
    }
}
