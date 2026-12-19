# Installs the .NET SDK into the user profile: no admin rights, no PATH changes.
# Removing the install folder uninstalls it completely.
param(
    [string]$Channel = '10.0',
    [string]$InstallDir = (Join-Path $env:USERPROFILE '.dotnet')
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$script = Join-Path $PSScriptRoot '..\.downloads\dotnet-install\dotnet-install.ps1'
if (-not (Test-Path $script)) { throw "dotnet-install.ps1 is missing: $script" }

"Installing .NET SDK (channel $Channel) into $InstallDir"
& $script -Channel $Channel -InstallDir $InstallDir -NoPath

$dotnet = Join-Path $InstallDir 'dotnet.exe'
"--- SDKs ---"
& $dotnet --list-sdks
"--- runtimes ---"
& $dotnet --list-runtimes
"--- done ---"
