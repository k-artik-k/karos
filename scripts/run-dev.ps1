param(
    [switch]$SafeMode,
    [switch]$CheckDesktop,
    [switch]$RestoreTaskbar
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

Push-Location "$root\src\KAROS.Renderer"
npm run build
Pop-Location

$argsList = @()
if ($SafeMode) { $argsList += "--safe" }
if ($CheckDesktop) { $argsList += "--check-desktop" }
if ($RestoreTaskbar) { $argsList += "--restore-taskbar" }

& $dotnet run --project "$root\src\KAROS.Host\KAROS.Host.csproj" -- @argsList
