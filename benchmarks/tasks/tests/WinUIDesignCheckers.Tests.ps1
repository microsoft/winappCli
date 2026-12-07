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

Describe 'winui-delete-confirm choices by what they do' {
    BeforeAll {
        foreach ($f in Get-CheckFunctions 'winui-delete-confirm') { . ([scriptblock]::Create($f)) }
        # A fake Checklist: Add, Delete list (opens a prompt whose buttons get new runtime ids each time, like a
        # ContentDialog), a New item box, the list's items, and the prompt's choices with what each one does.
        $fake = @{}
        function Start-Sleep { }
        function New-FakeRecord($Id, $Type, $Name, $Tag, $AutomationId = '') {
            $el = [pscustomobject]@{}; $el | Add-Member ScriptMethod GetRuntimeId ([scriptblock]::Create("$Id"))
            [pscustomobject]@{ Name = $Name; ControlType = $Type; AutomationId = $AutomationId; Patterns = @('Invoke', 'Value'); Element = $el; Tag = $Tag }
        }
        function Get-UiaElements([int]$ProcessId) {
            New-FakeRecord 1 'Button' 'Add' 'add'
            New-FakeRecord 2 'Button' 'Delete list' 'open' 'DeleteListButton'
            New-FakeRecord 3 'Edit' 'New item' 'box'
            $i = 10; foreach ($it in $fake.items) { New-FakeRecord ($i++) 'ListItem' $it '' }
            if ($fake.open) { $j = 100 * $fake.opens; foreach ($c in $fake.choices.Keys) { New-FakeRecord ($j++) 'Button' $c $fake.choices[$c] } }
        }
        function Find-UiaElement([int]$ProcessId, [string]$AutomationId, [string]$Name, [string]$NameLike, [string]$ControlType, [int]$TimeoutSeconds) {
            @(Get-UiaElements | Where-Object { (-not $AutomationId -or $_.AutomationId -eq $AutomationId) -and (-not $Name -or $_.Name -eq $Name) -and
                    (-not $NameLike -or $_.Name -like $NameLike) -and (-not $ControlType -or $_.ControlType -eq $ControlType) }) | Select-Object -First 1
        }
        function Invoke-UiaAction($Element, [string]$Action, [string]$Value) {
            $fake.pressed += @($Element.Name)
            switch ($Element.Tag) {
                'open' { $fake.open = $true; $fake.opens++ }
                'box' { $fake.box = $Value }
                'add' { $fake.items = @($fake.items) + $fake.box }
                'delete' { $fake.items = @(); $fake.open = $false }
                'cancel' { $fake.open = $false }
            }
            return $true
        }
        function Start-Fake([System.Collections.Specialized.OrderedDictionary]$Choices) {
            $fake.items = @('Pack the tent', 'Buy batteries', 'Book the van'); $fake.choices = $Choices; $fake.open = $false; $fake.opens = 0; $fake.pressed = @()
            $before = @{}; foreach ($b in @(Get-UiaElements | Where-Object ControlType -eq 'Button')) { $before[(Get-Id $b)] = $b.Name }
            return [pscustomobject]@{ Start = @($fake.items); Before = $before; Prompt = (Open-Prompt 1 $before) }
        }
    }
    It 'finds a cancel choice labelled Leave list unchanged, then confirms with Delete' {
        $run = Start-Fake ([ordered]@{ Delete = 'delete'; 'Leave list unchanged' = 'cancel' })
        $cancel = Find-CancelChoice 1 $run.Start $run.Before $run.Prompt
        $cancel.Name | Should -Be 'Leave list unchanged'
        $fake.items | Should -Be $run.Start
        $fake.pressed | Should -Not -Contain 'Delete'
        $confirm = Invoke-ConfirmChoice 1 $run.Before $cancel.Name $cancel.Deleter
        $confirm.Name | Should -Be 'Delete'
        @($fake.items).Count | Should -Be 0
    }
    It 'puts the list back when a choice it tries first deletes it, and still finds the cancel choice' {
        $run = Start-Fake ([ordered]@{ 'Empty it' = 'delete'; 'Hold on' = 'cancel' })
        $cancel = Find-CancelChoice 1 $run.Start $run.Before $run.Prompt
        $cancel.Name | Should -Be 'Hold on'
        $cancel.Deleter | Should -Be 'Empty it'
        $fake.items | Should -Be $run.Start
        (Invoke-ConfirmChoice 1 $run.Before $cancel.Name $cancel.Deleter).Name | Should -Be 'Empty it'
    }
    It 'never accepts a choice that deletes, or one that leaves the prompt open, as cancel' {
        $run = Start-Fake ([ordered]@{ Cancel = 'delete'; 'More info' = 'nothing'; Never = 'delete' })
        $cancel = Find-CancelChoice 1 $run.Start $run.Before $run.Prompt
        $cancel.Name | Should -BeNullOrEmpty
        $cancel.Deleter | Should -Not -BeNullOrEmpty
    }
}

Describe 'winui-swatch-keyboard picker openers' {
    BeforeAll {
        foreach ($f in Get-CheckFunctions 'winui-swatch-keyboard') { . ([scriptblock]::Create($f)) }
        # A fake Label Maker: some buttons in tree order, one of which ('opens') shows five radio swatches in a flyout.
        $fake = @{}
        $colors = 'Coral', 'Teal', 'Plum', 'Sage', 'Navy'
        function Start-Sleep { }
        function Get-UiaElements([int]$ProcessId) {
            foreach ($b in $fake.buttons) { [pscustomobject]@{ Name = $b.Name; ControlType = 'Button'; AutomationId = ''; Patterns = @('Invoke'); IsKeyboardFocusable = $true; Tag = $b.Does } }
            if ($fake.open) { foreach ($c in $colors) { [pscustomobject]@{ Name = $c; ControlType = 'RadioButton'; AutomationId = ''; Patterns = @('SelectionItem'); IsKeyboardFocusable = $true; Tag = 'swatch' } } }
        }
        function Invoke-UiaAction($Element, [string]$Action, [string]$Value) {
            $fake.pressed += @($Element.Name)
            if ($Element.Tag -eq 'opens') { $fake.open = $true }
            return $true
        }
        function Start-Fake([object[]]$Buttons) { $fake.buttons = $Buttons; $fake.open = $false; $fake.pressed = @() }
    }
    It 'opens a keyboard-reachable Palette button but not other buttons' {
        $button = { param($Name, $Focusable) [pscustomobject]@{ Name = $Name; ControlType = 'Button'; Patterns = @('Invoke'); IsKeyboardFocusable = $Focusable } }
        Test-PickerOpener (& $button 'Palette' $true) | Should -BeTrue
        Test-PickerOpener (& $button 'Palette' $false) | Should -BeFalse
        Test-PickerOpener (& $button 'Save label' $true) | Should -BeFalse
        Test-PickerOpener (& $button 'Use default color' $true) | Should -BeFalse
    }
    It 'opens Palette, not the Use default color button before it' {
        Start-Fake @(@{ Name = 'Use default color'; Does = 'default' }, @{ Name = 'Palette'; Does = 'opens' }, @{ Name = 'Save label'; Does = 'save' })
        $cache = @{}
        (Find-Swatch 1 'Plum' $colors $cache).Name | Should -Be 'Plum'
        $fake.open = $false
        (Find-Swatch 1 'Teal' $colors $cache).Name | Should -Be 'Teal'
        $fake.pressed | Should -Be @('Palette', 'Palette')
    }
    It 'finds an opener named Colors after two other buttons, or an unnamed-for-color one by what it opens, trying each other button once' {
        Start-Fake @(@{ Name = 'Preview'; Does = 'nothing' }, @{ Name = 'Use default color'; Does = 'default' }, @{ Name = 'Colors'; Does = 'opens' })
        (Find-Swatch 1 'Sage' $colors @{}).Name | Should -Be 'Sage'
        $fake.pressed | Should -Be @('Colors')

        Start-Fake @(@{ Name = 'Preview'; Does = 'nothing' }, @{ Name = 'Use default color'; Does = 'default' }, @{ Name = 'More'; Does = 'opens' })
        $cache = @{}
        (Find-Swatch 1 'Navy' $colors $cache).Name | Should -Be 'Navy'
        $fake.open = $false
        (Find-Swatch 1 'Coral' $colors $cache).Name | Should -Be 'Coral'
        $fake.pressed | Should -Be @('Preview', 'More', 'More')
    }
    It 'finds no swatches, and stops trying, when no button opens them' {
        Start-Fake @(@{ Name = 'Use default color'; Does = 'default' }, @{ Name = 'Palette'; Does = 'nothing' }, @{ Name = 'Save label'; Does = 'save' })
        $cache = @{}
        foreach ($c in $colors) { Find-Swatch 1 $c $colors $cache | Should -BeNullOrEmpty }
        $fake.pressed | Should -Be @('Palette')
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
    It 'accepts any name that describes zooming in, and none that describes zooming out' {
        $zoomIn = [pscustomobject]@{ id = 'ZoomIn'; words = 'zoom in|enlarge|larger|increase|magnif' }
        $zoomOut = [pscustomobject]@{ id = 'ZoomOut'; words = 'zoom out|smaller|decrease|reduce|shrink' }
        foreach ($n in 'Set zoom level to 125%', 'Increase zoom', 'Zoom in', 'Enlarge', 'Magnify', 'Zoom +', '125% zoom', 'Make text bigger') {
            Test-CommandName $n $zoomIn | Should -BeTrue -Because $n
            Test-CommandName $n $zoomOut | Should -BeFalse -Because $n
        }
        foreach ($n in 'Zoom out', 'Set zoom level to 75%', 'Decrease zoom', 'Zoom -', 'Shrink') {
            Test-CommandName $n $zoomOut | Should -BeTrue -Because $n
            Test-CommandName $n $zoomIn | Should -BeFalse -Because $n
        }
        foreach ($n in 'Zoom', 'Button', [string][char]0xE8A3, '') { Test-CommandName $n $zoomIn | Should -BeFalse -Because "'$n'" }
    }
    It 'accepts other commands by what they do, not one exact word' {
        Test-CommandName 'Look up text' ([pscustomobject]@{ id = 'Find'; words = 'find|search' }) | Should -BeTrue
        Test-CommandName 'Revert last change' ([pscustomobject]@{ id = 'Undo'; words = 'undo' }) | Should -BeTrue
        Test-CommandName 'Insert picture' ([pscustomobject]@{ id = 'Image'; words = 'image|picture|photo' }) | Should -BeTrue
        Test-CommandName 'Button' ([pscustomobject]@{ id = 'Save'; words = 'save' }) | Should -BeFalse
        Test-CommandName 'Print' ([pscustomobject]@{ id = 'Save'; words = 'save' }) | Should -BeFalse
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
    It 'compares setter values as XAML reads them, not as text' {
        $implicit = {
            param([string]$Setters)
            $page.Replace(' Style="{StaticResource NoteCardStyle}"', '').Replace('    <ScrollViewer>', "    <Page.Resources><Style TargetType=`"Border`">$Setters</Style></Page.Resources>`r`n    <ScrollViewer>") |
                Set-Content "$ws\MainPage.xaml" -NoNewline
            (Get-DesignCounts $ws $design 'NoteCardStyle')['NoteCardStyle']
        }
        $setters = (Get-Content -Raw "$ws\Styles\Cards.xaml") -replace '(?s).*?(<Setter.*</Setter>|<Setter.*/>).*', '$1'
        & $implicit $setters.Replace('Value="16"', 'Value="16,16,16,16"') | Should -Be 2
        & $implicit $setters.Replace('Value="16"', 'Value="16 16"').Replace('Value="8"', 'Value="8,8,8,8"').Replace('Value="1"', 'Value="1.0"').Replace('{ThemeResource CardStrokeColorDefaultBrush}', '{ThemeResource ResourceKey=CardStrokeColorDefaultBrush}') | Should -Be 2
        & $implicit $setters.Replace('Value="16"', 'Value="12"') | Should -Be 0
        & $implicit $setters.Replace('Value="16"', 'Value="16,12"') | Should -Be 0
    }
    It 'reads colors, numbers and keywords the way XAML does' {
        ConvertTo-XamlValueKey '#112233' | Should -Be (ConvertTo-XamlValueKey '#FF112233')
        ConvertTo-XamlValueKey 'Red' | Should -Be (ConvertTo-XamlValueKey '#FFFF0000')
        ConvertTo-XamlValueKey '16' | Should -Be (ConvertTo-XamlValueKey '16.0')
        ConvertTo-XamlValueKey 'center' | Should -Be (ConvertTo-XamlValueKey 'Center')
        ConvertTo-XamlValueKey '#80112233' | Should -Not -Be (ConvertTo-XamlValueKey '#112233')
        ConvertTo-XamlValueKey '8,4' | Should -Not -Be (ConvertTo-XamlValueKey '4,8')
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
