# Windows PowerShell 5.1+; no administrator rights required.
[CmdletBinding()]
param(
    [string] $Root,
    [switch] $ImportSchema
)

$ErrorActionPreference = 'Stop'

# Windows PowerShell may not have PSScriptRoot initialized during
# parameter-default evaluation. Resolve the default in the script body.
$scriptDirectory = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($scriptDirectory)) {
    $scriptPath = $MyInvocation.MyCommand.Path
    if ([string]::IsNullOrWhiteSpace($scriptPath)) {
        throw 'Cannot determine the script directory.'
    }
    $scriptDirectory = [System.IO.Path]::GetDirectoryName($scriptPath)
}
if ([string]::IsNullOrWhiteSpace($Root)) {
    $Root = Join-Path $scriptDirectory '..\artifacts\sing-box'
}
$package = Get-Content -LiteralPath (Join-Path $scriptDirectory 'engine-package.json') -Raw | ConvertFrom-Json
$version = $package.version
$assetName = "sing-box-$version-windows-amd64"
$url = "https://github.com/SagerNet/sing-box/releases/download/v$version/$assetName.zip"
# SHA-256 from the official GitHub release asset digest (verified against the ZIP).
$expectedHash = $package.sha256

$Root = [System.IO.Path]::GetFullPath($Root)
New-Item -ItemType Directory -Force -Path $Root | Out-Null
$archive = Join-Path $Root "$assetName.zip"
$engineDir = Join-Path $Root $assetName
$exe = Join-Path $engineDir 'sing-box.exe'
$schema = Join-Path $engineDir 'schema.json'

if (!(Test-Path -LiteralPath $archive -PathType Leaf)) {
    $download = "$archive.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        Write-Host "Downloading $url"
        & curl.exe -fL --retry 3 $url -o $download
        if ($LASTEXITCODE -ne 0) { throw "Download failed: exit $LASTEXITCODE" }
        $hash = (Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash
        if ($hash -ne $expectedHash) { throw "SHA256 mismatch: $hash" }
        Move-Item -LiteralPath $download -Destination $archive
    }
    finally {
        if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download -Force }
    }
}

$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($hash -ne $expectedHash) {
    throw "Cached archive SHA256 mismatch: $archive. Remove or replace this file before retrying."
}
Write-Host "Archive SHA256: $hash"

# Re-extract the verified archive so the executable matches the pinned package.
# The directory is reserved for the engine; do not store real VPN profiles here.
Expand-Archive -LiteralPath $archive -DestinationPath $Root -Force
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw "Executable not found in expected archive layout: $exe"
}

& $exe version
if ($LASTEXITCODE -ne 0) { throw "sing-box version failed: exit $LASTEXITCODE" }

$schemaTemp = Join-Path $engineDir "schema.$([guid]::NewGuid().ToString('N')).json"
try {
    & $exe schema -o $schemaTemp
    if ($LASTEXITCODE -ne 0) { throw "sing-box schema failed: exit $LASTEXITCODE" }
    if (!(Test-Path -LiteralPath $schemaTemp -PathType Leaf) -or
        (Get-Item -LiteralPath $schemaTemp).Length -eq 0) {
        throw 'Generated schema is missing or empty.'
    }
    Move-Item -LiteralPath $schemaTemp -Destination $schema -Force
}
finally {
    if (Test-Path -LiteralPath $schemaTemp) { Remove-Item -LiteralPath $schemaTemp -Force }
}

Write-Host ""
Write-Host "Executable: $exe"
Write-Host "Schema: $schema"
Write-Host "Schema bytes: $((Get-Item -LiteralPath $schema).Length)"
Write-Host "Schema SHA256: $((Get-FileHash -LiteralPath $schema -Algorithm SHA256).Hash)"

# Compare the real Windows schema with the bundled development snapshot.
# Import is explicit: never change the tracked source just by downloading the engine.
$bundled = [System.IO.Path]::GetFullPath((Join-Path $scriptDirectory '..\src\TunnelTree.App\Schemas\sing-box.schema.json'))
$schemaHash = (Get-FileHash -LiteralPath $schema -Algorithm SHA256).Hash
$matches = (Test-Path -LiteralPath $bundled -PathType Leaf) -and
    ((Get-FileHash -LiteralPath $bundled -Algorithm SHA256).Hash -eq $schemaHash)
if ($matches) {
    Write-Host 'Windows schema matches the bundled schema byte for byte.'
}
elseif ($ImportSchema) {
    $parsed = Get-Content -LiteralPath $schema -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($parsed.'$schema' -ne 'https://json-schema.org/draft/2020-12/schema' -or
        $null -eq $parsed.'$defs' -or $null -eq $parsed.properties.endpoints -or
        $null -eq $parsed.properties.inbounds -or $null -eq $parsed.properties.outbounds) {
        throw 'Generated file is not a compatible sing-box schema.'
    }
    Copy-Item -LiteralPath $schema -Destination $bundled -Force
    Write-Host "Imported original schema: $bundled"
    Write-Host 'Review the schema diff and rerun localization checks and tests before committing.'
}
else {
    Write-Warning 'Windows schema differs from the bundled snapshot. Inspect the diff, then use -ImportSchema to replace the bundled source explicitly.'
}
