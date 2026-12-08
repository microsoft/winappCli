#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
# Host-safe tests for the WinUI scenario helpers: they never start a WinUI app.

BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '..\lib\TaskCheck.psm1') -Force
    Import-Module (Join-Path $PSScriptRoot '..\lib\WinUICheck.psm1') -Force
}

Describe 'ConvertTo-PatternName' {
    It 'shortens UI Automation pattern names' {
        ConvertTo-PatternName 'InvokePatternIdentifiers.Pattern' | Should -Be 'Invoke'
        ConvertTo-PatternName 'SelectionItemPatternIdentifiers.Pattern' | Should -Be 'SelectionItem'
    }
}

Describe 'Get-UiaElements' {
    It 'returns nothing for a process without windows' {
        $p = Start-Process -FilePath "$env:SystemRoot\System32\cmd.exe" -ArgumentList '/c', 'ping -n 4 127.0.0.1 >nul' -WindowStyle Hidden -PassThru
        try { @(Get-UiaElements -ProcessId $p.Id).Count | Should -Be 0 }
        finally { try { $p.Kill($true) } catch { } }
    }
}

Describe 'Start-AppWindow' {
    It 'reports a missing executable instead of throwing' {
        $r = Start-AppWindow -Exe (Join-Path $TestDrive 'nope.exe') -TimeoutSeconds 1
        $r.Process | Should -BeNullOrEmpty
        $r.Detail | Should -Match 'no executable'
    }
    It 'reports an app that exits before showing a window, with its exit code' {
        $r = Start-AppWindow -Exe "$env:SystemRoot\System32\cmd.exe" -ArgumentList '/c', 'exit 3' -TimeoutSeconds 20
        $r.Process | Should -BeNullOrEmpty
        $r.Detail | Should -Match 'exited with code 0x00000003'
    }
    It 'reads the top-level windows with their class and owner' {
        $w = @(Get-TopLevelWindows)
        $w.Count | Should -BeGreaterThan 0
        $w[0].PSObject.Properties.Name | Should -Contain 'ClassName'
        $w[0].PSObject.Properties.Name | Should -Contain 'HasOwner'
    }
}

Describe 'Find-AppProject' {
    It 'prefers the named project and ignores build output' {
        $ws = Join-Path $TestDrive 'ws'
        New-Item -ItemType Directory -Force "$ws\src\Notes", "$ws\tests", "$ws\src\Notes\obj" | Out-Null
        'x' | Set-Content "$ws\tests\Notes.Tests.csproj"; 'x' | Set-Content "$ws\src\Notes\Notes.csproj"; 'x' | Set-Content "$ws\src\Notes\obj\Notes.csproj"
        (Find-AppProject -Workspace $ws -Name 'Notes').FullName | Should -Be "$ws\src\Notes\Notes.csproj"
    }
}

Describe 'Get-BuildOutputExe' {
    It 'names the apphost next to the build output' {
        $dir = Join-Path $TestDrive 'app'; New-Item -ItemType Directory -Force $dir | Out-Null
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><AssemblyName>Tally</AssemblyName></PropertyGroup></Project>' |
            Set-Content "$dir\Tally.csproj"
        Get-BuildOutputExe -Project "$dir\Tally.csproj" | Should -Match '\\bin\\Debug\\net10\.0\\Tally\.exe$'
    }
}

Describe 'Stop-ProcessesUnder' {
    It 'stops a process started from the folder and leaves others alone' {
        $dir = Join-Path $TestDrive 'run'; New-Item -ItemType Directory -Force $dir | Out-Null
        Copy-Item "$env:SystemRoot\System32\PING.EXE" "$dir\ping-copy.exe"
        $inside = Start-Process "$dir\ping-copy.exe" -ArgumentList '-n', '30', '127.0.0.1' -WindowStyle Hidden -PassThru
        $outside = Start-Process "$env:SystemRoot\System32\PING.EXE" -ArgumentList '-n', '30', '127.0.0.1' -WindowStyle Hidden -PassThru
        try {
            Stop-ProcessesUnder -Root $dir
            $inside.WaitForExit(10000) | Should -BeTrue
            $outside.HasExited | Should -BeFalse
        }
        finally { foreach ($p in $inside, $outside) { try { $p.Kill($true) } catch { } } }
    }
}

Describe 'Screen and z-order helpers' {
    BeforeAll { Add-Type -AssemblyName System.Drawing }
    It 'hashes equal pixels the same and a changed pixel differently' {
        $a = [System.Drawing.Bitmap]::new(4, 3); $b = [System.Drawing.Bitmap]::new(4, 3)
        try {
            Get-BitmapHash $a | Should -Be (Get-BitmapHash $b)
            $b.SetPixel(2, 1, [System.Drawing.Color]::Red)
            Get-BitmapHash $a | Should -Not -Be (Get-BitmapHash $b)
        } finally { $a.Dispose(); $b.Dispose() }
    }
    It 'does nothing for a missing window or an empty area' {
        Set-WindowAbove -Hwnd ([IntPtr]::Zero) | Should -BeFalse
        Get-WindowAreaPrintHash -Hwnd ([IntPtr]::Zero) -Rect ([System.Windows.Rect]::new(0, 0, 10, 10)) | Should -BeNullOrEmpty
        Get-LastUiaHit | Should -BeNullOrEmpty
    }
}

Describe 'Get-UiaErrorKind' {
    It 'treats a UI Automation timeout as no answer however it is wrapped' {
        # As FindAll threw it against a frozen app on a box: a COM error 0x80131505 inside PowerShell's wrapper.
        $timeout = [System.Management.Automation.MethodInvocationException]::new('Exception calling "FindAll" with "2" argument(s)', [System.Runtime.InteropServices.COMException]::new('Operation timed out.', -2146233083))
        Get-UiaErrorKind $timeout | Should -Be 'timeout'
        Get-UiaErrorKind ([System.TimeoutException]::new()) | Should -Be 'timeout'
    }
    It 'recognizes a closed window and leaves other errors alone' {
        Initialize-Uia
        $gone = [System.Management.Automation.MethodInvocationException]::new('x', [System.Windows.Automation.ElementNotAvailableException]::new())
        Get-UiaErrorKind $gone | Should -Be 'gone'
        Get-UiaErrorKind ([System.InvalidOperationException]::new('other')) | Should -BeNullOrEmpty
    }
}
