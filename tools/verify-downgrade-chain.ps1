param(
    [Parameter(Mandatory)][string]$Cli,
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][hashtable]$Profiles,
    [Parameter(Mandatory)][string]$Output,
    [switch]$RestoreLegacyAnalytics
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Invoke-RvtIO {
    & dotnet $cliPath @args | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "rvtio $($args[0]) exited with code $LASTEXITCODE."
    }
}

$cliPath = (Get-Item -LiteralPath $Cli).FullName
$inputFile = (Get-Item -LiteralPath $Source).FullName
$profileFiles = @{}
foreach ($year in 2026..2020) {
    if (!$Profiles.ContainsKey($year)) { throw "Missing profile for Revit $year." }
    $profileFiles[$year] = (Get-Item -LiteralPath $Profiles[$year]).FullName
}

$folder = (New-Item -ItemType Directory -Path $Output).FullName
$manifest = Join-Path $folder 'chain.jsonl'
$cliHash = (Get-FileHash -LiteralPath $cliPath -Algorithm SHA256).Hash
$libraryPath = Join-Path (Split-Path $cliPath) 'RvtIO.dll'
$libraryHash = (Get-FileHash -LiteralPath $libraryPath -Algorithm SHA256).Hash
$previousHash = $null
foreach ($year in 2026..2020) {
    $profile = $profileFiles[$year]
    $result = Join-Path $folder "$year.rvt"
    $writeReport = Join-Path $folder "$year.downgrade.json"
    $coverageReport = Join-Path $folder "$year.coverage.json"
    $inputHash = (Get-FileHash -LiteralPath $inputFile -Algorithm SHA256).Hash
    if ($previousHash -and $inputHash -ne $previousHash) {
        throw "The output of the previous step changed before the downgrade to $year."
    }
    $profileHash = (Get-FileHash -LiteralPath $profile -Algorithm SHA256).Hash

    $restore = @(if ($RestoreLegacyAnalytics -and $year -eq 2022) { '--restore-legacy-analytics' })
    Invoke-RvtIO downgrade $inputFile --target-profile $profile --output $result --allow-loss --report $writeReport @restore
    $write = Get-Content -LiteralPath $writeReport -Raw | ConvertFrom-Json
    if ($write.source.release -ne ($year + 1) -or $write.profile.release -ne $year) {
        throw "The write report does not describe the expected step $($year + 1) to $year."
    }

    Invoke-RvtIO coverage $result --report $coverageReport --top 0
    $coverage = Get-Content -LiteralPath $coverageReport -Raw | ConvertFrom-Json
    $partitions = @($coverage.streams | Where-Object kind -eq 'partition')
    $width = if ($year -ge 2024) { 8 } else { 4 }
    if ($coverage.savedRelease -ne $year -or $coverage.schemaRelease -ne $year -or $coverage.idWidth -ne $width -or
        $partitions.Count -eq 0 -or @($partitions | Where-Object framing -ne 'ok').Count -gt 0 -or
        !$coverage.PSObject.Properties['records'] -or $coverage.records.totals.checksumMismatches -ne 0) {
        throw "Structural verification failed for $year. See $coverageReport."
    }
    if ((Get-FileHash -LiteralPath $inputFile -Algorithm SHA256).Hash -ne $inputHash -or
        (Get-FileHash -LiteralPath $profile -Algorithm SHA256).Hash -ne $profileHash) {
        throw "An input file changed during the downgrade to $year."
    }

    $previousHash = (Get-FileHash -LiteralPath $result -Algorithm SHA256).Hash
    [ordered]@{
        sourceRelease = $year + 1
        source = $inputFile
        sourceSha256 = $inputHash
        targetRelease = $year
        profile = $profile
        profileSha256 = $profileHash
        output = $result
        outputSha256 = $previousHash
        cliSha256 = $cliHash
        librarySha256 = $libraryHash
        idWidth = $width
        partitions = $partitions.Count
        checksums = 'ok'
    } | ConvertTo-Json -Compress | Add-Content -LiteralPath $manifest -Encoding UTF8

    $inputFile = $result
}

if ((Get-FileHash -LiteralPath $cliPath -Algorithm SHA256).Hash -ne $cliHash -or
    (Get-FileHash -LiteralPath $libraryPath -Algorithm SHA256).Hash -ne $libraryHash) {
    throw "The CLI or library changed during the downgrade chain."
}

Write-Output $manifest
