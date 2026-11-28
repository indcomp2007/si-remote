# =============================================================================
#  Install-Task.ps1  -  One-time setup for Server Monitor
#  Run as Administrator
# =============================================================================

#Requires -RunAsAdministrator

param(
    [int]    $HttpPort      = 8080,
    [string] $DataDirectory = "C:\ServerMonitor\Data"
)

$ScriptDir  = Split-Path -Parent $MyInvocation.MyCommand.Path
$MonitorScript = Join-Path $ScriptDir 'ServerMonitor.ps1'

if (-not (Test-Path $MonitorScript)) {
    Write-Error "ServerMonitor.ps1 not found in $ScriptDir"
    exit 1
}

Write-Host "`n  Server Monitor - Setup" -ForegroundColor Cyan
Write-Host "  ========================" -ForegroundColor Cyan

# ── Create data directory ──────────────────────────────────────────────────
if (-not (Test-Path $DataDirectory)) {
    New-Item -Path $DataDirectory -ItemType Directory -Force | Out-Null
    Write-Host "  [+] Data directory created: $DataDirectory" -ForegroundColor Green
} else {
    Write-Host "  [=] Data directory exists:  $DataDirectory" -ForegroundColor DarkGreen
}

# ── Set execution policy for LocalMachine ─────────────────────────────────
try {
    Set-ExecutionPolicy -ExecutionPolicy RemoteSigned -Scope LocalMachine -Force
    Write-Host "  [+] Execution policy set to RemoteSigned" -ForegroundColor Green
} catch {
    Write-Host "  [!] Could not set execution policy: $_" -ForegroundColor Yellow
}

# ── Register scheduled task ────────────────────────────────────────────────
$taskName = 'ServerMonitor'
$action   = New-ScheduledTaskAction `
              -Execute 'powershell.exe' `
              -Argument "-NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$MonitorScript`" -HttpPort $HttpPort -DataDirectory `"$DataDirectory`""

$triggers = @(
    (New-ScheduledTaskTrigger -AtStartup),
    (New-ScheduledTaskTrigger -RepetitionInterval (New-TimeSpan -Minutes 5) -Once -At (Get-Date))
)

$settings  = New-ScheduledTaskSettingsSet `
               -RestartCount 5 `
               -RestartInterval (New-TimeSpan -Minutes 1) `
               -ExecutionTimeLimit (New-TimeSpan -Days 365) `
               -StartWhenAvailable

$principal = New-ScheduledTaskPrincipal `
               -UserId 'SYSTEM' `
               -LogonType ServiceAccount `
               -RunLevel Highest

try {
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
    Register-ScheduledTask `
        -TaskName  $taskName `
        -Action    $action `
        -Trigger   $triggers[0] `
        -Settings  $settings `
        -Principal $principal `
        -Force | Out-Null

    Write-Host "  [+] Scheduled task '$taskName' registered (runs at startup)" -ForegroundColor Green
} catch {
    Write-Error "  Failed to register task: $_"
    exit 1
}

# ── Open firewall port ─────────────────────────────────────────────────────
try {
    $ruleName = "ServerMonitor-HTTP-$HttpPort"
    Remove-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue
    New-NetFirewallRule `
        -DisplayName $ruleName `
        -Direction   Inbound `
        -Protocol    TCP `
        -LocalPort   $HttpPort `
        -Action      Allow `
        -Profile     Domain,Private | Out-Null
    Write-Host "  [+] Firewall rule added for port $HttpPort" -ForegroundColor Green
} catch {
    Write-Host "  [!] Could not add firewall rule: $_" -ForegroundColor Yellow
}

# ── Reserve URL for HTTP listener (netsh) ─────────────────────────────────
try {
    $url = "http://+:$HttpPort/"
    netsh http add urlacl url=$url user="NT AUTHORITY\SYSTEM" | Out-Null
    Write-Host "  [+] HTTP URL reservation added for $url" -ForegroundColor Green
} catch {
    Write-Host "  [!] URL reservation skipped: $_" -ForegroundColor Yellow
}

# ── Start immediately ──────────────────────────────────────────────────────
Write-Host "`n  Starting monitor now..." -ForegroundColor Cyan
Start-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
Start-Sleep -Seconds 3

$state = (Get-ScheduledTask -TaskName $taskName).State
Write-Host "  Task state: $state" -ForegroundColor $(if ($state -eq 'Running') {'Green'} else {'Yellow'})

Write-Host @"

  ╔════════════════════════════════════════════════╗
  ║  Setup complete!                               ║
  ║                                                ║
  ║  Dashboard  ->  http://localhost:$HttpPort/        ║
  ║  Data dir   ->  $DataDirectory
  ║                                                ║
  ║  To uninstall:                                 ║
  ║    Unregister-ScheduledTask -TaskName          ║
  ║      'ServerMonitor' -Confirm:`$false           ║
  ╚════════════════════════════════════════════════╝
"@ -ForegroundColor Cyan
