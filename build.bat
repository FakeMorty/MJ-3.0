@echo off
setlocal
rem ============================================================
rem  build.bat - build MJ-3.0 addons and install them into KSP
rem  Right-click this file - "Run as administrator".
rem  Usage: build.bat  [path to KSP folder]
rem ============================================================

cd /d "%~dp0"

set "KSPDIR=C:\Program Files (x86)\Steam\steamapps\common\Kerbal Space Program"
if not "%~1"=="" set "KSPDIR=%~1"

echo.
echo KSP folder: %KSPDIR%
echo.

if not exist "%KSPDIR%\KSP_x64_Data\Managed" goto :noksp
if not exist "%KSPDIR%\GameData\MechJeb2\Plugins\MechJeb2.dll" goto :nomechjeb
if not exist "%KSPDIR%\GameData\000_Harmony\0Harmony.dll" goto :noharmony

rem Writing into Program Files needs administrator rights.
fltmc >nul 2>nul
if "%ERRORLEVEL%"=="0" goto :admin_ok
echo %KSPDIR% | findstr /i "Program Files" >nul
if "%ERRORLEVEL%"=="0" goto :need_admin
:admin_ok

rem We need an SDK to build - a bare "dotnet" (runtime only) is not enough.
set "HAS_SDK="
for /f "delims=" %%i in ('dotnet --list-sdks 2^>nul ^| findstr /b /r "[0-9]"') do if not defined HAS_SDK set "HAS_SDK=1"
if defined HAS_SDK goto :build

echo The .NET SDK was not found on this computer.
echo.
echo It will be downloaded now - about 200 MB, ONCE EVER.
echo This is the slowest part of the whole setup: depending on
echo your connection it may take anywhere from 5 to 30 minutes.
echo DO NOT close this window - you may minimize it instead.
echo.
powershell -NoProfile -ExecutionPolicy Bypass -Command "$ProgressPreference='SilentlyContinue'; Invoke-WebRequest -UseBasicParsing https://dot.net/v1/dotnet-install.ps1 -OutFile dotnet-install.ps1"
if not "%ERRORLEVEL%"=="0" goto :nodotnet
rem .NET 10 is LTS - supported until November 2028. (8.0 went EOL in Nov 2026.)
powershell -NoProfile -ExecutionPolicy Bypass -Command "$ProgressPreference='SilentlyContinue'; & .\dotnet-install.ps1 -Channel 10.0"
if not "%ERRORLEVEL%"=="0" goto :nodotnet
set "PATH=%USERPROFILE%\.dotnet;%PATH%"
set "HAS_SDK="
for /f "delims=" %%i in ('dotnet --list-sdks 2^>nul ^| findstr /b /r "[0-9]"') do if not defined HAS_SDK set "HAS_SDK=1"
if not defined HAS_SDK goto :nodotnet
echo.
echo .NET SDK installed - starting the build.
echo.

:build
echo [1/3] Building MJCodeLocalization (Russian texts)...
dotnet build "src\MJCodeLocalization\MJCodeLocalization.csproj" -c Release -p:KSPDir="%KSPDIR%" --nologo -v minimal
if not "%ERRORLEVEL%"=="0" goto :fail

echo.
echo [2/3] Building MJAircraftApproach (approach and landing)...
dotnet build "src\MJAircraftApproach\MJAircraftApproach.csproj" -c Release -p:KSPDir="%KSPDIR%" --nologo -v minimal
if not "%ERRORLEVEL%"=="0" goto :fail

echo.
echo [3/3] Building MJAircraftDiagnostics (diagnostics window)...
dotnet build "src\MJAircraftDiagnostics\MJAircraftDiagnostics.csproj" -c Release -p:KSPDir="%KSPDIR%" --nologo -v minimal
if not "%ERRORLEVEL%"=="0" goto :fail

echo.
echo [4/4] Building MJSSTO (SSTO editor panel + autopilot)...
dotnet build "src\MJSSTO\MJSSTO.csproj" -c Release -p:KSPDir="%KSPDIR%" --nologo -v minimal
if not "%ERRORLEVEL%"=="0" goto :fail

rem Belt and braces: never copy files that do not exist.
if not exist "src\MJCodeLocalization\bin\Release\net48\MJCodeLocalization.dll" goto :fail
if not exist "src\MJAircraftApproach\bin\Release\net48\MJAircraftApproach.dll" goto :fail
if not exist "src\MJAircraftDiagnostics\bin\Release\net48\MJAircraftDiagnostics.dll" goto :fail
if not exist "src\MJSSTO\bin\Release\net48\MJSSTO.dll" goto :fail

echo.
echo Installing plugins into GameData...
if not exist "%KSPDIR%\GameData\MJCodeLocalization\Plugins" mkdir "%KSPDIR%\GameData\MJCodeLocalization\Plugins"
if not exist "%KSPDIR%\GameData\MJAircraftApproach\Plugins" mkdir "%KSPDIR%\GameData\MJAircraftApproach\Plugins"
if not exist "%KSPDIR%\GameData\MJAircraftDiagnostics\Plugins" mkdir "%KSPDIR%\GameData\MJAircraftDiagnostics\Plugins"
if not exist "%KSPDIR%\GameData\MJSSTO\Plugins" mkdir "%KSPDIR%\GameData\MJSSTO\Plugins"

copy /Y "src\MJCodeLocalization\bin\Release\net48\MJCodeLocalization.dll" "%KSPDIR%\GameData\MJCodeLocalization\Plugins\" >nul
if not "%ERRORLEVEL%"=="0" goto :need_admin
copy /Y "src\MJAircraftApproach\bin\Release\net48\MJAircraftApproach.dll" "%KSPDIR%\GameData\MJAircraftApproach\Plugins\" >nul
if not "%ERRORLEVEL%"=="0" goto :need_admin
copy /Y "src\MJAircraftDiagnostics\bin\Release\net48\MJAircraftDiagnostics.dll" "%KSPDIR%\GameData\MJAircraftDiagnostics\Plugins\" >nul
if not "%ERRORLEVEL%"=="0" goto :need_admin
copy /Y "src\MJSSTO\bin\Release\net48\MJSSTO.dll" "%KSPDIR%\GameData\MJSSTO\Plugins\" >nul
if not "%ERRORLEVEL%"=="0" goto :need_admin

echo Installing the Russian translation file...
if exist "%KSPDIR%\GameData\MechJeb2\Localization\ru.cfg" if not exist "%KSPDIR%\GameData\MechJeb2\Localization\ru.cfg.bak" copy "%KSPDIR%\GameData\MechJeb2\Localization\ru.cfg" "%KSPDIR%\GameData\MechJeb2\Localization\ru.cfg.bak" >nul
copy /Y "translation\MechJeb2\Localization\ru.cfg" "%KSPDIR%\GameData\MechJeb2\Localization\ru.cfg" >nul
if not "%ERRORLEVEL%"=="0" goto :need_admin

echo.
echo ============================================================
echo  DONE!
echo.
echo  1. Start Kerbal Space Program and set the language to Russian.
echo  2. In MechJeb windows the text should now be in Russian.
echo  3. Aircraft Approach ^& Autoland: the plane should fly a clean
echo     approach without circling, and climb over hills ahead.
echo  4. SSTO: open the "SSTO" window (Flight) or the assessment
echo     panel (SPH/VAB) to check a spaceplane before flying it.
echo.
echo  If something goes wrong: send a screenshot of this window,
echo  and attach the file KSP.log (it is next to the KSP exe).
echo ============================================================
echo.
pause
exit /b 0

:noksp
echo ERROR: KSP folder not found.
echo Expected to find KSP_x64_Data inside: %KSPDIR%
echo.
echo If KSP is installed elsewhere, run:
echo   build.bat "D:\Games\Kerbal Space Program"
echo.
pause
exit /b 1

:nomechjeb
echo ERROR: MechJeb2 not found in this KSP install:
echo   %KSPDIR%\GameData\MechJeb2
echo Install MechJeb2 first, then run this script again.
echo.
pause
exit /b 1

:noharmony
echo ERROR: Harmony not found in this KSP install:
echo   %KSPDIR%\GameData\000_Harmony
echo Install the Harmony mod first (MechJeb needs it anyway).
echo.
pause
exit /b 1

:need_admin
echo.
echo ERROR: no permission to write into the KSP folder.
echo Right-click build.bat and choose "Run as administrator",
echo then run it again.
echo.
pause
exit /b 1

:nodotnet
echo.
echo ERROR: could not install the .NET SDK automatically.
echo.
echo Do it by hand - pick one option:
echo   1. Open https://dotnet.microsoft.com/download/dotnet/10.0
echo      and run the ".NET SDK x64" installer (about 200 MB), OR
echo   2. Type in this window:
echo        winget install Microsoft.DotNet.SDK.10
echo.
echo Then run build.bat again - it will see the SDK and build.
echo.
pause
exit /b 1

:fail
echo.
echo ERROR: build failed - see the messages above.
echo Send a screenshot of this window.
echo.
pause
exit /b 1
