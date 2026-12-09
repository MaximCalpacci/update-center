param([switch]$Uninstall)

$ErrorActionPreference = 'Stop'
$task = 'UpdateCenter'
$dest = Join-Path $env:LOCALAPPDATA 'UpdateCenter'

if (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName $task
    Get-Process UpdateCenter -ErrorAction SilentlyContinue | Where-Object Path -like "$dest\*" | Stop-Process -Force
    if ($Uninstall) {
        Unregister-ScheduledTask -TaskName $task -Confirm:$false
        Remove-Item $dest -Recurse -Force -ErrorAction SilentlyContinue
        return
    }
}

dotnet publish (Join-Path $PSScriptRoot 'src\UpdateCenter') -c Release -o $dest --nologo -v q
if ($LASTEXITCODE) { throw 'dotnet publish failed' }

# conhost --headless runs the console app with no window.
$action = New-ScheduledTaskAction -Execute "$env:WINDIR\System32\conhost.exe" `
    -Argument "--headless `"$dest\UpdateCenter.exe`" --no-browser" -WorkingDirectory $dest
$trigger = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)

Register-ScheduledTask -TaskName $task -Action $action -Trigger $trigger -Settings $settings -Force | Out-Null
Start-ScheduledTask -TaskName $task
$version = (Get-Item "$dest\UpdateCenter.exe").VersionInfo.ProductVersion -replace '\+.*$', ''
Write-Host "Update Center $version runs at http://127.0.0.1:5180 and starts at every logon."
