param(
    [Parameter(Mandatory)][string]$Model,
    [ValidateSet('probe', 'one', 'matched')][string]$Experiment = 'probe',
    [string]$Endpoint = 'http://127.0.0.1:8080/',
    [ValidateSet('json-schema', 'json-object', 'prompt')][string]$ResponseFormat = 'json-schema',
    [ValidateSet('stop', 'continue')][string]$Fallback = 'stop',
    [ValidateSet('compact-valley-i6c8c', 'woodland-region-i6c8c')][string]$Map = 'compact-valley-i6c8c',
    [ValidateSet('Easy', 'Medium', 'Hard')][string]$Difficulty = 'Medium',
    [UInt64]$WorldSeed = 17,
    [int]$ModelSeed = 42,
    [ValidateRange(1,120000)][int]$TimeoutMilliseconds = 30000,
    [ValidateRange(16,4096)][int]$MaxTokens = 512,
    [ValidateRange(0,2)][double]$Temperature = 0,
    [ValidateRange(30,1000000)][int]$Ticks = 180,
    [string]$Output = ''
)
$ErrorActionPreference = 'Stop'
if ($Experiment -eq 'matched' -and -not $PSBoundParameters.ContainsKey('Fallback')) { $Fallback = 'continue' }
$priorCommit = $env:DELSK_COMMIT
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    if (-not $Output) {
        $Output = Join-Path 'artifacts' ('r3-' + $Experiment + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
    }
    $Output = [IO.Path]::GetFullPath($Output)

    function Invoke-CheckedDotnet {
        & dotnet @args
        if ($LASTEXITCODE -ne 0) { throw "dotnet завершился с кодом $LASTEXITCODE. Вывод сохранён в $Output" }
    }
    function Write-InputJson($Path, $Value) {
        [IO.File]::WriteAllText($Path, ($Value | ConvertTo-Json -Depth 10), [Text.UTF8Encoding]::new($false))
    }

    New-Item -ItemType Directory -Path $Output | Out-Null
    $env:DELSK_COMMIT = 'unverified'
    if (Get-Command git -ErrorAction SilentlyContinue) {
        $commit = git rev-parse HEAD 2>$null
        if ($LASTEXITCODE -eq 0 -and $commit -match '^[0-9a-f]{40}$') {
            $dirty = git status --porcelain --untracked-files=normal
            if ($LASTEXITCODE -eq 0 -and -not $dirty) { $env:DELSK_COMMIT = $commit }
        }
    }
    Write-InputJson (Join-Path $Output 'run-environment.json') @{
        commit = $env:DELSK_COMMIT; powershell = $PSVersionTable.PSVersion.ToString()
        platform = [Environment]::OSVersion.VersionString; experiment = $Experiment
    }
    Invoke-CheckedDotnet restore src/Research.Runner --locked-mode
    Invoke-CheckedDotnet build src/Research.Runner -c Release --no-restore
    $runner = 'src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'
    $modelPath = Join-Path $Output 'model.json'
    $actors = @(2)
    if ($Experiment -eq 'matched') { $actors = @(2,3,4) }
    Write-InputJson $modelPath @{
        openAi = @{ endpoint = $Endpoint; model = $Model; temperature = $Temperature; maximumOutputTokens = $MaxTokens; seed = $ModelSeed; responseFormat = $ResponseFormat }
        runtime = @{ timeoutMilliseconds = $TimeoutMilliseconds; queueCapacity = 3 }
        hybridActors = $actors
    }
    Invoke-CheckedDotnet $runner --probe-model openai $modelPath
    if ($Experiment -eq 'probe') { return }

    $profilePath = Join-Path $Output 'profiles'
    Invoke-CheckedDotnet $runner --export-i6c8-profiles config/vnext/economy.i4-mobile-equipment.json $profilePath
    Copy-Item config/vnext/balance.b1.json $profilePath
    $gamePath = Join-Path $Output 'game.json'
    Write-InputJson $gamePath @{ seed = $WorldSeed; npcCount = 3; difficulty = $Difficulty; startingIndustry = 'woodworking' }
    $common = @('--scenario', "scenarios/vnext/$Map.json", '--economy', (Join-Path $profilePath 'i6c8d.json'),
        '--new-game', $gamePath, '--ticks', "$Ticks", '--research-human', 'ballot-only', '--research-ballot', 'self',
        '--research-continue-after-victory', 'true', '--progress', 'true', '--economy-sample', 'true',
        '--compress-controller-turns', 'true')
    if ($Experiment -eq 'matched') {
        Invoke-CheckedDotnet $runner @common --script baseline --output (Join-Path $Output 'algorithmic')
    }
    Invoke-CheckedDotnet $runner @common --script hybrid --model-wait true --model-study $Fallback --model-mode openai --model-config $modelPath --output (Join-Path $Output 'hybrid')
    Get-Content (Join-Path $Output 'hybrid/model-study.json')
    Write-Output "Экспорт $Output"
} finally {
    $env:DELSK_COMMIT = $priorCommit
    Pop-Location
}
