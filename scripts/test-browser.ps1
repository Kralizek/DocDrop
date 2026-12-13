#Requires -Version 7.0
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$ResultsDirectory = 'TestResults/browser',
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
$appHost = Join-Path $PWD 'tools/DocDrop.AppHost/DocDrop.AppHost.csproj'
$testProject = Join-Path $PWD 'tests/DocDrop.EndToEnd.Tests'
$appHostPid = $null
$limit = 128
$generated = @{}
$previousFrontend = $env:DOCDROP_E2E_FRONTEND
$previousLimit = $env:DOCDROP_E2E_UPLOAD_LIMIT

function Read-AspireJson($lines) {
    # The CLI can print human-readable progress before its JSON payload.
    $json = [regex]::Match(($lines -join "`n"), '(?ms)^\{.*^\}').Value
    if (!$json) { throw 'Aspire did not return a JSON result.' }
    $json | ConvertFrom-Json
}

try {
    $ports = @(4566, 5280, 5281, 15280, 19280, 20280)
    $busy = [System.Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners() |
        Where-Object Port -In $ports | Select-Object -ExpandProperty Port -Unique
    if ($busy) { throw "DocDrop test ports are in use: $($busy -join ', '). Stop your local AppHost or test against it using DOCDROP_E2E_FRONTEND." }

    $results = (New-Item -ItemType Directory -Path $ResultsDirectory -Force).FullName
    foreach ($file in 'appsettings.json', 'local-oidc-configuration.json') {
        $path = Join-Path $PWD "src/DocDrop.Frontend/wwwroot/$file"
        $generated[$path] = if ([IO.File]::Exists($path)) { ,([IO.File]::ReadAllBytes($path)) } else { $null }
    }

    $started = aspire start --apphost $appHost --non-interactive --isolated --format Json --launch-profile http -- `
        --DocDrop:Identity:Mode=Local --DocDrop:Postgres:PersistData=false `
        "--DocDrop:Identity:MaxDocumentSizeBytes=$limit" --DcpPublisher:RandomizePorts=false
    if ($LASTEXITCODE) { throw "Aspire start failed (exit $LASTEXITCODE)." }
    $appHostPid = (Read-AspireJson $started).appHostPid
    if (!$appHostPid) { throw 'Aspire start did not return an AppHost PID.' }

    aspire wait frontend --apphost $appHost --timeout 120 --non-interactive
    if ($LASTEXITCODE) {
        aspire describe --apphost $appHost --include-hidden --non-interactive
        aspire logs --apphost $appHost --include-hidden --tail 12 --non-interactive
        throw 'The frontend did not become healthy.'
    }

    # The API and the processor wait for the migrator to finish; check that it finished successfully.
    $migratorDescription = aspire describe migrator --apphost $appHost --format Json --non-interactive
    if ($LASTEXITCODE) { throw 'Could not describe the migrator.' }
    $migrator = (Read-AspireJson $migratorDescription).resources | Where-Object displayName -EQ 'migrator'
    if ($migrator.state -ne 'Finished' -or "$($migrator.exitCode)" -ne '0') {
        aspire logs migrator --apphost $appHost --non-interactive
        throw "The migrator did not complete successfully (state $($migrator.state), exit code $($migrator.exitCode))."
    }
    Write-Host "Migrator: $($migrator.state), exit code $($migrator.exitCode)."

    $description = aspire describe frontend --apphost $appHost --format Json --non-interactive
    if ($LASTEXITCODE) { throw 'Could not determine the frontend endpoint.' }
    $frontend = (Read-AspireJson $description).resources.urls | Where-Object name -EQ 'http' | Select-Object -ExpandProperty url
    if ($frontend -ne 'http://localhost:5280') { throw "Unexpected frontend origin: $frontend." }
    $env:DOCDROP_E2E_FRONTEND = $frontend
    $env:DOCDROP_E2E_UPLOAD_LIMIT = "$limit"

    $testArgs = @($testProject, '--configuration', $Configuration, '--logger', 'trx', '--results-directory', $results)
    if ($NoBuild) { $testArgs += '--no-build' }
    dotnet test @testArgs -- "NUnit.WorkDirectory=$results"
    if ($LASTEXITCODE) { throw "Browser test failed (exit $LASTEXITCODE). See $results." }
}
finally {
    try {
        if ($appHostPid) {
            aspire stop --pid $appHostPid --apphost $appHost --non-interactive
            if ($LASTEXITCODE) { throw "Could not stop AppHost PID $appHostPid (exit $LASTEXITCODE)." }
        }
    }
    finally {
        foreach ($file in $generated.Keys) {
            if ($null -eq $generated[$file]) { [IO.File]::Delete($file) }
            else { [IO.File]::WriteAllBytes($file, $generated[$file]) }
        }
        $env:DOCDROP_E2E_FRONTEND = $previousFrontend
        $env:DOCDROP_E2E_UPLOAD_LIMIT = $previousLimit
        Pop-Location
    }
}
