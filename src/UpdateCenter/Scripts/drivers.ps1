param(
    [switch]$List,
    [switch]$Offers,
    [string]$Install,
    [string]$Log,
    [switch]$Elevated
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

function Get-DriverList {
    $board = Get-CimInstance Win32_BaseBoard | Select-Object -First 1
    $bios = Get-CimInstance Win32_BIOS | Select-Object -First 1

    $devices = @(Get-CimInstance Win32_PnPSignedDriver |
        Where-Object { $_.DeviceName -and $_.DriverVersion -and $_.DriverProviderName -and $_.DriverProviderName -notmatch '^Microsoft' } |
        ForEach-Object {
            [ordered]@{
                deviceId     = $_.DeviceID
                deviceName   = $_.DeviceName
                deviceClass  = $_.DeviceClass
                provider     = $_.DriverProviderName
                manufacturer = $_.Manufacturer
                version      = $_.DriverVersion
                date         = if ($_.DriverDate) { $_.DriverDate.ToString('yyyy-MM-dd') } else { $null }
                inf          = $_.InfName
                hardwareId   = $_.HardWareID
            }
        })

    [ordered]@{
        board   = [ordered]@{
            manufacturer = $board.Manufacturer
            product      = $board.Product
            biosVersion  = $bios.SMBIOSBIOSVersion
            biosDate     = if ($bios.ReleaseDate) { $bios.ReleaseDate.ToString('yyyy-MM-dd') } else { $null }
        }
        devices = $devices
    } | ConvertTo-Json -Depth 4 -Compress
}

function Get-DriverOffers {
    $offered = @()
    $searchError = $null
    try {
        $searcher = (New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher()
        $result = $searcher.Search("IsInstalled=0 and Type='Driver'")
        $offered = @(foreach ($u in $result.Updates) {
            [ordered]@{
                updateId     = $u.Identity.UpdateID
                title        = $u.Title
                driverClass  = $u.DriverClass
                model        = $u.DriverModel
                provider     = $u.DriverProvider
                manufacturer = $u.DriverManufacturer
                hardwareId   = $u.DriverHardwareID
                date         = if ($u.DriverVerDate) { ([datetime]$u.DriverVerDate).ToString('yyyy-MM-dd') } else { $null }
            }
        })
    }
    catch {
        $searchError = $_.Exception.Message
    }

    [ordered]@{
        offered     = $offered
        searchError = $searchError
    } | ConvertTo-Json -Depth 4 -Compress
}

function Install-DriverUpdate([string]$updateId, [string]$logPath) {
    function Write-Log([string]$line) { Add-Content -LiteralPath $logPath -Value $line -Encoding UTF8 }

    try {
        $session = New-Object -ComObject Microsoft.Update.Session
        $found = $session.CreateUpdateSearcher().Search("UpdateID='$updateId'").Updates
        if ($found.Count -eq 0) {
            Write-Log 'Windows Update no longer offers this driver. Check again.'
            return 2
        }

        $updates = New-Object -ComObject Microsoft.Update.UpdateColl
        foreach ($u in $found) {
            if (-not $u.EulaAccepted) { $u.AcceptEula() }
            [void]$updates.Add($u)
            Write-Log "Driver: $($u.Title)"
        }

        Write-Log 'Downloading...'
        $downloader = $session.CreateUpdateDownloader()
        $downloader.Updates = $updates
        $download = $downloader.Download()
        if ($download.ResultCode -ne 2) {
            Write-Log "Download failed (result code $($download.ResultCode), HRESULT 0x$('{0:X8}' -f $download.HResult))."
            return 3
        }

        Write-Log 'Installing...'
        $installer = $session.CreateUpdateInstaller()
        $installer.Updates = $updates
        $install = $installer.Install()
        if ($install.ResultCode -ne 2) {
            Write-Log "Install failed (result code $($install.ResultCode), HRESULT 0x$('{0:X8}' -f $install.HResult))."
            return 4
        }

        Write-Log 'Installed.'
        if ($install.RebootRequired) { Write-Log 'Restart required to finish the driver update.' }
        return 0
    }
    catch {
        Write-Log "Error: $($_.Exception.Message)"
        return 5
    }
}

if ($List) {
    Get-DriverList
    exit 0
}

if ($Offers) {
    Get-DriverOffers
    exit 0
}

if ($Install) {
    if ($Install -notmatch '^[0-9a-fA-F-]{36}$') {
        Write-Output "Not a Windows Update id: $Install"
        exit 2
    }

    if ($Elevated) {
        exit (Install-DriverUpdate $Install $Log)
    }

    $logPath = Join-Path ([IO.Path]::GetTempPath()) "UpdateCenter-driver-$([guid]::NewGuid().ToString('N')).log"
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if ($isAdmin) {
        $code = Install-DriverUpdate $Install $logPath
    }
    else {
        Write-Output 'Waiting for the administrator prompt...'
        try {
            $arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Install $Install -Elevated -Log `"$logPath`""
            $process = Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -Wait -PassThru -ArgumentList $arguments
            $code = $process.ExitCode
        }
        catch {
            Write-Output 'Cancelled: the administrator prompt was declined.'
            exit 1
        }
    }

    if (Test-Path -LiteralPath $logPath) {
        Get-Content -LiteralPath $logPath -Encoding UTF8
        Remove-Item -LiteralPath $logPath -Force
    }
    exit $code
}

Write-Output 'Use -List, -Offers or -Install <UpdateID>.'
exit 2
