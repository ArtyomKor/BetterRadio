param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) {
    throw "vswhere.exe not found. Install Visual Studio 2022 or 2026 first."
}
$vsPath = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
if (-not $vsPath) {
    throw "Visual Studio installation not found."
}
$msbuild = Join-Path $vsPath "MSBuild\Current\Bin\MSBuild.exe"
$publicAssemblies = Join-Path $vsPath "Common7\IDE\PublicAssemblies"
if (-not (Test-Path (Join-Path $publicAssemblies "Microsoft.VisualStudio.TemplateWizardInterface.dll"))) {
    throw "Microsoft.VisualStudio.TemplateWizardInterface.dll not found in $publicAssemblies"
}

Write-Host "[vsix] Building VSIX project..."
& $msbuild (Join-Path $root "BetterRadioAddonVsix.csproj") /restore /p:Configuration=$Configuration "/p:VSPublicAssemblies=$publicAssemblies" /v:minimal
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$builtVsix = Get-ChildItem (Join-Path $root "bin\$Configuration") -Filter "*.vsix" -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $builtVsix) {
    throw "VSIX output not found after build."
}
$distDir = Join-Path $root "dist"
New-Item -ItemType Directory -Force $distDir | Out-Null
$vsix = Join-Path $distDir "BetterRadioAddonTemplates.vsix"
Copy-Item $builtVsix.FullName $vsix -Force
Write-Host "[vsix] Built: $vsix"
