# Offline authoring kit and package CLI regression. Needs no running stack.
# Usage: pwsh/powershell steps\30-offline-packaging.ps1 [-Trunk <path>]
param([string]$Trunk = 'D:\P4\WFT_Services\AutonomousModules\WellSiteAutoPilot\Trunk')
$ErrorActionPreference = 'Continue'
$env:NUGET_PACKAGES = 'D:\AppData\.nuget\packages'
$work = Join-Path $env:TEMP ('wsa-offline-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $work | Out-Null
$results = @()
function Check($name, [bool]$ok, $detail = '') {
    $script:results += [pscustomobject]@{ name = $name; ok = $ok }
    "{0} 30-offline/{1} {2}" -f ($(if ($ok) { 'PASS' } else { 'FAIL' })), $name, $detail
}
Push-Location $Trunk
try {
    $cli = "tools\WellSiteAutoPilot.Cli"
    dotnet build $cli -c Release 2>&1 | Out-Null
    function Wsa { dotnet run --no-build --project $cli -c Release -- @args 2>&1 }

    # Python and .NET offline hosts
    $py = py -3 modules/authoring/python/run_offline.py modules/authoring/fixtures/python-good.json 2>&1
    Check 'python-host-good-fixture' ($LASTEXITCODE -eq 0) "exit $LASTEXITCODE"
    Check 'python-report-offline-shadow' (($py -join "`n") -match '"mode": "OfflineShadow"')
    dotnet build modules/authoring/dotnet/OfflineRunner -c Release 2>&1 | Out-Null
    $dn = dotnet run --no-build --project modules/authoring/dotnet/OfflineRunner -c Release -- modules/authoring/fixtures/dotnet-good.json 2>&1
    Check 'dotnet-host-good-fixture' ($LASTEXITCODE -eq 0) "exit $LASTEXITCODE"
    Check 'dotnet-report-offline-shadow' (($dn -join "`n") -match 'OfflineShadow')

    # Bad fixture must fail with exit 2 and not crash
    $bad = Join-Path $work 'bad.json'
    '{ not json' | Set-Content $bad
    py -3 modules/authoring/python/run_offline.py $bad 2>&1 | Out-Null
    Check 'python-host-rejects-malformed-fixture' ($LASTEXITCODE -eq 2) "exit $LASTEXITCODE"
    dotnet run --no-build --project modules/authoring/dotnet/OfflineRunner -c Release -- $bad 2>&1 | Out-Null
    Check 'dotnet-host-rejects-malformed-fixture' ($LASTEXITCODE -eq 2) "exit $LASTEXITCODE"

    # Kit unit tests, including the cross-runtime job
    $env:WSA_TEST_DOTNET = '1'
    $ut = py -3 -m unittest discover -s modules/authoring/tests -p 'test_*.py' 2>&1
    Check 'kit-unit-tests-cross-runtime' ($LASTEXITCODE -eq 0) (($ut | Select-Object -Last 3) -join ' ')
    Remove-Item Env:WSA_TEST_DOTNET

    # Package CLI: validate, pack, verify, preflight, determinism and negative cases
    $manifest = 'modules\authoring\dotnet\manifest.json'
    $payload = Join-Path $work 'payload'
    New-Item -ItemType Directory $payload | Out-Null
    'placeholder payload' | Set-Content (Join-Path $payload 'readme.txt')
    $o = Wsa module validate $manifest
    Check 'cli-validate-manifest' ($LASTEXITCODE -eq 0) (($o | Select-Object -Last 1) -join '')
    $pkg1 = Join-Path $work 'a.wsamodule'; $pkg2 = Join-Path $work 'b.wsamodule'
    $o1 = Wsa module pack $manifest $payload $pkg1
    Check 'cli-pack' (($LASTEXITCODE -eq 0) -and (Test-Path $pkg1))
    Start-Sleep 2
    $o2 = Wsa module pack $manifest $payload $pkg2
    $h1 = (Get-FileHash $pkg1 -Algorithm SHA256).Hash.ToLower()
    $h2 = (Get-FileHash $pkg2 -Algorithm SHA256).Hash.ToLower()
    Check 'cli-pack-deterministic' ($h1 -eq $h2) $h1
    Check 'cli-pack-prints-digest' (($o1 -join ' ') -match $h1)
    $o = Wsa module verify $pkg1
    Check 'cli-verify' ($LASTEXITCODE -eq 0)
    $m = Get-Content $manifest -Raw | ConvertFrom-Json
    $id = if ($m.moduleId) { $m.moduleId } elseif ($m.identity) { $m.identity.moduleId } else { $m.id }
    $ver = if ($m.version) { $m.version } elseif ($m.identity) { $m.identity.version } else { '' }
    $o = Wsa module preflight $pkg1 $id $ver $h1 DotNet 1.1.0
    Check 'cli-preflight-match' ($LASTEXITCODE -eq 0) "id=$id ver=$ver"
    $o = Wsa module preflight $pkg1 $id $ver ('0' * 64) DotNet 1.1.0
    Check 'cli-preflight-hash-mismatch' (($LASTEXITCODE -eq 2) -and (($o -join ' ') -match 'MODULE_PACKAGE_HASH_MISMATCH'))
    $o = Wsa module preflight $pkg1 'other.module' $ver $h1 DotNet 1.1.0
    Check 'cli-preflight-identity-mismatch' (($LASTEXITCODE -eq 2) -and (($o -join ' ') -match 'MODULE_PACKAGE_IDENTITY_MISMATCH'))
    $o = Wsa module preflight $pkg1 $id $ver $h1 Python 1.1.0
    Check 'cli-preflight-runtime-mismatch' (($LASTEXITCODE -eq 2) -and (($o -join ' ') -match 'MODULE_RUNTIME_INCOMPATIBLE'))
    $o = Wsa module preflight $pkg1 $id $ver $h1 DotNet 0.0.1
    Check 'cli-preflight-sdk-too-old' (($LASTEXITCODE -eq 2) -and (($o -join ' ') -match 'MODULE_SDK_INCOMPATIBLE'))
    $trunc = Join-Path $work 'trunc.wsamodule'
    [IO.File]::WriteAllBytes($trunc, [IO.File]::ReadAllBytes($pkg1)[0..40])
    $o = Wsa module verify $trunc
    Check 'cli-verify-rejects-corrupt-archive' ($LASTEXITCODE -ne 0 -and (($o -join ' ') -notmatch 'Unhandled exception'))
} finally {
    Pop-Location
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
$fail = ($results | Where-Object { -not $_.ok }).Count
"TOTAL {0} checks, {1} failed" -f $results.Count, $fail
exit ($(if ($fail) { 1 } else { 0 }))
