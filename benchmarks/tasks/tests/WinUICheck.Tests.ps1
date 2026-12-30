#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0' }
# Host-safe tests for the WinUI scenario helpers: they never start a WinUI app.

BeforeDiscovery {
    # Real input must never run on a developer's desktop: every test that reaches an input method is skipped
    # here, and again at run time, when this machine would allow it.
    $script:inputAllowedHere = ($env:USERNAME -ieq 'WDAGUtilityAccount') -or ($env:WINAPP_BENCH_REAL_INPUT -ceq '1')
}

BeforeAll {
    Import-Module (Join-Path $PSScriptRoot '..\lib\TaskCheck.psm1') -Force
    Import-Module (Join-Path $PSScriptRoot '..\lib\WinUICheck.psm1') -Force
    Import-Module (Join-Path $PSScriptRoot '..\lib\TaskBench.psm1') -Force
    $script:Refusal = 'real input is only allowed in a benchmark run (inside the benchmark Sandbox, or with WINAPP_BENCH_REAL_INPUT=1 set by a box run)'
}

Describe 'Real input guard' {
    It 'allows real input only in the Sandbox account or with WINAPP_BENCH_REAL_INPUT=1' {
        Test-RealInputAllowed -UserName 'WDAGUtilityAccount' -EnvValue '' | Should -BeTrue
        Test-RealInputAllowed -UserName 'wdagutilityaccount' -EnvValue '' | Should -BeTrue
        Test-RealInputAllowed -UserName 'jaylynbarbee' -EnvValue '' | Should -BeFalse
        Test-RealInputAllowed -UserName 'jaylynbarbee' -EnvValue '1' | Should -BeTrue
        foreach ($v in '0', 'true', '') { Test-RealInputAllowed -UserName 'jaylynbarbee' -EnvValue $v | Should -BeFalse }
    }
    Context 'on this machine, where real input is not allowed' -Skip:$script:inputAllowedHere {
        BeforeEach { if (Test-RealInputAllowed) { throw 'Refusing to run: real input is allowed on this machine.' } }
        It 'Assert-RealInputAllowed refuses' {
            { Assert-RealInputAllowed } | Should -Throw -ExpectedMessage $script:Refusal
        }
        It 'every wrapper refuses before sending input' {
            { Set-RealCursorPosition -X 0 -Y 0 } | Should -Throw -ExpectedMessage $script:Refusal
            { Invoke-RealMouseClick -X 0 -Y 0 } | Should -Throw -ExpectedMessage $script:Refusal
            { Invoke-RealMouseClick -X 0 -Y 0 -Double } | Should -Throw -ExpectedMessage $script:Refusal
            { Invoke-RealDrag -FromX 0 -FromY 0 -ToX 1 -ToY 1 } | Should -Throw -ExpectedMessage $script:Refusal
            { Send-RealKeyPress -VirtualKey 0x41 } | Should -Throw -ExpectedMessage $script:Refusal
            # The guard runs before any UI Automation lookup, so a placeholder element is enough.
            { Invoke-RealClick -Element ([pscustomobject]@{ Element = $null }) } | Should -Throw -ExpectedMessage $script:Refusal
        }
        It 'every wrapper refuses with the timing parameters too' {
            { Invoke-RealMouseClick -X 0 -Y 0 -MoveDelayMs 0 -HoldMs 10 } | Should -Throw -ExpectedMessage $script:Refusal
            { Invoke-RealMouseClick -X 0 -Y 0 -Double -MoveDelayMs 5 -HoldMs 5 -DoubleClickGapMs 5 } | Should -Throw -ExpectedMessage $script:Refusal
            { Invoke-RealDrag -FromX 0 -FromY 0 -ToX 1 -ToY 1 -Steps 2 -DownDelayMs 1 -HoldBeforeMoveMs 1 -StepDelayMs 1 -UpDelayMs 1 } | Should -Throw -ExpectedMessage $script:Refusal
            { Send-RealKeyPress -VirtualKey 0x41 -HoldMs 1 } | Should -Throw -ExpectedMessage $script:Refusal
            { Invoke-RealMouseClick -X 0 -Y 0 -Absolute } | Should -Throw -ExpectedMessage $script:Refusal
            { Invoke-RealMouseClick -X 0 -Y 0 -Double -Absolute } | Should -Throw -ExpectedMessage $script:Refusal
            { Set-RealCursorPosition -X 0 -Y 0 -Absolute } | Should -Throw -ExpectedMessage $script:Refusal
        }
        It 'the timed Drag overload refuses when called directly' {
            Initialize-RealInput
            $err = $null
            try { [BenchRealInput]::Drag(0, 0, 1, 1, 2, 1, 1, 1, 1) } catch { $err = $_.Exception }
            $inner = if ($err.InnerException) { $err.InnerException } else { $err }
            $inner | Should -BeOfType [System.InvalidOperationException]
            $inner.Message | Should -Be $script:Refusal
        }
        It 'the input class refuses when called directly' {
            Initialize-RealInput
            $err = $null
            try { [BenchRealInput]::Click(0, 0) } catch { $err = $_.Exception }
            $err | Should -Not -BeNullOrEmpty
            $inner = if ($err.InnerException) { $err.InnerException } else { $err }
            $inner | Should -BeOfType [System.InvalidOperationException]
            $inner.Message | Should -Be $script:Refusal
        }
    }
    It 'keeps the old timings as the wrapper defaults' {
        $defaults = {
            param($name)
            $h = @{}
            foreach ($p in (Get-Command $name).ScriptBlock.Ast.Body.ParamBlock.Parameters) { if ($p.DefaultValue) { $h[$p.Name.VariablePath.UserPath] = $p.DefaultValue.SafeGetValue() } }
            $h
        }
        $c = & $defaults 'Invoke-RealMouseClick'
        @($c.MoveDelayMs, $c.HoldMs, $c.DoubleClickGapMs) | Should -Be @(50, 50, 80)
        $d = & $defaults 'Invoke-RealDrag'
        @($d.Steps, $d.DownDelayMs, $d.HoldBeforeMoveMs, $d.StepDelayMs, $d.UpDelayMs) | Should -Be @(20, 50, 80, 15, 80)
        $d.ContainsKey('MoveDelayMs') | Should -BeFalse
        (& $defaults 'Send-RealKeyPress').HoldMs | Should -Be 30
    }
    It 'refuses a negative delay before any input' -Skip:$script:inputAllowedHere {
        { Invoke-RealMouseClick -X 0 -Y 0 -HoldMs -1 } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Invoke-RealMouseClick'
        { Invoke-RealDrag -FromX 0 -FromY 0 -ToX 1 -ToY 1 -StepDelayMs -5 } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Invoke-RealDrag'
        { Send-RealKeyPress -VirtualKey 0x41 -HoldMs -1 } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Send-RealKeyPress'
    }
    It 'every function that uses BenchRealInput asserts the guard first' {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot '..\lib\WinUICheck.psm1'), [ref]$null, [ref]$null)
        $users = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true) | Where-Object {
                $_.Body.FindAll({ param($n) $n -is [System.Management.Automation.Language.TypeExpressionAst] -and $n.TypeName.Name -eq 'BenchRealInput' }, $true).Count
            })
        $users.Name | Should -Contain 'Invoke-RealClick'
        foreach ($f in $users) {
            $first = $f.Body.EndBlock.Statements[0]
            $cmd = $first.Find({ param($n) $n -is [System.Management.Automation.Language.CommandAst] }, $true)
            "$($f.Name): $($cmd.GetCommandName())" | Should -Be "$($f.Name): Assert-RealInputAllowed"
        }
    }
    It 'lint warns about a task script that declares its own input' {
        $dir = Join-Path $TestDrive 'raw-input-task'
        New-Item -ItemType Directory $dir | Out-Null
        Set-Content "$dir\check.ps1" '[DllImport("user32.dll")] static extern void mouse_event(uint f, uint x, uint y, uint d, UIntPtr e);'
        Set-Content "$dir\solve.ps1" 'Invoke-RealMouseClick -X 1 -Y 1'
        $w = @(Get-RawInputWarnings -Task ([pscustomobject]@{ Path = $dir }))
        $w | Should -HaveCount 1
        $w[0] | Should -Match '^WARN check\.ps1 declares real input \(mouse_event\)'
    }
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
