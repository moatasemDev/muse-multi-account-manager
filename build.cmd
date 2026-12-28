@echo off
rem Needs the .NET 10 SDK. NSIS is optional and adds the installer. No Visual Studio.
setlocal
cd /d "%~dp0"
where dotnet >nul 2>nul || (echo .NET SDK not found. Install the .NET 10 SDK x64 from https://dotnet.microsoft.com/download & goto :fail)
dotnet --version || goto :fail
dotnet run --project tests\MuseMultiAccount.Tests -c Release || goto :fail
if exist dist rmdir /s /q dist
dotnet publish src\MuseMultiAccount -c Release -r win-x64 --self-contained true -o dist\app || goto :fail
tar -a -c -f dist\MuseMultiAccountManager-portable-x64.zip -C dist\app . || goto :fail
rem Single-file portable EXE (native WebView2 loader is extracted at first run).
dotnet publish src\MuseMultiAccount -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist\single || goto :fail
copy /y dist\single\MuseMultiAccount.exe dist\MuseMultiAccountManager-portable-x64.exe >nul || goto :fail
set "NSIS=%ProgramFiles(x86)%\NSIS\makensis.exe"
if exist "%NSIS%" (
  "%NSIS%" /DSOURCE="%~dp0dist\app" /DOUTFILE="%~dp0dist\MuseMultiAccountManager-Setup.exe" /DICON="%~dp0src\MuseMultiAccount\app.ico" installer\setup.nsi || goto :fail
) else (
  echo NSIS not found: installer skipped. The portable builds are ready.
)
powershell -NoProfile -Command "Get-ChildItem dist -File | Where-Object Name -ne 'SHA256SUMS.txt' | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name } | Set-Content dist\SHA256SUMS.txt" 2>nul
echo.
echo DONE. Output is in the dist folder.
if not defined CI pause
exit /b 0
:fail
echo.
echo BUILD FAILED. Read the first error above.
if not defined CI pause
exit /b 1
