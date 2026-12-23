# Switch OFF the built-in Windows emoji panel hotkey (Win+. / Win+;) at the source.
# Double-click "disable-windows-emoji-panel.bat" instead of running this by hand (it asks for Administrator).
# Revert with enable-windows-emoji-panel.ps1.
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
  Start-Process powershell -Verb RunAs -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -File "' + $PSCommandPath + '"')
  exit
}
$base = 'HKLM:\SOFTWARE\Microsoft\Input\Settings\proc_1'
if (-not (Test-Path $base)) { New-Item -Path $base -Force | Out-Null }
$n = 0
# 1) every place where the value already exists
Get-ChildItem -Path $base -Recurse -ErrorAction SilentlyContinue | ForEach-Object {
  $p = Get-ItemProperty -Path $_.PSPath -Name EnableExpressiveInputShellHotkey -ErrorAction SilentlyContinue
  if ($p -ne $null) { Set-ItemProperty -Path $_.PSPath -Name EnableExpressiveInputShellHotkey -Value 0; Write-Host "Disabled at $($_.Name)"; $n++ }
}
# 2) not there on this PC? create it for every input method key that exists (loc_xxxx\im_x)
if ($n -eq 0) {
  Get-ChildItem -Path $base -ErrorAction SilentlyContinue | ForEach-Object {
    Get-ChildItem -Path $_.PSPath -ErrorAction SilentlyContinue | ForEach-Object {
      New-ItemProperty -Path $_.PSPath -Name EnableExpressiveInputShellHotkey -Value 0 -PropertyType DWord -Force | Out-Null
      Write-Host "Created (0) at $($_.Name)"; $n++
    }
  }
}
if ($n -eq 0) { Write-Host 'No input-method keys found under proc_1 on this PC. Nothing changed.' }
else { Write-Host 'Done. Restart the PC for it to take effect.' }
Read-Host 'Press Enter to close'
