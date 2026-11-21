@echo off
setlocal
rem Copies the Unity tools into <your WTT-SDK project>\Assets\EFTCharacterToolkit.
set "SRC=%~dp0unity\EFTCharacterToolkit"
if not exist "%SRC%\Editor\ECTWindow.cs" (
  echo Unity files not found next to this file.
  pause
  exit /b 1
)
set "PROJ=%~1"
if "%PROJ%"=="" set /p "PROJ=Drag your WTT-SDK Unity project folder here and press Enter: "
set "PROJ=%PROJ:"=%"
if not exist "%PROJ%\ProjectSettings\ProjectVersion.txt" (
  echo "%PROJ%" is not a Unity project.
  pause
  exit /b 1
)
robocopy "%SRC%" "%PROJ%\Assets\EFTCharacterToolkit" /E /NFL /NDL /NJH /NJS /NP /XD .* >nul
if errorlevel 8 (
  echo FAILED to copy.
  pause
  exit /b 1
)
echo Installed to "%PROJ%\Assets\EFTCharacterToolkit".
echo Switch to Unity: it recompiles and the Console shows "[EFT Character Toolkit] v1.2.1 loaded".
echo Then open Tools ^> EFT Character Toolkit.
pause
