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
if (-not (Test-Path $appExe)) { throw "Published app executable was not found: $appExe" }

# Native NuGet packages can carry very large symbol files; they are not needed at runtime.
Get-ChildItem $Output -Recurse -File -Filter *.pdb | Remove-Item -Force

if (-not $NoZip) {
    $zip = "$Output.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $Output "*") -DestinationPath $zip -Force
    Write-Host "Created $zip"
}

Write-Host ""
Write-Host "Published app:    $appExe"
Write-Host "Start DsViewMCP.App.exe and point an HTTP MCP client at http://127.0.0.1:5588/mcp."

