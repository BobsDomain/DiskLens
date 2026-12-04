@echo off
rem Builds DiskLens.exe and DiskLensCli.exe as self-contained single files into .\publish
rem Needs the .NET 10 SDK: winget install Microsoft.DotNet.SDK.10
setlocal
cd /d "%~dp0"

dotnet publish src\DiskLens.App\DiskLens.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish || goto :error
dotnet publish src\DiskLens.Cli\DiskLens.Cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish || goto :error

echo.
echo Done:  %~dp0publish\DiskLens.exe
echo        %~dp0publish\DiskLensCli.exe
goto :eof

:error
echo Build failed.
exit /b 1
