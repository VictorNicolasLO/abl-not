@echo off
rem Builds release packages into dist\  (needs the .NET 8 SDK: https://dotnet.microsoft.com/download/dotnet/8.0)
setlocal
if exist dist rmdir /s /q dist
dotnet publish abl-not.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist\abl-not || exit /b 1
echo.
echo Done: dist\abl-not\abl-not.exe  (shaders\ and presets\ stay next to it)
