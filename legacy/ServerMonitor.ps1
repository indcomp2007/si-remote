# =============================================================================
#  ServerMonitor.ps1  -  Terminal Server User Monitoring
#  Writes data.json to the IIS web root every 60 seconds.
#  No HTTP server needed — dashboard reads the file directly via IIS.
#  Run as Administrator (or as SYSTEM via scheduled task)
# =============================================================================

param(
    [string] $WebRoot                    = 'C:\inetpub\ServerMonitor',
    [string] $DataDirectory              = 'C:\ServerMonitor\Data',
    [int]    $CollectionIntervalSeconds  = 60,
    [int]    $ExcelExportIntervalMinutes = 60,
    [switch] $InstallAsTask,
    [switch] $RunOnce
)

$ErrorActionPreference = 'SilentlyContinue'
Set-StrictMode -Off

# ==========================================================================
#  DATA COLLECTION
# ==========================================================================

function Get-ActiveSessions {
    $sessions = @()
    try {
        $raw = & query.exe user 2>&1
        if ($LASTEXITCODE -ne 0) { return $sessions }
        foreach ($line in @($raw | Select-Object -Skip 1)) {
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            try {
                $user  = $line.Substring(1,  20).Trim()
                $sess  = $line.Substring(22, 18).Trim()
                $id    = $line.Substring(41,  4).Trim()
                $state = $line.Substring(46,  8).Trim()
                $idle  = $line.Substring(54, 11).Trim()
                $logon = $line.Substring(65).Trim()
                if ($user) {
                    $sessions += [PSCustomObject]@{
                        Username    = $user
                        SessionName = $sess
                        SessionId   = $id
                        State       = $state
                        IdleTime    = $idle
                        LogonTime   = $logon
                        Computer    = $env:COMPUTERNAME
                    }
                }
            } catch { }
        }
    } catch { }
    return $sessions
}

function Get-LoginHistory {
    param([int]$DaysBack = 30)
    $history = @()
    try {
        $events = Get-WinEvent -FilterHashtable @{
            LogName   = 'Security'
            Id        = @(4624, 4634, 4647)
            StartTime = (Get-Date).AddDays(-$DaysBack)
        } -MaxEvents 2000 -ErrorAction SilentlyContinue

        foreach ($ev in $events) {
            $xml  = [xml]$ev.ToXml()
            $data = @{}
            foreach ($d in $xml.Event.EventData.Data) { $data[$d.Name] = $d.'#text' }
            $lt  = $data['LogonType']
            $usr = $data['TargetUserName']
            if ($ev.Id -eq 4624 -and $lt -notin @('2','10')) { continue }
            if ([string]::IsNullOrEmpty($usr) -or $usr -match '\$$' -or $usr -eq '-') { continue }
            $history += [PSCustomObject]@{
                EventId   = $ev.Id
                EventType = if ($ev.Id -eq 4624) { 'Login' } else { 'Logout' }
                Username  = $usr
                Domain    = $data['TargetDomainName']
                LogonType = switch ($lt) { '2'{'Interactive'} '10'{'RemoteInteractive'} default {"Type$lt"} }
                Timestamp = $ev.TimeCreated.ToString('yyyy-MM-dd HH:mm:ss')
                IpAddress = $data['IpAddress']
                Computer  = $env:COMPUTERNAME
            }
        }
    } catch { }
    return @($history | Sort-Object Timestamp -Descending)
}

function Get-ServerMetrics {
    $m = @{ Disks = @(); IpAddresses = @() }
    try {
        $cpu = Get-CimInstance Win32_Processor -ErrorAction SilentlyContinue
        $m.CpuUsage = [math]::Round(($cpu | Measure-Object LoadPercentage -Average).Average, 1)
        $m.CpuName  = ($cpu | Select-Object -First 1).Name

        $os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
        if ($os) {
            $tot = [math]::Round($os.TotalVisibleMemorySize / 1MB, 2)
            $fr  = [math]::Round($os.FreePhysicalMemory      / 1MB, 2)
            $m.MemoryTotalGB = $tot
            $m.MemoryUsedGB  = [math]::Round($tot - $fr, 2)
            $m.MemoryFreeGB  = $fr
            $m.MemoryPercent = [math]::Round((($tot - $fr) / $tot) * 100, 1)
            $span = (Get-Date) - $os.LastBootUpTime
            $m.UptimeString  = '{0}d {1}h {2}m' -f [int]$span.TotalDays, $span.Hours, $span.Minutes
            $m.BootTime      = $os.LastBootUpTime.ToString('yyyy-MM-dd HH:mm:ss')
        }

        $disks = Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' -ErrorAction SilentlyContinue
        foreach ($d in $disks) {
            $m.Disks += @{
                Drive   = $d.DeviceID
                TotalGB = [math]::Round($d.Size / 1GB, 2)
                FreeGB  = [math]::Round($d.FreeSpace / 1GB, 2)
                UsedGB  = [math]::Round(($d.Size - $d.FreeSpace) / 1GB, 2)
                Percent = [math]::Round((($d.Size - $d.FreeSpace) / $d.Size) * 100, 1)
            }
        }

        $nets = Get-CimInstance Win32_NetworkAdapterConfiguration -Filter 'IPEnabled=True' -ErrorAction SilentlyContinue
        $m.IpAddresses = @($nets | ForEach-Object { $_.IPAddress } |
                           Where-Object { $_ -match '^\d{1,3}\.' } | Select-Object -Unique)
    } catch { }
    return $m
}

function Get-ServerInfo {
    $os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
    return @{
        ComputerName = $env:COMPUTERNAME
        Domain       = $env:USERDOMAIN
        OSVersion    = if ($os) { $os.Caption } else { 'Unknown' }
        CollectedAt  = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
    }
}

function Update-AndWrite {
    Write-Host "$(Get-Date -Format 'HH:mm:ss')  Collecting data..." -ForegroundColor DarkCyan

    $payload = @{
        LastUpdated    = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
        ActiveSessions = Get-ActiveSessions
        LoginHistory   = Get-LoginHistory -DaysBack 30
        ServerMetrics  = Get-ServerMetrics
        ServerInfo     = Get-ServerInfo
    }

    $json = $payload | ConvertTo-Json -Depth 6

    # Write to IIS web root so dashboard can fetch /data.json directly
    foreach ($dir in @($WebRoot, $DataDirectory)) {
        if (-not (Test-Path $dir)) {
            New-Item -Path $dir -ItemType Directory -Force | Out-Null
        }
    }

    [System.IO.File]::WriteAllText((Join-Path $WebRoot    'data.json'), $json, [System.Text.Encoding]::UTF8)
    [System.IO.File]::WriteAllText((Join-Path $DataDirectory 'data.json'), $json, [System.Text.Encoding]::UTF8)

    Write-Host "$(Get-Date -Format 'HH:mm:ss')  Done. Active sessions: $($payload.ActiveSessions.Count)  History records: $($payload.LoginHistory.Count)" -ForegroundColor Green
    return $payload
}

# ==========================================================================
#  EXCEL EXPORT
# ==========================================================================

function Export-UserHistoryToExcel {
    param([array]$LoginHistory, [string]$ExportPath)
    if (-not $LoginHistory -or $LoginHistory.Count -eq 0) { return $false }
    try {
        $xl = New-Object -ComObject Excel.Application
        $xl.Visible = $false; $xl.DisplayAlerts = $false
        $wb = $xl.Workbooks.Add()
        while ($wb.Worksheets.Count -gt 1) { $wb.Worksheets.Item($wb.Worksheets.Count).Delete() }

        # Summary sheet
        $sum = $wb.Worksheets.Item(1)
        $sum.Name = 'Summary'
        $sum.Cells.Item(1,1).Value2 = 'SERVER USER ACCESS REPORT'
        $sum.Cells.Item(1,1).Font.Bold = $true
        $sum.Cells.Item(1,1).Font.Size = 16
        $sum.Range('A1:G1').Merge()
        $sum.Cells.Item(2,1).Value2 = "Server: $env:COMPUTERNAME"
        $sum.Cells.Item(2,3).Value2 = "Generated: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"

        $hdr = @('Username','Total Logins','Total Logouts','First Seen','Last Seen','IP Addresses','Domain')
        for ($c = 1; $c -le $hdr.Count; $c++) {
            $sum.Cells.Item(4,$c).Value2 = $hdr[$c-1]
            $sum.Cells.Item(4,$c).Font.Bold = $true
            $sum.Cells.Item(4,$c).Interior.Color = 0x2D3748
        }

        $groups = $LoginHistory | Group-Object Username | Sort-Object Name
        $r = 5
        foreach ($g in $groups) {
            $logins  = @($g.Group | Where-Object EventType -eq 'Login')
            $logouts = @($g.Group | Where-Object EventType -eq 'Logout')
            $sorted  = @($g.Group | Sort-Object Timestamp)
            $ips = ($g.Group | Where-Object IpAddress | Select-Object -ExpandProperty IpAddress -Unique) -join ', '
            $sum.Cells.Item($r,1).Value2 = $g.Name
            $sum.Cells.Item($r,2).Value2 = $logins.Count
            $sum.Cells.Item($r,3).Value2 = $logouts.Count
            $sum.Cells.Item($r,4).Value2 = if ($sorted.Count) { $sorted[0].Timestamp }  else { '' }
            $sum.Cells.Item($r,5).Value2 = if ($sorted.Count) { $sorted[-1].Timestamp } else { '' }
            $sum.Cells.Item($r,6).Value2 = $ips
            $sum.Cells.Item($r,7).Value2 = ($g.Group | Select-Object -First 1).Domain
            if ($r % 2 -eq 0) { $sum.Range("A${r}:G${r}").Interior.Color = 0xEBF8FF }
            $r++
        }
        $sum.Columns.AutoFit() | Out-Null

        foreach ($g in $groups) {
            $safeName = ($g.Name -replace '[\\/:*?"<>\[\]|]','_').TrimEnd('.')
            if ($safeName.Length -gt 31) { $safeName = $safeName.Substring(0,31) }
            $ws = $wb.Worksheets.Add([System.Type]::Missing, $wb.Worksheets.Item($wb.Worksheets.Count))
            $ws.Name = $safeName
            $ws.Cells.Item(1,1).Value2 = "User: $($g.Name)  |  Server: $env:COMPUTERNAME"
            $ws.Range('A1:F1').Merge()
            $ws.Cells.Item(1,1).Font.Bold = $true
            $ws.Cells.Item(1,1).Interior.Color = 0xBEE3F8
            $colH = @('Event','Timestamp','Logon Type','IP Address','Domain','Computer')
            for ($c = 1; $c -le $colH.Count; $c++) {
                $ws.Cells.Item(2,$c).Value2 = $colH[$c-1]
                $ws.Cells.Item(2,$c).Font.Bold = $true
                $ws.Cells.Item(2,$c).Interior.Color = 0x3182CE
            }
            $dr = 3
            foreach ($entry in ($g.Group | Sort-Object Timestamp -Descending)) {
                $ws.Cells.Item($dr,1).Value2 = $entry.EventType
                $ws.Cells.Item($dr,2).Value2 = $entry.Timestamp
                $ws.Cells.Item($dr,3).Value2 = $entry.LogonType
                $ws.Cells.Item($dr,4).Value2 = $entry.IpAddress
                $ws.Cells.Item($dr,5).Value2 = $entry.Domain
                $ws.Cells.Item($dr,6).Value2 = $entry.Computer
                if ($entry.EventType -eq 'Login') {
                    $ws.Cells.Item($dr,1).Interior.Color = 0xC6F6D5
                } else {
                    $ws.Cells.Item($dr,1).Interior.Color = 0xFED7D7
                }
                if ($dr % 2 -eq 0) { $ws.Range("B${dr}:F${dr}").Interior.Color = 0xF7FAFC }
                $dr++
            }
            $ws.Columns.AutoFit() | Out-Null
        }

        $wb.SaveAs($ExportPath)
        $wb.Close($false); $xl.Quit()
        [System.Runtime.InteropServices.Marshal]::ReleaseComObject($xl) | Out-Null
        [System.GC]::Collect()
        Write-Host "Excel saved: $ExportPath" -ForegroundColor Green
        return $true
    } catch {
        Write-Warning "Excel export failed: $_"
        return $false
    }
}

# ==========================================================================
#  SCHEDULED TASK INSTALLER
# ==========================================================================

function Install-MonitorTask {
    $script = $PSCommandPath

    # Task runs every 1 minute
    $action   = New-ScheduledTaskAction `
                    -Execute 'powershell.exe' `
                    -Argument "-NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$script`" -RunOnce -WebRoot `"$WebRoot`" -DataDirectory `"$DataDirectory`""
    $trigger  = New-ScheduledTaskTrigger -RepetitionInterval (New-TimeSpan -Minutes 1) -Once -At (Get-Date)
    $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Minutes 5) -StartWhenAvailable
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest

    Register-ScheduledTask -TaskName 'ServerMonitor' -Action $action `
        -Trigger $trigger -Settings $settings -Principal $principal -Force -ErrorAction Stop

    Write-Host "Scheduled task installed - runs every 1 minute." -ForegroundColor Green
    Write-Host "Data will be available at: $WebRoot\data.json" -ForegroundColor Cyan
}

# ==========================================================================
#  ENTRY POINT
# ==========================================================================

if ($InstallAsTask) { Install-MonitorTask; exit }

Write-Host ""
Write-Host "  ================================================" -ForegroundColor Cyan
Write-Host "    Terminal Server Monitor  v2.0"                  -ForegroundColor Cyan
Write-Host "    Server  : $env:COMPUTERNAME"                    -ForegroundColor Cyan
Write-Host "    WebRoot : $WebRoot"                             -ForegroundColor Cyan
Write-Host "    Data    : $DataDirectory"                       -ForegroundColor Cyan
Write-Host "  ================================================" -ForegroundColor Cyan
Write-Host ""

if ($RunOnce) {
    # Called by scheduled task - collect once and exit
    Update-AndWrite
    exit
}

# Interactive mode - loop forever
$lastCollect = [datetime]::MinValue
$lastExcel   = Get-Date

while ($true) {
    if (((Get-Date) - $lastCollect).TotalSeconds -ge $CollectionIntervalSeconds) {
        $data        = Update-AndWrite
        $lastCollect = Get-Date
    }

    if (((Get-Date) - $lastExcel).TotalMinutes -ge $ExcelExportIntervalMinutes) {
        $xp = Join-Path $DataDirectory "UserHistory_$(Get-Date -Format 'yyyyMMdd_HHmm').xlsx"
        Export-UserHistoryToExcel -LoginHistory $data.LoginHistory -ExportPath $xp
        $lastExcel = Get-Date
    }

    Start-Sleep -Seconds 10
}
