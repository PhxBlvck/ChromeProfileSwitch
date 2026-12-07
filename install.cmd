@echo off
setlocal DisableDelayedExpansion
set "hostKey=HKCU\Software\Google\Chrome\NativeMessagingHosts\local.chrome_profile_switch"
set "manifest=%~dp0host\native-messaging.json"
if /i "%~1"=="/uninstall" goto uninstall
if not "%~1"=="" goto usage

if not exist "%manifest%" goto missing
if not exist "%~dp0host\ChromeProfileSwitch.exe" goto missing
if not exist "%~dp0extension\manifest.json" goto missing
reg.exe add "%hostKey%" /ve /t REG_SZ /d "%manifest%" /f >nul
if errorlevel 1 exit /b 1
echo Registered Chrome Profile Switch for the current Windows user.
echo Load this folder in both Chrome profiles:
echo "%~dp0extension"
exit /b 0

:uninstall
for /f "tokens=2,*" %%A in ('reg.exe query "%hostKey%" /ve 2^>nul') do (
    if /i "%%A"=="REG_SZ" if /i "%%B"=="%manifest%" goto remove
)
echo This copy has no active registration.
exit /b 0

:remove
reg.exe delete "%hostKey%" /f >nul
if errorlevel 1 exit /b 1
echo Removed native host registration.
exit /b 0

:missing
echo Extract the entire release ZIP before running this installer. 1>&2
exit /b 1

:usage
echo Usage: install.cmd [/uninstall] 1>&2
exit /b 2
