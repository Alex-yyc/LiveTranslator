param(
    [string]$Python='python',
    [switch]$Prepared,
    [switch]$NoZip
)
$ErrorActionPreference='Stop'
$root = (Resolve-Path "$PSScriptRoot/..").Path
Push-Location $root
try {
    $env:DOTNET_CLI_HOME=Join-Path $root '.tools/dotnethome'
    $env:DOTNET_ROOT=Join-Path $root '.tools/dotnet'
    $env:NUGET_PACKAGES=Join-Path $root '.tools/nuget'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
    $env:DOTNET_NOLOGO='true'
    $dotnet=Join-Path $env:DOTNET_ROOT 'dotnet.exe'
    if (!$Prepared) {
        & $Python -B build/prepare.py
        if($LASTEXITCODE) {throw 'Package preparation failed'}
        & $dotnet restore src/Desktop/LiveTranslator.csproj
        if($LASTEXITCODE) {throw 'Restore failed'}
    }
    $out = Join-Path $root 'dist/LiveTranslator-1.1.0'
    & $dotnet publish src/Desktop/LiveTranslator.csproj -c Release --no-restore -o $out
    if($LASTEXITCODE) {throw 'Publish failed'}
    Copy-Item -Path 'docs/使用說明.txt','docs/NOTICES.md','docs/MIT-LICENSE.txt','docs/Apache-2.0.txt' -Destination $out
    Copy-Item -LiteralPath "$env:DOTNET_ROOT/LICENSE.txt" -Destination "$out/DOTNET-LICENSE.txt"
    Copy-Item -LiteralPath "$env:DOTNET_ROOT/ThirdPartyNotices.txt" -Destination "$out/DOTNET-ThirdPartyNotices.txt"
    if(!$NoZip) {
        & $Python -B build/package.py
        if($LASTEXITCODE) {throw 'Archive failed'}
    }
} finally {Pop-Location}
