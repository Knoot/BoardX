[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Inspect', 'Stage', 'Arm', 'Read', 'Clean')][string]$Action,
    [Parameter(Mandatory)][string]$GameRoot,
    [Parameter(Mandatory)][string]$ProbeDll,
    [switch]$LiveAuthorized
)

$ErrorActionPreference = 'Stop'
$GameRoot = (Resolve-Path -LiteralPath $GameRoot).Path
$ProbeDll = (Resolve-Path -LiteralPath $ProbeDll).Path
$expected = @{
    'Plugins/BoardX.dll' = '853F0DCA81012AEC2C2BD9637931F8A1872323D679BB592C3DDB2173D6E1E7DF'
    'Plugins/BeatLeader.dll' = '0192324D8E88848E73A3CFC0ED4CC21A89A7C42E7271FD9778D661C5BB5E3081'
    'Plugins/ScoreSaber.dll' = 'BEB0B50B6DAD0DF5657785A7F3B09840CBFD8FB177C788ACF9C6E4C973AD0C94'
    'Plugins/ScoreSaber.pdb' = 'E627DD5DE5EC312B55CE84F03A88E7D20C2B49B294FA16D0C878F6E4FE6C4B8A'
    'Beat Saber_Data/Managed/OculusStudios.Platform.Core.dll' = '69EAA4D8EEFA22B051244BE7C41C3C8565BADD036CF09EA7F2F5ADCE539FD2DA'
    'Beat Saber_Data/Managed/OculusStudios.Platform.Steam.dll' = '0893E79D29ED2CE3CDA224084EE2E5FD14A2D49EC23EF79671A39395C754033A'
}
$files = 'prepared.json', 'result.json', 'after.json'
$probeName = 'BoardX.SSCountryPivotResearch.dll'
$active = Join-Path $GameRoot "Plugins/$probeName"
$pendingRoot = Join-Path $GameRoot 'IPA/Pending'
$pending = Join-Path $pendingRoot "Plugins/$probeName"
$work = Join-Path $GameRoot 'UserData/BoardX.SSCountryPivotResearch'
$manifest = Join-Path $work 'request.json'
$claim = Join-Path $work 'claim.json'
$hash = (Get-FileHash -LiteralPath $ProbeDll).Hash

function Check-ProtectedFiles {
    foreach ($name in $expected.Keys) {
        $original = Join-Path $GameRoot $name
        $queued = Join-Path $pendingRoot $name
        if ((Get-FileHash -LiteralPath $original).Hash -ne $expected[$name] -or (Test-Path -LiteralPath $queued)) {
            throw "Protected file or Pending state changed for $name. Stop before proceeding."
        }
    }
}

function Get-ProbeMvid {
    Add-Type -Path (Join-Path $GameRoot 'Libs/Mono.Cecil.dll')
    $assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($ProbeDll)
    try {
        if ($assembly.Name.Name -ne 'BoardX.SSCountryPivotResearch') { throw 'Unexpected research assembly.' }
        $assembly.MainModule.Mvid
    } finally { $assembly.Dispose() }
}

if ($Action -eq 'Inspect') {
    Check-ProtectedFiles
    [pscustomobject]@{
        stage = 'offline-inspect'; sha256 = $hash; mvid = (Get-ProbeMvid); protectedFilesMatch = $true
        probePending = (Test-Path -LiteralPath $pending); probeActive = (Test-Path -LiteralPath $active)
        manifestDirectoryPresent = (Test-Path -LiteralPath $work)
    }
    return
}

if ($Action -in @('Stage', 'Arm') -and !$LiveAuthorized) { throw 'Paused before live. Resume in the voice session with the owner before Stage or Arm.' }
$games = @(Get-Process -Name 'Beat Saber' -ErrorAction SilentlyContinue)

if ($Action -eq 'Stage') {
    Check-ProtectedFiles
    $mvid = Get-ProbeMvid
    if ($games.Count -ne 0 -or (Test-Path -LiteralPath $work) -or (Test-Path -LiteralPath $active) -or
        (Test-Path -LiteralPath $pending) -or @(Get-ChildItem -LiteralPath $pendingRoot -Recurse -File -ErrorAction SilentlyContinue).Count -ne 0) {
        throw 'The game, Pending directory or research files are already in use.'
    }
    New-Item -ItemType Directory -Path (Split-Path -Parent $pending) -Force | Out-Null
    [IO.File]::Copy($ProbeDll, $pending, $false)
    if ((Get-FileHash -LiteralPath $pending).Hash -ne $hash) { throw 'Pending probe SHA-256 mismatch.' }
    [pscustomobject]@{ stage = 'queued'; sha256 = $hash; mvid = $mvid }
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
        operation = 'CountryPivotMetadata'; selection = 'WakeUpCountry'; gameVersion = '1.44.1'; pid = $games[0].Id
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
        if ((Get-Item -LiteralPath $path).Length -gt 32768) { throw 'Unexpected result size.' }
        $a = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -DateKind String
        if ($a.run -cne $plan.runId -or $a.pid -ne $plan.pid -or $a.module -ne $mvid -or
            $a.sha256 -ne $hash -or $a.gameVersion -ne '1.44.1' -or
            ([DateTimeOffset]$a.utc) -gt ([DateTimeOffset]$plan.expiresUtc).AddSeconds(55) -or
            ([DateTimeOffset]$a.launchUtc) -gt [DateTimeOffset]$a.utc) { throw 'Result provenance mismatch.' }
        if ($games.Count -ne 1 -or $games[0].Id -ne $a.pid -or
            [Math]::Abs(($games[0].StartTime.ToUniversalTime() - ([DateTimeOffset]$a.launchUtc).UtcDateTime).TotalSeconds) -gt 2) {
            throw 'Result does not belong to the observed live game process.'
        }
        $a | Select-Object run, pid, launchUtc, utc, gameVersion, module, sha256, step, phase, reason,
            proofCalls, proofAvailable, exchangeAccepted, friendsCount, friendsStableAfter, requests, evidence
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
