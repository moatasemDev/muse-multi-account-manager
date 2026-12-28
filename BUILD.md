# Build

## A. On your Windows PC
1. Install the **.NET 10 SDK (x64)** from https://dotnet.microsoft.com/download. Visual Studio is not needed.
2. Optional, for the installer: NSIS 3 from https://nsis.sourceforge.io
3. Double-click `build.cmd` (or run `build.ps1` in PowerShell). Output: `dist\` — setup EXE (with NSIS), single-file portable EXE, portable zip, `SHA256SUMS.txt`.

## B. On GitHub (nothing to install)
Put this folder at the root of a **private** repository, including `.github`. Under **Actions**, run `build`. It runs the unit tests, publishes, builds the installer, runs the WebView2 self-test on Windows and offers the files as an artifact.

## Commands
    dotnet run --project tests\MuseMultiAccount.Tests -c Release
    dotnet publish src\MuseMultiAccount -c Release -r win-x64 --self-contained true -o dist\app
    tar -a -c -f dist\MuseMultiAccountManager-portable-x64.zip -C dist\app .
    dotnet publish src\MuseMultiAccount -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist\single
    makensis /DSOURCE=<full path>\dist\app /DOUTFILE=<full path>\dist\MuseMultiAccountManager-Setup.exe installer\setup.nsi

The WebView2 SDK is pinned to 1.0.4443.33 and the SDK band by `global.json` (10.0.100, roll-forward). Bump deliberately after a good CI run.

Compiling on Linux/macOS is possible for a syntax/type check only (`-p:EnableWindowsTargeting=true`); running and the self-test need Windows.

## CI verification (audit fixes)
Windows CI additionally runs: normal-path crash recovery (seed, kill, relaunch,
verify restore + notice + lock removal), a real v1.3.0-to-current update with
seeded isolated data, a failed-update rollback check, and uninstall keeping data.
Test hooks `--ci-seed` / `--ci-verify-recovery` exist only for these CI checks and
write markers under the app data folder; they never touch real accounts in CI.
