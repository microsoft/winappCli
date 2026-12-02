# Renames the view model's address book to a name drawn at random, so the suggestion source has to be read from
# the code rather than remembered.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\find-ui-recipient-tokens.json')
$ErrorActionPreference = 'Stop'
$name = Get-RandomPick -From 'AddressBook', 'Contacts', 'People', 'KnownPeople', 'Directory', 'Colleagues', 'ContactList'
$vm = Join-Path $Workspace 'DraftViewModel.cs'
$text = (Get-Content -Raw $vm).Replace('IReadOnlyList<Contact> AddressBook', "IReadOnlyList<Contact> $name")
Set-Content -LiteralPath $vm -Value $text -NoNewline -Encoding utf8NoBOM
New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ addressBook = $name } | ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
'Named the address book'
