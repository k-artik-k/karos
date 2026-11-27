# KAROS Development Guide

## Prerequisites

- **OS**: Windows 10 or Windows 11 (x64)
- **.NET SDK**: `.NET 10 SDK` (`10.0.404` or newer)
- **Node.js**: Node 20+ / npm 10+ (used solely at build time to compile `KAROS.Renderer` TypeScript with `esbuild`; zero runtime Node dependency)
- **WebView2 Runtime**: Microsoft Edge WebView2 Evergreen Runtime (preinstalled on Windows 11)

## Build & Run in Development

```powershell
# Build the TypeScript renderer
cd src\KAROS.Renderer
npm install
npm run build
cd ..\..

# Run unit & integration tests
dotnet test KAROS.sln

# Inspect Windows desktop attachment topology
.\scripts\run-dev.ps1 -CheckDesktop

# Launch KAROS attached to Windows desktop
.\scripts\run-dev.ps1

# Launch in safe mode (floating preview window without desktop attachment or taskbar auto-hide)
.\scripts\run-dev.ps1 -SafeMode
```

## Building a Release

```powershell
# Framework-dependent win-x64 release (requires .NET 10 Windows Desktop Runtime)
.\scripts\build-release.ps1

# Self-contained win-x64 release (includes .NET runtime)
.\scripts\build-release.ps1 -SelfContained
```

Output is generated under `publish\win-x64\`.

## Recovery & Diagnostics

- **Diagnostic Logs**: `%LOCALAPPDATA%\KAROS\logs\karos-YYYYMMDD.log`
- **Restore Taskbar State**: Run `KAROS.exe --restore-taskbar` or `.\scripts\recover-taskbar.ps1`
- **Safe Mode**: Run `KAROS.exe --safe` if shell integration fails or you need to inspect settings without attaching to `Progman`/`WorkerW`.
