@echo off
setlocal
cd /d "%~dp0"

rem Version is <base>[.<revision>]: base from version-base.txt (e.g. 2.7), revision from version2.txt (0 = first build of that base, shown as just 2.7);
rem it goes up by one after every successful build, so each new exe has its own version.
set "REV="
if exist version2.txt set /p REV=<version2.txt
if not defined REV set REV=0
set /a REV=%REV% 2>nul
if %REV% LSS 0 set REV=0
set "BASE="
if exist version-base.txt set /p BASE=<version-base.txt
if not defined BASE set BASE=4.0
if %REV%==0 (set VER=%BASE%) else (set VER=%BASE%.%REV%)

where dotnet >nul 2>&1
if errorlevel 1 (
  echo The .NET 8 SDK was not found. Install it from https://dotnet.microsoft.com/download/dotnet/8.0
  pause
  exit /b 1
)
rem The private-connection program is called middleman.exe. A bin\cloudflared.exe left from earlier versions is renamed once.
if not exist bin\middleman.exe if exist bin\cloudflared.exe move /y bin\cloudflared.exe bin\middleman.exe >nul
if not exist bin\middleman.exe (
  echo bin\middleman.exe is missing.
  pause
  exit /b 1
)

del /q build.log 2>nul
rem Always build clean - stale incremental output once produced a broken ServerSetup.exe
for %%D in (out src\ServerSetup\bin src\ServerSetup\obj src\ClientSetup\bin src\ClientSetup\obj) do if exist %%D rmdir /s /q %%D
echo Building version %VER% >> build.log

rem The page of the admin window (web\portal.html) is built from web\src when Node.js is installed.
rem Without Node.js, the finished page that comes with the package is used as it is.
where node >nul 2>&1
if not errorlevel 1 (
  echo Building the admin window page ...
  node web\build.mjs >> build.log 2>&1 || goto :fail
  rem 2.8: worker.js is rebuilt too, with this version written in a comment at its top
  echo Building worker.js %VER% ...
  node worker\build.mjs %VER% >> build.log 2>&1 || goto :fail
)
if not exist web\portal.html (
  echo web\portal.html is missing. It comes with the package. To make it, install Node.js and run:  node web\build.mjs
  pause
  exit /b 1
)

echo Building ServerSetup.exe %VER% ...
dotnet publish src\ServerSetup\ServerSetup.csproj -c Release -o out\server -nologo -p:Version=%VER% >> build.log 2>&1 || goto :fail
rem One project, two programs: UserSetup.exe (people who use a PC) and AdminSetup.exe (administrators). Each has its own icon,
rem compile constant and obj folder, so neither build can pick up the other's files.
echo Building UserSetup.exe %VER% ...
dotnet publish src\ClientSetup\ClientSetup.csproj -c Release -o out\user -nologo -p:Version=%VER% -p:AppMode=User -p:AssemblyName=UserSetup -p:BaseIntermediateOutputPath=obj\user\ >> build.log 2>&1 || goto :fail
echo Building AdminSetup.exe %VER% ...
dotnet publish src\ClientSetup\ClientSetup.csproj -c Release -o out\admin -nologo -p:Version=%VER% -p:AppMode=Admin -p:AssemblyName=AdminSetup -p:BaseIntermediateOutputPath=obj\admin\ >> build.log 2>&1 || goto :fail
rem 2.8: SI Remote Local Admin - the same admin program for a client's own admins (own name, colour, files and updates)
echo Building LocalAdminSetup.exe %VER% ...
dotnet publish src\ClientSetup\ClientSetup.csproj -c Release -o out\localadmin -nologo -p:Version=%VER% -p:AppMode=LocalAdmin -p:AssemblyName=LocalAdminSetup -p:BaseIntermediateOutputPath=obj\localadmin\ >> build.log 2>&1 || goto :fail

copy /y out\server\ServerSetup.exe out\ServerSetup-%VER%.exe >nul
copy /y out\user\UserSetup.exe out\UserSetup-%VER%.exe >nul
copy /y out\admin\AdminSetup.exe out\AdminSetup-%VER%.exe >nul
copy /y out\localadmin\LocalAdminSetup.exe out\LocalAdminSetup-%VER%.exe >nul
copy /y worker\worker.js out\worker-%VER%.js >nul
>out\version.txt echo %VER%

rem ── 4.5: upload the fresh programs to the service so they can be downloaded from Console - Program versions. ──
rem    release-push.txt (kept out of the package, see NOT-INCLUDED.txt) holds two lines:
rem      line 1: the service address (e.g. https://provision.example)      line 2: the push key (service secret RELEASE_PUSH_KEY)
rem    No file = this step is skipped and the build still succeeds. It only uploads (so admins can download);
rem    it does NOT roll builds out to the fleet. To also make a program current automatically, add  ?current=1  to its URL below.
if not exist release-push.txt echo No release-push.txt - skipped upload to the service ^(optional^). & goto :nopush
where curl.exe >nul 2>&1
if errorlevel 1 echo curl.exe not found - skipped upload to the service.
if errorlevel 1 goto :nopush
set "PUSHBASE="
set "PUSHKEY="
<release-push.txt (
  set /p PUSHBASE=
  set /p PUSHKEY=
)
if not defined PUSHKEY echo release-push.txt has no key line - skipped upload. & goto :nopush
echo Uploading programs to the service ...
for %%K in (server user admin localadmin) do call :push %%K
echo   uploaded - download them from Console then Program versions.
goto :nopush
:push
if "%1"=="server" set "EXE=ServerSetup-%VER%.exe"
if "%1"=="user" set "EXE=UserSetup-%VER%.exe"
if "%1"=="admin" set "EXE=AdminSetup-%VER%.exe"
if "%1"=="localadmin" set "EXE=LocalAdminSetup-%VER%.exe"
echo   %EXE% ...
curl.exe -sS -X POST "%PUSHBASE%/api/release/push/%1/%VER%" -H "X-Release-Key: %PUSHKEY%" -H "Content-Type: application/octet-stream" --data-binary "@out\%EXE%" >> build.log 2>&1
exit /b 0
:nopush

set /a NEXT=%REV%+1
rem >version2.txt echo %NEXT%   (auto-bump disabled: version stays at version-base.txt until you change it)

echo.
echo Done - version %VER%:
echo   %~dp0out\ServerSetup-%VER%.exe
echo   %~dp0out\UserSetup-%VER%.exe   (for the people who use a PC)
echo   %~dp0out\AdminSetup-%VER%.exe  (for Solution Infotech)
echo   %~dp0out\LocalAdminSetup-%VER%.exe  (for a client's own admins)
echo   %~dp0out\worker-%VER%.js       (paste into the Worker)
echo Next build will be version %BASE%.%NEXT%  (to start a new version, put it in version-base.txt and set version2.txt to 0).
echo Done %VER% >> build.log
pause
exit /b 0

:fail
echo.
type build.log | findstr /i /c:"error" /c:"web/build"
echo Build failed - full output in build.log. Version %VER% was not used up.
pause
exit /b 1
