#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }

BeforeAll {
    $repoRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
    $script:buildWorkflow = Get-Content (Join-Path $repoRoot '.github\workflows\build-package.yml') -Raw
    $script:sampleWorkflow = Get-Content (Join-Path $repoRoot '.github\workflows\test-samples.yml') -Raw
    $script:collectAction = Get-Content (Join-Path $repoRoot '.github\actions\collect-metrics\action.yml') -Raw
    $script:reportAction = Get-Content (Join-Path $repoRoot '.github\actions\report-metrics\action.yml') -Raw
    $script:npmPackaging = Get-Content (Join-Path $repoRoot 'scripts\package-npm.ps1') -Raw
    $script:testReportWorkflow = Get-Content (Join-Path $repoRoot '.github\workflows\test-report.yml') -Raw

    # Extract the real inline PowerShell rather than testing a copy of the gates.
    function Get-JobText([string]$Workflow, [string]$Name) {
        $match = [regex]::Match($Workflow, "(?ms)^  $([regex]::Escape($Name)):\r?\n(?<body>.*?)(?=^  [\w-]+:|\z)")
        if (-not $match.Success) { throw "Job not found: $Name" }
        $match.Groups['body'].Value
    }

    function Get-RunScript([string]$Text, [string]$Step) {
        $header = [regex]::Match($Text, "(?m)^(?<indent> *)- name: $([regex]::Escape($Step))\r?$")
        if (-not $header.Success) { throw "Step not found: $Step" }
        $indent = $header.Groups['indent'].Value.Length
        $tail = $Text.Substring($header.Index + $header.Length)
        $match = [regex]::Match($tail, "(?m)^ {$($indent + 2)}run: \|\r?\n(?<body>(?:^ {$($indent + 4)}.*(?:\r?\n|\z)|^\r?\n)+)")
        if (-not $match.Success) { throw "Inline script not found: $Step" }
        $match.Groups['body'].Value -replace "(?m)^ {$($indent + 4)}", ''
    }

    function Get-UploadSteps([string]$Text) {
        @([regex]::Matches($Text, '(?ms)^    - (?:name|uses):.*?(?=^    - (?:name|uses):|\z)') |
            ForEach-Object Value | Where-Object { $_ -match 'uses: actions/upload-artifact@' })
    }

    function Test-MetricsCondition {
        param([string]$Condition, [string]$Event, [string]$Artifacts, [string]$Validation, [bool]$Cancelled = $false, [string]$Python = 'success', [string]$Native = 'success')
        $expression = $Condition.Replace('${{', '').Replace('}}', '').Trim().
            Replace('github.event_name', '$Event').
            Replace('needs.build-artifacts.result', '$Artifacts').
            Replace('needs.validate-tests.result', '$Validation').
            Replace('needs.validate-python.result', '$Python').
            Replace('needs.validate-devtools.result', '$Native').
            Replace('!cancelled()', '(-not $Cancelled)').
            Replace('!=', '-ne').
            Replace('==', '-eq').Replace('&&', '-and').Replace('||', '-or')
        & ([scriptblock]::Create("param(`$Event, `$Artifacts, `$Validation, `$Cancelled, `$Python, `$Native) ($expression)")) $Event $Artifacts $Validation $Cancelled $Python $Native
    }

    $script:buildGate = [scriptblock]::Create((Get-RunScript (Get-JobText $buildWorkflow 'build-and-package') 'Require all build and validation jobs'))
    $script:sampleGate = [scriptblock]::Create((Get-RunScript (Get-JobText $sampleWorkflow 'test-samples-result') 'Check results'))
    $script:sampleWrapperGate = [scriptblock]::Create((Get-RunScript (Get-JobText $buildWorkflow 'test-samples-result') 'Check results'))
    $script:environmentNames = @('NEEDS_JSON', 'PRE_MERGE', 'SAMPLE_RESULT', 'BUILD_RESULT', 'REUSE_ARTIFACTS', 'CHANGES_RESULT', 'CODE')
    $script:savedEnvironment = @{}
    foreach ($name in $environmentNames) {
        $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name)
    }
}

AfterAll {
    foreach ($name in $environmentNames) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name])
    }
}

Describe 'ADO Python build and ESRP release' {
    BeforeAll {
        $repoRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
        $script:adoBuild = Get-Content (Join-Path $repoRoot '.pipelines\templates\build.yaml') -Raw
        $script:adoTestJobs = Get-Content (Join-Path $repoRoot '.pipelines\templates\test-jobs.yaml') -Raw
        $script:adoEnvironment = Get-Content (Join-Path $repoRoot '.pipelines\templates\build-env.yaml') -Raw
        $release = Get-Content (Join-Path $repoRoot '.pipelines\release.yml') -Raw
        $script:docsStage = [regex]::Match($release, '(?ms)^    - stage: Release_MSLearn\r?\n.*?(?=^      variables:)').Value
        $pattern = '(?ms)^    - \$\{\{ if (?<gate>[^\r\n]+) \}\}:\r?\n      - stage: (?<name>Release_Npm|Release_PyPI)\r?\n(?<body>.*?)(?=^    - |\z)'
        $script:adoStages = @{}
        foreach ($match in [regex]::Matches($release, $pattern)) {
            $adoStages[$match.Groups['name'].Value] = @{
                Gate = $match.Groups['gate'].Value
                Body = $match.Groups['body'].Value
            }
        }
        if (-not $adoStages.ContainsKey('Release_PyPI') -or -not $adoStages.ContainsKey('Release_Npm')) {
            throw 'Expected branch-gated npm and PyPI release stages.'
        }
        $preflight = [regex]::Match($adoStages.Release_PyPI.Body,
            '(?m)^                script: \|\r?\n(?<body>(?:^                  .*(?:\r?\n|\z))+)' )
        if (-not $preflight.Success) { throw 'Missing Python release wheel preflight.' }
        $script:pythonReleasePreflight = $preflight.Groups['body'].Value -replace '(?m)^                  ', ''
    }

    It 'sets up Python and its reachable package source only in the shared environment' {
        $adoEnvironment | Should -Match 'task: UsePythonVersion@0'
        $adoEnvironment | Should -Match "versionSpec: '3\.12'"
        $adoEnvironment | Should -Match 'architecture: x64'
        $adoEnvironment | Should -Match 'task\.setvariable variable=PIP_INDEX_URL.*packagefeedproxy\.microsoft\.io/pypi/simple/'
        $adoBuild | Should -Not -Match 'task: UsePythonVersion|packagefeedproxy\.microsoft\.io/pypi'
    }

    It 'packages signed same-run native files without publishing them again' {
        $signing = $adoBuild.IndexOf('displayName: Code Sign ESRP - CLI')
        $packaging = $adoBuild.IndexOf('displayName: Package Python wheels')
        $packaging | Should -BeGreaterThan $signing
        $packaging | Should -BeLessThan $adoBuild.IndexOf('displayName: Verify shipped binaries are signed')
        $adoBuild | Should -Match 'filePath: .*scripts\\package-python\.ps1'
        $adoBuild | Should -Not -Match 'package-python\.ps1.*-BuildCli'
        $adoBuild | Should -Match 'arguments: "-Stable:\$\$\{\{ parameters\.stable \}\}"'
    }

    It 'publishes signed Python wheels from Build and runs metadata and wheel tests on a separate test agent' {
        $adoBuild | Should -Not -Match 'twine|test-python\.ps1'
        $artifact = $adoBuild.IndexOf('displayName: Upload Artifact - Python Wheels')
        $adoBuild.IndexOf('displayName: Verify shipped binaries are signed') | Should -BeLessThan $artifact
        $adoBuild | Should -Match 'arguments: .*artifacts/python'
        $adoBuild | Should -Match "(?m)^    contents: 'microsoft_winappcli-\*\.whl'\r?$"
        $adoBuild | Should -Match '(?m)^    artifactName: python-package\r?$'

        $adoTestJobs | Should -Match '(?m)^- job: Test_Python\r?$'
        $adoTestJobs | Should -Match 'twine==[0-9]+\.[0-9]+\.[0-9]+'
        $adoTestJobs | Should -Match 'twine check --strict'
        $adoTestJobs | Should -Match '\$wheels\.Count -ne 2'
        $adoTestJobs | Should -Match 'test-python\.ps1.*-WheelPath'
        $adoTestJobs | Should -Match "-OutputDirectory '.*artifacts\\python-validation'"
    }

    It 'gates PyPI publication exactly like npm on DoEsrp and the release branch' {
        $adoStages.Release_PyPI.Gate | Should -BeExactly $adoStages.Release_Npm.Gate
        $adoStages.Release_PyPI.Gate | Should -BeExactly "and(eq(parameters.DoEsrp, 'true'), startsWith(variables['Build.SourceBranch'], 'refs/heads/rel/v'))"
        $adoStages.Release_PyPI.Body | Should -Match 'dependsOn: \[Build, Release_GitHub\]'
        $adoStages.Release_PyPI.Body | Should -Match "stageDependencies\.Build\.Build\.outputs\['SetMeta\.version'\]"
    }

    It 'uses npm signing identity and DynWinRT PyPI ESRP settings without a checkout' {
        $python = $adoStages.Release_PyPI.Body
        $npm = $adoStages.Release_Npm.Body
        foreach ($key in @('ConnectedServiceName', 'keyvaultname', 'authcertname', 'signcertname',
            'clientid', 'owners', 'approvers', 'serviceendpointurl', 'mainpublisher', 'domaintenantid')) {
            $pattern = "(?m)^\s+$key`: (?<value>.+?)\r?$"
            [regex]::Match($python, $pattern).Groups['value'].Value |
                Should -BeExactly ([regex]::Match($npm, $pattern).Groups['value'].Value)
        }
        $python | Should -Match 'type: releaseJob'
        $python | Should -Match 'artifactName: python-package'
        $python | Should -Match 'task: EsrpRelease@11'
        $python | Should -Match "contenttype: 'PyPI'"
        $python | Should -Match "releasetitle: 'microsoft-winappcli "
        $python | Should -Match 'waitforreleasecompletion: true'
        $python | Should -Not -Match 'checkout:|filePath:|condition: always|twine upload|PYPI.*TOKEN'
    }

    It 'waits for successful PyPI publication on releases but rehearses docs without publishing on main' {
        $gate = [regex]::Escape($adoStages.Release_PyPI.Gate)
        $docsStage | Should -Match ('(?m)^      \$\{\{ if ' + $gate + ' \}\}:\r?\n' +
            '        dependsOn: \[Build, Release_GitHub, Release_PyPI\]\r?\n' +
            "        condition: and\(succeeded\(\), in\(dependencies\.Release_PyPI\.result, 'Succeeded', 'SucceededWithIssues'\)\)")
        $docsStage | Should -Match ('(?m)^      \$\{\{ else \}\}:\r?\n' +
            '        dependsOn: \[Build, Release_GitHub\]\r?\n' +
            "        condition: and\(succeeded\(\), eq\(variables\['Build.SourceBranch'\], 'refs/heads/main'\)\)")
    }

    It 'accepts only both platform wheels at the selected release version' {
        $directory = Join-Path $TestDrive 'release-wheel-set'
        New-Item -ItemType Directory -Path (Join-Path $directory 'python-package') -Force | Out-Null
        $script = $pythonReleasePreflight.Replace('$(Pipeline.Workspace)', $directory).
            Replace('$(version)', '0.7.2')
        $gate = [scriptblock]::Create($script)
        $x64 = Join-Path $directory 'python-package\microsoft_winappcli-0.7.2-py3-none-win_amd64.whl'
        $arm64 = Join-Path $directory 'python-package\microsoft_winappcli-0.7.2-py3-none-win_arm64.whl'
        { & $gate } | Should -Throw '*Expected two Python platform wheels*'
        Set-Content -LiteralPath $x64 -Value 'verified x64 fixture'
        { & $gate } | Should -Throw '*Expected two Python platform wheels*'
        Set-Content -LiteralPath $arm64 -Value 'verified arm64 fixture'
        { & $gate } | Should -Not -Throw
        Rename-Item -LiteralPath $x64 -NewName 'winapp_cli-0.7.2-py3-none-win_amd64.whl'
        { & $gate } | Should -Throw '*Expected exactly one*microsoft_winappcli*'
        Rename-Item -LiteralPath (Join-Path $directory 'python-package\winapp_cli-0.7.2-py3-none-win_amd64.whl') -NewName (Split-Path $x64 -Leaf)
        Rename-Item -LiteralPath $arm64 -NewName 'microsoft_winappcli-0.7.1-py3-none-win_arm64.whl'
        { & $gate } | Should -Throw '*Expected exactly one*win_arm64.whl*'
        Rename-Item -LiteralPath (Join-Path $directory 'python-package\microsoft_winappcli-0.7.1-py3-none-win_arm64.whl') -NewName (Split-Path $arm64 -Leaf)
        Set-Content -LiteralPath (Join-Path $directory 'python-package\unrelated-1.0-py3-none-any.whl') -Value 'not a release package'
        { & $gate } | Should -Throw '*Expected two Python platform wheels*'
    }
}

Describe 'Artifact-first workflow dependencies' {
    It 'publishes packages without tests and keeps the original check as a strict aggregate' {
        $producer = Get-JobText $buildWorkflow 'build-artifacts'
        $producer | Should -Match 'build-cli\.ps1 -Stage Package -SkipTests -SkipDocs'
        $producer | Should -Match '(?m)^\s+needs: build-parts\r?$'
        (Get-JobText $buildWorkflow 'build-parts') | Should -Match ([regex]::Escape("if: needs.changes.outputs.code == 'true'"))
        $producer | Should -Not -Match 'collect-metrics|test-results'
        $producer | Should -Match 'Downloads - awaiting validation'
        foreach ($artifact in @('cli-binaries', 'npm-package', 'msix-packages', 'nuget-packages', 'python-package')) {
            $producer | Should -Match "(?m)^\s+name: $artifact\r?$"
        }

        $gate = Get-JobText $buildWorkflow 'build-and-package'
        $gate | Should -Match '(?m)^\s+if: always\(\)'
        # metrics only reports results, so the required check does not wait for it.
        $gate | Should -Match 'needs: \[changes, docs-tests, build-parts, build-artifacts, validate-tests, validate-python, validate-docs, validate-devtools, e2e-test-ui, samples, package-age\]'
    }

    It 'builds each CLI and engine part on its own runner and packages them once' {
        $parts = Get-JobText $buildWorkflow 'build-parts'
        $parts | Should -Match 'stage: \[Cli, Engine\]'
        $parts | Should -Match 'arch: \[x64, arm64\]'
        $parts | Should -Match 'fetch-depth: 0'
        $parts | Should -Match ([regex]::Escape('build-cli.ps1 -Stage $env:STAGE -Architecture $env:ARCH -SkipTests -SkipDocs'))
        $parts | Should -Match 'name: part-\$\{\{ matrix.stage \}\}-\$\{\{ matrix.arch \}\}'
        $producer = Get-JobText $buildWorkflow 'build-artifacts'
        $producer | Should -Match 'fetch-depth: 0'
        $producer | Should -Match 'path: artifacts/cli/'
        foreach ($part in @('Cli-x64', 'Cli-arm64', 'Engine-x64', 'Engine-arm64')) {
            $producer | Should -Match "(?m)^\s+name: part-$part\r?$"
        }
        $producer | Should -Not -Match 'dotnet publish|build-devtools\.ps1'
    }

    It 'keeps formatting, lint and compilation gates on freshly generated npm commands' {
        $codegen = $npmPackaging.IndexOf('npm run generate-commands')
        $format = $npmPackaging.IndexOf('npm run format:check')
        $lint = $npmPackaging.IndexOf('npm run lint')
        $compile = $npmPackaging.IndexOf('npm run compile')
        $codegen | Should -BeGreaterThan -1
        $codegen | Should -BeLessThan $format
        $format | Should -BeLessThan $lint
        $lint | Should -BeLessThan $compile
        $npmPackaging | Should -Match 'npm run compile --ignore-scripts'
    }

    It 'starts validation, docs, UI E2E and samples from early artifacts, not the final gate' {
        foreach ($job in @('validate-tests', 'validate-python', 'validate-docs', 'e2e-test-ui', 'samples')) {
            $text = Get-JobText $buildWorkflow $job
            $text | Should -Match '(?m)^\s+needs: build-artifacts\r?$'
            $text | Should -Not -Match 'dotnet publish|needs: build-and-package'
        }
        (Get-JobText $buildWorkflow 'validate-tests') |
            Should -Match ([regex]::Escape('$testArgs.CliShard = [int]$env:CLI_SHARD'))
        (Get-JobText $buildWorkflow 'e2e-test-ui') | Should -Match 'test-e2e-winui-ui\.ps1'
        (Get-JobText $buildWorkflow 'e2e-test-ui') | Should -Match 'test-ui-coordination\.ps1'
        (Get-JobText $buildWorkflow 'validate-python') | Should -Match 'test-python\.ps1'
        (Get-JobText $buildWorkflow 'validate-python') | Should -Match 'name: python-package'
        (Get-JobText $buildWorkflow 'validate-python') | Should -Match 'microsoft_winappcli-\*-py3-none-\$\{\{ matrix\.wheel \}\}\.whl'
        (Get-JobText $buildWorkflow 'validate-python') | Should -Match "windows-11-arm, arch: arm64, python: '3\.13', wheel: win_arm64"
        (Get-JobText $buildWorkflow 'validate-python') | Should -Match "windows-11-arm, arch: arm64, python: '3\.14', wheel: win_arm64"
        (Get-JobText $buildWorkflow 'validate-python') | Should -Match '-WheelPath'
        (Get-JobText $buildWorkflow 'validate-python') | Should -Match '-OutputDirectory \.\\artifacts\\python-validation'
        (Get-JobText $buildWorkflow 'validate-python') | Should -Match 'path: artifacts/python/microsoft_winappcli-\*\.whl'
        (Get-JobText $buildWorkflow 'validate-python') | Should -Match '-IncludeUv'
        (Get-JobText $buildWorkflow 'validate-python') | Should -Match 'uv==0\.12\.1'
        (Get-JobText $buildWorkflow 'validate-python') | Should -Not -Match 'package-python\.ps1|-WinappPath'
        (Get-JobText $buildWorkflow 'build-artifacts') | Should -Match 'package-python\.ps1'
        # validate-devtools builds its own engine and fixtures, so it never waits for the build.
        $devtools = Get-JobText $buildWorkflow 'validate-devtools'
        $devtools | Should -Not -Match 'needs: build-artifacts|cli-binaries'
        (Get-JobText $buildWorkflow 'validate-docs') | Should -Match 'test-devtools-engine\.ps1 -EngineRoot \.\\artifacts\\cli'
    }

    It 'runs three CLI shards, auxiliary suites once, and UI Automation on isolated runners' {
        $validation = Get-JobText $buildWorkflow 'validate-tests'
        foreach ($lane in @('Cli-1', 'Cli-2', 'Cli-4', 'Auxiliary', 'UIAutomation')) {
            ([regex]::Matches($validation, "(?m)^\s+- lane: $lane\r?$")).Count | Should -Be 1
        }
        ([regex]::Matches($validation, '(?m)^\s+suite: Cli\r?$')).Count | Should -Be 3
        ([regex]::Matches($validation, '(?m)^\s+suite: Auxiliary\r?$')).Count | Should -Be 1
        $validation | Should -Match 'shard: 1'
        $validation | Should -Match 'shard: 2'
        $validation | Should -Match 'shard: 4'
        $validation | Should -Match 'fail-fast: false'
        $validation | Should -Match 'runs-on: windows-latest'
        $validation | Should -Match 'name: validation-results-\$\{\{ matrix.lane \}\}'
    }

    It 'reuses same-run packages safely on PRs and still builds for manual sample runs' {
        $sampleWorkflow | Should -Match '(?m)^  workflow_call:'
        $sampleWorkflow | Should -Match '(?m)^  workflow_dispatch:'
        $sampleWorkflow | Should -Not -Match '(?m)^  (pull_request|workflow_run|pull_request_target):'
        $sampleWorkflow | Should -Not -Match 'run-id:|github-token:'
        (Get-JobText $buildWorkflow 'samples') | Should -Match 'use-existing-artifacts: true'
        (Get-JobText $sampleWorkflow 'build') | Should -Match 'if: \$\{\{ !inputs.use-existing-artifacts \}\}'
        (Get-JobText $sampleWorkflow 'build') | Should -Match 'fetch-depth: 0'
        (Get-JobText $sampleWorkflow 'test-sample') | Should -Match 'needs.build.result == ''skipped'''
        (Get-JobText $sampleWorkflow 'test-sample') | Should -Match 'name: nuget-packages'
        (Get-JobText $sampleWorkflow 'test-sample') | Should -Not -Match 'continue-on-error: true'
    }

    It 'tests both Python samples with a same-run wheel rather than separate native or npm installations' {
        $producer = Get-JobText $sampleWorkflow 'build'
        $producer | Should -Match 'package-python\.ps1'
        $producer | Should -Match 'name: python-package'
        $producer | Should -Match 'path: artifacts/python/microsoft_winappcli-\*\.whl'
        $consumer = Get-JobText $sampleWorkflow 'test-sample'
        $consumer | Should -Match ([regex]::Escape("startsWith(matrix.sample, 'python-')"))
        $consumer | Should -Match ([regex]::Escape("!startsWith(matrix.sample, 'python-')"))
        $consumer | Should -Match 'matrix.sample == ''python-identity'''
        $consumer | Should -Match 'name: python-package'
        $consumer | Should -Match 'path: artifacts/python'
        $consumer | Should -Match 'Enable Developer Mode for Python identity testing'
        $consumer | Should -Not -Match 'package-python\.ps1|pip install.*microsoft-winappcli'
        $run = Get-RunScript $consumer 'Run ${{ matrix.sample }} test'
        $run | Should -Match ([regex]::Escape("if ('`${{ matrix.sample }}'.StartsWith('python-'))"))
        $run | Should -Match ([regex]::Escape('WinappPath = $packagePath'))
    }

    It 'retains all samples and preserves the main doc drift warning behavior' {
        $expected = 'cpp-app, cpp-winui-app, dotnet-app, dotnet-file-app, electron, flutter-app, maui-app, node-winui, packaging-cli, python-identity, rust-app, sparse-app, tauri-app, wpf-app, winui-app, winui-solution, winui-unpackaged-app'
        $sampleWorkflow | Should -Match ([regex]::Escape("sample: [$expected]"))
        (Get-JobText $buildWorkflow 'validate-docs') |
            Should -Match ([regex]::Escape("-FailOnDrift:(`$env:PRE_MERGE -eq 'true')"))
    }

    It 'holds merge queue runs to the PR bar: samples run and doc drift fails' {
        $buildWorkflow | Should -Match '(?m)^  merge_group:\r?\n    types: \[ checks_requested \]\r?\n    branches: \[ "main" \]'
        $samplesCondition = [regex]::Match((Get-JobText $buildWorkflow 'samples'), '(?m)^    if: (.+?)\r?$').Groups[1].Value
        $preMerge = @(
            foreach ($job in @('validate-docs', 'build-and-package')) {
                [regex]::Match((Get-JobText $buildWorkflow $job), '(?m)^        PRE_MERGE: (.+?)\r?$').Groups[1].Value
            }
        )
        $preMerge.Count | Should -Be 2
        foreach ($event in @('pull_request', 'merge_group', 'push', 'workflow_dispatch')) {
            $strict = $event -in @('pull_request', 'merge_group')
            Test-MetricsCondition $samplesCondition $event 'success' 'success' | Should -Be $strict
            foreach ($condition in $preMerge) {
                Test-MetricsCondition $condition $event 'success' 'success' | Should -Be $strict
            }
        }
        (Get-JobText $buildWorkflow 'test-samples-result') |
            Should -Match ([regex]::Escape("if: `${{ always() && (github.event_name == 'pull_request' || github.event_name == 'merge_group') }}"))
    }

    It 'cancels only superseded PR runs' {
        $buildWorkflow | Should -Match ([regex]::Escape('group: ${{ github.workflow }}-${{ github.event.pull_request.number || github.run_id }}'))
        $buildWorkflow | Should -Match ([regex]::Escape("cancel-in-progress: `${{ github.event_name == 'pull_request' }}"))
    }

    It 'does not report missing test artifacts for canceled runs but still reports failures' {
        $report = Get-JobText $testReportWorkflow 'report'
        $report | Should -Match ([regex]::Escape("if: github.event.workflow_run.conclusion != 'cancelled'"))
        $report | Should -Not -Match "conclusion == 'success'"
        $report | Should -Match 'artifact: test-results'
        $report | Should -Match 'fail-on-empty: false'
    }

    It 'joins package and test artifacts before collecting and reporting metrics' {
        $metrics = Get-JobText $buildWorkflow 'metrics'
        $metrics | Should -Match 'needs: \[build-artifacts, validate-tests, validate-python, validate-devtools\]'
        $metrics | Should -Match ([regex]::Escape("needs.validate-tests.result == 'success' || needs.validate-tests.result == 'failure'"))
        foreach ($artifact in @('cli-binaries', 'npm-package', 'msix-packages', 'nuget-packages', 'validation-results-Cli-1', 'validation-results-Cli-2', 'validation-results-Cli-4', 'devtools-validation-results', 'validation-results-Auxiliary', 'validation-results-UIAutomation', 'test-results')) {
            $metrics | Should -Match "(?m)^\s+name: $artifact\r?$"
        }
        $metrics.IndexOf('name: test-results') | Should -BeLessThan $metrics.IndexOf('uses: ./.github/actions/collect-metrics')
        $metrics | Should -Match 'path: artifacts/TestResults'
    }
}

Describe 'Partial reruns replace only owned artifacts' {
    It 'makes every upload in the build, sample and metrics paths rerunnable' {
        $uploads = @(
            Get-UploadSteps $buildWorkflow
            Get-UploadSteps $sampleWorkflow
            Get-UploadSteps $reportAction
        )
        $uploads.Count | Should -Be 20
        foreach ($upload in $uploads) {
            $upload | Should -Match '(?m)^        overwrite: true\r?$' -Because $upload
        }
    }

    It 'gives each concurrent PR producer a distinct name so a retry cannot replace siblings' {
        $names = @(
            foreach ($job in @('build-artifacts', 'metrics', 'validate-devtools', 'e2e-test-ui', 'validate-python')) {
                foreach ($step in (Get-UploadSteps (Get-JobText $buildWorkflow $job))) {
                    [regex]::Match($step, '(?m)^        name: (.+?)\r?$').Groups[1].Value
                }
            }
            $partUpload = @(Get-UploadSteps (Get-JobText $buildWorkflow 'build-parts'))
            $partUpload.Count | Should -Be 1
            $partName = [regex]::Match($partUpload[0], '(?m)^        name: (.+?)\r?$').Groups[1].Value
            foreach ($stage in 'Cli', 'Engine') {
                foreach ($arch in 'x64', 'arm64') {
                    $partName.Replace('${{ matrix.stage }}', $stage).Replace('${{ matrix.arch }}', $arch)
                }
            }
            $laneUpload = @(Get-UploadSteps (Get-JobText $buildWorkflow 'validate-tests'))
            $laneUpload.Count | Should -Be 1
            $laneName = [regex]::Match($laneUpload[0], '(?m)^        name: (.+?)\r?$').Groups[1].Value
            foreach ($lane in @('Cli-1', 'Cli-2', 'Cli-4', 'Auxiliary', 'UIAutomation')) {
                $laneName.Replace('${{ matrix.lane }}', $lane)
            }
            $sampleUpload = @(Get-UploadSteps (Get-JobText $sampleWorkflow 'test-sample'))
            $sampleUpload.Count | Should -Be 1
            $sampleName = [regex]::Match($sampleUpload[0], '(?m)^        name: (.+?)\r?$').Groups[1].Value
            $matrix = [regex]::Match($sampleWorkflow, '(?m)^        sample: \[(.+)\]').Groups[1].Value
            foreach ($sample in ($matrix -split ', ')) {
                $sampleName.Replace('${{ matrix.sample }}', $sample)
            }
            foreach ($step in (Get-UploadSteps $reportAction)) {
                [regex]::Match($step, '(?m)^        name: (.+?)\r?$').Groups[1].Value
            }
        )
        $names.Count | Should -Be 40
        $names | Should -Contain 'binding-owner-test-results'
        $names | Should -Contain 'devtools-overlay-observations'
        @($names | Where-Object { [string]::IsNullOrWhiteSpace($_) }).Count | Should -Be 0
        @($names | Group-Object | Where-Object Count -GT 1).Count | Should -Be 0
        (Get-JobText $sampleWorkflow 'build') | Should -Match 'if: \$\{\{ !inputs.use-existing-artifacts \}\}'
    }
}

Describe 'Failed validation reports without promoting the main baseline' {
    BeforeAll {
        $script:metricsJob = Get-JobText $buildWorkflow 'metrics'
        $script:metricsCondition = [regex]::Match($metricsJob, '(?m)^    if: (.+?)\r?$').Groups[1].Value
        $reportStep = [regex]::Match($metricsJob, '(?ms)^    - name: Report build metrics\r?\n(?<body>.*?)(?=^    - |\z)').Groups['body'].Value
        $script:reportCondition = [regex]::Match($reportStep, '(?m)^      if: (.+?)\r?$').Groups[1].Value
    }

    It 'publishes complete reports for successful or failed validation on PR, merge queue, main and manual runs' {
        foreach ($event in @('pull_request', 'merge_group', 'push', 'workflow_dispatch')) {
            foreach ($validation in @('success', 'failure', 'cancelled', 'skipped')) {
                foreach ($native in @('success', 'failure', 'cancelled', 'skipped')) {
                    $actual = Test-MetricsCondition $metricsCondition $event 'success' $validation -Native $native
                    $actual | Should -Be ($validation -in @('success', 'failure') -and $native -in @('success', 'failure'))
                }
                Test-MetricsCondition $metricsCondition $event 'failure' $validation | Should -BeFalse
                Test-MetricsCondition $metricsCondition $event 'success' $validation -Cancelled $true | Should -BeFalse
            }
        }
        $metricsJob.IndexOf('name: Upload combined test results') |
            Should -BeLessThan $metricsJob.IndexOf('name: Collect build metrics')
        $metricsJob | Should -Match '(?ms)- name: Upload combined test results\r?\n      if: \$\{\{ !cancelled\(\) \}\}'
    }

    It 'permits failed PR metrics but only successful non-PR runs can invoke baseline promotion' {
        $reportCondition | Should -Not -BeNullOrEmpty
        foreach ($event in @('pull_request', 'merge_group', 'push', 'workflow_dispatch')) {
            foreach ($validation in @('success', 'failure', 'cancelled', 'skipped')) {
                foreach ($native in @('success', 'failure', 'cancelled', 'skipped')) {
                    foreach ($python in @('success', 'failure', 'cancelled', 'skipped')) {
                        $actual = Test-MetricsCondition $reportCondition $event 'success' $validation -Native $native -Python $python
                        $actual | Should -Be ($event -ne 'merge_group' -and ($event -eq 'pull_request' -or ($validation -eq 'success' -and $native -eq 'success' -and $python -eq 'success')))
                    }
                }
            }
        }
        $metricsJob | Should -Match 'uses: \./\.github/actions/report-metrics'
        foreach ($step in @('Save metrics baseline', 'Delete old metrics baseline cache', 'Cache metrics baseline')) {
            $reportAction | Should -Match "(?m)- name: $step"
        }
    }
}

Describe 'Required build check outcomes' {
    BeforeEach {
        $script:results = @{}
        foreach ($job in @('build-parts', 'build-artifacts', 'validate-tests', 'validate-python', 'validate-docs', 'validate-devtools', 'e2e-test-ui', 'samples', 'package-age')) {
            $results[$job] = @{ result = 'success' }
        }
        $results['changes'] = @{ result = 'success'; outputs = @{ code = 'true'; restore = 'true' } }
        $results['docs-tests'] = @{ result = 'skipped' }
        $env:PRE_MERGE = 'true'
    }

    It 'passes a PR only when every dependency succeeds' {
        $env:NEEDS_JSON = $results | ConvertTo-Json -Compress -Depth 5
        { & $buildGate } | Should -Not -Throw
    }

    It 'rejects every failed, canceled, or skipped dependency' {
        foreach ($job in @($results.Keys)) {
            $passing = $results[$job].result
            foreach ($outcome in @('success', 'failure', 'cancelled', 'skipped') | Where-Object { $_ -ne $passing }) {
                $results[$job].result = $outcome
                $env:NEEDS_JSON = $results | ConvertTo-Json -Compress -Depth 5
                { & $buildGate } | Should -Throw -ExpectedMessage "*$job did not meet*"
            }
            $results[$job].result = $passing
        }
    }

    It 'allows only the deliberate sample skip on main and manual runs' {
        $env:PRE_MERGE = 'false'
        $results.samples.result = 'skipped'
        $env:NEEDS_JSON = $results | ConvertTo-Json -Compress -Depth 5
        { & $buildGate } | Should -Not -Throw
        $results.'validate-tests'.result = 'skipped'
        $env:NEEDS_JSON = $results | ConvertTo-Json -Compress -Depth 5
        { & $buildGate } | Should -Throw
    }

    It 'expects the package age check exactly when restore inputs changed' {
        $results.changes.outputs.restore = 'false'
        $env:NEEDS_JSON = $results | ConvertTo-Json -Compress -Depth 5
        { & $buildGate } | Should -Throw -ExpectedMessage '*package-age did not meet*'
        $results.'package-age'.result = 'skipped'
        $env:NEEDS_JSON = $results | ConvertTo-Json -Compress -Depth 5
        { & $buildGate } | Should -Not -Throw
    }

    It 'passes a docs-only change only when every lane is skipped and the docs tests pass' {
        foreach ($job in @($results.Keys)) { $results[$job].result = 'skipped' }
        $results.changes = @{ result = 'success'; outputs = @{ code = 'false'; restore = 'false' } }
        $results.'docs-tests'.result = 'success'
        $env:NEEDS_JSON = $results | ConvertTo-Json -Compress -Depth 5
        { & $buildGate } | Should -Not -Throw
        $results.'docs-tests'.result = 'failure'
        $env:NEEDS_JSON = $results | ConvertTo-Json -Compress -Depth 5
        { & $buildGate } | Should -Throw -ExpectedMessage '*docs-tests did not meet*'
        $results.'docs-tests'.result = 'success'
        $results.'validate-tests'.result = 'failure'
        $env:NEEDS_JSON = $results | ConvertTo-Json -Compress -Depth 5
        { & $buildGate } | Should -Throw -ExpectedMessage '*validate-tests did not meet*'
    }

    It 'fails closed when the change classification fails' {
        foreach ($job in @($results.Keys)) { $results[$job].result = 'skipped' }
        $results.changes = @{ result = 'failure'; outputs = @{} }
        $env:NEEDS_JSON = $results | ConvertTo-Json -Compress -Depth 5
        { & $buildGate } | Should -Throw -ExpectedMessage '*did not meet*'
    }
}

Describe 'Docs-only change classification' {
    BeforeAll {
        $script:classify = Get-RunScript (Get-JobText $buildWorkflow 'changes') 'Classify changed files'
    }

    It 'classifies <Case> as code=<Code>' -ForEach @(
        @{ Case = 'docs pages and root markdown'; Files = @('docs/usage.md', 'docs/guides/electron.md', 'README.md'); Code = 'false' }
        @{ Case = 'the npm usage guide that npm tests check'; Files = @('docs/usage.md', 'docs/npm-usage.md'); Code = 'true' }
        @{ Case = 'the Python guide that sample tests check'; Files = @('docs/usage.md', 'docs/guides/python.md'); Code = 'true' }
        @{ Case = 'the sample index schema that CLI tests read'; Files = @('docs/winui-sample-index.schema.json'); Code = 'true' }
        @{ Case = 'a code file moved into docs'; Files = @('docs/version.json', 'version.json'); Code = 'true' }
        @{ Case = 'plugin skills'; Files = @('plugins/winapp/skills/winapp-cli/SKILL.md'); Code = 'true' }
        @{ Case = 'a script beside docs'; Files = @('docs/usage.md', 'scripts/build-cli.ps1'); Code = 'true' }
        @{ Case = 'a non-markdown root file'; Files = @('version.json'); Code = 'true' }
        @{ Case = 'an empty diff'; Files = @(); Code = 'true' }
    ) {
        $output = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        $runner = [scriptblock]::Create("param(`$files, `$output) function git { if (`$args -notcontains '--no-renames') { throw 'Renames into docs/ would hide the moved file''s old path' }; `$global:LASTEXITCODE = 0; `$files }; `$env:GITHUB_OUTPUT = `$output; `$env:EVENT = 'pull_request'; `$env:PR_BASE = 'a'; `$env:PR_HEAD = 'b'
" + $classify)
        & $runner $Files $output | Out-Null
        (Get-Content $output)[0] | Should -Be "code=$Code"
    }

    It 'classifies <Case> as restore=<Restore>' -ForEach @(
        @{ Case = 'a central package version bump'; Files = @('src/winapp-CLI/Directory.Packages.props'); Restore = 'true' }
        @{ Case = 'a project file'; Files = @('src/winapp-CLI/WinApp.Cli/WinApp.Cli.csproj'); Restore = 'true' }
        @{ Case = 'the SDK pin, whose SDK packs this check does not compare'; Files = @('global.json'); Restore = 'false' }
        @{ Case = 'source code and docs only'; Files = @('src/winapp-CLI/WinApp.Cli/Program.cs', 'docs/usage.md'); Restore = 'false' }
    ) {
        $output = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        $runner = [scriptblock]::Create("param(`$files, `$output) function git { `$global:LASTEXITCODE = 0; `$files }; `$env:GITHUB_OUTPUT = `$output; `$env:EVENT = 'pull_request'; `$env:PR_BASE = 'a'; `$env:PR_HEAD = 'b'
" + $classify)
        & $runner $Files $output | Out-Null
        (Get-Content $output)[1] | Should -Be "restore=$Restore"
    }

    It 'always builds push and manual runs, which have no base to compare packages with' {
        $output = Join-Path $TestDrive 'push-output'
        $runner = [scriptblock]::Create("param(`$output) function git { throw 'no diff on push' }; `$env:GITHUB_OUTPUT = `$output; `$env:EVENT = 'push'
" + $classify)
        & $runner $output | Out-Null
        (Get-Content $output) | Should -Be @('code=true', 'restore=false')
    }
}

Describe 'Required sample check outcomes' {
    It 'keeps the sample report in the workspace when cleanup changes the working directory' {
        $workspace = Join-Path $TestDrive 'sample-report-workspace'
        $fixtureDir = Join-Path $workspace 'samples\fixture'
        $null = New-Item -ItemType Directory -Path $fixtureDir -Force
        @'
param([string]$WinappPath)
Describe 'Fixture sample' {
    AfterAll { Set-Location $PSScriptRoot }
    It 'runs successfully' { 1 | Should -Be 1 }
}
'@ | Set-Content (Join-Path $fixtureDir 'test.Tests.ps1')
        $runScript = Get-RunScript (Get-JobText $sampleWorkflow 'test-sample') 'Run ${{ matrix.sample }} test'
        $runScript = $runScript.Replace('${{ matrix.sample }}', 'fixture')
        $runner = Join-Path $workspace 'run.ps1'
        @"
`$env:GITHUB_WORKSPACE = '$workspace'
Set-Location '$workspace'
Import-Module Pester -MinimumVersion 5.0
$runScript
"@ | Set-Content $runner
        $output = & (Join-Path $PSHOME 'pwsh.exe') -NoProfile -File $runner 2>&1
        $LASTEXITCODE | Should -Be 0 -Because ($output -join "`n")
        Join-Path $workspace 'test-results-fixture.xml' | Should -Exist
        Join-Path $fixtureDir 'test-results-fixture.xml' | Should -Not -Exist
        (Get-JobText $sampleWorkflow 'test-sample') | Should -Match 'if-no-files-found: error'
    }

    It 'requires the expected build result and successful sample jobs for both entry points' {
        foreach ($reuse in @('true', 'false')) {
            $env:REUSE_ARTIFACTS = $reuse
            foreach ($build in @('success', 'failure', 'cancelled', 'skipped')) {
                $env:BUILD_RESULT = $build
                foreach ($tests in @('success', 'failure', 'cancelled', 'skipped')) {
                    $env:SAMPLE_RESULT = $tests
                    $expectedBuild = if ($reuse -eq 'true') { 'skipped' } else { 'success' }
                    if ($build -eq $expectedBuild -and $tests -eq 'success') {
                        { & $sampleGate } | Should -Not -Throw
                    } else {
                        { & $sampleGate } | Should -Throw
                    }
                }
            }
        }
    }

    It 'preserves the top-level required check and rejects skipped or canceled reusable workflows' {
        $env:CHANGES_RESULT = 'success'
        foreach ($code in @('true', 'false')) {
            $env:CODE = $code
            $expected = if ($code -eq 'true') { 'success' } else { 'skipped' }
            foreach ($outcome in @('success', 'failure', 'cancelled', 'skipped')) {
                $env:SAMPLE_RESULT = $outcome
                if ($outcome -eq $expected) {
                    { & $sampleWrapperGate } | Should -Not -Throw
                } else {
                    { & $sampleWrapperGate } | Should -Throw
                }
            }
        }
        $env:CHANGES_RESULT = 'failure'
        $env:SAMPLE_RESULT = 'skipped'
        { & $sampleWrapperGate } | Should -Throw
    }
}

Describe 'Metrics consume actual validation reports' {
    BeforeEach {
        $script:metricsRoot = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        $null = New-Item -ItemType Directory -Path (Join-Path $metricsRoot 'TestResults') -Force
        $null = New-Item -ItemType Directory -Path (Join-Path $metricsRoot 'TestResults\devtools') -Force
        $source = Get-RunScript $collectAction 'Parse test results'
        $script:parseMetrics = [scriptblock]::Create($source.Replace('${{ inputs.artifacts-path }}', $metricsRoot))
    }

    It 'refuses to publish a zero-test result before the reports arrive' {
        { & $parseMetrics } | Should -Throw -ExpectedMessage '*Missing test report*'
        Join-Path $metricsRoot 'test-summary.json' | Should -Not -Exist
    }

    It 'combines all five CLI and UI reports, including failures, without double-counting' {
        foreach ($name in @('WinApp.Cli.Tests.shard-1', 'WinApp.Cli.Tests.shard-2', 'WinApp.Cli.Tests.shard-4', 'WinApp.UIAutomation.Tests', 'devtools\WinApp.Cli.Tests.shard-3')) {
            @'
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Times start="2026-09-17T00:00:00Z" finish="2026-09-17T00:00:01Z" />
  <ResultSummary><Counters total="5" executed="4" passed="3" failed="1" /></ResultSummary>
</TestRun>
'@ | Set-Content (Join-Path $metricsRoot "TestResults\$name.trx")
        }
        & $parseMetrics
        $summary = Get-Content (Join-Path $metricsRoot 'test-summary.json') -Raw | ConvertFrom-Json
        $summary.total | Should -Be 25
        $summary.passed | Should -Be 15
        $summary.failed | Should -Be 5
        $summary.skipped | Should -Be 5
        $summary.durationMs | Should -Be 5000
    }

    It 'rejects partial or malformed reports instead of declaring success' {
        '<TestRun />' | Set-Content (Join-Path $metricsRoot 'TestResults\WinApp.Cli.Tests.shard-1.trx')
        { & $parseMetrics } | Should -Throw -ExpectedMessage '*Missing test report*'
        '<TestRun />' | Set-Content (Join-Path $metricsRoot 'TestResults\WinApp.Cli.Tests.shard-2.trx')
        '<TestRun />' | Set-Content (Join-Path $metricsRoot 'TestResults\WinApp.Cli.Tests.shard-4.trx')
        '<TestRun />' | Set-Content (Join-Path $metricsRoot 'TestResults\WinApp.UIAutomation.Tests.trx')
        { & $parseMetrics } | Should -Throw -ExpectedMessage '*Missing test report: devtools/WinApp.Cli.Tests.shard-3.trx*'
        '<TestRun />' | Set-Content (Join-Path $metricsRoot 'TestResults\devtools\WinApp.Cli.Tests.shard-3.trx')
        { & $parseMetrics } | Should -Throw -ExpectedMessage '*Missing or empty test counters*'
        Join-Path $metricsRoot 'test-summary.json' | Should -Not -Exist
    }

    It 'rejects an extra unsharded report rather than double-counting the CLI suite' {
        foreach ($name in @('WinApp.Cli.Tests.shard-1', 'WinApp.Cli.Tests.shard-2', 'WinApp.Cli.Tests.shard-4', 'WinApp.UIAutomation.Tests', 'WinApp.Cli.Tests', 'devtools\WinApp.Cli.Tests.shard-3')) {
            '<TestRun />' | Set-Content (Join-Path $metricsRoot "TestResults\$name.trx")
        }
        { & $parseMetrics } | Should -Throw -ExpectedMessage '*Expected exactly four test reports*'
    }

    It 'unions overlapping CLI shard coverage instead of counting shared source lines twice' {
        foreach ($shard in @(1, 2)) {
            $firstHits = if ($shard -eq 1) { 1 } else { 0 }
            $secondHits = if ($shard -eq 2) { 1 } else { 0 }
            $firstCondition = $firstHits * 100
            $secondCondition = $secondHits * 100
            @"
<coverage><packages><package name="CLI"><classes><class filename="shared.cs"><lines>
<line number="1" hits="$firstHits" condition-coverage="50% (1/2)"><conditions>
<condition number="0" coverage="$firstCondition%" />
<condition number="1" coverage="$secondCondition%" />
</conditions></line>
<line number="2" hits="$secondHits" />
</lines></class></classes></package></packages></coverage>
"@ | Set-Content (Join-Path $metricsRoot "TestResults\WinApp.Cli.Tests.shard-$shard.cobertura.xml")
        }
        @'
<coverage><packages><package name="CLI"><classes><class filename="shared.cs"><lines>
<line number="1" hits="1" />
</lines></class><class filename="native-bridge.cs"><lines>
<line number="1" hits="1" />
</lines></class></classes></package></packages></coverage>
'@ | Set-Content (Join-Path $metricsRoot 'TestResults\devtools\WinApp.Cli.Tests.shard-3.cobertura.xml')
        @'
<coverage><packages><package name="UI"><classes><class filename="ui.cs"><lines>
<line number="1" hits="1" />
<line number="2" hits="0" />
</lines></class></classes></package></packages></coverage>
'@ | Set-Content (Join-Path $metricsRoot 'TestResults\WinApp.UIAutomation.Tests.cobertura.xml')
        $source = (Get-RunScript $collectAction 'Parse coverage results').Replace('${{ inputs.artifacts-path }}', $metricsRoot)
        & ([scriptblock]::Create($source))
        $coverage = Get-Content (Join-Path $metricsRoot 'coverage-summary.json') -Raw | ConvertFrom-Json
        $coverage.lineCoverage | Should -Be 80
        $coverage.branchCoverage | Should -Be 100
    }
}
