# Actions lane: the reviewer agent's ONLY way to run anything. Copilot CLI starts this as a local MCP server, and the
# review gives the agent no shell (--available-tools lists file tools, task, and this server's tools; sub-agents get
# the same list). Every tool runs one of our fixed scripts or tools, never a file from the PR checkout:
#   exec / exec_job        PR code, as the side users rvbefore / rvafter (rv-exec.ps1: CreateProcessWithLogonW, no env)
#   ui, screenshot, record, msix, processes, uia_ids     the desktop, as the runner account, with pinned tools
#   clip_info, clip_frame, clip_strip, crop_terminal, render_evidence     evidence files, only under the output folder
#   git                    read-only git commands on the checkout, with hooks, pagers and external helpers off
#   wait                   sleep (the prompt staggers sub-agent launches)
# Children run in the output folder's work directory, never in the checkout (no DLL or exe planting by the PR), with
# the tokens removed from their environment. A JSON-RPC 2.0 server over stdio (newline-delimited), MCP 2024-11-05.
param([Parameter(Mandatory)][string]$Out, [Parameter(Mandatory)][string]$Repo, [string]$Tools = 'C:\rv\tools',
  [string]$Root = 'C:\rv', [switch]$ReadOnlyUi, [string]$Pwsh = (Get-Process -Id $PID).Path)
$ErrorActionPreference = 'Stop'
$secretVars = 'COPILOT_GITHUB_TOKEN', 'GITHUB_TOKEN', 'GH_TOKEN', 'RV_PAT', 'GITHUB_COPILOT_API_TOKEN'
$Out = [IO.Path]::GetFullPath($Out).TrimEnd('\'); $Repo = [IO.Path]::GetFullPath($Repo).TrimEnd('\')
$work = Join-Path $Out 'work'; New-Item -ItemType Directory -Force $work | Out-Null
# Proof for the canary and the private log: which secrets reached this process (names only), then drop them.
[ordered]@{ pid = $PID; user = [Environment]::UserName; secrets_at_start = @($secretVars | Where-Object { [Environment]::GetEnvironmentVariable($_) }) } |
  ConvertTo-Json | Set-Content (Join-Path $work 'mcp-env.json') -Encoding UTF8
foreach ($v in $secretVars) { [Environment]::SetEnvironmentVariable($v, $null) }
$log = Join-Path $work 'mcp.log'
function Write-Log([string]$m) { try { "{0:HH:mm:ss} {1}" -f (Get-Date), $m | Add-Content $log -Encoding UTF8 } catch { } }
$ffmpeg = Join-Path $Tools 'ffmpeg\bin\ffmpeg.exe'; $ffprobe = Join-Path $Tools 'ffmpeg\bin\ffprobe.exe'
$python = (Get-Command python -ErrorAction SilentlyContinue).Source
$git = (Get-Command git -ErrorAction SilentlyContinue).Source
$host_ = Join-Path $Tools 'host'; $ev = Join-Path $Tools 'evidence'

# --- Guards --------------------------------------------------------------------------------------------------------
function Get-OutPath([string]$p, [string]$what) {
  if (-not $p) { throw "$what is required" }
  $f = [IO.Path]::GetFullPath($(if ([IO.Path]::IsPathRooted($p)) { $p } else { Join-Path $Out $p }))
  if (-not $f.StartsWith("$Out\", [StringComparison]::OrdinalIgnoreCase)) { throw "$what must be under $Out" }
  $f
}
function Get-Side([string]$s) { if ($s -notin 'before', 'after') { throw 'side must be before or after' }; $s }
function Get-Int($v, [int]$def, [int]$min, [int]$max) { if ($null -eq $v -or "$v" -eq '') { return $def }; [math]::Min($max, [math]::Max($min, [int]$v)) }

# Runs a fixed executable with an argument list (no shell parsing), in the work folder, without the secrets.
function Invoke-Child([string]$exe, [string[]]$argv, [int]$timeoutSec = 120, [hashtable]$env = @{}) {
  $psi = [Diagnostics.ProcessStartInfo]::new($exe)
  foreach ($a in $argv) { $psi.ArgumentList.Add([string]$a) }
  $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true; $psi.WorkingDirectory = $work
  $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true; $psi.RedirectStandardInput = $true
  foreach ($v in $secretVars) { [void]$psi.Environment.Remove($v) }
  foreach ($k in $env.Keys) { $psi.Environment[$k] = $env[$k] }
  $p = [Diagnostics.Process]::Start($psi); $p.StandardInput.Close()
  $o = $p.StandardOutput.ReadToEndAsync(); $e = $p.StandardError.ReadToEndAsync()
  if (-not $p.WaitForExit($timeoutSec * 1000)) { try { $p.Kill($true) } catch { }; return @{ code = 124; text = "timed out after $timeoutSec s`n$($o.Result)$($e.Result)" } }
  $p.WaitForExit()
  @{ code = $p.ExitCode; text = (("$($o.Result)".TrimEnd(), "$($e.Result)".TrimEnd()) | Where-Object { $_ }) -join "`n" }
}
function Invoke-Script([string]$script, [string[]]$argv, [int]$timeoutSec = 120) { Invoke-Child $Pwsh (@('-NoProfile', '-NonInteractive', '-File', $script) + $argv) $timeoutSec }

# git: read-only subcommands only; no options that run programs, write files or leave the repository.
$gitSub = 'diff', 'show', 'log', 'rev-parse', 'merge-base', 'merge-tree', 'ls-files', 'ls-tree', 'blame', 'grep', 'status',
  'cat-file', 'shortlog', 'describe', 'name-rev', 'rev-list', 'diff-tree', 'for-each-ref'
$gitBad = '^(-O.*|--open-files-in-pager.*|--output.*|--ext-diff|--textconv|--filters|--exec.*|--upload-pack.*|--receive-pack.*|--no-index|--contents.*)$'
function Invoke-Git([string[]]$argv) {
  if (-not $argv -or $argv[0] -notin $gitSub) { throw "git: allowed subcommands are $($gitSub -join ', ')" }
  $bad = @($argv | Select-Object -Skip 1 | Where-Object { $_ -cmatch $gitBad })
  if ($bad.Count) { throw "git: option not allowed: $($bad -join ' ')" }
  $pre = @('--no-pager', '-c', 'core.pager=cat', '-c', 'core.fsmonitor=false', '-c', 'core.hooksPath=NUL', '-c', 'diff.external=',
    '-c', 'protocol.allow=never', '-c', 'credential.helper=', '-c', "safe.directory=$($Repo.Replace('\', '/'))", '-C', $Repo)
  $sub = @($argv[0]); if ($argv[0] -in 'diff', 'show', 'log', 'diff-tree') { $sub += '--no-ext-diff' }
  Invoke-Child $git ($pre + $sub + @($argv | Select-Object -Skip 1)) 120 @{ GIT_CONFIG_NOSYSTEM = '1'; GIT_CONFIG_GLOBAL = 'NUL'; GIT_TERMINAL_PROMPT = '0'; GIT_PAGER = 'cat'; GIT_OPTIONAL_LOCKS = '0' }
}

# winapp ui: the pinned release, its `ui` commands only (none of them start a program); captures go under the output.
$uiSub = 'inspect', 'search', 'list-windows', 'get-focused', 'status', 'invoke', 'set-value', 'send-keys', 'click', 'focus', 'scroll',
  'scroll-into-view', 'get-value', 'get-property', 'wait-for', 'screenshot', 'record', 'hover', 'drag', 'touch'
# -ReadOnlyUi: no clicks or keys, which could reach any window of the runner account (an administrator).
if ($ReadOnlyUi) { $uiSub = 'inspect', 'search', 'list-windows', 'get-focused', 'status', 'get-value', 'get-property', 'wait-for', 'screenshot' }
function Invoke-Ui([string[]]$argv) {
  if (-not $argv -or $argv[0] -notin $uiSub) { throw "ui: allowed commands are $($uiSub -join ', ')" }
  $a = [Collections.Generic.List[string]]::new()
  for ($i = 0; $i -lt $argv.Count; $i++) {
    $x = [string]$argv[$i]
    if ($x -match '^(-o|--output|--out)$') { $a.Add($x); $i++; $a.Add((Get-OutPath ([string]$argv[$i]) 'ui output')); continue }
    if ($x -match '^(--output|--out)=(.*)$') { $a.Add("$($Matches[1])=$(Get-OutPath $Matches[2] 'ui output')"); continue }
    $a.Add($x)
  }
  Invoke-Script (Join-Path $Tools 'rv-ui.ps1') $a.ToArray() 300
}

$uiaScript = @'
param([int]$TargetPid, [string]$Prefix)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$c = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ProcessIdProperty, $TargetPid)
[Windows.Automation.AutomationElement]::RootElement.FindAll('Descendants', $c) |
  Where-Object { $_.Current.AutomationId -and $_.Current.AutomationId -like "$Prefix*" } |
  ForEach-Object { $_.Current.AutomationId + ' | ' + $_.Current.Name + ' | ' + $_.Current.ControlType.ProgrammaticName }
'@
$uiaFile = Join-Path $work 'rv-mcp-uia.ps1'; Set-Content $uiaFile $uiaScript -Encoding UTF8

# --- Tools ---------------------------------------------------------------------------------------------------------
$S = { param($props, [string[]]$req = @()) @{ type = 'object'; properties = $props; required = $req; additionalProperties = $false } }
$str = { param($d) @{ type = 'string'; description = $d } }; $int = { param($d) @{ type = 'integer'; description = $d } }
$sideP = @{ type = 'string'; enum = @('before', 'after'); description = 'before = main build (user rvbefore), after = this PR (user rvafter)' }
$toolDefs = @(
  @{ name = 'exec'; description = 'Run a Windows PowerShell script as a side user (rvbefore or rvafter) on the visible desktop, in a fresh environment from that user''s profile, in C:\rv\side\<side>\work. The ONLY way to run anything from this PR or its builds. Prints output and the exit code (124 = timeout). Use Start-Process -PassThru for apps. With no_wait it returns a job id; collect it with exec_job.'
    inputSchema = (& $S @{ side = $sideP; script = (& $str 'Windows PowerShell script'); timeout_sec = (& $int 'default 600, max 3600'); no_wait = @{ type = 'boolean' } } @('side', 'script')) }
  @{ name = 'exec_job'; description = 'Wait for (or check on) an exec job started with no_wait.'; inputSchema = (& $S @{ side = $sideP; job = (& $str 'job id'); timeout_sec = (& $int 'default 600') } @('side', 'job')) }
  @{ name = 'ui'; description = 'Run `winapp ui <args>` from the pinned winapp v0.8.0 release as the runner account, to drive app UI (e.g. ["inspect","-a","winui-app","-i"], ["invoke","DevToolsMore","-a","1234"], ["click","--at","10,20","-a","app"]). Output files (-o/--output) must be under the output folder.'
    inputSchema = (& $S @{ args = @{ type = 'array'; items = @{ type = 'string' } } } @('args')) }
  @{ name = 'screenshot'; description = 'Capture the whole desktop to a PNG under the output folder.'; inputSchema = (& $S @{ out = (& $str 'PNG path under the output folder') } @('out')) }
  @{ name = 'record'; description = 'Record the whole desktop with the pinned ffmpeg. action start (fps default 15, max_edge default 1280, duration_sec is a safety limit, default 90), then action stop with out = an MP4 under the output folder''s media folder.'
    inputSchema = (& $S @{ action = @{ type = 'string'; enum = @('start', 'stop') }; out = (& $str 'MP4 path (stop)'); fps = (& $int 'frames per second'); max_edge = (& $int 'longest edge in pixels'); duration_sec = (& $int 'safety limit'); no_cursor = @{ type = 'boolean' } } @('action')) }
  @{ name = 'msix'; description = 'Make one side''s MSIX the installed one (removes every winapp package, installs that side''s as its user, prints the version). About 10 s.'; inputSchema = (& $S @{ side = $sideP } @('side')) }
  @{ name = 'processes'; description = 'List the side users'' processes (id, owner, name, window title, start time).'; inputSchema = (& $S @{ side = @{ type = 'string'; enum = @('before', 'after', 'all') } } @()) }
  @{ name = 'uia_ids'; description = 'List the UI Automation ids (AutomationId | Name | type) of a process''s elements, optionally only ids starting with prefix (e.g. DevTools). Reads the app only.'; inputSchema = (& $S @{ pid = (& $int 'process id'); prefix = (& $str 'AutomationId prefix') } @('pid')) }
  @{ name = 'clip_info'; description = 'Length in seconds and size of a video under the output folder.'; inputSchema = (& $S @{ clip = (& $str 'video path') } @('clip')) }
  @{ name = 'clip_frame'; description = 'Save one frame of a video (at_sec seconds in) as a PNG under the output folder.'; inputSchema = (& $S @{ clip = (& $str 'video path'); at_sec = @{ type = 'number' }; out = (& $str 'PNG path') } @('clip', 'at_sec', 'out')) }
  @{ name = 'clip_strip'; description = 'Self-check a clip: a contact sheet of one frame every 3 s (4x2 tiles, 640 px wide each) as a PNG under the output folder. Then look at it with view.'; inputSchema = (& $S @{ clip = (& $str 'video path'); out = (& $str 'PNG path') } @('clip', 'out')) }
  @{ name = 'crop_terminal'; description = 'Crop a desktop screenshot to the terminal window opened by term-run.ps1 (crop-terminal.py).'; inputSchema = (& $S @{ input = (& $str 'PNG path'); out = (& $str 'PNG path') } @('input', 'out')) }
  @{ name = 'render_evidence'; description = 'Render an annotated before -> after image from a spec JSON (render-evidence.ps1: OCR + annotate.py). Prints ok or failed: <why>. Every image in the spec must be under the output folder.'; inputSchema = (& $S @{ spec = (& $str 'spec JSON path'); out = (& $str 'PNG path') } @('spec', 'out')) }
  @{ name = 'git'; description = "Read-only git in the PR checkout, e.g. [""diff"",""origin/main...HEAD"",""--stat""], [""show"",""origin/main:docs/guides/devtools.md""], [""log"",""--oneline"",""-20""]. Subcommands: $($gitSub -join ', ')."; inputSchema = (& $S @{ args = @{ type = 'array'; items = @{ type = 'string' } } } @('args')) }
  @{ name = 'wait'; description = 'Sleep for a number of seconds (max 120).'; inputSchema = (& $S @{ seconds = (& $int 'seconds') } @('seconds')) }
)
if ($ReadOnlyUi) { ($toolDefs | Where-Object { $_.name -eq 'ui' }).description = "Read app UI with winapp ui as the runner account. Allowed commands: $($uiSub -join ', '). To click or type, run winapp ui through exec. Output files (-o/--output) must be under the output folder." }

function Invoke-ToolCall([string]$name, $a) {
  switch ($name) {
    'exec' {
      $argv = @('-Side', (Get-Side $a.side), '-Script', [string]$a.script, '-TimeoutSec', (Get-Int $a.timeout_sec 600 5 3600), '-Root', $Root)
      if ($a.no_wait) { $argv += '-NoWait' }
      return Invoke-Script (Join-Path $host_ 'rv-exec.ps1') $argv ((Get-Int $a.timeout_sec 600 5 3600) + 60)
    }
    'exec_job' {
      if ("$($a.job)" -notmatch '^[0-9]{6}-[0-9a-f]{6}$') { throw 'bad job id' }
      $t = Get-Int $a.timeout_sec 600 1 3600
      return Invoke-Script (Join-Path $host_ 'rv-exec.ps1') @('-Side', (Get-Side $a.side), '-Job', $a.job, '-TimeoutSec', $t, '-Root', $Root) ($t + 60)
    }
    'ui' { return Invoke-Ui @($a.args | ForEach-Object { [string]$_ }) }
    'screenshot' { return Invoke-Script (Join-Path $host_ 'rv-shot.ps1') @('-Out', (Get-OutPath $a.out 'out')) 60 }
    'record' {
      if ($a.action -eq 'start') {
        $argv = @('-Action', 'start', '-Fps', (Get-Int $a.fps 15 1 30), '-MaxEdge', (Get-Int $a.max_edge 1280 320 1920), '-DurationSec', (Get-Int $a.duration_sec 90 5 600))
        if ($a.no_cursor) { $argv += '-NoCursor' }
        return Invoke-Script (Join-Path $host_ 'rv-record.ps1') $argv 60
      }
      if ($a.action -ne 'stop') { throw 'action must be start or stop' }
      $o = Get-OutPath $a.out 'out'; if ($o -notlike '*.mp4') { throw 'out must be an .mp4' }
      return Invoke-Script (Join-Path $host_ 'rv-record.ps1') @('-Action', 'stop', '-Out', $o) 120
    }
    'msix' { return Invoke-Script (Join-Path $host_ 'rv-msix.ps1') @('-Side', (Get-Side $a.side), '-Root', $Root) 420 }
    'processes' {
      $want = if ($a.side -in 'before', 'after') { @("rv$($a.side)") } else { @('rvbefore', 'rvafter') }
      $rows = @(Get-Process -IncludeUserName -ErrorAction SilentlyContinue | Where-Object { $u = "$($_.UserName)".Split('\')[-1]; $u -in $want } |
          ForEach-Object { '{0} | {1} | {2} | {3} | {4:HH:mm:ss}' -f $_.Id, "$($_.UserName)".Split('\')[-1], $_.ProcessName, $_.MainWindowTitle, $_.StartTime })
      return @{ code = 0; text = $(if ($rows) { "id | user | name | window | started`n" + ($rows -join "`n") } else { 'no side processes' }) }
    }
    'uia_ids' { return Invoke-Script $uiaFile @('-TargetPid', (Get-Int $a.pid 0 1 ([int]::MaxValue)), '-Prefix', [string]$a.prefix) 120 }
    'clip_info' { return Invoke-Child $ffprobe @('-v', 'error', '-show_entries', 'format=duration,size:stream=width,height', '-of', 'default=nw=1', (Get-OutPath $a.clip 'clip')) 60 }
    'clip_frame' { return Invoke-Child $ffmpeg @('-hide_banner', '-loglevel', 'error', '-y', '-ss', ([double]$a.at_sec).ToString([cultureinfo]::InvariantCulture), '-i', (Get-OutPath $a.clip 'clip'), '-frames:v', '1', (Get-OutPath $a.out 'out')) 120 }
    'clip_strip' { return Invoke-Child $ffmpeg @('-hide_banner', '-loglevel', 'error', '-y', '-i', (Get-OutPath $a.clip 'clip'), '-vf', 'fps=1/3,scale=640:-1,tile=4x2', '-frames:v', '1', (Get-OutPath $a.out 'out')) 180 }
    'crop_terminal' { return Invoke-Child $python @((Join-Path $ev 'crop-terminal.py'), (Get-OutPath $a.input 'input'), (Get-OutPath $a.out 'out')) 120 }
    'render_evidence' {
      $spec = Get-OutPath $a.spec 'spec'; $s = Get-Content $spec -Raw | ConvertFrom-Json
      foreach ($r in @($s.rows)) { foreach ($img in @($r.before, $r.after) | Where-Object { $_ }) { [void](Get-OutPath ([string]$img) 'spec image') } }
      return Invoke-Script (Join-Path $ev 'render-evidence.ps1') @('-Spec', $spec, '-Out', (Get-OutPath $a.out 'out')) 300
    }
    'git' { return Invoke-Git @($a.args | ForEach-Object { [string]$_ }) }
    'wait' { Start-Sleep -Seconds (Get-Int $a.seconds 1 0 120); return @{ code = 0; text = 'done' } }
  }
  throw "unknown tool $name"
}

# --- JSON-RPC over stdio -------------------------------------------------------------------------------------------
$stdin = [Console]::In; $stdout = [Console]::Out
function Send($obj) { $stdout.WriteLine(($obj | ConvertTo-Json -Depth 30 -Compress)); $stdout.Flush() }
Write-Log "started (pid $PID)"
while ($null -ne ($line = $stdin.ReadLine())) {
  if (-not $line.Trim()) { continue }
  try { $m = $line | ConvertFrom-Json -AsHashtable } catch { Send @{ jsonrpc = '2.0'; id = $null; error = @{ code = -32700; message = 'parse error' } }; continue }
  if (-not $m.Contains('id') -or $null -eq $m.id) { continue }
  try {
    $res = switch ($m.method) {
      'initialize' { @{ protocolVersion = $(if ($m.params.protocolVersion) { $m.params.protocolVersion } else { '2024-11-05' }); capabilities = @{ tools = @{} }; serverInfo = @{ name = 'rvtools'; version = '1' } } }
      'ping' { @{} }
      'tools/list' { @{ tools = $toolDefs } }
      'tools/call' {
        $n = "$($m.params.name)"; $args_ = if ($m.params.arguments) { $m.params.arguments } else { @{} }; $t0 = Get-Date
        try {
          $r = Invoke-ToolCall $n $args_
          $txt = "$($r.text)"; if ($txt.Length -gt 60000) { $txt = $txt.Substring(0, 60000) + "`n… (output cut at 60000 characters)" }
          if ($r.code) { $txt += "`n(exit $($r.code))" }
          Write-Log "$n exit $($r.code) $([int]((Get-Date) - $t0).TotalSeconds)s"
          @{ content = @(@{ type = 'text'; text = $(if ($txt) { $txt } else { "(no output, exit $($r.code))" }) }); isError = [bool]($r.code -and $n -notin 'exec', 'exec_job', 'ui', 'git', 'render_evidence') }
        } catch {
          Write-Log "$n refused: $($_.Exception.Message)"
          @{ content = @(@{ type = 'text'; text = "refused: $($_.Exception.Message)" }); isError = $true }
        }
      }
      default { $null }
    }
    if ($null -eq $res -and $m.method -notin 'initialize', 'ping', 'tools/list', 'tools/call') { Send @{ jsonrpc = '2.0'; id = $m.id; error = @{ code = -32601; message = "method not found: $($m.method)" } } }
    else { Send @{ jsonrpc = '2.0'; id = $m.id; result = $res } }
  } catch { Send @{ jsonrpc = '2.0'; id = $m.id; error = @{ code = -32603; message = "$($_.Exception.Message)" } } }
}
