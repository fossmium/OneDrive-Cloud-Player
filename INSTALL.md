# Building and running OneDrive Cloud Player

The app uses C#/XAML on **WinUI 3 (Windows App SDK)** targeting **.NET 10**, with a platform-agnostic `OneDrive-Cloud-Player.Core` library for Microsoft Graph, MSAL authentication, caching, settings, and ViewModels, and `LibVLCSharp.WinUI` + `VideoLAN.LibVLC.Windows` for media playback.

## Prerequisites

- Windows 10 (version 1903 / build 18362 or newer) or Windows 11.
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (supports building and running from the CLI without Visual Studio).
- Optional: Visual Studio 2022+ with the **Windows application development** workload for IDE debugging and MSIX Store publishing.

## Run locally (Unpackaged — default)

Unpackaged builds are the default for fast local development and standalone releases (no MSIX signing certificate or Developer Mode required).

### From a terminal

```powershell
dotnet build .\OneDrive-Cloud-Player\OneDrive-Cloud-Player.csproj -p:Platform=x64
.\OneDrive-Cloud-Player\bin\x64\Debug\net10.0-windows10.0.19041.0\OneDrive-Cloud-Player.exe
```

### From Visual Studio

1. Open `OneDrive-Cloud-Player.sln`.
2. Select **Debug**, **x64** (or **x86** / **ARM64**), and the **OneDrive-Cloud-Player (Unpackaged)** launch profile.
3. Press **F5** to build and launch.

If you aren't already signed in, the app opens its sign-in screen and authenticates via Windows Web Account Manager (WAM) on Windows (falling back to the system browser on `http://localhost` when WAM is unavailable, such as on future Linux builds). Your token cache, settings (`settings.json`), and per-user folder cache (`cache\`) are stored under `%LOCALAPPDATA%\OneDrive-Cloud-Player`.

## Building an MSIX package (Packaged release)

To build an MSIX package for sideloading or Microsoft Store distribution, pass `-p:WindowsPackageType=MSIX`:

```powershell
dotnet build .\OneDrive-Cloud-Player\OneDrive-Cloud-Player.csproj -c Release -p:Platform=x64 -p:WindowsPackageType=MSIX -p:GenerateAppxPackageOnBuild=true -p:AppxPackageSigningEnabled=false
```

To sign the MSIX package with your own certificate, omit `-p:AppxPackageSigningEnabled=false` (or use Visual Studio's **Project → Publish → Create App Packages**) and follow [this guide](https://github.com/TimGels/OneDrive-Cloud-Player/wiki/Installing-the-self-signed-version-of-OneDrive-Cloud-Player).

## Running tests

```powershell
dotnet test .\OneDrive-Cloud-Player.Core.Tests\OneDrive-Cloud-Player.Core.Tests.csproj
```
