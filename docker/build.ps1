param(
    [string]$Image = "betterradio-build:local",
    [switch]$Rebuild
)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path

if ($Rebuild) {
    docker build -t $Image -f (Join-Path $root "Dockerfile") $root
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
} else {
    docker image inspect $Image *> $null
    if ($LASTEXITCODE -ne 0) {
        docker build -t $Image -f (Join-Path $root "Dockerfile") $root
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
}

$argsList = @("run", "--rm", "-v", "${root}:/work", "-w", "/work")
if ($env:YANDEX_CLIENT_ID) { $argsList += @("-e", "YANDEX_CLIENT_ID=$env:YANDEX_CLIENT_ID") }
if ($env:YANDEX_CLIENT_SECRET) { $argsList += @("-e", "YANDEX_CLIENT_SECRET=$env:YANDEX_CLIENT_SECRET") }
$argsList += $Image
& docker @argsList
exit $LASTEXITCODE
