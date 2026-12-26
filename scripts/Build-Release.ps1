# Windows x64; build a clean native portable distribution, never package a live installation.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z]+([.-][0-9A-Za-z]+)*)?$')]
    [string] $Version,
    [string] $OutputDirectory
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Windows Native AOT must be published on Windows.' }
$root = Split-Path -Parent $PSScriptRoot
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root 'artifacts\release\dist' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $OutputDirectory) -and @(Get-ChildItem -LiteralPath $OutputDirectory -Force).Count) {
    throw "Release output is not empty: $OutputDirectory. Choose a new directory."
}
$stage = Join-Path $root ('artifacts\release\stage-' + [guid]::NewGuid().ToString('N'))
$app = Join-Path $stage 'app'
$dist = Join-Path $stage 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Assert-PortableArchive([string] $Zip, [bool] $Full) {
    $file = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        $names = @($file.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
        if ($names -notcontains 'TunnelTree.App.exe' -or $names -notcontains 'ru/TunnelTree.App.resources.dll') {
            throw "Required application or localization missing: $Zip"
        }
        if ($names | Where-Object { $_ -match '(?i)(^|/)(data|logs|configuration\.json|settings\.json|singbox-base\.json)(/|$)' }) {
            throw "User data detected in $Zip"
        }
        if ($names -contains 'TunnelTree.App.dll') { throw "Managed application found in $Zip" }
        if (($names -contains 'engine/sing-box.exe') -ne $Full) { throw "Unexpected engine contents: $Zip" }
        if ($Full -and ($names -notcontains 'engine/UPSTREAM-SOURCE.txt' -or $names -notcontains 'engine/GPL-3.0.txt')) { throw "Engine source/license notice missing." }
    }
    finally { $file.Dispose() }
}

try {
    & (Join-Path $PSScriptRoot 'Publish-NativeAot.ps1') -OutputDirectory $app -Version $Version
    $small = Join-Path $dist 'TunnelTree-win-x64.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $small, [IO.Compression.CompressionLevel]::Optimal, $false)
    Assert-PortableArchive $small $false

    $package = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'engine-package.json') -Raw | ConvertFrom-Json
    $asset = "sing-box-$($package.version)-windows-amd64"
    $engineRoot = Join-Path $stage 'upstream'
    & (Join-Path $PSScriptRoot 'Setup-SingBox.ps1') -Root $engineRoot
    $engine = Join-Path $app 'engine'
    Copy-Item -LiteralPath (Join-Path $engineRoot $asset) -Destination $engine -Recurse
    # Keep upstream files unmodified, including copyright and third-party notices.
    Copy-Item -LiteralPath (Join-Path $root 'licenses\sing-box-GPL-3.0.txt') -Destination (Join-Path $engine 'GPL-3.0.txt')
    @"
sing-box $($package.version), unmodified official Windows amd64 release.
Copyright (C) 2022 by nekohasekai <contact-sagernet@sekai.icu>
GNU GPL version 3 or (at your option) any later version.
Official binary and source release: https://github.com/SagerNet/sing-box/releases/tag/v$($package.version)
Corresponding upstream source: https://github.com/SagerNet/sing-box/tree/v$($package.version)
Source archive: https://github.com/SagerNet/sing-box/archive/refs/tags/v$($package.version).tar.gz
"@ | Set-Content -LiteralPath (Join-Path $engine 'UPSTREAM-SOURCE.txt') -Encoding UTF8
    $engineVersion = & (Join-Path $engine 'sing-box.exe') version
    if ($LASTEXITCODE -ne 0 -or ($engineVersion | Select-Object -First 1) -ne "sing-box version $($package.version)") {
        throw 'Bundled engine version verification failed.'
    }
    $full = Join-Path $dist 'TunnelTree-win-x64-full.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $full, [IO.Compression.CompressionLevel]::Optimal, $false)
    Assert-PortableArchive $full $true
    $sums = foreach ($zip in @($small, $full)) {
        "$((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($zip))"
    }
    $sums | Set-Content -LiteralPath (Join-Path $dist 'SHA256SUMS.txt') -Encoding ASCII
    New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
    Copy-Item -Path (Join-Path $dist '*') -Destination $OutputDirectory
    Write-Host "Release ${Version}: $OutputDirectory"
}
finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
