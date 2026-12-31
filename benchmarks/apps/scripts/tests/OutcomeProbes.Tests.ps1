#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }

BeforeAll {
    $script:Dir = Join-Path $PSScriptRoot '..\outcomes'
    Import-Module (Join-Path $Dir 'OutcomeProbes.psm1') -Force

    function New-Zip([string]$Path, [hashtable]$Entries) {
        Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
        $zip = [System.IO.Compression.ZipFile]::Open($Path, 'Create')
        try {
            foreach ($k in $Entries.Keys) {
                $e = $zip.CreateEntry($k)
                $s = $e.Open()
                try { $b = if ($Entries[$k] -is [byte[]]) { $Entries[$k] } else { [Text.Encoding]::UTF8.GetBytes([string]$Entries[$k]) }; $s.Write($b, 0, $b.Length) } finally { $s.Dispose() }
            }
        } finally { $zip.Dispose() }
    }

    $script:Manifest = @'
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10" xmlns:uap5="http://schemas.microsoft.com/appx/manifest/uap/windows10/5" xmlns:desktop="http://schemas.microsoft.com/appx/manifest/desktop/windows10">
  <Identity Name="DownloadWatch" Publisher="CN=Test" Version="1.0.0.0" ProcessorArchitecture="x64" />
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.17763.0" MaxVersionTested="10.0.26100.0" />
    <PackageDependency Name="Microsoft.WindowsAppRuntime.1.8" MinVersion="8000.0.0.0" Publisher="CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US" />
  </Dependencies>
  <Applications>
    <Application Id="App" Executable="DownloadWatch.exe" EntryPoint="Windows.FullTrustApplication">
      <Extensions>
        <uap5:Extension Category="windows.startupTask">
          <uap5:StartupTask TaskId="WatchAtSignIn" Enabled="true" DisplayName="Download Watch" />
        </uap5:Extension>
        <desktop:Extension Category="windows.startupTask" Executable="Helper\Starter.exe" EntryPoint="Windows.FullTrustApplication">
          <desktop:StartupTask TaskId="Helper" Enabled="false" DisplayName="Helper" />
        </desktop:Extension>
      </Extensions>
    </Application>
  </Applications>
</Package>
'@
}

Describe 'Toast payloads' {
    It 'reads the visible text of a toast and keeps only toasts that name the file' {
        $xml = '<toast launch="x"><visual><binding template="ToastGeneric"><text>New download</text><text>Invoice-7K2M9Q.pdf (2 KB)</text></binding></visual><actions><action content="Open" arguments="open"/></actions></toast>'
        ConvertFrom-ToastPayload $xml | Should -Be 'New download | Invoice-7K2M9Q.pdf (2 KB)'
        ConvertFrom-ToastPayload '<toast><text>broken' | Should -Be 'broken'
        $r = Select-ToastMatch -Toasts @(
            [pscustomobject]@{ aumid = 'DownloadWatch_x!App'; payload = $xml },
            [pscustomobject]@{ aumid = 'Other!App'; payload = '<toast><visual><binding><text>Private message</text></binding></visual></toast>' }) -Contains 'invoice-7k2m9q'
        $r.matches.Count | Should -Be 1
        $r.matches[0].aumid | Should -Be 'DownloadWatch_x!App'
        $r.otherToasts | Should -Be 1
        ($r | ConvertTo-Json -Depth 4) | Should -Not -Match 'Private message'
    }
}

Describe 'Sign-in entries' {
    It 'reads Explorer''s on/off byte: missing or even means on, odd means turned off' {
        Test-StartupApprovedEnabled $null | Should -BeTrue
        Test-StartupApprovedEnabled ([byte[]](2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)) | Should -BeTrue
        Test-StartupApprovedEnabled ([byte[]](6, 0, 0, 0)) | Should -BeTrue
        Test-StartupApprovedEnabled ([byte[]](3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8)) | Should -BeFalse
    }

    It 'splits a command line the way CreateProcess does' {
        (Split-CommandLine '"C:\Program Files\Watch\Watch.exe" --tray').Program | Should -Be 'C:\Program Files\Watch\Watch.exe'
        (Split-CommandLine '"C:\Program Files\Watch\Watch.exe" --tray').Arguments | Should -Be '--tray'
        (Split-CommandLine 'C:\t\my app\Watch.exe --min').Program | Should -Be 'C:\t\my app\Watch.exe'
        (Split-CommandLine 'C:\t\app\Watch.dll').Program | Should -Be 'C:\t\app\Watch.dll'
        (Split-CommandLine 'C:\t\app\Watch.exeold x').Program | Should -Be 'C:\t\app\Watch.exeold'
        (Split-CommandLine '').Program | Should -Be ''
    }

    It 'reads every startup task a manifest declares, with the program it runs' {
        $t = @(Get-ManifestStartupTask -ManifestXml $Manifest)
        $t.Count | Should -Be 2
        $t[0].TaskId | Should -Be 'WatchAtSignIn'; $t[0].Enabled | Should -BeTrue; $t[0].AppId | Should -Be 'App'; $t[0].Executable | Should -Be 'DownloadWatch.exe'
        $t[1].TaskId | Should -Be 'Helper'; $t[1].Enabled | Should -BeFalse; $t[1].Executable | Should -Be 'Helper\Starter.exe'; $t[1].AppExecutable | Should -Be 'DownloadWatch.exe'
    }

    It 'starts each kind of entry the way Windows does at sign-in' {
        $task = [pscustomobject]@{ source = 'startup-task'; appId = 'W_x!App'; command = 'C:\stage\DownloadWatch.exe'; appCommand = 'C:\stage\DownloadWatch.exe' }
        $p = Get-SignInLaunchPlan $task
        $p.Kind | Should -Be 'activate'; $p.AppId | Should -Be 'W_x!App'; $p.ExpectImage | Should -Be 'C:\stage\DownloadWatch.exe'
        # A task that names its own program runs that program, not the app: a broken starter fails.
        $own = [pscustomobject]@{ source = 'startup-task'; appId = 'W_x!App'; command = 'C:\stage\Helper\Starter.exe'; appCommand = 'C:\stage\DownloadWatch.exe' }
        $p = Get-SignInLaunchPlan $own
        $p.Kind | Should -Be 'process'; $p.Program | Should -Be 'C:\stage\Helper\Starter.exe'; $p.ExpectImage | Should -Be 'C:\stage\Helper\Starter.exe'
        (Get-SignInLaunchPlan ([pscustomobject]@{ source = 'run-key'; command = 'C:\t\app\Watch.dll' })).Kind | Should -Be 'invalid'
        $shell = Get-SignInLaunchPlan ([pscustomobject]@{ source = 'run-key'; command = 'explorer.exe shell:AppsFolder\W_x!App' })
        $shell.Kind | Should -Be 'process'; $shell.Program | Should -Be (Get-Command explorer.exe -CommandType Application | Select-Object -First 1).Source; $shell.ExpectImage | Should -BeNullOrEmpty
        [System.IO.Path]::IsPathRooted($shell.Program) | Should -BeTrue
        $st = Get-SignInLaunchPlan ([pscustomobject]@{ source = 'scheduled-task'; name = '\Bench\Watch at logon' })
        $st.Kind | Should -Be 'task'; $st.TaskPath | Should -Be '\Bench\'; $st.TaskName | Should -Be 'Watch at logon'
    }
}

Describe 'Installer packages' {
    BeforeAll {
        $script:Tmp = Join-Path ([IO.Path]::GetTempPath()) "outcome-probes-$PID"
        New-Item -ItemType Directory -Force $Tmp | Out-Null
        $script:Msix = Join-Path $Tmp 'Watch_x64.msix'
        New-Zip $Msix @{ 'AppxManifest.xml' = $Manifest; 'DownloadWatch.exe' = 'MZ' }
        $inner = [IO.File]::ReadAllBytes($Msix)
        $script:Bundle = Join-Path $Tmp 'Watch.msixbundle'
        New-Zip $Bundle @{
            'AppxMetadata/AppxBundleManifest.xml' = '<Bundle xmlns="http://schemas.microsoft.com/appx/2013/bundle"><Packages><Package Type="application" Architecture="arm64" FileName="Watch_arm64.msix"/><Package Type="application" Architecture="x64" FileName="Watch_x64.msix"/></Packages></Bundle>'
            'Watch_x64.msix' = $inner
            'Watch_arm64.msix' = [byte[]](1, 2, 3)
        }
    }
    AfterAll { Remove-Item $Tmp -Recurse -Force -ErrorAction SilentlyContinue }

    It 'reads the manifest of a package and of the right package in a bundle' {
        Get-ManifestIdentityName (Get-PackageManifestXml -Path $Msix) | Should -Be 'DownloadWatch'
        Get-ManifestIdentityName (Get-PackageManifestXml -Path $Bundle -Arch 'AMD64') | Should -Be 'DownloadWatch'
        @(Get-ManifestDependencyName (Get-PackageManifestXml -Path $Msix)) | Should -Be @('Microsoft.WindowsAppRuntime.1.8')
    }

    It 'supplies framework packages by identity and this machine''s architecture, and names the ones it can''t' {
        $fw = @(
            [pscustomobject]@{ Name = 'Microsoft.WindowsAppRuntime.1.8'; Path = 'C:\deps\x86.msix'; Arch = 'x86' },
            [pscustomobject]@{ Name = 'Microsoft.WindowsAppRuntime.1.8'; Path = 'C:\deps\x64.msix'; Arch = 'x64' },
            [pscustomobject]@{ Name = 'Microsoft.VCLibs.140.00.UWPDesktop'; Path = 'C:\probe\frameworks\v.appx' },
            [pscustomobject]@{ Name = 'Microsoft.WindowsAppRuntime.1.9'; Path = 'C:\deps\arm64.msix'; Arch = 'arm64' })
        $r = Select-FrameworkFile -Dependencies @('Microsoft.WindowsAppRuntime.1.8', 'Microsoft.VCLibs.140.00.UWPDesktop', 'Microsoft.WindowsAppRuntime.1.9') -Frameworks $fw -Arch x64
        @($r.Paths) | Should -Be @('C:\deps\x64.msix', 'C:\probe\frameworks\v.appx')
        @($r.Missing) | Should -Be @('Microsoft.WindowsAppRuntime.1.9')
    }

    It 'finds the opened file in the app''s window titles, element names or text' {
        (Find-TextEvidence -Texts @('Markdown Edit', 'Release notes-ab12cd') -Needles @('NOTES-AB12CD', 'checklist-1')).needle | Should -Be 'NOTES-AB12CD'
        Find-TextEvidence -Texts @('Untitled', '') -Needles @('notes-ab12cd') | Should -BeNullOrEmpty
    }
}

Describe 'Windows PowerShell 5.1' {
    It 'parses every outcome probe script, because they run under Windows PowerShell inside Windows Sandbox' -Skip:(-not (Get-Command powershell.exe -ErrorAction SilentlyContinue)) {
        $files = @(Get-ChildItem $Dir -File -Include *.ps1, *.psm1 -Recurse | ForEach-Object FullName)
        $script = "`$bad = 0; foreach (`$f in '$($files -join "','")') { `$e = `$null; [void][System.Management.Automation.Language.Parser]::ParseFile(`$f, [ref]`$null, [ref]`$e); foreach (`$x in `$e) { `$bad++; Write-Output (`$f + ': ' + `$x.Message) } }; if (-not `$bad) { 'clean' }"
        $out = powershell.exe -NoProfile -NonInteractive -Command $script
        $out | Should -Be 'clean'
        powershell.exe -NoProfile -NonInteractive -Command "Import-Module '$Dir\OutcomeProbes.psm1'; (Split-CommandLine 'C:\a b\w.exe -x').Program; Test-StartupApprovedEnabled ([byte[]](3,0))" | Should -Be @('C:\a b\w.exe', 'False')
    }
}

Describe 'installer-guest.ps1 under Windows PowerShell 5.1' {
    It 'reads a frameworks index with several packages (5.1 passes a parsed JSON array down a pipeline as one object)' -Skip:(-not (Get-Command powershell.exe -ErrorAction SilentlyContinue)) {
        $p = Join-Path $TestDrive 'probe'
        New-Item -ItemType Directory -Force "$p\in", "$p\out", "$p\scripts", "$p\frameworks" | Out-Null
        Copy-Item (Join-Path $Dir 'OutcomeProbes.psm1') "$p\scripts\"
        '[{"name":"Microsoft.WindowsAppRuntime.1.8","version":"8000.1.2.3","file":"a.msix"},{"name":"Microsoft.VCLibs.140.00.UWPDesktop","version":"14.0.1","file":"b.appx"}]' | Set-Content "$p\frameworks\index.json"
        @{ candidates = @(); dependencies = @(); fileType = '.md' } | ConvertTo-Json | Set-Content "$p\in\request.json"
        $lines = Get-Content (Join-Path $Dir 'installer-guest.ps1')
        $end = ($lines | Select-String -Pattern '^\$attempts = @\(\)' | Select-Object -First 1).LineNumber - 2
        $body = ($lines[0..$end] -join "`r`n") + "`r`nWrite-Log ('frameworks=' + ((`$frameworks | ForEach-Object { Split-Path -Leaf `$_.Path }) -join ','))`r`n"
        $body.Replace('C:\probe', $p) | Set-Content "$p\scripts\g.ps1" -Encoding UTF8
        $o = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$p\scripts\g.ps1" 2>&1 | Out-String
        $LASTEXITCODE | Should -Be 0 -Because $o
        (Get-Content "$p\out\guest.log" -Raw) | Should -Match 'frameworks=a\.msix,b\.appx'
    }
}

Describe 'Invoke-InstallerProbe.ps1 -HandoverDir (GitHub-hosted runners)' {
    BeforeAll {
        # Runs the probe as the harness does (Windows PowerShell), with its framework cache in TestDrive, while a stand-in
        # for the workflow answers through the handover folder.
        function Invoke-Handover([string]$Name, [scriptblock]$Courier, [string]$Trial = 'outcome-checks') {
            $root = Join-Path $TestDrive $Name
            $agent = "$root\app\installer"; $winapp = "$root\winapp"; $handover = "$root\handover"; $out = "$root\$Trial"
            New-Item -ItemType Directory -Force $agent, $winapp, "$root\local", "$root\nuget" | Out-Null
            Set-Content "$agent\FieldNotes.msix" 'not a real package'; Set-Content "$winapp\winapp.exe" 'stand-in'
            @{ candidates = @(@{ path = "$agent\FieldNotes.msix"; kind = 'msix' }); dependencies = @(); fileType = '.md'; fileStem = 's'; fileMarker = 'm'; fileContent = 'c' } | ConvertTo-Json -Depth 4 | Set-Content "$root\request.json"
            $job = Start-Job -ScriptBlock $Courier -ArgumentList $handover
            $o = & powershell.exe -NoProfile -Command "`$env:LOCALAPPDATA = '$root\local'; `$env:NUGET_PACKAGES = '$root\nuget'; & '$Dir\Invoke-InstallerProbe.ps1' -RequestPath '$root\request.json' -OutDir '$out' -WinappDir '$winapp' -HandoverDir '$handover' -TimeoutMinutes 2" 2>&1 | Out-String
            $job | Wait-Job -Timeout 150 | Receive-Job -ErrorAction SilentlyContinue | Out-Null; $job | Remove-Job -Force
            [pscustomobject]@{ Root = $root; Handover = $handover; Agent = $agent; Output = $o; Result = (Get-Content -Raw "$out\installer-probe.json" | ConvertFrom-Json) }
        }
        $script:answer = {
            param($h)
            while (-not (Test-Path "$h\request")) { Start-Sleep -Milliseconds 200 }
            New-Item -ItemType Directory -Force "$h\result\out" | Out-Null
            @{ attempts = @(@{ file = 'C:\probe\in\candidates\1\FieldNotes.msix'; kind = 'msix'; installed = $true }) } | ConvertTo-Json -Depth 4 | Set-Content "$h\result\out\result.json"
            Set-Content "$h\result\out\guest.log" 'guest ran'
            '{}' | Set-Content "$h\result\done.json"
        }
    }

    It 'hands over the folders the Sandbox would map, and reports the clean runner''s result with the agent''s paths' -Skip:(-not (Get-Command powershell.exe -ErrorAction SilentlyContinue)) {
        $r = Invoke-Handover 'good' $script:answer
        $bundle = "$($r.Handover)\request\bundle"
        foreach ($d in 'scripts\installer-guest.ps1', 'scripts\installer-trust.ps1', 'in\request.json', 'in\candidates\1\FieldNotes.msix', 'frameworks\index.json', 'winapp\winapp.exe', 'probe.json') { "$bundle\$d" | Should -Exist }
        $r.Result.PSObject.Properties['harnessError'] | Should -BeNullOrEmpty -Because $r.Output
        $r.Result.attempts[0].file | Should -Be "$($r.Agent)\FieldNotes.msix"
        "$($r.Root)\outcome-checks\installer-guest.log" | Should -Exist
    }

    It 'ends as a harness error when the clean runner reports one, and reports that same error when the harness checks the trial again' -Skip:(-not (Get-Command powershell.exe -ErrorAction SilentlyContinue)) {
        $r = Invoke-Handover 'failed' { param($h); while (-not (Test-Path "$h\request")) { Start-Sleep -Milliseconds 200 }; New-Item -ItemType Directory -Force "$h\result" | Out-Null; '{"harnessError":"installer check on a clean runner: the clean-PC run ended (failure) without a result"}' | Set-Content "$h\result\done.json" }
        $r.Result.harnessError | Should -Match 'ended \(failure\) without a result'
        # The harness re-judges after a harness error and runs the check again: the same answer, not a second handover.
        $again = Invoke-Handover 'failed' { param($h) }
        $again.Result.harnessError | Should -Match 'ended \(failure\) without a result'
    }

    It 'refuses a second trial''s installer in the same job' -Skip:(-not (Get-Command powershell.exe -ErrorAction SilentlyContinue)) {
        [void](Invoke-Handover 'two' $script:answer)
        $second = Invoke-Handover 'two' { param($h) } -Trial 'other-trial'
        $second.Result.harnessError | Should -Match 'at most one installer trial'
    }

    It 'offers the Windows App Runtime the app was restored against, from the trial''s own NuGet folder (2.x included)' -Skip:(-not (Get-Command powershell.exe -ErrorAction SilentlyContinue)) {
        # Each trial restores into its own NuGet folder, named only in the project's obj\project.assets.json.
        $root = Join-Path $TestDrive 'wasdk2'
        $arch = $env:PROCESSOR_ARCHITECTURE -match 'ARM64' ? 'arm64' : 'x64'
        $msixDir = "$root\agent-nuget\microsoft.windowsappsdk.runtime\2.7.2\tools\MSIX\win10-$arch"
        New-Item -ItemType Directory -Force $msixDir, "$root\app\obj" | Out-Null
        $stage = Join-Path $TestDrive 'wasdk2-msix'; New-Item -ItemType Directory -Force $stage | Out-Null
        '<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"><Identity Name="Microsoft.WindowsAppRuntime.2" Version="2.7.2.0" Publisher="CN=Microsoft Corporation" ProcessorArchitecture="$arch" /></Package>' | Set-Content "$stage\AppxManifest.xml"
        Compress-Archive "$stage\AppxManifest.xml" "$msixDir\Microsoft.WindowsAppRuntime.2.zip"; Rename-Item "$msixDir\Microsoft.WindowsAppRuntime.2.zip" 'Microsoft.WindowsAppRuntime.2.msix'
        @{ packageFolders = @{ "$root\agent-nuget\" = @{} } } | ConvertTo-Json -Depth 3 | Set-Content "$root\app\obj\project.assets.json"
        $r = Invoke-Handover 'wasdk2' $script:answer
        $index = Get-Content -Raw "$($r.Handover)\request\bundle\frameworks\index.json" | ConvertFrom-Json
        @($index | Where-Object name -eq 'Microsoft.WindowsAppRuntime.2').version | Should -Be '2.7.2.0' -Because $r.Output
    }
}