[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Stage', 'Arm', 'Read', 'Clean')][string]$Action,
    [Parameter(Mandatory)][string]$GameRoot,
    [Parameter(Mandatory)][string]$ProbeDll
)

$ErrorActionPreference = 'Stop'
$GameRoot = (Resolve-Path -LiteralPath $GameRoot).Path
$ProbeDll = (Resolve-Path -LiteralPath $ProbeDll).Path
$expected = @{
    'BoardX' = '853F0DCA81012AEC2C2BD9637931F8A1872323D679BB592C3DDB2173D6E1E7DF'
    'BeatLeader' = '0192324D8E88848E73A3CFC0ED4CC21A89A7C42E7271FD9778D661C5BB5E3081'
    'ScoreSaber' = '6ABD900606E5E851E877280C5690922684F888AC95C24D1653A87B24F47B514F'
}
$files = 'prepared.json', 'result.json', 'after.json'
$probeName = 'BoardX.SSAuthResearch.dll'
$active = Join-Path $GameRoot "Plugins/$probeName"
$pendingRoot = Join-Path $GameRoot 'IPA/Pending'
$pending = Join-Path $pendingRoot "Plugins/$probeName"
$work = Join-Path $GameRoot 'UserData/BoardX.SSAuthResearch'
$manifest = Join-Path $work 'request.json'
$claim = Join-Path $work 'claim.json'
$hash = (Get-FileHash -LiteralPath $ProbeDll).Hash
$games = @(Get-Process -Name 'Beat Saber' -ErrorAction SilentlyContinue)

function Check-ProtectedFiles {
    foreach ($name in $expected.Keys) {
        $original = Join-Path $GameRoot "Plugins/$name.dll"
        $queued = Join-Path $pendingRoot "Plugins/$name.dll"
        if ((Get-FileHash -LiteralPath $original).Hash -ne $expected[$name] -or (Test-Path -LiteralPath $queued)) {
            throw "Protected file or Pending state changed for $name. Stop before proceeding."
        }
    }
}

function Get-ProbeMvid {
    Add-Type -Path (Join-Path $GameRoot 'Libs/Mono.Cecil.dll')
    $assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($ProbeDll)
    try { $assembly.MainModule.Mvid } finally { $assembly.Dispose() }
}

if ($Action -eq 'Stage') {
    Check-ProtectedFiles
    if ($games.Count -ne 0 -or (Test-Path -LiteralPath $work) -or (Test-Path -LiteralPath $active) -or
        (Test-Path -LiteralPath $pending) -or @(Get-ChildItem -LiteralPath $pendingRoot -Recurse -File -ErrorAction SilentlyContinue).Count -ne 0) {
        throw 'The game, Pending directory or research files are already in use.'
    }
    New-Item -ItemType Directory -Path (Split-Path -Parent $pending) -Force | Out-Null
    [IO.File]::Copy($ProbeDll, $pending, $false)
    if ((Get-FileHash -LiteralPath $pending).Hash -ne $hash) { throw 'Pending probe SHA-256 mismatch.' }
    [pscustomobject]@{ stage = 'queued'; sha256 = $hash; mvid = (Get-ProbeMvid) }
    return
}

if ($Action -eq 'Arm') {
    Check-ProtectedFiles
    if ($games.Count -ne 1 -or $games[0].Path -ne (Join-Path $GameRoot 'Beat Saber.exe') -or
        !(Get-Process -Name 'Steam' -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $work) -or
        (Test-Path -LiteralPath $pending) -or (Get-FileHash -LiteralPath $active).Hash -ne $hash) {
        throw 'Expected one running 1.44.1 game, Steam and the exact loaded probe.'
    }
    $run = [guid]::NewGuid().ToString('N')
    $record = [ordered]@{
        operation = 'VerifyOwnScore'; selection = 'RankedStandard'; gameVersion = '1.44.1'; pid = $games[0].Id
        researchMvid = (Get-ProbeMvid).ToString(); researchSha256 = $hash; runId = $run
        expiresUtc = [DateTimeOffset]::UtcNow.AddMinutes(15).ToString('O')
    }
    New-Item -ItemType Directory -Path $work | Out-Null
    [IO.File]::WriteAllText("$manifest.part", ($record | ConvertTo-Json -Compress))
    [IO.File]::Move("$manifest.part", $manifest)
    [pscustomobject]@{ stage = 'armed'; pid = $record.pid; run = $run; until = $record.expiresUtc }
    return
}

if ($Action -eq 'Read') {
    if (!(Test-Path -LiteralPath $claim)) { [pscustomobject]@{ stage = 'unclaimed' }; return }
    $plan = Get-Content -LiteralPath $claim -Raw | ConvertFrom-Json -DateKind String
    $mvid = Get-ProbeMvid
    foreach ($name in $files) {
        $path = Join-Path $work $name
        if (!(Test-Path -LiteralPath $path)) { continue }
        if ((Get-Item -LiteralPath $path).Length -gt 8192) { throw 'Unexpected result size.' }
        $a = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -DateKind String
        if ($a.run -cne $plan.runId -or $a.pid -ne $plan.pid -or $a.module -ne $mvid -or
            $a.sha256 -ne $hash -or $a.gameVersion -ne '1.44.1' -or
            ([DateTimeOffset]$a.utc) -gt ([DateTimeOffset]$plan.expiresUtc).AddSeconds(35) -or
            ([DateTimeOffset]$a.launchUtc) -gt [DateTimeOffset]$a.utc) { throw 'Result provenance mismatch.' }
        if ($games.Count -ne 1 -or $games[0].Id -ne $a.pid -or
            [Math]::Abs(($games[0].StartTime.ToUniversalTime() - ([DateTimeOffset]$a.launchUtc).UtcDateTime).TotalSeconds) -gt 2) {
            throw 'Result does not belong to the observed live game process.'
        }
        $a | Select-Object step, phase, reason, map, proofCalls, proofAvailable, exchangeAccepted, publicRank, viewerRank,
            friendsCount, friendsStableAfter, publicRequests, auth, viewer
    }
    return
}

if ($games.Count -ne 0) { throw 'Close Beat Saber normally before cleanup.' }
foreach ($path in $active, $pending) {
    if (Test-Path -LiteralPath $path) {
        if ((Get-FileHash -LiteralPath $path).Hash -ne $hash) { throw 'Probe path is occupied by a different binary.' }
        Remove-Item -LiteralPath $path
    }
}
if (Test-Path -LiteralPath $work) {
    $allowed = @('request.json', 'request.json.part', 'claim.json') + $files + @($files | ForEach-Object { "$($_).part" })
    $contents = @(Get-ChildItem -LiteralPath $work -Force)
    if (@($contents | Where-Object { $_.PSIsContainer -or $_.Name -notin $allowed }).Count -ne 0) {
        throw 'Unexpected research directory entries. Leave them untouched.'
    }
    foreach ($file in $contents) { Remove-Item -LiteralPath $file.FullName }
    Remove-Item -LiteralPath $work
}
Check-ProtectedFiles
[pscustomobject]@{ stage = 'clean'; protectedFilesMatch = $true }
