$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

$exe = "$root\publish\win-x64\KAROS.exe"
if (Test-Path $exe) {
    & $exe --restore-taskbar
} else {
    & $dotnet run --project "$root\src\KAROS.Host\KAROS.Host.csproj" -- --restore-taskbar
}
