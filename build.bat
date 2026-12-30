@echo off
setlocal
cd /d "%~dp0"

REM ===== 1. Read version from AssetHub.csproj =====
for /f "usebackq delims=" %%v in (`powershell -NoProfile -Command "([xml](Get-Content 'AssetHub.csproj')).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1"`) do set VER=%%v
if "%VER%"=="" (
    echo [ERROR] ^<Version^> not found in AssetHub.csproj
    goto :fail
)
echo.
echo ==========================================
echo   Building AssetHub %VER%
echo ==========================================

REM ===== 2. Publish (one AssetHub.exe, .NET included - laptops need nothing installed) =====
if exist publish rmdir /s /q publish
dotnet publish AssetHub.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
if errorlevel 1 goto :fail

REM ===== 2b. Publish the agent (same version) =====
dotnet publish Agent\AssetHubAgent.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:Version=%VER% -o publish\agent
if errorlevel 1 goto :fail

REM ===== 3. Create installer with Inno Setup =====
set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=%LocalAppData%\Programs\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" (
    echo [ERROR] Inno Setup 6 not found. Install it from https://jrsoftware.org/isdl.php
    goto :fail
)
if not exist installer mkdir installer
"%ISCC%" /Q /DMyAppVersion=%VER% installer.iss
if errorlevel 1 goto :fail

REM ===== 4. Done =====
echo.
echo ==========================================
echo   DONE: installer\AssetHub_Setup_%VER%.exe
echo ==========================================
for %%F in ("installer\AssetHub_Setup_%VER%.exe") do echo   Size : %%~zF bytes
certutil -hashfile "installer\AssetHub_Setup_%VER%.exe" SHA256 | findstr /v ":"
echo.
echo   Next: JTKMS ^> Asset Hub ^> New Version %VER% ^> attach this file
pause
exit /b 0

:fail
echo.
echo [FAILED] See the error above.
pause
exit /b 1
