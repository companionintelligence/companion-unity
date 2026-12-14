<#
.SYNOPSIS
  Builds one product for one device on Windows: the PowerShell twin of tools/build.sh.

.DESCRIPTION
  Runs Companion.Build.CLI.Build in a batch-mode Unity Editor, and runs it again when the first run changed the package
  set (exit code 3: a vendor SDK went in or out). Then prints the build record's result, the APK's manifest (SDK levels,
  permissions, features) and any manifest problems the builder found.

  Unity: $env:UNITY, else the version in ProjectSettings/ProjectVersion.txt under Unity Hub's default folders.
  Heavy-job gate (optional): when $env:COMPANION_HEAVY_GATE names a script that takes -Action acquire|release -Label,
  the build runs inside it, so one engine job runs at a time on a shared machine.

  Unity's batch log names the signed-in account's access token on its command line. The log stays in -Out. Never
  share it whole.

.EXAMPLE
  pwsh tools/build.ps1 -Product scan -Device aura -Out Builds/aura -Development
  pwsh tools/build.ps1 -Product scan -Device android -Out Builds/android -Development -ScanServerUrl https://host.example.ts.net:5173
#>
param(
  [Parameter(Mandatory = $true)][ValidateSet('scan', 'avatar', 'compass')][string]$Product,
  [Parameter(Mandatory = $true)][ValidateSet('quest3', 'pico4pro', 'aura', 'steamframe', 'android', 'ios', 'macos')][string]$Device,
  [Parameter(Mandatory = $true)][string]$Out,
  [switch]$Development,
  # The Scan server this build should use (written into the player's streaming assets; see Assets/Build/README.md).
  [string]$ScanServerUrl = '',
  [string]$Label = 'companion-build'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = (Select-String -Path (Join-Path $root 'ProjectSettings/ProjectVersion.txt') -Pattern '^m_EditorVersion: (.+)$').Matches[0].Groups[1].Value.Trim()

function Find-Unity {
  if ($env:UNITY -and (Test-Path $env:UNITY)) { return $env:UNITY }
  $candidates = @(
    (Join-Path $env:ProgramFiles "Unity\Hub\Editor\$version\Editor\Unity.exe"),
    (Join-Path $env:USERPROFILE "Unity\Hub\Editor\$version\Editor\Unity.exe")
  )
  $secondary = Join-Path $env:APPDATA 'UnityHub\secondaryInstallPath.json'
  if (Test-Path $secondary) {
    $folder = (Get-Content -Raw $secondary | ConvertFrom-Json)
    if ($folder) { $candidates += (Join-Path $folder "$version\Editor\Unity.exe") }
  }
  foreach ($c in $candidates) { if (Test-Path $c) { return $c } }
  throw "Unity $version not found: set `$env:UNITY to its Unity.exe"
}

$unity = Find-Unity
$target = switch ($Device) { 'ios' { 'iOS' } 'macos' { 'StandaloneOSX' } default { 'Android' } }
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$stem = "companion-$Product-$Device"

$gate = $env:COMPANION_HEAVY_GATE
if ($gate) {
  & $gate -Action acquire -Label $Label 2>&1 | Out-Null
  if ($LASTEXITCODE -ne 0) { Write-Output "the heavy-job gate was not acquired (exit $LASTEXITCODE)"; exit 2 }
}
$code = -1
# A record older than this run belongs to an earlier build: it must not be reported as this one's result.
$started = Get-Date
try {
  if ($ScanServerUrl) { $env:COMPANION_BUILD_SCAN_SERVER_URL = $ScanServerUrl }
  $clock = [Diagnostics.Stopwatch]::StartNew()
  for ($pass = 1; $pass -le 2; $pass++) {
    $log = Join-Path $Out "$stem.unity-$pass.log"
    $unityArgs = @('-batchmode', '-quit', '-projectPath', $root, '-buildTarget', $target,
      '-executeMethod', 'Companion.Build.CLI.Build', '-product', $Product, '-device', $Device, '-out', $Out, '-logFile', $log)
    if ($Development) { $unityArgs += '-development' }
    # Start-Process joins the arguments with spaces and quotes none, so quote the paths that hold one.
    $quoted = $unityArgs | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }
    $p = Start-Process -FilePath $unity -ArgumentList $quoted -Wait -PassThru -NoNewWindow
    $code = $p.ExitCode
    Write-Output ("{0}: pass {1} exit {2} after {3}" -f $stem, $pass, $code, $clock.Elapsed.ToString('mm\:ss'))
    if ($code -ne 3) { break }
    Write-Output "${stem}: the package set changed for $Device; running again"
  }
  # A run that failed before the builder could clean up leaves a vendor SDK in the manifest: put the manifest back
  # (tools/build.sh does the same, and also deletes the files the SDK wrote; here they are only listed).
  $backup = Join-Path $root 'Library/CompanionBuild/packages'
  if ($code -ne 0 -and $code -ne 3 -and (Test-Path (Join-Path $backup 'manifest.json'))) {
    Copy-Item (Join-Path $backup 'manifest.json') (Join-Path $root 'Packages/manifest.json') -Force
    if (Test-Path (Join-Path $backup 'packages-lock.json')) { Copy-Item (Join-Path $backup 'packages-lock.json') (Join-Path $root 'Packages/packages-lock.json') -Force }
    Write-Output "${stem}: restored Packages/manifest.json after the failed run; check git status for files a vendor SDK wrote"
    # The backup must not outlive this run: a later build would restore it over newer files.
    Remove-Item $backup -Recurse -Force
  }
}
finally {
  Remove-Item Env:COMPANION_BUILD_SCAN_SERVER_URL -ErrorAction SilentlyContinue
  if ($gate) { & $gate -Action release -Label $Label 2>&1 | Out-Null }
}

$record = Join-Path $Out "$stem.build.json"
if ((Test-Path $record) -and (Get-Item $record).LastWriteTime -lt $started) {
  Write-Output "${stem}: no new build: Unity exited with $code before writing a build record (the record and package in $Out are from an earlier build)"
}
elseif (Test-Path $record) {
  $b = Get-Content -Raw $record | ConvertFrom-Json
  Write-Output ("{0}: {1}, {2:N1} MiB, sha256 {3}" -f $stem, $b.result, ($b.sizeBytes / 1MB), $b.sha256)
  if ($b.minSdk) { Write-Output ("  minSdk {0}, targetSdk {1}" -f $b.minSdk, $b.targetSdk) }
  if ($b.permissions) { Write-Output ("  permissions: " + ($b.permissions -join ', ')) }
  if ($b.requiredFeatures) { Write-Output ("  requires: " + ($b.requiredFeatures -join ', ')) }
  if ($b.optionalFeatures) { Write-Output ("  uses (not required): " + ($b.optionalFeatures -join ', ')) }
  foreach ($problem in $b.manifestProblems) { Write-Output ("  manifest problem: " + $problem) }
  foreach ($e in ($b.errors | Select-Object -First 10)) { Write-Output ("  error: " + $e) }
}
else {
  Write-Output "${stem}: no build record in $Out"
}
# Compile errors, or a missing license, from the last log. The lines holding the access token are never printed.
$last = Get-ChildItem $Out -Filter "$stem.unity-*.log" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
if ($last) {
  Select-String -Path $last.FullName -Pattern 'error CS\d+|No valid Unity Editor license found' | Where-Object { $_.Line -notmatch 'accessToken|hubSessionId' } |
    Select-Object -First 15 | ForEach-Object { '  ' + $_.Line.Trim() }
}
exit $code
