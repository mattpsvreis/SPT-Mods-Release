@echo off
setlocal EnableDelayedExpansion
rem Copies the add-on (with a copy of the Unity tools, for Build mod) into every Blender 4.2+ user add-ons folder, then enable it in Preferences > Add-ons.
set "SRC=%~dp0blender\eft_character_toolkit"
set "ROOT=%APPDATA%\Blender Foundation\Blender"
if not exist "%SRC%\__init__.py" (
  echo Add-on files not found next to this file.
  pause
  exit /b 1
)
if not exist "%ROOT%" (
  echo No Blender settings folder in "%ROOT%". Start Blender once, then run this again.
  pause
  exit /b 1
)
set FOUND=0
for /d %%V in ("%ROOT%\*") do (
  set "VER=%%~nxV"
  set MAJ=0
  set MIN=0
  for /f "tokens=1,2 delims=." %%a in ("!VER!") do (
    set /a MAJ=%%a 2>nul
    set /a MIN=%%b 2>nul
  )
  set OK=0
  if !MAJ! GTR 4 set OK=1
  if !MAJ! EQU 4 if !MIN! GEQ 2 set OK=1
  if !OK! EQU 1 (
    set "DST=%%~fV\scripts\addons\eft_character_toolkit"
    robocopy "%SRC%" "!DST!" /E /NFL /NDL /NJH /NJS /NP /XD __pycache__ .* >nul
    set RC=!errorlevel!
    robocopy "%~dp0unity\EFTCharacterToolkit" "!DST!\unity_tools\EFTCharacterToolkit" /E /NFL /NDL /NJH /NJS /NP /XD .* >nul
    if !errorlevel! GEQ 8 set RC=8
    if !RC! GEQ 8 (
      echo FAILED to copy to !DST!
    ) else (
      echo Installed for Blender !VER!: !DST!
      set FOUND=1
    )
  )
)
if "%FOUND%"=="0" echo No Blender 4.2 or newer settings folder found. Start Blender once, then run this again.
echo.
echo In Blender: Edit ^> Preferences ^> Add-ons, enable "EFT Character Toolkit" (sidebar N ^> EFT).
pause
