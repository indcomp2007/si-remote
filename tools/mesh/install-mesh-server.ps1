# SI Remote help server (MeshCentral) — one-time install on a Windows VPS. Run as Administrator in PowerShell.
#   .\install-mesh-server.ps1 -HostName help.shavi.in -Email admin@solutioninfotech.in
# Before running: create the DNS record help.shavi.in -> this VPS (DNS only, grey cloud, NOT proxied) and open TCP 80 and 443 on the VPS firewall.
param([Parameter(Mandatory)][string]$HostName, [Parameter(Mandatory)][string]$Email, [string]$Dir = "C:\SIRemoteHelp")

$ErrorActionPreference = "Stop"
if (-not (Get-Command node -ErrorAction SilentlyContinue)) { throw "Install Node.js LTS first: https://nodejs.org (then open a new PowerShell)." }
New-Item -ItemType Directory -Force $Dir | Out-Null
New-NetFirewallRule -DisplayName "SI Remote help 80" -Direction Inbound -Protocol TCP -LocalPort 80 -Action Allow -ErrorAction SilentlyContinue | Out-Null
New-NetFirewallRule -DisplayName "SI Remote help 443" -Direction Inbound -Protocol TCP -LocalPort 443 -Action Allow -ErrorAction SilentlyContinue | Out-Null
Set-Location $Dir
npm install meshcentral | Out-Null
New-Item -ItemType Directory -Force "$Dir\meshcentral-data" | Out-Null
$cfg = @"
{
  "settings": {
    "cert": "$HostName",
    "port": 443,
    "redirPort": 80,
    "WANonly": true,
    "allowLoginToken": true,
    "selfUpdate": false,
    "agentCoreDump": false,
    "plugins": { "enabled": false }
  },
  "domains": {
    "": {
      "title": "SI Remote help",
      "title2": "",
      "newAccounts": false,
      "agentCustomization": { "displayName": "SI Remote Help", "companyName": "Solution Infotech", "serviceName": "SIRemoteHelp", "fileName": "siremotehelp" },
      "desktopPrivacyBarText": "{0} ({1}) can see your screen",
      "agentConfig": [ "coreDumpEnabled=0" ]
    }
  },
  "letsencrypt": { "email": "$Email", "names": "$HostName", "production": true }
}
"@
Set-Content -Path "$Dir\meshcentral-data\config.json" -Value $cfg -Encoding ascii
Set-Location "$Dir\node_modules\meshcentral"
# The first run only fetches its extra modules (node-windows, acme-client, ...) and asks for a restart; the second run creates the service.
node meshcentral --install
if (-not (Get-Service -DisplayName "MeshCentral*" -ErrorAction SilentlyContinue)) { node meshcentral --install }
$svc = Get-Service -DisplayName "MeshCentral*" -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $svc) { throw "The MeshCentral service was not created. Run: cd $Dir\node_modules\meshcentral; node meshcentral --install" }
if ($svc.Status -ne "Running") { Start-Service -Name $svc.Name }
$key = (node meshcentral --logintokenkey | Select-Object -Last 1).Trim()   # every setting in config.json is read like a command-line switch, so the key must NOT be in it (it would only print the key and exit)
Write-Host ""
Write-Host "Done. Open https://$HostName in a browser and create the FIRST account (it becomes the administrator)."
Write-Host "Then paste these into the Cloudflare Worker variables:"
Write-Host "  MESH_URL  = https://$HostName"
Write-Host "  MESH_KEY  = $key"
Write-Host "  MESH_USER = <the account name you just created>   MESH_PASS = <its password>"
