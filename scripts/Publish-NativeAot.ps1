# Windows x64; requires .NET 10 SDK and the MSVC C++ desktop build tools.
[CmdletBinding()]
param(
    [string] $OutputDirectory,
    [string] $Version
)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') {
    throw 'Windows Native AOT must be published on Windows.'
}

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\TunnelTree.App\TunnelTree.App.csproj'
$output = if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { Join-Path $root 'artifacts\publish\native-aot\win-x64' } else { [IO.Path]::GetFullPath($OutputDirectory) }
$publishArguments = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:PublishAot=true', '-o', $output)
if ($Version) { $publishArguments += "-p:Version=$Version" }

# Use an isolated output directory; do not delete data or previous user files.
& dotnet @publishArguments
if ($LASTEXITCODE -ne 0) { throw "Native AOT publish failed: exit $LASTEXITCODE" }

$exe = Join-Path $output 'TunnelTree.App.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Native executable not found: $exe" }
if (Test-Path -LiteralPath (Join-Path $output 'TunnelTree.App.dll')) {
    throw "Managed application DLL found in the native output. Use a fresh output directory: $output"
}
$check = Start-Process -FilePath $exe -ArgumentList '--native-aot-check' -WorkingDirectory $output -PassThru
try {
    if (!$check.WaitForExit(30000)) {
        $check.Kill()
        throw 'Native AOT self-test timed out.'
    }
    if ($check.ExitCode -ne 0) { throw "Native AOT self-test failed: exit $($check.ExitCode)" }
}
finally { $check.Dispose() }
Write-Host 'Native AOT self-test passed.'
Write-Host "Native AOT executable: $exe"
Write-Host 'Keep the entire publish directory; Avalonia native libraries and sing-box may be separate files.'
