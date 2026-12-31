<#
.SYNOPSIS
  Runs the phone build (companion-scan-android.apk) on an Android emulator. The script boots the emulator, installs the
  APK, starts it, and saves the app's log lines and a screenshot.

.DESCRIPTION
  - The AVD is created on first use from an installed x86_64 Android 15 (API 35) Google APIs image. Its settings are the
    ones the Unity player needs: the host GPU (Unity needs OpenGL ES 3.1, and the emulator's software renderer has only
    3.0), the virtual room scene as the back camera, and 3 GB of RAM.
  - Unity's ARCore plugin ships ARM libraries only, so the arm64 APK runs through the image's ARM translation
    (libndk_translation). Unity first shows "Your device does not match the hardware requirements"; the script taps
    Continue. It runs slowly.
  - Without Google Play Services for AR on the emulator, ARCore does not start. The app then falls back to 3DoF
    (`[PhoneTrackingFallback] ThreeDof`), and it gets no camera frames.
  - The emulator's network does not resolve tailnet names (*.ts.net), even with -dns-server, so a Scan server on a
    tailnet shows as unreachable.
  - Taps must be held across frames: use `adb shell input swipe X Y X Y 300`, not `input tap`.

  adb: the script uses the binary of the adb server already running (another tool's, such as Meta Developer Hub), so the
  server is not restarted under anyone else. Commands name the emulator's serial, so other devices are untouched.

  The emulator uses about 5 GB of RAM. Stop it with -Stop.

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/android/phone-emulator.ps1 -Apk Builds/android/companion-scan-android.apk -Out Builds/android/emulator
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/android/phone-emulator.ps1 -Stop
#>
param(
  [string]$Apk = '',
  [string]$Out = '.',
  [string]$Avd = 'Companion_Scan_Phone_API35',
  [string]$SystemImage = 'system-images;android-35;google_apis;x86_64',
  [string]$Sdk = $(if ($env:ANDROID_SDK_ROOT) { $env:ANDROID_SDK_ROOT } elseif ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { 'C:\Android\sdk' }),
  [int]$Port = 5584,
  [int]$StartupSeconds = 90,
  [switch]$Window,
  [switch]$Stop
)
$ErrorActionPreference = 'Stop'
$serial = "emulator-$Port"
$package = 'com.companionintelligence.scan.unity'

function Get-Adb {
  $running = Get-CimInstance Win32_Process -Filter "Name='adb.exe'" | Where-Object { $_.ExecutablePath } | Select-Object -First 1
  if ($running) { return $running.ExecutablePath }
  return (Join-Path $Sdk 'platform-tools\adb.exe')
}
$adb = Get-Adb

# True once the emulator is up. adb writes an error while it is not, and Windows PowerShell stops a script when a program
# writes to a redirected error stream, unless it is told to continue.
function Test-Booted {
  $ErrorActionPreference = 'Continue'
  return (& $adb -s $serial shell getprop sys.boot_completed 2>$null) -eq '1'
}

if ($Stop) {
  $ErrorActionPreference = 'Continue'
  & $adb -s $serial emu kill 2>&1 | Out-Null
  Write-Output "stopped $serial"
  exit 0
}
if (-not $Apk -or -not (Test-Path $Apk)) { throw 'give -Apk <path to companion-scan-android.apk>' }
$Apk = (Resolve-Path $Apk).Path
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path

# The AVD: created once, from an installed system image. Nothing is downloaded.
$avdDir = Join-Path $env:USERPROFILE ".android\avd\$Avd.avd"
if (-not (Test-Path (Join-Path $avdDir 'config.ini'))) {
  $imageDir = Join-Path $Sdk (($SystemImage -replace ';', '\'))
  if (-not (Test-Path $imageDir)) { throw "$SystemImage is not installed in $Sdk; install it with sdkmanager (a download)" }
  'no' | & (Join-Path $Sdk 'cmdline-tools\latest\bin\avdmanager.bat') create avd -n $Avd -k $SystemImage -d pixel_6 | Out-Null
  $config = Join-Path $avdDir 'config.ini'
  $settings = [ordered]@{ 'hw.gpu.enabled' = 'yes'; 'hw.gpu.mode' = 'host'; 'hw.camera.back' = 'virtualscene'; 'hw.camera.front' = 'none'; 'hw.ramSize' = '3072'; 'hw.keyboard' = 'yes' }
  $lines = Get-Content $config
  foreach ($key in $settings.Keys) {
    $line = "$key=" + $settings[$key]
    if ($lines -match ('^' + [regex]::Escape($key) + '\s*=')) { $lines = $lines -replace ('^' + [regex]::Escape($key) + '\s*=.*$'), $line }
    else { $lines += $line }
  }
  $lines | Set-Content -Encoding ascii $config
  Write-Output "created AVD $Avd"
}

# Boot, unless it is already up.
$booted = Test-Booted
if (-not $booted) {
  $emulatorArgs = @('-avd', $Avd, '-gpu', 'host', '-no-snapshot', '-no-boot-anim', '-no-audio', '-port', $Port)
  if (-not $Window) { $emulatorArgs += '-no-window' }
  $env:ANDROID_SDK_ROOT = $Sdk
  Start-Process -FilePath (Join-Path $Sdk 'emulator\emulator.exe') -ArgumentList $emulatorArgs -WindowStyle Hidden
  $deadline = (Get-Date).AddMinutes(4)
  while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 5
    if (Test-Booted) { $booted = $true; break }
  }
  if (-not $booted) { throw "$serial did not finish booting in 4 minutes" }
}
Write-Output ("{0}: Android {1}, ABIs {2}, OpenGL ES {3}" -f $serial, (& $adb -s $serial shell getprop ro.build.version.release), (& $adb -s $serial shell getprop ro.product.cpu.abilist), (& $adb -s $serial shell getprop ro.opengles.version))

& $adb -s $serial install -r $Apk | Select-Object -Last 1
& $adb -s $serial logcat -c
& $adb -s $serial shell am start -n "$package/com.unity3d.player.UnityPlayerActivity" | Out-Null

function Tap([int]$x, [int]$y) { & $adb -s $serial shell input swipe $x $y $x $y 300 | Out-Null }
function Wait-Log([string]$pattern, [int]$seconds) {
  $deadline = (Get-Date).AddSeconds($seconds)
  while ((Get-Date) -lt $deadline) {
    if (& $adb -s $serial logcat -d -s Unity:V | Select-String -Pattern $pattern -Quiet) { return $true }
    Start-Sleep -Seconds 3
  }
  return $false
}

# The positions are those of a 1080x2400 Pixel 6 screen in portrait.
# - First launch: Android's "Viewing full screen" hint (Got it).
# - Unity's hardware-requirements warning, for an arm64 app on x86_64 (Continue).
Start-Sleep -Seconds 15
Tap 925 626
Tap 774 1543
if (-not (Wait-Log '\[CompanionRig\] Built' $StartupSeconds)) { Write-Output 'the rig was not built in time' }
# Without Google Play Services for AR, ARCore asks for it and holds the app until CONTINUE. A tap there is harmless
# when there is no prompt: it lands on the camera view, which the phone's controls leave clear.
Start-Sleep -Seconds 10
Tap 877 1375
if (-not (Wait-Log '\[scan\] Companion Scan' $StartupSeconds)) { Write-Output 'the scan app did not start in time' }
Start-Sleep -Seconds 10

$log = Join-Path $Out 'emulator-unity.log'
& $adb -s $serial logcat -d -v time -s Unity:V | Where-Object { $_ -match '\[(CompanionRig|scan|PhoneTrackingFallback|depth|xr-input)\]|Exception|failed to start' } | Set-Content -Encoding utf8 $log
# screencap on the device and pull: a redirected binary stream can be altered on its way to a file.
& $adb -s $serial shell screencap -p /sdcard/companion-screen.png | Out-Null
& $adb -s $serial pull /sdcard/companion-screen.png (Join-Path $Out 'emulator-screen.png') | Out-Null
Get-Content $log | Select-Object -First 20
Write-Output "log: $log"
Write-Output ("screenshot: " + (Join-Path $Out 'emulator-screen.png'))
