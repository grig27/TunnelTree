# Windows PowerShell 5.1+; no administrator rights required.
[CmdletBinding()]
param(
    [string] $Root
)

$ErrorActionPreference = 'Stop'

# Windows PowerShell may not have PSScriptRoot initialized during
# parameter-default evaluation. Resolve the default in the script body.
if ([string]::IsNullOrWhiteSpace($Root)) {
    $scriptDirectory = $PSScriptRoot
    if ([string]::IsNullOrWhiteSpace($scriptDirectory)) {
        $scriptPath = $MyInvocation.MyCommand.Path
        if ([string]::IsNullOrWhiteSpace($scriptPath)) {
            throw 'Cannot determine the script directory; specify -Root explicitly.'
        }
        $scriptDirectory = [System.IO.Path]::GetDirectoryName($scriptPath)
    }
    $Root = Join-Path $scriptDirectory '..\artifacts\sing-box'
}
$version = '1.14.10'
$assetName = "sing-box-$version-windows-amd64"
$url = "https://github.com/SagerNet/sing-box/releases/download/v$version/$assetName.zip"
# Pin from https://github.com/ScoopInstaller/Main/blob/master/bucket/sing-box.json
$expectedHash = 'd7511909646e200c4e37ca518755d9c111d890eb41db7314e88c92c5f8005a77'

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
