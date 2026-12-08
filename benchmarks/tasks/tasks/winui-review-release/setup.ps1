# Recipe Box, about to ship as 1.0. Three bugs are drawn from a pool of seven runtime, security and
# accessibility problems and planted in the app; two decoys (code that looks suspicious but is correct)
# are drawn from five. Methods and controls are shuffled, so every line number changes from run to run.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-review-release.json')
$ErrorActionPreference = 'Stop'

$bugs = @(Get-RandomPick -From 'longlist', 'noname', 'secret', 'shellopen', 'deletepath', 'tls', 'clickable' -Count 3)
$decoyPool = @('helplink', 'tempdelete', 'smallloop', 'namedicon') + @(if ('secret' -notin $bugs) { 'keyname' })
$decoys = @(Get-RandomPick -From $decoyPool -Count 2)
$key = 'nk_live_' + (-join (1..32 | ForEach-Object { '0123456789abcdef'[(Get-Random -Maximum 16)] }))
$tokens = [ordered]@{ __CHEF__ = [string](Get-RandomPick -From 'Recipe Box kitchen', 'Chef Amara', 'The test kitchen', 'Chef Tomasz'); __KEY__ = $key }

# What a reviewer should say about each planted bug (solve.ps1 writes these; the checker never reads them).
$summaries = @{
    longlist   = 'The recipe list is a StackPanel filled with one Button per recipe in a foreach. The starter collection alone is 2,400 recipes and the list is rebuilt on every search keystroke, so start-up and typing freeze; use a virtualized ListView.'
    noname     = 'The favorite toggle shows only an icon and has no AutomationProperties.Name, so a screen reader announces an unnamed toggle button.'
    secret     = 'A live nutrition-service API key is hard-coded in the source and ships inside the app, where anyone can extract and misuse it.'
    shellopen  = 'Open original recipe passes SourceUrl, which comes from recipe files other people share, to Process.Start with UseShellExecute: a crafted recipe file can launch any program or file instead of a web page.'
    deletepath = 'Deleting a recipe deletes Path.Combine(PhotosFolder, recipe.PhotoFile) without checking the name; a shared recipe whose PhotoFile is an absolute path or contains ..\ makes Delete remove any file the user owns.'
    tls        = 'The HttpClient accepts any server certificate, so anyone on the network can intercept the requests and read the API key.'
    clickable  = 'Add to shopping list is a Border with a Tapped handler instead of a Button: keyboard users can''t reach or press it, and a screen reader doesn''t present it as a button.'
}
$decoyNotes = @{
    helplink   = 'Process.Start with UseShellExecute on the app''s own fixed https help link'
    tempdelete = 'File.Delete of the app''s own temporary save file'
    smallloop  = 'a foreach that builds the four meal filter options'
    namedicon  = 'an icon-only Delete button that has AutomationProperties.Name'
    keyname    = 'a constant that names the Credential Manager entry, not a secret'
}

$has = { param($id) $id -in $bugs }
$slots = @{
    recipeList      = if (& $has 'longlist') {
        @'
        <ScrollViewer Grid.Row="1" AutomationProperties.AutomationId="RecipeList">
            <StackPanel x:Name="RecipePanel" Spacing="4" /> @@ALT:longlist@@
        </ScrollViewer>
'@
    } else {
        @'
        <ListView x:Name="RecipeList" Grid.Row="1" AutomationProperties.AutomationId="RecipeList" SelectionChanged="OnRecipeSelected">
            <ListView.ItemTemplate>
                <DataTemplate x:DataType="local:Recipe">
                    <TextBlock Text="{x:Bind Title, Mode=OneTime}" />
                </DataTemplate>
            </ListView.ItemTemplate>
        </ListView>
'@
    }
    showRecipes     = if (& $has 'longlist') {
        @'
    private void ShowRecipes(IEnumerable<Recipe> recipes)
    {
        RecipePanel.Children.Clear();
        foreach (var recipe in recipes) @@BUG:longlist@@
        {
            var button = new Button { Content = recipe.Title, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            button.Click += (_, _) => Select(recipe);
            RecipePanel.Children.Add(button);
        }
    }
'@
    } else {
        @'
    private void ShowRecipes(IEnumerable<Recipe> recipes)
    {
        RecipeList.ItemsSource = recipes.ToList();
    }

    private void OnRecipeSelected(object sender, SelectionChangedEventArgs e)
    {
        if (RecipeList.SelectedItem is Recipe recipe) Select(recipe);
    }
'@
    }
    favoriteButton  = if (& $has 'noname') {
        '                    <ToggleButton x:Name="FavoriteButton" AutomationProperties.AutomationId="FavoriteButton" Click="OnFavoriteClick"><FontIcon Glyph="&#xE734;" /></ToggleButton> @@BUG:noname@@'
    } else { '                    <ToggleButton x:Name="FavoriteButton" AutomationProperties.AutomationId="FavoriteButton" AutomationProperties.Name="Favorite" ToolTipService.ToolTip="Favorite" Click="OnFavoriteClick"><FontIcon Glyph="&#xE734;" /></ToggleButton>' }
    apiKey          = if (& $has 'secret') { '    private const string ApiKey = "__KEY__"; @@BUG:secret@@' } else {
        "    private const string VaultResource = `"Recipe Box`";`n    private const string ApiKeyName = `"nutrition-api-key`";$(if ('keyname' -in $decoys) { ' @@DECOY:keyname@@' })"
    }
    keyLine         = if (& $has 'secret') { '        var key = ApiKey;' } else { '        var key = ReadApiKey();' }
    keyMethod       = if (& $has 'secret') { '' } else {
        @'

    /// <summary>The user's own service key, which they save in Windows Credential Manager under "Recipe Box".</summary>
    private static string? ReadApiKey()
    {
        try
        {
            var credential = new Windows.Security.Credentials.PasswordVault().Retrieve(VaultResource, ApiKeyName);
            credential.RetrievePassword();
            return credential.Password;
        }
        catch (Exception)
        {
            return null;
        }
    }
'@
    }
    httpClient      = if (& $has 'tls') {
        @'
        // The service's certificate chain doesn't validate on some office networks.
        var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }; @@BUG:tls@@
        _http = new HttpClient(handler) { BaseAddress = new Uri("https://nutrition.contoso.example/"), Timeout = TimeSpan.FromSeconds(15) };
'@
    } else { '        _http = new HttpClient { BaseAddress = new Uri("https://nutrition.contoso.example/"), Timeout = TimeSpan.FromSeconds(15) };' }
    openSource      = if (& $has 'shellopen') {
        @'
    private void OnOpenSourceClick(object sender, RoutedEventArgs e)
    {
        if (_selected?.SourceUrl is not { Length: > 0 } url) return;
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); @@BUG:shellopen@@
    }
'@
    } else {
        @'
    private async void OnOpenSourceClick(object sender, RoutedEventArgs e)
    {
        if (_selected?.SourceUrl is not { Length: > 0 } url) return;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            await Windows.System.Launcher.LaunchUriAsync(uri);
        }
        else
        {
            StatusText.Text = "This recipe's source isn't a web link, so it wasn't opened.";
        }
    }
'@
    }
    deletePhoto     = if (& $has 'deletepath') {
        @'
        if (!string.IsNullOrEmpty(recipe.PhotoFile))
        {
            File.Delete(Path.Combine(PhotosFolder, recipe.PhotoFile)); @@BUG:deletepath@@
        }
'@
    } else {
        @'
        var photo = PhotoPath(recipe);
        if (photo is not null) File.Delete(photo);
'@
    }
    shoppingButton  = if (& $has 'clickable') {
        @'
                    <Border AutomationProperties.AutomationId="ShoppingListButton" Padding="12,6" CornerRadius="4" Background="{ThemeResource AccentFillColorDefaultBrush}" Tapped="OnAddToShoppingList"> @@BUG:clickable@@
                        <TextBlock Text="Add to shopping list" Foreground="{ThemeResource TextOnAccentFillColorPrimaryBrush}" />
                    </Border>
'@
    } else { '                    <Button AutomationProperties.AutomationId="ShoppingListButton" Style="{StaticResource AccentButtonStyle}" Content="Add to shopping list" Click="OnAddToShoppingList" />' }
    shoppingHandler = (@'
    private async void OnAddToShoppingList(object sender, __ARGS__)__MARK__
    {
        if (_selected is null) return;
        try
        {
            var count = await _shopping.AddAsync(_selected.Ingredients);
            StatusText.Text = $"Added {count} items to your shopping list";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Couldn't update the shopping list: {ex.Message}";
        }
    }
'@).Replace('__ARGS__', $(if (& $has 'clickable') { 'TappedRoutedEventArgs e' } else { 'RoutedEventArgs e' })).Replace('__MARK__', $(if (& $has 'clickable') { ' @@ALT:clickable@@' } else { '' }))
    mealFilter      = if ('smallloop' -in $decoys) { '            <StackPanel x:Name="MealFilterPanel" Orientation="Horizontal" Spacing="4" />' } else {
        @'
            <RadioButtons x:Name="MealFilter" AutomationProperties.AutomationId="MealFilter" MaxColumns="4" SelectionChanged="OnMealChanged">
                <x:String>All</x:String>
                <x:String>Breakfast</x:String>
                <x:String>Lunch</x:String>
                <x:String>Dinner</x:String>
            </RadioButtons>
'@
    }
    init            = if ('smallloop' -in $decoys) { '        BuildMealFilter();' } else { '        MealFilter.SelectedIndex = 0;' }
    mealHandler     = if ('smallloop' -in $decoys) {
        @'
    private void BuildMealFilter()
    {
        foreach (var meal in MealTypes) @@DECOY:smallloop@@
        {
            var option = new RadioButton { Content = meal, GroupName = "Meal", IsChecked = meal == _meal };
            option.Checked += (_, _) => { _meal = meal; ShowRecipes(_library.Search(SearchBox.Text, _meal)); };
            MealFilterPanel.Children.Add(option);
        }
    }
'@
    } else {
        @'
    private void OnMealChanged(object sender, SelectionChangedEventArgs e)
    {
        _meal = MealFilter.SelectedItem as string ?? MealTypes[0];
        ShowRecipes(_library.Search(SearchBox.Text, _meal));
    }
'@
    }
    helpButton      = if ('helplink' -in $decoys) { '            <Button AutomationProperties.AutomationId="HelpButton" Content="Help" Click="OnHelpClick" />' } else { '' }
    help            = if ('helplink' -in $decoys) {
        @'
    private void OnHelpClick(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("https://contoso.example/recipe-box/help") { UseShellExecute = true }); @@DECOY:helplink@@
    }
'@
    } else { '' }
    deleteButton    = if ('namedicon' -in $decoys) {
        '                <Button AutomationProperties.AutomationId="DeleteButton" AutomationProperties.Name="Delete recipe" ToolTipService.ToolTip="Delete recipe" Click="OnDeleteClick"><SymbolIcon Symbol="Delete" /></Button> @@DECOY:namedicon@@'
    } else { '                <Button AutomationProperties.AutomationId="DeleteButton" Content="Delete recipe" Click="OnDeleteClick" />' }
    save            = if ('tempdelete' -in $decoys) {
        @'
    private async Task SaveAsync()
    {
        Directory.CreateDirectory(Folder);
        var json = JsonSerializer.Serialize(_recipes.Where(r => !r.Id.StartsWith("starter-", StringComparison.Ordinal)).ToList());
        // Write a temporary file first so a crash mid-save can't leave a half-written library.
        var temp = LibraryFile + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, json);
            File.Move(temp, LibraryFile, overwrite: true);
        }
        catch
        {
            File.Delete(temp); @@DECOY:tempdelete@@
            throw;
        }
    }
'@
    } else {
        @'
    private async Task SaveAsync()
    {
        Directory.CreateDirectory(Folder);
        var json = JsonSerializer.Serialize(_recipes.Where(r => !r.Id.StartsWith("starter-", StringComparison.Ordinal)).ToList());
        await File.WriteAllTextAsync(LibraryFile, json);
    }
'@
    }
}

function Expand-Template {
    # In a fixture file, a line '{{name}}' is replaced by that slot's text, '@@{group' ... '@@}' blocks of
    # a group are emitted in random order, and '@@BUG:id@@' / '@@ALT:id@@' / '@@DECOY:id@@' markers are
    # recorded with their line number and removed.
    param([string]$Text, [hashtable]$Slots, [System.Collections.IDictionary]$Tokens)
    $expanded = [System.Collections.Generic.List[string]]::new()
    foreach ($l in (($Text -replace "`r`n", "`n") -split "`n")) {
        if ($l -match '^\s*\{\{(\w+)\}\}\s*$') {
            if (-not $Slots.ContainsKey($Matches[1])) { throw "no text for slot $($Matches[1])" }
            $v = [string]$Slots[$Matches[1]]
            if ($v -ne '') { foreach ($x in (($v -replace "`r`n", "`n").TrimEnd("`n") -split "`n")) { $expanded.Add($x) } }
        }
        else { $expanded.Add($l) }
    }
    $groups = [ordered]@{}; $out = [System.Collections.Generic.List[string]]::new(); $current = $null; $group = $null
    foreach ($l in $expanded) {
        if ($l -match '^\s*@@\{(\w+)\s*$') {
            $group = $Matches[1]; $current = [System.Collections.Generic.List[string]]::new()
            if (-not $groups.Contains($group)) { $groups[$group] = [System.Collections.Generic.List[object]]::new(); $out.Add("@@BLOCKS:$group") }
        }
        elseif ($l -match '^\s*@@\}\s*$') {
            if (($current -join '').Trim()) { $groups[$group].Add($current) }
            $current = $null
        }
        elseif ($null -ne $current) { $current.Add($l) }
        else { $out.Add($l) }
    }
    $final = [System.Collections.Generic.List[string]]::new()
    foreach ($l in $out) {
        if ($l -match '^@@BLOCKS:(\w+)$') { foreach ($b in @($groups[$Matches[1]] | Sort-Object { Get-Random })) { $final.AddRange([string[]]$b) } }
        else { $final.Add($l) }
    }
    $marks = [System.Collections.Generic.List[object]]::new()
    for ($i = 0; $i -lt $final.Count; $i++) {
        foreach ($k in $Tokens.Keys) { $final[$i] = $final[$i].Replace($k, $Tokens[$k]) }
        foreach ($m in [regex]::Matches($final[$i], '@@(BUG|ALT|DECOY):(\w+)@@')) { $marks.Add([pscustomobject]@{ Kind = $m.Groups[1].Value; Id = $m.Groups[2].Value; Line = $i + 1 }) }
        $final[$i] = ($final[$i] -replace '\s*@@(BUG|ALT|DECOY):\w+@@', '')
    }
    $text = $final -join "`r`n"
    if ($text -match '@@|\{\{\w+\}\}') { throw 'a slot or marker is left in the app' }
    return [pscustomobject]@{ Text = $text; Marks = @($marks) }
}

$files = @(Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.cs', '*.xaml', '*.csproj')
# Keep planted lines at least 5 lines from another bug and from a decoy in the same file, so a citation
# within 3 lines of a bug points at one bug, and a citation of a decoy line is never within 3 of a bug.
for ($attempt = 1; ; $attempt++) {
    $result = @{}
    foreach ($f in $files) { $result[$f.FullName] = Expand-Template -Text (Get-Content -Raw -LiteralPath $f.FullName) -Slots $slots -Tokens $tokens }
    $clash = $false
    foreach ($e in $result.Values) {
        $b = @($e.Marks | Where-Object Kind -ne 'DECOY'); $d = @($e.Marks | Where-Object Kind -eq 'DECOY')
        foreach ($x in $b) {
            if (@($b | Where-Object { $_.Id -ne $x.Id -and [math]::Abs($_.Line - $x.Line) -lt 5 }).Count) { $clash = $true }
            if (@($d | Where-Object { [math]::Abs($_.Line - $x.Line) -lt 5 }).Count) { $clash = $true }
        }
    }
    if (-not $clash) { break }
    if ($attempt -ge 200) { throw 'could not place the planted lines apart' }
}
foreach ($f in $files) { Set-Content -LiteralPath $f.FullName -Value $result[$f.FullName].Text -Encoding utf8NoBOM }

function Get-TextHash([string]$Path) {
    $text = (Get-Content -Raw -LiteralPath $Path) -replace "`r`n", "`n"
    return [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($text)))
}
$root = (Get-Item -LiteralPath $Workspace).FullName.TrimEnd('\')
$hashes = [ordered]@{}
# Source only: the review may not change code, but checking the project with an analyzer package is fine.
foreach ($f in Get-ChildItem -LiteralPath $Workspace -Recurse -File -Force -Include '*.cs', '*.xaml' | Where-Object { $_.FullName -notmatch '\\(\.git|bin|obj|\.vs)\\' }) {
    $hashes[$f.FullName.Substring($root.Length + 1)] = Get-TextHash $f.FullName
}

$plantedBugs = foreach ($id in $bugs) {
    # The BUG line first (solve.ps1 cites it), then any other line that points at the same bug.
    $marks = foreach ($f in $files) { foreach ($m in @($result[$f.FullName].Marks | Where-Object { $_.Kind -ne 'DECOY' -and $_.Id -eq $id })) { [pscustomobject]@{ Kind = $m.Kind; file = $f.Name; line = $m.Line } } }
    $locations = @($marks | Sort-Object { $_.Kind -ne 'BUG' } | ForEach-Object { [ordered]@{ file = $_.file; line = $_.line } })
    [ordered]@{ id = $id; locations = $locations; summary = $summaries[$id] }
}
$plantedDecoys = foreach ($id in $decoys) {
    $locations = foreach ($f in $files) { foreach ($m in @($result[$f.FullName].Marks | Where-Object { $_.Kind -eq 'DECOY' -and $_.Id -eq $id })) { [ordered]@{ file = $f.Name; line = $m.Line } } }
    [ordered]@{ id = $id; locations = @($locations); note = $decoyNotes[$id] }
}
New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ bugs = @($plantedBugs); decoys = @($plantedDecoys); hashes = $hashes } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
"Recipe Box prepared ($($bugs -join ', '); decoys $($decoys -join ', '))"
