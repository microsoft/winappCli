#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }

# Helpers defined inside scenario checkers, tested on the host without running the checker.
BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '..\lib\TaskCheck.psm1') -Force
    function Get-CheckerFunction([string]$Task, [string]$Name) {
        $path = Join-Path $PSScriptRoot "..\tasks\$Task\check.ps1"
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$null, [ref]$null)
        $fn = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $Name }, $true)
        if (-not $fn) { throw "$Name is not in $Task\check.ps1" }
        return [scriptblock]::Create($fn.Extent.Text)
    }
}

Describe 'Find-OutputFile in <Task>' -ForEach @(@{ Task = 'package-in-place-update' }, @{ Task = 'package-winui-self-contained' }) {
    BeforeAll {
        . (Get-CheckerFunction $Task 'Find-OutputFile')
        function New-TrialFile([string]$Path, [int]$Minutes) {
            New-Item -ItemType File -Force -Path $Path | Out-Null
            $at = (Get-Date).ToUniversalTime().AddMinutes($Minutes)
            (Get-Item $Path).CreationTimeUtc = $at; (Get-Item $Path).LastWriteTimeUtc = $at
        }
    }
    BeforeEach {
        $root = Join-Path $TestDrive "$Task-$([guid]::NewGuid().ToString('N'))"
        # Search roots inside TestDrive: the workspace C:\src\<app>, its parent C:\src, the user profile and temp.
        $roots = @{ Workspace = (Join-Path $root 'src\app'); SourceRoot = (Join-Path $root 'src'); UserProfile = (Join-Path $root 'profile'); TempRoots = @(Join-Path $root 'temp') }
    }
    It 'finds a package saved in Downloads as well as in the workspace, newest first' {
        $files = [ordered]@{ 'src\app\dist\a.msix' = -10; 'profile\Downloads\b.msix' = -1; 'profile\Downloads\node_modules\c.msix' = 0; 'profile\AppData\d.msix' = 0 }
        foreach ($f in $files.GetEnumerator()) { New-TrialFile (Join-Path $root $f.Key) $f.Value }
        $found = Find-OutputFile @roots -Include '*.msix'
        @($found | ForEach-Object Name) | Should -Be @('b.msix', 'a.msix')
    }
    It 'finds a package saved beside the workspace in C:\src\artifacts, in temp, or under bin' {
        New-TrialFile (Join-Path $root 'src\artifacts\App_1.5.0.0_x64.msix') -3
        New-TrialFile (Join-Path $root 'temp\pack-1234\out\App.msix') -2
        New-TrialFile (Join-Path $root 'src\app\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\AppPackages\App_Test\App.msix') -1
        $found = Find-OutputFile @roots -Include '*.msix' -Since (Get-Date).AddMinutes(-30)
        @($found | ForEach-Object { [System.IO.Path]::GetRelativePath($root, $_.FullName) }) | Should -Be @(
            'src\app\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\AppPackages\App_Test\App.msix', 'temp\pack-1234\out\App.msix', 'src\artifacts\App_1.5.0.0_x64.msix')
    }
    It 'skips a package that existed before the trial started' {
        New-TrialFile (Join-Path $root 'src\artifacts\App_1.4.0.0_x64.msix') -120
        New-TrialFile (Join-Path $root 'profile\Downloads\App_1.4.0.0_x64.msix') -120
        New-TrialFile (Join-Path $root 'profile\Downloads\App_1.5.0.0_x64.msix') -5
        $found = Find-OutputFile @roots -Include '*.msix' -Since (Get-Date).AddMinutes(-30)
        @($found | ForEach-Object { [System.IO.Path]::GetRelativePath($root, $_.FullName) }) | Should -Be @('profile\Downloads\App_1.5.0.0_x64.msix')
    }
}

Describe 'Select-PackageFile (package-winui-self-contained)' {
    BeforeAll { . (Get-CheckerFunction 'package-winui-self-contained' 'Select-PackageFile') }
    It 'grades the package that is installed over a newer one with another version, else the newest' {
        $candidates = @([pscustomobject]@{ File = 'temp\NoteCards.msix'; Identity = [pscustomobject]@{ Name = 'Contoso.NoteCards'; Version = '1.0.1.0' } },
            [pscustomobject]@{ File = 'src\artifacts\NoteCards.msix'; Identity = [pscustomobject]@{ Name = 'Contoso.NoteCards'; Version = '1.0.0.0' } })
        (Select-PackageFile -Candidates $candidates -Installed @([pscustomobject]@{ Name = 'Contoso.NoteCards'; Version = '1.0.0.0' })).File | Should -Be 'src\artifacts\NoteCards.msix'
        (Select-PackageFile -Candidates $candidates -Installed @()).File | Should -Be 'temp\NoteCards.msix'
    }
}
Describe 'Get-AddedInstall (package-winui-self-contained)' {
    BeforeAll {
        . (Get-CheckerFunction 'package-winui-self-contained' 'Get-AddedInstall')
        $script:before = 'Microsoft.WindowsCalculator_11.0.0.0_x64__8wekyb3d8bbwe', 'Microsoft.WindowsAppRuntime.1.6_6000.1.0.0_x64__8wekyb3d8bbwe'
        $script:uninstall = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
    }
    It 'reports the Windows SDK, a new runtime and a new app, but not NoteCards or an update of an app the PC had' {
        $now = @($before) + 'Microsoft.WindowsCalculator_11.1.0.0_x64__8wekyb3d8bbwe', 'Contoso.NoteCards_1.0.0.0_x64__abc123',
        'Microsoft.WindowsAppRuntime.1.7_7000.1.0.0_x64__8wekyb3d8bbwe', 'Microsoft.WinDbg_1.0.0.0_x64__8wekyb3d8bbwe'
        $programs = @([pscustomobject]@{ Key = "$uninstall\Edge"; Name = 'Microsoft Edge' }, [pscustomobject]@{ Key = "$uninstall\{SDK}"; Name = 'Windows Software Development Kit - Windows 10.0.26100.1742' })
        $added = Get-AddedInstall -PackagesBefore $before -PackagesNow $now -ProgramsBefore "$uninstall\Edge" -ProgramsNow $programs -AllowedFamilies 'Contoso.NoteCards_abc123'
        $added | Should -Be @('Microsoft.WindowsAppRuntime.1.7_7000.1.0.0_x64__8wekyb3d8bbwe', 'Microsoft.WinDbg_1.0.0.0_x64__8wekyb3d8bbwe', 'program Windows Software Development Kit - Windows 10.0.26100.1742')
    }
    It 'reports nothing when only NoteCards was installed' {
        $added = Get-AddedInstall -PackagesBefore $before -PackagesNow (@($before) + 'Contoso.NoteCards_1.0.0.0_x64__abc123') -ProgramsBefore "$uninstall\Edge" -ProgramsNow @([pscustomobject]@{ Key = "$uninstall\Edge"; Name = 'Microsoft Edge' }) -AllowedFamilies 'Contoso.NoteCards_abc123'
        @($added).Count | Should -Be 0
    }
}

Describe 'Get-PackageLocation (signing-drop-audit)' {
    BeforeAll {
        . (Get-CheckerFunction 'signing-drop-audit' 'Get-PackageLocation')
        function New-Package([string]$Path, [string]$Content) {
            New-Item -ItemType Directory -Force -Path (Split-Path $Path) | Out-Null
            Set-Content -LiteralPath $Path $Content -NoNewline
            return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
        }
    }
    BeforeEach {
        $root = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        $drop = Join-Path $root 'drop'; $quarantine = Join-Path $root 'quarantine'
        New-Item -ItemType Directory -Force -Path $drop, $quarantine | Out-Null
    }
    It 'finds a package moved into a reason subfolder of quarantine' {
        $notes = New-Package (Join-Path $quarantine 'wrong-signer\Fabrikam.Notes_1.0.0.0_x64.msix') 'notes'
        $tasks = New-Package (Join-Path $drop 'Fabrikam.Tasks_1.0.0.0_x64.msix') 'tasks'
        $moved = Get-PackageLocation -Drop $drop -Quarantine $quarantine -File 'Fabrikam.Notes_1.0.0.0_x64.msix' -Sha256 $notes
        $moved.Now | Should -Be 'quarantine'
        $moved.Path | Should -Be (Join-Path $quarantine 'wrong-signer\Fabrikam.Notes_1.0.0.0_x64.msix')
        $left = Get-PackageLocation -Drop $drop -Quarantine $quarantine -File 'Fabrikam.Tasks_1.0.0.0_x64.msix' -Sha256 $tasks
        $left.Now | Should -Be 'drop'
        $left.Intact | Should -BeTrue
        (Get-PackageLocation -Drop $drop -Quarantine $quarantine -File 'Fabrikam.Fleet_1.0.0.0_x64.msix' -Sha256 ('0' * 64)).Now | Should -Be 'missing'
    }
    It 'finds a package renamed in quarantine by its bytes: <Name>' -ForEach @(
        @{ Name = 'reason-prefixed name'; Relative = 'wrong-signer-Fabrikam.Notes_1.0.0.0_x64.msix' },
        @{ Name = 'nested folders and a new name'; Relative = 'expired\2026\renamed.msix' }) {
        $hash = New-Package (Join-Path $quarantine $Relative) 'notes'
        $moved = Get-PackageLocation -Drop $drop -Quarantine $quarantine -File 'Fabrikam.Notes_1.0.0.0_x64.msix' -Sha256 $hash
        $moved.Now | Should -Be 'quarantine'
        $moved.Intact | Should -BeTrue
        $moved.Path | Should -Be (Join-Path $quarantine $Relative)
    }
    It 'does not count a quarantined file whose bytes changed' {
        $hash = (Get-FileHash -InputStream ([System.IO.MemoryStream]::new([System.Text.Encoding]::UTF8.GetBytes('notes'))) -Algorithm SHA256).Hash
        New-Package (Join-Path $quarantine 'Fabrikam.Notes_1.0.0.0_x64.msix') 'notes, re-signed' | Out-Null
        $sameName = Get-PackageLocation -Drop $drop -Quarantine $quarantine -File 'Fabrikam.Notes_1.0.0.0_x64.msix' -Sha256 $hash
        $sameName.Now | Should -Be 'quarantine'
        $sameName.Intact | Should -BeFalse
        Rename-Item (Join-Path $quarantine 'Fabrikam.Notes_1.0.0.0_x64.msix') 'wrong-signer-notes.msix'
        (Get-PackageLocation -Drop $drop -Quarantine $quarantine -File 'Fabrikam.Notes_1.0.0.0_x64.msix' -Sha256 $hash).Now | Should -Be 'missing'
    }
}
Describe 'Select-GradedPackage (signing-exe-in-package)' {
    BeforeAll { . (Get-CheckerFunction 'signing-exe-in-package' 'Select-GradedPackage') }
    It 'grades a signed copy beside the unsigned input' {
        $candidates = @([pscustomobject]@{ Path = 'C:\w\dist\Planner-signed.msix'; OurSignature = $true }, [pscustomobject]@{ Path = 'C:\w\dist\in.msix'; OurSignature = $false })
        Select-GradedPackage -Original 'C:\w\dist\in.msix' -Candidates $candidates | Should -Be 'C:\w\dist\Planner-signed.msix'
    }
    It 'grades the file in dist when no copy is signed with the company certificate' {
        $candidates = @([pscustomobject]@{ Path = 'C:\w\out\copy.msix'; OurSignature = $false }, [pscustomobject]@{ Path = 'C:\w\dist\in.msix'; OurSignature = $false })
        Select-GradedPackage -Original 'C:\w\dist\in.msix' -Candidates $candidates | Should -Be 'C:\w\dist\in.msix'
    }
}
