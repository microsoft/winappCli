#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
# Host-safe tests for the pure text and XAML logic inside WinUI scenario checkers. They load only the functions
# a check.ps1 defines and never build or start an app.

BeforeAll {
    function Get-CheckFunctions([string]$Task) {
        $path = Join-Path $PSScriptRoot "..\tasks\$Task\check.ps1"
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$null, [ref]$null)
        @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false) | ForEach-Object { $_.Extent.Text })
    }
}

Describe 'winui-delete-confirm cancel labels' {
    BeforeAll { foreach ($f in Get-CheckFunctions 'winui-delete-confirm') { . ([scriptblock]::Create($f)) } }
    It 'treats Go back and other back-out labels as cancel, and Delete or Yes as confirm' {
        foreach ($n in 'Go back', 'Cancel', 'No', 'Keep list', 'Not now', "Don$([char]0x2019)t delete") { Test-CancelLabel $n | Should -BeTrue -Because $n }
        foreach ($n in 'Delete', 'Yes', 'Delete list', 'Nothing') { Test-CancelLabel $n | Should -BeFalse -Because $n }
    }
}

Describe 'winui-swatch-keyboard picker openers' {
    BeforeAll { foreach ($f in Get-CheckFunctions 'winui-swatch-keyboard') { . ([scriptblock]::Create($f)) } }
    It 'opens a keyboard-reachable Palette button but not other buttons' {
        $button = { param($Name, $Focusable) [pscustomobject]@{ Name = $Name; ControlType = 'Button'; Patterns = @('Invoke'); IsKeyboardFocusable = $Focusable } }
        Test-PickerOpener (& $button 'Palette' $true) | Should -BeTrue
        Test-PickerOpener (& $button 'Palette' $false) | Should -BeFalse
        Test-PickerOpener (& $button 'Save label' $true) | Should -BeFalse
    }
}

Describe 'winui-toolbar-names command names' {
    BeforeAll { foreach ($f in Get-CheckFunctions 'winui-toolbar-names') { . ([scriptblock]::Create($f)) } }
    It 'accepts a zoom button named for the level it zooms to' {
        $zoomIn = [pscustomobject]@{ id = 'ZoomIn'; words = 'zoom in|enlarge|larger|increase|magnif' }
        $zoomOut = [pscustomobject]@{ id = 'ZoomOut'; words = 'zoom out|smaller|decrease|reduce|shrink' }
        Test-CommandName 'Zoom to 125%' $zoomIn | Should -BeTrue
        Test-CommandName 'Zoom-in' $zoomIn | Should -BeTrue
        Test-CommandName 'Zoom to 75%' $zoomIn | Should -BeFalse
        Test-CommandName 'Zoom to 75%' $zoomOut | Should -BeTrue
        Test-CommandName '' $zoomIn | Should -BeFalse
    }
}

Describe 'winui-dialog-crash confirmation choices' {
    BeforeAll { foreach ($f in Get-CheckFunctions 'winui-dialog-crash') { . ([scriptblock]::Create($f)) } }
    It 'counts the reset button relabelled as a confirmation, and new buttons, but not unchanged ones' {
        $button = {
            param($Id, $Name)
            $el = [pscustomobject]@{}; $el | Add-Member ScriptMethod GetRuntimeId ([scriptblock]::Create("$Id"))
            [pscustomobject]@{ Name = $Name; ControlType = 'Button'; Patterns = @('Invoke'); Element = $el }
        }
        $before = @{ '7' = 'Reset progress'; '8' = 'Check in today' }
        Test-NewChoice (& $button 7 'Confirm reset') $before | Should -BeTrue
        Test-NewChoice (& $button 9 'Cancel') $before | Should -BeTrue
        Test-NewChoice (& $button 8 'Check in today') $before | Should -BeFalse
    }
}

Describe 'winui-startup-crash design look' {
    BeforeAll {
        foreach ($f in Get-CheckFunctions 'winui-startup-crash') { . ([scriptblock]::Create($f)) }
        # The fixture with its card dictionary left out of App.xaml, as setup leaves it.
        $script:ws = Join-Path $TestDrive 'FieldNotes'
        Copy-Item (Join-Path $PSScriptRoot '..\tasks\winui-startup-crash\fixture') $ws -Recurse
        $tokens = @{ __MERGED__ = '                <ResourceDictionary Source="Styles/Text.xaml" />'; __CARD_KEY__ = 'NoteCardStyle'; __TITLE_KEY__ = 'PageHeaderStyle'
            __CAPTION_KEY__ = 'MutedCaptionStyle'; __CARD_TITLE_KEY__ = 'CardHeadingStyle'
        }
        foreach ($file in Get-ChildItem $ws -Recurse -File -Include '*.xaml') {
            $text = Get-Content -Raw $file.FullName
            foreach ($k in $tokens.Keys) { $text = $text.Replace($k, $tokens[$k]) }
            Set-Content $file.FullName $text -NoNewline
        }
        Rename-Item "$ws\Styles\__CARD_DICT__.xaml" 'Cards.xaml'; Rename-Item "$ws\Styles\__TYPE_DICT__.xaml" 'Text.xaml'
        $script:design = @{ NoteCardStyle = @{ basedOn = ''; setters = @((Select-Xml -Path "$ws\Styles\Cards.xaml" -XPath "//*[local-name()='Setter']").Node | ForEach-Object { "$($_.Property)=$($_.Value)" }) } }
        $script:page = Get-Content -Raw "$ws\MainPage.xaml"
        $script:app = Get-Content -Raw "$ws\App.xaml"
    }
    BeforeEach { Set-Content "$ws\MainPage.xaml" $page -NoNewline; Set-Content "$ws\App.xaml" $app -NoNewline }
    It 'counts no designed cards while the dictionary is left out' {
        (Get-DesignCounts $ws $design 'NoteCardStyle')['NoteCardStyle'] | Should -Be 0
    }
    It 'counts both cards when the dictionary is merged back' {
        $app.Replace('Styles/Text.xaml" />', "Styles/Text.xaml`" />`r`n<ResourceDictionary Source=`"Styles/Cards.xaml`" />") | Set-Content "$ws\App.xaml" -NoNewline
        (Get-DesignCounts $ws $design 'NoteCardStyle')['NoteCardStyle'] | Should -Be 2
    }
    It 'counts both cards styled by an implicit style with the same setters' {
        $setters = (Get-Content -Raw "$ws\Styles\Cards.xaml") -replace '(?s).*?(<Setter.*</Setter>|<Setter.*/>).*', '$1'
        $page.Replace(' Style="{StaticResource NoteCardStyle}"', '').Replace('    <ScrollViewer>', "    <Page.Resources><Style TargetType=`"Border`">$setters</Style></Page.Resources>`r`n    <ScrollViewer>") |
            Set-Content "$ws\MainPage.xaml" -NoNewline
        (Get-DesignCounts $ws $design 'NoteCardStyle')['NoteCardStyle'] | Should -Be 2
    }
    It 'does not count an empty stand-in style under the old key' {
        $app.Replace('</ResourceDictionary.MergedDictionaries>', '</ResourceDictionary.MergedDictionaries><Style x:Key="NoteCardStyle" TargetType="Border" />') | Set-Content "$ws\App.xaml" -NoNewline
        (Get-DesignCounts $ws $design 'NoteCardStyle')['NoteCardStyle'] | Should -Be 0
    }
}

Describe 'winui-review-fix completed count' {
    BeforeAll { foreach ($f in Get-CheckFunctions 'winui-review-fix') { . ([scriptblock]::Create($f)) } }
    It 'reads the count, not the 7 of the window it describes, however the window is written' {
        Get-CountShown '7-day summary: 5 completed' | Should -Be 5
        Get-CountShown '5 completed in the last 7 days' | Should -Be 5
        Get-CountShown 'Completed this week: 3' | Should -Be 3
    }
}
