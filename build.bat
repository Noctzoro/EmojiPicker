@echo off
REM EmojiPicker build - uses the C# compiler that ships with Windows. Nothing to install.
cd /d "%~dp0"
taskkill /im EmojiPicker.exe /f >nul 2>&1
del "%APPDATA%\EmojiPicker\emojis-cached.tsv" >nul 2>&1
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
if not exist "%FW%\csc.exe" set FW=%WINDIR%\Microsoft.NET\Framework\v4.0.30319
"%FW%\csc.exe" /nologo /optimize+ /debug- /nowarn:618 /target:winexe /win32icon:icon.ico /out:EmojiPicker.exe ^
  /resource:emojis.tsv /resource:atlas.tsv /resource:art.pak /resource:icon.png ^
  /reference:%FW%\System.dll ^
  /reference:%FW%\System.Core.dll ^
  /reference:%FW%\System.Xaml.dll ^
  /reference:%FW%\WPF\WindowsBase.dll ^
  /reference:%FW%\WPF\PresentationCore.dll ^
  /reference:%FW%\WPF\PresentationFramework.dll ^
  /reference:%FW%\System.Windows.Forms.dll ^
  /reference:%FW%\System.Drawing.dll ^
  /reference:%FW%\System.Web.Extensions.dll ^
  Program.cs Data.cs Native.cs InputHook.cs Art.cs Grid.cs Inserter.cs PickerWindow.cs
if errorlevel 1 (
  echo.
  echo BUILD FAILED - copy the error above and send it to Claude.
  pause
  exit /b 1
)
echo Build OK. Starting EmojiPicker silently in the background (no tray icon).
start "" EmojiPicker.exe
echo Press Win + . anywhere to open the picker.
