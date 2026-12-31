# The reviewer agent's Copilot CLI flags, shared by the review and its canaries so both run with exactly the same lock.
# The agent gets NO shell: only file tools, sub-agents (which get the same list), and the rvtools MCP server
# (rv-mcp.ps1), whose tools run our fixed scripts and PR code only as the side users. Enforced by Copilot CLI
# (--available-tools), not by the prompt. Also: writes only under -Out (path checks on; the checkout and builds are
# read-only), no temp folder, no URLs, the tokens removed from every MCP server's environment, and no auto-update
# (the npm loader would otherwise switch to a newer downloaded CLI than the pinned one), and no PowerShell prewarm
# (Copilot would otherwise start a pwsh in the checkout at startup, even without a shell tool).
# -ReadOnlyUi (the issue validator): the ui tool only reads windows; it can't click or type as the runner account.
#   $flags = & agent-flags.ps1 -Out D:\a\...\out -Repo D:\a\...\pr -McpConfig C:\rv\mcp-review.json [-ReadOnly D:\a\...\builds]
param([Parameter(Mandatory)][string]$Out, [Parameter(Mandatory)][string]$Repo, [Parameter(Mandatory)][string]$McpConfig,
  [string[]]$ReadOnly = @(), [switch]$ReadOnlyUi, [string]$Tools = 'C:\rv\tools', [string]$Root = 'C:\rv', [string]$Pwsh = (Get-Process -Id $PID).Path)
$ErrorActionPreference = 'Stop'
$Out = [IO.Path]::GetFullPath($Out).TrimEnd('\'); $Repo = [IO.Path]::GetFullPath($Repo).TrimEnd('\')
$work = Join-Path $Out 'work'; New-Item -ItemType Directory -Force $work | Out-Null
$server = Join-Path $Tools 'host\rv-mcp.ps1'
@{ mcpServers = @{ rvtools = @{ type = 'local'; command = $Pwsh; cwd = $work; tools = @('*')
      args = @('-NoProfile', '-NonInteractive', '-File', $server, '-Out', $Out, '-Repo', $Repo, '-Tools', $Tools, '-Root', $Root) + @(if ($ReadOnlyUi) { '-ReadOnlyUi' }) } } } |
  ConvertTo-Json -Depth 6 | Set-Content $McpConfig -Encoding UTF8
$mcpTools = 'exec', 'exec_job', 'ui', 'screenshot', 'record', 'msix', 'processes', 'uia_ids', 'clip_info', 'clip_frame', 'clip_strip',
  'crop_terminal', 'render_evidence', 'git', 'wait' | ForEach-Object { "rvtools-$_" }
$available = @('view', 'grep', 'glob', 'rg', 'create', 'edit', 'apply_patch', 'task', 'read_agent', 'list_agents', 'write_agent', 'skill') + $mcpTools
$f = [Collections.Generic.List[string]]::new()
foreach ($x in @('--no-auto-update', '--no-eager-powershell-resolution', '--no-ask-user', '--disable-builtin-mcps', '--allow-all-tools', '--disallow-temp-dir', '--available-tools') + $available +
    @('--excluded-tools', 'lsp', '--additional-mcp-config', "@$McpConfig", '--secret-env-vars', 'COPILOT_GITHUB_TOKEN,GITHUB_TOKEN,GH_TOKEN,RV_PAT',
      '--add-dir', $Out, '--deny-tool', "write($Repo\**)")) { $f.Add([string]$x) }
foreach ($d in $ReadOnly) { $p = [IO.Path]::GetFullPath($d).TrimEnd('\'); foreach ($x in '--add-dir', $p, '--deny-tool', "write($p\**)") { $f.Add([string]$x) } }
, $f.ToArray()
