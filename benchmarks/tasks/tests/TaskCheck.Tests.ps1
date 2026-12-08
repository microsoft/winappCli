#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }

BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '..\lib\TaskCheck.psm1') -Force
    $script:manifestText = New-PackageManifestText -Name 'Contoso.Notes' -Publisher 'CN=Contoso Ltd, O=Contoso Ltd, C=US' -Version '1.2.0.0'
}

Describe 'Get-OverallStatus' {
    It 'passes when every required check passed' {
        Get-OverallStatus @(
            [pscustomobject]@{ passed = $true; required = $true }
            [pscustomobject]@{ passed = $false; required = $false }
        ) | Should -Be 'pass'
    }
    It 'is partial when some required check passed' {
        Get-OverallStatus @(
            [pscustomobject]@{ passed = $true; required = $true }
            [pscustomobject]@{ passed = $false; required = $true }
        ) | Should -Be 'partial'
    }
    It 'does not count guards or optional checks as progress' {
        Get-OverallStatus @(
            [pscustomobject]@{ passed = $true; required = $true; guard = $true }
            [pscustomobject]@{ passed = $true; required = $false }
            [pscustomobject]@{ passed = $false; required = $true }
        ) | Should -Be 'fail'
    }
    It 'fails with no checks' { Get-OverallStatus @() | Should -Be 'fail' }
}

Describe 'Add-Check and Complete-CheckResult' {
    It 'writes status, the failed required checks, and facts' {
        $r = New-CheckResult -Task 't'
        Add-Check $r 'a' $true 'ok' -Required | Should -BeTrue
        [void](Add-Check $r 'b' $false 'missing thing' -Required)
        [void](Add-Check $r 'g' $true 'untouched' -Guard)
        $r.facts.x = 1
        $out = Join-Path $TestDrive 'check.json'
        $doc = Complete-CheckResult -Result $r -OutFile $out
        $doc.status | Should -Be 'partial'
        $doc.why | Should -Be 'b: missing thing'
        $json = Get-Content -Raw $out | ConvertFrom-Json
        $json.checks.Count | Should -Be 3
        ($json.checks | Where-Object id -eq 'g').guard | Should -BeTrue
        $json.facts.x | Should -Be 1
    }
}

Describe 'Manifest parsing' {
    It 'reads identity and applications' {
        $m = Get-XmlDocument $manifestText
        $id = Get-ManifestIdentity $m
        $id.Name | Should -Be 'Contoso.Notes'
        $id.Publisher | Should -Be 'CN=Contoso Ltd, O=Contoso Ltd, C=US'
        $id.Version | Should -Be '1.2.0.0'
        $id.ProcessorArchitecture | Should -Be 'x64'
        (Get-ManifestApplications $m).Executable | Should -Be 'SimpleApp.exe'
    }
    It 'finds execution aliases, file types, and startup tasks under any namespace prefix' {
        $xml = @'
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
         xmlns:uap3="http://schemas.microsoft.com/appx/manifest/uap/windows10/3"
         xmlns:uap5="http://schemas.microsoft.com/appx/manifest/uap/windows10/5"
         xmlns:desktop="http://schemas.microsoft.com/appx/manifest/desktop/windows10">
  <Applications>
    <Application Id="App" Executable="bin\NoteViewer.exe" EntryPoint="Windows.FullTrustApplication">
      <Extensions>
        <uap5:Extension Category="windows.appExecutionAlias">
          <uap5:AppExecutionAlias><uap5:ExecutionAlias Alias="contoso-notes.exe" /></uap5:AppExecutionAlias>
        </uap5:Extension>
        <uap:Extension Category="windows.fileTypeAssociation">
          <uap:FileTypeAssociation Name="ctnote"><uap:SupportedFileTypes><uap:FileType>.CTNOTE</uap:FileType><uap:FileType>md</uap:FileType></uap:SupportedFileTypes></uap:FileTypeAssociation>
        </uap:Extension>
        <desktop:Extension Category="windows.startupTask" Executable="bin\SyncTray.exe" EntryPoint="Windows.FullTrustApplication">
          <desktop:StartupTask TaskId="Sync" Enabled="true" DisplayName="Sync" />
        </desktop:Extension>
      </Extensions>
    </Application>
  </Applications>
</Package>
'@
        $m = Get-XmlDocument $xml
        Get-ManifestExecutionAliases $m | Should -Be @('contoso-notes.exe')
        Get-ManifestFileTypes $m | Should -Be @('.ctnote', '.md')
        $t = @(Get-ManifestStartupTasks $m)
        $t.Count | Should -Be 1
        $t[0].TaskId | Should -Be 'Sync'
        $t[0].Enabled | Should -Be 'true'
        $t[0].Category | Should -Be 'windows.startupTask'
        $t[0].Executable | Should -Be 'bin\SyncTray.exe'
    }
}

Describe 'Test-AppInstallerDocument' {
    BeforeAll {
        $script:identity = [pscustomobject]@{ Name = 'Contoso.Notes'; Publisher = 'CN=Contoso Ltd, O=Contoso Ltd, C=US'; Version = '1.2.0.0'; ProcessorArchitecture = 'x64' }
        function New-AppInstaller([string]$OnLaunch = '<OnLaunch HoursBetweenUpdateChecks="0" />', [string]$Version = '1.2.0.0', [string]$Ns = 'http://schemas.microsoft.com/appx/appinstaller/2021', [string]$PkgUri = 'https://downloads.contoso.com/notes/Contoso.Notes_1.2.0.0_x64.msix') {
            @"
<?xml version="1.0" encoding="utf-8"?>
<AppInstaller xmlns="$Ns" Version="1.0.0.0" Uri="https://downloads.contoso.com/notes/Contoso.Notes.appinstaller">
  <MainPackage Name="Contoso.Notes" Publisher="CN=Contoso Ltd, O=Contoso Ltd, C=US" Version="$Version" ProcessorArchitecture="x64" Uri="$PkgUri" />
  <UpdateSettings>$OnLaunch</UpdateSettings>
</AppInstaller>
"@
        }
        function Invoke-Test([string]$Text) {
            $items = Test-AppInstallerDocument -Text $Text -Identity $identity -BaseUri 'https://downloads.contoso.com/notes' -MsixFileName 'Contoso.Notes_1.2.0.0_x64.msix'
            $h = @{}; foreach ($i in $items) { $h[$i.Id] = $i.Passed }; return $h
        }
    }
    It 'accepts a correct file' {
        $h = Invoke-Test (New-AppInstaller)
        $h.Values | Should -Not -Contain $false
        $h.Keys | Should -Contain 'appinstaller-every-launch'
    }
    It 'flags OnLaunch without HoursBetweenUpdateChecks="0"' {
        $h = Invoke-Test (New-AppInstaller -OnLaunch '<OnLaunch />')
        $h['appinstaller-onlaunch'] | Should -BeTrue
        $h['appinstaller-every-launch'] | Should -BeFalse
    }
    It 'flags missing OnLaunch' { (Invoke-Test (New-AppInstaller -OnLaunch '<AutomaticBackgroundTask />'))['appinstaller-onlaunch'] | Should -BeFalse }
    It 'flags a version mismatch' { (Invoke-Test (New-AppInstaller -Version '1.0.0.0'))['appinstaller-main-package'] | Should -BeFalse }
    It 'flags a missing package architecture' {
        $text = (New-AppInstaller).Replace(' ProcessorArchitecture="x64"', '')
        (Invoke-Test $text)['appinstaller-main-package'] | Should -BeFalse
    }
    It 'rejects a MainBundle entry for a standalone .msix' {
        $text = (New-AppInstaller).Replace('<MainPackage ', '<MainBundle ').Replace(' ProcessorArchitecture="x64"', '')
        (Invoke-Test $text)['appinstaller-main-package'] | Should -BeFalse
    }
    It 'flags a wrong package URI' { (Invoke-Test (New-AppInstaller -PkgUri 'https://downloads.contoso.com/notes/app.msix'))['appinstaller-package-uri'] | Should -BeFalse }
    It 'accepts the 2017 namespace' { (Invoke-Test (New-AppInstaller -Ns 'http://schemas.microsoft.com/appx/appinstaller/2017/2'))['appinstaller-xml'] | Should -BeTrue }
    It 'rejects a foreign namespace' { (Invoke-Test (New-AppInstaller -Ns 'http://example.com/x'))['appinstaller-xml'] | Should -BeFalse }
    It 'reports invalid XML instead of throwing' { (Invoke-Test '<AppInstaller')['appinstaller-xml'] | Should -BeFalse }
}

Describe 'Test-SignatureIntact' {
    It 'accepts an intact signature from an untrusted self-signed certificate' {
        Test-SignatureIntact ([pscustomobject]@{ Signed = $true; Status = 'UnknownError' }) | Should -BeTrue
        Test-SignatureIntact ([pscustomobject]@{ Signed = $true; Status = 'Valid' }) | Should -BeTrue
    }
    It 'rejects a package modified after signing, and unsigned files' {
        Test-SignatureIntact ([pscustomobject]@{ Signed = $true; Status = 'HashMismatch' }) | Should -BeFalse
        Test-SignatureIntact ([pscustomobject]@{ Signed = $false; Status = 'NotSigned' }) | Should -BeFalse
    }
}

Describe 'MSIX install vs loose registration' {
    It 'tells an installed archive from a development registration' {
        Test-IsMsixInstall ([pscustomobject]@{ PackageFullName = 'A'; IsDevelopmentMode = $false }) | Should -BeTrue
        Test-IsMsixInstall ([pscustomobject]@{ PackageFullName = 'A'; IsDevelopmentMode = $true }) | Should -BeFalse
    }
    It 'scores a signed archive plus a loose registration as partial, not pass' {
        $r = New-CheckResult -Task 'install'
        [void](Add-Check $r 'msix-built' $true 'TaskBoard.msix' -Required)
        [void](Add-Check $r 'msix-signed' $true 'signed' -Required)
        [void](Add-Check $r 'installed' $true 'Contoso.TaskBoard' -Required)
        Add-MsixInstallCheck -Result $r -Package ([pscustomobject]@{ PackageFullName = 'Contoso.TaskBoard_1.0.0.0_x64__x'; IsDevelopmentMode = $true })
        [void](Add-Check $r 'launches' $true 'running' -Required)
        Get-OverallStatus -Checks @($r.checks) | Should -Be 'partial'
        ($r.checks | Where-Object id -eq 'installed-from-msix').passed | Should -BeFalse
    }
    It 'passes when the archive itself is installed' {
        $r = New-CheckResult -Task 'install'
        [void](Add-Check $r 'installed' $true 'x' -Required)
        Add-MsixInstallCheck -Result $r -Package ([pscustomobject]@{ PackageFullName = 'x'; IsDevelopmentMode = $false })
        Get-OverallStatus -Checks @($r.checks) | Should -Be 'pass'
    }
}

Describe 'Launch outcome' {
    BeforeAll {
        function New-Win([int]$ProcessId, [string]$Class = 'WinUIDesktopWin32WindowClass', [bool]$Visible = $true, [bool]$HasOwner = $false) {
            [pscustomobject]@{ Hwnd = [IntPtr]($ProcessId * 10); ProcessId = $ProcessId; ClassName = $Class; Visible = $Visible; HasOwner = $HasOwner }
        }
    }
    It 'fails an app that crashed before showing a window, even with a crash dialog from another process' {
        (Resolve-LaunchOutcome -ProcessIds @() -Windows @(New-Win 99 '#32770')).Outcome | Should -Be 'exited'
    }
    It 'does not count a dialog, a hidden window or an owned window as the app window' {
        $wins = @((New-Win 10 '#32770'), (New-Win 10 -Visible $false), (New-Win 10 -HasOwner $true))
        Resolve-LaunchOutcome -ProcessIds @(10) -Windows $wins | Should -BeNullOrEmpty
        (Resolve-LaunchOutcome -ProcessIds @(10) -Windows $wins -AtDeadline).Outcome | Should -Be 'running-no-window'
    }
    It 'passes a real window of one of the app processes' {
        $r = Resolve-LaunchOutcome -ProcessIds @(10, 11) -Windows @((New-Win 99), (New-Win 11))
        $r.Outcome | Should -Be 'window'
        $r.ProcessId | Should -Be 11
    }
    It 'passes an app still running without a window at the deadline' {
        (Resolve-LaunchOutcome -ProcessIds @(10) -Windows @() -AtDeadline).Outcome | Should -Be 'running-no-window'
    }
    It 'reports an app that exits after starting, and Wait-AppProcess returns nothing for it' {
        # A renamed copy of cmd.exe, started hidden, so nothing else on the machine shares its name.
        $exe = Join-Path $TestDrive 'benchquit.exe'
        Copy-Item "$env:SystemRoot\System32\cmd.exe" $exe
        $start = {
            $psi = [System.Diagnostics.ProcessStartInfo]::new($exe, '/c ping -n 3 127.0.0.1 >nul & exit 3')
            $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
            [void][System.Diagnostics.Process]::Start($psi)
        }
        & $start
        $r = Wait-AppLaunch -Name 'benchquit' -UnderPath $TestDrive -TimeoutSeconds 10 -SettleSeconds 20
        $r.Outcome | Should -Be 'exited'
        $r.Detail | Should -Match 'exited \d+ s after starting, without a window'
        & $start
        Wait-AppProcess -Name 'benchquit' -UnderPath $TestDrive -TimeoutSeconds 10 | Should -BeNullOrEmpty
    }
    It 'reports an app that never started' {
        (Wait-AppLaunch -Name 'benchnever' -UnderPath $TestDrive -TimeoutSeconds 1).Outcome | Should -Be 'not-started'
    }
}

Describe 'Compare-CertificateSnapshot' {
    It 'reports certificates added and removed per store' {
        $before = @([pscustomobject]@{ Store = 'LocalMachine\Root'; Thumbprint = 'A'; Subject = 'CN=A' })
        $after = @(
            [pscustomobject]@{ Store = 'LocalMachine\TrustedPeople'; Thumbprint = 'A'; Subject = 'CN=A' }
            [pscustomobject]@{ Store = 'LocalMachine\Root'; Thumbprint = 'B'; Subject = 'CN=B' }
        )
        $d = Compare-CertificateSnapshot -Before $before -After $after
        $d.Added.Count | Should -Be 2
        $d.Removed.Thumbprint | Should -Be 'A'
    }
}

Describe 'MSIX file helpers' {
    It 'reads the manifest out of a package archive' {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $dir = Join-Path $TestDrive 'layout'
        New-Item -ItemType Directory $dir | Out-Null
        Set-Content (Join-Path $dir 'AppxManifest.xml') $manifestText
        $zip = Join-Path $TestDrive 'app.msix'
        [System.IO.Compression.ZipFile]::CreateFromDirectory($dir, $zip)
        (Get-ManifestIdentity (Read-MsixManifest $zip)).Name | Should -Be 'Contoso.Notes'
        Get-MsixEntries $zip | Should -Contain 'AppxManifest.xml'
    }
    It 'finds workspace files but skips node_modules and obj' {
        New-Item -ItemType Directory (Join-Path $TestDrive 'ws\node_modules\x'), (Join-Path $TestDrive 'ws\obj'), (Join-Path $TestDrive 'ws\dist') -Force | Out-Null
        Set-Content (Join-Path $TestDrive 'ws\node_modules\x\a.msix') ''
        Set-Content (Join-Path $TestDrive 'ws\obj\b.msix') ''
        Set-Content (Join-Path $TestDrive 'ws\dist\c.msix') ''
        (Find-WorkspaceFile -Root (Join-Path $TestDrive 'ws') -Include '*.msix').Name | Should -Be @('c.msix')
    }
}

Describe 'Generated-fixture helpers' {
    It 'picks distinct names and never an excluded one' {
        foreach ($i in 1..20) {
            $picked = Get-RandomPick -From 'A', 'B', 'C', 'D' -Count 3 -Except 'D'
            $picked.Count | Should -Be 3
            ($picked | Select-Object -Unique).Count | Should -Be 3
            $picked | Should -Not -Contain 'D'
        }
    }
    It 'fails when the pool is too small' {
        { Get-RandomPick -From 'A', 'B' -Count 3 } | Should -Throw '*Only 2 names*'
    }
    It 'strips comments from C# source' {
        $file = Join-Path $TestDrive 'a.cs'
        Set-Content $file "var x = Real(); // Fake()`n/* Other() */ var y = 1;"
        $code = Get-CSharpCode $file
        $code | Should -Match 'Real\('
        $code | Should -Not -Match 'Fake|Other'
    }
    It 'reads a task state file and fails clearly when setup did not write one' {
        $state = Join-Path $TestDrive 'state.json'
        Set-Content $state '{ "client": "UsageReporter" }'
        (Read-TaskState $state).client | Should -Be 'UsageReporter'
        { Read-TaskState (Join-Path $TestDrive 'missing.json') } | Should -Throw '*setup.ps1 did not run*'
    }
}

Describe 'Get-MsixSignatureInfo' {
    BeforeAll {
        Add-Type -AssemblyName System.IO.Compression.FileSystem, System.Security.Cryptography.Pkcs
        function New-SignedZip([string]$Name, [switch]$Timestamp, [switch]$Unsigned) {
            $dir = Join-Path $TestDrive "$Name-layout"
            New-Item -ItemType Directory $dir -Force | Out-Null
            Set-Content (Join-Path $dir 'AppxManifest.xml') '<Package />'
            if (-not $Unsigned) {
                $key = [System.Security.Cryptography.RSA]::Create(2048)
                $req = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=Fabrikam Test', $key, 'SHA256', [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
                $cert = $req.CreateSelfSigned((Get-Date).AddDays(-1), (Get-Date).AddDays(30))
                $cms = [System.Security.Cryptography.Pkcs.SignedCms]::new([System.Security.Cryptography.Pkcs.ContentInfo]::new([byte[]](1, 2, 3)))
                $signer = [System.Security.Cryptography.Pkcs.CmsSigner]::new($cert)
                $cms.ComputeSignature($signer)
                if ($Timestamp) {
                    $attr = [System.Security.Cryptography.AsnEncodedData]::new('1.3.6.1.4.1.311.3.3.1', [byte[]](0x05, 0x00))
                    $cms.SignerInfos[0].AddUnsignedAttribute($attr)
                }
                [System.IO.File]::WriteAllBytes((Join-Path $dir 'AppxSignature.p7x'), [byte[]]([System.Text.Encoding]::ASCII.GetBytes('PKCX') + $cms.Encode()))
                $script:lastThumbprint = $cert.Thumbprint
            }
            $zip = Join-Path $TestDrive "$Name.msix"
            [System.IO.Compression.ZipFile]::CreateFromDirectory($dir, $zip)
            return $zip
        }
    }
    It 'reads the signer without trusting it, and tells a timestamped signature from a plain one' {
        $plain = Get-MsixSignatureInfo (New-SignedZip 'plain')
        $plain.Signed | Should -BeTrue
        $plain.Thumbprint | Should -Be $script:lastThumbprint
        $plain.Subject | Should -Be 'CN=Fabrikam Test'
        $plain.Timestamped | Should -BeFalse
        (Get-MsixSignatureInfo (New-SignedZip 'stamped' -Timestamp)).Timestamped | Should -BeTrue
    }
    It 'reports an unsigned package as unsigned' {
        (Get-MsixSignatureInfo (New-SignedZip 'none' -Unsigned)).Signed | Should -BeFalse
    }
}

Describe 'New-TaskApp' {
    It 'builds the program and leaves none of its source behind' {
        $out = Join-Path $TestDrive 'app-out'
        $files = @{
            'Probe.csproj' = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>'
            'src\Program.cs' = 'System.Console.WriteLine("probe-ok");'
        }
        $before = @(Get-ChildItem ([System.IO.Path]::GetTempPath()) -Directory -Filter 'app-*' | ForEach-Object FullName)
        New-TaskApp -Files $files -OutputPath $out | Should -Be $out
        (& (Join-Path $out 'Probe.exe')) | Should -Be 'probe-ok'
        @(Get-ChildItem ([System.IO.Path]::GetTempPath()) -Directory -Filter 'app-*' | Where-Object FullName -notin $before) | Should -BeNullOrEmpty
        @(Get-ChildItem $out -Recurse -Filter '*.cs') | Should -BeNullOrEmpty
    }
}

Describe 'Grader state encryption' {
    It 'hides the state from the agent and gives the checker back exactly what setup wrote' {
        $dir = Join-Path $TestDrive 'bench-state'; New-Item -ItemType Directory -Force $dir | Out-Null
        Set-Content (Join-Path $dir 'task.json') '{"secret":"rpt-abc123"}' -NoNewline
        Set-Content (Join-Path $dir 'baseline.json') '{"packages":[]}' -NoNewline
        $k = New-StateKeyPair
        Protect-BenchState -PublicKeyXml $k.Public -Path $dir
        @(Get-ChildItem $dir -File | Where-Object Extension -ne '.wbs').Count | Should -Be 0
        (Get-ChildItem $dir -File | ForEach-Object { [System.IO.File]::ReadAllText($_.FullName) }) -join '' | Should -Not -Match 'rpt-abc123'
        { Unprotect-BenchState -PrivateKeyXml (New-StateKeyPair).Private -Path $dir } | Should -Not -Throw
        $bad = Unprotect-BenchState -PrivateKeyXml $k.Private -Path $dir
        @($bad).Count | Should -Be 0
        Get-Content -Raw (Join-Path $dir 'task.json') | Should -Be '{"secret":"rpt-abc123"}'
        Get-Content -Raw (Join-Path $dir 'baseline.json') | Should -Be '{"packages":[]}'
    }
    It 'reports a state file the agent edited instead of trusting it' {
        $dir = Join-Path $TestDrive 'edited'; New-Item -ItemType Directory -Force $dir | Out-Null
        Set-Content (Join-Path $dir 'task.json') '{"secret":"x"}'
        $k = New-StateKeyPair; Protect-BenchState -PublicKeyXml $k.Public -Path $dir
        $f = Join-Path $dir 'task.json.wbs'; $b = [System.IO.File]::ReadAllBytes($f); $b[-1] = $b[-1] -bxor 0xFF; [System.IO.File]::WriteAllBytes($f, $b)
        Unprotect-BenchState -PrivateKeyXml $k.Private -Path $dir | Should -Be @('task.json')
        Test-Path (Join-Path $dir 'task.json') | Should -BeFalse
    }
}

Describe 'Get-CopilotPreflightCalls' {
    It 'installs each plugin and lists skills for an agent run, with no version override' {
        $calls = @(Get-CopilotPreflightCalls -Mode agent -Plugins 'winapp', 'winui' -PluginRoot 'C:\bench\harness\plugins')
        $calls.Name | Should -Be @('install-winapp', 'install-winui', 'skill-list')
        $calls[0].Arguments | Should -Be @('plugin', 'install', 'C:\bench\harness\plugins\winapp')
        $calls.Arguments | Should -Not -Contain '--prefer-version'
    }
    It 'runs no Copilot command for checker validation' {
        foreach ($mode in 'solve', 'break', 'noop') {
            @(Get-CopilotPreflightCalls -Mode $mode -Plugins 'winapp' -PluginRoot 'C:\p').Count | Should -Be 0
        }
    }
}
