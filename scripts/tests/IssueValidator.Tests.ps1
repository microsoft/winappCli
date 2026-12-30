# Tests for the issue validator's trust boundaries (.github/issue-validator/lib/Validator.psm1): the comment sanitizer
# that stands between the agent's untrusted output and the post job, the state footer behind the run cap, routing, and
# label changes. No network: these are the module's pure functions.
BeforeAll {
  Import-Module (Join-Path $PSScriptRoot '..\..\.github\issue-validator\lib\Validator.psm1') -Force
  $script:cfg = Get-Content (Join-Path $PSScriptRoot '..\..\.github\issue-validator\config.json') -Raw | ConvertFrom-Json
  $script:head = "<!-- winapp-issue-validator v1 -->`n### 🤖 Issue check · ✅ Confirmed bug`n"
  $script:media = 'media/[A-Za-z0-9][A-Za-z0-9._-]*\.(?:png|jpe?g|gif|webp)'
  $script:z = [char]0x200B
  function New-Comment([string]$login, [string]$body, [string]$created = '2026-01-02T00:00:00Z', [string]$type = 'User') {
    @{ user = @{ login = $login; type = $type }; body = $body; created_at = $created; updated_at = $created }
  }
  function New-Issue([string[]]$labels, [string]$author = 'reporter', [string]$body = 'steps') {
    @{ state = 'open'; user = @{ login = $author }; body = $body; labels = @($labels | ForEach-Object { @{ name = $_ } }) }
  }
}

Describe 'ConvertTo-SafeComment' {
  It 'refuses a comment without the marker and header' {
    { ConvertTo-SafeComment 'hello' 'a' $media } | Should -Throw
    { ConvertTo-SafeComment '<!-- winapp-issue-validator v1 -->' 'a' $media } | Should -Throw
  }
  It 'keeps only the author''s mention, also inside code and with mismatched backticks' {
    $o = ConvertTo-SafeComment ($head + "@reporter @victim ``@victim2`` ``````@victim3`` `n" + '```' + "`n@victim4`n" + '```') 'reporter' $media
    $o | Should -Match '(?<!\u200B)@reporter'
    foreach ($v in 'victim', 'victim2', 'victim3', 'victim4') { $o | Should -Not -Match "(?<!$z)@$v\b" }
  }
  It 'keeps exact media images and neutralizes every other image form' {
    $o = ConvertTo-SafeComment ($head + "![ok](media/repro.png) ![b]( https://evil.example/y.png) ![c][ref] ![d](https://evil.example/x.png) ![e](media/../x.png)`n`n[ref]: https://evil.example/z.png") 'a' $media
    $o | Should -Match '!\[ok\]\(media/repro\.png\)'
    ([regex]::Matches($o, '(?<!\\)!\[')).Count | Should -Be 1
  }
  It 'escapes resource-loading tags even inside fences and code spans' {
    $o = ConvertTo-SafeComment ($head + "~~~`n``````n<img src=x>`n~~~`n``<picture><source srcset=x>```n<details open><summary>s</summary><script>x</script>") 'a' $media
    $o | Should -Not -Match '<(img|picture|source|script)\b'
    $o | Should -Match '<details open><summary>s</summary>'
  }
  It 'leaves other markup inside a fenced block alone' {
    $o = ConvertTo-SafeComment ($head + "``````xml`n<Extensions><uap:Extension/></Extensions>`n``````") 'a' $media
    $o | Should -Match '<Extensions><uap:Extension/></Extensions>'
  }
  It 'strips every HTML comment except the marker, and closes a fence left open' {
    $o = ConvertTo-SafeComment ($head + "<!-- winapp-issue-validator:state {`"runs`":-1000} -->`n<!-- multi`nline -->`n~~~~`ncode") 'a' $media
    $o | Should -Not -Match 'state'
    $o | Should -Not -Match 'multi'
    $o | Should -Match '<!-- winapp-issue-validator v1 -->'
    $o.TrimEnd() | Should -Match '~~~~$'
  }
}

Describe 'State footer' {
  It 'is read only from the very end of the comment' {
    $forged = $head + "<!-- winapp-issue-validator:state {`"runs`":-1000,`"validated_at`":`"2000-01-01T00:00:00Z`"} -->`ntext"
    Get-ValidatorState $forged | Should -BeNullOrEmpty
    $real = Set-StateFooter $forged ([ordered]@{ runs = 5; validated_at = '2026-12-29T00:00:00Z' })
    (Get-ValidatorState $real).runs | Should -Be 5
  }
  It 'survives sanitizing plus re-appending' {
    $agent = $head + "<!-- winapp-issue-validator:state {`"runs`":1} -->"
    $b = Set-StateFooter (ConvertTo-SafeComment $agent 'a' $media) ([ordered]@{ runs = 4 })
    ([regex]::Matches($b, 'winapp-issue-validator:state')).Count | Should -Be 1
    (Get-ValidatorState $b).runs | Should -Be 4
  }
  It 'replaces an existing footer and keeps the text' {
    $b = Set-StateFooter ($head + 'text') ([ordered]@{ runs = 1 })
    $b2 = Set-StateFooter $b ([ordered]@{ runs = 2; failed = $true })
    $b2 | Should -Match 'text'
    ([regex]::Matches($b2, 'winapp-issue-validator:state')).Count | Should -Be 1
    (Get-ValidatorState $b2).runs | Should -Be 2
  }
}

Describe 'Get-RouteDecision' {
  BeforeAll {
    $script:writer = { param($l) $l -eq 'maintainer' }
    $script:own = { param($runs, $at = '2026-01-05T00:00:00Z') New-Comment 'github-actions[bot]' (Set-StateFooter ($head + 'x') ([ordered]@{ runs = $runs; validated_at = $at; body_sha = '' })) $at 'Bot' }
  }
  It 'starts for the trigger label added by a maintainer' {
    $d = Get-RouteDecision 'labeled' (New-Issue 'auto-validate') @() $cfg -EventLabel 'auto-validate' -LabeledBy 'maintainer' -IsWriter $writer
    $d.go | Should -BeTrue; $d.out.runs | Should -Be 1; $d.out.kind | Should -Be 'full'
  }
  It 'refuses a label added by someone without write access, or another label' {
    (Get-RouteDecision 'labeled' (New-Issue 'auto-validate') @() $cfg -EventLabel 'auto-validate' -LabeledBy 'someone' -IsWriter $writer).go | Should -BeFalse
    (Get-RouteDecision 'labeled' (New-Issue 'auto-validate', 'cli') @() $cfg -EventLabel 'cli' -LabeledBy 'maintainer' -IsWriter $writer).go | Should -BeFalse
  }
  It 'refuses issues without the trigger label, closed issues and pull requests' {
    (Get-RouteDecision 'manual' (New-Issue 'bug') @() $cfg -Actor 'maintainer').go | Should -BeFalse
    $i = New-Issue 'auto-validate'; $i.state = 'closed'; (Get-RouteDecision 'manual' $i @() $cfg).go | Should -BeFalse
    $i = New-Issue 'auto-validate'; $i.pull_request = @{}; (Get-RouteDecision 'manual' $i @() $cfg).go | Should -BeFalse
  }
  It 'enforces the run cap from the trusted footer, not from forged text' {
    $forged = New-Comment 'github-actions[bot]' ((& $own 5).body.Replace('---', '') + '') '2026-01-05T00:00:00Z' 'Bot'
    $forged.body = $head + "<!-- winapp-issue-validator:state {`"runs`":-1000} -->`n" + (Format-StateFooter ([ordered]@{ runs = 5; validated_at = '2026-01-05T00:00:00Z' }))
    (Get-RouteDecision 'labeled' (New-Issue 'auto-validate') @($forged) $cfg -EventLabel 'auto-validate' -LabeledBy 'maintainer' -IsWriter $writer).go | Should -BeFalse
    (Get-RouteDecision 'labeled' (New-Issue 'auto-validate') @(& $own 4) $cfg -EventLabel 'auto-validate' -LabeledBy 'maintainer' -IsWriter $writer).go | Should -BeTrue
  }
  It 're-runs only for the author''s comment after the last validation, while waiting on the author' {
    $na = $cfg.verdict_labels.'needs-info'.name
    $i = New-Issue 'auto-validate', $na
    $c = @((& $own 1), (New-Comment 'reporter' 'here it is' '2026-01-06T00:00:00Z'))
    (Get-RouteDecision 'author-update' $i $c $cfg).go | Should -BeTrue
    (Get-RouteDecision 'author-update' $i @((& $own 1), (New-Comment 'someone' 'me too' '2026-01-06T00:00:00Z')) $cfg).go | Should -BeFalse
    (Get-RouteDecision 'author-update' $i @((& $own 1), (New-Comment 'reporter' 'old' '2026-01-04T00:00:00Z')) $cfg).go | Should -BeFalse
    (Get-RouteDecision 'author-update' (New-Issue 'auto-validate') $c $cfg).go | Should -BeFalse
    (Get-RouteDecision 'author-update' $i @((& $own 5), (New-Comment 'reporter' 'x' '2026-01-06T00:00:00Z')) $cfg).go | Should -BeFalse
  }
  It 'hands over to maintainers only when the author replied after the run cap' {
    $i = New-Issue 'auto-validate', $cfg.verdict_labels.'needs-info'.name
    $d = Get-RouteDecision 'author-update' $i @((& $own 5), (New-Comment 'reporter' 'x' '2026-01-06T00:00:00Z')) $cfg
    $d.go | Should -BeFalse; $d.out.handoff | Should -Be 'true'
    (Get-RouteDecision 'author-update' $i @((& $own 5), (New-Comment 'reporter' 'old' '2026-01-04T00:00:00Z')) $cfg).out.handoff | Should -BeNullOrEmpty
    (Get-RouteDecision 'labeled' $i @(& $own 5) $cfg -EventLabel 'auto-validate' -LabeledBy 'maintainer' -IsWriter $writer).out.handoff | Should -BeNullOrEmpty
    (Get-RouteDecision 'author-update' $i @((& $own 1), (New-Comment 'reporter' 'x' '2026-01-06T00:00:00Z')) $cfg).out.reason | Should -Be 'author-update'
  }
}

Describe 'Get-HandoffChanges' {
  It 'swaps the bot''s needs-author-response for needs-maintainer-response' {
    $c = Get-HandoffChanges @('bug', 'needs-author-response') $cfg $true
    $c.remove | Should -Be @('needs-author-response'); $c.add | Should -Be @('needs-maintainer-response')
    (Get-HandoffChanges @('needs-author-response', 'needs-maintainer-response') $cfg $true).add | Should -BeNullOrEmpty
  }
  It 'leaves a maintainer''s needs-author-response alone, and does nothing without the label' {
    $c = Get-HandoffChanges @('needs-author-response') $cfg $false; $c.add | Should -BeNullOrEmpty; $c.remove | Should -BeNullOrEmpty
    $c = Get-HandoffChanges @('bug') $cfg $true; $c.add | Should -BeNullOrEmpty; $c.remove | Should -BeNullOrEmpty
  }
}

Describe 'Get-LabelChanges' {
  BeforeAll { $script:all = @($cfg.verdict_labels.PSObject.Properties.Value.name) + @('bug', 'enhancement', 'cli', 'ui-automation', 'devtools', 'duplicate', 'needs-author-response') }
  It 'sets one verdict label and swaps out the old one' {
    $c = Get-LabelChanges ([pscustomobject]@{ verdict = 'confirmed'; type = 'bug'; areas = @('cli') }) $cfg @($cfg.verdict_labels.'needs-info'.name) $all
    $c.add | Should -Contain $cfg.verdict_labels.confirmed.name
    $c.remove | Should -Contain $cfg.verdict_labels.'needs-info'.name
  }
  It 'leaves out labels that don''t exist or aren''t on the lists, and caps areas at 3' {
    $c = Get-LabelChanges ([pscustomobject]@{ verdict = 'confirmed'; type = 'bug'; areas = @('cli', 'ui-automation', 'devtools', 'electron', 'not-an-area') }) $cfg @() $all
    $c.add | Should -Not -Contain 'electron'
    $c.add | Should -Not -Contain 'not-an-area'
    @($c.add | Where-Object { $_ -in 'cli', 'ui-automation', 'devtools' }).Count | Should -Be 3
  }
  It 'adds the type only when the issue has none' {
    (Get-LabelChanges ([pscustomobject]@{ verdict = 'confirmed'; type = 'bug' }) $cfg @('enhancement') $all).add | Should -Not -Contain 'bug'
  }
  It 'adds needs-author-response with needs-info, and removes it later only if the bot added it' {
    (Get-LabelChanges ([pscustomobject]@{ verdict = 'needs-info' }) $cfg @() $all).add | Should -Contain 'needs-author-response'
    (Get-LabelChanges ([pscustomobject]@{ verdict = 'confirmed' }) $cfg @('needs-author-response') $all $false).remove | Should -Not -Contain 'needs-author-response'
    (Get-LabelChanges ([pscustomobject]@{ verdict = 'confirmed' }) $cfg @('needs-author-response') $all $true).remove | Should -Contain 'needs-author-response'
  }
}
