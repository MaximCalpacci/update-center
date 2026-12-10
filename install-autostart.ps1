# Removes the scheduled-task install used before 2.0.0. Install new versions with UpdateCenter-win-Setup.exe from GitHub Releases.
$ErrorActionPreference = 'Stop'
$task = 'UpdateCenter'
$dest = Join-Path $env:LOCALAPPDATA 'UpdateCenter'

if (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName $task
    Unregister-ScheduledTask -TaskName $task -Confirm:$false
}
Get-Process UpdateCenter -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dest\*" -and $_.Path -notlike "$dest\current\*" } | Stop-Process -Force

# A Velopack install keeps Update.exe in this folder: leave that one alone.
if ((Test-Path $dest) -and -not (Test-Path (Join-Path $dest 'Update.exe'))) {
    Remove-Item $dest -Recurse -Force
}
Write-Host 'The old install is removed. Settings and history in %APPDATA%\UpdateCenter are kept.'
Write-Host 'Install Update Center with UpdateCenter-win-Setup.exe from https://github.com/MaximCalpacci/update-center/releases/latest'
