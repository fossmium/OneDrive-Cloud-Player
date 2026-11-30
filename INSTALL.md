# Building and running OneDrive Cloud Player

The app currently uses C#/XAML on UWP, Microsoft Graph and MSAL for OneDrive access, and LibVLC for playback. It has not been ported to WinUI 3.

Use Visual Studio 2019 or 2022 with the UWP development tools and the Windows 10 SDK version 10.0.19041.0. Visual Studio 2022 has been verified for the Debug x64 build and local deployment. The project's minimum supported Windows version is 10.0.18362.0. The .NET SDK alone (`dotnet build` or `dotnet run`) does not provide the UWP build and deployment tools.

## Run locally

1. Enable Developer Mode in Windows Settings if it isn't already enabled.
2. Open `OneDrive-Cloud-Player.sln` in Visual Studio and select **Debug**, **x64**, and **Local Machine**.
3. Press **F5** to build, deploy, and launch the app. Debug builds disable package signing and bundling, so local development does not require a signing certificate.

If you aren't already signed in, the app opens its sign-in screen. With a valid cached sign-in, it opens the OneDrive browser instead. A Microsoft account is needed to browse OneDrive and stream media.

### Build and deploy from a terminal

Open **Developer PowerShell for VS 2022** (Windows PowerShell), change to the repository root, then run:

```powershell
MSBuild.exe .\OneDrive-Cloud-Player.sln /restore /p:Configuration=Debug /p:Platform=x64
if ($LASTEXITCODE -ne 0) { throw "Build failed. Deployment stopped." }
Add-AppxPackage -Register .\OneDrive-Cloud-Player\bin\x64\Debug\AppX\AppxManifest.xml -ErrorAction Stop
```

Launch **Cloud Player for OneDrive** from the Windows Start menu. Register the generated app layout as above, rather than trying to install the unsigned Debug `.msix` directly. If a Store copy is also installed, Visual Studio's **F5** reliably selects the development build.

The project explicitly disables nullable reference types to match UWP's C# 7.3 default, even when a parent `Directory.Build.props` enables them for other repositories.

### Playback limitation

Build and startup have been verified, not media playback. The current source still passes OneDrive URLs directly to the pinned UWP LibVLC package. Earlier playback testing encountered HTTPS certificate rejection in that package. The Windows-based streaming fix is not present in this source tree and is outside this build/launch setup.

## Create an installable package

To create a package for distribution, select **Release**, clean the solution and go to **Project > Publish > Create App Packages**. Release package signing remains enabled and requires your own signing certificate.

From there on, you can choose to deploy the built app packages locally, or sign them with your own certificate following [this guide](https://github.com/TimGels/OneDrive-Cloud-Player/wiki/Installing-the-self-signed-version-of-OneDrive-Cloud-Player).
