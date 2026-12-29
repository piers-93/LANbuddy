@echo off
setlocal
pushd "%~dp0.." || exit /b 1
set "VERSION=%~1"
if not defined VERSION for /f "delims=" %%V in ('dotnet msbuild LANbuddy\LANbuddy.csproj -getProperty:Version') do set "VERSION=%%V"
set VERSION | findstr /r /x "VERSION=[0-9][0-9]*\.[0-9][0-9]*\.[0-9][0-9]*" >nul || goto failed
set "WORK=%CD%\LANbuddy\obj\packaging"
set "TOOLS=%CD%\LANbuddy\obj\packaging-tools"
set "DIST=%CD%\dist\%VERSION%\win-x64"
if not exist "%TOOLS%\wix.exe" (
	dotnet tool install wix --version 5.0.2 --tool-path "%TOOLS%" || goto failed
)
dotnet publish LANbuddy\LANbuddy.csproj -c Release -r win-x64 --self-contained true -o "%WORK%\publish" -p:Version=%VERSION% -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -p:DebugType=None || goto failed
"%TOOLS%\wix.exe" extension add -g WixToolset.UI.wixext/5.0.2 || goto failed
"%TOOLS%\wix.exe" build packaging\LANbuddy.wxs -arch x64 -ext WixToolset.UI.wixext/5.0.2 -culture de-DE -d "AppVersion=%VERSION%" -d "AppExe=%WORK%\publish\LANbuddy.exe" -intermediateFolder "%WORK%\wix" -o "%WORK%\LANbuddy-Setup.msi" || goto failed
if not exist "%DIST%" mkdir "%DIST%" || goto failed
copy /y "%WORK%\publish\LANbuddy.exe" "%DIST%\LANbuddy.exe" || goto failed
copy /y "%WORK%\LANbuddy-Setup.msi" "%DIST%\LANbuddy-Setup.msi" || goto failed
echo Distribution: "%DIST%"
popd
exit /b 0
:failed
echo Packaging failed. Use a numeric major.minor.patch version.
popd
exit /b 1
