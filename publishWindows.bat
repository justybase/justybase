@echo off
setlocal
set "version=%~1"
if not defined version goto promptVersion
goto versionReady

:promptVersion
set /p "version=Enter version to publish: "
if not defined version (
  echo Version number is required.
  goto promptVersion
)

:versionReady
set "variant=aot-self-contained"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\package-windows.ps1" -Version "%version%" -OutputRoot "artifacts"
set "publishExit=%ERRORLEVEL%"
if "%publishExit%"=="0" (
  echo Publish completed successfully.
  if exist "artifacts\JustyBase-%version%-win-x64-%variant%-Setup.exe" echo Installer: artifacts\JustyBase-%version%-win-x64-%variant%-Setup.exe
  echo Archive:   artifacts\JustyBase-%version%-win-x64-%variant%.zip
) else (
  echo Publish failed. Exit code: %publishExit%
  echo Output directory: artifacts\
)
echo.
pause
exit /b %publishExit%
