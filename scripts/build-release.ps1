param(
    [switch]$FrameworkDependent
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

Write-Host "[1/3] Building TypeScript renderer..."
Push-Location "$root\src\KAROS.Renderer"
npm run build
Pop-Location

$publishOut = "$root\publish\win-x64"
if (Test-Path $publishOut) { Remove-Item $publishOut -Recurse -Force }

Write-Host "[2/3] Publishing KAROS.Host (Release win-x64)..."
$scFlag = if ($FrameworkDependent) { "false" } else { "true" }
& $dotnet publish "$root\src\KAROS.Host\KAROS.Host.csproj" `
    -c Release `
    -r win-x64 `
    --self-contained $scFlag `
    -o $publishOut

Write-Host "[3/3] Release output ready at: $publishOut"
Get-ChildItem $publishOut | Select-Object Name, Length
