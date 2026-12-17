@echo off
REM ============================================================
REM  publish.bat - build AI Announce as a single small exe:
REM
REM    publish\AIAnnounce.exe   framework-dependent: ONE file, needs the
REM        .NET 11 Desktop Runtime (x64) or newer on the machine. After the
REM        build, publish\ is swept so only the exe remains.
REM
REM  The local counterpart of Terminal Manager's publish.bat. For the
REM  installer and the release zips use build.ps1 -Release instead.
REM
REM    publish.bat          ask before closing a running copy, then relaunch
REM    publish.bat /y       close a running copy without asking
REM    publish.bat /nolaunch  build only, don't start the new exe
REM ============================================================
setlocal

set CONFIG=Release
set RUNTIME=win-x64
set OUTDIR=publish

REM A non-interactive caller (an agent, a CI step) cannot answer set /p at all:
REM the read returns at once and the preset default, yes, stands. /y says so.
set "ASSUMEYES="
set "NOLAUNCH="
for %%a in (%*) do (
    if /i "%%~a"=="/y" set "ASSUMEYES=1"
    if /i "%%~a"=="-y" set "ASSUMEYES=1"
    if /i "%%~a"=="/nolaunch" set "NOLAUNCH=1"
    if /i "%%~a"=="-nolaunch" set "NOLAUNCH=1"
)

for /f "usebackq delims=" %%v in (`powershell -NoProfile -Command "([xml](Get-Content '%~dp0AIAnnounce.csproj')).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1"`) do set "VERSION=%%v"

echo.
echo === Building AI Announce %VERSION% (%CONFIG%, %RUNTIME%) ===
echo.

REM A copy running from publish\ locks the exe the build is about to replace.
REM Copies started from anywhere else hold no lock and are left alone here
REM (the launch step below closes them, since only one overlay can run).
set "RUNNING="
for /f "usebackq delims=" %%p in (`powershell -NoProfile -Command "Get-Process AIAnnounce -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '%~dp0%OUTDIR%\*' } | ForEach-Object { $_.Id }"`) do set "RUNNING=%%p"
if not defined RUNNING goto :wipe

echo AI Announce is running from %OUTDIR%\.
if defined ASSUMEYES goto :kill
REM Preset, so a caller with nothing on stdin takes yes, and %ANS:~0,1% stays
REM defined (substring-expanding a missing variable kills the script).
set "ANS=Y"
set /p "ANS=Close it and continue? [Y/n] "
if /i not "%ANS:~0,1%"=="n" goto :kill

echo.
echo Publish cancelled - nothing was closed and %OUTDIR%\ is untouched.
exit /b 1

:kill
powershell -NoProfile -Command "Get-Process AIAnnounce -ErrorAction SilentlyContinue | Where-Object { $_.Path -like '%~dp0%OUTDIR%\*' } | Stop-Process -Force"
REM ping, not timeout: timeout refuses to run with stdin redirected.
ping -n 2 127.0.0.1 >nul

:wipe
REM dotnet publish does not remove files from earlier builds; start clean, and
REM stop if the folder can't be cleared (open in Explorer, a shell cd'd into it).
if exist "%~dp0%OUTDIR%" rmdir /s /q "%~dp0%OUTDIR%"
if exist "%~dp0%OUTDIR%" (
    echo.
    echo *** Could not clear "%~dp0%OUTDIR%" - close anything using it and retry ***
    exit /b 1
)

dotnet publish "%~dp0AIAnnounce.csproj" ^
    -c %CONFIG% ^
    -r %RUNTIME% ^
    --self-contained false ^
    -p:PublishSingleFile=true ^
    -p:Version=%VERSION% ^
    -p:DebugType=None ^
    -p:DebugSymbols=false ^
    -o "%~dp0%OUTDIR%"

if errorlevel 1 (
    echo.
    echo *** BUILD FAILED ***
    exit /b 1
)

REM Single-file publish can still leave sidecars (.pdb, .deps.json); keep only the exe.
for %%F in ("%~dp0%OUTDIR%\*") do (
    if /i not "%%~nxF"=="AIAnnounce.exe" del /f /q "%%F" >nul 2>&1
)
for /d %%D in ("%~dp0%OUTDIR%\*") do rmdir /s /q "%%D" >nul 2>&1

echo.
echo === Build succeeded ===
echo   %~dp0%OUTDIR%\AIAnnounce.exe   (needs .NET 11 Desktop Runtime x64 or newer)
echo.

set "EXE=%~dp0%OUTDIR%\AIAnnounce.exe"
if defined NOLAUNCH goto :done

set "ANS=Y"
set /p "ANS=Launch AI Announce now? [Y/n] "
if /i "%ANS:~0,1%"=="n" goto :done

REM A copy started meanwhile (or from another folder) would hold the mutex and
REM the new exe would just exit; close it first.
taskkill /f /im AIAnnounce.exe >nul 2>&1
ping -n 2 127.0.0.1 >nul
echo Launching %EXE% ...
REM ShellExecute, not "start": start hands this script's std handles to the
REM GUI, and a scripted caller would never see the script finish.
REM After endlocal, on the same line (%EXE% is expanded before it runs): the app
REM must not inherit this script's variables. MSBuild reads the environment as
REM properties, so an OUTDIR=publish left in it would send every dotnet build
REM run from a shell the app starts into a publish\ folder.
endlocal & powershell -NoProfile -Command "Start-Process -FilePath '%EXE%'"
exit /b 0

:done
endlocal
