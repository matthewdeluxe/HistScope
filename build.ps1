# Publishes a self-contained HistScope build to .\dist\HistScope
param([ValidateSet('x64', 'ARM64')][string]$Platform = 'x64')
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

# A stale MSBuildSDKsPath (e.g. left behind by an uninstalled scoop .NET) breaks SDK resolution.
if ($env:MSBuildSDKsPath -and -not (Test-Path $env:MSBuildSDKsPath)) {
    Write-Warning "Ignoring stale MSBuildSDKsPath: $env:MSBuildSDKsPath"
    Remove-Item Env:MSBuildSDKsPath
    if ($env:DOTNET_ROOT -and -not (Test-Path $env:DOTNET_ROOT)) { Remove-Item Env:DOTNET_ROOT }
}

$rid = "win-$($Platform.ToLower())"
dotnet publish HistScope.App\HistScope.App.csproj -c Release -p:Platform=$Platform -r $rid --self-contained -o dist\HistScope
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Write-Host "`nBuilt: $(Resolve-Path dist\HistScope\HistScope.exe)"
