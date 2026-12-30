# Removes agent configuration a PR could use to run code as the reviewer's account or steer its own review, before
# Copilot CLI starts in the checkout. Copilot CLI skips a repo's hooks, MCP servers and repo settings when the folder
# isn't trusted, but it still loads .github/lsp.json (and starts that command when the agent uses its lsp tool), custom
# agents (whose frontmatter can start an MCP server) and skills. See .github/ai-review/SECURITY.md.
#   replaced with main's copy (removed if main has none): instructions, skills, custom agents and Copilot config
#   removed:  other agent config main shouldn't need here (.vscode/mcp.json, .copilot, .gemini, a root lsp.json)
param([Parameter(Mandatory)][string]$Repo, [string]$MainSha)
$ErrorActionPreference = 'Stop'
$restore = '.github/skills', '.github/instructions', '.github/copilot-instructions.md', '.github/agents', 'AGENTS.md', 'CLAUDE.md', 'GEMINI.md',
'.agents', '.claude', '.github/copilot', '.github/hooks', '.github/extensions', '.github/lsp.json', '.github/mcp.json', '.mcp.json'
$remove = '.vscode/mcp.json', '.copilot', '.gemini', 'lsp.json'
Push-Location $Repo
try {
  foreach ($p in $remove) { Remove-Item -LiteralPath $p -Recurse -Force -ErrorAction SilentlyContinue }
  foreach ($p in $restore) {
    Remove-Item -LiteralPath $p -Recurse -Force -ErrorAction SilentlyContinue
    if (-not $MainSha) { continue }
    git cat-file -e "$MainSha`:$p" 2>$null
    if (-not $LASTEXITCODE) {
      $tar = Join-Path ([IO.Path]::GetTempPath()) "scrub-$([guid]::NewGuid().ToString('n')).tar"
      git archive --format=tar -o $tar $MainSha $p; tar -xf $tar -C .; Remove-Item $tar -Force
    }
  }
  # Anything left (for example a lsp.json in a subfolder) is reported; the lsp tool is excluded anyway.
  $left = @(Get-ChildItem -Recurse -Force -File -Include 'lsp.json', '.mcp.json', 'mcp.json' -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '[\\/](\.git|node_modules)[\\/]' })
  "agent config scrubbed$(if ($MainSha) { " (instructions, skills, agents, config from main $($MainSha.Substring(0,7)))" })$(if ($left.Count) { "; $($left.Count) nested lsp/mcp file(s) left, inert: $(($left | ForEach-Object { [IO.Path]::GetRelativePath((Get-Location).Path, $_.FullName) }) -join ', ')" })"
} finally { Pop-Location }
