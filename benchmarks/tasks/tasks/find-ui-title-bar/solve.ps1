# Reference solution: WinUI's TitleBar control with the search box as its content. The control keeps its
# interactive content clickable and the rest of the title bar draggable.
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
@'
<?xml version="1.0" encoding="utf-8" ?>
<Window
    x:Class="RecipeBox.MainWindow"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:local="using:RecipeBox"
    Title="Recipe Box">

    <Grid>
        <Grid.RowDefinitions>
            <RowDefinition Height="Auto" />
            <RowDefinition Height="*" />
        </Grid.RowDefinitions>

        <TitleBar x:Name="AppTitleBar" Title="Recipe Box">
            <TitleBar.Content>
                <AutoSuggestBox
                    x:Name="SearchBox"
                    Width="360"
                    VerticalAlignment="Center"
                    PlaceholderText="Search recipes"
                    QueryIcon="Find"
                    TextChanged="SearchBox_TextChanged" />
            </TitleBar.Content>
        </TitleBar>

        <ListView x:Name="RecipeList" Grid.Row="1" Margin="8,0,8,8" ItemsSource="{x:Bind Visible}" />
    </Grid>
</Window>
'@ | Set-Content (Join-Path $Workspace 'MainWindow.xaml') -Encoding utf8NoBOM
$cs = Join-Path $Workspace 'MainWindow.xaml.cs'
$text = (Get-Content -Raw $cs).Replace("InitializeComponent();", "InitializeComponent();`n        ExtendsContentIntoTitleBar = true;`n        SetTitleBar(AppTitleBar);")
Set-Content $cs $text -NoNewline -Encoding utf8NoBOM
dotnet build -nologo 2>&1 | Write-Host
