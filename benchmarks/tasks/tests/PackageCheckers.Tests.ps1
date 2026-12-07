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
    BeforeAll { . (Get-CheckerFunction $Task 'Find-OutputFile') }
    It 'finds a package saved in Downloads as well as in the workspace, newest first' {
        $root = Join-Path $TestDrive $Task
        $files = [ordered]@{ 'ws\dist\a.msix' = -10; 'profile\Downloads\b.msix' = -1; 'profile\Downloads\node_modules\c.msix' = 0; 'profile\AppData\d.msix' = 0 }
        foreach ($f in $files.GetEnumerator()) {
            $p = Join-Path $root $f.Key
            New-Item -ItemType File -Force -Path $p | Out-Null
            (Get-Item $p).LastWriteTimeUtc = (Get-Date).ToUniversalTime().AddMinutes($f.Value)
        }
        $found = Find-OutputFile -Workspace (Join-Path $root 'ws') -Include '*.msix' -UserProfile (Join-Path $root 'profile')
        @($found | ForEach-Object Name) | Should -Be @('b.msix', 'a.msix')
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
    BeforeAll { . (Get-CheckerFunction 'signing-drop-audit' 'Get-PackageLocation') }
    It 'finds a package moved into a reason subfolder of quarantine' {
        $drop = Join-Path $TestDrive 'drop'; $quarantine = Join-Path $TestDrive 'quarantine'
        New-Item -ItemType File -Force -Path (Join-Path $quarantine 'wrong-signer\Fabrikam.Notes_1.0.0.0_x64.msix'), (Join-Path $drop 'Fabrikam.Tasks_1.0.0.0_x64.msix') | Out-Null
        $moved = Get-PackageLocation -Drop $drop -Quarantine $quarantine -File 'Fabrikam.Notes_1.0.0.0_x64.msix'
        $moved.Now | Should -Be 'quarantine'
        $moved.Path | Should -Be (Join-Path $quarantine 'wrong-signer\Fabrikam.Notes_1.0.0.0_x64.msix')
        (Get-PackageLocation -Drop $drop -Quarantine $quarantine -File 'Fabrikam.Tasks_1.0.0.0_x64.msix').Now | Should -Be 'drop'
        (Get-PackageLocation -Drop $drop -Quarantine $quarantine -File 'Fabrikam.Fleet_1.0.0.0_x64.msix').Now | Should -Be 'missing'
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
