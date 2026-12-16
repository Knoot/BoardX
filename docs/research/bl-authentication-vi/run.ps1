param(
    [Parameter(Mandatory)][ValidateSet('1.40.8','1.44.1')][string]$GameVersion,
    [Parameter(Mandatory)][string]$GameRoot,
    [Parameter(Mandatory)][string]$RunnerRoot,
    [Parameter(Mandatory)][string]$ProbeDll,
    [Parameter(Mandatory)][string]$OutputFile
)
$ErrorActionPreference = 'Stop'
$GameRoot = (Resolve-Path -LiteralPath $GameRoot).Path
$ProbeDll = (Resolve-Path -LiteralPath $ProbeDll).Path
$OutputFile = [IO.Path]::GetFullPath($OutputFile)
$destination = Join-Path $GameRoot 'Plugins/BoardX.AuthResearch.dll'
$pending = Join-Path $GameRoot 'IPA/Pending'
$request = Join-Path $GameRoot 'UserData/BSTestRunner/run-once.json'
if ((Get-Process 'Beat Saber' -ErrorAction SilentlyContinue) -or
    !(Get-Process Steam -ErrorAction SilentlyContinue) -or
    (Test-Path -LiteralPath $request) -or
    ((Test-Path -LiteralPath $pending) -and (Get-ChildItem -LiteralPath $pending -File -Recurse)) -or
    (Test-Path -LiteralPath $destination) -or
    (Test-Path -LiteralPath $OutputFile) -or
    (Test-Path -LiteralPath "$OutputFile.partial")) {
    throw 'The game, Steam, pending installation, probe or output preflight failed.'
}
if ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $GameRoot 'Plugins/BoardX.dll')).Version.ToString() -ne '0.21.4.0') {
    throw 'Unexpected production BoardX version.'
}
$readerPath = Join-Path $GameRoot 'IPA/Libs/Mono.Cecil.dll'
Add-Type -Path $readerPath
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($ProbeDll)
try { $mvid = $assembly.MainModule.Mvid } finally { $assembly.Dispose() }
$probeHash = (Get-FileHash -LiteralPath $ProbeDll).Hash
$original = @{}
foreach ($name in 'BoardX', 'BeatLeader', 'ScoreSaber') {
    $original[$name] = (Get-FileHash -LiteralPath (Join-Path $GameRoot "Plugins/$name.dll")).Hash
}
$id = [guid]::NewGuid().ToString('N')
$runnerId = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff') + '-' + $id
$start = [DateTime]::UtcNow
if ($env:BOARDX_RESEARCH_VI_RUN -or $env:BOARDX_RESEARCH_VI_OUTPUT) { throw 'Scenario already armed.' }
Copy-Item -LiteralPath $ProbeDll -Destination $destination
try {
    if ((Get-FileHash -LiteralPath $destination).Hash -ne $probeHash) { throw 'Installed probe hash mismatch.' }
    $env:BOARDX_RESEARCH_VI_RUN = $id
    $env:BOARDX_RESEARCH_VI_OUTPUT = $OutputFile
    & (Join-Path $RunnerRoot 'test.ps1') -BeatSaberDir $GameRoot -Scenario startup -GameArguments '--no-yeet fpfc' -StartupWaitSeconds 50 -TimeoutSeconds 120 -RunId $runnerId
    $supervisorPath = Join-Path $RunnerRoot "TestResults/$runnerId/supervisor.json"
    $supervisor = Get-Content -LiteralPath $supervisorPath -Raw | ConvertFrom-Json
    $result = Get-Content -LiteralPath $OutputFile -Raw | ConvertFrom-Json
    if ($supervisor.status -ne 'completed' -or $supervisor.exitCode -ne 0 -or
        $result.run -cne $id -or $result.pid -ne $supervisor.pid -or
        $result.probeMvid -ne $mvid -or $result.gameVersion -ne $GameVersion -or
        ([DateTime]$result.launchUtc).ToUniversalTime() -lt $start -or !$result.stage) {
        throw 'Terminal status did not match the supervised launch.'
    }
    $result | ConvertTo-Json -Depth 12
}
finally {
    $env:BOARDX_RESEARCH_VI_RUN = $null
    $env:BOARDX_RESEARCH_VI_OUTPUT = $null
    if ((Test-Path -LiteralPath $destination) -and (Get-FileHash -LiteralPath $destination).Hash -eq $probeHash) {
        Remove-Item -LiteralPath $destination
    }
    foreach ($name in $original.Keys) {
        if ((Get-FileHash -LiteralPath (Join-Path $GameRoot "Plugins/$name.dll")).Hash -ne $original[$name]) {
            throw 'Production assembly changed unexpectedly.'
        }
    }
}
