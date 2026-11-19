# Publishes self-contained builds (no .NET or Windows App SDK install needed on the machine that runs them):
#   dist\HistScope\HistScope.exe        WinUI app (folder)
#   dist\histscope-cli\histscope.exe    command line (single file)
param([ValidateSet('x64', 'ARM64')][string]$Platform = 'x64')
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

# A stale MSBuildSDKsPath (e.g. left behind by an uninstalled scoop .NET) breaks SDK resolution.
if ($env:MSBuildSDKsPath -and -not (Test-Path $env:MSBuildSDKsPath)) {
    Write-Warning "Ignoring stale MSBuildSDKsPath: $env:MSBuildSDKsPath"
    Remove-Item Env:MSBuildSDKsPath
    if ($env:DOTNET_ROOT -and -not (Test-Path (Join-Path $env:DOTNET_ROOT 'shared\Microsoft.NETCore.App\9.*'))) { Remove-Item Env:DOTNET_ROOT }
}

$rid = "win-$($Platform.ToLower())"
dotnet publish HistScope.App\HistScope.App.csproj -c Release -p:Platform=$Platform -r $rid --self-contained -o dist\HistScope
if ($LASTEXITCODE) { exit $LASTEXITCODE }
dotnet publish HistScope.Cli\HistScope.Cli.csproj -c Release -r $rid -o dist\histscope-cli
if ($LASTEXITCODE) { exit $LASTEXITCODE }

Write-Host "`nBuilt:"
Write-Host "  $(Resolve-Path dist\HistScope\HistScope.exe)"
Write-Host "  $(Resolve-Path dist\histscope-cli\histscope.exe)"
