# Revert: re-enable the built-in Windows emoji panel hotkey (Win+. / Win+;).
# Run in PowerShell as Administrator.
$base = 'HKLM:\SOFTWARE\Microsoft\Input\Settings\proc_1'
$found = Get-ChildItem -Path $base -Recurse -ErrorAction SilentlyContinue |
  Where-Object { (Get-ItemProperty -Path $_.PSPath -Name EnableExpressiveInputShellHotkey -ErrorAction SilentlyContinue) -ne $null }
if (-not $found) { Write-Host 'EnableExpressiveInputShellHotkey not found under proc_1. Nothing changed.'; exit }
foreach ($k in $found) {
  Set-ItemProperty -Path $k.PSPath -Name EnableExpressiveInputShellHotkey -Value 1
  Write-Host "Enabled at $($k.Name)"
}
Write-Host 'Done. Sign out and back in (or restart) for it to take effect.'
