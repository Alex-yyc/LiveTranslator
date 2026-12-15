param(
    [string]$Python='python',
    [switch]$Prepared,
    [switch]$NoZip,
    [string]$Previous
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
        & $dotnet restore src/Updater/Updater.csproj
        if($LASTEXITCODE) {throw 'Updater restore failed'}
    }
    $out = Join-Path $root 'dist/LiveTranslator-1.3.1'
    & $dotnet publish src/Updater/Updater.csproj -c Release --no-restore -o "$root/.tools/updater"
    if($LASTEXITCODE) {throw 'Updater publish failed'}
    foreach($name in 'Updater.exe','Updater.dll','Updater.deps.json','Updater.runtimeconfig.json'){
        Copy-Item -LiteralPath "$root/.tools/updater/$name" -Destination $out
    }
    & $dotnet publish src/Desktop/LiveTranslator.csproj -c Release --no-restore -o $out
    if($LASTEXITCODE) {throw 'Publish failed'}
    & "$out/Runtime/python.exe" -B -X utf8 build/engine.py $out
    if($LASTEXITCODE) {throw 'Engine compile failed'}
    Copy-Item -Path 'docs/使用說明.txt','docs/NOTICES.md','docs/MIT-LICENSE.txt','docs/Apache-2.0.txt' -Destination $out
    Copy-Item -LiteralPath "$env:DOTNET_ROOT/LICENSE.txt" -Destination "$out/DOTNET-LICENSE.txt"
    Copy-Item -LiteralPath "$env:DOTNET_ROOT/ThirdPartyNotices.txt" -Destination "$out/DOTNET-ThirdPartyNotices.txt"
    if(!$NoZip) {
        $options=@()
        if($Previous){$options=@('--previous',$Previous)}
        & $Python -B -X utf8 build/package.py @options
        if($LASTEXITCODE) {throw 'Archive failed'}
    }
} finally {Pop-Location}
