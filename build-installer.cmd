@echo off
setlocal EnableExtensions
rem Builds the Blockbustarr installer on this PC (WiX v5 only runs on Windows).
rem Uses the Blockbustarr.exe in the project folder (built by build.sh). Build files go to C:\Temp\MediarrBuild;
rem only the finished .msi goes into the project folder. Needs the .NET SDK (6 or newer); WiX comes from NuGet.
cd /d "%~dp0"
set "PROJ=%~dp0.."
set "BUILD=C:\Temp\MediarrBuild"
set "LOG=%BUILD%\build.log"
set "VER=%~1"
if "%VER%"=="" set /p VER=<version.txt
if not exist "%BUILD%" mkdir "%BUILD%"
echo Blockbustarr installer build %VER% - %date% %time% > "%LOG%"

if not exist "%PROJ%\Blockbustarr.exe" (
  echo ERROR: %PROJ%\Blockbustarr.exe is missing. >> "%LOG%"
  echo ERROR: Blockbustarr.exe is missing from the project folder.
  goto :fail
)
where dotnet >nul 2>&1 || (echo ERROR: The .NET SDK was not found. >> "%LOG%" & echo ERROR: The .NET SDK was not found. & goto :fail)

echo Building the Blockbustarr %VER% installer...
if exist "%BUILD%\installer" rmdir /s /q "%BUILD%\installer"
dotnet build "installer\wix\Installer.wixproj" -c Release -p:ProductVersion=%VER% -p:AppExe="%PROJ%\Blockbustarr.exe" -p:BaseIntermediateOutputPath="%BUILD%\obj\\" -o "%BUILD%\installer" -nologo >> "%LOG%" 2>&1
if errorlevel 1 goto :fail

rem WiX puts it in a culture subfolder (en-US), so look for it anywhere under the output folder.
set "MSI="
for /r "%BUILD%\installer" %%f in (Blockbustarr-%VER%-x64.msi) do if exist "%%f" set "MSI=%%f"
if not defined MSI (echo ERROR: The built .msi wasn't found under %BUILD%\installer. >> "%LOG%" & goto :fail)
copy /y "%MSI%" "%PROJ%\" >nul || goto :fail
echo BUILD_RESULT=OK >> "%LOG%"
echo Done: "%PROJ%\Blockbustarr-%VER%-x64.msi"
timeout /t 5 >nul
exit /b 0

:fail
echo BUILD_RESULT=FAILED >> "%LOG%"
echo Build failed. See %LOG%
pause
exit /b 1
