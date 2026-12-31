#Requires -Version 7.4
<#
  Dev Box helpers for benchmark boxes: which Dev Box this machine is, its stop/hibernate schedule, skipping
  that schedule while a run is active, and how this machine compares with runner-profile.json.
  Every az call goes through -Invoker, so tests replace Azure CLI with canned JSON (tests\DevBox.Tests.ps1).
#>
Set-StrictMode -Version Latest

$script:ApiVersion = '2025-02-01'
$script:DevCenterResource = 'https://devcenter.azure.com'
$script:MaxDelay = [TimeSpan]::FromHours(8)
$script:DefaultStateDir = 'C:\winapp-bench'
$script:DefaultProfilePath = Join-Path $PSScriptRoot '..\..\runner-profile.json'
$script:IdentityCacheMaxAge = [TimeSpan]::FromHours(6)

# Default invoker: runs az with JSON output. Returns stdout text; throws with az's error text on a non-zero exit.
$script:AzInvoker = {
    param([string[]]$AzArgs)
    $ErrorActionPreference = 'Continue'
    $PSNativeCommandUseErrorActionPreference = $false
    # Never wait for input: no offer to install a missing extension, and stdin is closed for any other prompt.
    $previous = $env:AZURE_EXTENSION_USE_DYNAMIC_INSTALL
    $env:AZURE_EXTENSION_USE_DYNAMIC_INSTALL = 'no'
    try { $lines = '' | & az @AzArgs --only-show-errors --output json 2>&1 }
    finally { $env:AZURE_EXTENSION_USE_DYNAMIC_INSTALL = $previous }
    $code = $LASTEXITCODE
    $err = @($lines | Where-Object { $_ -is [System.Management.Automation.ErrorRecord] }) -join "`n"
    $out = @($lines | Where-Object { $_ -isnot [System.Management.Automation.ErrorRecord] }) -join "`n"
    if ($code -ne 0) { throw "az $(@($AzArgs | Select-Object -First 4) -join ' ') failed (exit $code): $($err.Trim())" }
    return $out
}

function Get-Prop {
    # Safe nested property read under StrictMode: Get-Prop $o 'devBox.endpoint' returns $null when any part is missing.
    param($Object, [Parameter(Mandatory)][string]$Path)
    $current = $Object
    foreach ($part in $Path.Split('.')) {
        if ($null -eq $current) { return $null }
        if ($current -is [System.Collections.IDictionary]) {
            if (-not $current.Contains($part)) { return $null }
            $current = $current[$part]
            continue
        }
        $prop = $current.PSObject.Properties[$part]
        if (-not $prop) { return $null }
        $current = $prop.Value
    }
    return $current
}

function ConvertTo-UtcDate {
    # az JSON dates arrive as strings or (after ConvertFrom-Json) as local or UTC DateTimes; normalize to UTC.
    param($Value)
    if ($null -eq $Value -or ($Value -is [string] -and [string]::IsNullOrWhiteSpace($Value))) { return $null }
    if ($Value -is [DateTimeOffset]) { return $Value.UtcDateTime }
    if ($Value -is [datetime]) {
        switch ($Value.Kind) {
            'Utc' { return $Value }
            'Local' { return $Value.ToUniversalTime() }
            default { return [datetime]::SpecifyKind($Value, 'Utc') }
        }
    }
    $styles = [System.Globalization.DateTimeStyles]::AssumeUniversal -bor [System.Globalization.DateTimeStyles]::AdjustToUniversal
    return [DateTimeOffset]::Parse([string]$Value, [System.Globalization.CultureInfo]::InvariantCulture, $styles).UtcDateTime
}

function Format-Utc {
    param([Nullable[datetime]]$Value)
    if ($null -eq $Value) { return 'unknown time' }
    return $Value.ToString('yyyy-MM-dd HH:mm', [System.Globalization.CultureInfo]::InvariantCulture) + ' UTC'
}

function Invoke-AzJson {
    param([Parameter(Mandatory)][string[]]$AzArgs, [scriptblock]$Invoker)
    if (-not $Invoker) { $Invoker = $script:AzInvoker }
    $text = (@(& $Invoker $AzArgs) -join "`n")
    if ([string]::IsNullOrWhiteSpace($text)) { return $null }
    return ConvertFrom-Json -InputObject $text -Depth 20
}

function Get-ItemList {
    # REST list responses wrap items in { value: [...] } and az graph in { data: [...] }; az usually returns the bare array.
    param($Result)
    if ($null -eq $Result) { return @() }
    $data = Get-Prop $Result 'data'
    if ($null -ne $data -and $Result -isnot [array]) { return @($data) }
    $value = Get-Prop $Result 'value'
    if ($null -ne $value -and $Result -isnot [array]) { return @($value) }
    return @($Result)
}

function Get-RunnerProfile {
    param([string]$Path = $script:DefaultProfilePath)
    if (-not (Test-Path -LiteralPath $Path)) { throw "runner-profile.json not found at $Path." }
    return Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -Depth 20
}

function Get-DevCenterTarget {
    param($Identity)
    $endpoint = Get-Prop $Identity 'endpoint'
    $devCenter = Get-Prop $Identity 'devCenter'
    if ($endpoint) { return @('--endpoint', $endpoint) }
    if ($devCenter) { return @('--dev-center', $devCenter) }
    return @()
}

function Get-DevBoxRestBase {
    param($Identity)
    $endpoint = Get-Prop $Identity 'endpoint'
    if (-not $endpoint) { return $null }
    return '{0}/projects/{1}/users/me/devboxes/{2}' -f $endpoint.TrimEnd('/'), $Identity.project, $Identity.name
}

function ConvertTo-DevBoxIdentity {
    param([Parameter(Mandatory)]$Record, $RunnerProfile, [string]$MatchedBy)
    $endpoint = Get-Prop $RunnerProfile 'devBox.endpoint'
    $uri = [string](Get-Prop $Record 'uri')
    if (-not $endpoint -and $uri -match '^(https://[^/]+)/') { $endpoint = $Matches[1] + '/' }
    return [pscustomobject][ordered]@{
        name               = Get-Prop $Record 'name'
        project            = Get-Prop $Record 'projectName'
        pool               = Get-Prop $Record 'poolName'
        location           = Get-Prop $Record 'location'
        hibernateSupport   = Get-Prop $Record 'hibernateSupport'
        powerState         = Get-Prop $Record 'powerState'
        localAdministrator = Get-Prop $Record 'localAdministrator'
        image              = [pscustomobject][ordered]@{
            name          = Get-Prop $Record 'imageReference.name'
            version       = Get-Prop $Record 'imageReference.version'
            osBuildNumber = Get-Prop $Record 'imageReference.osBuildNumber'
        }
        hardwareProfile    = Get-Prop $Record 'hardwareProfile'
        endpoint           = $endpoint
        devCenter          = Get-Prop $RunnerProfile 'devBox.devCenter'
        matchedBy          = $MatchedBy
    }
}

function Read-SavedDevBoxName {
    param([string]$StateDir)
    $path = Join-Path $StateDir 'box.json'
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    try { return Get-Prop (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json) 'devBox.name' } catch { return $null }
}

$script:DefaultPicker = {
    param([object[]]$Records)
    Write-Host 'Several Dev Boxes belong to you. Which one is this machine?'
    for ($i = 0; $i -lt $Records.Count; $i++) {
        Write-Host ('  {0}. {1} (pool {2}, {3})' -f ($i + 1), $Records[$i].name, (Get-Prop $Records[$i] 'poolName'), (Get-Prop $Records[$i] 'location'))
    }
    $answer = Read-Host 'Enter the number'
    $n = 0
    if ([int]::TryParse($answer, [ref]$n) -and $n -ge 1 -and $n -le $Records.Count) { return $Records[$n - 1] }
    return $null
}

function Find-DevCenterEndpoint {
    # The dev center endpoint of a Dev Box project, read from the project resource (properties.devCenterUri) through
    # Azure Resource Graph, so nobody has to look it up by hand. $null when it can't be read.
    param([Parameter(Mandatory)][string]$Project, [scriptblock]$Invoker)
    try {
        $q = "resources | where type =~ 'microsoft.devcenter/projects' and name =~ '$($Project.Replace("'", "''"))' | project uri = tostring(properties.devCenterUri)"
        $r = Invoke-AzJson -AzArgs @('graph', 'query', '-q', $q, '--first', '5') -Invoker $Invoker
        $uris = @(Get-ItemList $r | ForEach-Object { Get-Prop $_ 'uri' } | Where-Object { $_ } | Select-Object -Unique)
        if ($uris.Count -eq 1) { return $uris[0] }
    } catch { Write-Verbose "Resource Graph lookup failed: $($_.Exception.Message)" }
    return $null
}

function Get-DevBoxIdentity {
    <#
      Finds this machine's Dev Box record. Order: -Name, a record named like this computer, the name saved in
      box.json, the only record, then (with -AllowPrompt) the person picks one. Returns $null when it can't tell;
      the reason goes to -FailureReason and a warning.
    #>
    [CmdletBinding()]
    param(
        [Alias('Profile')]$RunnerProfile,
        [string]$Name,
        [string]$ComputerName = $env:COMPUTERNAME,
        [string]$StateDir = $script:DefaultStateDir,
        [switch]$AllowPrompt,
        [scriptblock]$Picker = $script:DefaultPicker,
        [scriptblock]$Invoker,
        [ref]$FailureReason
    )
    $fail = {
        param([string]$Reason)
        if ($FailureReason) { $FailureReason.Value = $Reason }
        Write-Warning $Reason
    }
    if (-not $Invoker -and -not (Get-Command az -ErrorAction SilentlyContinue)) { & $fail 'Azure CLI (az) is not installed.'; return $null }
    if (-not $RunnerProfile) {
        try { $RunnerProfile = Get-RunnerProfile } catch { & $fail $_.Exception.Message; return $null }
    }
    # The built-in picker asks on the console, so it only runs when a person can answer.
    $canPrompt = $AllowPrompt -and ($PSBoundParameters.ContainsKey('Picker') -or
        ([Environment]::UserInteractive -and -not [Console]::IsInputRedirected))
    $project = Get-Prop $RunnerProfile 'devBox.project'
    $target = [pscustomobject]@{ endpoint = Get-Prop $RunnerProfile 'devBox.endpoint'; devCenter = Get-Prop $RunnerProfile 'devBox.devCenter' }
    if (-not $target.endpoint -and -not $target.devCenter -and $project) { $target.endpoint = Find-DevCenterEndpoint -Project $project -Invoker $Invoker }
    if (-not $target.endpoint -and -not $target.devCenter) {
        & $fail "Don't know this project's dev center. Set devBox.devCenter (its name, shown in the Dev Box portal) or devBox.endpoint in runner-profile.json."
        return $null
    }
    $azArgs = @('devcenter', 'dev', 'dev-box', 'list') + (Get-DevCenterTarget $target)
    # 'me' is the signed-in user. Without --user-id, list tries to list every box the caller can see in the dev center.
    if ($project) { $azArgs += @('--project', $project) }
    $azArgs += @('--user-id', 'me')
    try { $records = @(Get-ItemList (Invoke-AzJson -AzArgs $azArgs -Invoker $Invoker)) }
    catch { & $fail "Could not list your Dev Boxes: $($_.Exception.Message)"; return $null }
    if ($records.Count -eq 0) {
        & $fail "No Dev Boxes found for the signed-in account$(if ($project) { " in project $project" })."
        return $null
    }

    $pick = $null; $matchedBy = $null
    if ($Name) {
        $pick = @($records | Where-Object { $null -ne $_ -and (Get-Prop $_ 'name') -eq $Name }) | Select-Object -First 1
        if (-not $pick) { & $fail "No Dev Box named $Name. Found: $(($records.name) -join ', ')."; return $null }
        $matchedBy = 'name'
    }
    if (-not $pick -and $ComputerName) {
        $pick = @($records | Where-Object { $null -ne $_ -and (Get-Prop $_ 'name') -eq $ComputerName }) | Select-Object -First 1
        if ($pick) { $matchedBy = 'computer name' }
    }
    if (-not $pick) {
        $saved = Read-SavedDevBoxName -StateDir $StateDir
        if ($saved) {
            $pick = @($records | Where-Object { $null -ne $_ -and (Get-Prop $_ 'name') -eq $saved }) | Select-Object -First 1
            if ($pick) { $matchedBy = 'box.json' }
        }
    }
    if (-not $pick -and $records.Count -eq 1) { $pick = $records[0]; $matchedBy = 'only Dev Box' }
    if (-not $pick -and $canPrompt) {
        $pick = & $Picker $records
        if ($pick) { $matchedBy = 'picked' }
    }
    if (-not $pick) {
        & $fail "Found $($records.Count) Dev Boxes ($(($records.name) -join ', ')) and none is named like this computer. Run setup-runner.ps1 on this box to pick one."
        return $null
    }
    $identity = ConvertTo-DevBoxIdentity -Record $pick -RunnerProfile $RunnerProfile -MatchedBy $matchedBy
    if (-not $identity.endpoint -and $target.endpoint) { $identity.endpoint = $target.endpoint }
    if (-not $identity.devCenter -and $target.devCenter) { $identity.devCenter = $target.devCenter }
    return $identity
}

function ConvertTo-DevBoxAction {
    param([Parameter(Mandatory)]$Item)
    $scheduled = ConvertTo-UtcDate (Get-Prop $Item 'next.scheduledTime')
    $suspended = ConvertTo-UtcDate (Get-Prop $Item 'suspendedUntil')
    $effective = $scheduled
    if ($scheduled -and $suspended -and $suspended -gt $scheduled) { $effective = $suspended }
    $sourceId = [string](Get-Prop $Item 'sourceId')
    $sourceType = Get-Prop $Item 'sourceType'
    if (-not $sourceType) {
        $sourceType = if ($sourceId -match '/schedules/') { 'Schedule' } elseif ([string](Get-Prop $Item 'name') -like 'idle-*') { 'Idle' } else { 'Unknown' }
    }
    return [pscustomobject][ordered]@{
        name           = Get-Prop $Item 'name'
        actionType     = Get-Prop $Item 'actionType'
        sourceType     = $sourceType
        sourceId       = $sourceId
        scheduledTime  = $scheduled
        suspendedUntil = $suspended
        # When the action will actually run: a skip or delay moves it to suspendedUntil.
        effectiveTime  = $effective
    }
}

function Get-DevBoxActions {
    param([Parameter(Mandatory)]$Identity, [scriptblock]$Invoker)
    $errors = [System.Collections.Generic.List[string]]::new()
    $raw = $null; $ok = $false
    try {
        $azArgs = @('devcenter', 'dev', 'dev-box', 'list-action') + (Get-DevCenterTarget $Identity) +
            @('--project', $Identity.project, '--name', $Identity.name, '--user-id', 'me')
        $raw = Invoke-AzJson -AzArgs $azArgs -Invoker $Invoker; $ok = $true
    } catch { $errors.Add($_.Exception.Message) }
    $base = Get-DevBoxRestBase $Identity
    if (-not $ok -and $base) {
        try {
            $raw = Invoke-AzJson -Invoker $Invoker -AzArgs @('rest', '--method', 'get', '--url', "$base/actions",
                '--url-parameters', "api-version=$script:ApiVersion", '--resource', $script:DevCenterResource)
            $ok = $true
        } catch { $errors.Add($_.Exception.Message) }
    }
    if (-not $ok) { throw "Could not read the Dev Box schedule for $($Identity.name): $($errors -join ' | ')" }
    return @(Get-ItemList $raw | ForEach-Object { ConvertTo-DevBoxAction $_ })
}

function Invoke-DevBoxKeep {
    <#
      Keeps the Dev Box running until -Until: every stop/hibernate action that would run before then is skipped
      (az, then REST), or, if skipping fails, delayed by up to 8 hours past its scheduled time.
      Returns { results = one entry per action; failures = plain sentences }.
    #>
    param(
        [Parameter(Mandatory)]$Identity,
        [Parameter(Mandatory)][datetime]$Until,
        [object[]]$Actions,
        [scriptblock]$Invoker
    )
    $untilUtc = ConvertTo-UtcDate $Until
    $results = [System.Collections.Generic.List[object]]::new()
    $failures = [System.Collections.Generic.List[string]]::new()
    if (-not $PSBoundParameters.ContainsKey('Actions')) {
        try { $Actions = Get-DevBoxActions -Identity $Identity -Invoker $Invoker }
        catch {
            $failures.Add($_.Exception.Message)
            return [pscustomobject]@{ results = @(); failures = @($failures) }
        }
    }
    # A box with nothing scheduled lists no actions; a function returning an empty list gives $null, never an item.
    $Actions = @($Actions | Where-Object { $null -ne $_ -and $null -ne (Get-Prop $_ 'name') })
    $target = Get-DevCenterTarget $Identity
    $base = Get-DevBoxRestBase $Identity
    foreach ($action in $Actions) {
        $entry = [ordered]@{ name = $action.name; scheduledTime = $action.effectiveTime; status = 'not-needed'; method = $null; newTime = $null; error = $null }
        if ($null -eq $action.effectiveTime -or $action.effectiveTime -ge $untilUtc) { $results.Add([pscustomobject]$entry); continue }

        $tried = [System.Collections.Generic.List[string]]::new()
        $attempts = [System.Collections.Generic.List[object]]::new()
        $common = @('--project', $Identity.project, '--name', $Identity.name, '--user-id', 'me', '--action-name', $action.name)
        $attempts.Add(@{ status = 'skipped'; method = 'az skip-action'; args = @('devcenter', 'dev', 'dev-box', 'skip-action') + $target + $common })
        if ($base) {
            $attempts.Add(@{ status = 'skipped'; method = 'REST skip'; args = @('rest', '--method', 'post', '--url', "$base/actions/$($action.name):skip",
                        '--url-parameters', "api-version=$script:ApiVersion", '--resource', $script:DevCenterResource) })
        }
        $delayBase = if ($action.scheduledTime) { $action.scheduledTime } else { $action.effectiveTime }
        $delayTo = $delayBase + $script:MaxDelay
        if ($delayTo -gt $untilUtc) { $delayTo = $untilUtc }
        if ($delayTo -gt $action.effectiveTime) {
            $span = $delayTo - $delayBase
            $minutes = [int][math]::Ceiling($span.TotalMinutes)
            $delayText = '{0:00}:{1:00}' -f [math]::Floor($minutes / 60), ($minutes % 60)
            $untilText = $delayTo.ToString('yyyy-MM-ddTHH:mm:ssZ', [System.Globalization.CultureInfo]::InvariantCulture)
            $attempts.Add(@{ status = 'delayed'; method = 'az delay-action'; newTime = $delayTo; args = @('devcenter', 'dev', 'dev-box', 'delay-action') + $target + $common + @('--delay-time', $delayText) })
            if ($base) {
                $attempts.Add(@{ status = 'delayed'; method = 'REST delay'; newTime = $delayTo; args = @('rest', '--method', 'post', '--url', "$base/actions/$($action.name):delay",
                            '--url-parameters', "api-version=$script:ApiVersion", "until=$untilText", '--resource', $script:DevCenterResource) })
            }
        } else {
            $tried.Add('delay: already delayed as far as allowed (8 hours past the scheduled time)')
        }

        foreach ($attempt in $attempts) {
            try {
                $response = Invoke-AzJson -AzArgs $attempt.args -Invoker $Invoker
                $entry.status = $attempt.status
                $entry.method = $attempt.method
                $entry.newTime = if ($attempt.status -eq 'delayed') { $attempt.newTime } else { ConvertTo-UtcDate (Get-Prop $response 'suspendedUntil') }
                break
            } catch { $tried.Add("$($attempt.method): $($_.Exception.Message)") }
        }
        if ($entry.status -eq 'not-needed') {
            $entry.status = 'failed'
            $entry.error = $tried -join ' | '
            $failures.Add("Could not skip or delay $($action.name) ($($action.actionType)) at $(Format-Utc $action.effectiveTime): $($entry.error)")
        }
        $results.Add([pscustomobject]$entry)
    }
    return [pscustomobject]@{ results = @($results); failures = @($failures) }
}

function Test-RunFitsSchedule {
    <#
      Preflight: does a run that should finish at -ExpectedFinish end before the Dev Box is stopped or hibernated?
      Fits when no action will run before then (skipped or delayed actions count from their new time).
    #>
    param(
        [Parameter(Mandatory)]$Identity,
        [Parameter(Mandatory)][datetime]$ExpectedFinish,
        [object[]]$Actions,
        [scriptblock]$Invoker
    )
    $finish = ConvertTo-UtcDate $ExpectedFinish
    if (-not $PSBoundParameters.ContainsKey('Actions')) {
        try { $Actions = Get-DevBoxActions -Identity $Identity -Invoker $Invoker }
        catch {
            return [pscustomobject]@{ fits = $false; nextAction = $null
                message = "$($_.Exception.Message). Sign in with 'az login' and check devBox.endpoint or devBox.devCenter in runner-profile.json." }
        }
    }
    $Actions = @($Actions | Where-Object { $null -ne $_ -and $null -ne (Get-Prop $_ 'name') })
    $timed = @($Actions | Where-Object { $null -ne (Get-Prop $_ 'effectiveTime') } | Sort-Object effectiveTime)
    $next = $timed | Select-Object -First 1
    $blocking = @($timed | Where-Object { $_.effectiveTime -lt $finish })
    $notes = @()
    if (@($Actions | Where-Object { $_.name -like 'idle-*' -or $_.sourceType -eq 'Idle' }).Count -gt 0) {
        $notes += 'The pool also hibernates the box after Remote Desktop disconnects; that action has no fixed time and keeper.ps1 cannot skip it ahead.'
    }
    if ($blocking.Count -eq 0) {
        $msg = "No Dev Box stop or hibernate is scheduled before the run should finish ($(Format-Utc $finish))."
        if ($next) { $msg += " The next one is $($next.name) at $(Format-Utc $next.effectiveTime)." }
        return [pscustomobject]@{ fits = $true; nextAction = $next; message = (@($msg) + $notes) -join ' ' }
    }
    $first = $blocking[0]
    $verb = switch ($first.actionType) { 'Stop' { 'stop' } 'Hibernate' { 'hibernate' } default { 'stop or hibernate' } }
    $msg = "The Dev Box will $verb at $(Format-Utc $first.effectiveTime) ($($first.name)), before the run should finish at $(Format-Utc $finish). " +
        "keeper.ps1 skips it while a run is active; to skip it now, run benchmarks\runner\keeper.ps1 or choose Skip in the Dev Box portal."
    return [pscustomobject]@{ fits = $false; nextAction = $first; message = (@($msg) + $notes) -join ' ' }
}

function Test-AzSignedIn {
    # Asks for a Dev Center token, which fails when the sign-in expired (az account show would still succeed).
    # -RetrySeconds tries once more after a pause, so one failed request (for example while Azure CLI is being upgraded)
    # isn't taken for an expired sign-in. -ErrorText receives az's last error, with anything token-shaped removed.
    param([scriptblock]$Invoker, [int]$RetrySeconds = 0, [ref]$ErrorText)
    foreach ($attempt in 1, 2) {
        try {
            $null = Invoke-AzJson -Invoker $Invoker -AzArgs @('account', 'get-access-token', '--resource', $script:DevCenterResource, '--query', 'expiresOn')
            if ($ErrorText) { $ErrorText.Value = $null }
            return $true
        } catch {
            if ($ErrorText) { $ErrorText.Value = ("$($_.Exception.Message)" -replace '\beyJ[\w-]+\.[\w-]+\.[\w-]+', '<redacted>' -replace '\s+', ' ').Trim() }
            if ($attempt -eq 1 -and $RetrySeconds -gt 0) { Start-Sleep -Seconds $RetrySeconds } else { return $false }
        }
    }
}

function Save-DevBoxIdentityCache {
    param([Parameter(Mandatory)]$Identity, [string]$StateDir = $script:DefaultStateDir, [datetime]$Now = [datetime]::UtcNow)
    if (-not (Test-Path -LiteralPath $StateDir)) { New-Item -ItemType Directory -Path $StateDir -Force | Out-Null }
    [ordered]@{ cachedAt = (ConvertTo-UtcDate $Now).ToString('o'); identity = $Identity } |
        ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $StateDir 'devbox.json') -Encoding utf8
}

function Get-CachedDevBoxIdentity {
    # devbox.json if younger than 6 hours; otherwise ask Dev Box again, falling back to the old copy if that fails.
    param([string]$StateDir = $script:DefaultStateDir, $RunnerProfile, [scriptblock]$Invoker, [datetime]$Now = [datetime]::UtcNow, [switch]$NoCacheWrite)
    $path = Join-Path $StateDir 'devbox.json'
    $cached = $null; $age = [TimeSpan]::MaxValue
    if (Test-Path -LiteralPath $path) {
        try {
            $cached = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -Depth 10
            $age = (ConvertTo-UtcDate $Now) - (ConvertTo-UtcDate $cached.cachedAt)
        } catch { $cached = $null }
    }
    if ($cached -and $age -lt $script:IdentityCacheMaxAge) { return $cached.identity }
    $reason = $null
    $fresh = $null
    try {
        if (-not $RunnerProfile) { $RunnerProfile = Get-RunnerProfile }
        $fresh = Get-DevBoxIdentity -RunnerProfile $RunnerProfile -StateDir $StateDir -Invoker $Invoker -FailureReason ([ref]$reason) -WarningAction SilentlyContinue
    } catch { $fresh = $null }
    if ($fresh -and $NoCacheWrite) { return $fresh }
    if ($fresh) {
        try { Save-DevBoxIdentityCache -Identity $fresh -StateDir $StateDir -Now $Now } catch { Write-Verbose "Could not cache the Dev Box identity: $_" }
        return $fresh
    }
    if ($cached) { return $cached.identity }
    return $null
}

function Get-LocalHardware {
    $cpu = (Get-CimInstance -ClassName Win32_Processor | Select-Object -First 1).Name
    $memory = (Get-CimInstance -ClassName Win32_ComputerSystem).TotalPhysicalMemory
    $cv = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $ubr = if ($cv.PSObject.Properties['UBR']) { $cv.UBR } else { 0 }
    return [pscustomobject]@{
        cpu      = if ($cpu) { $cpu.Trim() } else { $null }
        cores    = [Environment]::ProcessorCount
        memoryGb = [math]::Round($memory / 1GB, 1)
        osBuild  = "$($cv.CurrentBuild).$ubr"
        arch     = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
    }
}

function Get-HyperVState {
    # The Microsoft-Hyper-V-All optional feature as Enabled, Disabled or Absent ($null when unreadable). Needs no elevation.
    try { $f = Get-CimInstance -ClassName Win32_OptionalFeature -Filter "Name='Microsoft-Hyper-V-All'" -ErrorAction Stop } catch { return $null }
    if (-not $f) { return 'Absent' }
    switch ([int]$f.InstallState) { 1 { 'Enabled' } 2 { 'Disabled' } 3 { 'Absent' } default { $null } }
}

function Get-ImdsCompute {
    <#
      This VM's region, size and image from the Azure Instance Metadata Service, which every Azure VM (Dev Boxes
      included) answers locally with no sign-in. $null when it doesn't answer (not an Azure VM).
    #>
    param([scriptblock]$Fetcher = { Invoke-RestMethod -Headers @{ Metadata = 'true' } -NoProxy -TimeoutSec 3 -Uri 'http://169.254.169.254/metadata/instance/compute?api-version=2021-02-01' })
    try { $r = & $Fetcher } catch { return $null }
    if (-not $r) { return $null }
    $ref = Get-Prop $r 'storageProfile.imageReference'
    $id = [string](Get-Prop $ref 'id')
    $name = $null; $version = $null; $group = $null
    if ($id -match '/images/([^/]+)(/versions/([^/]+))?') { $name = $Matches[1]; $version = $Matches[3] }
    if ($id -match '/resourceGroups/([^/]+)/') { $group = $Matches[1] }
    if (-not $name) { $name = @((Get-Prop $ref 'offer'), (Get-Prop $ref 'sku')) -join '/' -replace '^/|/$', '' }
    if (-not $version) { $version = Get-Prop $ref 'version' }
    return [pscustomobject][ordered]@{
        location = Get-Prop $r 'location'; vmSize = Get-Prop $r 'vmSize'
        image = ($name ? $name : $null); imageVersion = ($version ? $version : $null); imageResourceGroup = $group
    }
}

function Get-MachineDetails {
    <#
      What this machine is, for trial records and the profile check. Region, VM size and image come from the Azure
      Instance Metadata Service (no sign-in needed); the Dev Box project from -Identity or the cached identity
      (C:\winapp-bench\devbox.json), and $null when Dev Box can't be reached.
      Contains no host or user names.
    #>
    param($Identity, [string]$StateDir = $script:DefaultStateDir, [Alias('Profile')]$RunnerProfile, [scriptblock]$Invoker, [datetime]$Now = [datetime]::UtcNow, [switch]$NoCacheWrite,
        [scriptblock]$ImdsFetcher)
    $hw = Get-LocalHardware
    $imds = $ImdsFetcher ? (Get-ImdsCompute -Fetcher $ImdsFetcher) : (Get-ImdsCompute)
    if (-not $Identity) { $Identity = Get-CachedDevBoxIdentity -StateDir $StateDir -RunnerProfile $RunnerProfile -Invoker $Invoker -Now $Now -NoCacheWrite:$NoCacheWrite }
    return [pscustomobject][ordered]@{
        cpu          = $hw.cpu
        cores        = $hw.cores
        memoryGb     = $hw.memoryGb
        osBuild      = $hw.osBuild
        arch         = $hw.arch
        region       = $imds ? $imds.location : (Get-Prop $Identity 'location')
        vmSize       = $imds ? $imds.vmSize : $null
        project      = Get-Prop $Identity 'project'
        image        = ($imds -and $imds.image) ? $imds.image : (Get-Prop $Identity 'image.name')
        imageVersion = ($imds -and $imds.imageVersion) ? $imds.imageVersion : (Get-Prop $Identity 'image.version')
        hyperV       = Get-HyperVState
    }
}

function Compare-RunnerProfile {
    <#
      Compares a machine (Get-MachineDetails) with runner-profile.json. Each mismatch is a plain sentence.
      Profile values that are null or empty are not pinned yet: they go to notes, not mismatches.
    #>
    param([Parameter(Mandatory)][Alias('Profile')]$RunnerProfile, [Parameter(Mandatory)]$Machine)
    $mismatches = [System.Collections.Generic.List[string]]::new()
    $notes = [System.Collections.Generic.List[string]]::new()
    $isEmpty = { param($v) $null -eq $v -or ($v -is [string] -and [string]::IsNullOrWhiteSpace($v)) }
    $normRegion = { param($v) ([string]$v -replace '\s', '').ToLowerInvariant() }

    $checks = @(
        @{ label = 'Architecture'; want = Get-Prop $RunnerProfile 'arch'; have = Get-Prop $Machine 'arch'
            same = { param($a, $b) "$a" -eq "$b" }; say = { param($h, $w) "This box is $h; release runs need $w." }; unknown = 'architecture' }
        @{ label = 'Logical processors'; want = Get-Prop $RunnerProfile 'cores'; have = Get-Prop $Machine 'cores'
            same = { param($a, $b) [int]$a -eq [int]$b }; say = { param($h, $w) "This box has $h logical processors; release runs need $w." }; unknown = 'number of logical processors' }
        @{ label = 'Memory'; want = Get-Prop $RunnerProfile 'memoryGb'; have = Get-Prop $Machine 'memoryGb'
            same = { param($a, $b) [math]::Abs([double]$a - [double]$b) -le 2 }; say = { param($h, $w) "This box has $h GB of memory; release runs need $w GB (within 2 GB)." }; unknown = 'memory size' }
        @{ label = 'Region'; want = Get-Prop $RunnerProfile 'region'; have = Get-Prop $Machine 'region'
            same = { param($a, $b) (& $normRegion $a) -eq (& $normRegion $b) }; say = { param($h, $w) "This box is in $h; release runs need $w." }; unknown = 'region' }
        @{ label = 'Dev Box project'; want = Get-Prop $RunnerProfile 'devBox.project'; have = Get-Prop $Machine 'project'
            same = { param($a, $b) "$a" -eq "$b" }; say = { param($h, $w) "This box is in Dev Box project $h; release runs need $w." }; unknown = 'Dev Box project' }
        @{ label = 'VM size'; want = Get-Prop $RunnerProfile 'vmSize'; have = Get-Prop $Machine 'vmSize'
            same = { param($a, $b) "$a" -eq "$b" }; say = { param($h, $w) "This box is a $h; release runs need $w." }; unknown = 'VM size' }
        @{ label = 'Image name'; want = Get-Prop $RunnerProfile 'image.name'; have = Get-Prop $Machine 'image'
            same = { param($a, $b) "$a" -eq "$b" }; say = { param($h, $w) "This box uses image $h; release runs need $w." }; unknown = 'image name' }
        @{ label = 'Windows build'; want = Get-Prop $RunnerProfile 'pins.windowsBuild'; have = Get-Prop $Machine 'osBuild'
            same = { param($a, $b) "$a" -eq "$b" }; say = { param($h, $w) "This box runs Windows build $h; release runs need $w (every box must be on the same build)." }; unknown = 'Windows build' }
        @{ label = 'Hyper-V'; want = Get-Prop $RunnerProfile 'pins.hyperV'; have = Get-Prop $Machine 'hyperV'
            same = { param($a, $b) "$a" -eq "$b" }; say = { param($h, $w) "This box has Hyper-V $h; the other boxes have it $w, so release runs refuse it until it matches." }; unknown = 'Hyper-V state' }
    )
    foreach ($c in $checks) {
        if (& $isEmpty $c.want) { $notes.Add("$($c.label) is not pinned yet."); continue }
        if (& $isEmpty $c.have) { $mismatches.Add("Could not read this box's $($c.unknown); release runs need $($c.want)."); continue }
        if (-not (& $c.same $c.have $c.want)) { $mismatches.Add((& $c.say $c.have $c.want)) }
    }

    $allowed = Get-Prop $RunnerProfile 'image.allowedVersions'
    if ($null -eq $allowed) { $allowed = Get-Prop $RunnerProfile 'allowedImageVersions' }
    $allowed = @($allowed | Where-Object { -not (& $isEmpty $_) })
    $version = Get-Prop $Machine 'imageVersion'
    if ($allowed.Count -eq 0) { $notes.Add('Image version is not pinned yet.') }
    elseif (& $isEmpty $version) { $mismatches.Add("Could not read this box's image version; release runs allow $($allowed -join ', ').") }
    elseif ("$version" -notin @($allowed | ForEach-Object { "$_" })) {
        $mismatches.Add("This box uses image version $version; release runs allow only $($allowed -join ', ').")
    }
    return [pscustomobject]@{ matches = $mismatches.Count -eq 0; mismatches = @($mismatches); notes = @($notes) }
}

function Get-ActiveRun {
    <#
      The run named in C:\winapp-bench\active-run.json (written by run.ps1: runDir, pid, startedAt), or $null.
      stopped is true when the run directory holds stopped.json (a person stopped it on purpose); finished when it holds finished.json.
    #>
    param([string]$StateDir = $script:DefaultStateDir)
    $path = Join-Path $StateDir 'active-run.json'
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    try { $raw = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json } catch { Write-Warning "active-run.json is not valid JSON: $_"; return $null }
    $runDir = Get-Prop $raw 'runDir'
    if (-not $runDir) { return $null }
    $runPid = Get-Prop $raw 'pid'
    return [pscustomobject][ordered]@{
        runDir    = $runDir
        pid       = if ($null -ne $runPid) { [int]$runPid } else { $null }
        startedAt = ConvertTo-UtcDate (Get-Prop $raw 'startedAt')
        stopped   = Test-Path -LiteralPath (Join-Path $runDir 'stopped.json')
        finished  = Test-Path -LiteralPath (Join-Path $runDir 'finished.json')
        runId     = Get-Prop $raw 'runId'
    }
}

function Get-ManagedPolicyLimits {
    <#
      Read-only: the corporate policies that limit an unattended run on this box. The benchmark never changes them.
        idleLockMinutes     the screen locks after this many idle minutes (null: no idle lock found)
        idleLockSource      the policy value that sets it
        updatePauseBlocked  a policy stops anyone pausing Windows Update, so an update may restart the box mid-run
    #>
    param([scriptblock]$Reader = { param($Path, $Name) $i = Get-ItemProperty -LiteralPath $Path -Name $Name -ErrorAction SilentlyContinue; if ($null -eq $i) { $null } else { $i.$Name } })
    $locks = [System.Collections.Generic.List[object]]::new()
    $deviceLock = 'HKLM:\SOFTWARE\Microsoft\PolicyManager\current\device\DeviceLock'
    $v = & $Reader $deviceLock 'MaxInactivityTimeDeviceLock'
    if ($v -and [int]$v -gt 0) { $locks.Add(@{ minutes = [int]$v; source = "$deviceLock\MaxInactivityTimeDeviceLock (Intune)" }) }
    $system = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
    $v = & $Reader $system 'InactivityTimeoutSecs'
    if ($v -and [int]$v -gt 0) { $locks.Add(@{ minutes = [int][math]::Ceiling([int]$v / 60); source = "$system\InactivityTimeoutSecs" }) }
    foreach ($root in 'HKCU:\Software\Policies\Microsoft\Windows\Control Panel\Desktop', 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Control Panel\Desktop') {
        $secure = & $Reader $root 'ScreenSaverIsSecure'; $timeout = & $Reader $root 'ScreenSaveTimeOut'
        if ("$secure" -eq '1' -and $timeout -and [int]$timeout -gt 0) { $locks.Add(@{ minutes = [int][math]::Ceiling([int]$timeout / 60); source = "$root\ScreenSaverIsSecure (Group Policy)" }) }
    }
    $first = $locks | Sort-Object { $_.minutes } | Select-Object -First 1
    $pauseSource = $null
    foreach ($path in 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate', 'HKLM:\SOFTWARE\Microsoft\PolicyManager\current\device\Update') {
        $v = & $Reader $path 'SetDisablePauseUXAccess'
        if ($null -ne $v -and [int]$v -eq 1) { $pauseSource = "$path\SetDisablePauseUXAccess"; break }
    }
    return [pscustomobject][ordered]@{
        idleLockMinutes    = $first ? $first.minutes : $null
        idleLockSource     = $first ? $first.source : $null
        updatePauseBlocked = [bool]$pauseSource
        updatePauseSource  = $pauseSource
    }
}
function Test-SdkSatisfiesGlobalJson {
    # Whether an SDK version satisfies a global.json sdk section (version + rollForward), per the .NET SDK rules for
    # the common policies. latestFeature/latestPatch/feature/patch: same major.minor; feature band and patch as allowed.
    param([Parameter(Mandatory)][string]$Sdk, [Parameter(Mandatory)]$GlobalJsonSdk)
    $want = [string](Get-Prop $GlobalJsonSdk 'version'); $roll = [string](Get-Prop $GlobalJsonSdk 'rollForward')
    if (-not $roll) { $roll = 'latestPatch' }
    if ($Sdk -notmatch '^(\d+)\.(\d+)\.(\d)(\d{2})(-.*)?$') { return $false }; $h = $Matches
    if ($want -notmatch '^(\d+)\.(\d+)\.(\d)(\d{2})') { return $false }; $w = $Matches
    if ($h[5]) { return $false }   # previews never satisfy a released version here
    $hv = @([int]$h[1], [int]$h[2], [int]$h[3], [int]$h[4]); $wv = @([int]$w[1], [int]$w[2], [int]$w[3], [int]$w[4])
    switch ($roll) {
        'disable' { return ($hv -join '.') -eq ($wv -join '.') }
        { $_ -in 'patch', 'latestPatch' } { return $hv[0] -eq $wv[0] -and $hv[1] -eq $wv[1] -and $hv[2] -eq $wv[2] -and $hv[3] -ge $wv[3] }
        { $_ -in 'feature', 'latestFeature' } { return $hv[0] -eq $wv[0] -and $hv[1] -eq $wv[1] -and ($hv[2] -gt $wv[2] -or ($hv[2] -eq $wv[2] -and $hv[3] -ge $wv[3])) }
        { $_ -in 'minor', 'latestMinor' } { return $hv[0] -eq $wv[0] -and ($hv[1] -gt $wv[1] -or ($hv[1] -eq $wv[1] -and ($hv[2] * 100 + $hv[3]) -ge ($wv[2] * 100 + $wv[3]))) }
        default { return ($hv[0] * 1e6 + $hv[1] * 1e4 + $hv[2] * 100 + $hv[3]) -ge ($wv[0] * 1e6 + $wv[1] * 1e4 + $wv[2] * 100 + $wv[3]) }
    }
}

function Get-BenchDotnet {
    <#
      The benchmark's own .NET install (default C:\winapp-bench\dotnet): only the SDKs runner-profile.json pins, so
      agents' `dotnet new` and builds use the same SDK on every box no matter what the image ships (some boxes have
      only 9.x and 11.x). Returns { root, exe, sdks[], runtimes[], coreRuntimes[] }: runtimes are the
      Microsoft.WindowsDesktop.App versions and coreRuntimes the Microsoft.NETCore.App versions. All are empty when it
      isn't installed.
    #>
    param([string]$StateDir = $script:DefaultStateDir)
    $root = Join-Path $StateDir 'dotnet'; $exe = Join-Path $root 'dotnet.exe'
    $sdks = @(); $list = $null
    if (Test-Path -LiteralPath $exe) {
        $env:DOTNET_MULTILEVEL_LOOKUP = '0'
        $sdks = @(& $exe --list-sdks 2>$null | ForEach-Object { if ($_ -match '^(\d+\.\d+\.\d+\S*)') { $Matches[1] } })
        $list = @(& $exe --list-runtimes 2>$null)
    }
    $r = ConvertFrom-DotnetRuntimeList $list
    return [pscustomobject]@{ root = $root; exe = $exe; sdks = $sdks; runtimes = $r.desktop; coreRuntimes = $r.core }
}

function ConvertFrom-DotnetRuntimeList {
    # The Microsoft.WindowsDesktop.App and Microsoft.NETCore.App versions in `dotnet --list-runtimes` output.
    param([string[]]$Lines)
    $pick = { param($name) @($Lines | ForEach-Object { if ("$_" -match "^$([regex]::Escape($name)) (\d+\.\d+\.\d+\S*)") { $Matches[1] } }) }
    [pscustomobject]@{ desktop = & $pick 'Microsoft.WindowsDesktop.App'; core = & $pick 'Microsoft.NETCore.App' }
}

function Get-DotnetRuntimeMismatch {
    <#
      A sentence naming each pinned runtime the benchmark's .NET lacks, or $null when it has them all. A pin counts as
      present only when both its Microsoft.NETCore.App (the base runtime) and its Microsoft.WindowsDesktop.App are there:
      a WinUI or WPF app built for that version needs both.
    #>
    param([string[]]$Desktop, [string[]]$Core, [string[]]$Pins, [string]$Root = 'the benchmark''s .NET')
    $missing = @(foreach ($v in @($Pins | Where-Object { $_ })) {
            if ($v -notin @($Core)) { "Microsoft.NETCore.App $v" }
            if ($v -notin @($Desktop)) { "Microsoft.WindowsDesktop.App $v" }
        })
    if (-not $missing) { return $null }
    "$($missing -join ', ') $(($missing.Count -eq 1) ? 'is' : 'are') missing from $Root, which runner-profile.json pins.dotnetRuntimes requires. Rerun setup-runner.ps1."
}
function Use-BenchDotnet {
    # Puts the benchmark's .NET first for this process and every child: the CLI build, trial agents, MSBuild's SDK resolver.
    param([Parameter(Mandatory)][string]$Root)
    $env:DOTNET_ROOT = $Root
    $env:DOTNET_MULTILEVEL_LOOKUP = '0'
    $env:DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR = $Root
    $env:WINAPP_BENCH_DOTNET = $Root
    $env:PATH = "$Root;" + (($env:PATH -split ';' | Where-Object { $_ -and $_.TrimEnd('\') -notmatch '\\dotnet$' }) -join ';')
}
Export-ModuleMember -Function Get-RunnerProfile, Get-DevBoxIdentity, Get-DevBoxActions, Invoke-DevBoxKeep, Test-RunFitsSchedule,
    Test-AzSignedIn, Save-DevBoxIdentityCache, Get-CachedDevBoxIdentity, Get-MachineDetails, Compare-RunnerProfile, Get-ActiveRun,
    ConvertTo-UtcDate, Format-Utc, Get-Prop, Get-ManagedPolicyLimits, Find-DevCenterEndpoint, Get-ImdsCompute, Test-SdkSatisfiesGlobalJson, Get-BenchDotnet, ConvertFrom-DotnetRuntimeList, Get-DotnetRuntimeMismatch, Use-BenchDotnet
