# Needs the .NET 10 SDK. NSIS is optional and adds the installer. No Visual Studio.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw '.NET SDK not found. Install the .NET 10 SDK x64 from https://dotnet.microsoft.com/download'
}
dotnet --version
dotnet run --project tests/MuseMultiAccount.Tests -c Release
if ($LASTEXITCODE -ne 0) { throw 'Unit tests failed.' }
if (Test-Path dist) { Remove-Item dist -Recurse -Force }
dotnet publish src/MuseMultiAccount -c Release -r win-x64 --self-contained true -o dist/app
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
tar -a -c -f dist/MuseMultiAccountManager-portable-x64.zip -C dist/app .
if ($LASTEXITCODE -ne 0) { throw 'Portable zip failed.' }
# Single-file portable EXE (native WebView2 loader is extracted at first run).
dotnet publish src/MuseMultiAccount -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist/single
if ($LASTEXITCODE -ne 0) { throw 'Single-file publish failed.' }
Copy-Item dist/single/MuseMultiAccount.exe dist/MuseMultiAccountManager-portable-x64.exe
$nsis = Join-Path ${env:ProgramFiles(x86)} 'NSIS\makensis.exe'
if (Test-Path $nsis) {
    & $nsis "/DSOURCE=$PSScriptRoot\dist\app" "/DOUTFILE=$PSScriptRoot\dist\MuseMultiAccountManager-Setup.exe" "/DICON=$PSScriptRoot\src\MuseMultiAccount\app.ico" installer/setup.nsi
    if ($LASTEXITCODE -ne 0) { throw 'Installer build failed.' }
} else {
    Write-Host 'NSIS not found: installer skipped. The portable builds are ready.'
}
Get-ChildItem dist -File | Where-Object Name -ne 'SHA256SUMS.txt' | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name
} | Set-Content dist/SHA256SUMS.txt
Write-Host 'DONE. Output is in the dist folder.'
