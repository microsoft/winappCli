Set-StrictMode -Version Latest

$script:ValidConfigurations = @('none', 'winapp', 'winui', 'both')
$script:ValidSets = @('dev', 'heldout', 'demand')
# Implicit routing results leave out explicit-command scenarios (the prompt names the command).
$script:ValidCohorts = @('implicit', 'error', 'vague', 'followup', 'explicit-command', 'near-miss', 'trap')
$script:CapabilityMap = $null
$script:DefaultCapabilityPath = Join-Path $PSScriptRoot '..\capabilities.json'

# Environment variables that can change which skills, instructions, or CLI build a
# child Copilot process picks up. Auth variables are kept so the child can sign in.
$script:StrippedEnvPattern = '^(COPILOT_|GITHUB_COPILOT_|CLAUDE|AI_AGENT$|RUBBER_DUCK)'
$script:KeptEnvNames = @('COPILOT_GITHUB_TOKEN')

function Split-ListArgument {
    # Splits comma-separated items so list parameters work from PowerShell and from `pwsh -File`.
    param([AllowNull()][AllowEmptyCollection()][string[]]$Value)
    if (-not $Value) { return @() }
    return @($Value | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
}

function Read-ScenarioRubric {
    # A rubric.json grades a scenario's final answer (see judge.ps1). Returns $null when the file
    # does not exist and throws when it is incomplete.
    param([Parameter(Mandatory)][string]$Path, [string]$ScenarioId)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    $r = Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json -AsHashtable
    foreach ($key in 'cluster', 'goal', 'solved', 'partial') {
        if (-not $r.ContainsKey($key) -or -not ($r[$key] -is [string]) -or -not $r[$key].Trim()) { throw "Rubric for '$ScenarioId' needs a non-empty '$key'." }
    }
    foreach ($key in 'must_include', 'must_not', 'sources') {
        if (-not $r.ContainsKey($key) -or -not @($r[$key] | Where-Object { $_ -is [string] -and $_.Trim() }).Count) { throw "Rubric for '$ScenarioId' needs at least one '$key' entry." }
    }
    foreach ($key in 'acceptable_alternatives', 'verified_with') { if (-not $r.ContainsKey($key)) { $r[$key] = @() } }
    return $r
}

function Get-ScenarioDefinitions {
    param([Parameter(Mandatory)][string]$ScenariosRoot)

    $scenarios = foreach ($file in Get-ChildItem -Path $ScenariosRoot -Filter scenario.json -Recurse -File | Sort-Object FullName) {
        $s = Get-Content -Raw -Path $file.FullName | ConvertFrom-Json -AsHashtable
        $dir = $file.Directory.FullName
        foreach ($key in 'id', 'description', 'prompt', 'configurations', 'expect') {
            if (-not $s.ContainsKey($key) -or $null -eq $s[$key]) { throw "Scenario '$($file.FullName)' is missing '$key'." }
        }
        if ($s.id -ne $file.Directory.Name) { throw "Scenario id '$($s.id)' must match its folder name '$($file.Directory.Name)'." }
        $bad = @($s.configurations | Where-Object { $_ -notin $script:ValidConfigurations })
        if ($bad) { throw "Scenario '$($s.id)' has unknown configurations: $($bad -join ', ')." }
        # Users typically install both plugins, so every scenario must measure that setup.
        if ('both' -notin $s.configurations) { throw "Scenario '$($s.id)' must include the 'both' configuration." }
        $fixture = $null
        if ($s.ContainsKey('fixture') -and $s.fixture) {
            $fixture = [System.IO.Path]::GetFullPath((Join-Path $dir $s.fixture))
            if (-not (Test-Path -LiteralPath $fixture -PathType Container)) { throw "Scenario '$($s.id)' fixture folder not found: $fixture" }
        }
        $set = if ($s.ContainsKey('set') -and $s.set) { $s.set } else { 'dev' }
        if ($set -notin $script:ValidSets) { throw "Scenario '$($s.id)' has unknown set '$set'. Use $($script:ValidSets -join ' or ')." }
        if (-not $s.ContainsKey('cohort') -or $s.cohort -notin $script:ValidCohorts) {
            throw "Scenario '$($s.id)' needs a cohort: $($script:ValidCohorts -join ', ')."
        }
        $rubric = Read-ScenarioRubric -Path (Join-Path $dir 'rubric.json') -ScenarioId $s.id
        if ($set -eq 'demand' -and -not $rubric) { throw "Scenario '$($s.id)' is in the demand set and needs a rubric.json next to scenario.json." }
        $expect = $s.expect
        $caps = $null
        if ($expect.ContainsKey('capabilities') -and $expect.capabilities) {
            $c = $expect.capabilities
            # A primary entry is one capability, or an array of capabilities that must all load.
            $primary = @(if ($c.ContainsKey('primary')) { foreach ($p in $c.primary) { , @($p) } })
            $caps = [pscustomobject]@{
                Primary      = $primary
                Acceptable   = @(if ($c.ContainsKey('acceptable')) { $c.acceptable })
                Forbid       = @(if ($c.ContainsKey('forbid')) { $c.forbid })
                BudgetTokens = if ($c.ContainsKey('budgetTokens')) { $c.budgetTokens } else { $null }
            }
        }
        $expectObject = [pscustomobject]@{
            SkillsAny    = @(if ($expect.ContainsKey('skillsAny')) { $expect.skillsAny })
            SkillsAll    = @(if ($expect.ContainsKey('skillsAll')) { $expect.skillsAll })
            SkillsForbid = @(if ($expect.ContainsKey('skillsForbid')) { $expect.skillsForbid })
            MaxSkills    = if ($expect.ContainsKey('maxSkills')) { $expect.maxSkills } else { $null }
            Capabilities = $caps
            Commands     = @(if ($expect.ContainsKey('commands')) { $expect.commands })
        }
        # Paraphrases share the fixture and expectations and run as separate scenarios '<id>.<variant>'.
        $variants = [ordered]@{ '' = $s.prompt }
        if ($s.ContainsKey('paraphrases') -and $s.paraphrases) {
            foreach ($k in $s.paraphrases.Keys) {
                if ($k -notmatch '^[a-z][a-z0-9-]*$') { throw "Scenario '$($s.id)' paraphrase name '$k' must be lowercase kebab-case." }
                $variants[$k] = $s.paraphrases[$k]
            }
        }
        foreach ($v in $variants.Keys) {
            [pscustomobject]@{
                Id               = if ($v) { "$($s.id).$v" } else { $s.id }
                BaseId           = $s.id
                Variant          = if ($v) { $v } else { 'base' }
                Set              = $set
                Cohort           = $s.cohort
                Description      = $s.description
                Prompt           = $variants[$v]
                Configurations   = @($s.configurations)
                FixturePath      = $fixture
                RoutingSnapshot  = [bool]($s.ContainsKey('routingSnapshot') -and $s.routingSnapshot)
                LeakAllow        = @(if ($s.ContainsKey('leakAllow')) { $s.leakAllow })
                ScenarioFile     = $file.FullName
                Rubric           = $rubric
                TimeoutMinutes   = if ($s.ContainsKey('timeoutMinutes')) { $s.timeoutMinutes } else { $null }
                Expect           = $expectObject
            }
        }
    }
    $dupes = @($scenarios | Group-Object Id | Where-Object Count -gt 1)
    if ($dupes) { throw "Duplicate scenario ids: $($dupes.Name -join ', ')" }
    return @($scenarios)
}

function Get-PluginSkillNames {
    # Skill names a plugin folder ships: frontmatter `name:` of skills/<dir>/SKILL.md, falling back to the folder name.
    param([Parameter(Mandatory)][string]$PluginPath)

    $skillsDir = Join-Path $PluginPath 'skills'
    if (-not (Test-Path -LiteralPath $skillsDir)) { return @() }
    $names = foreach ($dir in Get-ChildItem -LiteralPath $skillsDir -Directory) {
        $md = Join-Path $dir.FullName 'SKILL.md'
        if (-not (Test-Path -LiteralPath $md)) { continue }
        $name = $dir.Name
        $inFrontmatter = $false
        foreach ($line in [System.IO.File]::ReadLines($md)) {
            if ($line.Trim() -eq '---') { if ($inFrontmatter) { break } else { $inFrontmatter = $true; continue } }
            if ($inFrontmatter -and $line -match '^name:\s*["'']?([^"'']+?)["'']?\s*$') { $name = $Matches[1]; break }
        }
        $name
    }
    return @($names | Sort-Object -Unique)
}

function Get-PluginSkillFiles {
    # Files a plugin's skills ship besides SKILL.md (references, scripts, assets), as
    # "<skill folder>/<relative path>", the same form recorded for reads (skillFilesRead).
    param([Parameter(Mandatory)][string]$PluginPath)

    $skillsDir = Join-Path $PluginPath 'skills'
    if (-not (Test-Path -LiteralPath $skillsDir)) { return @() }
    $files = foreach ($dir in Get-ChildItem -LiteralPath $skillsDir -Directory) {
        if (-not (Test-Path -LiteralPath (Join-Path $dir.FullName 'SKILL.md'))) { continue }
        $root = $dir.FullName.TrimEnd('\') + '\'
        foreach ($f in Get-ChildItem -LiteralPath $dir.FullName -Recurse -File) {
            $rel = $f.FullName.Substring($root.Length) -replace '\\', '/'
            if ($rel -ne 'SKILL.md') { "$($dir.Name)/$rel" }
        }
    }
    return @($files | Sort-Object -Unique)
}

function Get-ConfigurationPlugins {
    param([Parameter(Mandatory)][string]$Configuration)
    switch ($Configuration) {
        'none' { @() }
        'winapp' { @('winapp') }
        'winui' { @('winui') }
        'both' { @('winapp', 'winui') }
        default { throw "Unknown configuration '$Configuration'." }
    }
}

function New-ChildEnvironment {
    # Copy of the current environment with skill/instruction/CLI-selection variables removed.
    param([Parameter(Mandatory)][string]$CopilotHome)

    $envMap = [ordered]@{}
    foreach ($entry in [System.Environment]::GetEnvironmentVariables().GetEnumerator()) {
        $name = [string]$entry.Key
        if ($name -match $script:StrippedEnvPattern -and $name -notin $script:KeptEnvNames) { continue }
        $envMap[$name] = [string]$entry.Value
    }
    $envMap['COPILOT_HOME'] = $CopilotHome
    $envMap['COPILOT_AUTO_UPDATE'] = 'false'
    $envMap['NO_COLOR'] = '1'
    return $envMap
}

function Invoke-LoggedProcess {
    # Runs a process with stdout/stderr streamed straight to files (never buffered in memory).
    # On timeout, kills only the process tree it started.
    param(
        [Parameter(Mandatory)][string]$FilePath,
        [string[]]$Arguments = @(),
        [Parameter(Mandatory)][string]$WorkingDirectory,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Environment,
        [Parameter(Mandatory)][string]$StdoutPath,
        [Parameter(Mandatory)][string]$StderrPath,
        [int]$TimeoutSeconds = 300
    )

    $psi = [System.Diagnostics.ProcessStartInfo]::new($FilePath)
    foreach ($a in $Arguments) { $psi.ArgumentList.Add($a) }
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.Environment.Clear()
    foreach ($k in $Environment.Keys) { $psi.Environment[$k] = $Environment[$k] }

    $out = [System.IO.File]::Create($StdoutPath)
    $err = [System.IO.File]::Create($StderrPath)
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $proc = $null
    try {
        $proc = [System.Diagnostics.Process]::Start($psi)
        $proc.StandardInput.Close()
        $copyOut = $proc.StandardOutput.BaseStream.CopyToAsync($out)
        $copyErr = $proc.StandardError.BaseStream.CopyToAsync($err)
        $timedOut = -not $proc.WaitForExit([int]([Math]::Min([int]::MaxValue, $TimeoutSeconds * 1000L)))
        if ($timedOut) {
            try { $proc.Kill($true) } catch { Write-Verbose "Kill failed: $_" }
            [void]$proc.WaitForExit(30000)
        }
        else {
            $proc.WaitForExit()
        }
        [void][System.Threading.Tasks.Task]::WaitAll(@($copyOut, $copyErr), 30000)
        $sw.Stop()
        return [pscustomobject]@{
            ExitCode   = if ($proc.HasExited) { $proc.ExitCode } else { $null }
            TimedOut   = $timedOut
            DurationMs = [int64]$sw.ElapsedMilliseconds
        }
    }
    finally {
        $out.Dispose()
        $err.Dispose()
        if ($proc) { $proc.Dispose() }
    }
}

function Get-FileTail {
    param([string]$Path, [int]$MaxChars = 600)
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $len = (Get-Item -LiteralPath $Path).Length
    if ($len -eq 0) { return $null }
    $fs = [System.IO.File]::OpenRead($Path)
    try {
        $take = [int][Math]::Min($len, $MaxChars * 4)
        [void]$fs.Seek(-$take, [System.IO.SeekOrigin]::End)
        $buf = [byte[]]::new($take)
        [void]$fs.Read($buf, 0, $take)
        $text = [System.Text.Encoding]::UTF8.GetString($buf).Trim()
        if ($text.Length -gt $MaxChars) { $text = $text.Substring($text.Length - $MaxChars) }
        return $text
    }
    finally { $fs.Dispose() }
}

function Get-BareSkillName {
    # Copilot lists a skill name shipped by more than one plugin as '<plugin>:<name>'.
    param([string]$Name)
    if ($Name -match '^[^:]+:(.+)$') { return $Matches[1] }
    return $Name
}

function Compare-PreflightSkills {
    # Checks `copilot skill list --json` against the skills the configuration installed, counting
    # copies: a skill name shipped by two plugins must be listed (as <plugin>:<name>) once per plugin.
    param(
        [AllowEmptyCollection()][string[]]$Expected = @(),
        [AllowEmptyCollection()][object[]]$Listed = @(),
        [Parameter(Mandatory)][string]$CopilotHome
    )
    $unexpected = [System.Collections.Generic.List[string]]::new()
    $missing = [System.Collections.Generic.List[string]]::new()
    $valid = foreach ($s in @($Listed | Where-Object { $_.source -ne 'builtin' })) {
        if ((Get-BareSkillName $s.name) -notin $Expected -or $s.source -ne 'plugin' -or -not ([string]$s.path).StartsWith($CopilotHome, [StringComparison]::OrdinalIgnoreCase)) {
            $unexpected.Add("$($s.name) ($($s.source))")
        }
        elseif ($s.enabled) { Get-BareSkillName $s.name }
    }
    $want = @{}; foreach ($n in $Expected) { $want[$n] = 1 + ($want.ContainsKey($n) ? $want[$n] : 0) }
    $have = @{}; foreach ($n in @($valid)) { $have[$n] = 1 + ($have.ContainsKey($n) ? $have[$n] : 0) }
    foreach ($n in @($want.Keys) + @($have.Keys) | Select-Object -Unique | Sort-Object) {
        $w = $want.ContainsKey($n) ? $want[$n] : 0
        $h = $have.ContainsKey($n) ? $have[$n] : 0
        if ($h -lt $w) { $missing.Add($(if ($w -gt 1) { "$n ($h of $w copies)" } else { $n })) }
        elseif ($h -gt $w) { $unexpected.Add("$n ($h copies, expected $w)") }
    }
    return [pscustomobject]@{ Unexpected = @($unexpected); Missing = @($missing) }
}

function Get-WinappCommands {
    # Unique 'winapp <command> [<subcommand>]' invocations named in shell commands or answer text (-All keeps repeats).
    param([AllowEmptyCollection()][AllowNull()][string[]]$Text, [switch]$All)
    $groups = 'cert', 'config', 'devtools', 'manifest', 'ui', 'find-api', 'target', 'store', 'node', 'perf'
    # Groups whose second token can be free text record it only when it is a real subcommand:
    # `find-api <query>` is a search. `node` comes from the npm package (`npx winapp node ...`).
    $verbs = @{
        'find-api' = 'members', 'check-property', 'types', 'enums', 'namespaces', 'packages', 'stats', 'projects', 'refresh'
        'node'     = 'create-addon', 'add-electron-debug-identity', 'clear-electron-debug-identity', 'generate-bindings'
    }
    # Top-level commands only, so prose like "winapp is" or "winapp CLI" is not counted.
    $known = 'az-sign', 'cert', 'config', 'create-debug-identity', 'devtools', 'create-external-catalog', 'embed-identity', 'find-api', 'find-ui',
    'get-winapp-path', 'init', 'manifest', 'new', 'node', 'package', 'pack', 'perf', 'restore', 'run', 'sign', 'store', 'target', 'tool',
    'ui', 'unregister', 'update'
    $found = [System.Collections.Generic.List[string]]::new()
    foreach ($t in $Text) {
        if (-not $t) { continue }
        foreach ($m in [regex]::Matches($t, '(?<![\w./\\-])winapp(?:\.exe)?\s+([a-z][a-z-]*)(?:\s+([a-z][a-z-]*))?')) {
            $cmd = $m.Groups[1].Value
            if ($cmd -notin $known) { continue }
            if ($cmd -in $groups -and $m.Groups[2].Success -and (-not $verbs.ContainsKey($cmd) -or $m.Groups[2].Value -in $verbs[$cmd])) { $cmd += " $($m.Groups[2].Value)" }
            if ($All -or -not $found.Contains($cmd)) { $found.Add($cmd) }
        }
    }
    return $found.ToArray()
}

function Read-SessionEvents {
    # Streams a persisted Copilot CLI events.jsonl and returns a small summary.
    # Values that the log does not contain are $null with a reason, never 0.
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Path)

    $r = [ordered]@{
        copilotVersion         = $null
        model                  = $null
        reasoningEffort        = $null
        skillsInvoked          = [System.Collections.Generic.List[object]]::new()
        skillsContextDelivered = [System.Collections.Generic.List[string]]::new()
        # Characters of skill content delivered into the model context, and a chars/4 token estimate.
        skillContextChars        = $null
        skillContextTokensApprox = $null
        skillContextReason       = $null
        # Deliveries of a skill beyond its first in the session, and the approximate tokens they added.
        skillRepeatDeliveries          = $null
        skillRepeatContextTokensApprox = $null
        tokens                 = $null
        tokensReason           = $null
        aiCredits              = $null
        # Exact credits, in nano-AIU, as session.shutdown reports them (aiCredits is rounded).
        nanoAiu                = $null
        premiumRequests        = $null
        # Where aiCredits came from: 'shutdown' (session.shutdown's total) or 'usage-records' (the sum of each model call's
        # session.usage_record, used when the session was killed before shutdown, for example at a timeout). The sum matches
        # shutdown's total exactly when both exist; a call cut off mid-response may be missing, so it can be a slight undercount.
        creditsSource          = $null
        modelTurns             = $null
        toolCalls              = $null
        toolCallsByName        = [ordered]@{}
        deniedToolCalls        = [ordered]@{}
        # winapp CLI commands the agent tried to run (shell is denied) or named in its final answer.
        winappCommands         = [System.Collections.Generic.List[string]]::new()
        # winapp CLI commands from shell calls that were denied: tried, but never ran.
        winappCommandsDenied   = $null
        selectedAgent          = $null
        # Files inside a skill folder other than SKILL.md (references, assets) that the agent read,
        # as "<skill>/<relative path>", and their approximate tokens (result characters / 4).
        skillFilesRead               = [System.Collections.Generic.List[string]]::new()
        skillFilesDenied             = [System.Collections.Generic.List[string]]::new()
        skillFileTokensApprox        = $null
        # The last non-empty assistant message: the answer the user sees.
        finalResponse          = $null
        # Wall time covered by at least one running tool call (overlapping calls count once).
        toolTimeMs             = $null
        # Time spent waiting on the model API, as reported by session.shutdown.
        apiDurationMs          = $null
        # session.start to the last event.
        sessionDurationMs      = $null
        sessionShutdown        = $false
        eventCount             = 0
        unparsedLines          = 0
    }
    if (-not $Path -or -not (Test-Path -LiteralPath $Path)) {
        $r.tokensReason = 'no persisted events log'
        $r.skillContextReason = 'no persisted events log'
        return [pscustomobject]$r
    }

    $turns = 0
    $tools = 0
    $recordNano = 0L; $recordCount = 0
    $usage = $null
    $toolNames = @{}
    $toolCommands = @{}
    $deniedCommandText = [System.Collections.Generic.List[string]]::new()
    $skillContentLength = @{}
    $deliveries = [System.Collections.Generic.List[hashtable]]::new()
    $commandText = [System.Collections.Generic.List[string]]::new()
    $skillFileCalls = @{}
    $skillFileChars = 0L
    $lastMessage = $null
    $toolStart = @{}
    $toolIntervals = [System.Collections.Generic.List[object]]::new()
    $firstTime = $null
    $lastTime = $null
    foreach ($line in [System.IO.File]::ReadLines($Path)) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        try { $ev = $line | ConvertFrom-Json -AsHashtable -Depth 64 }
        catch { $r.unparsedLines++; continue }
        $r.eventCount++
        $data = if ($ev.ContainsKey('data') -and $ev.data -is [System.Collections.IDictionary]) { $ev.data } else { @{} }
        $at = $null
        if ($ev.ContainsKey('timestamp')) {
            $ts = $ev.timestamp
            if ($ts -is [datetime]) { $at = [datetimeoffset]$ts.ToUniversalTime() }
            elseif ($ts -is [string]) {
                $parsed = [datetimeoffset]::MinValue
                if ([datetimeoffset]::TryParse($ts, [cultureinfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AssumeUniversal, [ref]$parsed)) { $at = $parsed }
            }
        }
        if ($at) {
            if (-not $firstTime) { $firstTime = $at }
            $lastTime = $at
            $callId = $data.ContainsKey('toolCallId') ? [string]$data.toolCallId : $null
            if ($callId -and $ev.type -eq 'tool.execution_start') { $toolStart[$callId] = $at }
            elseif ($callId -and $ev.type -eq 'tool.execution_complete' -and $toolStart.ContainsKey($callId)) {
                $toolIntervals.Add(@($toolStart[$callId], $at))
                $toolStart.Remove($callId)
            }
        }
        switch ($ev.type) {
            'session.start' {
                if ($data.ContainsKey('copilotVersion')) { $r.copilotVersion = $data.copilotVersion }
                if ($data.ContainsKey('selectedModel')) { $r.model = $data.selectedModel }
                if ($data.ContainsKey('reasoningEffort')) { $r.reasoningEffort = $data.reasoningEffort }
            }
            'session.model_change' {
                if ($data.ContainsKey('newModel')) { $r.model = $data.newModel }
            }
            'skill.invoked' {
                if ($data.ContainsKey('content') -and $data.content -is [string]) { $skillContentLength[[string]$data.name] = $data.content.Length }
                $r.skillsInvoked.Add([ordered]@{
                        name    = $data.name
                        trigger = $data.ContainsKey('trigger') ? $data.trigger : $null
                        source  = $data.ContainsKey('source') ? $data.source : $null
                        plugin  = $data.ContainsKey('pluginName') ? $data.pluginName : $null
                    })
            }
            { $_ -like 'skill.context_delivered*' } {
                # e.g. {"source":"skill-winapp-setup","prefix":"<skill-context name=\"winapp-setup\">..."}
                $n = $null
                if ($data.ContainsKey('prefix') -and $data.prefix -match '<skill-context name="([^"]+)"') { $n = $Matches[1] }
                elseif ($data.ContainsKey('source') -and $data.source -like 'skill-*') { $n = $data.source.Substring(6) }
                if ($n -and -not $r.skillsContextDelivered.Contains($n)) { $r.skillsContextDelivered.Add($n) }
                # The _ref event carries only a content hash; the body length comes from skill.invoked.
                $wrapper = ([string]$data.prefix).Length + ([string]$data.suffix).Length
                $bodyLength = if ($data.ContainsKey('content') -and $data.content -is [string]) { $data.content.Length } else { $null }
                $deliveries.Add(@{ name = $n; wrapper = $wrapper; body = $bodyLength })
            }
            'assistant.turn_start' { $turns++ }
            'subagent.selected' {
                if (-not $r.selectedAgent -and $data.ContainsKey('agentName')) { $r.selectedAgent = $data.agentName }
            }
            'assistant.message' {
                if ($data.ContainsKey('content') -and $data.content -is [string] -and $data.content.Trim()) { $lastMessage = $data.content }
            }
            'tool.execution_start' {
                $tools++
                $tn = if ($data.ContainsKey('toolName')) { [string]$data.toolName } else { '(unknown)' }
                $r.toolCallsByName[$tn] = 1 + ($r.toolCallsByName.Contains($tn) ? $r.toolCallsByName[$tn] : 0)
                if ($data.ContainsKey('toolCallId')) { $toolNames[[string]$data.toolCallId] = $tn }
                if ($data.arguments -is [System.Collections.IDictionary] -and $data.arguments.ContainsKey('command') -and $data.arguments.command -is [string]) {
                    $commandText.Add($data.arguments.command)
                    if ($data.ContainsKey('toolCallId')) { $toolCommands[[string]$data.toolCallId] = $data.arguments.command }
                }
                if ($data.arguments -is [System.Collections.IDictionary] -and $data.arguments.ContainsKey('path') -and $data.arguments.path -is [string] -and
                    $data.ContainsKey('toolCallId') -and $data.arguments.path -match '[\\/]skills[\\/]([^\\/]+)[\\/](.+)$' -and $Matches[2] -ne 'SKILL.md') {
                    $skillFileCalls[[string]$data.toolCallId] = "$($Matches[1])/$($Matches[2] -replace '\\', '/')"
                }
            }
            'tool.execution_complete' {
                $fileKey = $data.ContainsKey('toolCallId') -and $skillFileCalls.ContainsKey([string]$data.toolCallId) ? $skillFileCalls[[string]$data.toolCallId] : $null
                if ($fileKey) {
                    if ($data.ContainsKey('success') -and $data.success -eq $true) {
                        if (-not $r.skillFilesRead.Contains($fileKey)) { $r.skillFilesRead.Add($fileKey) }
                        if ($data.result -is [System.Collections.IDictionary] -and $data.result.content -is [string]) { $skillFileChars += $data.result.content.Length }
                    }
                    elseif ($data.error -is [System.Collections.IDictionary] -and $data.error.code -eq 'denied' -and -not $r.skillFilesDenied.Contains($fileKey)) { $r.skillFilesDenied.Add($fileKey) }
                }
                if ($data.ContainsKey('success') -and $data.success -eq $false -and $data.error -is [System.Collections.IDictionary] -and $data.error.code -eq 'denied') {
                    $id = [string]$data.toolCallId
                    $tn = $toolNames.ContainsKey($id) ? $toolNames[$id] : '(unknown)'
                    $r.deniedToolCalls[$tn] = 1 + ($r.deniedToolCalls.Contains($tn) ? $r.deniedToolCalls[$tn] : 0)
                    if ($toolCommands.ContainsKey($id)) { $deniedCommandText.Add($toolCommands[$id]) }
                }
            }
            'session.usage_record' {
                $cu = ($data.usage -is [System.Collections.IDictionary]) ? $data.usage.copilotUsage : $null
                if ($cu -is [System.Collections.IDictionary] -and $null -ne $cu.totalNanoAiu) { $recordNano += [int64]$cu.totalNanoAiu; $recordCount++ }
            }
            'session.shutdown' {
                $r.sessionShutdown = $true
                if ($data.ContainsKey('totalNanoAiu') -and $null -ne $data.totalNanoAiu) { $r.aiCredits = [Math]::Round([double]$data.totalNanoAiu / 1e9, 3); $r.nanoAiu = [int64]$data.totalNanoAiu; $r.creditsSource = 'shutdown' }
                if ($data.ContainsKey('totalPremiumRequests')) { $r.premiumRequests = $data.totalPremiumRequests }
                if ($data.ContainsKey('totalApiDurationMs') -and $null -ne $data.totalApiDurationMs) { $r.apiDurationMs = [int64]$data.totalApiDurationMs }
                if ($data.ContainsKey('modelMetrics') -and $data.modelMetrics -is [System.Collections.IDictionary] -and $data.modelMetrics.Count -gt 0) {
                    # inputTokens is the full prompt size; cacheRead/cacheWrite are the cached portions of it.
                    $usage = [ordered]@{ input = 0L; output = 0L; cacheRead = 0L; cacheWrite = 0L; reasoning = 0L }
                    foreach ($m in $data.modelMetrics.GetEnumerator()) {
                        $u = $m.Value.usage
                        if ($null -eq $u) { continue }
                        $usage.input += [int64]($u.inputTokens ?? 0)
                        $usage.output += [int64]($u.outputTokens ?? 0)
                        $usage.cacheRead += [int64]($u.cacheReadTokens ?? 0)
                        $usage.cacheWrite += [int64]($u.cacheWriteTokens ?? 0)
                        $usage.reasoning += [int64]($u.reasoningTokens ?? 0)
                    }
                }
            }
        }
    }

    if ($null -eq $r.aiCredits -and $recordCount -gt 0) { $r.aiCredits = [Math]::Round([double]$recordNano / 1e9, 3); $r.nanoAiu = $recordNano; $r.creditsSource = 'usage-records' }
    if ($r.eventCount -gt 0) {
        $r.finalResponse = $lastMessage
        $r.modelTurns = $turns
        $r.toolCalls = $tools
        foreach ($c in Get-WinappCommands -Text (@($commandText) + @($lastMessage))) { $r.winappCommands.Add($c) }
        $r.winappCommandsDenied = [string[]]@(Get-WinappCommands -Text @($deniedCommandText))
        if ($firstTime -and $lastTime) { $r.sessionDurationMs = [int64]($lastTime - $firstTime).TotalMilliseconds }
        # Calls still running at the end (e.g. a timeout) are left out rather than guessed.
        if ($tools -eq 0) { $r.toolTimeMs = 0L }
        elseif ($toolIntervals.Count) {
            $total = 0.0
            $curStart = $null; $curEnd = $null
            foreach ($iv in $toolIntervals | Sort-Object { $_[0] }) {
                if ($null -eq $curEnd -or $iv[0] -gt $curEnd) {
                    if ($null -ne $curEnd) { $total += ($curEnd - $curStart).TotalMilliseconds }
                    $curStart = $iv[0]; $curEnd = $iv[1]
                }
                elseif ($iv[1] -gt $curEnd) { $curEnd = $iv[1] }
            }
            $total += ($curEnd - $curStart).TotalMilliseconds
            $r.toolTimeMs = [int64][Math]::Round($total)
        }
        $r.skillFileTokensApprox = [int64][Math]::Round($skillFileChars / 4)
        $chars = 0L
        $repeatChars = 0L
        $repeats = 0
        $seen = [System.Collections.Generic.HashSet[string]]::new()
        $unknown = @()
        foreach ($d in $deliveries) {
            $isRepeat = $d.name -and -not $seen.Add($d.name)
            if ($isRepeat) { $repeats++ }
            $body = $d.body ?? ($d.name -and $skillContentLength.ContainsKey($d.name) ? $skillContentLength[$d.name] : $null)
            if ($null -eq $body) { $unknown += $d.name; continue }
            $chars += $d.wrapper + $body
            if ($isRepeat) { $repeatChars += $d.wrapper + $body }
        }
        $r.skillRepeatDeliveries = $repeats
        if ($unknown) {
            $r.skillContextReason = "body length unknown for: $(($unknown | Select-Object -Unique) -join ', ')"
        }
        else {
            $r.skillContextChars = $chars
            $r.skillContextTokensApprox = [int64][Math]::Round($chars / 4)
            $r.skillRepeatContextTokensApprox = [int64][Math]::Round($repeatChars / 4)
        }
    }
    else {
        $r.skillContextReason = 'events log is empty'
    }
    if ($usage) { $r.tokens = $usage }
    elseif (-not $r.sessionShutdown) { $r.tokensReason = 'session.shutdown event missing' }
    else { $r.tokensReason = 'session.shutdown has no modelMetrics usage' }
    return [pscustomobject]$r
}

function Get-DirectorySnapshot {
    # Relative path -> SHA256 for every file under a directory; used to prove a run changed nothing.
    param([Parameter(Mandatory)][string]$Path)
    $root = (Resolve-Path -LiteralPath $Path).Path.TrimEnd('\') + '\'
    $map = [ordered]@{}
    foreach ($f in Get-ChildItem -LiteralPath $Path -Recurse -File -Force | Sort-Object FullName) {
        $map[$f.FullName.Substring($root.Length)] = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash
    }
    return $map
}

function Compare-DirectorySnapshot {
    param([System.Collections.IDictionary]$Before, [System.Collections.IDictionary]$After)
    $changes = foreach ($k in @($Before.Keys) + @($After.Keys) | Select-Object -Unique) {
        if (-not $After.Contains($k)) { "deleted $k" }
        elseif (-not $Before.Contains($k)) { "added $k" }
        elseif ($Before[$k] -ne $After[$k]) { "modified $k" }
    }
    return @($changes)
}

function Test-SkillMatch {
    param([string]$Name, [string[]]$Patterns)
    foreach ($p in $Patterns) { if ($Name -like $p) { return $true } }
    return $false
}

function Test-Expectations {
    # Evaluates scenario expectations against loaded skills. Expected skills that are not
    # installed in this configuration are ignored, so one scenario can run across configurations.
    # Status is 'fail' on any failure, 'n/a' when nothing in the expectation applies to the
    # installed skills, else 'pass'.
    param(
        [Parameter(Mandatory)]$Expect,
        [AllowEmptyCollection()][string[]]$LoadedSkills = @(),
        [AllowEmptyCollection()][string[]]$InstalledSkills = @()
    )

    $loaded = @($LoadedSkills | Select-Object -Unique)
    $failures = [System.Collections.Generic.List[string]]::new()
    $notes = [System.Collections.Generic.List[string]]::new()

    $any = @($Expect.SkillsAny | Where-Object { $p = $_; @($InstalledSkills | Where-Object { $_ -like $p }).Count -gt 0 })
    if ($Expect.SkillsAny.Count -gt 0 -and $any.Count -eq 0) {
        $notes.Add('skillsAny not applicable: none installed')
    }
    elseif ($any.Count -gt 0 -and -not @($loaded | Where-Object { Test-SkillMatch $_ $any })) {
        $failures.Add("none of skillsAny loaded ($($any -join ', '))")
    }

    foreach ($p in $Expect.SkillsAll) {
        if (-not @($InstalledSkills | Where-Object { $_ -like $p })) { $notes.Add("skillsAll '$p' not installed"); continue }
        if (-not @($loaded | Where-Object { $_ -like $p })) { $failures.Add("required skill not loaded: $p") }
    }

    $forbidden = @($loaded | Where-Object { Test-SkillMatch $_ $Expect.SkillsForbid })
    if ($forbidden) { $failures.Add("forbidden skill loaded: $($forbidden -join ', ')") }

    if ($null -ne $Expect.MaxSkills -and $loaded.Count -gt $Expect.MaxSkills) {
        $failures.Add("loaded $($loaded.Count) skills, max $($Expect.MaxSkills)")
    }

    # A run proves nothing when no installed skill is expected or forbidden and no skill count is
    # bounded: it passes whatever the agent does. Forbid-only checks (no overreach) still count.
    $patterns = @($Expect.SkillsAny) + @($Expect.SkillsAll) + @($Expect.SkillsForbid)
    $relevant = @($InstalledSkills | Where-Object { Test-SkillMatch $_ $patterns })
    $notApplicable = $relevant.Count -eq 0 -and $null -eq $Expect.MaxSkills
    # What this run was actually checked against: the installed skills that could satisfy
    # skillsAny/skillsAll, and the installed skills that skillsForbid matches. Wildcards are
    # expanded to names, so runs are only comparable when the concrete skills are identical.
    $positive = @($Expect.SkillsAny) + @($Expect.SkillsAll)
    $applied = @($InstalledSkills | Where-Object { Test-SkillMatch $_ $positive } | Sort-Object -Unique) +
    @($InstalledSkills | Where-Object { Test-SkillMatch $_ $Expect.SkillsForbid } | Sort-Object -Unique | ForEach-Object { "!$_" })

    $status = if ($failures.Count -gt 0) { 'fail' } elseif ($notApplicable) { 'n/a' } else { 'pass' }
    return [pscustomobject]@{
        Status        = $status
        Passed        = $failures.Count -eq 0
        NotApplicable = $notApplicable
        AppliedChecks = $applied -join ','
        Failures      = @($failures)
        Notes         = @($notes)
    }
}

function Get-ShortHash {
    param([AllowEmptyString()][string]$Text)
    $bytes = [System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($Text))
    return ([System.Convert]::ToHexString($bytes).ToLowerInvariant()).Substring(0, 12)
}

function Get-SkillSetHash {
    # Short, stable hash of a plugin's skill names; identifies which capability map describes it.
    param([AllowEmptyCollection()][string[]]$SkillNames = @())
    return Get-ShortHash (@($SkillNames | Sort-Object -Unique) -join "`n")
}

function Read-CapabilityMap {
    # Loads capabilities.json: capability definitions (with winapp command patterns) and, per plugin
    # version, the capabilities each skill provides.
    param([Parameter(Mandatory)][string]$Path)
    $j = Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json -AsHashtable
    $caps = [ordered]@{}
    foreach ($k in $j.capabilities.Keys) {
        $c = $j.capabilities[$k]
        # Answer signals: every `require` group needs one matching regex in the final response; any
        # `forbid` regex fails the answer.
        $answer = $null
        if ($c.ContainsKey('answer') -and $c.answer) {
            $answer = [pscustomobject]@{
                Require = @(foreach ($g in @($c.answer.require)) { , @($g) })
                Forbid  = @(if ($c.answer.ContainsKey('forbid')) { $c.answer.forbid })
            }
            foreach ($rx in @($answer.Require | ForEach-Object { $_ }) + $answer.Forbid) {
                try { [void][regex]::new($rx) } catch { throw "Capability '$k' has an invalid answer regex '$rx': $($_.Exception.Message)" }
            }
        }
        $caps[$k] = [pscustomobject]@{ Description = $c.description; Commands = @($c.commands); Answer = $answer }
    }
    $maps = foreach ($m in $j.maps) {
        foreach ($skill in $m.skills.Keys) {
            $unknown = @($m.skills[$skill] | Where-Object { -not $caps.Contains($_) })
            if ($unknown) { throw "Capability map '$($m.id)' maps '$skill' to unknown capabilities: $($unknown -join ', ')" }
        }
        [pscustomobject]@{ Id = $m.id; Plugin = $m.plugin; Source = $m.source; SkillSetHash = $m.skillSetHash; Skills = $m.skills }
    }
    return [pscustomobject]@{ Path = $Path; Capabilities = $caps; Maps = @($maps) }
}

function Get-CapabilityMap {
    if (-not $script:CapabilityMap) { $script:CapabilityMap = Read-CapabilityMap -Path $script:DefaultCapabilityPath }
    return $script:CapabilityMap
}

function Set-CapabilityMap {
    param([Parameter(Mandatory)][string]$Path)
    $script:CapabilityMap = Read-CapabilityMap -Path $Path
}

function Resolve-SkillCapabilities {
    # A plugin map applies when every key it names is installed. When several maps of one plugin
    # apply, the one naming the most keys wins. Installed skills no applied map names are unmapped.
    # A map key "<skill>/<file>" maps a file inside a skill (a reference): its capabilities count only
    # when the agent read that file. $InstalledSkills lists installed files the same way, so a map with
    # file keys applies only to a plugin that ships those files. That separates a candidate that splits
    # a skill into new reference files from the baseline with the same skill names; runs recorded
    # without their installed files never select a map with file keys.
    param([AllowEmptyCollection()][string[]]$InstalledSkills = @(), $Map = (Get-CapabilityMap))
    $installed = @($InstalledSkills | Select-Object -Unique)
    $applied = foreach ($g in ($Map.Maps | Group-Object Plugin)) {
        $g.Group | Where-Object { -not @($_.Skills.Keys | Where-Object { $_ -notin $installed }) } |
            Sort-Object { $_.Skills.Count } -Descending -Stable | Select-Object -First 1
    }
    $skillCaps = @{}
    foreach ($m in @($applied)) { foreach ($s in $m.Skills.Keys) { $skillCaps[$s] = @($m.Skills[$s]) } }
    [pscustomobject]@{
        SkillCapabilities = $skillCaps
        FileKeys          = @($skillCaps.Keys | Where-Object { $_ -like '*/*' })
        Maps              = @($applied | ForEach-Object Id)
        Unmapped          = @($installed | Where-Object { $_ -notlike '*/*' -and -not $skillCaps.ContainsKey($_) })
    }
}

function Test-CapabilityExpectations {
    # Scores a run against capability expectations:
    #   pass    - a primary alternative (one capability, or a group that must all load) fully loaded
    #   partial - only part of a primary group, or only acceptable capabilities, loaded
    #   fail    - a forbidden capability loaded, maxSkills exceeded, or nothing expected loaded
    #   n/a     - no primary alternative and no forbidden capability is installed, and no maxSkills
    param(
        [Parameter(Mandatory)]$Expect,
        [AllowEmptyCollection()][string[]]$LoadedSkills = @(),
        [AllowEmptyCollection()][string[]]$InstalledSkills = @(),
        $Map = (Get-CapabilityMap)
    )
    $c = $Expect.Capabilities
    $resolved = Resolve-SkillCapabilities -InstalledSkills $InstalledSkills -Map $Map
    $skillCaps = $resolved.SkillCapabilities
    $loaded = @($LoadedSkills | Select-Object -Unique)
    $loadedSkillCount = @($loaded | Where-Object { $_ -notlike '*/*' }).Count
    # Installed reference files ("<skill>/<file>") are units like skills; reading one adds its
    # capabilities. A file whose skill carries a forbidden capability is not usable either, since
    # reading it loads the skill.
    $InstalledSkills = @(@($InstalledSkills) + @($resolved.FileKeys) | Select-Object -Unique)
    $isForbiddenUnit = {
        param($key)
        $parent = ($key -split '/', 2)[0]
        $units = @($skillCaps[$key]) + @(if ($key -ne $parent -and $skillCaps.ContainsKey($parent)) { $skillCaps[$parent] })
        [bool]@($units | Where-Object { Test-SkillMatch $_ $c.Forbid }).Count
    }
    $installedCaps = @($InstalledSkills | Where-Object { $skillCaps.ContainsKey($_) } | ForEach-Object { $skillCaps[$_] } | Select-Object -Unique)
    # A capability only reachable through a skill that also carries a forbidden capability cannot be
    # met without failing, so it does not count as installed for the primary check.
    $usableCaps = @($InstalledSkills | Where-Object { $skillCaps.ContainsKey($_) -and -not (& $isForbiddenUnit $_) } |
            ForEach-Object { $skillCaps[$_] } | Select-Object -Unique)
    $loadedCaps = @($loaded | Where-Object { $skillCaps.ContainsKey($_) } | ForEach-Object { $skillCaps[$_] } | Select-Object -Unique)
    $failures = [System.Collections.Generic.List[string]]::new()
    $notes = [System.Collections.Generic.List[string]]::new()
    if ($resolved.Unmapped) { $notes.Add("installed skills without a capability map: $($resolved.Unmapped -join ', ')") }

    $forbidden = @($loadedCaps | Where-Object { Test-SkillMatch $_ $c.Forbid })
    if ($forbidden) {
        $by = @($loaded | Where-Object { $skillCaps.ContainsKey($_) -and @($skillCaps[$_] | Where-Object { $_ -in $forbidden }) })
        $failures.Add("forbidden capability loaded: $($forbidden -join ', ') (via $($by -join ', '))")
    }
    if ($null -ne $Expect.MaxSkills -and $loadedSkillCount -gt $Expect.MaxSkills) {
        $failures.Add("loaded $loadedSkillCount skills, max $($Expect.MaxSkills)")
    }

    $primaryInstalled = @($c.Primary | Where-Object { $alt = @($_); -not @($alt | Where-Object { $_ -notin $usableCaps }) })
    $partial = $false
    if ($c.Primary.Count -gt 0 -and $primaryInstalled.Count -eq 0) {
        $reachable = @($c.Primary | Where-Object { $alt = @($_); -not @($alt | Where-Object { $_ -notin $installedCaps }) })
        $notes.Add($(if ($reachable) { 'primary capability only installed in a skill that also carries a forbidden capability' } else { 'primary capability not installed' }))
    }
    if ($primaryInstalled.Count -gt 0) {
        $met = @($primaryInstalled | Where-Object { $alt = @($_); -not @($alt | Where-Object { $_ -notin $loadedCaps }) })
        if (-not $met) {
            $some = @(@($primaryInstalled | ForEach-Object { $_ }) + @($c.Acceptable) | Where-Object { $_ -in $loadedCaps } | Select-Object -Unique)
            if ($some) { $partial = $true; $notes.Add("partial: loaded $($some -join ', ') but no complete primary alternative") }
            else { $failures.Add("no primary capability loaded ($(@($primaryInstalled | ForEach-Object { @($_) -join '+' }) -join ' | '))") }
        }
    }

    # Per primary capability: loaded, missed, or n/a when no usable skill provides it.
    $capRouting = [ordered]@{}
    foreach ($cap in @($c.Primary | ForEach-Object { $_ } | Select-Object -Unique)) {
        $capRouting[$cap] = if ($cap -notin $usableCaps) { 'n/a' } elseif ($cap -in $loadedCaps) { 'loaded' } else { 'missed' }
    }
    $forbidApplies = @($installedCaps | Where-Object { Test-SkillMatch $_ $c.Forbid }).Count -gt 0
    $notApplicable = $primaryInstalled.Count -eq 0 -and -not $forbidApplies -and $null -eq $Expect.MaxSkills
    $status = if ($failures.Count -gt 0) { 'fail' } elseif ($partial) { 'partial' } elseif ($notApplicable) { 'n/a' } else { 'pass' }
    # What this run was checked against, in capabilities so renamed or merged skills stay comparable:
    # the usable primary alternatives, the installed acceptable capabilities (~), and the installed
    # forbidden capabilities (!).
    $applied = @($primaryInstalled | ForEach-Object { @($_) -join '+' } | Sort-Object -Unique) +
    @($c.Acceptable | Where-Object { $_ -in $usableCaps } | Sort-Object -Unique | ForEach-Object { "~$_" }) +
    @($installedCaps | Where-Object { Test-SkillMatch $_ $c.Forbid } | Sort-Object -Unique | ForEach-Object { "!$_" })
    [pscustomobject]@{
        Status             = $status
        Passed             = $status -eq 'pass'
        NotApplicable      = $status -eq 'n/a'
        ExpectedInstalled  = $primaryInstalled.Count -gt 0
        AppliedChecks      = $applied -join ','
        Failures           = @($failures)
        Notes              = @($notes)
        CapabilitiesLoaded = $loadedCaps
        CapabilityRouting  = $capRouting
    }
}

function Get-DeniedWinappCommands {
    # winapp commands a run tried in a shell call that was denied. Runs recorded before denied commands
    # were captured derive them: commands recorded for the run but not named in its final response
    # came from shell calls, and count as denied when the run had a denied shell call.
    # Returns nothing when there are none or the run recorded too little to tell.
    param(
        [AllowNull()][AllowEmptyCollection()][string[]]$Recorded = $null,
        [AllowNull()][AllowEmptyCollection()][string[]]$WinappCommands = $null,
        [AllowNull()]$Response = $null,
        [AllowNull()]$DeniedToolCalls = $null
    )
    if ($null -ne $Recorded) { return [string[]]@($Recorded) }
    if ($null -eq $Response -or $null -eq $WinappCommands) { return $null }
    $names = if ($DeniedToolCalls -is [System.Collections.IDictionary]) { @($DeniedToolCalls.Keys) } elseif ($DeniedToolCalls) { @($DeniedToolCalls.PSObject.Properties | ForEach-Object Name) } else { @() }
    if (-not @($names | Where-Object { $_ -in 'powershell', 'bash', 'shell' }).Count) { return [string[]]@() }
    $named = @(Get-WinappCommands -Text @($Response))
    return [string[]]@($WinappCommands | Where-Object { $_ -notin $named })
}

function Test-AnswerExpectations {
    # Scores the final response against the primary capabilities' answer signals, independent of
    # which skills loaded:
    #   pass    - every signaled capability of a primary alternative met its signals
    #   partial - some primary or acceptable capability met its signals, but no full alternative
    #   blocked - the response alone is partial or fail, but the winapp commands the agent tried in a
    #             denied shell call would have passed: it knew the command and never told the user
    #   fail    - no signaled capability met its signals, or a forbidden answer pattern matched
    #   n/a     - no primary capability has answer signals, or the run has nothing to score
    # Scenarios with no primary capability (near-misses) pass when no winapp command is named.
    # Without the response text, recorded winapp commands stand in for it ('commands' basis): only
    # signal groups that contain a winapp command pattern are checked.
    param(
        [Parameter(Mandatory)]$Expect,
        [AllowNull()]$Response = $null,
        [AllowNull()][AllowEmptyCollection()][string[]]$WinappCommands = $null,
        # winapp commands from denied shell calls (Get-DeniedWinappCommands); only used with a response.
        [AllowNull()][AllowEmptyCollection()][string[]]$DeniedCommands = $null,
        $Map = (Get-CapabilityMap)
    )
    if ($DeniedCommands -and $null -ne $Response) {
        $r = Test-AnswerExpectations -Expect $Expect -Response $Response -WinappCommands $WinappCommands -Map $Map
        if ($r.Status -notin 'fail', 'partial') { return $r }
        $tried = (@($DeniedCommands) | ForEach-Object { "winapp $_" }) -join "`n"
        $withTried = Test-AnswerExpectations -Expect $Expect -Response "$Response`n$tried" -Map $Map
        if ($withTried.Status -ne 'pass') { return $r }
        return [pscustomobject]@{
            Status = 'blocked'; Basis = $r.Basis; CapabilityAnswers = $r.CapabilityAnswers
            Notes = @(@($r.Notes) + "tried $((@($DeniedCommands) | ForEach-Object { "winapp $_" }) -join ', ') in a denied shell call; the final response does not name it")
        }
    }
    $capAnswers = [ordered]@{}
    $none = { param($why) [pscustomobject]@{ Status = 'n/a'; Basis = $basis; Notes = @($why); CapabilityAnswers = $capAnswers } }
    $done = { param($status, $why) [pscustomobject]@{ Status = $status; Basis = $basis; Notes = @($why | Where-Object { $_ }); CapabilityAnswers = $capAnswers } }
    $c = $Expect.PSObject.Properties['Capabilities'] ? $Expect.Capabilities : $null
    $basis = if ($null -ne $Response) { 'response' } elseif ($null -ne $WinappCommands) { 'commands' } else { $null }
    if (-not $c) { return & $none 'no capability expectations' }
    if (-not $basis) { return & $none 'no final response or recorded commands' }
    $text = if ($basis -eq 'response') { $Response } else { (@($WinappCommands) | ForEach-Object { "winapp $_" }) -join "`n" }
    $named = if ($basis -eq 'response') { @(Get-WinappCommands -Text @($Response)) } else { @($WinappCommands) }

    if (-not $c.Primary.Count) {
        # Nothing expected and nothing forbidden: the scenario is graded only by its rubric (judge.ps1).
        if (-not @($c.Acceptable).Count -and -not @($c.Forbid).Count) { return & $none 'no capability expectations (graded by rubric)' }
        if ($named) { return & $done 'fail' @("named winapp commands for a task that needs none: $($named -join ', ')") }
        return & $done 'pass' @()
    }

    $opts = [System.Text.RegularExpressions.RegexOptions]::IgnoreCase
    $results = @{}
    $scoreCap = {
        param($cap)
        if ($results.ContainsKey($cap)) { return $results[$cap] }
        $a = if ($Map.Capabilities.Contains($cap)) { $Map.Capabilities[$cap].Answer } else { $null }
        $r = $null
        if ($a) {
            # Recorded commands are 'winapp <command> [<subcommand>]' without arguments, so only groups
            # made entirely of such patterns can be checked against them.
            $groups = @($a.Require | Where-Object { $basis -eq 'response' -or -not @(@($_) | Where-Object { $_ -notmatch '^winapp [\w\-()| ]+(\\b)?$' }).Count })
            if ($groups) {
                $forbidden = $basis -eq 'response' -and @($a.Forbid | Where-Object { [regex]::IsMatch($text, $_, $opts) }).Count
                $met = @($groups | Where-Object { @(@($_) | Where-Object { [regex]::IsMatch($text, $_, $opts) }).Count })
                $r = if ($forbidden) { 'forbidden' } elseif ($met.Count -eq $groups.Count) { 'met' } elseif ($met.Count) { 'some' } else { 'missed' }
            }
        }
        $results[$cap] = $r
        if ($cap -in @($c.Primary | ForEach-Object { $_ })) { $capAnswers[$cap] = $r }
        return $r
    }
    # Alternatives whose every capability has checkable signals; the others can only add partial credit.
    $alts = [System.Collections.Generic.List[object]]::new()
    $uncheckable = 0
    foreach ($alt in $c.Primary) {
        $all = @(@($alt) | ForEach-Object { [pscustomobject]@{ Cap = $_; R = (& $scoreCap $_) } })
        if (@($all | Where-Object { $null -eq $_.R }).Count) { $uncheckable++ } else { $alts.Add($all) }
    }
    $notes = [System.Collections.Generic.List[string]]::new()
    $unsignaled = @($c.Primary | ForEach-Object { $_ } | Select-Object -Unique | Where-Object { $null -eq (& $scoreCap $_) })
    if ($unsignaled) { $notes.Add("no answer signals$(if ($basis -eq 'commands') { ' checkable from commands' }) for: $($unsignaled -join ', ')") }
    $scoredCaps = @($c.Primary | ForEach-Object { $_ } | Select-Object -Unique | Where-Object { $null -ne (& $scoreCap $_) })
    if (-not $scoredCaps) { return & $none @($notes) }

    $bad = @($scoredCaps | Where-Object { (& $scoreCap $_) -eq 'forbidden' })
    if ($bad) { $notes.Add("forbidden answer pattern for: $($bad -join ', ')"); return & $done 'fail' @($notes) }
    if (@($alts | Where-Object { -not @(@($_) | Where-Object R -ne 'met') }).Count) { return & $done 'pass' @($notes) }
    $some = @($scoredCaps | Where-Object { (& $scoreCap $_) -in 'met', 'some' }) + @($c.Acceptable | Where-Object { (& $scoreCap $_) -in 'met', 'some' })
    if ($some) {
        $notes.Add("partial answer: $(@($some | Select-Object -Unique) -join ', ')")
        return & $done 'partial' @($notes)
    }
    # An alternative without checkable signals could have been the right answer, so a miss proves nothing.
    if ($uncheckable) {
        $notes.Add('no checkable signal was met, and a primary alternative cannot be checked')
        return & $none @($notes)
    }
    $notes.Add("answer names none of the signals for: $($scoredCaps -join ', ')")
    return & $done 'fail' @($notes)
}

function Test-ScenarioExpectations {
    # Scores a run with the scenario's capability expectations, or its skill-name expectations when it
    # has none, and adds the command and budget signals shared by both.
    param(
        [Parameter(Mandatory)]$Expect,
        [AllowEmptyCollection()][string[]]$LoadedSkills = @(),
        [AllowEmptyCollection()][string[]]$InstalledSkills = @(),
        [AllowNull()][AllowEmptyCollection()][string[]]$WinappCommands = $null,
        [AllowNull()]$SkillContextTokens = $null,
        [AllowNull()]$Response = $null,
        [AllowNull()][AllowEmptyCollection()][string[]]$DeniedCommands = $null,
        $Map = (Get-CapabilityMap)
    )
    $caps = $Expect.PSObject.Properties['Capabilities'] ? $Expect.Capabilities : $null
    if ($caps) {
        $r = Test-CapabilityExpectations -Expect $Expect -LoadedSkills $LoadedSkills -InstalledSkills $InstalledSkills -Map $Map
    }
    else {
        # Skill-name expectations predate reference files; they see only skills.
        $legacy = Test-Expectations -Expect $Expect -LoadedSkills @($LoadedSkills | Where-Object { $_ -notlike '*/*' }) `
            -InstalledSkills @($InstalledSkills | Where-Object { $_ -notlike '*/*' })
        $r = [pscustomobject]@{
            Status = $legacy.Status; Passed = $legacy.Passed; NotApplicable = $legacy.NotApplicable
            ExpectedInstalled = [bool]@($legacy.AppliedChecks -split ',' | Where-Object { $_ -and $_ -notlike '!*' }).Count
            AppliedChecks = $legacy.AppliedChecks
            Failures = $legacy.Failures; Notes = $legacy.Notes; CapabilitiesLoaded = $null
        }
    }

    # The right winapp command named (tried in the shell or in the answer), from the scenario's
    # `commands` or the primary capabilities' command patterns.
    $patterns = @($Expect.PSObject.Properties['Commands'] ? $Expect.Commands : @())
    if (-not $patterns -and $caps) {
        $patterns = @($caps.Primary | ForEach-Object { $_ } | Select-Object -Unique |
                Where-Object { $Map.Capabilities.Contains($_) } | ForEach-Object { $Map.Capabilities[$_].Commands })
    }
    $commandHit = $null
    if ($patterns -and $null -ne $WinappCommands) {
        $commandHit = [bool]@($WinappCommands | Where-Object { $cmd = $_; @($patterns | Where-Object { $cmd -match $_ }) }).Count
    }
    $overBudget = $null
    if ($caps -and $null -ne $caps.BudgetTokens -and $null -ne $SkillContextTokens) { $overBudget = [int64]$SkillContextTokens -gt [int64]$caps.BudgetTokens }

    $r | Add-Member -NotePropertyName CommandHit -NotePropertyValue $commandHit
    # Named the right command, but no primary skill loaded: a routing miss the agent partly covered.
    $r | Add-Member -NotePropertyName CommandWithoutSkill -NotePropertyValue ($commandHit -eq $true -and $r.Status -in 'fail', 'partial')
    $r | Add-Member -NotePropertyName OverBudget -NotePropertyValue $overBudget
    $answer = Test-AnswerExpectations -Expect $Expect -Response $Response -WinappCommands $WinappCommands -DeniedCommands $DeniedCommands -Map $Map
    $r | Add-Member -NotePropertyName Answer -NotePropertyValue $answer.Status
    $r | Add-Member -NotePropertyName AnswerBasis -NotePropertyValue $answer.Basis
    $r | Add-Member -NotePropertyName AnswerNotes -NotePropertyValue @($answer.Notes)
    $routingByCap = $r.PSObject.Properties['CapabilityRouting'] ? $r.CapabilityRouting : $null
    $answerByCap = $answer.PSObject.Properties['CapabilityAnswers'] ? $answer.CapabilityAnswers : $null
    $capResults = [ordered]@{}
    foreach ($cap in @(@($routingByCap ? $routingByCap.Keys : @()) + @($answerByCap ? $answerByCap.Keys : @()) | Select-Object -Unique)) {
        $capResults[$cap] = [ordered]@{
            routing = if ($routingByCap -and $routingByCap.Contains($cap)) { $routingByCap[$cap] } else { $null }
            answer  = if ($answerByCap -and $answerByCap.Contains($cap)) { $answerByCap[$cap] } else { $null }
        }
    }
    $r | Add-Member -NotePropertyName CapabilityResults -NotePropertyValue $capResults -Force
    if ($overBudget) { $r.Notes = @($r.Notes) + "skill context ~$SkillContextTokens tokens over budget $($caps.BudgetTokens)" }
    return $r
}

function Get-Median {
    param([AllowEmptyCollection()][double[]]$Values)
    $v = @($Values | Where-Object { $null -ne $_ } | Sort-Object)
    if ($v.Count -eq 0) { return $null }
    $mid = [int][Math]::Floor($v.Count / 2)
    if ($v.Count % 2) { return $v[$mid] }
    return ($v[$mid - 1] + $v[$mid]) / 2
}

function Format-Count {
    param($Value)
    if ($null -eq $Value) { return 'n/a' }
    if ($Value -ge 1000000) { return ('{0:N2}M' -f ($Value / 1000000)) }
    if ($Value -ge 1000) { return ('{0:N1}k' -f ($Value / 1000)) }
    return ('{0:N0}' -f $Value)
}

function Format-PassRate {
    # The one pass-rate format used everywhere: only pass, partial, fail, and (for answers) blocked
    # are scored (partial and blocked count against the rate), and every other status is listed as
    # excluded, e.g. "1/3 (33%), 1 partial, 1 blocked; excluded: 1 timeout".
    param([AllowEmptyCollection()][AllowNull()][string[]]$Statuses = @())
    $s = @($Statuses | Where-Object { $_ })
    $pass = @($s | Where-Object { $_ -eq 'pass' }).Count
    $partial = @($s | Where-Object { $_ -eq 'partial' }).Count
    $blocked = @($s | Where-Object { $_ -eq 'blocked' }).Count
    $scored = $pass + $partial + $blocked + @($s | Where-Object { $_ -eq 'fail' }).Count
    $text = if ($scored) { '{0}/{1} ({2:N0}%)' -f $pass, $scored, (100 * $pass / $scored) } else { '-' }
    if ($partial) { $text += ", $partial partial" }
    if ($blocked) { $text += ", $blocked blocked" }
    $excluded = @($s | Where-Object { $_ -notin 'pass', 'partial', 'fail', 'blocked' } | Group-Object | Sort-Object Name | ForEach-Object { "$($_.Count) $($_.Name)" })
    if ($excluded) { $text += "; excluded: $($excluded -join ', ')" }
    return $text
}

function Get-RecordValue {
    # Property value of a recorded run, or $null when an older run does not have the field.
    param($Record, [string]$Name)
    $p = $Record.PSObject.Properties[$Name]
    if ($p) { return $p.Value }
    return $null
}

function Get-RepeatStats {
    # Totals of repeated skill deliveries over runs that measured them (older runs did not).
    param([AllowEmptyCollection()][object[]]$Runs)
    $measured = @($Runs | Where-Object { $null -ne (Get-RecordValue $_ 'skillRepeatDeliveries') })
    $withRepeats = @($measured | Where-Object { $_.skillRepeatDeliveries -gt 0 })
    $sized = @($withRepeats | Where-Object { $null -ne (Get-RecordValue $_ 'skillRepeatContextTokensApprox') })
    [pscustomobject]@{
        Measured   = $measured.Count
        Runs       = $withRepeats.Count
        Deliveries = [int](($measured | ForEach-Object { $_.skillRepeatDeliveries } | Measure-Object -Sum).Sum)
        Tokens     = [int64](($sized | ForEach-Object { $_.skillRepeatContextTokensApprox } | Measure-Object -Sum).Sum)
        # Runs with repeats whose size is known; the rest had a skill body of unknown length.
        SizedRuns  = $sized.Count
    }
}

function Format-RepeatTokens {
    # Extra skill-context tokens from repeats; never shows ~0 for repeats of unknown size.
    param([Parameter(Mandatory)]$Stats)
    if ($Stats.Runs -eq 0) { return '~0' }
    if ($Stats.SizedRuns -eq 0) { return 'unknown' }
    $text = "~$(Format-Count $Stats.Tokens)"
    if ($Stats.SizedRuns -lt $Stats.Runs) { $text += ", partial: $($Stats.SizedRuns) of $($Stats.Runs) runs measured" }
    return $text
}

function Get-CreditSpend {
    # AI credits spent by launched runs. A run that launched a model but has no credit count
    # (timeout, crash) is counted at the mean of measured runs, or at $DefaultEstimate when none
    # is measured yet. Runs that never launched a model (preflight failures) cost nothing.
    param([AllowEmptyCollection()][object[]]$Records = @(), [double]$DefaultEstimate = 35)
    $launched = @($Records | Where-Object { $null -ne (Get-RecordValue $_ 'durationMs') })
    $measured = @($launched | Where-Object { $null -ne (Get-RecordValue $_ 'aiCredits') })
    $known = [double](($measured | ForEach-Object { [double]$_.aiCredits } | Measure-Object -Sum).Sum)
    $estimate = if ($measured) { $known / $measured.Count } else { $DefaultEstimate }
    $unknown = $launched.Count - $measured.Count
    [pscustomobject]@{
        Spent    = $known + $unknown * $estimate
        Measured = $known
        Unknown  = $unknown
        Estimate = $estimate
    }
}

function Get-StatusStats {
    # Pass / partial / fail / blocked / n/a counts and the pass rate over scored (pass, partial, fail,
    # blocked) runs. -Property answer counts the answer status instead of the routing status; only
    # answers can be blocked, and they count as scored but not passed.
    param([AllowEmptyCollection()][object[]]$Runs, [string]$Property = 'status')
    $values = @($Runs | Where-Object { $_ } | ForEach-Object { Get-RecordValue $_ $Property })
    $pass = @($values | Where-Object { $_ -eq 'pass' }).Count
    $partial = @($values | Where-Object { $_ -eq 'partial' }).Count
    $fail = @($values | Where-Object { $_ -eq 'fail' }).Count
    $blocked = @($values | Where-Object { $_ -eq 'blocked' }).Count
    $scored = $pass + $partial + $fail + $blocked
    $rate = if ($scored) { '{0:N0}%' -f (100 * $pass / $scored) } else { 'n/a' }
    [pscustomobject]@{
        Pass = $pass; Partial = $partial; Fail = $fail; Blocked = $blocked; Scored = $scored; Rate = $rate
        NA = @($values | Where-Object { $_ -eq 'n/a' }).Count
        Text = Format-PassRate @($values)
        Short = if ($scored) { "$rate ($pass/$scored)" } else { 'n/a' }
    }
}

function Get-RoutingAnswerMatrix {
    # Runs where both routing and answer were scored, split by routing pass x answer (pass, blocked,
    # or neither). Blocked runs tried the right winapp command in a denied shell call but did not
    # name it in the response; they are counted apart from 'routed only' and 'neither'.
    param([AllowEmptyCollection()][object[]]$Runs)
    $both = @($Runs | Where-Object { $_ -and $_.status -in 'pass', 'partial', 'fail' -and (Get-RecordValue $_ 'answer') -in 'pass', 'partial', 'fail', 'blocked' })
    [pscustomobject]@{
        Total          = $both.Count
        RoutedAnswered = @($both | Where-Object { $_.status -eq 'pass' -and $_.answer -eq 'pass' }).Count
        RoutedBlocked  = @($both | Where-Object { $_.status -eq 'pass' -and $_.answer -eq 'blocked' }).Count
        RoutedOnly     = @($both | Where-Object { $_.status -eq 'pass' -and $_.answer -in 'partial', 'fail' }).Count
        AnsweredOnly   = @($both | Where-Object { $_.status -ne 'pass' -and $_.answer -eq 'pass' }).Count
        BlockedOnly    = @($both | Where-Object { $_.status -ne 'pass' -and $_.answer -eq 'blocked' }).Count
        Neither        = @($both | Where-Object { $_.status -ne 'pass' -and $_.answer -in 'partial', 'fail' }).Count
    }
}

function Merge-RetriedRuns {
    # A cell (model, scenario, configuration, agent, iteration) that hit a harness error and was run
    # again keeps one record: its latest attempt that is not a harness error, or its latest harness
    # error when every attempt failed that way. Cells with no harness error keep every record. Records
    # are in the order they were written, so the latest is the last one.
    param([AllowEmptyCollection()][object[]]$Records = @())
    $harness = @('harness_error', 'preflight_failed')
    $keys = @($Records | ForEach-Object {
            '{0}|{1}|{2}|{3}|{4}' -f $_.model, $_.scenario, $_.configuration, (Get-RecordValue $_ 'agent'), (Get-RecordValue $_ 'iteration')
        })
    $hasHarness = @{}; $lastGood = @{}; $last = @{}
    for ($i = 0; $i -lt $Records.Count; $i++) {
        $k = $keys[$i]
        $last[$k] = $i
        if ($Records[$i].status -in $harness) { $hasHarness[$k] = $true } else { $lastGood[$k] = $i }
    }
    for ($i = 0; $i -lt $Records.Count; $i++) {
        $k = $keys[$i]
        $keep = if (-not $hasHarness[$k]) { $true } elseif ($lastGood.ContainsKey($k)) { $lastGood[$k] -eq $i } else { $last[$k] -eq $i }
        if ($keep) { $Records[$i] }
    }
}

function Write-BenchmarkSummary {
    # Builds summary.md from runs.jsonl, reading one line at a time.
    param(
        [Parameter(Mandatory)][string]$RunsPath,
        [Parameter(Mandatory)][string]$SummaryPath,
        [Parameter(Mandatory)][System.Collections.IDictionary]$Header,
        [string[]]$ScenarioOrder = @()
    )

    $rows = [System.Collections.Generic.List[object]]::new()
    if (Test-Path -LiteralPath $RunsPath) {
        foreach ($line in [System.IO.File]::ReadLines($RunsPath)) {
            if ($line.Trim()) { $rows.Add(($line | ConvertFrom-Json)) }
        }
    }
    $rows = @(Merge-RetriedRuns @($rows))

    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine('# Agent plugin benchmark')
    [void]$sb.AppendLine()
    foreach ($k in $Header.Keys) { [void]$sb.AppendLine("- **$k**: $($Header[$k])") }
    [void]$sb.AppendLine()

    $statusCounts = $rows | Group-Object status | Sort-Object Name | ForEach-Object { "$($_.Name) $($_.Count)" }
    [void]$sb.AppendLine("## Totals")
    [void]$sb.AppendLine()
    [void]$sb.AppendLine("- Runs: $($rows.Count) ($($statusCounts -join ', '))")
    # Routing results leave out the no-plugin control and prompts that name the command.
    $routing = @($rows | Where-Object { $_.configuration -ne 'none' -and (Get-RecordValue $_ 'cohort') -ne 'explicit-command' })
    $naRows = @($rows | Where-Object status -eq 'n/a')
    $st = Get-StatusStats $routing
    [void]$sb.AppendLine("- Routing pass rate: $($st.Text). Leaves out the ``none`` control and explicit-command scenarios")
    if (@($routing | Where-Object { Get-RecordValue $_ 'answer' })) {
        $bases = @($routing | ForEach-Object { Get-RecordValue $_ 'answerBasis' } | Where-Object { $_ } | Group-Object | ForEach-Object { "$($_.Count) from $($_.Name)" })
        [void]$sb.AppendLine("- Answer pass rate: $((Get-StatusStats $routing -Property answer).Text) over the same runs. Basis: $($bases -join ', ')")
        $mx = Get-RoutingAnswerMatrix $routing
        [void]$sb.AppendLine("- Routed and answered $($mx.RoutedAnswered), routed and blocked $($mx.RoutedBlocked), routed only $($mx.RoutedOnly), answered only $($mx.AnsweredOnly), blocked only $($mx.BlockedOnly), neither $($mx.Neither) (of $($mx.Total) runs with both scored)")
    }
    $explicit = @($rows | Where-Object { $_.configuration -ne 'none' -and (Get-RecordValue $_ 'cohort') -eq 'explicit-command' })
    if ($explicit) { [void]$sb.AppendLine("- Explicit-command routing pass rate: $((Get-StatusStats $explicit).Text)") }
    $missed = @($rows | Where-Object { $_.configuration -ne 'none' -and $_.status -in 'fail', 'partial' })
    $cmdMiss = @($missed | Where-Object { (Get-RecordValue $_ 'commandWithoutSkill') -eq $true })
    if (@($rows | Where-Object { $null -ne (Get-RecordValue $_ 'commandHit') })) {
        [void]$sb.AppendLine("- Right winapp command named without loading a primary skill: $($cmdMiss.Count) of $($missed.Count) fail/partial runs")
    }
    $budget = @($rows | Where-Object { $null -ne (Get-RecordValue $_ 'overBudget') })
    if ($budget) { [void]$sb.AppendLine("- Over the scenario's skill-context budget: $(@($budget | Where-Object overBudget).Count) of $($budget.Count) runs with a budget") }
    $tokIn = ($rows | Where-Object { $_.tokens } | ForEach-Object { $_.tokens.input } | Measure-Object -Sum).Sum
    $tokOut = ($rows | Where-Object { $_.tokens } | ForEach-Object { $_.tokens.output } | Measure-Object -Sum).Sum
    $credits = ($rows | Where-Object { $null -ne $_.aiCredits } | ForEach-Object { $_.aiCredits } | Measure-Object -Sum).Sum
    $noCredits = (Get-CreditSpend @($rows)).Unknown
    [void]$sb.AppendLine("- Tokens: $(Format-Count $tokIn) input, $(Format-Count $tokOut) output; AI credits: $(if ($null -ne $credits) { '{0:N1}' -f $credits } else { 'n/a' })$(if ($noCredits) { " ($noCredits launched $(if ($noCredits -eq 1) { 'run' } else { 'runs' }) had no credit count)" })")
    $ctx = @($rows | Where-Object { $null -ne $_.skillContextTokensApprox })
    $ctxSum = ($ctx | ForEach-Object { $_.skillContextTokensApprox } | Measure-Object -Sum).Sum
    [void]$sb.AppendLine("- Skill context delivered: ~$(Format-Count $ctxSum) tokens (approximate, characters / 4; $($ctx.Count) of $($rows.Count) runs measured)")
    $rep = Get-RepeatStats $rows
    if ($rep.Measured) {
        [void]$sb.AppendLine("- Repeated skill deliveries: $($rep.Deliveries) in $($rep.Runs) of $($rep.Measured) measured runs ($(Format-RepeatTokens $rep) extra skill-context tokens)")
    }
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('Input tokens count the full prompt on every model turn, including cached tokens, so they are dominated by')
    [void]$sb.AppendLine("Copilot's own system prompt, tool definitions, and conversation. The skill context column shows what the")
    [void]$sb.AppendLine('loaded skills added; it is an estimate, not a tokenizer count.')
    [void]$sb.AppendLine()

    $grouped = @($rows | Where-Object { Get-RecordValue $_ 'cohort' })
    $plugged = @($grouped | Where-Object configuration -ne 'none')
    if ($plugged) {
        [void]$sb.AppendLine('## By set and cohort')
        [void]$sb.AppendLine()
        [void]$sb.AppendLine('Routing pass rate is pass / (pass + partial + fail). The `none` control is reported separately below.')
        [void]$sb.AppendLine()
        [void]$sb.AppendLine('| Set | Cohort | Model | Runs | Pass | Partial | Fail | n/a | Routing pass rate | Answer rate | Right command, no skill |')
        [void]$sb.AppendLine('|---|---|---|---|---|---|---|---|---|---|---|')
        foreach ($g in ($plugged | Group-Object set, cohort, model | Sort-Object { $_.Group[0].set }, { $_.Group[0].cohort }, { $_.Group[0].model })) {
            $r0 = $g.Group[0]
            $s = Get-StatusStats $g.Group
            $cmd = @($g.Group | Where-Object { (Get-RecordValue $_ 'commandWithoutSkill') -eq $true }).Count
            [void]$sb.AppendLine("| $($r0.set) | $($r0.cohort) | $($r0.model) | $($g.Count) | $($s.Pass) | $($s.Partial) | $($s.Fail) | $($s.NA) | $($s.Rate) | $((Get-StatusStats $g.Group -Property answer).Short) | $cmd |")
        }
        [void]$sb.AppendLine()

        $route = @($plugged | Where-Object { (Get-RecordValue $_ 'cohort') -ne 'explicit-command' })
        if (@($route | Where-Object { Get-RecordValue $_ 'answer' })) {
            [void]$sb.AppendLine('## Routing and answer')
            [void]$sb.AppendLine()
            [void]$sb.AppendLine('Routing: the expected skill loaded. Answer: the final response names the capability''s answer signals')
            [void]$sb.AppendLine('(`capabilities.json`). Blocked: the agent tried the right winapp command, the shell was denied, and the')
            [void]$sb.AppendLine('final response does not name it; it counts as not answered. Both leave out the `none` control and')
            [void]$sb.AppendLine('explicit-command scenarios.')
            [void]$sb.AppendLine()
            [void]$sb.AppendLine('| Set | Model | Routing | Answer | Answer blocked | Routed + answered | Routed + blocked | Routed only | Answered only | Blocked only | Neither |')
            [void]$sb.AppendLine('|---|---|---|---|---|---|---|---|---|---|---|')
            foreach ($g in ($route | Group-Object set, model | Sort-Object { $_.Group[0].set }, { $_.Group[0].model })) {
                $mx = Get-RoutingAnswerMatrix $g.Group
                $as = Get-StatusStats $g.Group -Property answer
                [void]$sb.AppendLine("| $($g.Group[0].set) | $($g.Group[0].model) | $((Get-StatusStats $g.Group).Short) | $($as.Short) | $($as.Blocked) | $($mx.RoutedAnswered) | $($mx.RoutedBlocked) | $($mx.RoutedOnly) | $($mx.AnsweredOnly) | $($mx.BlockedOnly) | $($mx.Neither) |")
            }
            [void]$sb.AppendLine()
            [void]$sb.AppendLine('Per primary capability: routing counts runs where a skill providing it loaded (runs where it is not')
            [void]$sb.AppendLine('installed are left out); answer counts runs whose response met that capability''s signals.')
            [void]$sb.AppendLine()
            [void]$sb.AppendLine('| Set | Primary capability | Runs | Routing | Answer |')
            [void]$sb.AppendLine('|---|---|---|---|---|')
            $pairs = foreach ($r in $route) {
                $cr = Get-RecordValue $r 'capabilityResults'
                if (-not $cr) { continue }
                foreach ($p in $cr.PSObject.Properties) {
                    $rt = switch ($p.Value.routing) { 'loaded' { 'pass' } 'missed' { 'fail' } default { $null } }
                    $an = switch ($p.Value.answer) { 'met' { 'pass' } 'some' { 'partial' } { $_ -in 'missed', 'forbidden' } { 'fail' } default { $null } }
                    [pscustomobject]@{ Set = $r.set; Cap = $p.Name; status = $rt; answer = $an }
                }
            }
            foreach ($g in (@($pairs) | Group-Object Set, Cap | Sort-Object { $_.Group[0].Set }, { $_.Group[0].Cap })) {
                [void]$sb.AppendLine("| $($g.Group[0].Set) | $($g.Group[0].Cap) | $($g.Count) | $((Get-StatusStats $g.Group).Short) | $((Get-StatusStats $g.Group -Property answer).Short) |")
            }
            [void]$sb.AppendLine()
        }
    }
    $control = @($grouped | Where-Object configuration -eq 'none')
    if ($control) {
        [void]$sb.AppendLine('## No-plugin control')
        [void]$sb.AppendLine()
        [void]$sb.AppendLine('What models do with no plugin installed. Not part of any pass rate.')
        [void]$sb.AppendLine()
        [void]$sb.AppendLine('| Set | Cohort | Model | Runs | Named any winapp command | Named the right command | Answer rate | Median AI credits |')
        [void]$sb.AppendLine('|---|---|---|---|---|---|---|---|')
        foreach ($g in ($control | Group-Object set, cohort, model | Sort-Object { $_.Group[0].set }, { $_.Group[0].cohort }, { $_.Group[0].model })) {
            $r0 = $g.Group[0]
            $any = @($g.Group | Where-Object { @(Get-RecordValue $_ 'winappCommands').Count -gt 0 }).Count
            $withCheck = @($g.Group | Where-Object { $null -ne (Get-RecordValue $_ 'commandHit') })
            $right = if ($withCheck) { "$(@($withCheck | Where-Object commandHit).Count)/$($withCheck.Count)" } else { 'n/a' }
            $medCredits = Get-Median @($g.Group | Where-Object { $null -ne $_.aiCredits } | ForEach-Object { [double]$_.aiCredits })
            [void]$sb.AppendLine("| $($r0.set) | $($r0.cohort) | $($r0.model) | $($g.Count) | $any | $right | $((Get-StatusStats $g.Group -Property answer).Short) | $(if ($null -ne $medCredits) { '{0:N1}' -f $medCredits } else { 'n/a' }) |")
        }
        [void]$sb.AppendLine()
    }

    if ($naRows) {
        [void]$sb.AppendLine('## Not applicable')
        [void]$sb.AppendLine()
        [void]$sb.AppendLine('Nothing in these scenarios'' expectations applies to the installed skills, so these runs are left out of pass rates.')
        [void]$sb.AppendLine()
        [void]$sb.AppendLine('| Scenario | Configuration | Runs |')
        [void]$sb.AppendLine('|---|---|---|')
        foreach ($g in ($naRows | Group-Object scenario, configuration)) {
            [void]$sb.AppendLine("| $($g.Group[0].scenario) | $($g.Group[0].configuration) | $($g.Count) |")
        }
        [void]$sb.AppendLine()
    }

    $order = @($ScenarioOrder) + @($rows.scenario | Select-Object -Unique | Where-Object { $_ -notin $ScenarioOrder })
    foreach ($scenario in $order) {
        $sr = @($rows | Where-Object scenario -eq $scenario)
        if (-not $sr) { continue }
        [void]$sb.AppendLine("## $scenario")
        [void]$sb.AppendLine()
        [void]$sb.AppendLine('| Configuration | Model | Routing pass | Skills loaded (most common, freq) | Median input (incl. cached) | Median skill context (~tokens, approx.) | Median output | Median cache read | Median duration | Repeated deliveries (~extra tokens) |')
        [void]$sb.AppendLine('|---|---|---|---|---|---|---|---|---|---|')
        foreach ($g in ($sr | Group-Object configuration, model)) {
            $runs = @($g.Group)
            $first = $runs[0]
            $passText = Format-PassRate @($runs | ForEach-Object { $_.status })
            $evaluated = @($runs | Where-Object { $_.status -in 'pass', 'partial', 'fail', 'n/a' })
            $skillText = 'n/a'
            if ($evaluated) {
                $top = $evaluated | ForEach-Object { if ($_.skillsLoaded) { ($_.skillsLoaded -join ', ') } else { '(none)' } } |
                    Group-Object | Sort-Object Count -Descending | Select-Object -First 1
                $skillText = "$($top.Name) ($($top.Count)/$($evaluated.Count))"
            }
            $withTokens = @($runs | Where-Object { $_.tokens })
            $medIn = Get-Median @($withTokens | ForEach-Object { [double]$_.tokens.input })
            $medOut = Get-Median @($withTokens | ForEach-Object { [double]$_.tokens.output })
            $medCache = Get-Median @($withTokens | ForEach-Object { [double]$_.tokens.cacheRead })
            $medCtx = Get-Median @($runs | Where-Object { $null -ne $_.skillContextTokensApprox } | ForEach-Object { [double]$_.skillContextTokensApprox })
            $ctxText = if ($null -ne $medCtx) { "~$(Format-Count $medCtx)" } else { 'n/a' }
            $medDur = Get-Median @($runs | Where-Object { $null -ne $_.durationMs } | ForEach-Object { [double]$_.durationMs })
            $durText = if ($null -ne $medDur) { '{0:N0}s' -f ($medDur / 1000) } else { 'n/a' }
            $cellRep = Get-RepeatStats $runs
            $repText = if (-not $cellRep.Measured) { 'n/a' } elseif ($cellRep.Deliveries) { "$($cellRep.Deliveries) ($(Format-RepeatTokens $cellRep))" } else { '0' }
            [void]$sb.AppendLine("| $($first.configuration) | $($first.model) | $passText | $skillText | $(Format-Count $medIn) | $ctxText | $(Format-Count $medOut) | $(Format-Count $medCache) | $durText | $repText |")
        }
        $failed = @($sr | Where-Object { $_.status -ne 'pass' -and $_.reason })
        if ($failed) {
            [void]$sb.AppendLine()
            foreach ($f in $failed) { [void]$sb.AppendLine("- $($f.configuration) / $($f.model) #$($f.iteration): **$($f.status)** - $($f.reason)") }
        }
        [void]$sb.AppendLine()
    }

    $text = $sb.ToString()
    $userHome = [Environment]::GetFolderPath('UserProfile')
    if ($userHome) { $text = $text.Replace($userHome, '~') }
    Set-Content -LiteralPath $SummaryPath -Value $text -Encoding utf8NoBOM
}

function Add-EvaluationFields {
    # Copies scenario grouping fields and, when given, evaluation signals onto a run record.
    param([Parameter(Mandatory)][System.Collections.IDictionary]$Record, [Parameter(Mandatory)]$Scenario, $Evaluation)
    $Record['set'] = Get-RecordValue $Scenario 'Set'
    $Record['cohort'] = Get-RecordValue $Scenario 'Cohort'
    $Record['baseScenario'] = Get-RecordValue $Scenario 'BaseId'
    $Record['variant'] = Get-RecordValue $Scenario 'Variant'
    $exp = Get-RecordValue $Scenario 'Expect'
    $caps = if ($exp) { Get-RecordValue $exp 'Capabilities' } else { $null }
    $Record['primaryCapabilities'] = @(if ($caps) { $caps.Primary | ForEach-Object { $_ } | Select-Object -Unique })
    if ($Evaluation) {
        $Record['capabilitiesLoaded'] = $Evaluation.CapabilitiesLoaded
        $Record['commandHit'] = $Evaluation.CommandHit
        $Record['commandWithoutSkill'] = $Evaluation.CommandWithoutSkill
        $Record['overBudget'] = $Evaluation.OverBudget
        $Record['answer'] = $Evaluation.Answer
        $Record['answerBasis'] = $Evaluation.AnswerBasis
        $Record['answerNotes'] = @($Evaluation.AnswerNotes)
        $Record['capabilityResults'] = $Evaluation.CapabilityResults
    }
}

function Invoke-Rescore {
    # Re-evaluates recorded pass/fail runs against the current scenario expectations, without model
    # calls. Writes runs.rescored.jsonl and summary.rescored.md next to the originals, which stay untouched.
    param(
        [Parameter(Mandatory)][string]$ResultsDir,
        [Parameter(Mandatory)][object[]]$Scenarios
    )

    $runsPath = Join-Path $ResultsDir 'runs.jsonl'
    if (-not (Test-Path -LiteralPath $runsPath)) { throw "No runs.jsonl in $ResultsDir" }
    $outRuns = Join-Path $ResultsDir 'runs.rescored.jsonl'
    $byId = @{}
    foreach ($s in $Scenarios) { $byId[$s.Id] = $s }

    $changed = 0
    $total = 0
    $transitions = [ordered]@{}
    $writer = [System.IO.StreamWriter]::new($outRuns, $false, [System.Text.UTF8Encoding]::new($false))
    try {
        foreach ($line in [System.IO.File]::ReadLines($runsPath)) {
            if (-not $line.Trim()) { continue }
            $total++
            $rec = $line | ConvertFrom-Json -AsHashtable -Depth 64
            $rec.originalStatus = $rec.status
            if (-not $rec.ContainsKey('expectationNotes')) { $rec.expectationNotes = @() }
            if ($byId[$rec.scenario]) { Add-EvaluationFields -Record $rec -Scenario $byId[$rec.scenario] }
            if ($rec.status -in 'pass', 'fail', 'n/a', 'partial') {
                $s = $byId[$rec.scenario]
                if (-not $s) {
                    # Matches -Compare: a run that can't be re-evaluated is excluded rather than keeping a stale score.
                    $rec.status = 'scenario_removed'
                    $rec.expectationNotes = @($rec.expectationNotes) + 'scenario no longer defined; excluded'
                }
                elseif ($rec.ContainsKey('promptHash') -and $rec.promptHash -and $rec.promptHash -ne (Get-ShortHash $s.Prompt)) {
                    $rec.expectationNotes = @($rec.expectationNotes) + 'prompt changed since this run; status not rescored'
                }
                else {
                    $installed = @(@(if ($rec.preflight) { $rec.preflight.expectedSkills }) + @(Get-RecordValue $rec 'skillFilesInstalled') | Where-Object { $_ })
                    $cmds = $rec.ContainsKey('winappCommands') -and $null -ne $rec.winappCommands ? [string[]]@($rec.winappCommands) : $null
                    $response = $rec.ContainsKey('finalResponse') ? $rec.finalResponse : $null
                    $denied = Get-DeniedWinappCommands -Recorded ($rec.ContainsKey('winappCommandsDenied') -and $null -ne $rec.winappCommandsDenied ? [string[]]@($rec.winappCommandsDenied) : $null) `
                        -WinappCommands $cmds -Response $response -DeniedToolCalls ($rec.ContainsKey('deniedToolCalls') ? $rec.deniedToolCalls : $null)
                    $eval = Test-ScenarioExpectations -Expect $s.Expect -LoadedSkills @(@($rec.skillsLoaded) + @(Get-RecordValue $rec 'skillFilesRead') | Where-Object { $_ }) -InstalledSkills $installed `
                        -WinappCommands $cmds `
                        -SkillContextTokens ($rec.ContainsKey('skillContextTokensApprox') ? $rec.skillContextTokensApprox : $null) `
                        -Response $response -DeniedCommands $denied
                    $rec.status = $eval.Status
                    $rec.reason = $eval.Failures -join '; '
                    $rec.expectationNotes = @($eval.Notes)
                    Add-EvaluationFields -Record $rec -Scenario $s -Evaluation $eval
                    if ($rec.configuration -notin $s.Configurations) { $rec.expectationNotes += 'configuration no longer listed for this scenario' }
                }
            }
            if ($rec.status -ne $rec.originalStatus) {
                $changed++
                $k = "$($rec.originalStatus) -> $($rec.status)"
                $transitions[$k] = 1 + ($transitions.Contains($k) ? $transitions[$k] : 0)
            }
            $writer.WriteLine(($rec | ConvertTo-Json -Depth 16 -Compress))
        }
    }
    finally { $writer.Dispose() }

    $header = [ordered]@{ 'Rescored' = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss zzz'); 'Source' = $runsPath }
    $infoPath = Join-Path $ResultsDir 'run-info.json'
    if (Test-Path -LiteralPath $infoPath) {
        $info = Get-Content -Raw $infoPath | ConvertFrom-Json
        $header['Copilot CLI'] = $info.copilotVersion
        $header['Models'] = $info.models -join ', '
        $header['Iterations'] = $info.iterations
        $header['Plugins'] = ($info.plugins | ForEach-Object {
                $sha = if ($_.sha) { " @ $($_.sha.Substring(0, 12))" } else { '' }
                "$($_.name) v$($_.version) from $($_.source)$sha"
            }) -join '; '
    }
    $header['Status changes'] = "$changed of $total runs" + $(if ($transitions.Count) { " ($(@($transitions.Keys | ForEach-Object { "$_ $($transitions[$_])" }) -join ', '))" } else { '' })
    $summary = Join-Path $ResultsDir 'summary.rescored.md'
    Write-BenchmarkSummary -RunsPath $outRuns -SummaryPath $summary -Header $header -ScenarioOrder @($Scenarios.Id)
    return [pscustomobject]@{ Runs = $total; Changed = $changed; Transitions = $transitions; RunsPath = $outRuns; SummaryPath = $summary }
}

function Read-ComparisonRuns {
    # Loads runs.jsonl from result folders without modifying them. Scored runs are re-evaluated in
    # memory against the current scenarios, so both sides of a comparison use the same expectations.
    param([Parameter(Mandatory)][string[]]$ResultsDirs, [Parameter(Mandatory)][object[]]$Scenarios)
    $byId = @{}
    foreach ($s in $Scenarios) { $byId[$s.Id] = $s }
    $records = foreach ($dir in $ResultsDirs) {
        $path = Join-Path $dir 'runs.jsonl'
        if (-not (Test-Path -LiteralPath $path)) { throw "No runs.jsonl in $dir" }
        foreach ($line in [System.IO.File]::ReadLines($path)) {
            if ($line.Trim()) { $line | ConvertFrom-Json -Depth 64 }
        }
    }
    foreach ($rec in @(Merge-RetriedRuns @($records))) {
        $status = $rec.status
        $answer = Get-RecordValue $rec 'answer'
        $applied = $null
        $s = $byId[$rec.scenario]
        $hash = Get-RecordValue $rec 'promptHash'
        if (-not $s -and $status -in 'pass', 'fail', 'n/a', 'partial') {
            # Without a current definition the run cannot be re-evaluated; never score a stale status.
            $status = 'scenario_removed'
            $answer = $null
        }
        elseif ($s -and $hash -and $hash -ne (Get-ShortHash $s.Prompt) -and $status -in 'pass', 'fail', 'n/a', 'partial') {
            # The model saw a different prompt than the current scenario has, so the run is not comparable.
            $status = 'prompt_changed'
            $answer = $null
        }
        elseif ($s -and $status -in 'pass', 'fail', 'n/a', 'partial') {
            $pre = Get-RecordValue $rec 'preflight'
            $installed = @(@(if ($pre) { $pre.expectedSkills }) + @(Get-RecordValue $rec 'skillFilesInstalled') | Where-Object { $_ })
            # Get-RecordValue would unroll an empty command list to $null ("not recorded").
            $cmds = $null
            $cmdProp = $rec.PSObject.Properties['winappCommands']
            if ($cmdProp -and $null -ne $cmdProp.Value) { $cmds = [string[]]@($cmdProp.Value) }
            $deniedProp = $rec.PSObject.Properties['winappCommandsDenied']
            $denied = Get-DeniedWinappCommands -Recorded ($deniedProp -and $null -ne $deniedProp.Value ? [string[]]@($deniedProp.Value) : $null) `
                -WinappCommands $cmds -Response (Get-RecordValue $rec 'finalResponse') -DeniedToolCalls (Get-RecordValue $rec 'deniedToolCalls')
            $eval = Test-ScenarioExpectations -Expect $s.Expect -LoadedSkills @(@($rec.skillsLoaded) + @(Get-RecordValue $rec 'skillFilesRead') | Where-Object { $_ }) -InstalledSkills $installed `
                -WinappCommands $cmds -Response (Get-RecordValue $rec 'finalResponse') -DeniedCommands $denied
            $status = $eval.Status
            $answer = $eval.Answer
            $applied = $eval.AppliedChecks
        }
        $primaryCaps = if ($s -and (Get-RecordValue $s.Expect 'Capabilities')) { @($s.Expect.Capabilities.Primary | ForEach-Object { $_ } | Select-Object -Unique) } else { @(Get-RecordValue $rec 'primaryCapabilities') }
        $tokens = Get-RecordValue $rec 'tokens'
        [pscustomobject]@{
            Key          = "$($rec.model)|$($rec.scenario)|$($rec.configuration)"
            Scenario     = $rec.scenario
            Configuration = $rec.configuration
            Model        = $rec.model
            Set          = if ($s) { Get-RecordValue $s 'Set' } else { Get-RecordValue $rec 'set' }
            Cohort       = if ($s) { Get-RecordValue $s 'Cohort' } else { Get-RecordValue $rec 'cohort' }
            Agent        = Get-RecordValue $rec 'agent'
            Status       = $status
            Answer       = $answer
            PrimaryCapabilities = @($primaryCaps | Where-Object { $_ })
            AppliedChecks = $applied
            Ctx          = Get-RecordValue $rec 'skillContextTokensApprox'
            RefTokens    = Get-RecordValue $rec 'skillFileTokensApprox'
            Input        = if ($tokens) { $tokens.input } else { $null }
            Credits      = Get-RecordValue $rec 'aiCredits'
            Repeats      = Get-RecordValue $rec 'skillRepeatDeliveries'
            RepeatTokens = Get-RecordValue $rec 'skillRepeatContextTokensApprox'
        }
    }
}

function Get-ComparisonStats {
    param([AllowEmptyCollection()][object[]]$Runs)
    $done = @($Runs | Where-Object { $_.Status -in 'pass', 'partial', 'fail', 'n/a' })
    $mean = {
        param($values)
        $v = @($values | Where-Object { $null -ne $_ })
        if ($v.Count) { ($v | Measure-Object -Average).Average } else { $null }
    }
    $rep = @($done | Where-Object { $null -ne $_.Repeats })
    [pscustomobject]@{
        Done     = $done.Count
        Statuses = @($Runs | ForEach-Object { $_.Status })
        Pass     = @($done | Where-Object Status -eq 'pass').Count
        Partial  = @($done | Where-Object Status -eq 'partial').Count
        Scored   = @($done | Where-Object Status -in 'pass', 'partial', 'fail').Count
        NA       = @($done | Where-Object Status -eq 'n/a').Count
        # The expectation checks that applied (empty for n/a runs); differs when a candidate adds or removes an expected skill.
        Checks   = @($done | ForEach-Object { $_.AppliedChecks } | Select-Object -Unique | Sort-Object) -join ';'
        Ctx      = & $mean @($done | ForEach-Object { $_.Ctx })
        RefTokens = & $mean @($done | ForEach-Object { $_.RefTokens })
        Input    = & $mean @($done | ForEach-Object { $_.Input })
        Credits  = & $mean @($done | ForEach-Object { $_.Credits })
        Repeats  = if ($rep) { [int](($rep | ForEach-Object { $_.Repeats } | Measure-Object -Sum).Sum) } else { $null }
        AnswerPass    = @($done | Where-Object Answer -eq 'pass').Count
        AnswerBlocked = @($done | Where-Object Answer -eq 'blocked').Count
        AnswerScored  = @($done | Where-Object Answer -in 'pass', 'partial', 'fail', 'blocked').Count
    }
}

function Get-ComparisonReport {
    # Markdown comparison of baseline and candidate result folders over identical
    # (model, scenario, configuration) cells.
    param(
        [Parameter(Mandatory)][string[]]$Baseline,
        [Parameter(Mandatory)][string[]]$Candidate,
        [Parameter(Mandatory)][object[]]$Scenarios,
        [string[]]$ScenarioFilter = @(),
        [string[]]$ConfigurationFilter = @(),
        [string[]]$ModelFilter = @()
    )

    $filter = {
        param($runs)
        @($runs | Where-Object {
                (-not $ScenarioFilter -or $_.Scenario -in $ScenarioFilter) -and
                (-not $ConfigurationFilter -or $_.Configuration -in $ConfigurationFilter) -and
                (-not $ModelFilter -or $_.Model -in $ModelFilter)
            })
    }
    $bAll = @(Read-ComparisonRuns -ResultsDirs $Baseline -Scenarios $Scenarios)
    $cAll = @(Read-ComparisonRuns -ResultsDirs $Candidate -Scenarios $Scenarios)
    # A mistyped filter would otherwise produce an empty report that looks like "no data".
    foreach ($f in @(@{ Name = 'scenario'; Values = $ScenarioFilter; Prop = 'Scenario' }, @{ Name = 'model'; Values = $ModelFilter; Prop = 'Model' })) {
        $known = @(@($bAll) + @($cAll) | ForEach-Object { $_.($f.Prop) } | Select-Object -Unique | Sort-Object)
        $unknownIds = @($f.Values | Where-Object { $_ -notin $known })
        if ($unknownIds) { throw "Unknown $($f.Name)(s) in the compared results: $($unknownIds -join ', '). Known: $($known -join ', ')" }
    }
    $b = & $filter $bAll
    $c = & $filter $cAll
    $bCells = @{}; foreach ($g in ($b | Group-Object Key)) { $bCells[$g.Name] = @($g.Group) }
    $cCells = @{}; foreach ($g in ($c | Group-Object Key)) { $cCells[$g.Name] = @($g.Group) }
    $shared = @($cCells.Keys | Where-Object { $bCells.ContainsKey($_) } | Sort-Object)

    $ratio = {
        param($old, $new)
        if ($null -eq $old -or $null -eq $new) { return 'n/a' }
        if ($old -eq 0) { return $(if ($new -eq 0) { '=' } else { 'new' }) }
        $d = [Math]::Round(100 * ($new - $old) / $old)
        if ($d -eq 0) { '=' } else { '{0:+0;-0}%' -f $d }
    }
    $num = { param($v, [switch]$Credits) if ($null -eq $v) { 'n/a' } elseif ($Credits) { '{0:N1}' -f $v } else { Format-Count $v } }
    $passText = { param($s) Format-PassRate $s.Statuses }
    $passDelta = {
        param($bs, $cs)
        # Checked first: a candidate that removes every expected skill leaves no scored runs.
        if ($bs.Checks -ne $cs.Checks) { return 'check differs' }
        if (-not $bs.Scored -or -not $cs.Scored) { return 'n/a' }
        $d = [Math]::Round(100 * ($cs.Pass / $cs.Scored - $bs.Pass / $bs.Scored))
        if ($d -eq 0) { '=' } else { '{0:+0;-0} pp' -f $d }
    }
    $repText = { param($bs, $cs) if ($null -eq $bs.Repeats -and $null -eq $cs.Repeats) { 'n/a' } else { "$($bs.Repeats ?? '-') → $($cs.Repeats ?? '-')" } }
    $ansText = { param($s) if ($s.AnswerScored) { "$($s.AnswerPass)/$($s.AnswerScored)" } else { 'n/a' } }
    $ansDelta = {
        param($bs, $cs)
        if (-not $bs.AnswerScored -or -not $cs.AnswerScored) { return 'n/a' }
        $d = [Math]::Round(100 * ($cs.AnswerPass / $cs.AnswerScored - $bs.AnswerPass / $bs.AnswerScored))
        if ($d -eq 0) { '=' } else { '{0:+0;-0} pp' -f $d }
    }
    $row = {
        param($label, $bs, $cs)
        "| $label | $(& $passText $bs) → $(& $passText $cs) | $(& $passDelta $bs $cs) | " +
        "$(& $num $bs.Ctx) → $(& $num $cs.Ctx) | $(& $ratio $bs.Ctx $cs.Ctx) | " +
        "$(& $num $bs.Input) → $(& $num $cs.Input) | $(& $ratio $bs.Input $cs.Input) | " +
        "$(& $num $bs.Credits -Credits) → $(& $num $cs.Credits -Credits) | $(& $ratio $bs.Credits $cs.Credits) | $(& $repText $bs $cs) | " +
        "$(& $ansText $bs) → $(& $ansText $cs) | $(& $ansDelta $bs $cs) | " +
        "$(if ($bs.AnswerScored -or $cs.AnswerScored) { "$($bs.AnswerBlocked) → $($cs.AnswerBlocked)" } else { 'n/a' }) | " +
        "$(& $num $bs.RefTokens) → $(& $num $cs.RefTokens) | $(& $ratio $bs.RefTokens $cs.RefTokens) |"
    }
    $source = {
        param($dirs, $runs)
        $runs = @($runs | Where-Object { $_ })
        $agents = @($runs | ForEach-Object { $_.Agent } | Where-Object { $_ } | Select-Object -Unique)
        $parents = @($dirs | ForEach-Object { Split-Path $_ -Parent } | Select-Object -Unique)
        $names = if ($parents.Count -eq 1) { "$(($dirs | ForEach-Object { Split-Path $_ -Leaf }) -join ', ') in $($parents[0])" } else { $dirs -join ', ' }
        "$names ($($runs.Count) runs$(if ($agents) { "; agent $($agents -join ', ')" }))"
    }
    $header = '| Routing pass (base → cand) | Δ routing pass | Skill context/run (~tokens) | Δ | Input/run | Δ | AI credits/run | Δ | Repeated deliveries | Answer (base → cand) | Δ answer | Answer blocked | Reference reads/run (~tokens) | Δ |'
    $rule = '|---|---|---|---|---|---|---|---|---|---|---|---|---|---|'

    $md = [System.Collections.Generic.List[string]]::new()
    $md.Add('# Benchmark comparison')
    $md.Add('')
    $md.Add("- **Baseline**: $(& $source $Baseline $b)")
    $md.Add("- **Candidate**: $(& $source $Candidate $c)")
    $md.Add("- **Compared cells**: $($shared.Count) (model, scenario, configuration) present on both sides; " +
        "$(@($bCells.Keys | Where-Object { -not $cCells.ContainsKey($_) }).Count) baseline-only and " +
        "$(@($cCells.Keys | Where-Object { -not $bCells.ContainsKey($_) }).Count) candidate-only cells skipped")
    $md.Add('')
    $md.Add('Pass/fail is re-evaluated against the current scenario expectations, so both sides use the same rules. Runs of')
    $md.Add('scenarios that no longer exist are excluded as `scenario_removed`, and runs recorded with a different prompt as')
    $md.Add('`prompt_changed`.')
    $md.Add('Routing pass rates score `pass`, `partial`, and `fail`; other runs (`n/a`, timeouts, errors) are listed as excluded. A')
    $md.Add('cell shows `check differs` when what its expectation checks differs between the sides (the installed primary,')
    $md.Add('acceptable, and forbidden capabilities, or for skill-name expectations the installed expected and forbidden')
    $md.Add('skills), for example when a candidate adds or removes an expected capability. Such cells, and cells with no')
    $md.Add('scored runs on a side, are not pooled into the per-model pass rate. Means cover completed runs; timeouts and')
    $md.Add('harness errors are left out.')
    $md.Add('Skill context is characters / 4. Repeated deliveries are only measured by runs recorded with this version of')
    $md.Add('the harness.')
    $md.Add('Routing pass means the expected skill loaded. Answer is whether the final response names the answer signals,')
    $md.Add('scored from the response or, for runs recorded without it, from the recorded winapp commands.')
    $md.Add('Answer blocked counts runs that tried the right winapp command in a denied shell call but did not name it')
    $md.Add('in the response; they are scored as not answered.')

    if (-not $shared) {
        $md.Add('')
        $md.Add('No cells are present on both sides.')
        return ($md -join "`n")
    }

    $pooled = {
        param($label, $keys)
        $bs = Get-ComparisonStats @($keys | ForEach-Object { $bCells[$_] })
        $cs = Get-ComparisonStats @($keys | ForEach-Object { $cCells[$_] })
        # Pooled pass only over cells that are applicable, and check the same thing, on both sides.
        $both = @($keys | Where-Object {
                $x = Get-ComparisonStats $bCells[$_]
                $y = Get-ComparisonStats $cCells[$_]
                $x.Scored -and $y.Scored -and $x.Checks -eq $y.Checks
            })
        $bp = Get-ComparisonStats @($both | ForEach-Object { $bCells[$_] })
        $cp = Get-ComparisonStats @($both | ForEach-Object { $cCells[$_] })
        foreach ($k in 'Statuses', 'Pass', 'Partial', 'Scored', 'NA', 'Checks') { $bs.$k = $bp.$k; $cs.$k = $cp.$k }
        # Answers do not depend on which skills are installed, so they pool over every cell.
        $notPooled = $keys.Count - $both.Count
        & $row "$label | $($keys.Count)$(if ($notPooled) { " ($notPooled not pooled)" })" $bs $cs
    }
    # The no-plugin control and prompts that name the command are not routing results.
    $plugged = @($shared | Where-Object { $bCells[$_][0].Configuration -ne 'none' })
    $routing = @($plugged | Where-Object { $bCells[$_][0].Cohort -ne 'explicit-command' })

    $md.Add('')
    $md.Add('## By model')
    $md.Add('')
    $md.Add('Leaves out the `none` control and explicit-command scenarios.')
    $md.Add('')
    $md.Add("| Model | Cells $header")
    $md.Add("|---|---$rule")
    foreach ($m in ($routing | ForEach-Object { $bCells[$_][0].Model } | Select-Object -Unique | Sort-Object)) {
        $md.Add((& $pooled $m @($routing | Where-Object { $bCells[$_][0].Model -eq $m })))
    }

    $routeRuns = { param($cells) @($routing | ForEach-Object { $cells[$_] }) }
    if (@(& $routeRuns $bCells) + @(& $routeRuns $cCells) | Where-Object { $_.Answer -in 'pass', 'partial', 'fail', 'blocked' }) {
        $md.Add('')
        $md.Add('## Routing vs answer')
        $md.Add('')
        $md.Add('Runs where both routing and answer were scored, over the cells in **By model**.')
        $md.Add('')
        $md.Add('| Model | Side | Runs | Routed + answered | Routed + blocked | Routed only | Answered only | Blocked only | Neither |')
        $md.Add('|---|---|---|---|---|---|---|---|---|')
        foreach ($m in ($routing | ForEach-Object { $bCells[$_][0].Model } | Select-Object -Unique | Sort-Object)) {
            $keys = @($routing | Where-Object { $bCells[$_][0].Model -eq $m })
            foreach ($side in @(@('baseline', $bCells), @('candidate', $cCells))) {
                $mx = Get-RoutingAnswerMatrix @($keys | ForEach-Object { $side[1][$_] })
                $md.Add("| $m | $($side[0]) | $($mx.Total) | $($mx.RoutedAnswered) | $($mx.RoutedBlocked) | $($mx.RoutedOnly) | $($mx.AnsweredOnly) | $($mx.BlockedOnly) | $($mx.Neither) |")
            }
        }
    }

    $groups = @($plugged | Group-Object { "$($bCells[$_][0].Set) | $($bCells[$_][0].Cohort)" } | Sort-Object Name)
    if ($groups.Count -gt 1 -or ($groups -and $groups[0].Name -ne ' | ')) {
        $md.Add('')
        $md.Add('## By set and cohort')
        $md.Add('')
        $md.Add("| Set | Cohort | Cells $header")
        $md.Add("|---|---|---$rule")
        foreach ($g in $groups) { $md.Add((& $pooled $g.Name @($g.Group))) }
    }

    $capKeys = @(foreach ($k in $plugged) { foreach ($cap in $bCells[$k][0].PrimaryCapabilities) { [pscustomobject]@{ Cap = $cap; Key = $k } } })
    if ($capKeys) {
        $md.Add('')
        $md.Add('## By primary capability')
        $md.Add('')
        $md.Add("| Capability | Cells $header")
        $md.Add("|---|---$rule")
        foreach ($g in ($capKeys | Group-Object Cap | Sort-Object Name)) { $md.Add((& $pooled $g.Name @($g.Group | ForEach-Object Key | Select-Object -Unique))) }
    }

    $md.Add('')
    $md.Add('## By cell')
    $md.Add('')
    $md.Add("| Model | Scenario | Configuration $header")
    $md.Add("|---|---|---$rule")
    foreach ($k in $shared) {
        $r0 = $bCells[$k][0]
        $md.Add((& $row "$($r0.Model) | $($r0.Scenario) | $($r0.Configuration)" (Get-ComparisonStats $bCells[$k]) (Get-ComparisonStats $cCells[$k])))
    }
    return ($md -join "`n")
}

Export-ModuleMember -Function Get-ScenarioDefinitions, Read-ScenarioRubric, Get-PluginSkillNames, Get-PluginSkillFiles, Get-ConfigurationPlugins, New-ChildEnvironment,
Invoke-LoggedProcess, Get-FileTail, Read-SessionEvents, Get-DirectorySnapshot, Compare-DirectorySnapshot, Test-Expectations,
Get-Median, Write-BenchmarkSummary, Invoke-Rescore, Split-ListArgument, Get-WinappCommands, Get-BareSkillName, Get-ComparisonReport,
Get-CreditSpend, Compare-PreflightSkills, Format-PassRate, Format-Count,
Get-ShortHash, Get-SkillSetHash, Read-CapabilityMap, Get-CapabilityMap, Set-CapabilityMap, Resolve-SkillCapabilities,
Test-CapabilityExpectations, Test-AnswerExpectations, Test-ScenarioExpectations, Add-EvaluationFields, Get-StatusStats,
Get-RoutingAnswerMatrix, Get-DeniedWinappCommands, Merge-RetriedRuns
