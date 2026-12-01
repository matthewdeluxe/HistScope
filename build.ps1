# Publishes self-contained builds (no .NET or Windows App SDK install needed on the machine that runs them):
#   dist\HistScope\HistScope.exe        WinUI app (folder)
#   dist\histscope-cli\histscope.exe    command line (single file)
param([ValidateSet('x64', 'ARM64')][string]$Platform = 'x64')
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

# MSBuildSDKsPath / DOTNET_ROOT left by another .NET install (e.g. scoop) make the dotnet on PATH load the wrong
# SDK's build tasks. Ignore them unless they belong to the dotnet that will run (this affects only this script).
$dotnetDir = Split-Path (Get-Command dotnet -ErrorAction Stop).Source
foreach ($name in 'MSBuildSDKsPath', 'DOTNET_ROOT') {
    $value = [Environment]::GetEnvironmentVariable($name)
    if ($value -and -not $value.StartsWith($dotnetDir, [StringComparison]::OrdinalIgnoreCase)) {
        Write-Warning "Ignoring $name ($value): it belongs to a different .NET install than $dotnetDir"
        Remove-Item "Env:$name"
    }
}

$rid = "win-$($Platform.ToLower())"
dotnet publish HistScope.App\HistScope.App.csproj -c Release -p:Platform=$Platform -r $rid --self-contained -o dist\HistScope
if ($LASTEXITCODE) { exit $LASTEXITCODE }
dotnet publish HistScope.Cli\HistScope.Cli.csproj -c Release -r $rid -o dist\histscope-cli
if ($LASTEXITCODE) { exit $LASTEXITCODE }

Write-Host "`nBuilt:"
Write-Host "  $(Resolve-Path dist\HistScope\HistScope.exe)"
Write-Host "  $(Resolve-Path dist\histscope-cli\histscope.exe)"
