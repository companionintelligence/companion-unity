<#
.SYNOPSIS
  Prints what an APK's manifest declares: SDK levels, permissions, features (required or not), Android XR's activity
  start mode, native libraries and ARCore's meta-data. Writes the whole manifest next to the APK as <apk>.manifest.txt.

.DESCRIPTION
  Uses aapt2 from $env:ANDROID_HOME or $env:ANDROID_SDK_ROOT, else from the Android SDK that ships with the project's Unity
  version. Reads the APK only; it never touches a device.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/android/apk-manifest.ps1 Builds/aura/companion-scan-aura.apk
#>
param([Parameter(Mandatory = $true)][string]$Apk)
$ErrorActionPreference = 'Stop'
$Apk = (Resolve-Path $Apk).Path
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

function Find-Aapt2 {
  # @() keeps it a list when neither variable is set: += on $null would join the paths into one string.
  $sdks = @(@($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT) | Where-Object { $_ })
  $version = (Select-String -Path (Join-Path $root 'ProjectSettings/ProjectVersion.txt') -Pattern '^m_EditorVersion: (.+)$').Matches[0].Groups[1].Value.Trim()
  foreach ($hub in @((Join-Path $env:ProgramFiles 'Unity\Hub\Editor'), (Join-Path $env:USERPROFILE 'Unity\Hub\Editor'))) {
    $sdks += Join-Path $hub "$version\Editor\Data\PlaybackEngines\AndroidPlayer\SDK"
  }
  foreach ($sdk in $sdks) {
    $tools = Join-Path $sdk 'build-tools'
    if (-not (Test-Path $tools)) { continue }
    $found = Get-ChildItem $tools -Directory | Sort-Object Name -Descending | ForEach-Object { Join-Path $_.FullName 'aapt2.exe' } |
      Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($found) { return $found }
  }
  throw 'aapt2.exe not found: set $env:ANDROID_HOME to an Android SDK with build-tools'
}

$aapt2 = Find-Aapt2
# Windows PowerShell stops a script when a program writes to a redirected error stream, unless it is told to continue.
$ErrorActionPreference = 'Continue'
$badging = & $aapt2 dump badging $Apk 2>$null
$xml = & $aapt2 dump xmltree --file AndroidManifest.xml $Apk 2>$null
$ErrorActionPreference = 'Stop'
if (-not $badging) { throw "aapt2 could not read $Apk" }
$xml | Set-Content -Encoding utf8 "$Apk.manifest.txt"

function Get-Quoted([string]$line, [string]$key) {
  if ($line -match "$key='([^']*)'") { return $Matches[1] }
  return $null
}

$out = [ordered]@{}
foreach ($line in $badging) {
  switch -Regex ($line) {
    '^package:' { $out.package = Get-Quoted $line 'name'; $out.versionName = Get-Quoted $line 'versionName' }
    '^(min)?[Ss]dkVersion:' { $out.minSdk = ($line -replace "^(min)?[Ss]dkVersion:'?([0-9]+)'?.*$", '$2') }
    '^targetSdkVersion:' { $out.targetSdk = ($line -replace "^targetSdkVersion:'?([0-9]+)'?.*$", '$1') }
    '^launchable-activity:' { $out.launcher = Get-Quoted $line 'name' }
    '^native-code:' { $out.abi = ($line -replace '^native-code:\s*', '').Trim() }
  }
}
Write-Output ("package {0} {1}; minSdk {2}, targetSdk {3}; {4}; launcher {5}" -f $out.package, $out.versionName, $out.minSdk, $out.targetSdk, $out.abi, $out.launcher)
Write-Output 'permissions:'
$badging | Where-Object { $_ -match '^uses-permission:' } | ForEach-Object { '  ' + (Get-Quoted $_ 'name') }

# The manifest's elements with their attributes, from aapt2's xmltree (an attribute line follows its element's line).
$elements = New-Object System.Collections.Generic.List[object]
$current = $null
foreach ($line in $xml) {
  if ($line -match '^\s*E: (\S+)') { $current = [ordered]@{ tag = $Matches[1] }; $elements.Add($current); continue }
  if ($current -and $line -match ':(\w+)\(0x[0-9a-fA-F]+\)=(?:"([^"]*)"|(\S+))') {
    $current[$Matches[1]] = if ($Matches[2] -ne $null) { $Matches[2] } else { $Matches[3] }
  }
}
Write-Output 'features:'
foreach ($e in $elements | Where-Object { $_.tag -eq 'uses-feature' -and $_.name }) {
  $required = if ($e.required -eq 'false') { 'not required' } else { 'required' }
  $version = if ($e.version) { ", version $($e.version)" } else { '' }
  Write-Output ("  {0} ({1}{2})" -f $e.name, $required, $version)
}
foreach ($e in $elements | Where-Object { $_.tag -eq 'uses-feature' -and -not $_.name -and $_.glEsVersion }) {
  Write-Output ("  OpenGL ES {0}" -f $e.glEsVersion)
}
foreach ($e in $elements | Where-Object { $_.tag -eq 'uses-native-library' }) {
  Write-Output ("native library {0} (required {1})" -f $e.name, $e.required)
}
foreach ($e in $elements | Where-Object { $_.tag -eq 'property' }) {
  Write-Output ("property {0} = {1}" -f $e.name, $e.value)
}
foreach ($e in $elements | Where-Object { $_.tag -eq 'meta-data' -and $_.name -match 'ar\.core|xr|openxr|unity\.' }) {
  Write-Output ("meta-data {0} = {1}" -f $e.name, $e.value)
}
foreach ($e in $elements | Where-Object { $_.tag -eq 'activity' -and $_.resizeableActivity }) {
  Write-Output ("activity {0}: resizeableActivity {1}" -f $e.name, $e.resizeableActivity)
}
Write-Output "full manifest: $Apk.manifest.txt"
