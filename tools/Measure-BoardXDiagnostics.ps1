[CmdletBinding()]
param([Parameter(Mandatory, Position=0)][string[]] $Path)

$ErrorActionPreference = 'Stop'
function Get-Distribution([double[]] $Values) {
    if ($Values.Count -eq 0) { return $null }
    $sorted = @($Values | Sort-Object)
    $middle = ($sorted.Count - 1) / 2
    [ordered]@{
        n = $sorted.Count
        median = ($sorted[[Math]::Floor($middle)] + $sorted[[Math]::Ceiling($middle)]) / 2
        p95 = $sorted[[Math]::Ceiling($sorted.Count * .95) - 1]
    }
}

$events = [Collections.Generic.List[object]]::new()
$files = foreach ($item in $Path) {
    $target = Get-Item -LiteralPath $item
    if ($target.PSIsContainer) { Get-ChildItem -LiteralPath $target.FullName -File -Filter '*.jsonl' }
    else { $target }
}
$truncated = 0
foreach ($file in ($files | Sort-Object FullName -Unique)) {
    $lines = @(Get-Content -LiteralPath $file.FullName)
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if (-not $lines[$i]) { continue }
        try { $row = $lines[$i] | ConvertFrom-Json -AsHashtable }
        catch {
            if ($i -eq $lines.Count - 1) { $truncated++; continue }
            throw "Invalid JSONL in $($file.Name) at line $($i + 1)"
        }
        if ($row.schema -notin 1,2,3,4,5) { throw "Unsupported diagnostic schema $($row.schema)" }
        $events.Add($row)
    }
}

$contexts = @{}
foreach ($row in $events) {
    if ($row.kind -eq 'cycle' -and $row.detail -eq 'started') {
        $contexts["$($row.session)/$($row.cycle)"] = $row
    }
}

$groups = $events | Where-Object kind -ne "sessionSummary" | Group-Object {
    $entry = $contexts["$($_.session)/$($_.cycle)"]
    $data = $entry.data
    $scenario = if ($data.visualPage -gt 10) { 'deepGlobal' } elseif ($data.visualPage -gt 0) { 'firstBlock' } else { 'unknown' }
    "$($_.game)|$($_.boardx)|$($_.schema)|$($_.session)|$($_.mode)|$($entry.provider)|$($data.scope)|$($data.columns)|$scenario|$($data.strategy)"
}
$result = foreach ($group in $groups) {
    $rows = @($group.Group)
    $starts = @($rows | Where-Object { $_.kind -eq 'cycle' -and $_.detail -eq 'started' })
    $http = @($rows | Where-Object kind -eq 'http')
    $sentCancelled = @($rows | Where-Object { $_.kind -eq 'httpCancelled' -and $_.detail -like '*:sent' })
    $byCycle = @{}
    $bytesByCycle = @{}
    foreach ($request in $http) {
        $key = [string]$request.cycle
        if (!$byCycle.ContainsKey($key)) { $byCycle[$key] = 0 }
        if (!$bytesByCycle.ContainsKey($key)) { $bytesByCycle[$key] = 0L }
        $byCycle[$key]++
        if ($request.data.bodyBytesKnown -ne $false) { $bytesByCycle[$key] += [long]$request.value }
    }
    $cache = @($rows | Where-Object kind -eq 'cache' | Group-Object detail | ForEach-Object {
        [ordered]@{ kind = $_.Name; perCycle = if ($starts.Count) { $_.Count / $starts.Count } }
    })
    $lookup = @($rows | Where-Object kind -eq 'lookup' | Group-Object detail | ForEach-Object {
        [ordered]@{ kind = $_.Name; perCycle = if ($starts.Count) { $_.Count / $starts.Count } }
    })
    [ordered]@{
        profile = $group.Name
        cycles = $starts.Count
        sent = $http.Count
        httpByPurpose = @($http | Group-Object detail | ForEach-Object {
            $requests = @($_.Group)
            $purpose = $_.Name
            [ordered]@{
                purpose = $purpose
                perCycle = if ($starts.Count) { $_.Count / $starts.Count }
                http404 = @($requests | Where-Object { $_.data.status -eq 404 }).Count +
                    @($rows | Where-Object { $_.kind -eq 'httpStatus' -and $_.detail -eq $purpose -and $_.value -eq 404 }).Count
                cancelled = @($sentCancelled | Where-Object detail -eq ($purpose + ':sent')).Count
            }
        })
        requestsPerCycle = Get-Distribution @($starts | ForEach-Object { $byCycle[[string]$_.cycle] ?? 0 })
        sentCancellationRate = if ($http.Count) { $sentCancelled.Count / $http.Count }
        bodyBytes = Get-Distribution @($http | Where-Object { $_.data.bodyBytesKnown -ne $false } | ForEach-Object { $_.value })
        bodyBytesUnknown = @($http | Where-Object { $_.data.bodyBytesKnown -eq $false }).Count
        httpOutcomes = @($http | Group-Object { $_.data.outcome } | ForEach-Object { [ordered]@{ outcome = $_.Name; count = $_.Count } })
        bytesPerCycle = Get-Distribution @($starts | ForEach-Object { $bytesByCycle[[string]$_.cycle] ?? 0 })
        queueMs = Get-Distribution @($http | ForEach-Object { if ($null -ne $_.data.queueMs) { $_.data.queueMs } })
        primaryMs = Get-Distribution @($rows | Where-Object { $_.kind -eq 'ready' -and $_.detail -eq 'primary' } | ForEach-Object { $_.ms })
        secondaryMs = Get-Distribution @($rows | Where-Object { $_.kind -eq 'ready' -and $_.detail -eq 'secondaryAndPersonal' } | ForEach-Object { $_.ms })
        parseMs = Get-Distribution @($rows | Where-Object kind -eq 'deserialize' | ForEach-Object { $_.ms })
        cache = $cache
        lookup = $lookup
        cacheSizes = @($rows | Where-Object kind -eq 'cacheSize' | Group-Object detail | ForEach-Object {
            [ordered]@{ kind = $_.Name; first = $_.Group[0].value; last = $_.Group[-1].value; distribution = Get-Distribution @($_.Group.value) }
        })
        revisitRate = $(
            $selections = @($rows | Where-Object kind -eq 'selection')
            if ($selections.Count) { @($selections | Where-Object detail -eq 'revisitDifficulty').Count / $selections.Count }
        )
        dropped = ($rows | Measure-Object dropped -Sum).Sum
    }
}
$comparison = $events | Where-Object kind -eq 'comparison' | Group-Object {
    $age = $_.data.cacheAgeMs
    $bucket = if ($age -lt 15000) { '0-15s' } elseif ($age -lt 30000) { '15-30s' }
        elseif ($age -lt 60000) { '30-60s' } elseif ($age -lt 120000) { '60-120s' } else { '120s+' }
    "$($_.game)|$($_.boardx)|$($_.provider)|$($_.data.scope)|$($_.data.page)|$($_.mode)|$($_.data.boardSource)|$bucket"
} | ForEach-Object {
    $valid = @($_.Group | Where-Object { $null -ne $_.data.comparison })
    [ordered]@{
        profile = $_.Name; attempts = $_.Count; comparable = $valid.Count
        overlapPercent = Get-Distribution @($valid | ForEach-Object { $_.data.comparison.Overlap })
        positionChanges = ($valid | ForEach-Object { $_.data.comparison.PositionChanges } | Measure-Object -Sum).Sum
        scoreChanges = ($valid | ForEach-Object { $_.data.comparison.ScoreChanges } | Measure-Object -Sum).Sum
    }
}
$behavior = $events | Where-Object kind -eq 'behavior' | Group-Object game, boardx, provider, detail | ForEach-Object {
    [ordered]@{ profile = $_.Name; events = $_.Count }
}
$handoffs = $events | Where-Object kind -eq 'handoff' | Group-Object game, boardx, provider, detail | ForEach-Object {
    $rows = $_.Group
    [ordered]@{
        profile = $_.Name; events = $_.Count
        ready = @($rows | Where-Object { $_.data.ready -eq $true }).Count
        inFlight = @($rows | Where-Object { $_.data.inFlight -eq $true }).Count
        reusedYou = @($rows | Where-Object { $_.data.reusedYou -eq $true }).Count
        reusedSecondary = @($rows | Where-Object { $_.data.reusedSecondary -eq $true }).Count
        newHttp = Get-Distribution @($rows | Where-Object { $null -ne $_.data.newHttp } | ForEach-Object { $_.data.newHttp })
        primaryMs = Get-Distribution @($rows | Where-Object { $null -ne $_.data.primaryMs } | ForEach-Object { $_.data.primaryMs })
    }
}
$sessionSummaries = $events | Where-Object kind -eq "sessionSummary" | Group-Object session | ForEach-Object {
    $_.Group | Sort-Object sequence -Descending | Select-Object -First 1
}
$ends = @{}
foreach ($row in ($events | Where-Object { $_.kind -eq "block" -and $_.detail -eq "ended" })) {
    $ends["$($row.session)/$($row.data.block)"] = $row
}
$blockUtilization = $events | Where-Object { $_.kind -eq "block" -and $_.detail -eq "created" } | Group-Object {
    "$($_.game)|$($_.boardx)|$($_.provider)|$($_.data.scope)|$($_.data.requested)"
} | ForEach-Object {
    $loaded = @($_.Group)
    $completed = @($loaded | Where-Object { $ends.ContainsKey("$($_.session)/$($_.data.block)") })
    [ordered]@{
        profile = $_.Name
        created = $loaded.Count
        ended = $completed.Count
        pageUtilization = Get-Distribution @($completed | ForEach-Object {
            if ($_.data.visualPages -gt 0) { $ends["$($_.session)/$($_.data.block)"].data.uniquePages / $_.data.visualPages }
        })
        recordUtilization = Get-Distribution @($completed | ForEach-Object {
            if ($_.value -gt 0) { $ends["$($_.session)/$($_.data.block)"].data.uniqueRecords / $_.value }
        })
        internalOnly = ($completed | ForEach-Object { $ends["$($_.session)/$($_.data.block)"].data.internalOnly } | Measure-Object -Sum).Sum
    }
}
[ordered]@{ ignoredTruncatedLastLines = $truncated; profiles = @($result); comparisons = @($comparison); behavior = @($behavior);
    handoffs = @($handoffs); blocks = @($blockUtilization); sessionSummaries = @($sessionSummaries) } | ConvertTo-Json -Depth 10
