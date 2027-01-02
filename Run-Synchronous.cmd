@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
set "GAME=%CD%\external\ValTrainer\ValTrainerGodot"
set "FINDER=--synchronous"
if /i "%~1"=="--jump" set "FINDER=--jump"
echo AccelCalibrator V4 %FINDER%
git log -1 --format=oneline --abbrev-commit 2>nul
rem A normal launch forwards focus to any running copy. Stop here instead.
powershell.exe -NoProfile -NonInteractive -Command "$m=$null; if ([Threading.Mutex]::TryOpenExisting('Local\ValTrainer-8BC1A72E-9D6C-4649-AE20-032F14D7A1F5',[ref]$m)) { $m.Dispose(); exit 2 }"
if errorlevel 1 (
  echo Close the running ValTrainer and retry. Windows PowerShell is required for this check.
  goto failed
)
if not exist "%GODOT%" set "GODOT=%CD%\external\ValTrainer\tools\godot\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe"
if not exist "%GODOT%" set "GODOT=%CD%\tools\godot\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe"
if not exist "%GODOT%" (
  echo Select your Godot 4.7.2 .NET executable.
  for /f "usebackq delims=" %%G in (`powershell.exe -NoProfile -STA -Command "Add-Type -AssemblyName System.Windows.Forms; $d=New-Object System.Windows.Forms.OpenFileDialog; $d.Title='Select Godot 4.7.2 .NET executable'; $d.Filter='Godot .NET' + [char]124 + '*.exe'; if ($d.ShowDialog() -eq 'OK') { $d.FileName }"`) do set "GODOT=%%G"
)
if not exist "%GODOT%" (
  echo Set GODOT to your Godot 4.7.2 .NET executable and retry.
  goto failed
)
echo Building the current checkout with .NET 8...
dotnet build "%GAME%\ValTrainer.csproj" -c Debug --no-incremental -v minimal
if errorlevel 1 goto failed
echo Importing game assets...
"%GODOT%" --headless --path "%GAME%" --import
if errorlevel 1 goto failed
echo Opening Finder %FINDER%. Check the revision in the Build row.
"%GODOT%" --path "%GAME%" -- %FINDER%
if errorlevel 1 goto failed
popd
exit /b 0
:failed
echo Launch stopped. Check the messages above.
popd
pause
exit /b 1
