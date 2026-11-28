# =============================================================================
#  Setup-IIS.ps1  -  Host dashboard.html on IIS
#  Run as Administrator
# =============================================================================

#Requires -RunAsAdministrator

param(
    [string] $SiteName  = 'ServerMonitor',
    [string] $WebRoot   = 'C:\inetpub\ServerMonitor',
    [int]    $Port      = 80,
    [string] $ApiUrl    = 'http://localhost:8080',
    [switch] $UseHttps,
    [int]    $HttpsPort = 443
)

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

function Write-Step { param($msg) Write-Host "  [*] $msg" -ForegroundColor Cyan   }
function Write-OK   { param($msg) Write-Host "  [+] $msg" -ForegroundColor Green  }
function Write-Warn { param($msg) Write-Host "  [!] $msg" -ForegroundColor Yellow }
function Write-Fail { param($msg) Write-Host "  [x] $msg" -ForegroundColor Red    }

Write-Host ""
Write-Host "  ================================================" -ForegroundColor Cyan
Write-Host "    Server Monitor  -  IIS Setup                 " -ForegroundColor Cyan
Write-Host "  ================================================" -ForegroundColor Cyan
Write-Host ""

# ==========================================================================
#  STEP 1 - Install IIS if not present
# ==========================================================================
Write-Step "Checking IIS installation..."

$iisFeature = Get-WindowsOptionalFeature -Online -FeatureName 'IIS-WebServerRole' -ErrorAction SilentlyContinue

if ($iisFeature -and $iisFeature.State -eq 'Enabled') {
    Write-OK "IIS is already installed."
} else {
    Write-Step "Installing IIS and required features..."
    $features = @(
        'IIS-WebServerRole',
        'IIS-WebServer',
        'IIS-CommonHttpFeatures',
        'IIS-StaticContent',
        'IIS-DefaultDocument',
        'IIS-DirectoryBrowsing',
        'IIS-HttpErrors',
        'IIS-HttpLogging',
        'IIS-RequestMonitor',
        'IIS-ManagementConsole',
        'IIS-ApplicationDevelopment',
        'IIS-ASPNET45',
        'NetFx4Extended-ASPNET45',
        'IIS-NetFxExtensibility45',
        'IIS-ISAPIExtensions',
        'IIS-ISAPIFilter'
    )
    foreach ($f in $features) {
        $result = Enable-WindowsOptionalFeature -Online -FeatureName $f -All -NoRestart -ErrorAction SilentlyContinue
        if ($result.Online) { Write-OK "Enabled: $f" } else { Write-Warn "Skipped (may not apply): $f" }
    }
    Write-OK "IIS installation complete."
}

Import-Module WebAdministration -ErrorAction Stop

# ==========================================================================
#  STEP 2 - Prepare web root and copy files
# ==========================================================================
Write-Step "Setting up web root: $WebRoot"

if (-not (Test-Path $WebRoot)) {
    New-Item -Path $WebRoot -ItemType Directory -Force | Out-Null
    Write-OK "Created: $WebRoot"
} else {
    Write-OK "Exists:  $WebRoot"
}

$src = Join-Path $ScriptDir 'dashboard.html'
if (Test-Path $src) {
    Copy-Item $src (Join-Path $WebRoot 'index.html') -Force
    Write-OK "Copied dashboard.html -> index.html"
} else {
    Write-Fail "dashboard.html not found in $ScriptDir"
    exit 1
}

# ==========================================================================
#  STEP 3 - Patch API URL in the dashboard
# ==========================================================================
Write-Step "Setting API URL to: $ApiUrl"

$indexPath = Join-Path $WebRoot 'index.html'
$content   = Get-Content $indexPath -Raw -Encoding UTF8
$patched   = $content -replace "const API\s*=\s*'[^']*'", "const API = '$ApiUrl'"
[System.IO.File]::WriteAllText($indexPath, $patched, [System.Text.Encoding]::UTF8)
Write-OK "API URL patched."

# ==========================================================================
#  STEP 4 - Write web.config
#  NOTE: Single-quoted here-string @'...'@ so {REQUEST_FILENAME} is literal
# ==========================================================================
Write-Step "Writing web.config..."

$webConfig = @'
<?xml version="1.0" encoding="UTF-8"?>
<configuration>
  <system.webServer>
    <defaultDocument>
      <files>
        <clear />
        <add value="index.html" />
      </files>
    </defaultDocument>
    <httpProtocol>
      <customHeaders>
        <add name="Cache-Control" value="no-store, no-cache" />
        <add name="Access-Control-Allow-Origin" value="*" />
      </customHeaders>
    </httpProtocol>
  </system.webServer>
</configuration>
'@

[System.IO.File]::WriteAllText((Join-Path $WebRoot 'web.config'), $webConfig, [System.Text.Encoding]::UTF8)
Write-OK "web.config written."

# ==========================================================================
#  STEP 5 - Application Pool
# ==========================================================================
Write-Step "Configuring Application Pool: $SiteName"

if (Test-Path "IIS:\AppPools\$SiteName") {
    Write-OK "App pool already exists."
} else {
    New-WebAppPool -Name $SiteName | Out-Null
    Write-OK "App pool created."
}

Set-ItemProperty "IIS:\AppPools\$SiteName" managedRuntimeVersion ''
Set-ItemProperty "IIS:\AppPools\$SiteName" startMode 'AlwaysRunning'
Set-ItemProperty "IIS:\AppPools\$SiteName" processModel.idleTimeout ([TimeSpan]::Zero)
Write-OK "App pool configured (No Managed Code, Always Running)."

# ==========================================================================
#  STEP 6 - Create / Update IIS Website
# ==========================================================================
Write-Step "Setting up IIS site '$SiteName' on port $Port..."

$existingSite = Get-Website -Name $SiteName -ErrorAction SilentlyContinue

if ($existingSite) {
    Write-OK "Site exists - updating physical path."
    Set-ItemProperty "IIS:\Sites\$SiteName" physicalPath $WebRoot
} else {
    New-Website -Name $SiteName `
                -PhysicalPath $WebRoot `
                -ApplicationPool $SiteName `
                -Port $Port `
                -Force | Out-Null
    Write-OK "Site '$SiteName' created on port $Port."
}

# Remove port-80 conflict from Default Web Site
if ($Port -eq 80) {
    $defaultSite = Get-Website -Name 'Default Web Site' -ErrorAction SilentlyContinue
    if ($defaultSite) {
        try {
            Remove-WebBinding -Name 'Default Web Site' -Protocol http -Port 80 -ErrorAction SilentlyContinue
            Write-OK "Removed Default Web Site binding on port 80."
        } catch { }
    }
}

# Add HTTP binding if missing
$existingBinding = Get-WebBinding -Name $SiteName -Protocol 'http' -Port $Port -ErrorAction SilentlyContinue
if (-not $existingBinding) {
    New-WebBinding -Name $SiteName -Protocol 'http' -Port $Port -IPAddress '*'
    Write-OK "HTTP binding added on port $Port."
}

# Optional HTTPS
if ($UseHttps) {
    $httpsExisting = Get-WebBinding -Name $SiteName -Protocol 'https' -Port $HttpsPort -ErrorAction SilentlyContinue
    if (-not $httpsExisting) {
        New-WebBinding -Name $SiteName -Protocol 'https' -Port $HttpsPort -IPAddress '*'
        Write-OK "HTTPS binding added on port $HttpsPort. (Assign cert via IIS Manager)"
    }
}

# ==========================================================================
#  STEP 7 - NTFS Permissions
# ==========================================================================
Write-Step "Setting folder permissions for IIS_IUSRS..."

try {
    $acl  = Get-Acl $WebRoot
    $rule = New-Object System.Security.AccessControl.FileSystemAccessRule(
                'IIS_IUSRS', 'ReadAndExecute',
                'ContainerInherit,ObjectInherit', 'None', 'Allow')
    $acl.SetAccessRule($rule)
    Set-Acl $WebRoot $acl
    Write-OK "IIS_IUSRS granted ReadAndExecute."
} catch {
    Write-Warn "Permission error: $_"
}

# ==========================================================================
#  STEP 8 - Firewall
# ==========================================================================
Write-Step "Adding firewall rule for port $Port..."

try {
    $ruleName = "ServerMonitor-IIS-$Port"
    Remove-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue
    New-NetFirewallRule `
        -DisplayName $ruleName `
        -Direction   Inbound `
        -Protocol    TCP `
        -LocalPort   $Port `
        -Action      Allow `
        -Profile     Domain,Private | Out-Null
    Write-OK "Firewall rule added for port $Port."
} catch {
    Write-Warn "Firewall rule skipped: $_"
}

# ==========================================================================
#  STEP 9 - Start site
# ==========================================================================
Write-Step "Starting site..."

try {
    Start-Website -Name $SiteName -ErrorAction Stop
    Write-OK "Site started."
} catch {
    Write-Warn "Could not start (may already be running): $_"
}

$site = Get-Website -Name $SiteName
Write-OK "Site state: $($site.State)"

# ==========================================================================
#  DONE
# ==========================================================================
if ($Port -ne 80) {
    $localUrl = "http://localhost:$Port"
} else {
    $localUrl = "http://localhost"
}

Write-Host ""
Write-Host "  ================================================" -ForegroundColor Green
Write-Host "    IIS Setup Complete!" -ForegroundColor Green
Write-Host "" -ForegroundColor Green
Write-Host "    Dashboard  ->  $localUrl" -ForegroundColor Green
Write-Host "    Web root   ->  $WebRoot" -ForegroundColor Green
Write-Host "    API target ->  $ApiUrl" -ForegroundColor Green
Write-Host "" -ForegroundColor Green
Write-Host "    Keep ServerMonitor.ps1 running for live data." -ForegroundColor Green
Write-Host "  ================================================" -ForegroundColor Green
Write-Host ""

try { Start-Process $localUrl } catch { }
