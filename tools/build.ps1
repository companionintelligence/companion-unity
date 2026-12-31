<#
.SYNOPSIS
  Builds one product for one device on Windows: the PowerShell twin of tools/build.sh.

.DESCRIPTION
  Runs Companion.Build.CLI.Build in a batch-mode Unity Editor, and runs it again when the first run changed the package
  set (exit code 3: a vendor SDK went in or out). Then prints the build record's result, the package's version and signer,
  the APK's manifest (SDK levels, permissions, features) and any manifest problems the builder found.
  Exit codes: the builder's (Assets/Build/README.md), and 1 when the package set changed twice or when Unity reported
  success without writing a build record.

  A release build for Android needs a signing key in the environment and its own version: see Assets/Build/README.md.
  Works in Windows PowerShell 5.1, which every Windows PC has, and in PowerShell 7.

  Unity: $env:UNITY, else the version in ProjectSettings/ProjectVersion.txt under Unity Hub's default folders.
  Heavy-job gate (optional): when $env:COMPANION_HEAVY_GATE names a script that takes -Action acquire|release -Label,
  the build runs inside it, so one engine job runs at a time on a shared machine.

  Unity's batch log names the signed-in account's access token on its command line. The log stays in -Out. Never
  share it whole.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1 -Product scan -Device aura -Out Builds/aura -Development
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1 -Product scan -Device android -Out Builds/android -Development -ScanServerUrl https://host.example.ts.net:5173
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/build.ps1 -Product compass -Device quest3 -Out Builds/quest3 -ExtraArgs "-versionName 0.2.4 -versionCode 32"
#>
param(
  [Parameter(Mandatory = $true)][ValidateSet('scan', 'avatar', 'compass')][string]$Product,
  [Parameter(Mandatory = $true)][ValidateSet('quest3', 'pico4pro', 'aura', 'steamframe', 'android', 'ios', 'macos')][string]$Device,
  [Parameter(Mandatory = $true)][string]$Out,
  [switch]$Development,
  # The Scan server this build should use (written into the player's streaming assets; see Assets/Build/README.md).
  [string]$ScanServerUrl = '',
  # More arguments for the builder, as one string: '-versionName 0.2.4 -versionCode 32 -appBundle', '-debugSigning'.
  [string]$ExtraArgs = '',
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

# Windows PowerShell stops a script when a program writes to a redirected error stream, unless it is told to continue.
function Invoke-Gate([string]$Action) {
  $ErrorActionPreference = 'Continue'
  & $gate -Action $Action -Label $Label 2>&1 | Out-Null
}

# Unity's helpers outlive the editor by some seconds, and an editor that starts meanwhile can crash. Wait for them only,
# and for a minute at most: something else the build started may run for hours.
function Wait-UnityHelper([int]$Editor) {
  $deadline = (Get-Date).AddMinutes(1)
  while ((Get-Date) -lt $deadline -and (Get-CimInstance Win32_Process -Filter "ParentProcessId = $Editor AND Name LIKE 'Unity%'")) {
    Start-Sleep -Milliseconds 500
  }
}

# Every file under Assets and ProjectSettings, and every folder as "path/", as the builder's inventory lists them.
function Get-Inventory {
  foreach ($item in Get-ChildItem (Join-Path $root 'Assets'), (Join-Path $root 'ProjectSettings') -Recurse -Force) {
    $item.FullName.Substring($root.Length + 1).Replace('\', '/') + $(if ($item.PSIsContainer) { '/' })
  }
}

$unity = Find-Unity
$target = switch ($Device) { 'ios' { 'iOS' } 'macos' { 'StandaloneOSX' } default { 'Android' } }
New-Item -ItemType Directory -Force $Out | Out-Null
# Without the backslash that tab completion adds at the end: it would escape the quote that follows it on Unity's command line.
$Out = (Resolve-Path $Out).Path.TrimEnd('\') -replace ':$', ':\.'
$stem = "companion-$Product-$Device"

$gate = $env:COMPANION_HEAVY_GATE
if ($gate) {
  Invoke-Gate acquire
  if ($LASTEXITCODE -ne 0) { Write-Output "the heavy-job gate was not acquired (exit $LASTEXITCODE)"; exit 2 }
}
$code = -1
# A record older than this run belongs to an earlier build: it must not be reported as this one's result.
$started = Get-Date
$scanServerBefore = $env:COMPANION_BUILD_SCAN_SERVER_URL
try {
  if ($ScanServerUrl) { $env:COMPANION_BUILD_SCAN_SERVER_URL = $ScanServerUrl }
  $clock = [Diagnostics.Stopwatch]::StartNew()
  for ($pass = 1; $pass -le 2; $pass++) {
    $log = Join-Path $Out "$stem.unity-$pass.log"
    $unityArgs = @('-batchmode', '-quit', '-projectPath', $root, '-buildTarget', $target,
      '-executeMethod', 'Companion.Build.CLI.Build', '-product', $Product, '-device', $Device, '-out', $Out, '-logFile', $log)
    if ($Development) { $unityArgs += '-development' }
    # Start-Process joins the arguments with spaces and quotes none, so quote the paths that hold one.
    $quoted = @($unityArgs | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } })
    if ($ExtraArgs) { $quoted += $ExtraArgs }
    $p = Start-Process -FilePath $unity -ArgumentList $quoted -PassThru -NoNewWindow
    $null = $p.Handle # keeps the process known until its exit code is read
    $p.WaitForExit()
    $code = $p.ExitCode
    Write-Output ("{0}: pass {1} exit {2} after {3}" -f $stem, $pass, $code, $clock.Elapsed.ToString('mm\:ss'))
    Wait-UnityHelper $p.Id
    if ($code -ne 3) { break }
    if ($pass -eq 1) { Write-Output "${stem}: the package set changed for $Device; running again" }
  }
  if ($code -eq 3) {
    Write-Output "${stem}: the package set changed twice; see $Out"
    $code = 1
  }
  # A run that failed before the builder could clean up leaves a vendor SDK in the manifest: put the manifest back, and
  # delete the files the SDK wrote since the builder's inventory (tools/build.sh does the same).
  $backup = Join-Path $root 'Library/CompanionBuild/packages'
  if ($code -ne 0 -and (Test-Path (Join-Path $backup 'manifest.json'))) {
    Copy-Item (Join-Path $backup 'manifest.json') (Join-Path $root 'Packages/manifest.json') -Force
    if (Test-Path (Join-Path $backup 'packages-lock.json')) { Copy-Item (Join-Path $backup 'packages-lock.json') (Join-Path $root 'Packages/packages-lock.json') -Force }
    Write-Output "${stem}: restored Packages/manifest.json after the failed run"
    $inventory = Join-Path $backup 'inventory.txt'
    if ((Test-Path $inventory) -and (Get-Item $inventory).LastWriteTime -lt $started) {
      # An earlier build was interrupted. What is new since its inventory may be a person's own work.
      Write-Output "${stem}: the backup was from an earlier build, so no file was removed; check git status for files a vendor SDK wrote"
    }
    elseif (Test-Path $inventory) {
      $before = New-Object System.Collections.Generic.HashSet[string]
      foreach ($line in [IO.File]::ReadAllLines($inventory)) { $null = $before.Add($line) }
      # Files first, then the folders that are left empty, deepest first.
      foreach ($path in @(Get-Inventory | Where-Object { -not $before.Contains($_) } | Sort-Object { $_.EndsWith('/') }, { -$_.Length })) {
        $full = Join-Path $root $path
        if ($path.EndsWith('/') -and (Get-ChildItem $full -Force)) { continue }
        Remove-Item -LiteralPath $full -Force
        Write-Output "${stem}: removed $path, which the vendor SDK wrote"
      }
    }
    # The backup must not outlive this run: a later build would restore it over newer files.
    Remove-Item $backup -Recurse -Force
  }
}
finally {
  $env:COMPANION_BUILD_SCAN_SERVER_URL = $scanServerBefore # $null removes it
  if ($gate) { Invoke-Gate release }
}

$record = Join-Path $Out "$stem.build.json"
$recorded = (Test-Path $record) -and (Get-Item $record).LastWriteTime -ge $started
$exited = $code
if ($code -eq 0 -and -not $recorded) { $code = 1 } # a build that left no record is not a build
if ((Test-Path $record) -and -not $recorded) {
  Write-Output "${stem}: no new build: Unity exited with $exited without writing a build record (the record and package in $Out are from an earlier build)"
}
elseif (Test-Path $record) {
  $b = Get-Content -Raw $record | ConvertFrom-Json
  Write-Output ("{0}: {1}, {2:N1} MiB, sha256 {3}" -f $stem, $b.result, ($b.sizeBytes / 1MB), $b.sha256)
  if ($b.version) { Write-Output ("  version {0} ({1}){2}" -f $b.version, $b.buildNumber, $(if ($b.signing) { ", signed with the $($b.signing) key, certificate SHA-256 $($b.signerSha256)" })) }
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
# From the last log: what the builder said when it left no record, then compile errors or a missing license. The builder's
# own lines start with its name. The lines holding the access token are never printed.
$last = Get-ChildItem $Out -Filter "$stem.unity-*.log" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
if ($last) {
  if ($code -ne 0 -and -not $recorded) {
    Select-String -Path $last.FullName -Pattern '^\[Companion\.Build\] ' | Where-Object { $_.Line -notmatch 'token|hubSessionId' } |
      Select-Object -Last 5 | ForEach-Object { '  ' + $_.Line.Trim() }
  }
  Select-String -Path $last.FullName -Pattern 'error CS\d+|No valid Unity Editor license found' | Where-Object { $_.Line -notmatch 'accessToken|hubSessionId' } |
    Select-Object -First 15 | ForEach-Object { '  ' + $_.Line.Trim() }
}
exit $code
