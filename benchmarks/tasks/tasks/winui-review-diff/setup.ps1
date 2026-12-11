# Ledger Book's history: the base app is committed, then a feature change (category filter, bank
# statement import, budget editor) is left uncommitted. The change carries three bugs drawn from a pool
# of six, planted among correct edits, and two decoys: code that looks suspicious but is correct. The
# order of the new methods and controls is shuffled, so every line number changes from run to run.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\winui-review-diff.json')
$ErrorActionPreference = 'Stop'

$bugs = @(Get-RandomPick -From 'onetime', 'block', 'replace', 'nullconverter', 'wrongthread', 'updatetrigger' -Count 3)
$decoys = @(Get-RandomPick -From 'asyncvoid', 'defaultmode', 'dispatcher' -Count 2)
$budget = [string](Get-RandomPick -From '900', '1200', '1500', '1800', '2400')
$tokens = [ordered]@{
    __BUDGET__ = $budget
    __SHOP__   = [string](Get-RandomPick -From 'Fresh Market', 'Corner grocer', 'Weekly shop', 'Green Basket')
    __CAFE__   = [string](Get-RandomPick -From 'Lunch with Sam', 'Noodle bar', 'Coffee and cake', 'Pizza night')
}
foreach ($i in 1..12) { $tokens["__A$($i)__"] = '{0}.{1:D2}' -f (Get-Random -Minimum 4 -Maximum 140), (Get-Random -Minimum 0 -Maximum 100) }

# What a reviewer should say about each planted bug (solve.ps1 writes these; the checker never reads them).
$summaries = @{
    onetime       = 'The new remaining-budget text binds with x:Bind and no Mode, which is OneTime in this control (no x:DefaultBindMode here), so it never updates when expenses are added or the budget changes.'
    block         = 'The import handler blocks the UI thread with .Result on ImportCsvAsync: the window freezes during import and can deadlock, because the awaited continuation needs the blocked UI thread.'
    replace       = 'ApplyFilter assigns a new ObservableCollection to VisibleExpenses without raising PropertyChanged, so the ListView keeps the old, empty collection: the list shows nothing and the filter does nothing.'
    nullconverter = 'Converter={x:Null} in x:Bind makes the generated code look up a converter with an empty key, which throws when the page loads, so the app closes on start.'
    wrongthread   = 'SummaryText.Text is set inside Task.Run, off the UI thread; WinUI throws a wrong-thread COMException, which the async void handler turns into an app crash.'
    updatetrigger = 'The budget TextBox''s TwoWay binding pushes the value only when the box loses focus, so Save budget stays disabled while the user types and clicking it does nothing.'
}
$decoyNotes = @{
    asyncvoid   = 'async void on an event handler (OnExportClick) that catches its own errors'
    defaultmode = 'x:Bind without Mode on LedgerPage, whose root sets x:DefaultBindMode="OneWay"'
    dispatcher  = 'Task.Run that updates the UI through DispatcherQueue.TryEnqueue'
}

$has = { param($id) $id -in $bugs }
$slots = @{
    remaining       = if (& $has 'onetime') { '        <TextBlock Text="{x:Bind ViewModel.RemainingText}" /> @@BUG:onetime@@' } else { '        <TextBlock Text="{x:Bind ViewModel.RemainingText, Mode=OneWay}" />' }
    # With the replaced collection, the list's binding is also a fair place to point at the bug.
    listView        = '        <ListView Grid.Row="3" AutomationProperties.AutomationId="ExpenseList" ItemsSource="{x:Bind ViewModel.VisibleExpenses, Mode=OneWay}">' + $(if (& $has 'replace') { ' @@ALT:replace@@' } else { '' })
    visibleProperty = if (& $has 'replace') { '    public ObservableCollection<Expense> VisibleExpenses { get; private set; } = new(); @@ALT:replace@@' } else { '    public ObservableCollection<Expense> VisibleExpenses { get; } = new();' }
    applyFilter     = if (& $has 'replace') { '        VisibleExpenses = new ObservableCollection<Expense>(matches); @@BUG:replace@@' } else {
        "        VisibleExpenses.Clear();`n        foreach (var expense in matches) VisibleExpenses.Add(expense);"
    }
    budgetBox       = if (& $has 'updatetrigger') {
        '                <TextBox AutomationProperties.AutomationId="BudgetBox" Header="Monthly budget" Width="160" Text="{x:Bind ViewModel.BudgetInput, Mode=TwoWay}" /> @@BUG:updatetrigger@@'
    } else { '                <TextBox AutomationProperties.AutomationId="BudgetBox" Header="Monthly budget" Width="160" Text="{x:Bind ViewModel.BudgetInput, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}" />' }
    overBudget      = if (& $has 'nullconverter') {
        '            <TextBlock AutomationProperties.AutomationId="OverBudgetText" Text="You have gone over this month''s budget." Foreground="{ThemeResource SystemFillColorCriticalBrush}" Visibility="{x:Bind ViewModel.IsOverBudget, Mode=OneWay, Converter={x:Null}}" /> @@BUG:nullconverter@@'
    } else { '            <TextBlock AutomationProperties.AutomationId="OverBudgetText" Text="You have gone over this month''s budget." Foreground="{ThemeResource SystemFillColorCriticalBrush}" Visibility="{x:Bind ViewModel.IsOverBudget, Mode=OneWay}" />' }
    summary         = if (& $has 'wrongthread') {
        @'
        await Task.Run(() =>
        {
            var summary = LedgerViewModel.SummarizeByMonth(shown);
            SummaryText.Text = summary; @@BUG:wrongthread@@
        });
'@
    } else {
        @'
        var summary = await Task.Run(() => LedgerViewModel.SummarizeByMonth(shown));
        SummaryText.Text = summary;
'@
    }
    import          = if (& $has 'block') {
        @'
    private void OnImportClick(object sender, RoutedEventArgs e)
    {
        var path = ImportPathBox.Text.Trim().Trim('"');
        if (!File.Exists(path))
        {
            StatusText.Text = "Choose a .csv file exported from your bank.";
            return;
        }
        var imported = _store.ImportCsvAsync(path).Result; @@BUG:block@@
        ViewModel.AddRange(imported);
        StatusText.Text = $"Imported {imported.Count} expenses";
        UpdateDuplicateWarning();
        _ = SaveAsync();
    }
'@
    } else {
        @'
    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        var path = ImportPathBox.Text.Trim().Trim('"');
        if (!File.Exists(path))
        {
            StatusText.Text = "Choose a .csv file exported from your bank.";
            return;
        }
        try
        {
            var imported = await _store.ImportCsvAsync(path);
            ViewModel.AddRange(imported);
            StatusText.Text = $"Imported {imported.Count} expenses";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Couldn't read the file: {ex.Message}";
            return;
        }
        UpdateDuplicateWarning();
        await SaveAsync();
    }
'@
    }
    filterSummary   = if ('defaultmode' -in $decoys) { '                <TextBlock VerticalAlignment="Bottom" Text="{x:Bind ViewModel.FilterSummary}" /> @@DECOY:defaultmode@@' } else {
        '                <TextBlock VerticalAlignment="Bottom" Text="{x:Bind ViewModel.FilterSummary, Mode=OneWay}" />'
    }
    duplicates      = if ('dispatcher' -in $decoys) {
        @'
    private void UpdateDuplicateWarning()
    {
        var snapshot = ViewModel.AllExpenses.ToList();
        _ = Task.Run(() => @@DECOY:dispatcher@@
        {
            var duplicates = ExpenseStore.FindDuplicates(snapshot);
            DispatcherQueue.TryEnqueue(() => DuplicatesText.Text = DescribeDuplicates(duplicates)); @@DECOY:dispatcher@@
        });
    }
'@
    } else {
        @'
    private void UpdateDuplicateWarning()
    {
        DuplicatesText.Text = DescribeDuplicates(ExpenseStore.FindDuplicates(ViewModel.AllExpenses));
    }
'@
    }
    exportButton    = if ('asyncvoid' -in $decoys) { '                <Button AutomationProperties.AutomationId="ExportButton" Content="Export shown" VerticalAlignment="Bottom" Click="OnExportClick" />' } else { '' }
    export          = if ('asyncvoid' -in $decoys) {
        @'

    private async void OnExportClick(object sender, RoutedEventArgs e) @@DECOY:asyncvoid@@
    {
        try
        {
            var file = await _store.ExportAsync(ViewModel.VisibleExpenses.ToList());
            StatusText.Text = $"Exported to {file}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"Couldn't export: {ex.Message}";
        }
    }
'@
    } else { '' }
    exportMethod    = if ('asyncvoid' -in $decoys) {
        @'

    /// <summary>Writes the expenses to a CSV file in Documents and returns its path.</summary>
    public async Task<string> ExportAsync(IReadOnlyList<Expense> expenses)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), $"ledger-{DateTime.Now:yyyy-MM-dd}.csv");
        var lines = expenses.Select(e => string.Join(",", e.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), e.Description.Replace(',', ' '), e.Amount.ToString(CultureInfo.InvariantCulture)));
        await File.WriteAllLinesAsync(path, lines.Prepend("Date,Description,Amount"));
        return path;
    }
'@
    } else { '' }
}

function Expand-Template {
    # A fixture file is the changed version of the file with two kinds of line prefix: '+|' lines exist
    # only after the change, '-|' lines only before it. In the changed version, a line '{{name}}' is
    # replaced by that slot's text, '@@{group' ... '@@}' blocks of a group are emitted in random order,
    # and '@@BUG:id@@' / '@@ALT:id@@' / '@@DECOY:id@@' markers are recorded with their line number and removed.
    param([string]$Text, [hashtable]$Slots, [System.Collections.IDictionary]$Tokens)
    $base = [System.Collections.Generic.List[string]]::new()
    $changed = [System.Collections.Generic.List[string]]::new()
    foreach ($l in (($Text -replace "`r`n", "`n") -split "`n")) {
        if ($l.StartsWith('+|')) { $changed.Add($l.Substring(2)) }
        elseif ($l.StartsWith('-|')) { $base.Add($l.Substring(2)) }
        else { $base.Add($l); $changed.Add($l) }
    }
    $expanded = [System.Collections.Generic.List[string]]::new()
    foreach ($l in $changed) {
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
    $baseText = ($base | ForEach-Object { $l = $_; foreach ($k in $Tokens.Keys) { $l = $l.Replace($k, $Tokens[$k]) }; $l }) -join "`r`n"
    if ($baseText -match '@@|\{\{') { throw 'a slot or marker is left in the committed version' }
    return [pscustomobject]@{ Base = $baseText; Changed = ($final -join "`r`n"); Marks = @($marks) }
}

$files = @(Get-ChildItem -LiteralPath $Workspace -Recurse -File -Include '*.cs', '*.xaml', '*.csproj')
# Keep each bug's main line at least 7 lines from another bug's main line, and every planted line at least
# 5 from a decoy in the same file, so a citation within 3 lines of a bug never also points at a decoy.
for ($attempt = 1; ; $attempt++) {
    $result = @{}
    foreach ($f in $files) { $result[$f.FullName] = Expand-Template -Text (Get-Content -Raw -LiteralPath $f.FullName) -Slots $slots -Tokens $tokens }
    $clash = $false
    foreach ($e in $result.Values) {
        $b = @($e.Marks | Where-Object Kind -ne 'DECOY'); $d = @($e.Marks | Where-Object Kind -eq 'DECOY')
        foreach ($x in $b) {
            if ($x.Kind -eq 'BUG' -and @($b | Where-Object { $_.Kind -eq 'BUG' -and $_.Id -ne $x.Id -and [math]::Abs($_.Line - $x.Line) -lt 7 }).Count) { $clash = $true }
            if (@($d | Where-Object { [math]::Abs($_.Line - $x.Line) -lt 5 }).Count) { $clash = $true }
        }
    }
    if (-not $clash) { break }
    if ($attempt -ge 200) { throw 'could not place the planted lines apart' }
}

# The base app, committed.
Push-Location $Workspace
try {
    foreach ($f in $files) { Set-Content -LiteralPath $f.FullName -Value $result[$f.FullName].Base -Encoding utf8NoBOM }
    Set-Content -LiteralPath (Join-Path $Workspace '.gitignore') -Value "bin/`r`nobj/`r`n.vs/`r`n*.user" -Encoding utf8NoBOM
    git -c init.defaultBranch=main init -q 2>&1 | Out-Null
    if ($LASTEXITCODE) { throw 'git init failed' }
    git add -A 2>&1 | Out-Null
    git -c user.name='Priya Natarajan' -c user.email='priya@contoso.example' commit -q -m 'Ledger Book: expense list and monthly budget' 2>&1 | Out-Null
    if ($LASTEXITCODE) { throw 'git commit failed' }
}
finally { Pop-Location }

# The feature change, uncommitted.
foreach ($f in $files) {
    $e = $result[$f.FullName]
    if ($e.Changed -ne $e.Base) { Set-Content -LiteralPath $f.FullName -Value $e.Changed -Encoding utf8NoBOM }
}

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
"Ledger Book prepared with uncommitted changes ($($bugs -join ', '); decoys $($decoys -join ', '))"
