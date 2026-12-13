@echo off
rem Builds "GTA V Saveloader.exe" with the C# compiler that ships with .NET Framework 4.x (no SDK needed).
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
set SRC=%~dp0
if "%OUT%"=="" set OUT=%~dp0..\GTA V Saveloader.exe
set OBJ=%SRC%obj
if not exist "%OBJ%" mkdir "%OBJ%"

rem Sounds: shrink the WAVs (mono / 16-bit / 44.1 kHz) for embedding.
"%CSC%" /nologo /out:"%OBJ%\wavshrink.exe" "%SRC%tools\wavshrink.cs" || exit /b 1
"%OBJ%\wavshrink.exe" "%SRC%assets\move_sound.wav" "%OBJ%\move_sound.wav" || exit /b 1
"%OBJ%\wavshrink.exe" "%SRC%assets\select_sound.wav" "%OBJ%\select_sound.wav" || exit /b 1

rem Icon from the rendered lettering.
powershell -NoProfile -ExecutionPolicy Bypass -File "%SRC%tools\make-icon.ps1" "%SRC%assets\icon.png" "%OBJ%\icon.ico" || exit /b 1

set RES=/resource:"%SRC%assets\title.png",title.png /resource:"%SRC%assets\language.png",language.png
for %%n in (alert new rename playing import) do call set RES=%%RES%% /resource:"%SRC%assets\%%n_es.png",%%n_es.png /resource:"%SRC%assets\%%n_en.png",%%n_en.png

"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /out:"%OUT%" /win32icon:"%OBJ%\icon.ico" %DEFINES% ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll ^
  %RES% ^
  /resource:"%OBJ%\move_sound.wav",move_sound.wav ^
  /resource:"%OBJ%\select_sound.wav",select_sound.wav ^
  /resource:"%SRC%assets\Chalet.otf",Chalet.otf ^
  "%SRC%Program.cs" "%SRC%GdiText.cs" "%SRC%Store.cs" "%SRC%Input.cs" "%SRC%MainForm.cs" || exit /b 1
echo OK: %OUT%
