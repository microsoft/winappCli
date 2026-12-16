#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
# The text-matching helpers of the find-ui-title-bar checker, loaded from its check.ps1 without running it.

BeforeAll {
    function Get-CheckFunctions([string]$Task) {
        $path = (Resolve-Path (Join-Path $PSScriptRoot "..\tasks\$Task\check.ps1")).Path
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$null, [ref]$null)
        $defs = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)
        return [scriptblock]::Create((@($defs | ForEach-Object { $_.Extent.Text }) -join "`n"))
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
