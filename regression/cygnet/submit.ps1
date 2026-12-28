. D:\WellSiteAutoPilot\lm-ports\spm-build\api.ps1
function Case($name, $outcome, $v, $s) {
    @{ name = $name; expectedOutcome = $outcome
       values = @($v.Keys | % { @{ name = $_; value = $v[$_] } })
       settings = @($s.Keys | % { @{ name = $_; value = $s[$_] } }) }
}
$sets = @{
    idle = [ordered]@{ MaxIdlePercent = 30; MinRunSeconds = 600 }
    eff  = [ordered]@{ LowEfficiency = 40; HighSpm = 8 }
}
$cases = @{
    idle = @(
        (Case 'High idle share' 'IDLE_TIME_HIGH' ([ordered]@{ IdleToday = 74124; RunToday = 4536 }) $sets.idle)
        (Case 'Idle within limit' 'IDLE_TIME_OK' ([ordered]@{ IdleToday = 1000; RunToday = 4000 }) $sets.idle)
        (Case 'Too little run time' 'IDLE_TOO_LITTLE_RUN' ([ordered]@{ IdleToday = 78586; RunToday = 74 }) $sets.idle))
    eff = @(
        (Case 'Low efficiency at high speed' 'EFF_LOW_FAST' ([ordered]@{ Eff = 5.8; Spm = 11 }) $sets.eff)
        (Case 'Low efficiency at low speed' 'EFF_LOW' ([ordered]@{ Eff = 20; Spm = 5 }) $sets.eff)
        (Case 'Healthy' 'EFF_OK' ([ordered]@{ Eff = 70; Spm = 6 }) $sets.eff))
}
$ids = Get-Content D:\WellSiteAutoPilot\lm-ports\cygnet-acl\lm-ids.json -Raw | ConvertFrom-Json
foreach ($k in 'idle', 'eff') {
    $id = $ids.$k; $d = Call GET "guided-module-drafts/$id"
    $r = Call POST "guided-module-drafts/$id/rules-cases-check" @{ expectedRevision = $d.revision; cases = $cases[$k] }
    if ($r.failed) { "$k check FAILED $($r.status) $($r.detail)"; continue }
    $list = if ($r.cases) { $r.cases } elseif ($r.results) { $r.results } else { $r }
    $list | % { "$k | $($_.name) | passed=$($_.passed) | got=$($_.result.outcomeCode)" }
    $s = Call POST "guided-module-drafts/$id/rules-submit" @{ expectedRevision = $d.revision; cases = $cases[$k] }
    if ($s.failed) { "$k submit FAILED $($s.status) $($s.detail)"; continue }
    "$k submitted rev $($s.revision) sha $($s.packageSha256)"
}
