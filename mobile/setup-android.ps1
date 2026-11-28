# SI Remote Admin (phone app) - one-time project setup.
#
# Run it once in this folder, in a PowerShell window:
#     powershell -ExecutionPolicy Bypass -File .\setup-android.ps1
# Add -Ios to also create the iPhone project (building for iPhone needs a Mac).
#
# What it does: creates the android\ folder with "flutter create", lets the app use the internet,
# sets the app name, makes sure the minimum Android version is 6.0 (needed for secure storage),
# and downloads the packages. It never touches the files in lib\.

param([switch]$Ios)

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

function Fail([string]$message) {
    Write-Host ''
    Write-Host "Problem: $message" -ForegroundColor Red
    exit 1
}

if (-not (Get-Command flutter -ErrorAction SilentlyContinue)) {
    Fail 'Flutter is not installed or is not on the PATH. Install it from https://docs.flutter.dev/get-started/install, then open a NEW PowerShell window and run this again.'
}

$utf8 = New-Object System.Text.UTF8Encoding($false)

# 1. The platform folders (existing files, including everything in lib\, are left alone).
$platforms = 'android'
if ($Ios) { $platforms = 'android,ios' }
Write-Host "1/4  Creating the project files ($platforms) ..." -ForegroundColor Cyan
& flutter create --org in.solutioninfotech --project-name si_remote_admin --platforms $platforms .
if ($LASTEXITCODE -ne 0) { Fail 'flutter create did not finish. Read the messages above.' }

# 2. Internet permission and the app name.
Write-Host '2/4  Allowing internet access and naming the app ...' -ForegroundColor Cyan
$manifest = Join-Path $PSScriptRoot 'android\app\src\main\AndroidManifest.xml'
if (-not (Test-Path -LiteralPath $manifest)) { Fail "Cannot find $manifest" }
$text = [System.IO.File]::ReadAllText($manifest)
if ($text -notmatch 'android\.permission\.INTERNET') {
    $permission = '    <uses-permission android:name="android.permission.INTERNET"/>'
    $opening = New-Object System.Text.RegularExpressions.Regex('(<manifest[^>]*>)')
    $text = $opening.Replace($text, ('$1' + "`r`n" + $permission), 1)
}
$text = [regex]::Replace($text, 'android:label="[^"]*"', 'android:label="SI Remote Admin"')
[System.IO.File]::WriteAllText($manifest, $text, $utf8)

# 3. Minimum Android version 23 (the secure-storage package needs it), or Flutter's own default if that is higher.
Write-Host '3/4  Setting the minimum Android version ...' -ForegroundColor Cyan
$gradle = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'android\app') -Filter 'build.gradle*' | Select-Object -First 1
if (-not $gradle) { Fail 'Cannot find android\app\build.gradle (or build.gradle.kts).' }
$g = [System.IO.File]::ReadAllText($gradle.FullName)
$patched = $false
if ($g -match 'flutter\.minSdkVersion') {
    if ($gradle.Extension -eq '.kts') {
        $g = [regex]::Replace($g, 'minSdk\s*=\s*flutter\.minSdkVersion', 'minSdk = maxOf(flutter.minSdkVersion, 23)')
    } else {
        $g = [regex]::Replace($g, 'minSdk(Version)?(\s*=\s*|\s+)flutter\.minSdkVersion', 'minSdk$1$2Math.max(flutter.minSdkVersion, 23)')
    }
    $patched = $true
} elseif ($g -match 'minSdk(Version)?\s*=?\s*(\d+)') {
    $g = [regex]::Replace($g, '(minSdk(?:Version)?\s*=?\s*)(\d+)', {
        param($m)
        if ([int]$m.Groups[2].Value -lt 23) { $m.Groups[1].Value + '23' } else { $m.Value }
    })
    $patched = $true
}
if ($patched) {
    [System.IO.File]::WriteAllText($gradle.FullName, $g, $utf8)
} else {
    Write-Host '     Could not find the minSdk line. Open android\app\build.gradle and make sure the minimum SDK is at least 23.' -ForegroundColor Yellow
}

# 4. Packages.
Write-Host '4/4  Downloading packages (flutter pub get) ...' -ForegroundColor Cyan
& flutter pub get
if ($LASTEXITCODE -ne 0) { Fail 'flutter pub get did not finish. Check the internet connection and read the messages above.' }

Write-Host ''
Write-Host 'Done. Next:' -ForegroundColor Green
Write-Host '  flutter analyze                  (should say: No issues found)'
Write-Host '  flutter test                     (a few quick checks)'
Write-Host '  flutter run                      (with a phone connected by USB, or an emulator)'
Write-Host '  flutter build apk --release      (makes build\app\outputs\flutter-apk\app-release.apk to install on phones)'
