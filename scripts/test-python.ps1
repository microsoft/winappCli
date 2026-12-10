# Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
# Licensed under the MIT License.

[CmdletBinding(DefaultParameterSetName = 'Build')]
param(
    [Parameter(ParameterSetName = 'Build')]
    [string]$WinappPath = (Join-Path $PSScriptRoot '..\artifacts\cli\win-x64\winapp.exe'),
    [Parameter(Mandatory, ParameterSetName = 'Existing')]
    [string]$WheelPath,
    [string]$Python = 'python',
    [string]$NuGetConfigPath,
    [switch]$IncludeIdentity,
    [switch]$IncludeUv,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\python')
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$package = Join-Path $root 'src\winapp-python'
$output = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $output -Force | Out-Null
$temporary = [IO.Directory]::CreateTempSubdirectory('winapp-python-').FullName
$identityProject = $null
$identityName = $null
$savedCacheDirectory = $env:WINAPP_CLI_CACHE_DIRECTORY
$savedUpdateCheck = $env:WINAPP_CLI_UPDATE_CHECK
$env:WINAPP_CLI_CACHE_DIRECTORY = Join-Path $temporary 'native-cache'
$env:WINAPP_CLI_UPDATE_CHECK = '0'

function Invoke-Checked {
    param([string]$Executable, [string[]]$Arguments)
    $previousTimeout = $env:PIP_DEFAULT_TIMEOUT
    $bootstrapPip = $Arguments.Count -ge 2 -and $Arguments[0] -eq '-m' -and $Arguments[1] -eq 'pip' `
        -and -not $env:PIP_DEFAULT_TIMEOUT -and -not $env:PIP_TIMEOUT
    try {
        if ($bootstrapPip) { $env:PIP_DEFAULT_TIMEOUT = '60' }
        & $Executable @Arguments
        if ($LASTEXITCODE -ne 0) {
            throw "$Executable failed with exit code $LASTEXITCODE."
        }
    } finally {
        if ($bootstrapPip) { $env:PIP_DEFAULT_TIMEOUT = $previousTimeout }
    }
}

function Get-ApplicationSnapshot {
    param([string]$Project, [switch]$SkipPyproject)
    $files = @(Get-ChildItem -LiteralPath $Project -File | Where-Object {
        ($_.Name -eq 'pyproject.toml' -and -not $SkipPyproject) -or
        $_.Name -like 'requirements*.txt' -or $_.Name -in @('uv.lock', 'poetry.lock', 'pdm.lock', 'Pipfile', 'Pipfile.lock')
    })
    $venv = Join-Path $Project '.venv'
    if (Test-Path -LiteralPath $venv) { $files += @(Get-ChildItem -LiteralPath $venv -File -Recurse) }
    return (($files | Sort-Object FullName | ForEach-Object {
        "$([IO.Path]::GetRelativePath($Project, $_.FullName)):$((Get-FileHash -LiteralPath $_.FullName).Hash)"
    }) -join "`n")
}

try {
    $environment = Join-Path $temporary 'venv'
    Invoke-Checked $Python @('-m', 'venv', $environment)
    $interpreter = Join-Path $environment 'Scripts\python.exe'
    $platform = (& $interpreter -c 'import sysconfig; print(sysconfig.get_platform().replace("-", "_"))').Trim()
    $architectures = @{ win_amd64 = 'x64'; win_arm64 = 'arm64' }
    if ($LASTEXITCODE -ne 0 -or -not $architectures.ContainsKey($platform)) {
        throw "Python wheel validation requires Windows x64 or ARM64 Python."
    }
    if ($PSCmdlet.ParameterSetName -eq 'Build') {
        $publishedExe = (Resolve-Path -LiteralPath $WinappPath).Path
        $cliRoot = Split-Path (Split-Path $publishedExe -Parent) -Parent
        & (Join-Path $PSScriptRoot 'package-python.ps1') -CliPath $cliRoot `
            -Architecture $architectures[$platform] -Python $interpreter -OutputDirectory $output
        $wheels = @(Get-ChildItem -LiteralPath $output -Filter "microsoft_winappcli-*-py3-none-$platform.whl" -File)
    } else {
        $wheels = @(Get-Item -LiteralPath (Resolve-Path -LiteralPath $WheelPath).Path)
    }
    if ($wheels.Count -ne 1) {
        throw "Expected one $platform microsoft-winappcli wheel. Remove older wrapper wheels and retry."
    }
    $verifyWheel = @'
from email.parser import Parser
from pathlib import Path
import sys, zipfile
wheel = Path(sys.argv[1])
assert wheel.name.startswith("microsoft_winappcli-"), wheel
assert wheel.name.endswith(f"-py3-none-{sys.argv[2]}.whl"), wheel
with zipfile.ZipFile(wheel) as archive:
    names = archive.namelist()
    for name in ("winapp.exe", "libHarfBuzzSharp.dll", "libSkiaSharp.dll",
                 "WinApp.DevTools.Native.dll", "WinApp.DevTools.Managed.dll", "winapp-devtools-schema.json"):
        assert archive.getinfo(f"winappcli/_native/{name}").file_size > 0, name
    assert "winappcli/_native/LICENSE" in names
    assert not any(name.lower().endswith(".pdb") for name in names)
    metadata = archive.read(next(name for name in names if name.endswith(".dist-info/WHEEL"))).decode()
    assert "Root-Is-Purelib: false" in metadata
    assert f"Tag: py3-none-{sys.argv[2]}" in metadata
    package_metadata = archive.read(next(name for name in names if name.endswith(".dist-info/METADATA"))).decode()
    assert Parser().parsestr(package_metadata)["Name"] == "microsoft-winappcli"
'@
    Invoke-Checked $interpreter @('-c', $verifyWheel, $wheels[0].FullName, $platform)
    Invoke-Checked $interpreter @('-m', 'pip', 'install', '--disable-pip-version-check', '--no-input', $wheels[0].FullName)
    $cli = (& $interpreter -c 'from winappcli.native import bundled_cli; print(bundled_cli())').Trim()
    if ($LASTEXITCODE -ne 0 -or -not $cli.StartsWith($environment, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Installed Python wheel did not resolve its own bundled native CLI: $cli"
    }
    Invoke-Checked $interpreter @('-m', 'unittest', 'discover', '-s', (Join-Path $package 'tests'), '-v')
    $env:WINAPP_CLI_CACHE_DIRECTORY = Join-Path $temporary 'console-native-cache'
    $scriptVersion = & (Join-Path $environment 'Scripts\winapp.exe') --version
    if ($LASTEXITCODE -ne 0 -or ($scriptVersion -join "`n") -notlike '*Python Package: microsoft-winappcli v*') {
        throw "Console entry did not report microsoft-winappcli: $scriptVersion"
    }
    $env:WINAPP_CLI_CACHE_DIRECTORY = Join-Path $temporary 'module-native-cache'
    $moduleVersion = & $interpreter -m winappcli --version
    if ($LASTEXITCODE -ne 0 -or ($moduleVersion -join "`n") -ne ($scriptVersion -join "`n")) {
        throw "Module entry --version did not match console entry.`nConsole:`n$($scriptVersion -join "`n")`nModule:`n$($moduleVersion -join "`n")"
    }
    $env:WINAPP_CLI_CACHE_DIRECTORY = Join-Path $temporary 'native-cache'
    Invoke-Checked (Join-Path $environment 'Scripts\winapp.exe') @('--help')
    Invoke-Checked (Join-Path $environment 'Scripts\winapp.exe') @('manifest', '--help')
    Invoke-Checked (Join-Path $environment 'Scripts\winapp.exe') @('tool', '--help')

    $sdkProject = Join-Path $temporary 'sdk-project'
    New-Item -ItemType Directory -Path $sdkProject | Out-Null
    Copy-Item -LiteralPath (Join-Path $package 'tests\fixtures\uri\winapp.yaml') -Destination $sdkProject
    if ($NuGetConfigPath) {
        Copy-Item -LiteralPath $NuGetConfigPath -Destination (Join-Path $sdkProject 'nuget.config')
    }
    Push-Location $sdkProject
    try {
        Invoke-Checked $interpreter @('-m', 'winappcli', 'restore', '.')
        Invoke-Checked $interpreter @('-m', 'winappcli', 'update', '--setup-sdks', 'preview')
    } finally { Pop-Location }
    Invoke-Checked $interpreter @('-c',
        'import importlib.metadata as m, sys; sys.exit(int(any(d.metadata["Name"].lower() == "dynwinrt-codegen" for d in m.distributions())))')
    if (Test-Path -LiteralPath (Join-Path $sdkProject '.winapp\python')) {
        throw "A project without Python configuration unexpectedly generated bindings."
    }

    $project = Join-Path $temporary 'uri-project'
    New-Item -ItemType Directory -Path $project | Out-Null
    foreach ($name in @('app.py', 'pyproject.toml', 'winapp.yaml')) {
        Copy-Item -LiteralPath (Join-Path $package "tests\fixtures\uri\$name") -Destination $project
    }
    if ($NuGetConfigPath) {
        Copy-Item -LiteralPath $NuGetConfigPath -Destination (Join-Path $project 'nuget.config')
    }
    $appEnvironment = Join-Path $project '.venv'
    Invoke-Checked $Python @('-m', 'venv', '--without-pip', $appEnvironment)
    $appPython = Join-Path $appEnvironment 'Scripts\python.exe'
    $applicationBefore = Get-ApplicationSnapshot $project
    Invoke-Checked $interpreter @('-m', 'winappcli', 'init', $project, '--config-only', '--use-defaults', '--add-python-bindings')
    Invoke-Checked $interpreter @('-m', 'winappcli', 'restore', $project)
    Invoke-Checked $interpreter @('-m', 'winappcli', 'generate', '--project', $project)
    if ((Get-ApplicationSnapshot $project) -ne $applicationBefore) {
        throw 'Initialization or generation changed application dependencies or the application environment.'
    }
    if ((Test-Path -LiteralPath (Join-Path $project '.winapp\codegen')) -or
        @(Get-ChildItem -LiteralPath (Join-Path $project '.winapp') -Filter '.codegen-*' -Directory -Force).Count) {
        throw 'A generator environment remained after the bindings workflow completed.'
    }
    Invoke-Checked $appPython @('-I', '-c',
        'import importlib.util as u; import importlib.metadata as m; assert not any(d.metadata["Name"] == "dynwinrt-codegen" for d in m.distributions()); assert u.find_spec("dynwinrt") is None')
    Invoke-Checked $interpreter @('-I', '-m', 'pip', '--python', $appPython, 'install', '-e', (Join-Path $project '.winapp\python\myapp_winrt'))
    Invoke-Checked $interpreter @('-c',
        'import importlib.util as u; assert u.find_spec("dynwinrt") is None; assert u.find_spec("myapp_winrt") is None')
    Invoke-Checked $appPython @('-c',
        'import importlib.util as u; assert u.find_spec("pip") is None; assert u.find_spec("winappcli") is None')
    foreach ($directory in @('include', 'lib')) {
        if (-not (Test-Path -LiteralPath (Join-Path $project ".winapp\$directory") -PathType Container)) {
            throw "Full native restore did not create the C++ $directory directory."
        }
    }
    if (-not (Test-Path -LiteralPath (Join-Path $project '.winapp\include\winrt\Windows.Foundation.h') -PathType Leaf)) {
        throw "Full native restore did not generate C++/WinRT headers."
    }
    $actual = & $appPython (Join-Path $project 'app.py')
    if ($LASTEXITCODE -ne 0 -or ($actual -join "`n").Trim() -ne 'Host: example.com') {
        throw "Editable bindings did not produce the expected Uri output: $actual"
    }

    $bindings = Join-Path $project '.winapp\python\myapp_winrt'
    Invoke-Checked $appPython @('-I', '-c', @'
from pathlib import Path
import myapp_winrt, sys
root = Path(sys.argv[1])
assert Path(myapp_winrt.__file__) == root / "src" / "myapp_winrt" / "__init__.py"
assert (root / "pyproject.toml").is_file()
assert (root / "src" / "myapp_winrt" / "py.typed").is_file()
assert not (root / "__init__.py").exists()
'@, $bindings)

    $previousPins = Get-Content -LiteralPath (Join-Path $project 'winapp.yaml') -Raw
    $previousMarker = Get-Content -LiteralPath (Join-Path $bindings '.winapp-python.json') -Raw | ConvertFrom-Json
    $applicationBefore = Get-ApplicationSnapshot $project -SkipPyproject
    Push-Location $project
    try { Invoke-Checked $interpreter @('-m', 'winappcli', 'update') } finally { Pop-Location }
    if ((Get-ApplicationSnapshot $project -SkipPyproject) -ne $applicationBefore) {
        throw 'Update changed application requirements or the application environment.'
    }
    Invoke-Checked $interpreter @('-I', '-m', 'pip', '--python', $appPython, 'install', '-e', $bindings)
    Invoke-Checked $interpreter @('-c',
        'from pathlib import Path; from winappcli.metadata import load_inventory; import sys; load_inventory(Path(sys.argv[1]))',
        $project)
    $currentPins = Get-Content -LiteralPath (Join-Path $project 'winapp.yaml') -Raw
    $currentMarker = Get-Content -LiteralPath (Join-Path $bindings '.winapp-python.json') -Raw | ConvertFrom-Json
    if ($previousPins -ne $currentPins -and $previousMarker.inputs_digest -eq $currentMarker.inputs_digest) {
        throw "Updating SDK pins did not regenerate the Python bindings."
    }
    $actual = & $appPython (Join-Path $project 'app.py')
    if ($LASTEXITCODE -ne 0 -or ($actual -join "`n").Trim() -ne 'Host: example.com') {
        throw "Bindings did not run after full native update and restore: $actual"
    }

    $clone = Join-Path $temporary 'fresh-requirements-clone'
    New-Item -ItemType Directory -Path $clone | Out-Null
    foreach ($name in @('app.py', 'pyproject.toml', 'winapp.yaml')) {
        Copy-Item -LiteralPath (Join-Path $project $name) -Destination $clone
    }
    if ($NuGetConfigPath) {
        Copy-Item -LiteralPath $NuGetConfigPath -Destination (Join-Path $clone 'nuget.config')
    }
    [IO.File]::WriteAllText((Join-Path $clone 'venv.py'), "raise SystemExit('PROJECT_VENV_EXECUTED')`n")
    [IO.File]::WriteAllText((Join-Path $clone 'pip.py'), "raise SystemExit('PROJECT_PIP_EXECUTED')`n")
    [IO.File]::WriteAllText((Join-Path $clone 'requirements.txt'),
        "-e '.\.winapp\python\myapp_winrt'`npackaging==26.3 \`n    ; python_version >= '3.11'`n")
    $jsonStderr = Join-Path $temporary 'unsupported-json.stderr.log'
    $rejectedJson = & $interpreter -m winappcli --json generate --project $clone 2> $jsonStderr
    if ($LASTEXITCODE -ne 2 -or @($rejectedJson).Count -ne 0 -or
        (Get-Content -LiteralPath $jsonStderr -Raw) -notlike '*--json is not supported for Python workflows*' -or
        (Test-Path -LiteralPath (Join-Path $clone '.winapp'))) {
        throw "Python JSON mode did not fail before generating bindings: $rejectedJson"
    }
    $cloneBefore = Get-ApplicationSnapshot $clone
    $quietOutput = & $interpreter -m winappcli --quiet restore $clone
    if ($LASTEXITCODE -ne 0 -or @($quietOutput).Count -ne 0) {
        throw "Leading quiet mode did not restore Python bindings without status output: $quietOutput"
    }
    if ((Test-Path -LiteralPath (Join-Path $clone '.venv')) -or
        (Get-ApplicationSnapshot $clone) -ne $cloneBefore) {
        throw 'Restore created a clone application environment or changed its declarations.'
    }
    Invoke-Checked $Python @('-I', '-m', 'venv', '--without-pip', (Join-Path $clone '.venv'))
    $clonePython = Join-Path $clone '.venv\Scripts\python.exe'
    Push-Location $clone
    try {
        Invoke-Checked $interpreter @('-I', '-m', 'pip', '--python', $clonePython, 'install', '-r', '.\requirements.txt')
    } finally { Pop-Location }
    Invoke-Checked $clonePython @('-c',
        'import importlib.metadata as m; assert m.version("packaging") == "26.3"')
    $actual = & $clonePython (Join-Path $clone 'app.py')
    if ($LASTEXITCODE -ne 0 -or ($actual -join "`n").Trim() -ne 'Host: example.com') {
        throw "Fresh requirements clone was not usable after restore and application install: $actual"
    }
    $runStderr = Join-Path $temporary 'unsupported-run.stderr.log'
    $beforeRun = Get-ApplicationSnapshot $clone
    $actual = & $interpreter -m winappcli run -q --project $clone app.py 2> $runStderr
    if ($LASTEXITCODE -ne 1 -or @($actual).Count -ne 0 -or
        (Get-Content -LiteralPath $runStderr -Raw) -notlike '*Python scripts require --identity*' -or
        (Get-ApplicationSnapshot $clone) -ne $beforeRun) {
        throw "Python run without identity did not stop with manual-run guidance and unchanged application files: $actual"
    }

    # Keep default bindings when adding Windows SDK and WinUI classes.
    $nonUiProject = Join-Path $temporary 'non-ui-project'
    New-Item -ItemType Directory -Path $nonUiProject | Out-Null
    foreach ($name in @('app.py', 'pyproject.toml', 'winapp.yaml')) {
        Copy-Item -LiteralPath (Join-Path $package "tests\fixtures\appsdk-nonui\$name") -Destination $nonUiProject
    }
    if ($NuGetConfigPath) {
        Copy-Item -LiteralPath $NuGetConfigPath -Destination (Join-Path $nonUiProject 'nuget.config')
    }
    Invoke-Checked $Python @('-m', 'venv', '--without-pip', (Join-Path $nonUiProject '.venv'))
    $nonUiPython = Join-Path $nonUiProject '.venv\Scripts\python.exe'
    Invoke-Checked $interpreter @('-m', 'winappcli', 'init', $nonUiProject, '--config-only', '--use-defaults', '--add-python-bindings')
    Invoke-Checked $interpreter @('-m', 'winappcli', 'restore', $nonUiProject)
    $nonUiPackage = Join-Path $nonUiProject '.winapp\python\winapp_bindings'
    if (-not (Test-Path -LiteralPath (Join-Path $nonUiPackage 'pyproject.toml'))) {
        throw "Default init did not create an installable Python bindings package."
    }
    $configuration = Join-Path $nonUiProject 'pyproject.toml'
    Invoke-Checked $interpreter @('-I', '-c', @'
from pathlib import Path
import sys, tomllib
settings = tomllib.loads(Path(sys.argv[1]).read_text(encoding="utf-8"))["tool"]["winapp"]["python-bindings"]
assert set(settings) == {"package", "codegen-version", "additional-winmds", "additional-refs"}, settings
assert settings["additional-winmds"] == [] and settings["additional-refs"] == []
'@, $configuration)
    $configured = [IO.File]::ReadAllText($configuration).Replace('additional-winmds = []',
        'additional-winmds = [{namespace = "Windows.Storage", classes = ["ApplicationData"]}, {namespace = "Windows.ApplicationModel", classes = ["Package"]}, {namespace = "Microsoft.UI.Xaml", classes = ["Window"]}]')
    [IO.File]::WriteAllText($configuration, $configured)
    Invoke-Checked $interpreter @('-m', 'winappcli', 'generate', '--project', $nonUiProject)
    Invoke-Checked $interpreter @('-I', '-m', 'pip', '--python', $nonUiPython, 'install', '--editable', $nonUiPackage)
    Invoke-Checked $nonUiPython @('-c',
        'from winapp_bindings.windows.storage import ApplicationData; from winapp_bindings.windows.application_model import Package; from winapp_bindings.microsoft.ui.xaml import Window; from winapp_bindings.microsoft.windows.app_notifications import AppNotification')
    Invoke-Checked $nonUiPython @('-I', '-c', @'
import ctypes
import importlib.metadata as metadata
import json
from pathlib import Path
import sys
kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
kernel32.GetModuleHandleW.argtypes = [ctypes.c_wchar_p]
kernel32.GetModuleHandleW.restype = ctypes.c_void_p
assert not kernel32.GetModuleHandleW("Microsoft.WindowsAppRuntime.Bootstrap.dll")
import dynwinrt
import winapp_bindings
assert not kernel32.GetModuleHandleW("Microsoft.WindowsAppRuntime.Bootstrap.dll")
providers = list(metadata.entry_points(group="dynwinrt.winappsdk"))
assert len(providers) == 1, providers
assert providers[0].value == "winapp_bindings._winappsdk:get_config"
source = Path(sys.argv[1]) / "src" / "winapp_bindings"
assert Path(winapp_bindings.__file__) == source / "__init__.py"
config = json.loads((source / "_winappsdk.json").read_text())
assert config["schema_version"] == 1
assert sys.argv[2] in config["dlls"]
for architecture in config["dlls"]:
    assert (source / "_native" / "winappsdk" / architecture / "Microsoft.WindowsAppRuntime.Bootstrap.dll").is_file()
assert not list(Path(sys.argv[1]).rglob("_winapp_runtime.py"))
'@, $nonUiPackage, $architectures[$platform])
    $sdkWheelOutput = Join-Path $output 'appsdk-bindings'
    Invoke-Checked $interpreter @('-m', 'pip', 'wheel', '--disable-pip-version-check', '--no-input',
        '--no-deps', $nonUiPackage, '-w', $sdkWheelOutput)
    $sdkWheels = @(Get-ChildItem -LiteralPath $sdkWheelOutput -Filter 'winapp_bindings-*.whl' -File)
    if ($sdkWheels.Count -ne 1) { throw "Expected one generated Windows App SDK bindings wheel." }
    Invoke-Checked $interpreter @('-I', '-c', @'
from pathlib import Path
from packaging.utils import parse_wheel_filename
import sys, zipfile
_, _, _, tags = parse_wheel_filename(Path(sys.argv[1]).name)
assert any(tag.platform == sys.argv[3] for tag in tags), tags
with zipfile.ZipFile(sys.argv[1]) as wheel:
    names = wheel.namelist()
    data = next(name for name in names if name.endswith(".dist-info/WHEEL")).removesuffix(".dist-info/WHEEL") + ".data/"
    roots = [prefix for prefix in ("", data + "purelib/", data + "platlib/")
             if prefix + "winapp_bindings/__init__.py" in names]
    assert len(roots) == 1, roots
    package = roots[0] + "winapp_bindings/"
    for name in ("__init__.py", "py.typed", "_winappsdk.py", "_winappsdk.json"):
        assert package + name in names, name
    assert any(name.startswith(package) and name.endswith(".pyi") for name in names)
    assert wheel.getinfo(f"{package}_native/winappsdk/{sys.argv[2]}/Microsoft.WindowsAppRuntime.Bootstrap.dll").file_size > 0
    assert not any(name.startswith(roots[0] + "src/") for name in names)
    entry_points = wheel.read(next(name for name in names if name.endswith(".dist-info/entry_points.txt"))).decode()
    assert "[dynwinrt.winappsdk]" in entry_points
'@, $sdkWheels[0].FullName, $architectures[$platform], $platform)
    $sdkConsumer = Join-Path $temporary 'sdk-wheel-consumer'
    Invoke-Checked $Python @('-m', 'venv', $sdkConsumer)
    $sdkConsumerPython = Join-Path $sdkConsumer 'Scripts\python.exe'
    Invoke-Checked $sdkConsumerPython @('-m', 'pip', 'install', '--disable-pip-version-check', '--no-input',
        '--only-binary=dynwinrt', $sdkWheels[0].FullName)
    Invoke-Checked $sdkConsumerPython @('-I', '-c', @'
import importlib.metadata as metadata
from pathlib import Path
import sys
import winapp_bindings
source = Path(winapp_bindings.__file__).parent
assert source.is_relative_to(Path(sys.prefix))
assert (source / "_winappsdk.json").is_file()
assert len(list(metadata.entry_points(group="dynwinrt.winappsdk"))) == 1
from winapp_bindings.windows.foundation import Uri
from dynwinrt import RoApartment, projected_lifetime_scope
with RoApartment(1), projected_lifetime_scope():
    assert Uri("https://example.com").host == "example.com"
'@)
    $previousNoIndex = $env:PIP_NO_INDEX
    try {
        $env:PIP_NO_INDEX = '1'
        foreach ($arguments in @(@('generate', '--project', $nonUiProject), @('restore', $nonUiProject))) {
            $again = & $interpreter -m winappcli @arguments
            if ($LASTEXITCODE -ne 0 -or @($again | Where-Object { $_ -like '*Bindings current:*' }).Count -ne 1) {
                throw "Unchanged bindings should not need a Python package index for $arguments`: $again"
            }
        }
    } finally { $env:PIP_NO_INDEX = $previousNoIndex }
    $actual = & $nonUiPython (Join-Path $nonUiProject 'app.py')
    if ($LASTEXITCODE -ne 0 -or ($actual -join "`n").Trim() -ne 'Host: example.com') {
        throw "Default non-UI bindings did not produce the expected Uri output: $actual"
    }

    $uvProject = $null
    if ($IncludeUv) {
        $uv = (Get-Command uv -ErrorAction Stop).Source
        $uvProject = Join-Path $temporary 'uv-project'
        New-Item -ItemType Directory -Path $uvProject | Out-Null
        [IO.File]::WriteAllText((Join-Path $uvProject 'pyproject.toml'), @'
[project]
name = "winapp-uv-example"
version = "0.0.0"
requires-python = ">=3.11,<3.15"
dependencies = ["packaging==26.3", "myapp-winrt"]

[tool.uv.sources]
myapp-winrt = { path = ".winapp/python/myapp_winrt", editable = true }

[tool.winapp.python-bindings]
package = "myapp_winrt"
additional-winmds = [{namespace = "Windows.Foundation", classes = ["Uri"]}]
'@)
        foreach ($name in @('app.py', 'winapp.yaml')) {
            Copy-Item -LiteralPath (Join-Path $project $name) -Destination $uvProject
        }
        if ($NuGetConfigPath) {
            Copy-Item -LiteralPath $NuGetConfigPath -Destination (Join-Path $uvProject 'nuget.config')
        }
        Invoke-Checked $Python @('-m', 'venv', '--without-pip', (Join-Path $uvProject '.venv'))
        $uvPython = Join-Path $uvProject '.venv\Scripts\python.exe'
        Invoke-Checked $interpreter @('-m', 'winappcli', 'init', $uvProject, '--config-only', '--use-defaults', '--add-python-bindings')
        Invoke-Checked $interpreter @('-m', 'winappcli', 'restore', $uvProject)
        Push-Location $uvProject
        try {
            Invoke-Checked $uv @('lock')
            Invoke-Checked $uv @('sync', '--locked')
            $before = Get-ApplicationSnapshot $uvProject
            Invoke-Checked $interpreter @('-m', 'winappcli', 'generate')
            if ((Get-ApplicationSnapshot $uvProject) -ne $before) {
                throw 'Generation changed uv-owned files or installed packages.'
            }
        } finally {
            Pop-Location
        }
        Invoke-Checked $uvPython @('-c', 'from myapp_winrt.windows.foundation import Uri; import dynwinrt')
        $uvClone = Join-Path $temporary 'fresh-uv-clone'
        New-Item -ItemType Directory -Path $uvClone | Out-Null
        foreach ($name in @('app.py', 'pyproject.toml', 'winapp.yaml', 'uv.lock')) {
            Copy-Item -LiteralPath (Join-Path $uvProject $name) -Destination $uvClone
        }
        if ($NuGetConfigPath) {
            Copy-Item -LiteralPath $NuGetConfigPath -Destination (Join-Path $uvClone 'nuget.config')
        }
        $cloneBefore = Get-ApplicationSnapshot $uvClone
        $quietOutput = & $interpreter -m winappcli restore --quiet $uvClone
        if ($LASTEXITCODE -ne 0 -or @($quietOutput).Count -ne 0) {
            throw "Trailing quiet mode did not restore uv Python bindings without status output: $quietOutput"
        }
        if ((Test-Path -LiteralPath (Join-Path $uvClone '.venv')) -or
            (Get-ApplicationSnapshot $uvClone) -ne $cloneBefore) {
            throw 'Restore changed a uv clone before uv installed its application environment.'
        }
        Push-Location $uvClone
        try { Invoke-Checked $uv @('sync', '--locked') } finally { Pop-Location }
        Invoke-Checked (Join-Path $uvClone '.venv\Scripts\python.exe') @('-c', 'from myapp_winrt.windows.foundation import Uri; import dynwinrt')
    }

    if ($IncludeIdentity) {
        $projects = @($project)
        if ($IncludeUv) { $projects += $uvProject }
        foreach ($identityProject in $projects) {
            $identityName = 'Winapp.PythonPreview.' + [guid]::NewGuid().ToString('N').Substring(0, 12) + '.debug'
            if (@(Get-AppxPackage -Name $identityName | Where-Object Name -EQ $identityName).Count) {
                throw "The test package $identityName already exists."
            }
            $manifestDir = New-Item -ItemType Directory -Path (Join-Path $identityProject 'identity-manifest')
            Invoke-Checked $cli @('manifest', 'generate', $manifestDir.FullName,
                '--package-name', $identityName.Substring(0, $identityName.Length - 6), '--publisher-name', 'CN=WinappPythonPreview')
            $probe = Join-Path $identityProject 'identity_probe.py'
            Copy-Item -LiteralPath (Join-Path $package 'tests\fixtures\uri\identity_probe.py') -Destination $probe
            $appPython = Join-Path $identityProject '.venv\Scripts\python.exe'
            $plainOutput = & $appPython -B $probe
            if ($LASTEXITCODE -ne 0 -or $plainOutput -notlike 'IDENTITY_JSON:*') { throw "Ordinary Python failed: $plainOutput" }
            $plain = $plainOutput.Substring('IDENTITY_JSON:'.Length) | ConvertFrom-Json
            if ($plain.code -ne 15700 -or $plain.host -ne 'example.com') { throw "Unexpected ordinary process: $plainOutput" }
            $beforeIdentity = Get-ApplicationSnapshot $identityProject
            $arguments = @('run', '--identity', '--project', $identityProject, '--manifest',
                (Join-Path $manifestDir.FullName 'Package.appxmanifest'), 'identity_probe.py', '--', '--children', 'from-ci')
            $stderr = Join-Path $temporary 'identity.stderr.log'
            $outputLines = @(& $interpreter -m winappcli @arguments 2> $stderr)
            if ($LASTEXITCODE -ne 0 -or $outputLines.Count -ne 1 -or $outputLines[0] -notlike 'IDENTITY_JSON:*') {
                throw "Identity run failed: $outputLines`n$(Get-Content -LiteralPath $stderr -Raw)"
            }
            $app = $outputLines[0].Substring('IDENTITY_JSON:'.Length) | ConvertFrom-Json
            $recordPath = Join-Path $identityProject '.winapp\python-identity.json'
            $record = Get-Content -LiteralPath $recordPath -Raw | ConvertFrom-Json
            $prefix = Join-Path $identityProject ".winapp\python-identity\$($record.generation)"
            if (-not $record.full_name.StartsWith("$identityName`_") -or ($app.arguments -join ',') -ne 'from-ci' -or
                @($app.children.PSObject.Properties).Count -ne 5) { throw "Unexpected identity probe result: $outputLines" }
            foreach ($state in @($app) + @($app.children.PSObject.Properties.Value)) {
                if ($state.code -ne 0 -or $state.package -ne $record.full_name -or $state.python_prefix -ne $prefix -or
                    $state.process_image -ne (Join-Path $prefix 'runtime\python.exe') -or $state.host -ne 'example.com' -or
                    $state.python_version -ne $plain.python_version -or $state.binding_source -ne $plain.binding_source -or
                    $state.dynwinrt_source -ne $plain.dynwinrt_source) {
                    throw "Wrong identity, interpreter or dependency source: $($state | ConvertTo-Json -Compress)"
                }
            }
            $again = & $interpreter -m winappcli -q @arguments 2> $stderr
            if ($LASTEXITCODE -ne 0 -or $again -ne $outputLines[0] -or (Get-Item -LiteralPath $stderr).Length) {
                throw "Quiet reuse changed application output: $again"
            }
            Invoke-Checked $interpreter @('-m', 'winappcli', 'identity', 'clear', '--project', $identityProject)
            if (@(Get-AppxPackage -Name $identityName | Where-Object Name -EQ $identityName).Count -or
                (Test-Path -LiteralPath $recordPath) -or (Test-Path -LiteralPath $prefix) -or
                (Get-ApplicationSnapshot $identityProject) -ne $beforeIdentity) {
                throw 'Identity cleanup left a registration or cache, or changed the application environment.'
            }
            $identityName = $null
        }
    }

    Write-Host "Python wrapper, isolated generation, explicit application installs, bindings wheels, and optional uv/identity succeeded."
} finally {
    $env:WINAPP_CLI_CACHE_DIRECTORY = $savedCacheDirectory
    $env:WINAPP_CLI_UPDATE_CHECK = $savedUpdateCheck
    if ($identityName) {
        $remaining = @(Get-AppxPackage -Name $identityName | Where-Object Name -EQ $identityName)
        if ($remaining.Count -gt 0) {
            $owned = Join-Path $identityProject '.winapp\python-identity.json'
            if ((Test-Path -LiteralPath $owned) -and (Test-Path -LiteralPath $interpreter)) {
                & $interpreter -m winappcli identity clear --project $identityProject
            }
            if (@(Get-AppxPackage -Name $identityName | Where-Object Name -EQ $identityName).Count -gt 0) {
                throw "Could not unregister the Python test identity. The test files were preserved at '$identityProject' for recovery."
            }
        }
    }
    Remove-Item -LiteralPath $temporary -Recurse -Force
}
