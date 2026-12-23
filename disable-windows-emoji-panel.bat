@echo off
rem Asks for Administrator, then switches off the Windows emoji panel hotkey (Win+. and Win+;).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0disable-windows-emoji-panel.ps1"
