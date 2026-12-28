. D:\WellSiteAutoPilot\lm-ports\spm-build\api.ps1

function New-Input($id, $quantity, $alias, $unit) {
    [ordered]@{ id = $id; assetRole = 'well'; quantity = $quantity; access = 'Current'; canonicalUnit = $unit
        maximumAgeSeconds = 172800; allowUncertainQuality = $true
        valueSchema = @{ schemaId = "authoring.$id.number/v1"; schema = @{ type = 'number' } }
        requiredCapability = 'engineering.current'; alias = $alias; windowMinutes = $null; aggregation = $null }
}

function Save-Lm($sample, $moduleId, $title, $desc, $inputs, $rulesObj) {
    $d = Call POST "guided-module-samples/$sample/start" @{}
    $manifest = [ordered]@{
        manifestVersion = 2; moduleId = ($d.manifestJson | ConvertFrom-Json).moduleId; version = '1.0.0'; displayName = $title; publisher = 'WellSite AutoPilot'
        runtime = 'DotNet'; executionProfile = 'ScheduledOneShot'; entryPoint = 'contract.unset'; minimumSdkVersion = '1.2.0'
        assetRequirements = @(@{ role = 'well'; minimumCount = 1; maximumCount = 1; requiredAssetTypeKey = $null; requiredTraits = @() })
        dataRequirements = $inputs; commandRequirements = @(); description = $desc
        parameterSchema = $null; requiredAdapterKey = 'cygnet'; outputRequirements = @(); providerDependencies = $null }
    $rules = $rulesObj | ConvertTo-Json -Depth 30 -Compress
    $res = Call PUT "guided-module-drafts/$($d.id)" @{ manifestJson = ($manifest | ConvertTo-Json -Depth 30 -Compress); rulesJson = $rules; expectedRevision = $d.revision }
    if ($res.failed) { Write-Host "SAVE FAILED $title : $($res.status) $($res.detail)"; return }
    Write-Host "$title -> $($d.id) rev $($res.revision)"
    $d.id
}

$p = { param($id, $unit, $def, $min, $max) @{ id = $id; unit = $unit; default = $def; minimum = $min; maximum = $max; assignable = $true } }
function Rule($id, $when, $reason, $code, $title) { @{ id = $id; when = $when; reason = $reason; reasonCode = $code; outcomeCode = $code; title = $title; recommend = $null } }

# LM 1: idle time share, from the legacy idle time adjustment ACL's inputs
$lm1 = @{
    parameters = @((& $p 'MaxIdlePercent' '%' 30 0 100), (& $p 'MinRunSeconds' 's' 600 0 86400))
    calculations = @(
        @{ id = 'TotalSeconds'; expression = 'IdleToday + RunToday'; unit = 's' },
        @{ id = 'IdlePercent'; expression = 'if(TotalSeconds > 0, round(IdleToday * 100 / TotalSeconds, 1), 0)'; unit = '%' })
    rules = @(
        (Rule 'NoRunTime' 'RunToday < MinRunSeconds' 'The well ran {RunToday} s today, under the {MinRunSeconds} s needed to judge idle time.' 'IDLE_TOO_LITTLE_RUN' 'Too little run time to judge'),
        (Rule 'IdleHigh' 'IdlePercent > MaxIdlePercent' 'The well was idle {IdlePercent}% of today so far, above the {MaxIdlePercent}% limit.' 'IDLE_TIME_HIGH' 'Idle time is high'),
        (Rule 'IdleOk' 'true' 'The well was idle {IdlePercent}% of today so far, within the {MaxIdlePercent}% limit.' 'IDLE_TIME_OK' 'Idle time is within limit'))
}
$in1 = @((New-Input 'in-idle' 'RRLIDLTDY' 'IdleToday' 's'), (New-Input 'in-run' 'TMRUNT' 'RunToday' 's'))

# LM 2: rod load range
$lm2 = @{
    parameters = @((& $p 'MaxLoadLimit' 'lb' 30000 0 200000), (& $p 'MinLoadLimit' 'lb' 2000 0 200000), (& $p 'MinRangeLb' 'lb' 3000 0 100000))
    calculations = @(@{ id = 'LoadRange'; expression = 'MaxLoad - MinLoad'; unit = 'lb' })
    rules = @(
        (Rule 'MaxOver' 'MaxLoad > MaxLoadLimit' 'Yesterday''s maximum rod load was {MaxLoad} lb, above the {MaxLoadLimit} lb limit.' 'ROD_LOAD_MAX_HIGH' 'Maximum rod load is high'),
        (Rule 'MinUnder' 'MinLoad < MinLoadLimit' 'Yesterday''s minimum rod load was {MinLoad} lb, below the {MinLoadLimit} lb limit.' 'ROD_LOAD_MIN_LOW' 'Minimum rod load is low'),
        (Rule 'RangeSmall' 'LoadRange < MinRangeLb' 'The load range was {LoadRange} lb, under {MinRangeLb} lb: check the load cell.' 'ROD_LOAD_RANGE_SMALL' 'Load range is small'),
        (Rule 'Ok' 'true' 'Maximum {MaxLoad} lb, minimum {MinLoad} lb, range {LoadRange} lb: within limits.' 'ROD_LOAD_OK' 'Rod load is within limits'))
}
$in2 = @((New-Input 'in-max' 'RRLMXLDDLY' 'MaxLoad' 'lb'), (New-Input 'in-min' 'RRLMNLDDLY' 'MinLoad' 'lb'))

# LM 3: pump efficiency against average speed
$lm3 = @{
    parameters = @((& $p 'LowEfficiency' '%' 40 0 100), (& $p 'HighSpm' 'SPM' 8 0 30))
    calculations = @()
    rules = @(
        (Rule 'LowEffFast' 'Eff < LowEfficiency and Spm > HighSpm' 'Efficiency is {Eff}% at {Spm} SPM: slowing the pump should help.' 'EFF_LOW_FAST' 'Low efficiency at high speed'),
        (Rule 'LowEff' 'Eff < LowEfficiency' 'Efficiency is {Eff}%, below the {LowEfficiency}% review level.' 'EFF_LOW' 'Low efficiency'),
        (Rule 'Ok' 'true' 'Efficiency is {Eff}% at {Spm} SPM.' 'EFF_OK' 'Efficiency is fine'))
}
$in3 = @((New-Input 'in-eff' 'RRLEFFRT' 'Eff' '%'), (New-Input 'in-spm' 'RRLSPMAVG' 'Spm' 'SPM'))

$ids = @{}
$ids.load = (Save-Lm 'cygnet-rod-load-check' 'lm.cygnet-rod-load-range' 'CygNet daily rod load range' 'Checks yesterday''s maximum and minimum rod load. Advisory only.' $in2 $lm2)
$ids | ConvertTo-Json



