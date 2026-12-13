param(
    [string]$Output = (Join-Path $PSScriptRoot "..\publish\DSViewMCP"),
    [string]$Configuration = "Release",
    [switch]$NoZip
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if ([System.IO.Path]::IsPathRooted($Output)) {
    $Output = [System.IO.Path]::GetFullPath($Output)
} else {
    $Output = [System.IO.Path]::GetFullPath((Join-Path $root $Output))
}
$appProject = Join-Path $root "src\DSViewMCP.App\DSViewMCP.App.csproj"
$bridgeProject = Join-Path $root "src\DSViewMCP.Bridge\DSViewMCP.Bridge.csproj"

Write-Host "Publishing DSView MCP to $Output"
if (Test-Path $Output) {
    Remove-Item $Output -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $Output | Out-Null

dotnet publish $appProject `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:Platform=x64 `
    -p:WindowsAppSDKSelfContained=true `
    -p:DebugType=None `
    -o $Output

dotnet publish $bridgeProject `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:DebugType=None `
    -o $Output

$nativeSource = Join-Path $root "third_party\dsview-native"
$nativeTarget = Join-Path $Output "DsViewNative"
if (-not (Test-Path (Join-Path $nativeSource "libsigrok4dsl.dll"))) {
    throw "Headless runtime not found at $nativeSource. Keep third_party\dsview-native in the repository."
}

Copy-Item $nativeSource $nativeTarget -Recurse -Force
Copy-Item (Join-Path $root "README.md") $Output -Force
Copy-Item (Join-Path $root "LICENSE") $Output -Force
Copy-Item (Join-Path $root "THIRD_PARTY_NOTICES.md") $Output -Force

$appExe = Join-Path $Output "DsViewMCP.App.exe"
$bridgeExe = Join-Path $Output "DsViewMCP.Bridge.exe"
if (-not (Test-Path $appExe)) { throw "Published app executable was not found: $appExe" }
if (-not (Test-Path $bridgeExe)) { throw "Published bridge executable was not found: $bridgeExe" }

if (-not $NoZip) {
    $zip = "$Output.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $Output "*") -DestinationPath $zip -Force
    Write-Host "Created $zip"
}

Write-Host ""
Write-Host "Published app:    $appExe"
Write-Host "Published bridge: $bridgeExe"
Write-Host "Point your MCP client at the bridge executable."
