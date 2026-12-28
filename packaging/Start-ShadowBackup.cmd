@echo off
setlocal
set "APP_DIR=%~dp0"
set "SB_CACHE=%APP_DIR%.dotnet-cache"
if not exist "%SB_CACHE%\" mkdir "%SB_CACHE%" 2>nul
if not exist "%SB_CACHE%\" (
  set "SB_CACHE=%ProgramData%\ShadowBackup\dotnet-cache"
  mkdir "%SB_CACHE%" 2>nul
)
if exist "%SB_CACHE%\" set "DOTNET_BUNDLE_EXTRACT_BASE_DIR=%SB_CACHE%"
if not defined TEMP set "TEMP=%SB_CACHE%\temp"
if not exist "%TEMP%\" set "TEMP=%SB_CACHE%\temp"
set "TMP=%TEMP%"
if not exist "%TEMP%\" mkdir "%TEMP%" 2>nul
if "%~1"=="" (
  start "" "%APP_DIR%ShadowBackup.exe"
) else (
  "%APP_DIR%ShadowBackup.exe" %*
)
